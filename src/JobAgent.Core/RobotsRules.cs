using System.Text.RegularExpressions;

namespace JobAgent.Core;

/// <summary>What a site's robots.txt allows this app to read. The longest matching rule wins, and a tie is allowed.</summary>
public class RobotsRules
{
    private const string Name = "jobagent";
    private readonly List<(bool Allow, int Length, Regex Path)> _rules = [];
    public List<string> Sitemaps { get; } = [];

    public RobotsRules(string text)
    {
        var groups = new List<(HashSet<string> Agents, List<(bool, string)> Rules)>();
        var inRules = true;
        foreach (var raw in text.Split('\n'))
        {
            var parts = raw.Split('#')[0].Split(':', 2, StringSplitOptions.TrimEntries);
            if (parts.Length < 2) continue;
            var value = parts[1];
            switch (parts[0].ToLowerInvariant())
            {
                case "sitemap": Sitemaps.Add(value); break;
                case "user-agent":
                    if (inRules) groups.Add(([], []));
                    inRules = false;
                    groups[^1].Agents.Add(value.ToLowerInvariant());
                    break;
                case "allow" or "disallow":
                    inRules = true;
                    if (value.Length > 0 && groups.Count > 0) groups[^1].Rules.Add((parts[0].StartsWith("a", StringComparison.OrdinalIgnoreCase), value));
                    break;
            }
        }
        var own = groups.Where(g => g.Agents.Contains(Name)).ToList();
        foreach (var (allow, path) in (own.Count > 0 ? own : groups.Where(g => g.Agents.Contains("*"))).SelectMany(g => g.Rules))
        {
            var pattern = "^" + Regex.Escape(path.TrimEnd('$')).Replace(@"\*", ".*") + (path.EndsWith('$') ? "$" : "");
            _rules.Add((allow, path.Length, new Regex(pattern, RegexOptions.NonBacktracking)));
        }
    }

    public bool Allows(string url)
    {
        var path = new Uri(url).PathAndQuery;
        var best = _rules.Where(r => r.Path.IsMatch(path)).OrderByDescending(r => r.Length).ThenByDescending(r => r.Allow).FirstOrDefault();
        return best.Path is null || best.Allow;
    }
}
