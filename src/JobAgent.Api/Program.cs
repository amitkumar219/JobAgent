using System.Text.Json.Serialization;
using JobAgent.Agent;
using JobAgent.Api;
using JobAgent.Api.Practice;
using JobAgent.Core;
using JobAgent.Infrastructure;
using Microsoft.EntityFrameworkCore;

var background = args.Contains(AutoStart.BackgroundSwitch);
var builder = WebApplication.CreateBuilder(args.Where(a => a != AutoStart.BackgroundSwitch).ToArray());
if (background)
{
    AutoStart.HideWindow();
    builder.Logging.ClearProviders();
}
builder.Services.AddDbContext<JobAgentDb>(o => o.UseSqlServer(builder.Configuration.GetConnectionString("Default")));
builder.Services.AddSingleton<ISecretStore>(new WindowsSecretStore(builder.Configuration["Vault:Prefix"] ?? "JobAgent:"));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<VaultService>();
builder.Services.AddScoped<DecisionService>();
builder.Services.AddScoped<ProfileService>();
builder.Services.AddSingleton<AgentRunner>();
builder.Services.AddHttpClient<JobFeeds>(http =>
{
    http.Timeout = TimeSpan.FromSeconds(60);
    http.DefaultRequestHeaders.UserAgent.ParseAdd("JobAgent/1.0");
});
builder.Services.AddScoped<JobSearchService>();
builder.Services.AddScoped<AlertService>();
builder.Services.AddHttpClient<ClaudeResumeWriter>(http => http.Timeout = TimeSpan.FromMinutes(5));
builder.Services.AddScoped<ResumeService>();
builder.Services.AddScoped<ApplyService>();
builder.Services.AddScoped<QueueService>();
builder.Services.AddSingleton<IPdfPrinter, ChromePdfPrinter>();
builder.Services.AddSingleton<QueueWorker>();
builder.Services.AddHostedService(s => s.GetRequiredService<QueueWorker>());
builder.Services.AddSingleton<IDesktopAlerts, WindowsAlerts>();
builder.Services.AddSingleton(s => new AutoStart(s.GetRequiredService<IHostEnvironment>()));
builder.Services.AddSingleton<JobMonitor>();
builder.Services.AddHostedService(s => s.GetRequiredService<JobMonitor>());
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

var app = builder.Build();

try
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<JobAgentDb>().Database.MigrateAsync();
}
catch (Exception) when (background)
{
    // Nobody sees an error of a hidden start, so a notification says it.
    app.Services.GetRequiredService<IDesktopAlerts>().Show("Job Agent could not start", "The database did not open. Start Job Agent yourself to see the reason.");
    return;
}

// The practice career site has its own address, so the vault treats it as a separate site.
var practiceUrl = app.Configuration["PracticeUrl"] ?? "http://localhost:5211";
var practicePort = new Uri(practiceUrl).Port;
app.MapWhen(c => c.Connection.LocalPort == practicePort, branch => branch.Run(new PracticeSite().HandleAsync));

app.UseDefaultFiles();
app.UseStaticFiles();

// Another website open in the same browser cannot send this header without permission,
// so it cannot call this local API.
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api") && context.Request.Headers["X-JobAgent"] != "1")
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    try { await next(); }
    catch (UserInputException ex)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new { error = ex.Message });
    }
});

var api = app.MapGroup("/api");

api.MapGet("/accounts", async (JobAgentDb db, CancellationToken ct) =>
    await db.Accounts.AsNoTracking().OrderBy(a => a.CompanyName).ToListAsync(ct));

api.MapPost("/accounts", async (AccountInput input, VaultService vault, CancellationToken ct) =>
    await vault.AddAsync(input.CompanyName, input.SiteUrl, input.LoginEmail, input.Password, input.Approved, ct));

api.MapDelete("/accounts/{id:int}", async (int id, VaultService vault, CancellationToken ct) =>
    await vault.DeleteAsync(id, ct) ? Results.NoContent() : Results.NotFound());

api.MapPut("/accounts/{id:int}/password", async (int id, PasswordInput input, VaultService vault, CancellationToken ct) =>
    await vault.ChangePasswordAsync(id, input.Password, ct) ? Results.NoContent() : Results.NotFound());

api.MapDelete("/accounts", async (VaultService vault, CancellationToken ct) =>
{
    await vault.DeleteAllAsync(ct);
    return Results.NoContent();
});

api.MapGet("/settings", async (JobAgentDb db, CancellationToken ct) => await db.Settings.AsNoTracking().SingleAsync(ct));

api.MapPut("/settings", async (SettingsInput input, JobAgentDb db, TimeProvider clock, CancellationToken ct) =>
{
    if (input.MinMatchScore is < 50 or > 100) throw new UserInputException("The minimum match must be 50 to 100.");
    if (input.DailyLimit is < 1 or > 25) throw new UserInputException("The daily limit must be 1 to 25.");
    var settings = await db.Settings.SingleAsync(ct);
    (settings.AutoSubmit, settings.MinMatchScore, settings.DailyLimit) = (input.AutoSubmit, input.MinMatchScore, input.DailyLimit);
    settings.TrustSavedAnswers = input.TrustSavedAnswers ?? settings.TrustSavedAnswers;
    db.Activity.Add(new ActivityEntry
    {
        At = clock.GetUtcNow(),
        Action = "Rules changed",
        Detail = $"Automatic submit {(input.AutoSubmit ? "on" : "off")}, saved legal answers {(settings.TrustSavedAnswers ? "allowed" : "ask me")}, minimum {input.MinMatchScore}%, limit {input.DailyLimit} a day",
    });
    await db.SaveChangesAsync(ct);
    return settings;
});

api.MapGet("/queue", async (QueueService queue, QueueWorker worker, CancellationToken ct) =>
    new QueueView(worker.Paused, worker.Message, await queue.ListAsync(ct)));

api.MapPut("/queue/settings", async (QueueInput input, JobAgentDb db, QueueWorker worker, TimeProvider clock, CancellationToken ct) =>
{
    var settings = await db.Settings.SingleAsync(ct);
    (settings.AutoQueue, settings.AutoTailor, settings.AutoApprove, settings.RunQueue) = (input.AutoQueue, input.AutoTailor, input.AutoApprove, input.RunQueue);
    static string On(bool on) => on ? "on" : "off";
    db.Activity.Add(new ActivityEntry
    {
        At = clock.GetUtcNow(),
        Action = "Queue changed",
        Detail = $"Add matches {On(input.AutoQueue)}, write drafts {On(input.AutoTailor)}, approve drafts {On(input.AutoApprove)}, open applications {On(input.RunQueue)}",
    });
    await db.SaveChangesAsync(ct);
    worker.Resume();
    return settings;
});

api.MapPost("/queue/resume", (QueueWorker worker) =>
{
    worker.Resume();
    return Results.NoContent();
});

// Closes the open application and goes on with the next one.
api.MapPost("/queue/skip", async (AgentRunner agent) =>
{
    await agent.StopAsync();
    return agent.State;
});

api.MapPost("/jobs/{id:int}/queue", async (int id, QueueService queue, CancellationToken ct) =>
    await queue.AddAsync(id, ct) ? Results.NoContent() : Results.NotFound());

api.MapDelete("/jobs/{id:int}/queue", async (int id, QueueService queue, CancellationToken ct) =>
    await queue.RemoveAsync(id, ct) ? Results.NoContent() : Results.NotFound());

api.MapPost("/decision", async (DecisionRequest request, DecisionService decisions, CancellationToken ct) =>
    await decisions.DecideAsync(request, ct));

api.MapGet("/activity", async (JobAgentDb db, CancellationToken ct) =>
    await db.Activity.AsNoTracking().OrderByDescending(a => a.Id).Take(100).ToListAsync(ct));

api.MapGet("/profile", async (ProfileService profiles, CancellationToken ct) => await profiles.GetAsync(ct));

api.MapPut("/profile", async (ProfileDetails input, ProfileService profiles, CancellationToken ct) =>
    await profiles.SaveAsync(input, ct));

api.MapPost("/profile/resume", async (string name, HttpRequest request, ProfileService profiles, CancellationToken ct) =>
{
    if (request.ContentLength is null or > ProfileService.MaxResumeBytes)
        throw new UserInputException("The resume must be smaller than 5 MB.");
    using var file = new MemoryStream();
    await request.Body.CopyToAsync(file, ct);
    return await profiles.SaveResumeAsync(name, file.ToArray(), ct);
});

api.MapGet("/answers", async (JobAgentDb db, CancellationToken ct) =>
    await db.Answers.AsNoTracking().OrderBy(a => a.Question).ToListAsync(ct));

api.MapPost("/answers", async (AnswerInput input, ProfileService profiles, CancellationToken ct) =>
    await profiles.SaveAnswerAsync(input.Question, input.Answer, ct));

api.MapDelete("/answers/{id:int}", async (int id, JobAgentDb db, CancellationToken ct) =>
    await db.Answers.Where(a => a.Id == id).ExecuteDeleteAsync(ct) > 0 ? Results.NoContent() : Results.NotFound());

api.MapGet("/agent", (AgentRunner agent) => agent.State);

api.MapPost("/agent/practice", async (PracticeInput input, JobAgentDb db, VaultService vault, ResumeService resumes, AgentRunner agent, CancellationToken ct) =>
{
    // An unapproved or deleted resume stops here. The agent never falls back to another file by itself.
    (string, byte[])? tailored = input.ResumeId is not { } resumeId ? null
        : await resumes.FileAsync(resumeId, ct) ?? throw new UserInputException("This tailored resume no longer exists. Choose another one.");
    SiteAddress.TryGetSite(practiceUrl, out var site);
    var saved = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Site == site, ct);
    if (saved is not null && input.NewAccount)
    {
        await vault.DeleteAsync(saved.Id, ct);
        saved = null;
    }
    if (saved is null)
        await vault.AddAsync("Practice Company", practiceUrl, "practice@example.com", null, approved: true, ct);
    var options = string.Join('&', new[] { input.SecurityCheck ? "check=1" : "", input.NewAccount ? "new=1" : "" }.Where(o => o.Length > 0));
    await agent.StartAsync($"{practiceUrl}/?{options}", tailored);
    return agent.State;
});

api.MapGet("/jobs/{id:int}/apply", async (int id, ApplyService applying, CancellationToken ct) =>
    await applying.PlanAsync(id, ct) is { } plan ? Results.Ok(plan) : Results.NotFound());

// Opens the real form and fills it in. The user presses Submit, unless every rule for automatic submit is met.
api.MapPost("/jobs/{id:int}/apply", async (int id, ApplyInput input, ApplyService applying, AgentRunner agent, CancellationToken ct) =>
{
    if (await applying.StartAsync(id, input.ApproveAccount, ct) is not { } start) return Results.NotFound();
    await agent.StartAsync(start.Url, start.Tailored, new AgentJob(id, start.Title, start.Assisted));
    return Results.Ok(agent.State);
});

api.MapPost("/agent/continue", (AgentRunner agent) =>
{
    agent.Continue();
    return agent.State;
});

api.MapPost("/agent/stop", async (AgentRunner agent, QueueWorker worker) =>
{
    // Otherwise the queue would open the next application at once.
    worker.Pause();
    await agent.StopAsync();
    return agent.State;
});

api.MapGet("/jobs", async (JobStatus status, JobSearchService jobs, CancellationToken ct) => await jobs.ListAsync(status, ct));

api.MapPost("/jobs", async (JobInput input, JobSearchService jobs, CancellationToken ct) => new { id = await jobs.AddJobAsync(input, ct) });

api.MapPut("/jobs/{id:int}/status", async (int id, StatusInput input, JobSearchService jobs, CancellationToken ct) =>
    await jobs.SetStatusAsync(id, input.Status, ct) ? Results.NoContent() : Results.NotFound());

api.MapGet("/monitor", async (JobMonitor monitor, JobAgentDb db, CancellationToken ct) =>
    monitor.State(await db.Search.Select(s => s.LastCheckedAt).SingleAsync(ct)));

api.MapPost("/monitor/check", async (JobMonitor monitor, JobAgentDb db, TimeProvider clock, CancellationToken ct) =>
{
    var search = await db.Search.AsNoTracking().SingleAsync(ct);
    if (search.Titles.Length == 0) throw new UserInputException("Save your job search first.");
    if (clock.GetUtcNow() - search.LastCheckedAt < TimeSpan.FromMinutes(5))
        throw new UserInputException("The companies were checked less than 5 minutes ago.");
    monitor.RequestCheck();
    return monitor.State(search.LastCheckedAt);
});

api.MapGet("/search", async (JobAgentDb db, CancellationToken ct) => await db.Search.AsNoTracking().SingleAsync(ct));

api.MapPut("/search", async (SearchInput input, JobSearchService jobs, JobMonitor monitor, CancellationToken ct) =>
{
    var search = await jobs.SaveSearchAsync(input, ct);
    if (search.LastCheckedAt is null) monitor.RequestCheck();
    return search;
});

api.MapGet("/sources", async (JobAgentDb db, CancellationToken ct) =>
    await db.Sources.AsNoTracking().Where(s => s.Feed != FeedType.Manual).OrderBy(s => s.Name).ToListAsync(ct));

api.MapPost("/sources", async (SourceInput input, JobSearchService jobs, JobAgentDb db, JobMonitor monitor, CancellationToken ct) =>
{
    var source = await jobs.AddSourceAsync(input.Name, input.Url, ct);
    if (await db.Search.AnyAsync(s => s.Titles != "", ct)) monitor.RequestCheck();
    return source;
});

api.MapPut("/sources/{id:int}", async (int id, SourceSwitch input, JobAgentDb db, CancellationToken ct) =>
    await db.Sources.Where(s => s.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Enabled, input.Enabled), ct) > 0
        ? Results.NoContent() : Results.NotFound());

api.MapGet("/alerts", async (AlertService alerts, CancellationToken ct) => await alerts.GetAsync(ct));

api.MapPut("/alerts", async (AlertInput input, AlertService alerts, CancellationToken ct) => await alerts.SaveAsync(input, ct));

api.MapPost("/alerts/desktop-test", (IDesktopAlerts desktop) =>
{
    desktop.Show("Job Agent test", "Windows notifications are working.");
    return Results.NoContent();
});

api.MapGet("/learning", async (JobSearchService jobs, CancellationToken ct) => await jobs.LearningAsync(ct));

api.MapGet("/app", async (AutoStart start, JobAgentDb db, CancellationToken ct) =>
    new { autoStart = start.Enabled, desktop = await db.Alerts.Select(a => a.Desktop).SingleAsync(ct) });

api.MapPut("/app", async (AppInput input, AutoStart start, JobAgentDb db, CancellationToken ct) =>
{
    start.Enabled = input.AutoStart;
    await db.Alerts.ExecuteUpdateAsync(a => a.SetProperty(x => x.Desktop, input.Desktop), ct);
    return new { autoStart = start.Enabled, desktop = input.Desktop };
});

// The only way to close the app when Windows started it hidden.
api.MapPost("/app/stop", (IHostApplicationLifetime lifetime) =>
{
    _ = Task.Delay(500).ContinueWith(_ => lifetime.StopApplication());
    return Results.NoContent();
});

api.MapPost("/alerts/test", async (AlertService alerts, CancellationToken ct) =>
{
    await alerts.SendTestAsync(ct);
    return Results.NoContent();
});

api.MapGet("/resumes", async (ResumeService resumes, CancellationToken ct) => await resumes.ListAsync(ct));

api.MapGet("/resumes/preview", async (ResumeService resumes, CancellationToken ct) => await resumes.PreviewAsync(ct));

api.MapGet("/jobs/{id:int}/resume", async (int id, ResumeService resumes, CancellationToken ct) =>
    await resumes.GetAsync(id, ct) is { } view ? Results.Ok(view) : Results.NotFound());

api.MapGet("/jobs/{id:int}/ats", async (int id, ResumeService resumes, CancellationToken ct) =>
    await resumes.CheckAsync(id, ct) is { } check ? Results.Ok(check) : Results.NotFound());

// Not tied to the browser request: once Claude has started, the paid draft is saved even if the page is closed.
api.MapPost("/jobs/{id:int}/resume", async (int id, ResumeService resumes) =>
    await resumes.CreateAsync(id) is { } view ? Results.Ok(view) : Results.NotFound());

api.MapPost("/resumes/{id:int}/approve", async (int id, ApproveInput input, ResumeService resumes, CancellationToken ct) =>
    await resumes.ApproveAsync(id, input.KeepOriginal, ct, input.Edited, input.Skills) is { } view ? Results.Ok(view) : Results.NotFound());

api.MapGet("/resumes/{id:int}/file", async (int id, ResumeService resumes, CancellationToken ct) =>
    await resumes.FileAsync(id, ct) is { } file
        ? Results.File(file.File, "application/vnd.openxmlformats-officedocument.wordprocessingml.document", file.Name) : Results.NotFound());

api.MapGet("/resumes/{id:int}/pdf", async (int id, ResumeService resumes, IPdfPrinter printer, CancellationToken ct) =>
    await resumes.PdfAsync(id, printer, ct) is { } file ? Results.File(file.File, "application/pdf", file.Name) : Results.NotFound());

api.MapGet("/ai-key", (ClaudeResumeWriter writer) => new { saved = writer.HasKey });

api.MapPut("/ai-key", (KeyInput input, ClaudeResumeWriter writer) =>
{
    writer.SaveKey(input.Key);
    return new { saved = true };
});

api.MapDelete("/ai-key", (ClaudeResumeWriter writer) =>
{
    writer.DeleteKey();
    return new { saved = false };
});

var address = AppAddress.Of(app.Configuration);
try { app.Run(); }
catch (IOException) when (!background)
{
    Console.WriteLine($"Job Agent could not start, because its address is in use. It is probably already running at {address}");
}
catch (IOException) { /* Already running. */ }

record ApproveInput(string[]? KeepOriginal, Dictionary<string, string>? Edited, string[]? Skills);
record QueueInput(bool AutoQueue, bool AutoTailor, bool AutoApprove, bool RunQueue);
record KeyInput(string? Key);
record StatusInput(JobStatus Status);
record SourceInput(string? Name, string? Url);
record SourceSwitch(bool Enabled);
record AnswerInput(string? Question, string? Answer);
record PracticeInput(bool SecurityCheck, bool NewAccount, int? ResumeId);
record ApplyInput(bool ApproveAccount);
record PasswordInput(string? Password);
record AppInput(bool AutoStart, bool Desktop);
record AccountInput(string? CompanyName, string? SiteUrl, string? LoginEmail, string? Password, bool Approved);
record SettingsInput(bool AutoSubmit, int MinMatchScore, int DailyLimit, bool? TrustSavedAnswers);
