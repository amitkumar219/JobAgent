using JobAgent.Core;
using Microsoft.EntityFrameworkCore;

namespace JobAgent.Infrastructure;

public enum QueueStep { Ready, NeedsResume, NeedsApproval, NeedsAccount, Blocked, Stopped }
public record QueueItem(int JobId, string Title, string Company, int? Score, QueueStep Step, string Note);

/// <summary>
/// The jobs the agent should apply for, best match first. It prepares each one and says what is still missing. Everything
/// automatic here is off until the user turns it on.
/// </summary>
public class QueueService(JobAgentDb db, ApplyService applying, ResumeService resumes, ClaudeResumeWriter writer, TimeProvider clock)
{
    private const int MaxQueued = 25;

    public async Task<bool> AddAsync(int jobId, CancellationToken ct = default)
    {
        var job = await db.Jobs.FindAsync([jobId], ct);
        if (job is null) return false;
        if (job.ClosedAt is not null) throw new UserInputException("This job is closed.");
        if (job.Status == JobStatus.Applied) throw new UserInputException("You already applied for this job.");
        (job.Queue, job.QueuedAt, job.QueueNote) = (QueueState.Queued, clock.GetUtcNow(), "");
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Takes a job out. It is not added again by itself.</summary>
    public async Task<bool> RemoveAsync(int jobId, CancellationToken ct = default) =>
        await db.Jobs.Where(j => j.Id == jobId).ExecuteUpdateAsync(j => j.SetProperty(x => x.Queue, QueueState.Removed).SetProperty(x => x.QueueNote, ""), ct) > 0;

    /// <summary>Adds the best new matches, if the user turned that on.</summary>
    public async Task<int> AddMatchesAsync(CancellationToken ct = default)
    {
        var settings = await db.Settings.AsNoTracking().SingleAsync(ct);
        if (!settings.AutoQueue) return 0;
        var free = MaxQueued - await db.Jobs.CountAsync(j => j.Queue == QueueState.Queued, ct);
        if (free <= 0) return 0;
        var jobs = await db.Jobs.Where(j => j.Queue == QueueState.None && j.ClosedAt == null && j.SubmitPressedAt == null && j.Source!.Enabled
                && (j.Status == JobStatus.New || j.Status == JobStatus.Saved) && j.Score >= settings.MinMatchScore)
            .OrderByDescending(j => j.Score).ThenByDescending(j => j.Id).Take(free).ToListAsync(ct);
        foreach (var job in jobs) (job.Queue, job.QueuedAt) = (QueueState.Queued, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return jobs.Count;
    }

    public async Task<List<QueueItem>> ListAsync(CancellationToken ct = default)
    {
        var jobs = await db.Jobs.AsNoTracking().Include(j => j.Source).Where(j => j.Queue == QueueState.Queued || j.Queue == QueueState.Failed)
            .OrderBy(j => j.Queue).ThenByDescending(j => j.Score).ThenBy(j => j.QueuedAt).Take(2 * MaxQueued).ToListAsync(ct);
        var settings = await db.Settings.AsNoTracking().SingleAsync(ct);
        var items = new List<QueueItem>();
        foreach (var job in jobs)
        {
            var (step, note) = await StepAsync(job, settings, ct);
            items.Add(new(job.Id, job.Title, job.Source!.Name, job.Score, step, note));
        }
        return items;
    }

    private async Task<(QueueStep, string)> StepAsync(Job job, AgentSettings settings, CancellationToken ct)
    {
        if (job.Queue == QueueState.Failed) return (QueueStep.Stopped, job.QueueNote);
        var plan = (await applying.PlanAsync(job.Id, ct))!;
        if (plan.Problems.Count > 0) return (QueueStep.Blocked, string.Join(" ", plan.Problems));
        var hasDraft = await db.Resumes.AnyAsync(r => r.JobId == job.Id, ct);
        if (hasDraft && !plan.Tailored) return (QueueStep.NeedsApproval, "The resume draft waits for your approval.");
        if (!hasDraft && settings.AutoTailor && job.Description.Length >= ResumeService.MinJobText)
        {
            if (job.QueueNote.Length > 0) return (QueueStep.NeedsResume, job.QueueNote);
            if (!writer.HasKey) return (QueueStep.NeedsResume, "Save your Claude API key on the Resumes page, or turn off automatic drafts.");
            return (QueueStep.NeedsResume, "A resume draft will be written.");
        }
        if (plan.Account is { Saved: false } account) return (QueueStep.NeedsAccount, $"Approve the new account at {account.Site}.");
        return (QueueStep.Ready, plan.Tailored ? "Ready, with your tailored resume." : "Ready, with your main resume.");
    }

    /// <summary>
    /// Writes at most one draft and approves waiting ones, if the user turned that on. Drafts cost money, so the agent's daily
    /// limit also counts for them. Returns a reason to pause when Claude could not be used.
    /// </summary>
    public async Task<string?> PrepareAsync(CancellationToken ct = default)
    {
        var settings = await db.Settings.AsNoTracking().SingleAsync(ct);
        var queued = db.Jobs.Where(j => j.Queue == QueueState.Queued && j.ClosedAt == null);
        if (settings.AutoApprove)
            foreach (var id in await db.Resumes.Where(r => r.ApprovedAt == null && queued.Any(j => j.Id == r.JobId)).Select(r => r.Id).ToListAsync(ct))
                await resumes.ApproveSafelyAsync(id, ct);
        if (!settings.AutoTailor || !writer.HasKey || ResumeService.Busy) return null;

        var now = clock.GetLocalNow();
        var midnight = new DateTimeOffset(now.Date, now.Offset);
        if (await db.Activity.CountAsync(a => a.Action == "Resume drafted" && a.At >= midnight, ct) >= settings.DailyLimit) return null;
        var next = await queued.Where(j => j.QueueNote == "" && j.Description.Length >= ResumeService.MinJobText && !db.Resumes.Any(r => r.JobId == j.Id))
            .OrderByDescending(j => j.Score).ThenBy(j => j.QueuedAt).Select(j => (int?)j.Id).FirstOrDefaultAsync(ct);
        if (next is not { } jobId) return null;
        try
        {
            // Not stopped halfway, because the draft is already paid for.
            var made = await resumes.CreateAsync(jobId, CancellationToken.None);
            if (settings.AutoApprove && made?.Tailored is { } draft) await resumes.ApproveSafelyAsync(draft.Id, ct);
            return null;
        }
        catch (UserInputException ex)
        {
            db.ChangeTracker.Clear();
            var note = $"No resume draft: {ex.Message}";
            await db.Jobs.Where(j => j.Id == jobId).ExecuteUpdateAsync(j => j.SetProperty(x => x.QueueNote, note[..Math.Min(note.Length, 500)]), ct);
            return ex.Message;
        }
    }

    /// <summary>The best job that has everything it needs, or null.</summary>
    public async Task<int?> NextReadyAsync(CancellationToken ct = default) =>
        (await ListAsync(ct)).Find(i => i.Step == QueueStep.Ready)?.JobId;
}
