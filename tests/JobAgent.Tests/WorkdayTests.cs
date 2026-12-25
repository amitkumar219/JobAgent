using System.Text.Json;
using JobAgent.Agent;
using JobAgent.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;

namespace JobAgent.Tests;

/// <summary>Runs the real agent against a local copy of Workday's pages. No real account is created and nothing is sent.</summary>
public sealed class WorkdayTests : AgentTestBase
{
    private FormFacts? _facts;
    private int _beforeSubmit;

    private async Task<FormAgent> Start(ApplyAction action = ApplyAction.AskUser, bool trust = false)
    {
        await OpenForm("workday");
        _answers.Add(Answer("How did you hear about us?", "Company Website"));
        return new(_page, _vault, _profile, _answers, this)
        {
            TrustSavedAnswers = trust,
            PageTimeout = TimeSpan.FromSeconds(4), UserTimeout = TimeSpan.FromSeconds(15),
            Decide = (facts, _) =>
            {
                _facts = facts;
                return Task.FromResult(new ApplyDecision(action, ["Test reason."]));
            },
            BeforeSubmit = () =>
            {
                _beforeSubmit++;
                return Task.CompletedTask;
            },
        };
    }

    private Task SaveLogin(string? password) => _vault.AddAsync("Acme", _url, "dummy@example.com", password, approved: true);
    private string Job(string options = "") => $"{_url}/acme/1/apply?{options}";
    private Task<T> Log<T>(string name) => _page.EvaluateAsync<T>($"() => window.log.{name}");
    private Task<bool> Registered() => _db.Accounts.AsNoTracking().Select(a => a.Registered).SingleAsync();

    [Fact]
    public async Task Creates_the_approved_account_fills_every_page_and_stops_before_submit()
    {
        await SaveLogin(null);
        Assert.False(await Registered());
        await (await Start()).RunAsync(Job());

        Assert.Equal(AgentStatus.ReadyForReview, _log.Last().Status);
        Assert.Contains("Test reason.", _log.Last().Message);
        Assert.True(await Registered());
        Assert.Equal((1, 0), (await Log<int>("created"), await Log<int>("submits")));
        Assert.Equal(("India", "Dummy", "Person"), (await Log<string>("answers.country"),
            await Log<string>("answers['name--legalName--firstName']"), await Log<string>("answers['name--legalName--lastName']")));
        Assert.Equal(("Company Website", "Yes", "dummy.pdf"), (await Log<string>("answers.chosenSource"), await Log<string>("answers.relocate"), await Log<string>("answers.resume")));
        Assert.False(await _page.EvaluateAsync<bool>("() => !!window.wrongButton"));
        Assert.Equal(new FormFacts(0, false, false), _facts);
        Assert.DoesNotContain(_log, l => l.Message.Contains(_secrets.Find(_url)!.Password));
    }

    [Fact]
    public async Task Signs_in_after_the_new_account_was_confirmed_by_email()
    {
        await SaveLogin(null);
        var run = (await Start()).RunAsync(Job("confirm=1"));
        await Asked(run, "Open that link");
        Assert.True(await Registered());
        Assert.Equal((1, 1), (await Log<int>("created"), await Log<int>("signIns")));

        // The page is opened again after Continue, so the copy must know the account and that it is confirmed.
        await _page.AddInitScriptAsync($"addEventListener('DOMContentLoaded', () => {{ accounts['dummy@example.com'] = '{_secrets.Find(_url)!.Password}'; confirmEmail() }})");
        _continue = true;
        await run;
        Assert.Equal(AgentStatus.ReadyForReview, _log.Last().Status);
        Assert.Equal(0, await Log<int>("created"));
    }

    [Fact]
    public async Task An_existing_account_is_used_and_never_created_again()
    {
        await SaveLogin("another-password");
        await (await Start()).RunAsync(Job("exists=1"));
        Assert.Equal(AgentStatus.ReadyForReview, _log.Last().Status);
        Assert.Equal((0, 1), (await Log<int>("created"), await Log<int>("signIns")));
    }

    [Fact]
    public async Task An_email_that_already_has_an_account_stops_the_agent()
    {
        await SaveLogin(null);
        var error = await Assert.ThrowsAsync<AgentStopException>(async () => await (await Start()).RunAsync(Job("exists=1")));
        Assert.Contains("already has an account", error.Message);
        Assert.False(await Registered());

        // After the user saves the right password, the same company works.
        Assert.True(await _vault.ChangePasswordAsync(await _db.Accounts.Select(a => a.Id).SingleAsync(), "another-password"));
        await (await Start()).RunAsync(Job("exists=1"));
        Assert.Equal(AgentStatus.ReadyForReview, _log.Last().Status);
    }

    [Fact]
    public async Task No_account_is_created_without_approval()
    {
        var error = await Assert.ThrowsAsync<AgentStopException>(async () => await (await Start()).RunAsync(Job()));
        Assert.Contains("no approved login", error.Message);
        Assert.Equal(0, await Log<int>("created"));
        Assert.Equal("", await _page.Locator("[data-automation-id=password]").InputValueAsync());
    }

    [Fact]
    public async Task Waits_for_the_user_at_a_robot_check_and_a_personal_page()
    {
        await SaveLogin(null);
        var run = (await Start(ApplyAction.Submit)).RunAsync(Job("check=1&personal=1"));
        await Asked(run, "security check");
        await _page.EvaluateAsync("() => window.start()");
        await Asked(run, "Voluntary Disclosures");
        Assert.False(await _page.Locator("#agree").IsCheckedAsync());
        Assert.Equal(0, await Log<int>("submits"));
        await _page.Locator("#agree").CheckAsync();
        await _page.GetByRole(AriaRole.Button, new() { Name = "Save and Continue" }).ClickAsync();
        await run;
        Assert.Equal(1, await Log<int>("submits"));
    }

    [Fact]
    public async Task Submits_once_when_every_rule_is_met_and_sees_the_confirmation()
    {
        await SaveLogin(null);
        var agent = await Start(ApplyAction.Submit);
        await agent.RunAsync(Job());
        await agent.WaitForSentAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(agent.PressedSubmit);
        Assert.Equal((1, 1), (await Log<int>("submits"), _beforeSubmit));
    }

    [Fact]
    public async Task Tells_the_rules_about_salary_answers_and_hidden_robot_checks()
    {
        await SaveLogin(null);
        var agent = await Start();
        await agent.RunAsync(Job("salary=1&robot=1"));
        Assert.Equal(new FormFacts(0, true, true, true), _facts);
        Assert.False(agent.PressedSubmit);
        Assert.Equal(0, await Log<int>("submits"));
    }

    private void SaveHistory()
    {
        _profile.WorkJson = JsonSerializer.Serialize<WorkEntry[]>(
        [
            new("Tester", "Example Ltd", "Pune", "2022-04", "", true, "Tests forms"),
            new("Trainee", "Other Ltd", "Pune", "2020-01", "2022-03", false, "Learned"),
        ]);
        _profile.EducationJson = JsonSerializer.Serialize<EducationEntry[]>([new("Pune University", "B.Tech", "", "2016", "2020", "")]);
    }

    [Fact]
    public async Task History_adds_one_panel_for_each_saved_job_and_degree()
    {
        await SaveLogin(null);
        SaveHistory();
        await (await Start()).RunAsync(Job("history=1"));
        Assert.Equal(AgentStatus.ReadyForReview, _log.Last().Status);
        Assert.Equal(3, await Log<int>("panels"));
        async Task<string> Got(string id) => await Log<string>($"answers['{id}']");
        Assert.Equal(("Tester", "Example Ltd", "04", "2022", "Tests forms"), (await Got("w1-title"), await Got("w1-company"), await Got("w1-from-month"), await Got("w1-from-year"), await Got("w1-text")));
        Assert.True(await Log<bool>("answers['w1-now']"));
        Assert.False(await Log<bool>("answers['w2-now']"));
        Assert.Equal(("Trainee", "03", "2022"), (await Got("w2-title"), await Got("w2-end-month"), await Got("w2-end-year")));
        Assert.Equal("Pune University", await Got("e1-school"));
        Assert.Equal(new FormFacts(0, false, false), _facts);
        Assert.All(_fields.Where(f => f.Label.StartsWith("Work experience")), f => Assert.Equal("", f.Kind));
    }

    [Fact]
    public async Task History_read_by_the_site_is_completed_and_never_added_twice()
    {
        await SaveLogin(null);
        SaveHistory();
        await (await Start()).RunAsync(Job("history=1&parsed=1"));
        Assert.Equal(AgentStatus.ReadyForReview, _log.Last().Status);
        // Only the empty education section gets a panel.
        Assert.Equal(1, await Log<int>("panels"));
        Assert.Equal(("Tests forms", "04"), (await Log<string>("answers['w1-text']"), await Log<string>("answers['w1-from-month']")));
    }

    [Fact]
    public async Task Saved_ticks_are_used_only_for_the_exact_question()
    {
        await SaveLogin(null);
        _answers.Add(Answer("Which shifts can you work?", "Day"));
        await (await Start()).RunAsync(Job("ticks=1"));
        Assert.Equal((true, false), (await Log<bool>("answers.day"), await Log<bool>("answers.night")));
        Assert.Equal(new FormFacts(0, true, false, true), _facts);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Personal_page_passes_alone_only_with_permission_and_a_saved_answer(bool trust, bool saved)
    {
        await SaveLogin(null);
        if (saved) _answers.Add(Answer("I accept the terms", "Yes"));
        var run = (await Start(trust: trust)).RunAsync(Job("personal=1"));
        if (trust && saved)
        {
            await run;
            Assert.DoesNotContain(_log, l => l.Status == AgentStatus.NeedsYou);
            Assert.Equal(new FormFacts(0, true, false, true), _facts);
            return;
        }
        await Asked(run, "Voluntary Disclosures");
        Assert.Equal(saved, await _page.Locator("#agree").IsCheckedAsync());
        Assert.Null(_facts);
        if (!saved) _answers.Add(Answer("I accept the terms", "Yes"));
        _continue = true;
        await run;
        Assert.Equal(AgentStatus.ReadyForReview, _log.Last().Status);
        Assert.True(await Log<bool>("answers.agree"));
    }

    [Fact]
    public async Task Fills_an_ashby_form_and_names_its_questions()
    {
        await OpenForm("ashby");
        _answers.Add(Answer("Location", "Pune, India"));
        await JobAgent().RunAsync(_url + "/acme/1/apply");
        Assert.Contains("Please complete: Which languages do you speak?. Nothing", _log.Last().Message);
        Assert.Equal("Pune, Maharashtra, India", await _page.Locator("[role=combobox]").InputValueAsync());
        Assert.True(await _page.Locator("#r1-0").IsCheckedAsync());
        Assert.Equal(FieldStatus.LeftEmpty, StatusOf("What is your gender identity?"));
        Assert.All(_fields, f => Assert.Equal("Software Engineer", f.Page));
    }

    [Fact]
    public async Task Finds_the_next_button_again_after_the_upload_box_disappears()
    {
        await SaveLogin(null);
        await (await Start()).RunAsync(Job("quick=1"));
        Assert.Equal(AgentStatus.ReadyForReview, _log.Last().Status);
        Assert.Equal("dummy.pdf", await Log<string>("answers.resume"));
    }

    [Fact]
    public async Task An_empty_page_gives_a_clear_reason()
    {
        await _page.RouteAsync("**/empty", r => r.FulfillAsync(new() { ContentType = "text/html", Body = "<p></p>" }));
        var agent = new FormAgent(_page, _vault, _profile, _answers, this) { PageTimeout = TimeSpan.FromSeconds(1) };
        Assert.Contains("stayed empty", (await Assert.ThrowsAsync<AgentStopException>(() => agent.RunAsync(_url + "/empty"))).Message);
    }

    [Fact]
    public async Task Fills_controls_inside_shadow_roots()
    {
        await OpenForm("shadow");
        await JobAgent().RunAsync(_url + "/acme/1/apply");
        Assert.Equal(AgentStatus.ReadyForReview, _log.Last().Status);
        Assert.Equal("Dummy", await _page.Locator("#first").InputValueAsync());
        Assert.Equal("dummy@example.com", await _page.Locator("#mail").InputValueAsync());
        Assert.Equal(1, await _page.Locator("#cv").EvaluateAsync<int>("e => e.files.length"));
    }
}
