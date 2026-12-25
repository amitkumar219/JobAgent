using JobAgent.Core;
using JobAgent.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace JobAgent.Agent;

public record AgentState(AgentStatus Status, string Message, string? Job, IReadOnlyList<FieldResult> Fields);
/// <summary>A real job. The agent signs in only on Workday, and it watches the page until the application was sent.</summary>
public record AgentJob(int Id, string Title);

/// <summary>Runs one application at a time in a visible Chrome window and keeps it open for review.</summary>
public sealed class AgentRunner(IServiceScopeFactory scopes, ILogger<AgentRunner> log) : IAgentProgress, IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _stateLock = new();
    private readonly List<FieldResult> _fields = [];
    private AgentStatus _status = AgentStatus.Idle;
    private string _message = "The agent is not running.";
    private string? _job;
    private bool _continue;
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

    /// <summary>The user finished what the agent was waiting for.</summary>
    public void Continue()
    {
        lock (_stateLock) _continue = _status == AgentStatus.NeedsYou;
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
            var profile = await db.Profiles.AsNoTracking().SingleAsync(ct);
            if (tailored is { } resume) (profile.ResumeName, profile.ResumeFile) = (resume.Name, resume.File);
            SiteAddress.TryGetSite(jobUrl, out var site);
            var real = job is null ? null : await db.Jobs.Include(j => j.Source).SingleAsync(j => j.Id == job.Id, ct);
            var agent = new FormAgent(page, scope.ServiceProvider.GetRequiredService<VaultService>(),
                profile, await db.Answers.AsNoTracking().ToListAsync(ct), this)
            {
                AllowSignIn = real is null || real.Source!.Feed == FeedType.Workday,
                Decide = real is null ? null : (form, token) => scope.ServiceProvider.GetRequiredService<DecisionService>().DecideAsync(
                    new(real.Url, real.Score ?? 0, tailored is not null, form.Unanswered, form.Sensitive, form.RobotCheck), token, startedByUser: true),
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
            var sent = agent.WaitForSentAsync(ct);
            if (agent.PressedSubmit && await Task.WhenAny(sent, Task.Delay(ConfirmTimeout, ct)) != sent)
                Report(AgentStatus.NeedsYou, "The agent pressed Submit, but the site did not confirm it. Please check the page in Chrome. The agent keeps watching for the confirmation.");
            await sent;
            // Saved even if the user stops the agent now, so that the same job is never applied for twice.
            await scope.ServiceProvider.GetRequiredService<JobSearchService>().SetStatusAsync(job.Id, JobStatus.Applied, CancellationToken.None, byAgent: true);
            db.Activity.Add(new ActivityEntry { At = DateTimeOffset.UtcNow, Action = "Application sent", Site = site, Detail = job.Title[..Math.Min(job.Title.Length, 300)] });
            await db.SaveChangesAsync(CancellationToken.None);
            Report(AgentStatus.Submitted, "The site confirmed your application. The job is now under Applied.");
        }
        catch (Exception) when (ct.IsCancellationRequested) { Report(AgentStatus.Stopped, "You stopped the agent."); }
        catch (AgentStopException ex) { Report(AgentStatus.Stopped, ex.Message); }
        catch (Exception ex)
        {
            // Browser errors can contain form text, so only the type is logged.
            log.LogError("Agent stopped by {ErrorType}", ex.GetType().Name);
            Report(AgentStatus.Stopped, filled
                ? "The page was closed before the agent saw a confirmation. If you sent the application, click \"I applied\" on the Jobs page."
                : _browser is { IsConnected: false }
                ? "The browser was closed." : "The page did not respond as expected, so the agent stopped.");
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
