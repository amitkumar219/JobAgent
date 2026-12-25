using System.Text.RegularExpressions;

namespace JobAgent.Core;

/// <summary>
/// Compares the resume with every job text, giving rare words more weight than common ones (TF-IDF and cosine similarity).
/// It runs on this computer and sends nothing.
/// </summary>
public static partial class ResumeFit
{
    public const int MinJobs = 20;
    private const int ShortListing = 200;

    /// <summary>For each job, the share of jobs it is closer to the resume than, from 0 to 1. Null for very short listings.</summary>
    public static double?[] Rank(string resume, IReadOnlyList<string> jobs)
    {
        var result = new double?[jobs.Count];
        var counts = jobs.Select(j => j.Length < ShortListing ? null : Count(j)).ToList();
        var known = counts.Count(c => c is not null);
        if (known < MinJobs) return result;

        var seenIn = new Dictionary<string, int>();
        foreach (var word in counts.Where(c => c is not null).SelectMany(c => c!.Keys)) seenIn[word] = seenIn.GetValueOrDefault(word) + 1;
        double Weight(string word, int count) => (1 + Math.Log(count)) * Math.Log((1.0 + known) / (1 + seenIn.GetValueOrDefault(word)));

        var mine = Count(resume).Where(w => seenIn.ContainsKey(w.Key)).ToDictionary(w => w.Key, w => Weight(w.Key, w.Value));
        var close = new double[jobs.Count];
        for (var i = 0; i < jobs.Count; i++)
        {
            if (counts[i] is not { } job) continue;
            double shared = 0, length = 0;
            foreach (var (word, count) in job)
            {
                var weight = Weight(word, count);
                length += weight * weight;
                shared += weight * mine.GetValueOrDefault(word);
            }
            close[i] = length > 0 ? shared / Math.Sqrt(length) : 0;
        }

        var order = Enumerable.Range(0, jobs.Count).Where(i => counts[i] is not null).Select(i => close[i]).Order().ToArray();
        for (var i = 0; i < jobs.Count; i++)
        {
            if (counts[i] is null) continue;
            var below = Array.FindIndex(order, c => c >= close[i]);
            var upTo = Array.FindLastIndex(order, c => c <= close[i]);
            result[i] = (below + upTo) / 2.0 / (order.Length - 1);
        }
        return result;
    }

    private static Dictionary<string, int> Count(string text)
    {
        var words = new Dictionary<string, int>();
        foreach (Match m in Word().Matches(text.ToLowerInvariant())) words[m.Value] = words.GetValueOrDefault(m.Value) + 1;
        return words;
    }

    [GeneratedRegex(@"\.?\p{L}[\p{L}\p{N}+#]+|\bc\b|\br\b")]
    private static partial Regex Word();
}
