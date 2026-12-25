using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using JobAgent.Core;

namespace JobAgent.Infrastructure;

// Oracle Recruiting, Amazon and company websites that publish standard job data (schema.org JobPosting) for search engines.
public partial class JobFeeds
{
    private const int MaxSitemaps = 12;
    private const int MaxPages = 40;

    // ---- Oracle. The token is "host/site".

    private async Task<FeedResult> OracleAsync(string token, FeedQuery query, CancellationToken ct)
    {
        var (host, site) = (token.Split('/')[0], token.Split('/')[1]);
        var found = new HashSet<string>();
        foreach (var title in query.Titles.Take(MaxTitles))
        {
            await Task.Delay(Pause, ct);
            using var all = await OracleSearchAsync(token, title, null, ct);
            // The search ignores the place, so the site's own location filter is used when it has the country.
            var place = all.RootElement.GetProperty("items").EnumerateArray()
                .Where(i => i.TryGetProperty("locationsFacet", out var f) && f.ValueKind == JsonValueKind.Array).SelectMany(i => i.GetProperty("locationsFacet").EnumerateArray())
                .Where(f => query.Place.Length > 0 && Text(f, "Name").Equals(query.Place, StringComparison.OrdinalIgnoreCase)).Select(f => f.GetProperty("Id").ToString()).FirstOrDefault();
            using var there = place is null ? null : await OracleSearchAsync(token, title, place, ct);
            foreach (var j in OracleItems(there ?? all))
            {
                var id = Text(j, "Id");
                if (OracleId().IsMatch(id) && (query.Known.ContainsKey(id) || query.Wanted(Text(j, "Title"), OraclePlaces(j, "PrimaryLocation")))) found.Add(id);
            }
        }

        async Task<FeedJob?> ReadJob(string id)
        {
            using var json = await GetAsync($"https://{host}/hcmRestApi/resources/latest/recruitingCEJobRequisitionDetails?onlyData=true&expand=all&finder=ById;Id=%22{id}%22,siteNumber={site}", ct);
            var j = json.RootElement.GetProperty("items").EnumerateArray().FirstOrDefault();
            if (j.ValueKind != JsonValueKind.Object || Date(j, "ExternalPostedEndDate") < DateTimeOffset.UtcNow) return null;
            var parts = new[] { "ExternalDescriptionStr", "ExternalResponsibilitiesStr", "ExternalQualificationsStr" }.Select(n => Plain(Text(j, n))).Where(t => t.Length > 0);
            return new(id, Cut(Text(j, "Title"), 300), OraclePlaces(j, "PrimaryLocation"),
                $"https://{host}/hcmUI/CandidateExperience/en/sites/{site}/job/{id}", Cut(string.Join('\n', parts), 20000), Date(j, "ExternalPostedStartDate"));
        }
        var jobs = await ReadNewAsync(found.Where(id => !query.Known.ContainsKey(id)), ReadJob, ct);
        var closed = await FindClosedAsync(query.Known.Where(k => !found.Contains(k.Key)), async k => OracleId().IsMatch(k.Key) && await ReadJob(k.Key) is null, ct);
        return new(Usable(jobs), closed);
    }

    private Task<JsonDocument> OracleSearchAsync(string token, string title, string? place, CancellationToken ct)
    {
        var (host, site) = (token.Split('/')[0], token.Split('/')[1]);
        var words = Uri.EscapeDataString(OracleSpecial().Replace(title, " "));
        return GetAsync($"https://{host}/hcmRestApi/resources/latest/recruitingCEJobRequisitions?onlyData=true&expand=requisitionList.secondaryLocations"
            + $"&finder=findReqs;siteNumber={site},facetsList=LOCATIONS,limit=50{(title.Length > 0 ? $",keyword={words}" : "")}{(place is null ? "" : $",selectedLocationsFacet={place}")}", ct);
    }

    private static IEnumerable<JsonElement> OracleItems(JsonDocument json) => json.RootElement.GetProperty("items").EnumerateArray()
        .Where(i => i.TryGetProperty("requisitionList", out var l) && l.ValueKind == JsonValueKind.Array).SelectMany(i => i.GetProperty("requisitionList").EnumerateArray());

    private static string OraclePlaces(JsonElement j, string first)
    {
        var places = new List<string> { Text(j, first) };
        if (j.TryGetProperty("secondaryLocations", out var more) && more.ValueKind == JsonValueKind.Array) places.AddRange(more.EnumerateArray().Select(p => Text(p, "Name")));
        return Places(places);
    }

    // ---- Amazon. The list already holds the full text.

    private async Task<FeedResult> AmazonAsync(FeedQuery query, CancellationToken ct)
    {
        const string search = "https://www.amazon.jobs/en/search.json?result_limit=100&base_query=";
        var place = query.Place == "India" ? "&country=IND" : query.Place.Length > 0 ? $"&loc_query={Uri.EscapeDataString(query.Place)}" : "";
        var jobs = new Dictionary<string, FeedJob>();
        foreach (var title in query.Titles.Take(MaxTitles))
        {
            await Task.Delay(Pause, ct);
            using var json = await GetAsync(search + Uri.EscapeDataString(title) + place, ct);
            foreach (var job in json.RootElement.GetProperty("jobs").EnumerateArray().Select(Amazon))
                if (JobId().IsMatch(job.ExternalId) && (query.Known.ContainsKey(job.ExternalId) || query.Wanted(job.Title, job.Location))) jobs.TryAdd(job.ExternalId, job);
        }
        var closed = await FindClosedAsync(query.Known.Where(k => !jobs.ContainsKey(k.Key)), async k =>
        {
            using var json = await GetAsync(search + k.Key, ct);
            return json.RootElement.GetProperty("jobs").EnumerateArray().All(j => Text(j, "id_icims") != k.Key);
        }, ct);
        return new(Usable(jobs.Values), closed);
    }

    private static FeedJob Amazon(JsonElement j) => new(
        Text(j, "id_icims"), Cut(Text(j, "title"), 300), Places([Text(j, "city"), Text(j, "state"), Country(Text(j, "country_code"))]),
        "https://www.amazon.jobs" + Text(j, "job_path"),
        Cut(string.Join('\n', new[] { "description", "basic_qualifications", "preferred_qualifications" }.Select(n => Plain(Text(j, n)))), 20000),
        DateTimeOffset.TryParse(Text(j, "posted_date"), CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal, out var date) ? date : null);

    // ---- Any other company site. The token is the host and the start of the path.

    private async Task<FeedResult> WebsiteAsync(string token, FeedQuery query, CancellationToken ct)
    {
        var (robots, pages) = await ReadSitemapsAsync(token, ct);
        var known = query.Known.Values.ToHashSet();
        // The address normally holds the title. Pages without words in their address are read last.
        var fitting = pages.Where(p => !known.Contains(p)).Select(p => (Page: p, Words: PageWords(p)))
            .Where(p => p.Words.Length == 0 || query.Wanted(p.Words, "")).OrderBy(p => p.Words.Length == 0).Select(p => p.Page);

        async Task<FeedJob?> ReadJob(string page) => robots.Allows(page) && await FindTextAsync(page, ct) is { } html ? ReadPosting(html, page) : null;
        var jobs = await ReadNewAsync(fitting, ReadJob, ct, MaxPages);
        var start = $"https://{token.Split('/')[0]}/";
        var closed = await FindClosedAsync(query.Known.Where(k => !pages.Contains(k.Value) && k.Value.StartsWith(start, StringComparison.Ordinal)),
            async k => await ReadJob(k.Value) is null, ct);
        return new(Usable(jobs), closed);
    }

    private async Task CheckWebsiteAsync(string token, CancellationToken ct)
    {
        var (robots, pages) = await ReadSitemapsAsync(token, ct);
        foreach (var page in pages.Where(robots.Allows).Take(3))
        {
            await Task.Delay(Pause, ct);
            if (await FindTextAsync(page, ct) is { } html && ReadPosting(html, page) is not null) return;
        }
        throw new HttpRequestException("No job data.", null, HttpStatusCode.NotFound);
    }

    private async Task<(RobotsRules Robots, HashSet<string> Pages)> ReadSitemapsAsync(string token, CancellationToken ct)
    {
        var start = $"https://{token.Split('/')[0]}/";
        var robots = new RobotsRules(await FindTextAsync(start + "robots.txt", ct) ?? "");
        var own = robots.Sitemaps.Count > 0 ? robots.Sitemaps : [start + "sitemap.xml"];
        bool Usable(string url) => url.StartsWith(start, StringComparison.Ordinal) && Uri.IsWellFormedUriString(url, UriKind.Absolute) && robots.Allows(url);
        // The part of the site that the user gave, such as "careers.example.com/global/en", goes first.
        var wanted = "https://" + token;
        int Rank(string url) => url.StartsWith(wanted, StringComparison.Ordinal) ? 0 : url.Contains("job", StringComparison.OrdinalIgnoreCase) ? 1 : 2;

        var (open, seen, pages) = (own.Where(Usable).ToList(), new HashSet<string>(), new HashSet<string>());
        while (open.Count > 0 && seen.Count < MaxSitemaps)
        {
            var next = open.OrderBy(Rank).First();
            open.Remove(next);
            if (!seen.Add(next)) continue;
            await Task.Delay(Pause, ct);
            if (await FindTextAsync(next, ct) is not { } xml) continue;
            var links = Link().Matches(xml).Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)).Where(Usable);
            if (xml.Contains("<sitemapindex", StringComparison.OrdinalIgnoreCase)) open.AddRange(links);
            else pages.UnionWith(links.Where(l => JobPage().IsMatch(l) && l.Length <= 1000));
        }
        // A site often lists each job once per language. Only the part closest to the given address is kept.
        for (var part = wanted; part.Length >= start.Length - 1; part = part[..part.LastIndexOf('/')])
            if (pages.Where(p => p.StartsWith(part, StringComparison.Ordinal)).ToHashSet() is { Count: > 0 } near) return (robots, near);
        return (robots, pages);
    }

    /// <summary>Finds the standard job data in a page. Null when it has none or the job has ended.</summary>
    internal static FeedJob? ReadPosting(string html, string page)
    {
        foreach (Match script in JobData().Matches(html))
        {
            JsonDocument json;
            try { json = JsonDocument.Parse(script.Groups[1].Value, new() { AllowTrailingCommas = true }); }
            catch (JsonException) { continue; }
            using (json)
            {
                if (Postings(json.RootElement).FirstOrDefault() is not { ValueKind: JsonValueKind.Object } j) continue;
                if (Date(j, "validThrough") is { } end && end < DateTimeOffset.UtcNow.AddDays(-1)) return null;
                var path = new Uri(page).PathAndQuery;
                var id = path.Length <= 100 ? path : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
                return new(id, Cut(Plain(WebUtility.HtmlDecode(Text(j, "title"))), 300), PostingPlaces(j), page, Plain(WebUtility.HtmlDecode(Text(j, "description"))), Date(j, "datePosted"));
            }
        }
        return null;
    }

    private static IEnumerable<JsonElement> Postings(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Array => e.EnumerateArray().SelectMany(Postings),
        JsonValueKind.Object when e.TryGetProperty("@type", out var t) && (t.ValueKind == JsonValueKind.Array ? t.EnumerateArray().Any(x => $"{x}" == "JobPosting") : $"{t}" == "JobPosting") => [e],
        JsonValueKind.Object when e.TryGetProperty("@graph", out var g) => Postings(g),
        _ => [],
    };

    private static string PostingPlaces(JsonElement j)
    {
        var places = new List<string>();
        if (Text(j, "jobLocationType").Equals("TELECOMMUTE", StringComparison.OrdinalIgnoreCase)) places.Add("Remote");
        if (j.TryGetProperty("jobLocation", out var l))
            foreach (var place in l.ValueKind == JsonValueKind.Array ? l.EnumerateArray().ToList() : [l])
            {
                if (place.ValueKind != JsonValueKind.Object || !place.TryGetProperty("address", out var a)) continue;
                if (a.ValueKind == JsonValueKind.String) places.Add(a.GetString()!);
                if (a.ValueKind != JsonValueKind.Object) continue;
                var country = a.TryGetProperty("addressCountry", out var c) && c.ValueKind == JsonValueKind.Object ? Text(c, "name") : Text(a, "addressCountry");
                places.AddRange([Text(a, "addressLocality"), Text(a, "addressRegion"), Country(country)]);
            }
        return Places(places);
    }

    private static string Country(string code) => code.ToUpperInvariant() is "IN" or "IND" ? "India" : code;

    private static string PageWords(string page)
    {
        var path = new Uri(page).AbsolutePath;
        var words = NotLetters().Replace(Uri.UnescapeDataString(path[JobPage().Match(path).Index..]), " ");
        return RealWord().IsMatch(words[(words.TrimStart().IndexOf(' ') + 1)..]) ? words : "";
    }

    private async Task<string?> FindTextAsync(string url, CancellationToken ct)
    {
        try { return await http.GetStringAsync(url, ct); }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) { return null; }
    }

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,50}\z")]
    private static partial Regex OracleId();
    [GeneratedRegex("[;,=\"]")]
    private static partial Regex OracleSpecial();
    [GeneratedRegex(@"<loc>\s*(?:<!\[CDATA\[)?\s*([^<\]]+?)\s*(?:\]\]>)?\s*</loc>", RegexOptions.IgnoreCase)]
    private static partial Regex Link();
    [GeneratedRegex(@"/(jobs?|positions?|openings?|vacanc(y|ies)|roles?|job-?details?|requisitions?|careers?)/(?=[^?]*\d)[^?]+", RegexOptions.IgnoreCase)]
    private static partial Regex JobPage();
    [GeneratedRegex(@"<script[^>]*application/ld\+json[^>]*>(.*?)</script>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex JobData();
    [GeneratedRegex(@"[^\p{L}+#]+")]
    private static partial Regex NotLetters();
    [GeneratedRegex(@"\p{L}{4,}")]
    private static partial Regex RealWord();
}
