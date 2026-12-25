using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using JobAgent.Core;

namespace JobAgent.Infrastructure;

public record FeedJob(string ExternalId, string Title, string Location, string Url, string Description, DateTimeOffset? PostedAt);

/// <summary>Reads the public job feeds that Greenhouse and Lever offer for each company.</summary>
public partial class JobFeeds(HttpClient http)
{
    public async Task<List<FeedJob>> ReadAsync(FeedType feed, string token, CancellationToken ct = default)
    {
        if (!Token().IsMatch(token)) throw new ArgumentException("Invalid company token.", nameof(token));
        var url = feed == FeedType.Greenhouse
            ? $"https://boards-api.greenhouse.io/v1/boards/{token}/jobs?content=true"
            : $"https://api.lever.co/v0/postings/{token}?mode=json";
        await using var stream = await http.GetStreamAsync(url, ct);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var jobs = feed == FeedType.Greenhouse
            ? json.RootElement.GetProperty("jobs").EnumerateArray().Select(Greenhouse)
            : json.RootElement.EnumerateArray().Select(Lever);
        // Links are shown to the user, so only web addresses are accepted.
        return jobs.Where(j => j.Title.Length > 0 && j.Url.Length <= 1000 && j.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            .DistinctBy(j => j.ExternalId).ToList();
    }

    /// <summary>Finds the feed for a Greenhouse or Lever job page address.</summary>
    public static bool TryParseBoard(string? url, out FeedType feed, out string token)
    {
        (feed, token) = (default, "");
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return false;
        var first = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        if (uri.Host is "boards.greenhouse.io" or "job-boards.greenhouse.io") feed = FeedType.Greenhouse;
        else if (uri.Host == "jobs.lever.co") feed = FeedType.Lever;
        else return false;
        token = first.ToLowerInvariant();
        return Token().IsMatch(token);
    }

    private static FeedJob Greenhouse(JsonElement j) => new(
        j.GetProperty("id").ToString(), Cut(Text(j, "title"), 300),
        Cut(j.TryGetProperty("location", out var l) && l.ValueKind == JsonValueKind.Object ? Text(l, "name") : "", 300),
        Text(j, "absolute_url"), Plain(WebUtility.HtmlDecode(Text(j, "content"))),
        DateTimeOffset.TryParse(Text(j, "first_published"), out var date) ? date : null);

    private static FeedJob Lever(JsonElement j)
    {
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
            Cut(string.Join(", ", places.Where(p => p.Length > 0).Distinct()), 300), Text(j, "hostedUrl"),
            Cut(string.Join("\n", lists.Prepend(Text(j, "descriptionPlain")).Append(Text(j, "additionalPlain"))), 20000),
            j.TryGetProperty("createdAt", out var t) && t.TryGetInt64(out var ms) ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null);
    }

    private static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
    private static string Plain(string html) => Cut(Gaps().Replace(WebUtility.HtmlDecode(Tags().Replace(html, " ")), " ").Trim(), 20000);
    private static string Cut(string text, int length) => text.Length <= length ? text : text[..length];

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,80}$")]
    private static partial Regex Token();
    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tags();
    [GeneratedRegex(@"\s+")]
    private static partial Regex Gaps();
}
