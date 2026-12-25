namespace JobAgent.Core;

public enum ApplyAction
{
    /// <summary>The agent may press Submit.</summary>
    Submit,
    /// <summary>The user must review and approve this application.</summary>
    AskUser,
    /// <summary>The user must complete a step on the site, such as a CAPTCHA.</summary>
    Pause,
    /// <summary>Do not apply.</summary>
    Stop,
}

public record ApplyFacts
{
    public required bool CompanyApproved { get; init; }
    public required bool AlreadyApplied { get; init; }
    public required int SubmittedToday { get; init; }
    public required int MatchScore { get; init; }
    public required bool ResumeApproved { get; init; }
    public required int UnansweredQuestions { get; init; }
    public required bool HasSalaryOrLegalQuestion { get; init; }
    /// <summary>Every such question was answered with the text the user saved for exactly that question.</summary>
    public bool SensitiveAnswersSaved { get; init; }
    public required bool HasSecurityCheck { get; init; }
}

public record ApplyDecision(ApplyAction Action, IReadOnlyList<string> Reasons);

/// <summary>Decides what the agent may do. Strictest result wins: Stop, Pause, AskUser, Submit.</summary>
public static class ApplyRules
{
    public static ApplyDecision Decide(ApplyFacts facts, AgentSettings settings)
    {
        var stop = new List<string>();
        if (!facts.CompanyApproved) stop.Add("You have not approved this company site.");
        if (facts.AlreadyApplied) stop.Add("You already applied for this job.");
        if (facts.SubmittedToday >= settings.DailyLimit)
            stop.Add($"The agent's daily limit of {settings.DailyLimit} is reached. You can change it on the Rules page.");
        if (stop.Count > 0) return new(ApplyAction.Stop, stop);

        if (facts.HasSecurityCheck)
            return new(ApplyAction.Pause, ["The site shows a CAPTCHA, code or security warning. Please complete it yourself."]);

        var ask = new List<string>();
        if (!facts.ResumeApproved) ask.Add("The resume for this job is not approved yet.");
        if (facts.UnansweredQuestions > 0) ask.Add($"{facts.UnansweredQuestions} question(s) have no saved answer.");
        if (facts.HasSalaryOrLegalQuestion && !(settings.TrustSavedAnswers && facts.SensitiveAnswersSaved)) ask.Add("There is a salary question or legal declaration.");
        if (facts.MatchScore < settings.MinMatchScore)
            ask.Add($"The match score {facts.MatchScore}% is below your minimum of {settings.MinMatchScore}%.");
        if (!settings.AutoSubmit) ask.Add("Automatic submit is turned off.");
        if (ask.Count > 0) return new(ApplyAction.AskUser, ask);

        return new(ApplyAction.Submit, ["All your rules are met."]);
    }
}
