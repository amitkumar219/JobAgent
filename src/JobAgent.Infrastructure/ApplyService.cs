using JobAgent.Core;
using Microsoft.EntityFrameworkCore;

namespace JobAgent.Infrastructure;

/// <param name="Problems">Reasons why the agent will not start.</param>
/// <param name="Notes">Things the user should know, which do not stop the agent.</param>
/// <param name="Account">Only for sites that need a login.</param>
/// <param name="Assisted">The form address is not known, so the user opens the form and the agent then fills it in.</param>
public record ApplyPlan(
    int JobId, string Title, string Company, string? ResumeName, bool Tailored, List<string> Problems, List<string> Notes, ApplyAccount? Account, bool Assisted = false);
/// <param name="Saved">Whether the vault has a login. If not, the user must approve a new account first.</param>
/// <param name="Registered">Whether the account already exists on the site.</param>
public record ApplyAccount(string Site, string Email, bool Saved, bool Registered);
public record ApplyStart(string Title, string Url, (string Name, byte[] File)? Tailored, bool Assisted = false);

/// <summary>Checks everything the database knows before the agent opens a real application form.</summary>
public class ApplyService(JobAgentDb db, DecisionService decisions, ResumeService resumes, VaultService vault)
{
    public async Task<ApplyPlan?> PlanAsync(int jobId, CancellationToken ct = default)
    {
        var job = await db.Jobs.AsNoTracking().Include(j => j.Source).SingleOrDefaultAsync(j => j.Id == jobId, ct);
        if (job is null) return null;
        var profile = await db.Profiles.AsNoTracking().SingleAsync(ct);
        var tailored = await db.Resumes.AsNoTracking().SingleOrDefaultAsync(r => r.JobId == jobId, ct);
        var approved = tailored?.ApprovedAt is not null;

        var problems = new List<string>();
        if (job.ClosedAt is not null) problems.Add("This job is closed.");
        if (job.SubmitPressedAt is { } pressed)
            problems.Add($"The agent pressed Submit for this job on {pressed.ToLocalTime():d MMM, HH:mm}, but saw no confirmation. If it was sent, click \"I applied\" on the Jobs page. If not, save the job there and apply again.");
        var address = ApplyAddress.For(job.Source!, job.ExternalId, job.Url);
        var assisted = address is null;
        if (assisted && !SiteAddress.TryGetSite(job.Url, out _)) problems.Add("The address of this job is not valid.");
        if (profile.FirstName.Length == 0 || profile.Email.Length == 0 || profile.Phone.Length == 0)
            problems.Add("Save your name, email and phone on the Profile page first.");
        if (!approved && profile.ResumeFile is null) problems.Add("Save your resume on the Profile page first.");

        var decision = await decisions.DecideAsync(new(job.Url, job.Score ?? 0, approved, 0, false, false), ct, startedByUser: true);
        if (decision.Action == ApplyAction.Stop) problems.AddRange(decision.Reasons);

        var notes = new List<string>();
        if (assisted) notes.Add("The agent opens the job page. You open the form there and sign in if needed, then the agent fills in what it recognises. You always press Submit yourself.");
        if (!approved)
            notes.Add(tailored is null ? "There is no tailored resume for this job, so your main resume will be used."
                : "Your tailored resume is not approved yet, so your main resume will be used.");
        else if (tailored!.ResumeName != profile.ResumeName)
            notes.Add($"The tailored resume was made from {tailored.ResumeName}, not from your current main resume.");
        var min = await db.Settings.Select(s => s.MinMatchScore).SingleAsync(ct);
        if (job.Score is null || job.Score < min) notes.Add($"The match score {job.Score ?? 0}% is below your minimum of {min}%.");

        ApplyAccount? account = null;
        if (job.Source!.Feed == FeedType.Workday && address is not null)
        {
            var saved = await vault.FindAsync(address, ct);
            SiteAddress.TryGetSite(address, out var site);
            account = new(site, saved?.LoginEmail ?? profile.Email, saved is not null, saved?.Registered == true);
        }
        return new(job.Id, job.Title, job.Source.Name, approved ? $"Tailored resume for {job.Title}" : profile.ResumeName, approved, problems, notes, account, assisted);
    }

    /// <summary>Checks everything again, because the page may have been open for a long time.</summary>
    /// <param name="approveAccount">The user allows a new account on this site, including its terms and privacy notice.</param>
    public async Task<ApplyStart?> StartAsync(int jobId, bool approveAccount = false, CancellationToken ct = default)
    {
        var plan = await PlanAsync(jobId, ct);
        if (plan is null) return null;
        if (plan.Problems.Count > 0) throw new UserInputException(string.Join(" ", plan.Problems));
        var job = await db.Jobs.AsNoTracking().Include(j => j.Source).SingleAsync(j => j.Id == jobId, ct);
        if (plan.Account is { Saved: false } account)
        {
            if (!approveAccount) throw new UserInputException("Approve the new account on this company site first, or save your existing login on the Vault page.");
            await vault.AddAsync(plan.Company, account.Site, account.Email, null, approved: true, ct);
        }
        (string, byte[])? file = null;
        if (plan.Tailored) file = await resumes.FileAsync(await db.Resumes.Where(r => r.JobId == jobId).Select(r => r.Id).SingleAsync(ct), ct);
        return new($"{plan.Title}, {plan.Company}", ApplyAddress.For(job.Source!, job.ExternalId, job.Url) ?? job.Url, file, plan.Assisted);
    }
}