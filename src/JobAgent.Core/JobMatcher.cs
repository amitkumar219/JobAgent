using System.Globalization;
using System.Text.RegularExpressions;

namespace JobAgent.Core;

/// <param name="Limit">The highest score this job can reach, whatever else speaks for it.</param>
public record MatchResult(int Score, string Reasons, int Limit = 100);

/// <summary>
/// Scores a job against the user's search. Place and excluded words are strict; title counts for 40 points,
/// skills for 40 and experience for 20. Parts the user left blank are not counted.
/// </summary>
public partial class JobMatcher
{
    private const int ShortListing = 200;
    /// <summary>The highest score for a full listing that mentions none of the user's skills.</summary>
    private const int NoSkillLimit = 50;
    private static readonly (string From, string To)[] SamePlaces =
    [
        ("bangalore", "bengaluru"), ("gurgaon", "gurugram"), ("bombay", "mumbai"), ("madras", "chennai"),
        ("calcutta", "kolkata"), ("new delhi", "delhi"),
    ];
    private static readonly Regex IndianPlaces = AnyOf(
    [
        "india", "bengaluru", "hyderabad", "pune", "mumbai", "delhi", "gurugram", "noida", "chennai", "kolkata", "ahmedabad",
        "jaipur", "kochi", "indore", "coimbatore", "chandigarh", "thiruvananthapuram", "lucknow", "nagpur", "vadodara", "mysuru",
    ]);

    private readonly List<string[]> _titles;
    private readonly List<(string Name, Regex Pattern)> _skills;
    private readonly List<string> _places;
    private readonly Regex? _placePattern;
    private readonly Regex? _exclude;
    private readonly int? _years;

    public JobMatcher(SearchPreferences search)
    {
        _titles = Split(search.Titles).Select(TitleWords).Where(w => w.Length > 0).ToList();
        _skills = Split(search.Skills).Select(s => (s, AnyOf([s]))).ToList();
        _places = Split(search.Locations).Select(Place).ToList();
        _placePattern = _places.Count > 0 ? AnyOf(_places) : null;
        var exclude = Split(search.ExcludeWords);
        _exclude = exclude.Count > 0 ? AnyOf(exclude) : null;
        _years = search.YearsExperience;
    }

    /// <summary>The place to search for on sites that cannot be read as a whole.</summary>
    public string SearchPlace =>
        _places.Any(p => p.Contains("india") || IndianPlaces.IsMatch(p)) ? "India" : _places.Find(p => !RemoteWord().IsMatch(p)) ?? "";

    /// <summary>A quick check on a list entry, before its full text is read.</summary>
    public bool MayMatch(string title, string location)
    {
        if (_titles.Count == 0 || _exclude?.IsMatch(title) == true) return false;
        var words = TitleWords(title).ToHashSet();
        return _titles.Any(wanted => wanted.Count(words.Contains) * 2 >= wanted.Length)
            && (location.Length == 0 || SeveralPlaces().IsMatch(location) || IsOpenRemote(location) || PlaceMatches(location));
    }

    public MatchResult? Match(string title, string location, string description)    {
        if (_titles.Count == 0 || _exclude?.IsMatch(title) == true) return null;
        var remote = IsOpenRemote(location);
        if (!remote && !PlaceMatches(location)) return null;

        var words = TitleWords(title).ToHashSet();
        var titlePart = _titles.Max(wanted => wanted.Count(words.Contains) / (double)wanted.Length);
        if (titlePart == 0) return null;
        double earned = titlePart == 1 ? 40 : 30 * titlePart, available = 40;
        var reasons = new List<string> { titlePart == 1 ? "Title matches" : "Title partly matches" };
        if (remote && _placePattern is not null) reasons.Add("Remote, so check which countries are allowed");

        var limit = 100;
        if (_skills.Count > 0)
        {
            var text = $"{title}\n{description}";
            var found = _skills.Where(s => s.Pattern.IsMatch(text)).Select(s => s.Name).ToList();
            available += 40;
            if (found.Count == 0 && description.Length < ShortListing)
            {
                earned += 20;
                reasons.Add("The listing has too little text to check skills");
            }
            else
            {
                earned += 40.0 * found.Count / _skills.Count;
                if (found.Count > 0) reasons.Add($"Has {string.Join(", ", found)}");
                else limit = NoSkillLimit;
                var missing = _skills.Select(s => s.Name).Except(found).ToList();
                if (missing.Count > 0) reasons.Add($"Does not mention {string.Join(", ", missing)}");
            }
        }

        if (_years is { } years)
        {
            available += 20;
            if (RequiredYears(description) is not { } need)
            {
                earned += 10;
                reasons.Add("Experience not stated");
            }
            else
            {
                var fits = years >= need.Min && years <= (need.Max ?? need.Min + 5);
                earned += fits ? 20 : years == need.Min - 1 ? 10 : 0;
                var range = need.Max is null ? $"{need.Min}+" : $"{need.Min}-{need.Max}";
                reasons.Add($"Asks for {range} years{(fits ? "" : $", you have {years}")}");
            }
        }
        return new(Math.Min(limit, (int)Math.Round(100 * earned / available)), string.Join(". ", reasons) + ".", limit);
    }

    /// <summary>The first "N years" that is clearly about experience.</summary>
    public static (int Min, int? Max)? RequiredYears(string text)
    {
        foreach (Match m in Years().Matches(text))
        {
            // Look only inside the same sentence, so "10 years in business. ..." is not read as experience.
            var before = text[Math.Max(0, m.Index - 40)..m.Index].Split('.', '\n')[^1];
            var end = m.Index + m.Length;
            var near = before + " " + text[end..Math.Min(text.Length, end + 80)].Split('.', '\n')[0];
            if (!near.Contains("experience", StringComparison.OrdinalIgnoreCase)) continue;
            var min = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            int? max = m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : null;
            if (min <= 20 && (max is null || max >= min)) return (min, max);
        }
        return null;
    }

    public static List<string> Split(string list) =>
        list.Split([',', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private bool PlaceMatches(string location)
    {
        if (_placePattern is null) return true;
        var place = Place(location);
        return _placePattern.IsMatch(place) || (_places.Contains("india") && IndianPlaces.IsMatch(place));
    }

    /// <summary>True for "Remote" with no country, or with Asia. "Remote - US" is not open to everyone.</summary>
    private static bool IsOpenRemote(string location) =>
        RemoteWord().IsMatch(location) && !OtherWord().IsMatch(RemoteWord().Replace(location, " "));

    private static string Place(string text)
    {
        var place = text.ToLowerInvariant();
        foreach (var (from, to) in SamePlaces) place = place.Replace(from, to);
        return place;
    }

    private static string[] TitleWords(string title) =>
        TitleWord().Matches(title.ToLowerInvariant()).Select(m => m.Value switch
        {
            "developer" or "programmer" or "engineers" or "developers" => "engineer",
            "sr" => "senior",
            "jr" => "junior",
            var word => word,
        }).Distinct().ToArray();

    // Whole words only, so "Java" does not match "JavaScript" and "C" does not match "C#". ".NET" still matches "ASP.NET".
    internal static Regex AnyOf(IEnumerable<string> terms) => new(
        string.Join('|', terms.Select(t =>
            (char.IsLetterOrDigit(t[0]) ? @"(?<![\p{L}\p{N}])" : "") + Regex.Escape(t) + @"(?![\p{L}\p{N}+#])")),
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    [GeneratedRegex(@"\b(remote|work from home|wfh)\b", RegexOptions.IgnoreCase)]
    private static partial Regex RemoteWord();
    [GeneratedRegex(@"\b(?!(?:fully|only|first|anywhere|worldwide|global|globally|asia|pacific|apac|position|job|or|in)\b)\p{L}+", RegexOptions.IgnoreCase)]
    private static partial Regex OtherWord();
    [GeneratedRegex(@"^\d+ locations$", RegexOptions.IgnoreCase)]
    private static partial Regex SeveralPlaces();
    [GeneratedRegex(@"\.?[\p{L}\p{N}][\p{L}\p{N}+#]*")]
    private static partial Regex TitleWord();
    [GeneratedRegex(@"(?<!\d)(\d{1,2})\s*\+?\s*(?:(?:-|–|—|to)\s*(\d{1,2})\s*\+?\s*)?(?:years|year|yrs)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Years();
}
