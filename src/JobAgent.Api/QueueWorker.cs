using JobAgent.Agent;
using JobAgent.Core;
using JobAgent.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace JobAgent.Api;

public record QueueView(bool Paused, string Message, List<QueueItem> Items);

/// <summary>Prepares queued jobs and opens them one after another. Each part runs only if the user turned it on.</summary>
public class QueueWorker(IServiceScopeFactory scopes, AgentRunner agent, TimeProvider clock, ILogger<QueueWorker> log) : BackgroundService
{
    private volatile bool _paused;
    private volatile string _message = "";
    private DateTimeOffset _prepareAfter;

    public TimeSpan Every { get; init; } = TimeSpan.FromSeconds(5);
    public bool Paused => _paused;
    public string Message => _message;

    /// <summary>Nothing new is opened until the user continues. Used when the user stops the agent.</summary>
    public void Pause() => _paused = true;

    public void Resume() => (_paused, _message, _prepareAfter) = (false, "", default);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (UserInputException ex) { _message = ex.Message; }
            catch (Exception ex)
            {
                log.LogError(ex, "Queue failed");
                _message = "The queue had a problem. It will be tried again.";
            }
            try { await Task.Delay(Every, stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }

    public async Task RunOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var queue = scope.ServiceProvider.GetRequiredService<QueueService>();
        await queue.AddMatchesAsync(ct);
        if (_paused) return;
        if (clock.GetUtcNow() >= _prepareAfter && await queue.PrepareAsync(ct) is { } problem)
        {
            // The next draft would probably fail for the same reason, so nothing more is paid for now.
            _prepareAfter = clock.GetUtcNow().AddHours(1);
            _message = $"{problem} The next draft is tried in an hour.";
        }

        var db = scope.ServiceProvider.GetRequiredService<JobAgentDb>();
        if (agent.IsBusy || !await db.Settings.Select(s => s.RunQueue).SingleAsync(ct) || await queue.NextReadyAsync(ct) is not { } jobId) return;
        // The user can stop the agent while the next job is being chosen.
        if (_paused || await scope.ServiceProvider.GetRequiredService<ApplyService>().StartAsync(jobId, ct: ct) is not { } start) return;
        await agent.StartAsync(start.Url, start.Tailored, new AgentJob(jobId, start.Title, start.Assisted, FromQueue: true));
    }
}
