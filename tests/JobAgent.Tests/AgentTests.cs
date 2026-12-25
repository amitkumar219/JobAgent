using System.Collections.Concurrent;
using JobAgent.Agent;
using JobAgent.Api.Practice;
using JobAgent.Core;
using JobAgent.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Playwright;

namespace JobAgent.Tests;

/// <summary>Starts the practice site, a temporary database and hidden Chrome, with dummy details.</summary>
public abstract class AgentTestBase : IAsyncLifetime, IAgentProgress
{
    protected const string Password = "dummy-Practice-1!";
    protected readonly string _id = Guid.NewGuid().ToString("N");
    protected readonly PracticeSite _site = new() { ExpectedPassword = Password };
    protected readonly ConcurrentQueue<(AgentStatus Status, string Message)> _log = new();
    protected readonly ConcurrentQueue<FieldResult> _fields = new();
    protected readonly UserProfile _profile = new()
    {
        FirstName = "Dummy", LastName = "Person", Email = "dummy@example.com", Phone = "0000000000", City = "Pune", Country = "India",
        CurrentTitle = "Tester", CurrentCompany = "Example Ltd", YearsExperience = "4", ResumeName = "dummy.pdf", ResumeFile = "%PDF-dummy"u8.ToArray(),
    };
    protected readonly List<SavedAnswer> _answers =
    [
        Answer("What is your notice period?", "30 days"),
        Answer("Are you willing to relocate", "Yes"),
        Answer("What is your expected salary?", "Dummy amount"),
    ];
    protected WebApplication _web = null!;
    protected string _url = "";
    protected JobAgentDb _db = null!;
    protected WindowsSecretStore _secrets = null!;
    protected VaultService _vault = null!;
    protected IPlaywright _playwright = null!;
    protected IBrowser _browser = null!;
    protected IPage _page = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        // The app's settings file is copied beside the tests and allows only "localhost".
        builder.Configuration["AllowedHosts"] = "127.0.0.1";
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _web = builder.Build();
        _web.Run(_site.HandleAsync);
        await _web.StartAsync();
        _url = _web.Urls.Single();

        _db = new JobAgentDb(new DbContextOptionsBuilder<JobAgentDb>().UseSqlServer(
            $@"Server=(localdb)\JobAgent;Database=JobAgentTest_{_id};Integrated Security=true;TrustServerCertificate=true").Options);
        await _db.Database.MigrateAsync();
        _secrets = new WindowsSecretStore($"JobAgentTest_{_id}:");
        _vault = new VaultService(_db, _secrets, TimeProvider.System);

        _playwright = await Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync(new() { Channel = "chrome", Headless = true });
        _page = await _browser.NewPageAsync();
    }

    public async Task DisposeAsync()
    {
        await _browser.CloseAsync();
        _playwright.Dispose();
        await _web.DisposeAsync();
        _secrets.DeleteAll();
        await _db.Database.EnsureDeletedAsync();
        await _db.DisposeAsync();
    }

    void IAgentProgress.Report(AgentStatus status, string message) => _log.Enqueue((status, message));
    protected volatile bool _continue;
    bool IAgentProgress.TakeContinue()
    {
        var was = _continue;
        _continue = false;
        return was;
    }
    void IAgentProgress.Report(FieldResult field) => _fields.Enqueue(field);

    protected static SavedAnswer Answer(string question, string answer) =>
        new() { Question = question, QuestionKey = AnswerFinder.Simplify(question), Answer = answer };

    protected Task Approve(string password = Password) =>
        _vault.AddAsync("Practice", _url, "dummy@example.com", password, approved: true);

    protected Task Run(string path = "/") =>
        new FormAgent(_page, _vault, _profile, _answers, this)
        {
            UserTimeout = TimeSpan.FromSeconds(15), PageTimeout = TimeSpan.FromSeconds(4),
        }.RunAsync(_url + path);

    protected async Task<string> Asked(Task run, string text)
    {
        var until = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < until)
        {
            if (run.IsFaulted) await run;
            var found = _log.FirstOrDefault(l => l.Status == AgentStatus.NeedsYou && l.Message.Contains(text));
            if (found.Message is not null) return found.Message;
            await Task.Delay(100);
        }
        throw new TimeoutException($"The agent never asked about: {text}");
    }

    protected async Task OpenForm(string name)
    {
        await _page.RouteAsync("**/acme/1/apply*", async r => await r.FulfillAsync(new()
        {
            ContentType = "text/html; charset=utf-8",
            Body = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Forms", $"{name}.html")),
        }));
    }

    protected FormAgent JobAgent() => new(_page, _vault, _profile, _answers, this) { PageTimeout = TimeSpan.FromSeconds(4), AllowSignIn = false };
    protected FieldStatus StatusOf(string label) => _fields.Single(f => f.Label == label).Status;
}

/// <summary>Runs the real agent against the practice site and copies of Lever and Greenhouse forms.</summary>
public sealed class AgentTests : AgentTestBase, IDesktopAlerts
{
    private readonly ConcurrentQueue<string> _shown = new();
    void IDesktopAlerts.Show(string title, string text) => _shown.Enqueue(title);

    private async Task CompletePersonalPage(Task run)
    {
        await Asked(run, "Voluntary Disclosures");
        Assert.Equal("", await _page.GetByLabel("Gender").InputValueAsync());
        Assert.False(await _page.GetByLabel("I accept the practice terms").IsCheckedAsync());
        await _page.GetByLabel("Gender").SelectOptionAsync("I do not wish to answer");
        await _page.GetByLabel("I accept the practice terms").CheckAsync();
        await ClickNext();
    }

    private Task ClickNext() => _page.GetByRole(AriaRole.Button, new() { Name = "Next", Exact = true }).ClickAsync();

    [Fact]
    public async Task Fills_the_whole_form_and_stops_at_review_without_submitting()
    {
        await Approve();
        var run = Run();
        await CompletePersonalPage(run);
        await run;

        Assert.Equal(AgentStatus.ReadyForReview, _log.Last().Status);
        var review = await _page.Locator("dl").InnerTextAsync();
        foreach (var text in new[] { "Dummy", "Person", "Pune", "India", "Tester", "dummy.pdf", "30 days", "Yes", "Dummy amount" })
            Assert.Contains(text, review);
        Assert.Contains(_fields, f => f.Status == FieldStatus.Filled && f.Label.EndsWith(": dummy.pdf"));
        Assert.Contains(_fields, f => f is { Label: "How did you hear about us?", Status: FieldStatus.LeftEmpty });
        Assert.Equal("Submit", await _page.Locator("button").InnerTextAsync());
        Assert.Equal(0, _site.Submissions);
        Assert.DoesNotContain(_log, l => l.Message.Contains(Password));
    }

    [Fact]
    public async Task Asks_for_unknown_answers_and_waits_at_a_security_check()
    {
        await Approve();
        _answers.RemoveAll(a => a.Question.Contains("salary"));
        var run = Run("/?check=1");

        await Asked(run, "security check");
        await _page.GetByLabel("Enter any 6 digits").FillAsync("123456");
        await ClickNext();

        var message = await Asked(run, "salary");
        Assert.DoesNotContain("notice period", message);
        await _page.GetByLabel("What is your expected salary?").FillAsync("typed by user");
        await ClickNext();

        await CompletePersonalPage(run);
        await run;
        Assert.Contains("typed by user", await _page.Locator("dl").InnerTextAsync());
        Assert.Equal(0, _site.Submissions);
    }

    [Fact]
    public async Task Wrong_password_is_tried_only_once()
    {
        await Approve("dummy-wrong");
        var error = await Assert.ThrowsAsync<AgentStopException>(() => Run());
        Assert.Contains("did not accept the login", error.Message);
        Assert.Equal(1, await _db.Activity.CountAsync(a => a.Action == "Password used"));
    }

    [Fact]
    public async Task Site_without_an_approved_login_gets_nothing()
    {
        var error = await Assert.ThrowsAsync<AgentStopException>(() => Run());
        Assert.Contains("no approved login", error.Message);
        Assert.Equal("", await _page.GetByLabel("Password").InputValueAsync());
    }

    [Fact]
    public async Task Login_form_that_posts_to_another_site_is_refused()
    {
        await Approve();
        await _page.RouteAsync("**/other", r => r.FulfillAsync(new()
        {
            ContentType = "text/html",
            Body = "<h2>Sign In</h2><form action='https://evil.example/steal'><input type=email><input type=password><button>Sign In</button></form>",
        }));
        var error = await Assert.ThrowsAsync<AgentStopException>(() => Run("/other"));
        Assert.Contains("another site", error.Message);
        Assert.Equal("", await _page.Locator("input[type=password]").InputValueAsync());
    }

    [Fact]
    public async Task Fills_a_lever_form_and_notices_when_the_user_sends_it()
    {
        await OpenForm("lever");
        var agent = JobAgent();
        await agent.RunAsync(_url + "/acme/1/apply");

        Assert.Equal(AgentStatus.ReadyForReview, _log.Last().Status);
        Assert.Contains("Please complete: Which location are you applying for?. Nothing", _log.Last().Message);
        Assert.Equal("Dummy Person", await _page.Locator("[name=name]").InputValueAsync());
        Assert.Equal("Example Ltd", await _page.Locator("[name=org]").InputValueAsync());
        Assert.Equal("Pune, Maharashtra, India", await _page.Locator("[name=location]").InputValueAsync());
        Assert.True(await _page.Locator("[name=r1][value=Yes]").IsCheckedAsync());
        Assert.Equal(FieldStatus.Filled, StatusOf("Resume/CV: dummy.pdf"));
        Assert.Equal(FieldStatus.LeftEmpty, StatusOf("I identify my ethnicity as"));

        var watching = agent.WaitForSentAsync();
        await Task.Delay(1200);
        Assert.False(watching.IsCompleted);
        Assert.False(await _page.EvaluateAsync<bool>("() => !!window.sent"));
        await _page.Locator("#btn-submit").ClickAsync();
        await watching.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_new_answer_is_filled_in_while_the_form_waits_for_review()
    {
        await OpenForm("lever");
        var saved = _answers.ToList();
        var agent = new FormAgent(_page, _vault, _profile, _answers, this)
        {
            PageTimeout = TimeSpan.FromSeconds(4), AllowSignIn = false, ReloadAnswers = _ => Task.FromResult<IReadOnlyList<SavedAnswer>>(saved),
        };
        await agent.RunAsync(_url + "/acme/1/apply");
        var open = _fields.Single(f => f.Label.StartsWith("Which location"));
        Assert.Equal(("select", "Noida, Mumbai"), (open.Kind, string.Join(", ", open.Options!.Where(o => !o.StartsWith("Select")))));

        var watching = agent.WaitForSentAsync();
        saved.Add(Answer(open.Label, "Mumbai"));
        _continue = true;
        for (var i = 0; i < 50 && _log.Last().Message.Contains("Which location") | _log.Last().Status != AgentStatus.ReadyForReview; i++) await Task.Delay(200);
        Assert.Equal(AgentStatus.ReadyForReview, _log.Last().Status);
        Assert.DoesNotContain("Please complete", _log.Last().Message);
        Assert.Equal("2", await _page.Locator("[name=opportunityLocationId]").InputValueAsync());
        Assert.False(await _page.EvaluateAsync<bool>("() => !!window.sent"));
        await _page.Locator("#btn-submit").ClickAsync();
        await watching.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task On_an_unknown_site_the_user_opens_the_form_and_the_agent_never_submits()
    {
        var form = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Forms", "lever.html"));
        await _page.Context.RouteAsync("**/job", r => r.FulfillAsync(new() { ContentType = "text/html", Body = "<h1>Job</h1><a href='/form' target=_blank>Apply</a>" }));
        await _page.Context.RouteAsync("**/form", r => r.FulfillAsync(new() { ContentType = "text/html; charset=utf-8", Body = form }));
        var agent = new FormAgent(_page, _vault, _profile, _answers, this) { PageTimeout = TimeSpan.FromSeconds(4), UserTimeout = TimeSpan.FromSeconds(20), Assisted = true };
        var run = agent.RunAsync(_url + "/job");
        await Asked(run, "open the application form");
        Assert.Empty(_fields);

        var tab = await _page.Context.RunAndWaitForPageAsync(() => _page.GetByText("Apply").ClickAsync());
        await tab.Locator("[name=name]").WaitForAsync();
        _continue = true;
        await run;
        Assert.Equal(AgentStatus.ReadyForReview, _log.Last().Status);
        Assert.Equal("Dummy Person", await tab.Locator("[name=name]").InputValueAsync());
        Assert.False(agent.PressedSubmit);
        Assert.False(await tab.EvaluateAsync<bool>("() => !!window.sent"));
    }

    [Fact]
    public async Task Fills_a_greenhouse_form_and_leaves_sensitive_questions_to_the_user()
    {
        await OpenForm("greenhouse");
        var agent = JobAgent();
        await agent.RunAsync(_url + "/acme/1/apply");

        Assert.Contains("Please complete: Do you need visa sponsorship?, Gender. Nothing", _log.Last().Message);
        Assert.Equal(["India +91", "Yes"], await _page.Locator(".select__single-value").AllInnerTextsAsync());
        Assert.Equal("0000000000", await _page.Locator("#phone").InputValueAsync());
        Assert.Equal(FieldStatus.Filled, StatusOf("Resume/CV: dummy.pdf"));
        Assert.Equal(FieldStatus.LeftEmpty, StatusOf("Cover Letter"));
        Assert.Equal(FieldStatus.LeftEmpty, StatusOf("Preferred First Name"));

        var watching = agent.WaitForSentAsync();
        await Task.Delay(1200);
        Assert.False(watching.IsCompleted);
        // Stands for the user answering the questions that were left open.
        await _page.EvaluateAsync("() => document.querySelectorAll('[aria-hidden][required]').forEach((e) => e.remove())");
        await _page.GetByRole(AriaRole.Button, new() { Name = "Submit application" }).ClickAsync();
        await watching.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_confirmed_application_is_recorded_once_and_a_closed_page_is_not()
    {
        // This form sends itself after two seconds, in place of the user.
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Configuration["AllowedHosts"] = "127.0.0.1";
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var web = builder.Build();
        web.MapGet("/apply", () => Results.Content("<h2>Job</h2><form><label>Email<input id=email></label><button>Submit</button></form><script>setTimeout(() => location = '/thanks', 4000)</script>", "text/html"));
        web.MapGet("/thanks", () => Results.Content("<h2>Job</h2>", "text/html"));
        await web.StartAsync();

        var services = new ServiceCollection()
            .AddDbContext<JobAgentDb>(o => o.UseSqlServer(_db.Database.GetConnectionString()))
            .AddSingleton<ISecretStore>(_secrets).AddSingleton(TimeProvider.System).AddScoped<VaultService>().AddScoped<JobSearchService>().AddScoped<DecisionService>();
        services.AddHttpClient<JobFeeds>();
        await using var provider = services.BuildServiceProvider();
        await using var runner = new AgentRunner(provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<AgentRunner>.Instance, this) { Headless = true };
        await _db.Alerts.ExecuteUpdateAsync(a => a.SetProperty(x => x.Desktop, true));
        var job = new Job { SourceId = 1, ExternalId = "1", Title = "Tester", Location = "", Url = "https://jobs.lever.co/acme/1", Description = "", Queue = QueueState.Queued };
        _db.Jobs.Add(job);
        await _db.SaveChangesAsync();

        async Task Until(AgentStatus status)
        {
            for (var i = 0; i < 100 && runner.State.Status != status; i++) await Task.Delay(200);
            Assert.Equal(status, runner.State.Status);
        }

        // Stopping before the confirmation records nothing.
        await runner.StartAsync(web.Urls.Single() + "/apply", null, new AgentJob(job.Id, "Tester, Acme"));
        await Until(AgentStatus.ReadyForReview);
        await Assert.ThrowsAsync<UserInputException>(() => runner.StartAsync(web.Urls.Single() + "/apply"));
        await runner.StopAsync();
        Assert.Equal(0, await _db.Applications.CountAsync());
        Assert.Equal((QueueState.Failed, "You stopped the agent."), await _db.Jobs.Select(j => new ValueTuple<QueueState, string>(j.Queue, j.QueueNote)).SingleAsync());
        Assert.Equal(["Application ready for your review"], _shown);

        await runner.StartAsync(web.Urls.Single() + "/apply", null, new AgentJob(job.Id, "Tester, Acme"));
        await Until(AgentStatus.Submitted);
        Assert.Equal("Application sent", _shown.Last());
        Assert.Equal("Tester, Acme", runner.State.Job);
        Assert.Equal("https://jobs.lever.co/acme/1", (await _db.Applications.SingleAsync()).JobKey);
        Assert.True((await _db.Applications.SingleAsync()).ByAgent);
        Assert.Equal(JobStatus.Applied, await _db.Jobs.Select(j => j.Status).SingleAsync());
        Assert.Equal(1, await _db.Activity.CountAsync(a => a.Action == "Application sent"));
    }

    [Fact]
    public async Task Real_job_forms_never_get_a_password()
    {
        await Approve();
        var error = await Assert.ThrowsAsync<AgentStopException>(() => JobAgent().RunAsync(_url + "/"));
        Assert.Contains("asks for a login", error.Message);
        Assert.Equal(0, await _db.Activity.CountAsync(a => a.Action == "Password used"));
    }

    [Theory]
    [InlineData("India +91", "India", false, true)]
    [InlineData("British Indian Ocean Territory +246", "India", false, false)]
    [InlineData("Pune, Maharashtra, India", "Pune, India", true, true)]
    [InlineData("Pune, Ohio, USA", "Pune, India", true, false)]
    [InlineData("Yes, with sponsorship", "Yes", false, false)]
    [InlineData("Pune", "", true, false)]
    public void Only_the_same_choice_is_picked(string choice, string answer, bool isPlace, bool expected) =>
        Assert.Equal(expected, ListChoice.Matches(choice, answer, isPlace));

    [Theory]
    [InlineData("First Name", "Dummy")]
    [InlineData("Reference's first name", null)]
    [InlineData("Country of passport", null)]
    [InlineData("Current CTC", null)]
    [InlineData("Who is your current or previous employer?", "Example Ltd")]
    [InlineData("Please select the country or countries you anticipate working in", null)]
    [InlineData("What is your notice period", "30 days")]
    public void Answers_are_never_guessed(string label, string? expected) =>
        Assert.Equal(expected, AnswerFinder.Find(label, "", _profile, _answers));
}
