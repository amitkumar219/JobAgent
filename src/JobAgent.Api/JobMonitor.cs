using JobAgent.Core;
using JobAgent.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace JobAgent.Api;

public record MonitorState(bool Checking, string Message, DateTimeOffset? LastCheckedAt);

/// <summary>While the app is running, checks companies every 6 hours, shows Windows notifications and sends the daily email.</summary>
public class JobMonitor(IServiceScopeFactory scopes, TimeProvider clock, IDesktopAlerts desktop, ILogger<JobMonitor> log) : BackgroundService
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(6);
    private readonly SemaphoreSlim _wake = new(0, 1);
    private volatile bool _requested;
    private volatile bool _checking;
    private volatile string _message = "";
    private DateTimeOffset _emailAfter;

    public MonitorState State(DateTimeOffset? lastChecked) => new(_checking || _requested, _message, lastChecked);

    public void RequestCheck()
    {
        _requested = true;
        try { _wake.Release(); } catch (SemaphoreFullException) { /* Already waking up. */ }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                log.LogError(ex, "Job check failed");
                _message = "The last job check failed. It will be tried again.";
            }
            finally { _checking = false; }
            try { await _wake.WaitAsync(TimeSpan.FromMinutes(1), stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<JobAgentDb>();
        var search = await db.Search.AsNoTracking().SingleAsync(ct);
        var requested = _requested;
        _checking = requested;
        _requested = false;
        if (search.Titles.Length == 0) return;

        var alerts = await db.Alerts.AsNoTracking().SingleAsync(ct);
        var emailDue = alerts.IsDue(clock.GetLocalNow()) && clock.GetUtcNow() >= _emailAfter;
        var age = clock.GetUtcNow() - (search.LastCheckedAt ?? DateTimeOffset.MinValue);
        // Check again just before an email, so it does not list closed jobs.
        if (requested || age > CheckEvery || (emailDue && age > TimeSpan.FromHours(1)))
        {
            _checking = true;
            var added = await scope.ServiceProvider.GetRequiredService<JobSearchService>().CollectAsync(ct);
            _message = $"{added} new match{(added == 1 ? "" : "es")} found.";
            _checking = false;
            // Someone who just clicked "Check now" is already looking at the list.
            if (added > 0 && alerts.Desktop && !requested) desktop.Show(added == 1 ? "1 new job match" : $"{added} new job matches", "Click to see them in Job Agent.");
        }

        if (!emailDue) return;
        try { await scope.ServiceProvider.GetRequiredService<AlertService>().SendDailyAsync(ct); }
        catch (UserInputException ex)
        {
            _message = $"Daily email: {ex.Message}";
            _emailAfter = clock.GetUtcNow().AddHours(1);
        }
    }
}
