using System.Text.Json;
using JobAgent.Core;
using Microsoft.EntityFrameworkCore;

namespace JobAgent.Infrastructure;

public record ResumePreview(List<string> Sent, List<string> Removed);
public record TailoredSummary(int Id, int JobId,string Title, string Company, DateTimeOffset CreatedAt, bool Approved);
public record TailoredView(int Id, string ResumeName, DateTimeOffset CreatedAt, DateTimeOffset? ApprovedAt, decimal CostUsd, ResumeDraft Draft)
{
    public AtsScore? Ats => AtsScore.For(Draft);
}
public record JobResumeView(int JobId, string Title, string Company, string Url, TailoredView? Tailored);

/// <summary>Turns a simple page into a PDF file.</summary>
public interface IPdfPrinter
{
    Task<byte[]> PrintAsync(string html, CancellationToken ct = default);
}

public class ResumeService(JobAgentDb db, ClaudeResumeWriter writer, TimeProvider clock)
{
    public const int MinJobText = 200;
    private const int MaxWording = 1000;
    public static bool Busy => Gate.CurrentCount == 0;
    // One at a time, so a double click cannot be charged twice.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public Task<List<TailoredSummary>> ListAsync(CancellationToken ct = default) =>
        db.Resumes.OrderByDescending(r => r.CreatedAt)
            .Select(r => new TailoredSummary(r.Id, r.JobId, r.Job!.Title, r.Job.Source!.Name, r.CreatedAt, r.ApprovedAt != null)).ToListAsync(ct);

    /// <summary>Shows exactly which resume lines would go to Claude. Nothing is sent.</summary>
    public async Task<ResumePreview> PreviewAsync(CancellationToken ct = default)
    {
        var (_, resume) = await ReadResumeAsync(ct);
        return new(resume.Lines, resume.PersonalLines);
    }

    private async Task<(string FileName, PrivateResume Resume)> ReadResumeAsync(CancellationToken ct)
    {
        var profile = await db.Profiles.AsNoTracking().SingleAsync(ct);
        if (profile.ResumeFile is null || profile.ResumeName is null) throw new UserInputException("Save your resume on the Profile page first.");
        if (profile.FirstName.Length == 0 || profile.Email.Length == 0)
            throw new UserInputException("Save your full name and email on the Profile page first. They are used at the top of the resume, and your name is hidden from Claude.");
        return (profile.ResumeName, new PrivateResume(ResumeFiles.ReadText(profile.ResumeName, profile.ResumeFile), profile));
    }

    public async Task<JobResumeView?> GetAsync(int jobId, CancellationToken ct = default)
    {
        var job = await db.Jobs.AsNoTracking().Include(j => j.Source).SingleOrDefaultAsync(j => j.Id == jobId, ct);
        if (job is null) return null;
        var saved = await db.Resumes.AsNoTracking().SingleOrDefaultAsync(r => r.JobId == jobId, ct);
        return new(job.Id, job.Title, job.Source!.Name, job.Url, saved is null ? null
            : new(saved.Id, saved.ResumeName, saved.CreatedAt, saved.ApprovedAt, saved.CostUsd, Read(saved)));
    }

    /// <summary>A free check of the main resume against a job. Nothing is sent.</summary>
    public async Task<KeywordCheck?> CheckAsync(int jobId, CancellationToken ct = default)
    {
        var job = await db.Jobs.AsNoTracking().SingleOrDefaultAsync(j => j.Id == jobId, ct);
        if (job is null) return null;
        var profile = await db.Profiles.AsNoTracking().SingleAsync(ct);
        if (profile.ResumeFile is null) throw new UserInputException("Save your resume on the Profile page first.");
        var skills = JobMatcher.Split(await db.Search.Select(s => s.Skills).SingleAsync(ct));
        return KeywordCheck.For(ResumeFiles.ReadText(profile.ResumeName!, profile.ResumeFile), $"{job.Title}\n{job.Description}", skills);
    }

    /// <summary>Makes a new draft for the job and replaces the old one only when it succeeds.</summary>
    public async Task<JobResumeView?> CreateAsync(int jobId, CancellationToken ct = default)
    {
        if (!await Gate.WaitAsync(0, ct)) throw new UserInputException("A draft is already being written. Please wait for it to finish.");
        try
        {
            var job = await db.Jobs.Include(j => j.Source).SingleOrDefaultAsync(j => j.Id == jobId, ct);
            if (job is null) return null;
            var (fileName, resume) = await ReadResumeAsync(ct);
            if (job.Description.Length < MinJobText)
                throw new UserInputException("This listing has too little text to tailor a resume for. Open the job page to read more.");

            var (ai, cost) = await writer.WriteAsync(resume.Lines, job.Title, job.Source!.Name, job.Description, ct);
            var draft = ResumeChecker.Check(ai, resume, $"{job.Title}\n{job.Description}");

            var old = await db.Resumes.SingleOrDefaultAsync(r => r.JobId == jobId, ct);
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (old is not null)
            {
                db.Resumes.Remove(old);
                await db.SaveChangesAsync(ct);
            }
            db.Resumes.Add(new TailoredResume
            {
                JobId = jobId,
                ResumeName = fileName,
                DraftJson = JsonSerializer.Serialize(draft),
                CostUsd = cost,
                CreatedAt = clock.GetUtcNow(),
            });
            Log("Resume drafted", job);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return await GetAsync(jobId, ct);
        }
        finally { Gate.Release(); }
    }

    /// <summary>Approves exactly this draft. The listed texts keep the user's original wording.</summary>
    /// <param name="edited">Wording the user typed, by the id of the text. An empty one leaves the line out.</param>
    /// <param name="skills">The user's own list of skills, or null to keep the one in the draft.</param>
    public async Task<JobResumeView?> ApproveAsync(
        int id, string[]? keepOriginal, CancellationToken ct = default, Dictionary<string, string>? edited = null, string[]? skills = null, bool automatic = false)
    {
        if (edited?.Values.Any(t => t is null || t.Length > MaxWording) == true) throw new UserInputException($"Each line can have up to {MaxWording} characters.");
        if (skills?.Length > 60 || skills?.Any(s => s is null || s.Length > 100) == true) throw new UserInputException("You can list up to 60 skills of up to 100 characters.");
        var saved = await db.Resumes.Include(r => r.Job!.Source).SingleOrDefaultAsync(r => r.Id == id, ct);
        if (saved is null) return null;
        var draft = Read(saved);
        foreach (var text in ResumeChecker.Texts(draft))
        {
            // Wording that failed the check can never be switched on.
            text.UseOriginal = text.Note is not null || keepOriginal?.Contains(text.Id) == true;
            text.Edited = edited?.GetValueOrDefault(text.Id)?.Trim();
        }
        if (skills is not null)
        {
            draft.Skills.Clear();
            draft.Skills.AddRange(skills.Select(s => s.Trim()).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));
        }
        saved.DraftJson = JsonSerializer.Serialize(draft);
        saved.ApprovedAt = clock.GetUtcNow();
        Log(automatic ? "Resume approved by your rule" : "Resume approved", saved.Job!);
        await db.SaveChangesAsync(ct);
        return await GetAsync(saved.JobId, ct);
    }

    /// <summary>
    /// Approves a draft without the user. Every line with a word the user did not write keeps the user's own wording.
    /// </summary>
    public async Task ApproveSafelyAsync(int id, CancellationToken ct = default)
    {
        var draft = Read(await db.Resumes.AsNoTracking().SingleAsync(r => r.Id == id, ct));
        await ApproveAsync(id, ResumeChecker.Texts(draft).Where(t => t.UseOriginal || t.NewWords.Count > 0).Select(t => t.Id).ToArray(), ct, automatic: true);
    }

    /// <summary>The Word file of an approved draft.</summary>
    public async Task<(string Name, byte[] File)?> FileAsync(int id, CancellationToken ct = default) =>
        await PrepareAsync(id, ct) is { } r ? ($"{r.File}.docx", ResumeFiles.Write(r.Name, r.Contact, r.Draft)) : null;

    public async Task<(string Name, byte[] File)?> PdfAsync(int id, IPdfPrinter printer, CancellationToken ct = default) =>
        await PrepareAsync(id, ct) is { } r ? ($"{r.File}.pdf", await printer.PrintAsync(ResumeFiles.WriteHtml(r.Name, r.Contact, r.Draft), ct)) : null;

    private async Task<(string File, string Name, string Contact, ResumeDraft Draft)?> PrepareAsync(int id, CancellationToken ct)
    {
        var saved = await db.Resumes.AsNoTracking().Include(r => r.Job!.Source).SingleOrDefaultAsync(r => r.Id == id, ct);
        if (saved is null) return null;
        if (saved.ApprovedAt is null) throw new UserInputException("Review and approve the resume first.");
        var p = await db.Profiles.AsNoTracking().SingleAsync(ct);
        var links = p.ResumeFile is null ? [] : new PrivateResume(ResumeFiles.ReadText(p.ResumeName!, p.ResumeFile), p).ProfileLinks;
        var name = $"{p.FirstName} {p.LastName}".Trim();
        var contact = string.Join(" | ", new[] { p.Email, p.Phone, p.City }.Concat(links).Where(s => s.Length > 0));
        var fileName = AnswerFinder.Simplify($"{name} {saved.Job!.Source!.Name} {saved.Job.Title}").Replace(' ', '-');
        return (fileName[..Math.Min(fileName.Length, 100)], name, contact, Read(saved));
    }

    private static ResumeDraft Read(TailoredResume saved) => JsonSerializer.Deserialize<ResumeDraft>(saved.DraftJson)!;

    private void Log(string action, Job job)
    {
        var detail = $"{job.Title}, {job.Source!.Name}";
        db.Activity.Add(new ActivityEntry { At = clock.GetUtcNow(), Action = action, Detail = detail });
    }
}
