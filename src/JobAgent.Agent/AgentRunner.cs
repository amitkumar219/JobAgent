using JobAgent.Core;
using JobAgent.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace JobAgent.Agent;

public record AgentState(AgentStatus Status, string Message, string? Job, IReadOnlyList<FieldResult> Fields);
/// <summary>A real job. The agent watches the page until the application was sent.</summary>
/// <param name="Assisted">The user opens the form, because its address is not known.</param>
/// <param name="FromQueue">Started by the queue, so the user may be away and gets more time to answer.</param>
public record AgentJob(int Id, string Title, bool Assisted = false, bool FromQueue = false);

/// <summary>Runs one application at a time in a visible Chrome window and keeps it open for review.</summary>
public sealed class AgentRunner(IServiceScopeFactory scopes, ILogger<AgentRunner> log, IDesktopAlerts? desktop = null) : IAgentProgress, IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _stateLock = new();
    private readonly List<FieldResult> _fields = [];
    private AgentStatus _status = AgentStatus.Idle;
    private string _message = "The agent is not running.";
    private string? _job;
    private bool _continue;
    private bool _alerts;
    private string _lastAlert = "";
    private CancellationTokenSource? _cancel;
    private Task _run = Task.CompletedTask;
    private IPlaywright? _playwright;
    private IBrowser? _browser;

    /// <summary>Only for tests. The user must see the window to review an application.</summary>
    public bool Headless { get; init; }

    public AgentState State
    {
        get { lock (_stateLock) return new(_status, _message, _job, [.. _fields]); }
    }

    /// <summary>How long a confirmation may take after the agent pressed Submit, before the user is asked to look.</summary>
    public TimeSpan ConfirmTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>True while an application is open, also when it waits for the user.</summary>
    public bool IsBusy => !_run.IsCompleted;

    /// <summary>The user finished what the agent was waiting for, or saved new answers for it.</summary>
    public void Continue()
    {
        lock (_stateLock) _continue = !_run.IsCompleted && _status is AgentStatus.NeedsYou or AgentStatus.ReadyForReview;
    }

    public bool TakeContinue()
    {
        lock (_stateLock)
        {
            var was = _continue;
            _continue = false;
            return was;
        }
    }

    /// <param name="jobUrl">The application page.</param>
    /// <param name="tailored">The approved resume for this job, or null to use the one on the profile.</param>
    public async Task StartAsync(string jobUrl, (string Name, byte[] File)? tailored = null, AgentJob? job = null)
    {
        await _gate.WaitAsync();
        try
        {
            if (!_run.IsCompleted) throw new UserInputException("The agent already has an application open. Finish it or stop the agent first.");
            await CloseBrowserAsync();
            lock (_stateLock)
            {
                _fields.Clear();
                (_continue, _alerts, _lastAlert) = (false, false, "");
                _job = job?.Title;
            }
            Report(AgentStatus.Running, "Starting Chrome.");
            _cancel?.Dispose();
            _cancel = new CancellationTokenSource();
            var token = _cancel.Token;
            _run = Task.Run(() => RunAsync(jobUrl, tailored, job, token));
        }
        finally { _gate.Release(); }
    }

    public async Task StopAsync()
    {
        await _gate.WaitAsync();
        try
        {
            _cancel?.Cancel();
            await _run;
            await CloseBrowserAsync();
            if (State.Status != AgentStatus.Idle) Report(AgentStatus.Stopped, "Stopped. The browser is closed.");
        }
        finally { _gate.Release(); }
    }

    public void Report(AgentStatus status, string message)
    {
        lock (_stateLock) (_status, _message) = (status, message);
        if (status is AgentStatus.NeedsYou or AgentStatus.ReadyForReview or AgentStatus.Submitted) Alert(status, message);
    }

    /// <summary>Tells the user, who may be working in another window, that the agent waits or has finished.</summary>
    private void Alert(AgentStatus status, string message)
    {
        string? job;
        lock (_stateLock)
        {
            if (!_alerts || desktop is null || _lastAlert == message) return;
            (_lastAlert, job) = (message, _job);
        }
        var title = status switch
        {
            AgentStatus.NeedsYou => "The agent needs you",
            AgentStatus.ReadyForReview => "Application ready for your review",
            AgentStatus.Submitted => "Application sent",
            _ => "The agent stopped",
        };
        var text = job is null ? message : $"{job}. {message}";
        desktop.Show(title, text.Length <= 200 ? text : text[..197] + "...");
    }

    private async Task StopWithAsync(string message, AgentJob? job, bool alert)
    {
        Report(AgentStatus.Stopped, message);
        if (alert) Alert(AgentStatus.Stopped, message);
        if (job is null) return;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<JobAgentDb>().Jobs.Where(j => j.Id == job.Id && j.Queue == QueueState.Queued)
                .ExecuteUpdateAsync(j => j.SetProperty(x => x.Queue, QueueState.Failed).SetProperty(x => x.QueueNote, message[..Math.Min(message.Length, 500)]));
        }
        catch (Exception ex) { log.LogWarning("The queue was not updated: {ErrorType}", ex.GetType().Name); }
    }

    public void Report(FieldResult field)
    {
        lock (_stateLock)
        {
            // A page can be filled in again after the user clicked Continue.
            var known = _fields.FindIndex(f => f.Page == field.Page && f.Label == field.Label);
            if (known >= 0) _fields[known] = field;
            else _fields.Add(field);
        }
    }

    private async Task RunAsync(string jobUrl, (string Name, byte[] File)? tailored, AgentJob? job, CancellationToken ct)
    {
        var filled = false;
        try
        {
            try
            {
                _playwright = await Playwright.CreateAsync();
                _browser = await _playwright.Chromium.LaunchAsync(new() { Channel = "chrome", Headless = Headless });
            }
            catch (PlaywrightException) { throw new AgentStopException("Google Chrome could not be started."); }

            var page = await _browser.NewPageAsync(new() { ViewportSize = ViewportSize.NoViewport });
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<JobAgentDb>();
            var desktopOn = await db.Alerts.Select(a => a.Desktop).SingleAsync(ct);
            lock (_stateLock) _alerts = desktopOn;
            var settings = await db.Settings.AsNoTracking().SingleAsync(ct);
            var profile = await db.Profiles.AsNoTracking().SingleAsync(ct);
            if (tailored is { } resume) (profile.ResumeName, profile.ResumeFile) = (resume.Name, resume.File);
            SiteAddress.TryGetSite(jobUrl, out var site);
            var real = job is null ? null : await db.Jobs.Include(j => j.Source).SingleAsync(j => j.Id == job.Id, ct);
            var agent = new FormAgent(page, scope.ServiceProvider.GetRequiredService<VaultService>(),
                profile, await db.Answers.AsNoTracking().ToListAsync(ct), this)
            {
                AllowSignIn = real is null || real.Source!.Feed == FeedType.Workday || job!.Assisted,
                Assisted = job?.Assisted == true,
                TrustSavedAnswers = settings.TrustSavedAnswers,
                ConfirmTimeout = ConfirmTimeout,
                UserTimeout = job?.FromQueue == true ? TimeSpan.FromHours(2) : TimeSpan.FromMinutes(30),
                ReloadAnswers = async token => await db.Answers.AsNoTracking().ToListAsync(token),
                // On a form that is not known, the user always presses Submit.
                Decide = real is null || job!.Assisted ? null : (form, token) => scope.ServiceProvider.GetRequiredService<DecisionService>().DecideAsync(
                    new(real.Url, real.Score ?? 0, tailored is not null, form.Unanswered, form.Sensitive, form.RobotCheck, form.SensitiveSaved), token, startedByUser: true),
                BeforeSubmit = real is null ? null : async () =>
                {
                    real.SubmitPressedAt = DateTimeOffset.UtcNow;
                    db.Activity.Add(new ActivityEntry { At = DateTimeOffset.UtcNow, Action = "Submit pressed by agent", Site = site, Detail = real.Title });
                    await db.SaveChangesAsync(CancellationToken.None);
                },
            };
            await agent.RunAsync(jobUrl, ct);

            db.Activity.Add(new ActivityEntry { At = DateTimeOffset.UtcNow, Action = "Form filled", Site = site, Detail = agent.PressedSubmit ? "Sent by the agent under your rules" : "Waiting for your review, not submitted" });
            await db.SaveChangesAsync(ct);
            if (job is null) return;

            filled = true;
            await agent.WaitForSentAsync(ct);
            // Saved even if the user stops the agent now, so that the same job is never applied for twice.
            await scope.ServiceProvider.GetRequiredService<JobSearchService>().SetStatusAsync(job.Id, JobStatus.Applied, CancellationToken.None, byAgent: true);
            db.Activity.Add(new ActivityEntry { At = DateTimeOffset.UtcNow, Action = "Application sent", Site = site, Detail = job.Title[..Math.Min(job.Title.Length, 300)] });
            await db.SaveChangesAsync(CancellationToken.None);
            Report(AgentStatus.Submitted, "The site confirmed your application. The job is now under Applied.");
        }
        catch (Exception) when (ct.IsCancellationRequested) { await StopWithAsync("You stopped the agent.", job, alert: false); }
        catch (AgentStopException ex) { await StopWithAsync(ex.Message, job, alert: true); }
        catch (Exception ex)
        {
            // Browser errors can contain form text, so only the type is logged.
            log.LogError("Agent stopped by {ErrorType}", ex.GetType().Name);
            await StopWithAsync(filled
                ? "The page was closed before the agent saw a confirmation. If you sent the application, click \"I applied\" on the Jobs page."
                : _browser is { IsConnected: false }
                ? "The browser was closed." : "The page did not respond as expected, so the agent stopped.", job, alert: true);
        }
    }

    private async Task CloseBrowserAsync()
    {
        try { if (_browser is not null) await _browser.CloseAsync(); }
        catch (PlaywrightException) { /* Already closed by the user. */ }
        _playwright?.Dispose();
        (_browser, _playwright) = (null, null);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _cancel?.Dispose();
    }
}
