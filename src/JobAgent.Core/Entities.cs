namespace JobAgent.Core;

/// <summary>A company career site the user approved. The password is never stored here.</summary>
public class CompanyAccount
{
    public int Id { get; set; }
    public required string CompanyName { get; set; }
    /// <summary>Exact site address, for example https://acme.wd5.myworkdayjobs.com</summary>
    public required string Site { get; set; }
    public required string LoginEmail { get; set; }
    /// <summary>When the user approved this company, including its terms and privacy notice.</summary>
    public DateTimeOffset ApprovedAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    /// <summary>False until the agent has created the account on the site.</summary>
    public bool Registered { get; set; } = true;
}

public class JobApplication
{
    public int Id { get; set; }
    public required string JobKey { get; set; }
    public required string JobUrl { get; set; }
    public DateTimeOffset SubmittedAt { get; set; }
    /// <summary>False when the user applied without the agent. Only the agent's applications count toward the daily limit.</summary>
    public bool ByAgent { get; set; }
}

public class AgentSettings
{
    public int Id { get; set; } = 1;
    /// <summary>Off by default: the agent always asks before submitting.</summary>
    public bool AutoSubmit { get; set; }
    public int MinMatchScore { get; set; } = 85;
    public int DailyLimit { get; set; } = 10;
    /// <summary>Salary, legal and personal answers saved for the exact question do not stop automatic submit.</summary>
    public bool TrustSavedAnswers { get; set; }
    /// <summary>Put new jobs that reach the minimum match in the queue.</summary>
    public bool AutoQueue { get; set; }
    /// <summary>Ask Claude for a resume draft for each queued job. Every draft costs money.</summary>
    public bool AutoTailor { get; set; }
    /// <summary>Approve drafts without the user, keeping the user's own wording wherever the draft has new words.</summary>
    public bool AutoApprove { get; set; }
    /// <summary>Open the queued applications one after another.</summary>
    public bool RunQueue { get; set; }
}

public class ActivityEntry
{
    public long Id { get; set; }
    public DateTimeOffset At { get; set; }
    public required string Action { get; set; }
    public string? Site { get; set; }
    public string? Detail { get; set; }
}
