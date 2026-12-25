using System.Net;
using System.Net.Sockets;
using System.Text;
using JobAgent.Core;
using JobAgent.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace JobAgent.Tests;

public class JobMatcherTests
{
    private static SearchPreferences Search(string titles = "Software Engineer", string skills = "", string places = "India", string exclude = "", int? years = null) =>
        new() { Titles = titles, Skills = skills, Locations = places, ExcludeWords = exclude, YearsExperience = years };

    [Theory]
    [InlineData("Bengaluru", "Bangalore, Karnataka", true)]
    [InlineData("Gurgaon", "Gurugram", true)]
    [InlineData("India", "Pune", true)]
    [InlineData("India", "Indianapolis, Indiana", false)]
    [InlineData("Pune", "Mumbai", false)]
    [InlineData("", "Berlin", true)]
    public void Places_are_strict_and_know_old_names(string wanted, string location, bool expected) =>
        Assert.Equal(expected, new JobMatcher(Search(places: wanted)).Match("Software Engineer", location, "") is not null);

    [Fact]
    public void Titles_treat_developer_and_engineer_alike_and_ignore_unrelated_jobs()
    {
        var matcher = new JobMatcher(Search("Software Developer", exclude: "intern"));
        Assert.Equal(100, matcher.Match("Senior Software Engineer", "Pune", "")!.Score);
        Assert.Equal(38, matcher.Match("Sales Engineer", "Pune", "")!.Score);
        Assert.Null(matcher.Match("Accountant", "Pune", ""));
        Assert.Null(matcher.Match("Software Engineer Intern", "Pune", ""));
        Assert.NotNull(matcher.Match("Software Engineer, Internal Tools", "Pune", ""));
    }

    [Fact]
    public void Skills_match_whole_words_including_symbols()
    {
        var match = new JobMatcher(Search(skills: "C#, .NET, Java, C")).Match("Software Engineer", "Pune", "ASP.NET with C# and JavaScript")!;
        Assert.Contains("Has C#, .NET.", match.Reasons);
        Assert.Contains("Does not mention Java, C.", match.Reasons);
        Assert.Equal(75, match.Score); // (40 + 20) of 80
    }

    [Fact]
    public void Jobs_with_the_right_skills_rank_above_jobs_with_only_the_right_title()
    {
        var matcher = new JobMatcher(Search(skills: "C#, SQL, React", years: 5));
        const string filler = " You will join a friendly team, plan work with the product owner, write tests, review code and support what you build. We offer health cover and flexible hours. We value clear writing and steady delivery.";
        int Score(string title, string text) => matcher.Match(title, "Pune", text + filler)!.Score;
        var perfect = Score("Software Engineer", "C#, SQL and React. 5+ years of experience.");
        var otherTitle = Score("Backend Developer", "C#, SQL and React. 5+ years of experience.");
        var otherSkills = Score("Software Engineer", "Java and Go. 5+ years of experience.");
        var tooSenior = Score("Senior Staff Software Engineer", "SQL. 12+ years of experience.");
        Assert.Equal((100, 75, 50, 53), (perfect, otherTitle, otherSkills, tooSenior));

        var unknown = matcher.Match("Software Engineer", "Pune", "")!;
        Assert.Equal(70, unknown.Score);
        Assert.Contains("too little text", unknown.Reasons);
    }

    [Theory]
    [InlineData("Remote", true)]
    [InlineData("Fully Remote, Worldwide", true)]
    [InlineData("Remote - APAC", true)]
    [InlineData("Remote - India", true)]
    [InlineData("Remote - US", false)]
    [InlineData("Remote, Berlin", false)]
    [InlineData("", false)]
    public void Remote_jobs_are_shown_unless_they_name_another_country(string location, bool expected) =>
        Assert.Equal(expected, new JobMatcher(Search()).Match("Software Engineer", location, "") is not null);

    [Theory]
    [InlineData("5+ years of experience", 5, null)]
    [InlineData("Experience: 3 - 6 yrs", 3, 6)]
    [InlineData("Over 10 years in business. You have 2 to 4 years of experience.", 2, 4)]
    [InlineData("Founded 12 years ago", null, null)]
    public void Experience_is_read_from_text(string text, int? min, int? max)
    {
        var years = JobMatcher.RequiredYears(text);
        Assert.Equal(min, years?.Min);
        Assert.Equal(max, years?.Max);
    }

    [Theory]
    [InlineData(4, 100)]
    [InlineData(2, 83)]
    [InlineData(1, 67)]
    public void Experience_changes_the_score(int years, int score) =>
        Assert.Equal(score, new JobMatcher(Search(years: years)).Match("Software Engineer", "Pune", "3-6 years experience")!.Score);

    [Theory]
    [InlineData("https://jobs.lever.co/Acme/123", FeedType.Lever, "acme")]
    [InlineData("https://jobs.eu.lever.co/acme", FeedType.LeverEu, "acme")]
    [InlineData("https://job-boards.greenhouse.io/acme", FeedType.Greenhouse, "acme")]
    [InlineData("https://job-boards.eu.greenhouse.io/acme", FeedType.GreenhouseEu, "acme")]
    [InlineData("https://acme.wd5.myworkdayjobs.com/en-US/Careers/job/x", FeedType.Workday, "acme.wd5/Careers")]
    [InlineData("https://wd5.myworkdaysite.com/en-US/recruiting/acme/Careers", FeedType.Workday, "wd5:acme/Careers")]
    [InlineData("https://jobs.ashbyhq.com/Acme", FeedType.Ashby, "Acme")]
    [InlineData("https://jobs.smartrecruiters.com/AcmeGroup/123", FeedType.SmartRecruiters, "AcmeGroup")]
    [InlineData("https://acme.fa.us2.oraclecloud.com/hcmUI/CandidateExperience/en/sites/CX_1/jobs", FeedType.Oracle, "acme.fa.us2.oraclecloud.com/CX_1")]
    [InlineData("https://www.amazon.jobs/en/search", FeedType.Amazon, "amazon")]
    [InlineData("https://careers.acme.example/global/en", FeedType.Website, "careers.acme.example/global/en")]
    // Addresses that only look like a known system are read as an ordinary site.
    [InlineData("https://acme.wd5.myworkdayjobs.com.evil.example/Careers", FeedType.Website, "acme.wd5.myworkdayjobs.com.evil.example/Careers")]
    [InlineData("https://jobs.lever.co.evil.example/acme", FeedType.Website, "jobs.lever.co.evil.example/acme")]
    public void A_company_address_gives_its_job_system(string url, FeedType feed, string token)
    {
        Assert.True(JobFeeds.TryParseBoard(url, out var foundFeed, out var foundToken));
        Assert.Equal((feed, token), (foundFeed, foundToken));
    }

    [Theory]
    [InlineData("https://acme.wd5.myworkdayjobs.com/")]
    [InlineData("https://jobs.lever.co/")]
    [InlineData("http://careers.acme.example/")]
    [InlineData("https://localhost/acme")]
    [InlineData("https://192.168.1.1/jobs")]
    [InlineData("https://careers.acme.example:8443/jobs")]
    [InlineData("https://acme.fa.us2.oraclecloud.com/")]
    public void Unusable_addresses_are_refused(string url) => Assert.False(JobFeeds.TryParseBoard(url, out _, out _));

    [Fact]
    public void Daily_email_is_due_once_after_the_chosen_hour()
    {
        var alerts = new AlertSettings { Enabled = true, Hour = 9 };
        var morning = new DateTimeOffset(2026, 1, 5, 9, 0, 0, TimeSpan.FromHours(5.5));
        Assert.False(alerts.IsDue(morning.AddMinutes(-1)));
        Assert.True(alerts.IsDue(morning));
        alerts.LastSentOn = new DateOnly(2026, 1, 5);
        Assert.False(alerts.IsDue(morning.AddHours(5)));
        Assert.True(alerts.IsDue(morning.AddDays(1)));
    }
}

/// <summary>Uses made-up feeds and a pretend email server. Nothing leaves this computer.</summary>
public sealed class JobSearchTests : HttpMessageHandler, IAsyncLifetime
{
    private readonly string _id = Guid.NewGuid().ToString("N");
    private readonly Dictionary<string, string?> _feeds = new() { ["greenhouse"] = null, ["lever"] = null };
    private JobAgentDb _db = null!;
    private WindowsSecretStore _secrets = null!;
    private JobSearchService _jobs = null!;
    private AlertService _alerts = null!;

    private const string Lever = """
        [{"id":"L1","text":"Software Engineer <b>","hostedUrl":"https://jobs.lever.co/acme/L1","createdAt":1760000000000,
          "categories":{"location":"Bangalore","allLocations":["Bangalore","Pune"]},"descriptionPlain":"Build things.",
          "lists":[{"text":"Needs","content":"<li>C# &amp; SQL</li><li>3-6 years experience</li>"}],"additionalPlain":""},
         {"id":"L2","text":"Bad link","hostedUrl":"javascript:alert(1)","categories":{"location":"Pune"}}]
        """;
    private const string Greenhouse = """
        {"jobs":[{"id":7,"title":"Software Engineer","absolute_url":"https://acme.example/jobs?gh_jid=7","location":{"name":"Hyderabad, India"},
          "content":"&lt;p&gt;Work with C#&lt;/p&gt;","first_published":"2026-01-02T03:04:05-05:00"}]}
        """;

    public async Task InitializeAsync()
    {
        _db = new JobAgentDb(new DbContextOptionsBuilder<JobAgentDb>().UseSqlServer(
            $@"Server=(localdb)\JobAgent;Database=JobAgentTest_{_id};Integrated Security=true;TrustServerCertificate=true").Options);
        await _db.Database.MigrateAsync();
        await _db.Sources.Where(s => s.Token != "groww" && s.Token != "cred").ExecuteDeleteAsync();
        _secrets = new WindowsSecretStore($"JobAgentTest_{_id}:");
        _jobs = new JobSearchService(_db, new JobFeeds(new HttpClient(this, false)), TimeProvider.System);
        _alerts = new AlertService(_db, _secrets, TimeProvider.System);
        (_feeds["lever"], _feeds["greenhouse"]) = (Lever, Greenhouse);
        await _jobs.SaveSearchAsync(new("Software Engineer", "C#, SQL", "India", "", 4, 60));
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        _secrets.DeleteAll();
        await _db.Database.EnsureDeletedAsync();
        await _db.DisposeAsync();
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = _feeds[request.RequestUri!.Host.Contains("lever") ? "lever" : "greenhouse"];
        return Task.FromResult(body is null
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
    }

    [Fact]
    public async Task Collects_scores_and_never_duplicates()
    {
        Assert.Equal(2, await _jobs.CollectAsync());
        Assert.Equal(0, await _jobs.CollectAsync());
        var list = await _jobs.ListAsync(JobStatus.New);
        Assert.Equal(["CRED", "Groww"], list.Select(j => j.Company));
        Assert.Equal(100, list[0].Score);
        Assert.Equal("Bangalore, Pune", list[0].Location);
        Assert.Equal(70, list[1].Score); // Title 40, one of two skills 20, experience not stated 10
    }

    [Fact]
    public async Task Failed_or_empty_feeds_keep_jobs_but_removed_jobs_close()
    {
        await _jobs.CollectAsync();
        (_feeds["lever"], _feeds["greenhouse"]) = (null, """{"jobs":[]}""");
        await _jobs.CollectAsync();
        Assert.Equal(2, (await _jobs.ListAsync(JobStatus.New)).Count);
        Assert.Equal(2, await _db.Sources.CountAsync(s => s.LastError != null));

        (_feeds["lever"], _feeds["greenhouse"]) = (Lever.Replace("L1", "L9"), Greenhouse);
        await _jobs.CollectAsync();
        Assert.Equal(1, await _db.Jobs.CountAsync(j => j.ClosedAt != null));
        Assert.Equal(2, (await _jobs.ListAsync(JobStatus.New)).Count);
        Assert.Equal(0, await _db.Sources.CountAsync(s => s.LastError != null));
    }

    [Fact]
    public async Task Applied_jobs_are_known_to_the_apply_rules()
    {
        await _jobs.CollectAsync();
        var job = (await _jobs.ListAsync(JobStatus.New))[0];
        await _jobs.SetStatusAsync(job.Id, JobStatus.Applied);
        Assert.Equal(1, await _db.Applications.CountAsync());
        Assert.Single(await _jobs.ListAsync(JobStatus.Applied));
        await _jobs.SetStatusAsync(job.Id, JobStatus.Saved);
        Assert.Equal(0, await _db.Applications.CountAsync());
    }

    [Fact]
    public async Task A_job_is_added_by_link_once_and_its_company_is_never_read()
    {
        var input = new JobInput(" Acme Ltd ", "Software Engineer", "Pune", "https://careers.acme.example/jobs/1", "C# and SQL");
        var id = await _jobs.AddJobAsync(input);
        var job = Assert.Single(await _jobs.ListAsync(JobStatus.Saved));
        Assert.Equal((id, "Acme Ltd"), (job.Id, job.Company));
        Assert.NotNull(job.Score);
        await Assert.ThrowsAsync<UserInputException>(() => _jobs.AddJobAsync(input));
        foreach (var bad in new[] { "http://acme.example/1", "javascript:alert(1)", "" })
            await Assert.ThrowsAsync<UserInputException>(() => _jobs.AddJobAsync(input with { Url = bad }));
        await _jobs.CollectAsync();
        Assert.Null((await _db.Jobs.AsNoTracking().SingleAsync(j => j.Id == id)).ClosedAt);
        Assert.Equal(1, await _db.Sources.CountAsync(s => s.Feed == FeedType.Manual));
    }

    [Fact]
    public async Task Email_lists_new_matches_once_with_safe_html()
    {
        await _jobs.CollectAsync();
        using var server = new PretendMailServer();
        await _alerts.SaveAsync(new(true, 9, "127.0.0.1", server.Port, "dummy@example.com", "me@example.com", "dummy-app-pass"));

        Assert.Equal(2, await _alerts.SendDailyAsync());
        Assert.Equal(0, await _alerts.SendDailyAsync());
        var mail = Assert.Single(server.Messages);
        Assert.Contains("2 new job matches", mail);
        Assert.Contains("https://jobs.lever.co/acme/L1", mail);
        Assert.Contains("Software Engineer &lt;b&gt;", mail);
        Assert.NotNull((await _alerts.GetAsync()).LastSentOn);
    }

    [Fact]
    public async Task Failed_email_is_not_marked_as_sent_and_password_is_not_reused_for_another_server()
    {
        await _jobs.CollectAsync();
        var closed = new PretendMailServer();
        closed.Dispose();
        await _alerts.SaveAsync(new(true, 9, "127.0.0.1", closed.Port, "dummy@example.com", "me@example.com", "dummy-app-pass"));
        await Assert.ThrowsAsync<UserInputException>(() => _alerts.SendDailyAsync());
        Assert.Equal(0, await _db.Jobs.CountAsync(j => j.AlertedAt != null));
        Assert.Null((await _alerts.GetAsync()).LastSentOn);

        await Assert.ThrowsAsync<UserInputException>(() =>
            _alerts.SaveAsync(new(true, 9, "mail.evil.example", 587, "dummy@example.com", "me@example.com", null)));
    }

    private sealed class PretendMailServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        public List<string> Messages { get; } = [];
        public int Port { get; }

        public PretendMailServer()
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(ServeAsync);
        }

        private async Task ServeAsync()
        {
            try
            {
                while (true)
                {
                    using var client = await _listener.AcceptTcpClientAsync();
                    using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);
                    await using var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)) { NewLine = "\r\n", AutoFlush = true };
                    await writer.WriteLineAsync("220 test");
                    while (await reader.ReadLineAsync() is { } line)
                    {
                        if (line.StartsWith("EHLO")) await writer.WriteAsync("250-test\r\n250 AUTH PLAIN\r\n");
                        else if (line.StartsWith("AUTH")) await writer.WriteLineAsync("235 ok");
                        else if (line == "DATA")
                        {
                            await writer.WriteLineAsync("354 go");
                            var mail = new StringBuilder();
                            while (await reader.ReadLineAsync() is { } part && part != ".") mail.AppendLine(part);
                            // Long lines are wrapped with "=" in quoted-printable text.
                            Messages.Add(mail.ToString().Replace("=\r\n", "").Replace("=3D", "="));
                            await writer.WriteLineAsync("250 ok");
                        }
                        else if (line == "QUIT") { await writer.WriteLineAsync("221 bye"); break; }
                        else await writer.WriteLineAsync("250 ok");
                    }
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or IOException) { /* Closed by the test. */ }
        }

        public void Dispose() => _listener.Dispose();
    }
}
