using System.Text.RegularExpressions;

namespace JobAgent.Core;

/// <summary>
/// Looks for the job's known skill words in the resume. It runs on this computer, is free and sends nothing. It knows only
/// the words in its lists and the user's own skills, so it is rougher than a draft by Claude.
/// </summary>
/// <param name="Score">The share of the job's skill words found in the resume, or null when the job has too few of them.</param>
public record KeywordCheck(int? Score, List<string> Found, List<string> Missing)
{
    private const int MinWords = 3;
    private static readonly Regex General = JobMatcher.AnyOf(
    [
        "accounting", "accounts payable", "accounts receivable", "analytics", "auditing", "bookkeeping", "budgeting", "business analysis",
        "business development", "change management", "cloud computing", "communication", "compliance", "content writing", "copywriting", "crm",
        "customer service", "customer success", "customer support", "cybersecurity", "data analysis", "data engineering", "data entry",
        "data science", "data warehousing", "digital marketing", "erp", "event management", "figma", "financial analysis", "financial reporting",
        "forecasting", "google analytics", "graphic design", "gst", "inventory management", "invoicing", "lead generation", "leadership", "logistics",
        "manual testing", "market research", "negotiation", "networking", "onboarding", "operations", "payroll", "performance testing", "photoshop",
        "powerpoint", "presentation", "problem solving", "process improvement", "procurement", "product management", "project management",
        "quality assurance", "reconciliation", "recruitment", "reporting", "risk management", "sales", "seo", "six sigma", "social media",
        "stakeholder management", "supply chain", "talent acquisition", "tally", "taxation", "teamwork", "technical support", "test automation",
        "training", "troubleshooting", "ui design", "unit testing", "user research", "ux design", "vendor management", "wireframing",
        "design patterns", "distributed systems", "system design", "data structures", "algorithms", "object oriented programming", "web api", "mvc",
        "c#", "c++", "react", "go lang", "spark", "bigquery", "security", "monitoring", "observability", "debugging", "code reviews",
    ]);

    public static KeywordCheck For(string resume, string job, IEnumerable<string> skills)
    {
        var words = new Dictionary<string, string>();
        foreach (var word in ResumeChecker.Tools.Matches(job).Concat(General.Matches(job)).Select(m => m.Value).Concat(skills.Where(s => ResumeChecker.Has(job, s))))
        {
            var key = word.ToLowerInvariant();
            words.TryAdd(key.Length > 3 && key.EndsWith('s') && !key.EndsWith("ss") ? key[..^1] : key, word);
        }
        var found = words.Values.Where(w => ResumeChecker.Has(resume, w)).ToList();
        var missing = words.Values.Except(found).ToList();
        return new(words.Count < MinWords ? null : (int)Math.Round(100.0 * found.Count / words.Count), found, missing);
    }
}
