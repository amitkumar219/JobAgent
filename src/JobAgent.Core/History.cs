using System.Globalization;

namespace JobAgent.Core;

/// <param name="Start">Year and month, such as "2021-04".</param>
/// <param name="End">Empty for the current job.</param>
public record WorkEntry(string Title, string Company, string Location, string Start, string End, bool Current, string Description);
public record EducationEntry(string School, string Degree, string Field, string StartYear, string EndYear, string Grade);

/// <summary>Answers the questions about one job or one degree. Returns null instead of guessing.</summary>
public static class HistoryAnswers
{
    public const string Yes = "Yes";

    public static string? Find(WorkEntry e, string label)
    {
        var key = AnswerFinder.Simplify(label);
        var value = key switch
        {
            "job title" or "title" or "position" or "role" or "position title" => e.Title,
            "company" or "company name" or "employer" or "employer name" or "organization" => e.Company,
            "location" or "job location" or "work location" => e.Location,
            "role description" or "description" or "job description" or "responsibilities" or "summary" => e.Description,
            "i currently work here" or "currently work here" or "current job" or "i currently work in this role" => e.Current ? Yes : null,
            _ => Start(key) is { } start ? Date(e.Start, start) : End(key) is { } end && !e.Current ? Date(e.End, end) : null,
        };
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    public static string? Find(EducationEntry e, string label)
    {
        var key = AnswerFinder.Simplify(label);
        var value = key switch
        {
            "school" or "school or university" or "university" or "college" or "institution" or "school name" or "institution name" => e.School,
            "degree" or "degree type" or "education level" => e.Degree,
            "field of study" or "major" or "discipline" or "course of study" or "specialization" => e.Field,
            "gpa" or "overall result gpa" or "grade" or "grade average" or "overall result" => e.Grade,
            "first year attended" or "start year" => e.StartYear,
            "last year attended" or "end year" or "graduation year" or "year of graduation" => e.EndYear,
            // Only years are saved for a degree, so a month is left to the user.
            _ => Start(key) is "" or "year" ? e.StartYear : End(key) is "" or "year" ? e.EndYear : null,
        };
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    /// <summary>The part of a start date that is asked for: "", "month" or "year".</summary>
    private static string? Start(string key) => Part(key, "from", "start date", "from date");
    private static string? End(string key) => Part(key, "to", "end date", "to date", "to actual or expected");

    private static string? Part(string key, params string[] names)
    {
        foreach (var name in names)
        {
            if (key == name) return "";
            if (key == name + " month" || key == "start month" && name == "start date" || key == "end month" && name == "end date") return "month";
            if (key == name + " year") return "year";
        }
        return null;
    }

    private static string? Date(string value, string part) =>
        !DateTime.TryParseExact(value, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? null
        : date.ToString(part switch { "month" => "MM", "year" => "yyyy", _ => "MM/yyyy" }, CultureInfo.InvariantCulture);
}
