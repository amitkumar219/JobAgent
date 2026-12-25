using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace JobAgent.Core;

public class UserProfile
{
    public int Id { get; set; } = 1;
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string Email { get; set; } = "";
    public string Phone { get; set; } = "";
    public string City { get; set; } = "";
    public string Country { get; set; } = "";
    public string CurrentTitle { get; set; } = "";
    public string CurrentCompany { get; set; } = "";
    public string YearsExperience { get; set; } = "";
    public string Address { get; set; } = "";
    public string State { get; set; } = "";
    public string PostalCode { get; set; } = "";
    public string LinkedIn { get; set; } = "";
    public string Website { get; set; } = "";
    /// <summary>Jobs and degrees, newest first, kept as JSON because they are always read and saved together.</summary>
    public string WorkJson { get; set; } = "[]";
    public string EducationJson { get; set; } = "[]";
    public List<WorkEntry> Work => JsonSerializer.Deserialize<List<WorkEntry>>(WorkJson)!;
    public List<EducationEntry> Education => JsonSerializer.Deserialize<List<EducationEntry>>(EducationJson)!;
    public string? ResumeName { get; set; }
    public byte[]? ResumeFile { get; set; }
}

public class SavedAnswer
{
    public int Id { get; set; }
    public required string Question { get; set; }
    /// <summary>The question in simple form, so small differences in punctuation still match.</summary>
    public required string QuestionKey { get; set; }
    public required string Answer { get; set; }
}

/// <summary>Finds an answer the user really gave. Returns null instead of guessing.</summary>
public static partial class AnswerFinder
{
    private static readonly (string Name, Func<UserProfile, string> Value, string[] Labels)[] Known =
    [
        ("firstname", p => p.FirstName, ["first name", "given name", "given name s", "legal first name"]),
        ("lastname", p => p.LastName, ["last name", "family name", "surname", "legal last name"]),
        ("", p => $"{p.FirstName} {p.LastName}".Trim(), ["name", "full name", "your name"]),
        ("", p => p.Email, ["email", "email address", "your email"]),
        ("phonenumber", p => p.Phone, ["phone", "phone number", "mobile", "mobile number"]),
        ("city", p => p.City, ["city", "current city"]),
        ("", p => p.City.Length > 0 && p.Country.Length > 0 ? $"{p.City}, {p.Country}" : "", ["current location", "location city"]),
        ("", p => p.Country, ["country", "country region", "please select the country where you currently reside"]),
        ("jobtitle", p => p.CurrentTitle, ["job title", "current job title", "current title", "what is your current job title", "what is your current or previous job title"]),
        ("", p => p.CurrentCompany, ["company", "current company", "current employer", "what is the name of your current employer", "who is your current or previous employer"]),
        ("", p => p.YearsExperience, ["years of experience", "total years of experience", "total experience in years"]),
        ("addressline1", p => p.Address, ["address", "address line 1", "street address", "current address"]),
        ("countryregion", p => p.State, ["state", "province", "state province", "state or province"]),
        ("postalcode", p => p.PostalCode, ["postal code", "zip code", "zip", "pin code", "pincode", "zip postal code"]),
        ("", p => p.LinkedIn, ["linkedin", "linkedin url", "linkedin profile", "linkedin profile url"]),
        ("", p => p.Website, ["website", "personal website", "website url", "portfolio", "portfolio url", "other website"]),
        ("", p => p.Website.Contains("github.com", StringComparison.OrdinalIgnoreCase) ? p.Website : "", ["github", "github url", "github profile"]),
        ("", p => Latest(p, "School"), ["school", "university", "school or university", "college"]),
        ("", p => Latest(p, "Degree"), ["degree", "highest degree"]),
        ("", p => Latest(p, "Major"), ["discipline", "field of study", "major"]),
    ];

    private static string Latest(UserProfile p, string what) => p.Education is [var e, ..] ? HistoryAnswers.Find(e, what) ?? "" : "";

    /// <summary>The answer the user saved for exactly this question.</summary>
    public static string? Saved(string label, IEnumerable<SavedAnswer> answers)
    {
        var key = Simplify(label);
        return key.Length == 0 ? null : answers.FirstOrDefault(a => a.QuestionKey == key)?.Answer;
    }

    public static bool IsYes(string answer) => Simplify(answer) is "yes" or "i agree" or "agree" or "i accept" or "accept" or "true";

    public static string? Find(string label, string fieldId, UserProfile profile, IEnumerable<SavedAnswer> answers)
    {
        var key = Simplify(label);
        var saved = answers.FirstOrDefault(a => a.QuestionKey == key);
        if (saved is not null) return saved.Answer;
        if (IsSensitive(label)) return null;

        // Field names look like "legalNameSection_firstName"; only the last part says what the field is.
        var id = Simplify(fieldId.Split("--")[^1].Split('_')[^1]).Replace(" ", "");
        var known = Known.FirstOrDefault(k => k.Labels.Contains(key));
        if (known.Value is null && key.Length == 0) known = Known.FirstOrDefault(k => k.Name.Length > 0 && k.Name == id);
        var value = known.Value?.Invoke(profile);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    /// <summary>Topics that are never filled from the profile, only from an answer saved for that exact question.</summary>
    public static bool IsSensitive(string text) => Sensitive().IsMatch(text);

    public static string Simplify(string text)
    {
        var result = new StringBuilder();
        foreach (var c in text.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c)) result.Append(c);
            else if (result.Length > 0 && result[^1] != ' ') result.Append(' ');
        }
        return result.ToString().Trim();
    }

    [GeneratedRegex(@"salary|compensation|\bctc\b|expected pay|visa|sponsor|authori[sz]|work permit|criminal|convict|disab|gender|\bsex\b|\brace\b|ethnic|religio|caste|veteran|marital|pregnan|birth|aadhaar|\bpan\b|passport|declar|certif|\bagree|consent",
        RegexOptions.IgnoreCase)]
    private static partial Regex Sensitive();
}
