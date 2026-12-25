using System.Text.RegularExpressions;

namespace JobAgent.Core;

/// <summary>
/// One career site on Workday, saved as "company.wd5/CareerSite". Some companies share the address wd5.myworkdaysite.com,
/// and these are saved as "wd5:company/CareerSite".
/// </summary>
public partial record WorkdayBoard(string Host, string Tenant, string Site, bool Shared = false)
{
    public string Origin => $"https://{Host}.{(Shared ? "myworkdaysite" : "myworkdayjobs")}.com";
    public string Feed => $"{Origin}/wday/cxs/{Tenant}/{Site}";
    public string Page => Shared ? $"{Origin}/recruiting/{Tenant}/{Site}" : $"{Origin}/{Site}";

    public static WorkdayBoard? Parse(string token) =>
        Token().Match(token) is { Success: true } m ? new(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value)
        : SharedToken().Match(token) is { Success: true } s ? new(s.Groups[1].Value, s.Groups[2].Value, s.Groups[3].Value, true) : null;

    [GeneratedRegex(@"^(([a-z0-9_-]{1,40})(?:\.wd\d{1,4})?)/([A-Za-z0-9_-]{1,80})\z")]
    private static partial Regex Token();
    [GeneratedRegex(@"^(wd\d{1,4}):([a-z0-9_-]{1,40})/([A-Za-z0-9_-]{1,80})\z")]
    private static partial Regex SharedToken();
}
