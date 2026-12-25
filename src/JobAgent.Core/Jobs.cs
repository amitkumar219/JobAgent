namespace JobAgent.Core;

public enum FeedType { Greenhouse, Lever, Workday, Ashby, SmartRecruiters, LeverEu, GreenhouseEu, Oracle, Amazon, Website, Manual }
public enum JobStatus { New, Saved, Applied, Hidden }
/// <summary>Removed and Failed jobs are not added again by themselves.</summary>
public enum QueueState { None, Queued, Failed, Removed }

/// <summary>A company whose public job feed is checked.</summary>
public class JobSource
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public FeedType Feed { get; set; }
    /// <summary>The company's short name in the feed address. For Workday it is "company.wd5/CareerSite".</summary>
    public required string Token { get; set; }
    public bool Enabled { get; set; } = true;
    public string? LastError { get; set; }
}

public class Job
{
    public int Id { get; set; }
    public int SourceId { get; set; }
    public JobSource? Source { get; set; }
    public required string ExternalId { get; set; }
    public required string Title { get; set; }
    public required string Location { get; set; }
    public required string Url { get; set; }
    public required string Description { get; set; }
    public DateTimeOffset? PostedAt { get; set; }
    public DateTimeOffset FirstSeenAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    /// <summary>Null when the job is outside the user's search.</summary>
    public int? Score { get; set; }
    public string Reasons { get; set; } = "";
    public JobStatus Status { get; set; }
    public DateTimeOffset? AlertedAt { get; set; }
    /// <summary>Set when the agent pressed Submit and cleared with the next status change, so a job is never sent twice.</summary>
    public DateTimeOffset? SubmitPressedAt { get; set; }
    public QueueState Queue { get; set; }
    public DateTimeOffset? QueuedAt { get; set; }
    /// <summary>Why the job is waiting or why it was not finished.</summary>
    public string QueueNote { get; set; } = "";
}

/// <summary>What the user is looking for. Lists are separated by commas.</summary>
public class SearchPreferences
{
    public int Id { get; set; } = 1;
    public string Titles { get; set; } = "";
    public string Skills { get; set; } = "";
    public string Locations { get; set; } = "India";
    public string ExcludeWords { get; set; } = "";
    public int? YearsExperience { get; set; }
    public int MinScore { get; set; } = 60;
    public DateTimeOffset? LastCheckedAt { get; set; }
    /// <summary>How well the model learned the user's choices: 0.5 is chance, 1 is perfect. Null until there are enough choices.</summary>
    public double? LearnedQuality { get; set; }
}

public class AlertSettings
{
    public int Id { get; set; } = 1;
    public bool Enabled { get; set; }
    /// <summary>Show a Windows notification when an automatic check finds new matches.</summary>
    public bool Desktop { get; set; } = true;
    /// <summary>Hour of the day, 0 to 23, in local time.</summary>
    public int Hour { get; set; } = 9;
    public string SmtpHost { get; set; } = "smtp.gmail.com";
    public int SmtpPort { get; set; } = 587;
    public string SmtpUser { get; set; } = "";
    public string SendTo { get; set; } = "";
    public DateOnly? LastSentOn { get; set; }

    public bool IsDue(DateTimeOffset localNow) =>
        Enabled && localNow.Hour >= Hour && LastSentOn != DateOnly.FromDateTime(localNow.Date);
}
