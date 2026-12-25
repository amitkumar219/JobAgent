using System.Text.RegularExpressions;

namespace JobAgent.Core;

/// <summary>A resume draft for one job. The user must approve it before a file can be made.</summary>
public class TailoredResume
{
    public int Id { get; set; }
    public int JobId { get; set; }
    public Job? Job { get; set; }
    public required string ResumeName { get; set; }
    public required string DraftJson { get; set; }
    public decimal CostUsd { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
}

// What the AI returns. Every item names the resume lines it came from, counted from 1.
public record AiBullet(string Text, int[] Lines);
public record AiEntry(string Title, string Details, int[] Lines, AiBullet[] Bullets);
public record AiSection(string Heading, AiEntry[] Entries);
public record AiRequirement(string Text, string[] Keywords, bool MustHave, int[] Lines);
public record AiDraft(AiBullet Summary, string[] Skills, AiSection[] Sections, AiRequirement[] Requirements);

// What the user reviews, after the checks.
public class DraftText
{
    public required string Id { get; set; }
    public required string Text { get; set; }
    public required string Original { get; set; }
    public bool UseOriginal { get; set; }
    /// <summary>Why the AI wording was not used.</summary>
    public string? Note { get; set; }
    /// <summary>Words that are not in the user's own text. They may be fine, so the user decides.</summary>
    public List<string> NewWords { get; set; } = [];
    /// <summary>Wording the user typed. An empty text leaves the line out.</summary>
    public string? Edited { get; set; }
    public string Final => Edited ?? (UseOriginal ? Original : Text);
}
public record DraftEntry(string Title, string Details, List<DraftText> Bullets);
public record DraftSection(string Heading, List<DraftEntry> Entries);
public record DraftRequirement(string Text, bool MustHave, string? Evidence);
public record ResumeDraft(
    DraftText? Summary, List<string> Skills, List<DraftSection> Sections, List<DraftRequirement> Requirements,
    List<string> LeftOut, List<string> Rejected, int KeywordsTotal, int KeywordsBefore, int KeywordsAfter);

/// <summary>Resume lines with contact and personal details taken out, so they are not sent to the AI service.</summary>
public partial class PrivateResume
{
    private readonly Dictionary<string, string> _hidden = [];
    public List<string> Lines { get; } = [];
    public List<string> PersonalLines { get; } = [];
    public IEnumerable<string> ProfileLinks => _hidden.Values.Where(v =>
        v.Contains("linkedin.com/", StringComparison.OrdinalIgnoreCase) || v.Contains("github.com/", StringComparison.OrdinalIgnoreCase)).Distinct();

    public PrivateResume(string text, UserProfile profile)
    {
        var name = NamePattern(profile);
        var valueNext = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = Spaces().Replace(raw, " ").Trim();
            if (line.Length == 0) continue;
            // Some resumes put "Date of Birth" and its value in two table cells, which are read as two lines.
            var isValue = valueNext && line.Length < 80;
            valueNext = !isValue && LabelOnly().IsMatch(line);
            if (isValue || valueNext) { PersonalLines.Add(line); continue; }
            line = CutPersonal(line);
            if (line.Length == 0) continue;
            line = Email().Replace(line, m => Hide("email", m.Value));
            line = Link().Replace(line, m => Hide("link", m.Value));
            line = Phone().Replace(line, m => LooksLikePhone(m.Value) ? Hide("phone", m.Value) : m.Value);
            if (name is not null) line = name.Replace(line, m => Hide("name", m.Value));
            Lines.Add(line);
        }
    }

    /// <summary>Takes personal details out of a line and keeps the rest, for example "Pune | DOB: 1 Jan 1990".</summary>
    private string CutPersonal(string line)
    {
        var parts = line.Split('|', ';', '•');
        var changed = false;
        for (var i = 0; i < parts.Length; i++)
        {
            var match = PersonalStart().Match(parts[i]);
            if (!match.Success) match = PersonalInside().Match(parts[i]);
            if (!match.Success) continue;
            PersonalLines.Add(parts[i][match.Index..].Trim());
            parts[i] = parts[i][..match.Index].TrimEnd(' ', ',', '-', '(');
            changed = true;
        }
        return changed ? string.Join(" | ", parts.Select(p => p.Trim()).Where(p => p.Length > 0)) : line;
    }

    /// <summary>The full name in any case, with or without middle names, and each part of it when written as a name.</summary>
    private static Regex? NamePattern(UserProfile profile)
    {
        string first = profile.FirstName.Trim(), last = profile.LastName.Trim();
        var patterns = new List<string>();
        if (first.Length > 0 && last.Length > 0)
        {
            var (f, l) = (Regex.Escape(first), Regex.Escape(last));
            patterns.Add($@"(?i:\b{f}(?:\s+[\p{{L}}.'’-]+){{0,2}}\s+{l}\b)");
            patterns.Add($@"(?i:\b{l},?\s+{f}\b(?:\s+\p{{L}}\b\.?)?)");
        }
        foreach (var part in $"{first} {last}".Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(p => p.Length > 2))
        {
            var written = char.ToUpperInvariant(part[0]) + part[1..].ToLowerInvariant();
            patterns.Add($@"\b(?:{Regex.Escape(written)}|{Regex.Escape(part.ToUpperInvariant())}|{Regex.Escape(part)})\b");
        }
        return patterns.Count == 0 ? null : new Regex(string.Join('|', patterns));
    }

    public string Restore(string text) => Hidden().Replace(text, m => _hidden.GetValueOrDefault(m.Value, m.Value));
    /// <summary>True for a line that is mostly contact details.</summary>
    public static bool IsContact(string text) =>
        Hidden().IsMatch(text) && AnswerFinder.Simplify(Hidden().Replace(text, " ")).Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 6;

    private string Hide(string kind, string value)
    {
        var key = $"[{kind}{_hidden.Count + 1}]";
        _hidden[key] = value;
        return key;
    }

    // Date ranges such as "01.2019 - 03.2023" also have many digits.
    private static bool LooksLikePhone(string text) => text.Count(char.IsDigit) is >= 10 and <= 15 && YearNumber().Count(text) < 2;

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"[\w.+-]+@[\w-]+(\.[\w-]+)+")] private static partial Regex Email();
    [GeneratedRegex(@"(https?://|www\.|(?<![\w.])(linkedin|github)\.com/)[^\s|,;)]+", RegexOptions.IgnoreCase)] private static partial Regex Link();
    [GeneratedRegex(@"\+?\(?\d[\d\s().-]{8,}\d")] private static partial Regex Phone();
    [GeneratedRegex(@"(?<!\d)(19|20)\d\d(?!\d)")] private static partial Regex YearNumber();
    [GeneratedRegex(@"\[(email|link|phone|name)\d+\]")] private static partial Regex Hidden();
    private const string Labels = @"date of birth|d\.?o\.?b\b\.?|birth ?date|(father|mother|spouse|husband|wife)(['’]?s)?( name)?|marital status|gender|sex|religion|caste|nationality|passport( no| number)?\.?|pan( no| number| card)?\.?|aadha?ar( no| number| card)?\.?|((permanent|current|present|residential|home|postal) )?address";
    // Clear labels need no colon. The others do, so that work such as "Passport verification system" is kept.
    [GeneratedRegex(@"^\W*(date of birth|d\.?o\.?b\b|birth ?date|born on|(father|mother|spouse|husband|wife)['’]?s name|marital status|passport (no|number)\b|pan (no|number|card)\b|aadha?ar (no|number|card)\b|(gender|sex|religion|caste|nationality)\s+\w+\W*$|(" + Labels + @")\s*[:–-]\s)", RegexOptions.IgnoreCase)]
    private static partial Regex PersonalStart();
    [GeneratedRegex(@"\b(date of birth|d\.?o\.?b\b|(" + Labels + @")\s*:)", RegexOptions.IgnoreCase)]
    private static partial Regex PersonalInside();
    [GeneratedRegex(@"^\W*(" + Labels + @")\W*$", RegexOptions.IgnoreCase)]
    private static partial Regex LabelOnly();
}

/// <summary>
/// Compares the AI draft with the real resume. Wording that adds a number, name or skill the resume does not have is
/// replaced by the user's own words. It cannot catch every exaggeration, so the user still reviews each change.
/// </summary>
public static partial class ResumeChecker
{
    private static readonly HashSet<string> Headings = new(StringComparer.OrdinalIgnoreCase)
    {
        "Experience", "Work Experience", "Professional Experience", "Projects", "Education", "Certifications", "Achievements",
        "Awards", "Languages", "Publications", "Training", "Volunteering", "Other",
    };
    private static readonly HashSet<string> NumberWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve", "twenty", "thirty", "forty",
        "fifty", "dozen", "dozens", "hundred", "hundreds", "thousand", "thousands", "lakh", "lakhs", "crore", "crores", "million",
        "millions", "billion", "billions", "half", "double", "doubled", "triple", "tripled",
    };
    /// <summary>Words that claim more responsibility or skill. They are allowed only when the user wrote them.</summary>
    private static readonly HashSet<string> StrongWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "led", "lead", "leading", "headed", "managed", "managing", "directed", "spearheaded", "owned", "architected", "supervised",
        "mentored", "founded", "pioneered", "expert", "expertise", "certified", "extensive", "proven", "award-winning",
    };

    /// <summary>Tools that are often written in small letters. Ordinary words such as "go" and "spring" are left out.</summary>
    internal static readonly Regex Tools = JobMatcher.AnyOf(
    [
        "kafka", "kubernetes", "docker", "terraform", "ansible", "jenkins", "microservice", "microservices", "graphql", "rest api", "rest apis",
        "grpc", "rabbitmq", "redis", "mongodb", "postgresql", "postgres", "mysql", "oracle", "cassandra", "dynamodb", "elasticsearch",
        "snowflake", "databricks", "hadoop", "airflow", "azure", "aws", "gcp", "google cloud", "serverless", "lambda", "python", "java",
        "javascript", "typescript", "golang", "kotlin", "scala", "ruby", "php", "angular", "vue", "next.js", "node.js", "nodejs", "django",
        "flask", "fastapi", "laravel", "blazor", "asp.net", ".net", "entity framework", "linq", "xamarin", "flutter", "react native", "redux",
        "html", "css", "git", "github", "gitlab", "devops", "ci/cd", "linux", "machine learning", "deep learning", "artificial intelligence",
        "generative ai", "llm", "llms", "nlp", "tensorflow", "pytorch", "pandas", "power bi", "tableau", "excel", "sap", "salesforce",
        "selenium", "playwright", "cypress", "agile", "scrum", "kanban", "jira", "oauth", "sql", "nosql", "etl", "blockchain",
    ]);
    private static readonly HashSet<string> PlainWords =
        ["with", "from", "that", "this", "these", "those", "used", "using", "into", "across", "their", "which", "also", "over", "both", "such", "more", "than", "have", "been", "were", "while", "through", "including", "within"];

    public static ResumeDraft Check(AiDraft ai, PrivateResume resume, string jobText)
    {
        var lines = resume.Lines;
        var all = string.Join('\n', lines);
        var rejected = new List<string>();
        var used = new HashSet<int>();
        var nextId = 0;

        var keywords = ai.Requirements.SelectMany(r => r.Keywords).Select(k => k.Trim())
            .Where(k => k.Length is > 0 and <= 60 && Has(jobText, k)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var notInResume = keywords.Where(k => !Has(all, k)).ToList();

        int[] Valid(int[] numbers) => numbers.Where(n => n >= 1 && n <= lines.Count).Distinct().Order().ToArray();
        string Source(int[] numbers) => string.Join(' ', numbers.Select(n => Glyph().Replace(lines[n - 1], "")));

        DraftText Text(string text, int[] numbers, string checkedAgainst)
        {
            text = text.Trim();
            var original = Source(numbers);
            var added = Added(text, checkedAgainst, notInResume);
            used.UnionWith(numbers);
            return new DraftText
            {
                Id = $"t{++nextId}",
                Text = resume.Restore(text),
                Original = resume.Restore(original),
                UseOriginal = added is not null,
                Note = added is null ? null : $"Your own wording was kept, because the new one added \"{added}\".",
                NewWords = added is null ? NewWords(text, checkedAgainst) : [],
            };
        }

        DraftText? summary = null;
        if (!string.IsNullOrWhiteSpace(ai.Summary.Text))
        {
            summary = Text(ai.Summary.Text, Valid(ai.Summary.Lines), all);
            // A summary written from the whole resume may have no original to go back to.
            if (summary.UseOriginal && summary.Original.Length == 0)
            {
                rejected.Add($"Summary: {summary.Text}");
                summary = null;
            }
        }

        var skills = new List<string>();
        foreach (var skill in ai.Skills.Select(s => s.Trim()).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
            (Has(all, skill) ? skills : rejected).Add(resume.Restore(skill));

        // An entry owns the lines from its title to the next title, so work cannot move to another employer.
        var starts = ai.Sections.SelectMany(s => s.Entries).Select(e => Valid(e.Lines)).Where(l => l.Length > 0).Select(l => l[0]).ToList();
        var sections = new List<DraftSection>();
        foreach (var section in ai.Sections)
        {
            var entries = new List<DraftEntry>();
            foreach (var entry in section.Entries)
            {
                var own = Valid(entry.Lines);
                if (own.Length == 0) { rejected.Add(resume.Restore($"{entry.Title} {entry.Details}".Trim())); continue; }
                var heading = Source(own);
                var (title, details) = AllWordsIn($"{entry.Title} {entry.Details}", heading) ? (entry.Title.Trim(), entry.Details.Trim()) : (heading, "");
                used.UnionWith(own);
                var end = starts.Where(s => s > own[0]).DefaultIfEmpty(int.MaxValue).Min();
                var bullets = new List<DraftText>();
                foreach (var bullet in entry.Bullets.Where(b => !string.IsNullOrWhiteSpace(b.Text)))
                {
                    var from = Valid(bullet.Lines);
                    if (from.Length == 0 || from.Any(n => n < own[0] || n >= end)) { rejected.Add(resume.Restore(bullet.Text)); continue; }
                    bullets.Add(Text(bullet.Text, from, $"{Source(from)}\n{heading}"));
                }
                entries.Add(new(resume.Restore(title), resume.Restore(details), bullets));
            }
            var name = section.Heading.Trim();
            if (entries.Count > 0) sections.Add(new(Headings.Contains(name) || Has(all, name) ? name : "Other", entries));
        }

        var requirements = ai.Requirements.Select(r => (r, from: Valid(r.Lines)))
            .Select(x => new DraftRequirement(x.r.Text, x.r.MustHave, x.from.Length == 0 ? null : resume.Restore(Source(x.from)))).ToList();

        var leftOut = LeftOut(lines, used, skills, sections.Select(s => s.Heading)).Concat(resume.PersonalLines).ToList();
        var draft = new ResumeDraft(summary, skills, sections, requirements, leftOut, rejected, keywords.Count, keywords.Count - notInResume.Count, 0);
        var result = string.Join('\n', AllText(draft));
        return draft with { KeywordsAfter = keywords.Count(k => Has(result, k)) };
    }

    public static IEnumerable<DraftText> Texts(ResumeDraft d) =>
        (d.Summary is null ? [] : new[] { d.Summary }).Concat(d.Sections.SelectMany(s => s.Entries).SelectMany(e => e.Bullets));

    private static IEnumerable<string> AllText(ResumeDraft d) =>
        d.Skills.Concat(d.Sections.SelectMany(s => s.Entries).SelectMany(e => new[] { e.Title, e.Details })).Concat(Texts(d).Select(t => t.Final));

    /// <summary>The first number, name or skill in the text that the source does not have, or null.</summary>
    private static string? Added(string text, string source, List<string> notInResume)
    {
        if (notInResume.Find(k => Has(text, k)) is { } keyword) return keyword;

        foreach (Match m in Tools.Matches(text))
            if (!Has(source, m.Value)) return m.Value;

        var known = Numbers().Matches(source).Select(m => Number(m.Value)).ToHashSet();
        foreach (Match m in Numbers().Matches(text))
            if (!known.Contains(Number(m.Value))) return m.Value.Trim();

        foreach (Match m in Words().Matches(text))
        {
            var word = m.Value.TrimEnd('.', '-', '/');
            var before = text[..m.Index].TrimEnd();
            var startsSentence = before.Length == 0 || before[^1] is '.' or ':' or '!';
            var isName = word.Skip(startsSentence ? 1 : 0).Any(char.IsUpper) || word.Any(c => c is '#' or '+');
            if ((isName || NumberWords.Contains(word) || StrongWords.Contains(word)) && !Has(source, word)) return word;
        }
        return null;
    }

    private static List<string> NewWords(string text, string source)
    {
        // The first letters are enough to see that "improving" and "improved" are the same word.
        static string Stem(string word) => word[..Math.Min(word.Length, 5)];
        var known = AnswerFinder.Simplify(source).Split(' ').Select(Stem).ToHashSet();
        return AnswerFinder.Simplify(text).Split(' ')
            .Where(w => w.Length > 3 && !w.Any(char.IsDigit) && !PlainWords.Contains(w) && !known.Contains(Stem(w))).Distinct().ToList();
    }

    private static bool AllWordsIn(string text, string source)
    {
        var known = AnswerFinder.Simplify(source).Split(' ').ToHashSet();
        return AnswerFinder.Simplify(text).Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } words && words.All(known.Contains);
    }

    private static IEnumerable<string> LeftOut(List<string> lines, HashSet<int> used, List<string> skills, IEnumerable<string> headings)
    {
        var known = headings.Concat(skills).Select(AnswerFinder.Simplify).ToHashSet();
        for (var i = 0; i < lines.Count; i++)
        {
            // Contact details come from the saved profile, and headings carry no facts.
            if (used.Contains(i + 1) || PrivateResume.IsContact(lines[i])) continue;
            var text = Glyph().Replace(lines[i], "");
            if (known.Contains(AnswerFinder.Simplify(text)) || HeadingLine().IsMatch(text)) continue;
            var parts = text.Split([',', ';', '|', ':', '•', '·'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var missing = parts.Where(p => !known.Contains(AnswerFinder.Simplify(p))).ToList();
            // In a list of skills, only the missing ones matter.
            if (parts.Length > 1 && missing.Count < parts.Length)
            {
                if (text.Contains(':')) missing.Remove(parts[0]);
                if (missing.Count > 0) yield return string.Join(", ", missing);
            }
            else yield return text;
        }
    }

    /// <summary>Finds a whole word. "API" and "APIs" count as the same.</summary>
    internal static bool Has(string text, string term)
    {
        if (term.Length == 0) return false;
        string[] forms = term.Length < 3 || !char.IsLetter(term[^1]) ? [term]
            : term[^1] is 's' or 'S' ? term.Length > 3 ? [term, term[..^1]] : [term] : [term, term + "s"];
        return JobMatcher.AnyOf(forms).IsMatch(text);
    }

    private static string Number(string value) => value.Replace(",", "").Replace(" ", "").TrimEnd('.');

    [GeneratedRegex(@"^[\s•●▪■◦○\u2022\uf0b7*–—-]+")] private static partial Regex Glyph();
    [GeneratedRegex(@"\d[\d.,]*(\s?%)?")] private static partial Regex Numbers();
    [GeneratedRegex(@"\.?[\p{L}\p{N}][\p{L}\p{N}+#./-]*")] private static partial Regex Words();
    [GeneratedRegex(@"^((professional|work|career|technical|key|core|academic|personal)\s+)?(summary|profile|objective|skills|experience|projects?|education|certifications?|achievements|qualifications?|details)\s*:?$", RegexOptions.IgnoreCase)]
    private static partial Regex HeadingLine();
}
