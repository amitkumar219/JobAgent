using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using JobAgent.Core;

namespace JobAgent.Infrastructure;

public record FeedJob(string ExternalId, string Title, string Location, string Url, string Description, DateTimeOffset? PostedAt);

/// <summary>What to look for on job systems that are too large to read as a whole.</summary>
/// <param name="Wanted">Whether a title and place are worth reading in full.</param>
/// <param name="Known">Open jobs already saved: their id and page address.</param>
public record FeedQuery(IReadOnlyList<string> Titles, string Place, Func<string, string, bool> Wanted, IReadOnlyDictionary<string, string> Known);
/// <param name="Closed">Saved jobs that are gone. Null when Jobs is the complete list, so every other job is gone.</param>
public record FeedResult(List<FeedJob> Jobs, IReadOnlySet<string>? Closed);

/// <summary>
/// Reads the public job data of each company. Greenhouse, Lever and Ashby give one complete list. Workday, SmartRecruiters,
/// Oracle and Amazon are searched by title and place. Other company sites are read through their sitemap.
/// </summary>
public partial class JobFeeds(HttpClient http)
{
    private const int MaxTitles = 5;
    private const int WorkdayPage = 20;
    private const int WorkdayPages = 3;
    /// <summary>Full job texts read for one company in one check. The next check reads more.</summary>
    private const int MaxDetails = 20;

    /// <summary>A pause between requests to one company, because these sites refuse visitors who ask too often.</summary>
    public TimeSpan Pause { get; init; } = TimeSpan.FromMilliseconds(400);

    public async Task<FeedResult> ReadAsync(FeedType feed, string token, FeedQuery query, CancellationToken ct = default)
    {
        if (!IsToken(feed, token)) throw new ArgumentException("Invalid company token.", nameof(token));
        if (feed == FeedType.Workday) return await WorkdayAsync(WorkdayBoard.Parse(token)!, query, ct);
        if (feed == FeedType.SmartRecruiters) return await SmartRecruitersAsync(token, query, ct);
        if (feed == FeedType.Oracle) return await OracleAsync(token, query, ct);
        if (feed == FeedType.Amazon) return await AmazonAsync(query, ct);
        if (feed == FeedType.Website) return await WebsiteAsync(token, query, ct);
        using var json = await GetAsync(ListAddress(feed, token), ct);
        var jobs = feed switch
        {
            FeedType.Greenhouse or FeedType.GreenhouseEu => json.RootElement.GetProperty("jobs").EnumerateArray().Select(Greenhouse),
            FeedType.Ashby => json.RootElement.GetProperty("jobs").EnumerateArray().Select(Ashby),
            _ => json.RootElement.EnumerateArray().Select(Lever),
        };
        return new(Usable(jobs), null);
    }

    /// <summary>Fails when the address has no public job data.</summary>
    public async Task CheckAsync(FeedType feed, string token, CancellationToken ct = default)
    {
        if (feed == FeedType.Workday)
        {
            using var _ = await WorkdaySearchAsync(WorkdayBoard.Parse(token)!, "", 0, ct);
            return;
        }
        if (feed == FeedType.Amazon) return;
        if (feed == FeedType.Website)
        {
            await CheckWebsiteAsync(token, ct);
            return;
        }
        if (feed == FeedType.Oracle)
        {
            using var found = await OracleSearchAsync(token, "", null, ct);
            if (!OracleItems(found).Any()) throw new HttpRequestException("No jobs.", null, HttpStatusCode.NotFound);
            return;
        }
        using var json = await GetAsync(ListAddress(feed, token), ct);
        // SmartRecruiters answers with an empty list for a company that does not exist.
        if (feed == FeedType.SmartRecruiters && json.RootElement.GetProperty("totalFound").GetInt32() == 0)
            throw new HttpRequestException("No jobs.", null, HttpStatusCode.NotFound);
    }

    private static string ListAddress(FeedType feed, string token) => feed switch
    {
        // European companies have their own form address, but the same address for the job list.
        FeedType.Greenhouse or FeedType.GreenhouseEu => $"https://boards-api.greenhouse.io/v1/boards/{token}/jobs?content=true",
        FeedType.Lever => $"https://api.lever.co/v0/postings/{token}?mode=json",
        FeedType.LeverEu => $"https://api.eu.lever.co/v0/postings/{token}?mode=json",
        FeedType.Ashby => $"https://api.ashbyhq.com/posting-api/job-board/{token}",
        _ => $"https://api.smartrecruiters.com/v1/companies/{token}/postings?limit=1",
    };

    private async Task<FeedResult> WorkdayAsync(WorkdayBoard board, FeedQuery query, CancellationToken ct)
    {
        var found = new Dictionary<string, (string Path, string Posted)>();
        foreach (var title in query.Titles.Take(MaxTitles))
        {
            for (var page = 0; page < WorkdayPages; page++)
            {
                await Task.Delay(Pause, ct);
                using var json = await WorkdaySearchAsync(board, $"{title} {query.Place}".Trim(), page * WorkdayPage, ct);
                var entries = json.RootElement.TryGetProperty("jobPostings", out var list) ? list.EnumerateArray().ToList() : [];
                foreach (var e in entries)
                {
                    var path = Text(e, "externalPath");
                    if (!path.StartsWith("/job/", StringComparison.Ordinal)) continue;
                    var last = path.Split('/')[^1].Split('_')[^1];
                    var id = last[^Math.Min(last.Length, 100)..];
                    if (query.Known.ContainsKey(id) || query.Wanted(Text(e, "title"), Text(e, "locationsText")))
                        found.TryAdd(id, (path, Text(e, "postedOn")));
                }
                if (entries.Count < WorkdayPage) break;
            }
        }

        async Task<FeedJob?> ReadJob(string id, string path, string posted)
        {
            using var json = await FindAsync($"{board.Feed}{path}", ct);
            if (json is null || !json.RootElement.TryGetProperty("jobPostingInfo", out var j) || IsFalse(j, "posted")) return null;
            var places = new List<string> { Text(j, "location") };
            if (j.TryGetProperty("additionalLocations", out var more) && more.ValueKind == JsonValueKind.Array)
                places.AddRange(more.EnumerateArray().Select(p => p.ToString()));
            var country = j.TryGetProperty("country", out var c) && c.ValueKind == JsonValueKind.Object ? Text(c, "descriptor") : "";
            if (!places.Exists(p => p.Contains(country, StringComparison.OrdinalIgnoreCase))) places.Add(country);
            return new(id, Cut(Text(j, "title"), 300), Places(places), board.Page + path, Plain(Text(j, "jobDescription")), PostedOn(posted));
        }
        var jobs = await ReadNewAsync(found.Where(f => !query.Known.ContainsKey(f.Key)), f => ReadJob(f.Key, f.Value.Path, f.Value.Posted), ct);
        var closed = await FindClosedAsync(query.Known.Where(k => !found.ContainsKey(k.Key)),
            async k => k.Value.StartsWith(board.Page + "/job/", StringComparison.Ordinal) && await ReadJob(k.Key, k.Value[board.Page.Length..], "") is null, ct);
        return new(Usable(jobs), closed);
    }

    private async Task<JsonDocument> WorkdaySearchAsync(WorkdayBoard board, string text, int offset, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{board.Feed}/jobs")
        {
            Content = JsonContent.Create(new { appliedFacets = new { }, limit = WorkdayPage, offset, searchText = text }),
        };
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
    }

    private async Task<FeedResult> SmartRecruitersAsync(string token, FeedQuery query, CancellationToken ct)
    {
        var start = $"https://api.smartrecruiters.com/v1/companies/{token}/postings";
        var country = query.Place == "India" ? "&country=in" : "";
        var found = new HashSet<string>();
        foreach (var title in query.Titles.Take(MaxTitles))
        {
            using var json = await GetAsync($"{start}?limit=100{country}&q={Uri.EscapeDataString(title)}", ct);
            foreach (var e in json.RootElement.GetProperty("content").EnumerateArray())
                if (JobId().IsMatch(Text(e, "id")) && (query.Known.ContainsKey(Text(e, "id")) || query.Wanted(Text(e, "name"), SmartPlace(e)))) found.Add(Text(e, "id"));
        }

        async Task<FeedJob?> ReadJob(string id)
        {
            using var json = await FindAsync($"{start}/{id}", ct);
            if (json is null || IsFalse(json.RootElement, "active")) return null;
            var j = json.RootElement;
            var parts = new List<string>();
            if (j.TryGetProperty("jobAd", out var ad) && ad.TryGetProperty("sections", out var sections))
                foreach (var name in new[] { "jobDescription", "qualifications", "additionalInformation", "companyDescription" })
                    if (sections.TryGetProperty(name, out var s) && s.ValueKind == JsonValueKind.Object) parts.Add(Plain(Text(s, "text")));
            return new(id, Cut(Text(j, "name"), 300), SmartPlace(j), Text(j, "postingUrl"), Cut(string.Join('\n', parts), 20000), Date(j, "releasedDate"));
        }
        var jobs = await ReadNewAsync(found.Where(id => !query.Known.ContainsKey(id)), ReadJob, ct);
        var closed = await FindClosedAsync(query.Known.Where(k => !found.Contains(k.Key)),
            async k => JobId().IsMatch(k.Key) && await ReadJob(k.Key) is null, ct);
        return new(Usable(jobs), closed);
    }

    private async Task<List<FeedJob>> ReadNewAsync<T>(IEnumerable<T> entries, Func<T, Task<FeedJob?>> read, CancellationToken ct, int limit = MaxDetails)
    {
        var jobs = new List<FeedJob>();
        foreach (var entry in entries.Take(limit).ToList())
        {
            await Task.Delay(Pause, ct);
            try { if (await read(entry) is { } job) jobs.Add(job); }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests) { break; }
        }
        return jobs;
    }

    /// <summary>A search can miss a job that is still open, so each missing one is looked up.</summary>
    private async Task<HashSet<string>> FindClosedAsync(
        IEnumerable<KeyValuePair<string, string>> missing, Func<KeyValuePair<string, string>, Task<bool>> isGone, CancellationToken ct)
    {
        var closed = new HashSet<string>();
        foreach (var job in missing.Take(MaxDetails).ToList())
        {
            await Task.Delay(Pause, ct);
            try { if (await isGone(job)) closed.Add(job.Key); }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests) { break; }
        }
        return closed;
    }

    private async Task<JsonDocument> GetAsync(string url, CancellationToken ct)
    {
        await using var stream = await http.GetStreamAsync(url, ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }

    /// <summary>Null when the job no longer exists.</summary>
    private async Task<JsonDocument?> FindAsync(string url, CancellationToken ct)
    {
        try { return await GetAsync(url, ct); }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) { return null; }
    }

    // Links are shown to the user, so only web addresses are accepted.
    private static List<FeedJob> Usable(IEnumerable<FeedJob> jobs) =>
        jobs.Where(j => j.Title.Length > 0 && j.Url.Length <= 1000 && j.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            .DistinctBy(j => j.ExternalId).ToList();

    private static bool IsToken(FeedType feed, string token) =>
        feed switch
        {
            FeedType.Workday => WorkdayBoard.Parse(token) is not null,
            FeedType.Oracle => OracleToken().IsMatch(token),
            FeedType.Website => token.Length <= 140 && WebsiteToken().IsMatch(token),
            FeedType.Manual => false,
            _ => Token().IsMatch(token),
        };

    /// <summary>Finds the feed for a company's job page address.</summary>
    public static bool TryParseBoard(string? url, out FeedType feed, out string token)
    {
        (feed, token) = (default, "");
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return false;
        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var first = parts.FirstOrDefault() ?? "";
        const string workday = ".myworkdayjobs.com";
        if (uri.Host.EndsWith(workday, StringComparison.Ordinal))
        {
            var site = parts.FirstOrDefault(p => !Language().IsMatch(p)) ?? "";
            (feed, token) = (FeedType.Workday, $"{uri.Host[..^workday.Length]}/{site}");
            return IsToken(feed, token);
        }
        if (SharedWorkday().Match(uri.Host) is { Success: true } shared)
        {
            var names = parts.SkipWhile(p => p != "recruiting").Skip(1).Take(2).ToArray();
            (feed, token) = (FeedType.Workday, $"{shared.Groups[1].Value}:{names.FirstOrDefault()}/{names.LastOrDefault()}");
            return IsToken(feed, token);
        }
        if (uri.Host.EndsWith(".oraclecloud.com", StringComparison.Ordinal))
        {
            (feed, token) = (FeedType.Oracle, $"{uri.Host}/{parts.SkipWhile(p => p != "sites").Skip(1).FirstOrDefault()}");
            return IsToken(feed, token);
        }
        if (uri.Host is "amazon.jobs" or "www.amazon.jobs")
        {
            (feed, token) = (FeedType.Amazon, "amazon");
            return true;
        }
        if (uri.Host is "boards.greenhouse.io" or "job-boards.greenhouse.io") feed = FeedType.Greenhouse;
        else if (uri.Host is "boards.eu.greenhouse.io" or "job-boards.eu.greenhouse.io") feed = FeedType.GreenhouseEu;
        else if (uri.Host == "jobs.lever.co") feed = FeedType.Lever;
        else if (uri.Host == "jobs.eu.lever.co") feed = FeedType.LeverEu;
        else if (uri.Host == "jobs.ashbyhq.com") feed = FeedType.Ashby;
        else if (uri.Host is "jobs.smartrecruiters.com" or "careers.smartrecruiters.com") feed = FeedType.SmartRecruiters;
        else
        {
            (feed, token) = (FeedType.Website, string.Join('/', parts.Take(3).Prepend(uri.Host)));
            return uri.IsDefaultPort && IsToken(feed, token);
        }
        // Ashby and SmartRecruiters use the company name exactly as written.
        token = feed is FeedType.Greenhouse or FeedType.Lever or FeedType.GreenhouseEu or FeedType.LeverEu ? first.ToLowerInvariant() : first;
        return Token().IsMatch(token);
    }

    private static FeedJob Greenhouse(JsonElement j) => new(
        j.GetProperty("id").ToString(), Cut(Text(j, "title"), 300),
        Cut(j.TryGetProperty("location", out var l) && l.ValueKind == JsonValueKind.Object ? Text(l, "name") : "", 300),
        Text(j, "absolute_url"), Plain(WebUtility.HtmlDecode(Text(j, "content"))),
        DateTimeOffset.TryParse(Text(j, "first_published"), out var date) ? date : null);

    private static FeedJob Ashby(JsonElement j)
    {
        var places = new List<string> { Text(j, "location") };
        if (j.TryGetProperty("secondaryLocations", out var more) && more.ValueKind == JsonValueKind.Array)
            places.AddRange(more.EnumerateArray().Select(p => Text(p, "location")));
        return new(Text(j, "id"), IsFalse(j, "isListed") ? "" : Cut(Text(j, "title"), 300), Places(places), Text(j, "jobUrl"),
            Cut(Text(j, "descriptionPlain"), 20000), Date(j, "publishedAt"));
    }

    private static FeedJob Lever(JsonElement j)    {
        var places = new List<string>();
        if (j.TryGetProperty("categories", out var c) && c.ValueKind == JsonValueKind.Object)
        {
            places.Add(Text(c, "location"));
            if (c.TryGetProperty("allLocations", out var all) && all.ValueKind == JsonValueKind.Array)
                places.AddRange(all.EnumerateArray().Select(p => p.ToString()));
        }
        var lists = j.TryGetProperty("lists", out var l) && l.ValueKind == JsonValueKind.Array
            ? l.EnumerateArray().Select(x => $"{Text(x, "text")}\n{Plain(Text(x, "content"))}") : [];
        return new(Text(j, "id"), Cut(Text(j, "text"), 300),
            Places(places), Text(j, "hostedUrl"),
            Cut(string.Join("\n", lists.Prepend(Text(j, "descriptionPlain")).Append(Text(j, "additionalPlain"))), 20000),
            j.TryGetProperty("createdAt", out var t) && t.TryGetInt64(out var ms) ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null);
    }

    private static string SmartPlace(JsonElement j) => j.TryGetProperty("location", out var l) && l.ValueKind == JsonValueKind.Object
        ? Cut((l.TryGetProperty("remote", out var r) && r.ValueKind == JsonValueKind.True ? "Remote - " : "") + Text(l, "fullLocation"), 300) : "";

    /// <summary>Workday says only "Posted Today" or "Posted 3 Days Ago".</summary>
    private static DateTimeOffset? PostedOn(string text)
    {
        var today = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero);
        if (text.Contains("today", StringComparison.OrdinalIgnoreCase)) return today;
        if (text.Contains("yesterday", StringComparison.OrdinalIgnoreCase)) return today.AddDays(-1);
        return DaysAgo().Match(text) is { Success: true } m ? today.AddDays(-int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)) : null;
    }

    private static string Places(IEnumerable<string> places) => Cut(string.Join(", ", places.Where(p => p.Length > 0).Distinct()), 300);
    private static DateTimeOffset? Date(JsonElement e, string name) => DateTimeOffset.TryParse(Text(e, name), out var date) ? date : null;
    private static bool IsFalse(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.False;
    private static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
    private static string Plain(string html) => Cut(Gaps().Replace(WebUtility.HtmlDecode(Tags().Replace(html, " ")), " ").Trim(), 20000);
    private static string Cut(string text, int length) => text.Length <= length ? text : text[..length];

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,80}$")]
    private static partial Regex Token();
    [GeneratedRegex(@"^(wd\d{1,4})\.myworkdaysite\.com\z")]
    private static partial Regex SharedWorkday();
    [GeneratedRegex(@"^[a-z0-9-]{1,40}(\.[a-z0-9-]{1,20}){1,4}\.oraclecloud\.com/[A-Za-z0-9_-]{1,40}\z")]
    private static partial Regex OracleToken();
    [GeneratedRegex(@"^([a-z0-9-]+\.)+[a-z]{2,}(/[A-Za-z0-9._~-]+)*\z")]
    private static partial Regex WebsiteToken();
    [GeneratedRegex(@"^[0-9]{1,30}\z")]
    private static partial Regex JobId();
    [GeneratedRegex("^[a-z]{2}-[A-Z]{2}$")]
    private static partial Regex Language();
    [GeneratedRegex(@"(\d{1,3})\+? days? ago", RegexOptions.IgnoreCase)]
    private static partial Regex DaysAgo();
    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tags();
    [GeneratedRegex(@"\s+")]
    private static partial Regex Gaps();
}
