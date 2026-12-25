using System.Net;
using System.Text;
using JobAgent.Api;
using JobAgent.Core;
using JobAgent.Infrastructure;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Win32;

namespace JobAgent.Tests;

/// <summary>Workday, SmartRecruiters and Ashby with made-up answers. Nothing leaves this computer.</summary>
public sealed class SearchedFeedTests : HttpMessageHandler
{
    private readonly Dictionary<string, string> _pages = [];
    private readonly List<string> _asked = [];
    private readonly HashSet<string> _tooMany = [];
    private JobFeeds Feeds => new(new HttpClient(this, false)) { Pause = TimeSpan.Zero };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var address = request.RequestUri!.PathAndQuery + (request.Content is null ? "" : " " + await request.Content.ReadAsStringAsync(ct));
        _asked.Add(address);
        if (_tooMany.Any(address.Contains)) return new(HttpStatusCode.TooManyRequests);
        var page = _pages.FirstOrDefault(p => address.Contains(p.Key)).Value;
        return page is null ? new(HttpStatusCode.NotFound) : new(HttpStatusCode.OK) { Content = new StringContent(page, Encoding.UTF8, "application/json") };
    }

    private static FeedQuery Query(params (string Id, string Url)[] known)
    {
        var search = new SearchPreferences { Titles = "Software Engineer", Locations = "Pune, Bengaluru" };
        var matcher = new JobMatcher(search);
        return new(["Software Engineer"], matcher.SearchPlace, matcher.MayMatch, known.ToDictionary(k => k.Id, k => k.Url));
    }

    [Fact]
    public async Task Workday_reads_only_fitting_new_jobs_and_finds_closed_ones()
    {
        const string page = "https://acme.wd5.myworkdayjobs.com/Careers/job/";
        _pages["/jobs {"] = """
            {"total":5,"jobPostings":[
              {"title":"Software Engineer","externalPath":"/job/Pune/Software-Engineer_R1","locationsText":"2 Locations","postedOn":"Posted 3 Days Ago"},
              {"title":"Software Engineer","externalPath":"/job/Berlin/Software-Engineer_R2","locationsText":"Berlin","postedOn":"Posted Today"},
              {"title":"Accountant","externalPath":"/job/Pune/Accountant_R3","locationsText":"Pune","postedOn":"Posted Today"},
              {"title":"Software Engineer","externalPath":"/job/Pune/Old_R4","locationsText":"Pune","postedOn":"Posted Today"},
              {"title":"Software Engineer","externalPath":"https://evil.example/job/x_R9","locationsText":"Pune","postedOn":"Posted Today"}]}
            """;
        _pages["Software-Engineer_R1"] = """
            {"jobPostingInfo":{"title":"Software Engineer","jobDescription":"<p>C# &amp; SQL</p>","location":"Pune","additionalLocations":["Bangalore"],"country":{"descriptor":"India"},"posted":true}}
            """;
        _pages["Missed_R5"] = """{"jobPostingInfo":{"title":"Software Engineer","location":"Pune","posted":true}}""";

        var result = await Feeds.ReadAsync(FeedType.Workday, "acme.wd5/Careers",
            Query(("R4", page + "Pune/Old_R4"), ("R5", page + "Pune/Missed_R5"), ("R6", page + "Pune/Gone_R6")));

        var job = Assert.Single(result.Jobs);
        Assert.Equal(("R1", "Pune, Bangalore, India", page + "Pune/Software-Engineer_R1", "C# & SQL"), (job.ExternalId, job.Location, job.Url, job.Description));
        Assert.InRange((DateTime.UtcNow - job.PostedAt!.Value.UtcDateTime).TotalDays, 3, 4.1);
        Assert.Equal(["R6"], result.Closed!);
        Assert.Contains("Software Engineer India", _asked[0]);
        Assert.DoesNotContain(_asked, a => a.Contains("_R2") || a.Contains("_R3") || a.Contains("_R4"));
    }

    [Fact]
    public async Task A_site_that_says_too_many_is_left_alone_and_nothing_is_lost()
    {
        const string start = "https://acme.wd5.myworkdayjobs.com/Careers/job/Pune/";
        _pages["/jobs {"] = """
            {"jobPostings":[{"title":"Software Engineer","externalPath":"/job/Pune/A_R1","locationsText":"Pune"},
              {"title":"Software Engineer","externalPath":"/job/Pune/B_R2","locationsText":"Pune"},{"title":"Software Engineer","externalPath":"/job/Pune/C_R3","locationsText":"Pune"}]}
            """;
        _pages["A_R1"] = """{"jobPostingInfo":{"title":"Software Engineer","location":"Pune"}}""";
        _tooMany.UnionWith(["B_R2", "Old_R8"]);
        var result = await Feeds.ReadAsync(FeedType.Workday, "acme.wd5/Careers", Query(("R8", start + "Old_R8"), ("R9", start + "Old_R9")));
        Assert.Equal("R1", Assert.Single(result.Jobs).ExternalId);
        Assert.Empty(result.Closed!);
        Assert.DoesNotContain(_asked, a => a.Contains("C_R3") || a.Contains("Old_R9"));
    }

    [Fact]
    public async Task SmartRecruiters_and_ashby_are_read()
    {
        _pages["&country=in&q=Software%20Engineer"] = """{"totalFound":1,"content":[{"id":"77","name":"Software Engineer","location":{"fullLocation":"Pune, MH, India"}}]}""";
        _pages["/postings/77"] = """
            {"id":"77","name":"Software Engineer","active":true,"releasedDate":"2026-12-01T00:00:00Z","postingUrl":"https://jobs.smartrecruiters.com/Acme/77-se",
             "location":{"fullLocation":"Pune, MH, India"},"jobAd":{"sections":{"jobDescription":{"text":"<p>Build</p>"},"qualifications":{"text":"C#"}}}}
            """;
        var smart = await Feeds.ReadAsync(FeedType.SmartRecruiters, "Acme", Query(("88", "https://jobs.smartrecruiters.com/Acme/88")));
        Assert.Equal(("77", "Pune, MH, India", "Build\nC#"), (Assert.Single(smart.Jobs).ExternalId, smart.Jobs[0].Location, smart.Jobs[0].Description));
        Assert.Equal(["88"], smart.Closed!);

        _pages["/job-board/Acme"] = """
            {"jobs":[{"id":"a-1","title":"Software Engineer","location":"Pune","secondaryLocations":[{"location":"Remote"}],"jobUrl":"https://jobs.ashbyhq.com/Acme/a-1","descriptionPlain":"Hi","isListed":true},
                     {"id":"a-2","title":"Secret","location":"Pune","jobUrl":"https://jobs.ashbyhq.com/Acme/a-2","isListed":false}]}
            """;
        var ashby = await Feeds.ReadAsync(FeedType.Ashby, "Acme", Query());
        Assert.Equal("Pune, Remote", Assert.Single(ashby.Jobs).Location);
        Assert.Null(ashby.Closed);
    }

    [Fact]
    public async Task Oracle_uses_the_place_filter_and_finds_closed_jobs()
    {
        const string job = """{{"Id":"{0}","Title":"Software Engineer","PrimaryLocation":"{1}"}}""";
        _pages["selectedLocationsFacet=300"] = $$"""{"items":[{"requisitionList":[{{string.Format(job, "R1", "Pune, India")}},{{string.Format(job, "R2", "Berlin, Germany")}}]}]}""";
        _pages["finder=findReqs"] = """{"items":[{"requisitionList":[],"locationsFacet":[{"Id":300,"Name":"India"}]}]}""";
        _pages["%22R1%22"] = """{"items":[{"Id":"R1","Title":"Software Engineer","PrimaryLocation":"Pune, India","ExternalDescriptionStr":"<p>C#</p>","ExternalPostedStartDate":"2026-12-01T00:00:00Z"}]}""";
        _pages["%22R9%22"] = """{"items":[]}""";
        var result = await Feeds.ReadAsync(FeedType.Oracle, "acme.fa.us2.oraclecloud.com/CX_1", Query(("R9", "https://x.example/R9")));
        var found = Assert.Single(result.Jobs);
        Assert.Equal(("R1", "Pune, India", "C#", "https://acme.fa.us2.oraclecloud.com/hcmUI/CandidateExperience/en/sites/CX_1/job/R1"),
            (found.ExternalId, found.Location, found.Description, found.Url));
        Assert.Equal(["R9"], result.Closed!);
    }

    [Fact]
    public async Task Amazon_is_searched_by_country()
    {
        _pages["Software%20Engineer&country=IND"] = """
            {"jobs":[{"id_icims":"11","title":"Software Engineer","city":"Pune","state":"MH","country_code":"IND","job_path":"/en/jobs/11/se","description":"Build","basic_qualifications":"C#","posted_date":"December 1, 2026"}]}
            """;
        _pages["base_query=12"] = """{"jobs":[]}""";
        var result = await Feeds.ReadAsync(FeedType.Amazon, "amazon", Query(("12", "https://www.amazon.jobs/en/jobs/12")));
        var job = Assert.Single(result.Jobs);
        Assert.Equal(("11", "Pune, MH, India", "https://www.amazon.jobs/en/jobs/11/se"), (job.ExternalId, job.Location, job.Url));
        Assert.Equal(new DateOnly(2026, 12, 1), DateOnly.FromDateTime(job.PostedAt!.Value.UtcDateTime));
        Assert.Equal(["12"], result.Closed!);
    }

    [Fact]
    public async Task A_company_site_is_read_through_its_sitemap_and_its_robots_rules_are_kept()
    {
        const string site = "https://careers.acme.example";
        _pages["/robots.txt"] = $"User-agent: *\nDisallow: /en/job/3\nSitemap: {site}/sitemap.xml\nSitemap: https://evil.example/map.xml";
        _pages["/sitemap.xml"] = $"<urlset><url><loc>{site}/en/job/1/Software-Engineer</loc></url><url><loc>{site}/en/job/2/Accountant</loc></url>"
            + $"<url><loc>{site}/en/job/3/Software-Engineer</loc></url><url><loc>https://evil.example/en/job/4/Software-Engineer</loc></url></urlset>";
        _pages["/en/job/1/"] = """
            <script type="application/ld+json">{"@context":"https://schema.org","@type":"JobPosting","title":"Software Engineer","description":"&lt;p&gt;C# &amp;amp; SQL&lt;/p&gt;",
            "datePosted":"2026-12-01","jobLocation":{"address":{"addressLocality":"Pune","addressCountry":"IN"}}}</script>
            """;
        await Feeds.CheckAsync(FeedType.Website, "careers.acme.example/en");
        _asked.Clear();
        var result = await Feeds.ReadAsync(FeedType.Website, "careers.acme.example/en", Query(("/en/job/9/Old", site + "/en/job/9/Old")));
        var job = Assert.Single(result.Jobs);
        Assert.Equal(("/en/job/1/Software-Engineer", "Software Engineer", "Pune, India", "C# & SQL"), (job.ExternalId, job.Title, job.Location, job.Description));
        Assert.Equal(["/en/job/9/Old"], result.Closed!);
        Assert.DoesNotContain(_asked, a => a.Contains("/job/2/") || a.Contains("/job/3/") || a.Contains("/job/4/") || a.Contains("map.xml") && !a.Contains("sitemap"));

        _pages["/en/job/1/"] = "<h1>No data</h1>";
        await Assert.ThrowsAsync<HttpRequestException>(() => Feeds.CheckAsync(FeedType.Website, "careers.acme.example/en"));
    }

    [Fact]
    public async Task Companies_that_do_not_exist_are_refused()
    {
        _pages["companies/Nobody/"] = """{"totalFound":0,"content":[]}""";
        await Assert.ThrowsAsync<HttpRequestException>(() => Feeds.CheckAsync(FeedType.SmartRecruiters, "Nobody"));
        await Assert.ThrowsAsync<HttpRequestException>(() => Feeds.CheckAsync(FeedType.Workday, "nobody.wd1/None"));
    }

    [Fact]
    public void Jobs_close_to_the_resume_rank_higher()
    {
        const string filler = " We offer health cover, flexible hours and a friendly team. You will plan work, write clearly, meet partners and support what you deliver every day across our offices.";
        var jobs = Enumerable.Range(0, 24).Select(i => (i % 2 == 0 ? $"Plan retail stores and sales visits, region {i}, for shoppers." : $"Care for patients and their families in ward {i}.") + filler).ToList();
        jobs.Add("Build billing services with C#, SQL Server and Azure." + filler);
        jobs.Add("Too short");
        var fit = ResumeFit.Rank("Backend engineer. Built billing services in C# with SQL Server on Azure.", jobs);
        Assert.Equal(1, fit[24]);
        Assert.Null(fit[25]);
        Assert.All(fit.Take(24), f => Assert.InRange(f!.Value, 0, 0.99));
        Assert.All(ResumeFit.Rank("C#", jobs.Take(5).ToList()), f => Assert.Null(f));
    }

    [Fact]
    public void Learning_needs_enough_choices_and_a_real_pattern()
    {
        string[] places = ["Pune", "Delhi", "Noida", "Kochi", "Indore", "Mumbai", "Jaipur", "Chennai", "Nagpur", "Mysuru", "Surat", "Patna"];
        var liked = places.Select(p => JobTaste.TextOf("Backend Engineer", $"Build billing services in C# and SQL in {p}")).ToList();
        var hidden = places.Select(p => JobTaste.TextOf("Support Engineer", $"Answer customer phone calls at night in {p}")).ToList();
        Assert.Null(JobTaste.Learn(liked, hidden.Take(9).ToList()).Predict);

        var (predict, quality) = JobTaste.Learn(liked, hidden);
        Assert.True(quality > 0.95);
        Assert.True(predict!(JobTaste.TextOf("Backend Engineer", "C# and SQL services")) > predict(JobTaste.TextOf("Support Engineer", "Customer phone calls")) + 0.2);

        // The same jobs on both sides hold no pattern, so nothing is used.
        var (none, chance) = JobTaste.Learn(liked, liked);
        Assert.Null(none);
        Assert.InRange(chance!.Value, 0, JobTaste.MinQuality);
    }

    [Fact]
    public void Automatic_start_is_off_until_turned_on_and_leaves_nothing_behind()
    {
        // A test key, so the real start list of Windows is never touched.
        var key = $@"Software\JobAgentTest_{Guid.NewGuid():N}";
        try
        {
            var start = new AutoStart(new PretendHost(), key);
            Assert.False(start.Enabled);
            start.Enabled = true;
            Assert.True(start.Enabled);
            Assert.EndsWith("--contentRoot \"C:\\Job Agent\" --background", start.Command);
            start.Enabled = false;
            Assert.False(start.Enabled);
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false); }
    }

    private sealed class PretendHost : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "Test";
        public string ContentRootPath { get; set; } = @"C:\Job Agent\";
        public IFileProvider ContentRootFileProvider { get; set; } = null!;
    }
}
