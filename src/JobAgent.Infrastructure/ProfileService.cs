using System.Text.Json;
using System.Text.RegularExpressions;
using JobAgent.Core;
using Microsoft.EntityFrameworkCore;

namespace JobAgent.Infrastructure;

public record ProfileDetails(
    string? FirstName, string? LastName, string? Email, string? Phone, string? City, string? Country,
    string? CurrentTitle, string? CurrentCompany, string? YearsExperience, string? ResumeName,
    string? Address = null, string? State = null, string? PostalCode = null, string? LinkedIn = null, string? Website = null,
    List<WorkEntry>? Work = null, List<EducationEntry>? Education = null);

public partial class ProfileService(JobAgentDb db)
{
    public const int MaxResumeBytes = 5 * 1024 * 1024;

    private const int MaxEntries = 10;

    public async Task<ProfileDetails> GetAsync(CancellationToken ct = default)
    {
        var p = await db.Profiles.AsNoTracking().SingleAsync(ct);
        return new(p.FirstName, p.LastName, p.Email, p.Phone, p.City, p.Country, p.CurrentTitle, p.CurrentCompany, p.YearsExperience,
            p.ResumeName, p.Address, p.State, p.PostalCode, p.LinkedIn, p.Website, p.Work, p.Education);
    }

    public async Task<ProfileDetails> SaveAsync(ProfileDetails d, CancellationToken ct = default)
    {
        var p = await db.Profiles.SingleAsync(ct);
        p.FirstName = Clean(d.FirstName);
        p.LastName = Clean(d.LastName);
        p.Email = Clean(d.Email);
        p.Phone = Clean(d.Phone);
        p.City = Clean(d.City);
        p.Country = Clean(d.Country);
        p.CurrentTitle = Clean(d.CurrentTitle);
        p.CurrentCompany = Clean(d.CurrentCompany);
        p.YearsExperience = Clean(d.YearsExperience);
        p.Address = Clean(d.Address);
        p.State = Clean(d.State);
        p.PostalCode = Clean(d.PostalCode);
        p.LinkedIn = Clean(d.LinkedIn);
        p.Website = Clean(d.Website);
        if (d.Work?.Count > MaxEntries || d.Education?.Count > MaxEntries) throw new UserInputException($"You can save up to {MaxEntries} jobs and {MaxEntries} degrees.");
        if (d.Work is not null) p.WorkJson = JsonSerializer.Serialize(d.Work.Select(Check));
        if (d.Education is not null) p.EducationJson = JsonSerializer.Serialize(d.Education.Select(Check));
        await db.SaveChangesAsync(ct);
        return await GetAsync(ct);
    }

    public async Task<ProfileDetails> SaveResumeAsync(string? fileName, byte[] file, CancellationToken ct = default)
    {
        var name = Path.GetFileName(fileName ?? "");
        var isPdf = name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) && file.AsSpan().StartsWith("%PDF"u8);
        var isWord = name.EndsWith(".docx", StringComparison.OrdinalIgnoreCase) && file.AsSpan().StartsWith("PK"u8);
        if (!isPdf && !isWord) throw new UserInputException("Choose a PDF or Word (.docx) resume.");
        if (file.Length > MaxResumeBytes) throw new UserInputException("The resume must be smaller than 5 MB.");
        if (name.Length > 200) throw new UserInputException("The resume file name is too long.");
        var p = await db.Profiles.SingleAsync(ct);
        (p.ResumeName, p.ResumeFile) = (name, file);
        await db.SaveChangesAsync(ct);
        return await GetAsync(ct);
    }

    /// <summary>Adds an answer, or replaces the one for the same question.</summary>
    public async Task<SavedAnswer> SaveAnswerAsync(string? question, string? answer, CancellationToken ct = default)
    {
        var key = AnswerFinder.Simplify(question ?? "");
        if (key.Length == 0 || question!.Trim().Length > 400) throw new UserInputException("Enter a question of up to 400 characters.");
        if (string.IsNullOrWhiteSpace(answer) || answer.Trim().Length > 2000)
            throw new UserInputException("Enter an answer of up to 2000 characters.");
        var saved = await db.Answers.SingleOrDefaultAsync(a => a.QuestionKey == key, ct);
        if (saved is null)
        {
            saved = new SavedAnswer { Question = question.Trim(), QuestionKey = key, Answer = answer.Trim() };
            db.Answers.Add(saved);
        }
        else (saved.Question, saved.Answer) = (question.Trim(), answer.Trim());
        await db.SaveChangesAsync(ct);
        return saved;
    }

    private static WorkEntry Check(WorkEntry e)
    {
        var entry = new WorkEntry(Clean(e.Title), Clean(e.Company), Clean(e.Location), Clean(e.Start), e.Current ? "" : Clean(e.End), e.Current, e.Description?.Trim() ?? "");
        if (entry.Title.Length == 0 || entry.Company.Length == 0) throw new UserInputException("Enter a job title and company for each job.");
        if (!Month().IsMatch(entry.Start) || !entry.Current && !Month().IsMatch(entry.End))
            throw new UserInputException($"Enter the start and end month for {entry.Company}, or tick that you work there now.");
        if (!entry.Current && string.CompareOrdinal(entry.End, entry.Start) < 0) throw new UserInputException($"The end month for {entry.Company} is before the start.");
        return entry.Description.Length <= 4000 ? entry : throw new UserInputException("Each job description can have up to 4000 characters.");
    }

    private static EducationEntry Check(EducationEntry e)
    {
        var entry = new EducationEntry(Clean(e.School), Clean(e.Degree), Clean(e.Field), Clean(e.StartYear), Clean(e.EndYear), Clean(e.Grade));
        if (entry.School.Length == 0) throw new UserInputException("Enter the school or university for each degree.");
        if (new[] { entry.StartYear, entry.EndYear }.Any(y => y.Length > 0 && !Year().IsMatch(y))) throw new UserInputException("Enter years with four digits, such as 2019.");
        return entry;
    }

    [GeneratedRegex(@"^(19|20)\d\d-(0[1-9]|1[0-2])\z")]
    private static partial Regex Month();
    [GeneratedRegex(@"^(19|20)\d\d\z")]
    private static partial Regex Year();

    private static string Clean(string? value)
    {
        var text = value?.Trim() ?? "";
        return text.Length <= 200 ? text : throw new UserInputException("Each profile field can have up to 200 characters.");
    }
}
