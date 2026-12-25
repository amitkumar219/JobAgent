using JobAgent.Core;

namespace JobAgent.Tests;

public class CoreTests
{
    [Theory]
    [InlineData("https://Acme.wd5.myworkdayjobs.com/en-US/jobs/1", "https://acme.wd5.myworkdayjobs.com")]
    [InlineData("https://acme.com:8443/x", "https://acme.com:8443")]
    [InlineData("http://localhost:5210/practice", "http://localhost:5210")]
    public void Site_is_the_exact_origin(string url, string expected)
    {
        Assert.True(SiteAddress.TryGetSite(url, out var site));
        Assert.Equal(expected, site);
    }

    [Theory]
    [InlineData("http://acme.com")]
    [InlineData("https://acme.com@evil.example/login")]
    [InlineData("javascript:alert(1)")]
    [InlineData("acme.com")]
    [InlineData("")]
    [InlineData(null)]
    public void Unsafe_addresses_are_refused(string? url) => Assert.False(SiteAddress.TryGetSite(url, out _));

    [Fact]
    public void Tracking_links_are_the_same_job_but_job_ids_differ()
    {
        SiteAddress.TryGetJobKey("https://acme.com/jobs?gh_jid=1&utm_source=x", out var a);
        SiteAddress.TryGetJobKey("https://acme.com/jobs/?gh_jid=1", out var b);
        SiteAddress.TryGetJobKey("https://acme.com/jobs?gh_jid=2", out var c);
        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
    }

    [Fact]
    public void Passwords_are_strong_and_different()
    {
        var made = Enumerable.Range(0, 500).Select(_ => PasswordGenerator.Create()).ToList();
        Assert.Equal(500, made.Distinct().Count());
        Assert.All(made, p =>
        {
            Assert.Equal(20, p.Length);
            Assert.Contains(p, char.IsLower);
            Assert.Contains(p, char.IsUpper);
            Assert.Contains(p, char.IsDigit);
            Assert.Contains(p, ch => !char.IsLetterOrDigit(ch));
        });
    }

    [Fact]
    public void Secret_text_is_redacted() =>
        Assert.DoesNotContain("dummy-pass", new LoginSecret("me@example.com", "dummy-pass").ToString());

    private static readonly ApplyFacts Good = new()
    {
        CompanyApproved = true, AlreadyApplied = false, SubmittedToday = 0, MatchScore = 90, ResumeApproved = true,
        UnansweredQuestions = 0, HasSalaryOrLegalQuestion = false, HasSecurityCheck = false,
    };
    private static readonly AgentSettings Auto = new() { AutoSubmit = true };

    [Theory]
    [InlineData(false, false, ApplyAction.AskUser)]
    [InlineData(true, false, ApplyAction.AskUser)]
    [InlineData(false, true, ApplyAction.AskUser)]
    [InlineData(true, true, ApplyAction.Submit)]
    public void Saved_legal_answers_count_only_with_permission(bool trust, bool saved, ApplyAction expected) =>
        Assert.Equal(expected, ApplyRules.Decide(Good with { HasSalaryOrLegalQuestion = true, SensitiveAnswersSaved = saved },
            new() { AutoSubmit = true, TrustSavedAnswers = trust }).Action);

    [Fact]
    public void History_answers_never_guess()
    {
        var job = new WorkEntry("Tester", "Acme", "Pune", "2020-01", "2022-03", false, "");
        Assert.Equal(("Tester", "01", "2022", "03/2022"), (HistoryAnswers.Find(job, "Job Title*"), HistoryAnswers.Find(job, "From month"), HistoryAnswers.Find(job, "To year"), HistoryAnswers.Find(job, "End date")));
        foreach (var label in new[] { "I currently work here", "Role Description", "Reason for leaving", "Salary" }) Assert.Null(HistoryAnswers.Find(job, label));
        Assert.Null(HistoryAnswers.Find(job with { Current = true, End = "" }, "To month"));
        Assert.Null(HistoryAnswers.Find(new EducationEntry("Pune University", "", "", "2016", "2020", ""), "From month"));
    }

    [Fact]
    public void Robots_rules_use_the_longest_match_and_their_own_group()
    {
        var rules = new RobotsRules("User-agent: *\nDisallow: /jobs/\nAllow: /jobs/open\nDisallow: /*.pdf$\n\nUser-agent: other\nDisallow: /");
        bool Allows(string path) => rules.Allows("https://acme.example" + path);
        Assert.Equal((false, true, false, true, true), (Allows("/jobs/1"), Allows("/jobs/open/1"), Allows("/a.pdf"), Allows("/a.pdf?x=1"), Allows("/")));
        Assert.False(new RobotsRules("User-agent: *\nAllow: /\nUser-agent: JobAgent\nDisallow: /").Allows("https://acme.example/x"));
        Assert.True(new RobotsRules("").Allows("https://acme.example/x"));
    }

    public static TheoryData<ApplyFacts, ApplyAction> Cases => new()
    {
        { Good, ApplyAction.Submit },
        { Good with { MatchScore = 85 }, ApplyAction.Submit },
        { Good with { MatchScore = 84 }, ApplyAction.AskUser },
        { Good with { ResumeApproved = false }, ApplyAction.AskUser },
        { Good with { UnansweredQuestions = 1 }, ApplyAction.AskUser },
        { Good with { HasSalaryOrLegalQuestion = true }, ApplyAction.AskUser },
        { Good with { HasSecurityCheck = true }, ApplyAction.Pause },
        { Good with { SubmittedToday = 9 }, ApplyAction.Submit },
        { Good with { SubmittedToday = 10 }, ApplyAction.Stop },
        { Good with { AlreadyApplied = true }, ApplyAction.Stop },
        { Good with { CompanyApproved = false, HasSecurityCheck = true }, ApplyAction.Stop },
    };

    [Theory, MemberData(nameof(Cases))]
    public void Rules_choose_the_strictest_action(ApplyFacts facts, ApplyAction expected) =>
        Assert.Equal(expected, ApplyRules.Decide(facts, Auto).Action);

    [Fact]
    public void Default_settings_never_submit_without_asking() =>
        Assert.Equal(ApplyAction.AskUser, ApplyRules.Decide(Good, new AgentSettings()).Action);
}
