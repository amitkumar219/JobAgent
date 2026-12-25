using JobAgent.Core;
using Microsoft.EntityFrameworkCore;

namespace JobAgent.Infrastructure;

public record DecisionRequest(
    string? JobUrl, int MatchScore, bool ResumeApproved, int UnansweredQuestions,
    bool HasSalaryOrLegalQuestion, bool HasSecurityCheck, bool SensitiveAnswersSaved = false);

/// <summary>Combines what the agent sees on the page with facts only the database can confirm.</summary>
public class DecisionService(JobAgentDb db, TimeProvider clock)
{
    /// <param name="startedByUser">The user chose this job and company by hand, which counts as approval of the company.</param>
    public async Task<ApplyDecision> DecideAsync(DecisionRequest request, CancellationToken ct = default, bool startedByUser = false)
    {
        if (!SiteAddress.TryGetSite(request.JobUrl, out var site) || !SiteAddress.TryGetJobKey(request.JobUrl, out var key))
            throw new UserInputException("Enter the full job address, starting with https://");
        if (request.MatchScore is < 0 or > 100) throw new UserInputException("The match score must be 0 to 100.");
        if (request.UnansweredQuestions < 0) throw new UserInputException("Unanswered questions cannot be negative.");

        var now = clock.GetLocalNow();
        var midnight = new DateTimeOffset(now.Date, now.Offset);
        var facts = new ApplyFacts
        {
            CompanyApproved = startedByUser || await db.Accounts.AnyAsync(a => a.Site == site, ct),
            AlreadyApplied = await db.Applications.AnyAsync(a => a.JobKey == key, ct),
            // A pressed Submit counts even when the site did not confirm it.
            SubmittedToday = await db.Applications.CountAsync(a => a.ByAgent && a.SubmittedAt >= midnight, ct)
                + await db.Jobs.CountAsync(j => j.SubmitPressedAt >= midnight, ct),
            MatchScore = request.MatchScore,
            ResumeApproved = request.ResumeApproved,
            UnansweredQuestions = request.UnansweredQuestions,
            HasSalaryOrLegalQuestion = request.HasSalaryOrLegalQuestion,
            SensitiveAnswersSaved = request.SensitiveAnswersSaved,
            HasSecurityCheck = request.HasSecurityCheck,
        };
        return ApplyRules.Decide(facts, await db.Settings.AsNoTracking().SingleAsync(ct));
    }
}
