using System.Text.RegularExpressions;

namespace JobAgent.Core;

/// <summary>One career site on Workday, saved as "company.wd5/CareerSite".</summary>
public partial record WorkdayBoard(string Host, string Tenant, string Site)
{
    public string Origin => $"https://{Host}.myworkdayjobs.com";
    public string Feed => $"{Origin}/wday/cxs/{Tenant}/{Site}";
    public string Page => $"{Origin}/{Site}";

    public static WorkdayBoard? Parse(string token) =>
        Token().Match(token) is { Success: true } m ? new(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value) : null;

    [GeneratedRegex(@"^(([a-z0-9_-]{1,40})(?:\.wd\d{1,4})?)/([A-Za-z0-9_-]{1,80})\z")]
    private static partial Regex Token();
}
