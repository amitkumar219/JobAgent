using JobAgent.Core;
using JobAgent.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace JobAgent.Tests;

/// <summary>Uses a temporary LocalDB database and dummy entries in Windows Credential Manager, removed afterwards.</summary>
public sealed class VaultTests : IAsyncLifetime
{
    private const string Site = "https://acme.example";
    private readonly string _id = Guid.NewGuid().ToString("N");
    private JobAgentDb _db = null!;
    private WindowsSecretStore _secrets = null!;
    private VaultService _vault = null!;

    public async Task InitializeAsync()
    {
        _db = new JobAgentDb(new DbContextOptionsBuilder<JobAgentDb>().UseSqlServer(
            $@"Server=(localdb)\MSSQLLocalDB;Database=JobAgentTest_{_id};Integrated Security=true;TrustServerCertificate=true").Options);
        await _db.Database.MigrateAsync();
        _secrets = new WindowsSecretStore($"JobAgentTest_{_id}:");
        _vault = new VaultService(_db, _secrets, TimeProvider.System);
    }

    public async Task DisposeAsync()
    {
        _secrets.DeleteAll();
        await _db.Database.EnsureDeletedAsync();
        await _db.DisposeAsync();
    }

    private Task<CompanyAccount> Add(string? password = null, string site = Site) =>
        _vault.AddAsync("Acme", site + "/careers", "me@example.com", password, approved: true);

    [Fact]
    public async Task Saved_login_is_given_only_to_the_exact_site()
    {
        await Add("dummy-pässword-1");
        LoginSecret? seen = null;
        Assert.True(await _vault.UseSecretAsync(Site + "/login", s => { seen = s; return Task.CompletedTask; }));
        Assert.Equal("dummy-pässword-1", seen!.Password);
        Assert.Equal("me@example.com", seen.UserName);

        foreach (var bad in new[] { "https://acme.example.evil.test", "https://sub.acme.example", "http://acme.example", "https://acme.example:444" })
            Assert.False(await _vault.UseSecretAsync(bad, _ => throw new InvalidOperationException("Secret leaked")));

        Assert.Equal(1, await _db.Activity.CountAsync(a => a.Action == "Password used"));
        Assert.Equal(4, await _db.Activity.CountAsync(a => a.Action == "Password refused"));
    }

    [Fact]
    public async Task Random_password_is_created_when_none_is_given()
    {
        await Add();
        Assert.Equal(20, _secrets.Find(Site)!.Password.Length);
    }

    [Fact]
    public async Task Adding_a_site_twice_keeps_the_first_password()
    {
        await Add("dummy-first");
        await Assert.ThrowsAsync<UserInputException>(() => Add("dummy-second"));
        Assert.Equal("dummy-first", _secrets.Find(Site)!.Password);
    }

    [Fact]
    public async Task Company_must_be_approved()
    {
        await Assert.ThrowsAsync<UserInputException>(() => _vault.AddAsync("Acme", Site, "me@example.com", null, approved: false));
        Assert.Null(_secrets.Find(Site));
    }

    [Fact]
    public async Task Delete_removes_the_password_too()
    {
        var first = await Add();
        await Add(site: "https://other.example");
        Assert.True(await _vault.DeleteAsync(first.Id));
        Assert.Null(_secrets.Find(Site));
        Assert.NotNull(_secrets.Find("https://other.example"));

        await _vault.DeleteAllAsync();
        Assert.Null(_secrets.Find("https://other.example"));
        Assert.Empty(await _db.Accounts.ToListAsync());
    }

    [Fact]
    public async Task Decision_uses_database_facts()
    {
        var decisions = new DecisionService(_db, TimeProvider.System);
        var request = new DecisionRequest(Site + "/jobs/1", 95, true, 0, false, false);
        Assert.Equal(ApplyAction.Stop, (await decisions.DecideAsync(request)).Action);

        await Add();
        Assert.Equal(ApplyAction.AskUser, (await decisions.DecideAsync(request)).Action);

        (await _db.Settings.SingleAsync()).AutoSubmit = true;
        await _db.SaveChangesAsync();
        Assert.Equal(ApplyAction.Submit, (await decisions.DecideAsync(request)).Action);

        SiteAddress.TryGetJobKey(request.JobUrl, out var key);
        var application = new JobApplication { JobKey = key, JobUrl = request.JobUrl!, SubmittedAt = DateTimeOffset.UtcNow };
        _db.Applications.Add(application);
        (await _db.Settings.SingleAsync()).DailyLimit = 1;
        await _db.SaveChangesAsync();
        Assert.Equal(ApplyAction.Stop, (await decisions.DecideAsync(request)).Action);

        // Applying by hand does not use up the agent's daily limit.
        var other = request with { JobUrl = Site + "/jobs/2" };
        Assert.Equal(ApplyAction.Submit, (await decisions.DecideAsync(other)).Action);
        application.ByAgent = true;
        await _db.SaveChangesAsync();
        Assert.Contains("daily limit", Assert.Single((await decisions.DecideAsync(other)).Reasons));
    }
}
