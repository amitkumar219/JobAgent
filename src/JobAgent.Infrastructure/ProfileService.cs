using JobAgent.Core;
using Microsoft.EntityFrameworkCore;

namespace JobAgent.Infrastructure;

public record ProfileDetails(
    string? FirstName, string? LastName, string? Email, string? Phone, string? City, string? Country,
    string? CurrentTitle, string? CurrentCompany, string? YearsExperience, string? ResumeName);

public class ProfileService(JobAgentDb db)
{
    public const int MaxResumeBytes = 5 * 1024 * 1024;

    public Task<ProfileDetails> GetAsync(CancellationToken ct = default) =>
        db.Profiles.Select(p => new ProfileDetails(p.FirstName, p.LastName, p.Email, p.Phone, p.City, p.Country,
            p.CurrentTitle, p.CurrentCompany, p.YearsExperience, p.ResumeName)).SingleAsync(ct);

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

    private static string Clean(string? value)
    {
        var text = value?.Trim() ?? "";
        return text.Length <= 200 ? text : throw new UserInputException("Each profile field can have up to 200 characters.");
    }
}
