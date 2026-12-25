using System.Text.RegularExpressions;

namespace JobAgent.Core;

/// <summary>
/// The standard application form of a job, or null when only the user can open it. It always stays on the job system the company was added with, so a link in a
/// listing can never send the agent to another site.
/// </summary>
public static partial class ApplyAddress
{
    public static string? For(JobSource source, string externalId, string jobUrl)
    {
        if (source.Feed == FeedType.Workday)
            return WorkdayBoard.Parse(source.Token) is { Shared: false } board ? Under($"{board.Page}/job/", jobUrl, "/apply/autofillWithResume") : null;
        if (!Part().IsMatch(source.Token) || !Part().IsMatch(externalId)) return null;
        if (source.Feed == FeedType.SmartRecruiters)
            return Under($"https://jobs.smartrecruiters.com/{source.Token}/", jobUrl, "?oga=true");
        return source.Feed switch
        {
            FeedType.Lever => $"https://jobs.lever.co/{source.Token}/{externalId}/apply",
            FeedType.LeverEu => $"https://jobs.eu.lever.co/{source.Token}/{externalId}/apply",
            FeedType.GreenhouseEu => $"https://job-boards.eu.greenhouse.io/embed/job_app?for={source.Token}&token={externalId}",
            FeedType.Greenhouse => $"https://job-boards.greenhouse.io/embed/job_app?for={source.Token}&token={externalId}",
            FeedType.Ashby => $"https://jobs.ashbyhq.com/{source.Token}/{externalId}/application",
            _ => null,
        };
    }

    private static string? Under(string start, string jobUrl, string end) =>
        Uri.TryCreate(jobUrl, UriKind.Absolute, out var uri) && uri.Query.Length == 0 && uri.Fragment.Length == 0 &&
        uri.AbsoluteUri.Length > start.Length && uri.AbsoluteUri.StartsWith(start, StringComparison.Ordinal) ? uri.AbsoluteUri.TrimEnd('/') + end : null;

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,80}\z")]
    private static partial Regex Part();
}

public static partial class ListChoice
{
    /// <summary>True when a choice in a list says the same as the answer. Never picks something merely similar.</summary>
    public static bool Matches(string choice, string answer, bool isPlace)
    {
        // Country lists on phone fields show "India +91".
        var wanted = AnswerFinder.Simplify(answer);
        if (wanted.Length == 0) return false;
        if (AnswerFinder.Simplify(DialCode().Replace(choice, "")) == wanted) return true;
        if (!isPlace) return false;

        // "Pune, India" also means "Pune, Maharashtra, India".
        string[] a = Parts(answer), c = Parts(choice);
        return a.Length > 1 && c.Length > 1 && a[0] == c[0] && a[^1] == c[^1];
    }

    private static string[] Parts(string place) => place.Split(',').Select(AnswerFinder.Simplify).Where(p => p.Length > 0).ToArray();

    [GeneratedRegex(@"\s*\+[\d\s-]+$")]
    private static partial Regex DialCode();
}