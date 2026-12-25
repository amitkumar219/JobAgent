using System.Text.RegularExpressions;

namespace JobAgent.Core;

/// <summary>
/// The standard application form of a job. It is built from the company's feed, never from a link in the listing,
/// so the agent opens only jobs.lever.co and job-boards.greenhouse.io.
/// </summary>
public static partial class ApplyAddress
{
    public static string? For(JobSource source, string externalId)
    {
        if (!Part().IsMatch(source.Token) || !Part().IsMatch(externalId)) return null;
        return source.Feed switch
        {
            FeedType.Lever => $"https://jobs.lever.co/{source.Token}/{externalId}/apply",
            FeedType.Greenhouse => $"https://job-boards.greenhouse.io/embed/job_app?for={source.Token}&token={externalId}",
            _ => null,
        };
    }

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