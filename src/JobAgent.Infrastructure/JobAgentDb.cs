using JobAgent.Core;
using Microsoft.EntityFrameworkCore;

namespace JobAgent.Infrastructure;

public class JobAgentDb(DbContextOptions<JobAgentDb> options) : DbContext(options)
{
    public DbSet<CompanyAccount> Accounts => Set<CompanyAccount>();
    public DbSet<JobApplication> Applications => Set<JobApplication>();
    public DbSet<AgentSettings> Settings => Set<AgentSettings>();
    public DbSet<ActivityEntry> Activity => Set<ActivityEntry>();
    public DbSet<UserProfile> Profiles => Set<UserProfile>();
    public DbSet<SavedAnswer> Answers => Set<SavedAnswer>();
    public DbSet<JobSource> Sources => Set<JobSource>();
    public DbSet<Job> Jobs => Set<Job>();
    public DbSet<SearchPreferences> Search => Set<SearchPreferences>();
    public DbSet<AlertSettings> Alerts => Set<AlertSettings>();
    public DbSet<TailoredResume> Resumes => Set<TailoredResume>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<TailoredResume>(e =>
        {
            e.Property(x => x.ResumeName).HasMaxLength(200);
            e.Property(x => x.CostUsd).HasPrecision(9, 4);
            e.HasIndex(x => x.JobId).IsUnique();
        });
        model.Entity<JobSource>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Token).HasMaxLength(140);
            e.Property(x => x.LastError).HasMaxLength(300);
            e.HasIndex(x => new { x.Feed, x.Token }).IsUnique();
            e.HasData(
                new JobSource { Id = 1, Name = "Paytm", Feed = FeedType.Lever, Token = "paytm" },
                new JobSource { Id = 2, Name = "Meesho", Feed = FeedType.Lever, Token = "meesho" },
                new JobSource { Id = 3, Name = "CRED", Feed = FeedType.Lever, Token = "cred" },
                new JobSource { Id = 4, Name = "Groww", Feed = FeedType.Greenhouse, Token = "groww" },
                new JobSource { Id = 5, Name = "MongoDB", Feed = FeedType.Greenhouse, Token = "mongodb" },
                new JobSource { Id = 6, Name = "Databricks", Feed = FeedType.Greenhouse, Token = "databricks" },
                new JobSource { Id = 7, Name = "Stripe", Feed = FeedType.Greenhouse, Token = "stripe" },
                new JobSource { Id = 8, Name = "Rubrik", Feed = FeedType.Greenhouse, Token = "rubrik" },
                new JobSource { Id = 9, Name = "NVIDIA", Feed = FeedType.Workday, Token = "nvidia.wd5/NVIDIAExternalCareerSite" },
                new JobSource { Id = 10, Name = "Salesforce", Feed = FeedType.Workday, Token = "salesforce.wd12/External_Career_Site" },
                new JobSource { Id = 11, Name = "Adobe", Feed = FeedType.Workday, Token = "adobe.wd5/external_experienced" },
                new JobSource { Id = 12, Name = "Mastercard", Feed = FeedType.Workday, Token = "mastercard.wd1/CorporateCareers" },
                new JobSource { Id = 13, Name = "Bosch", Feed = FeedType.SmartRecruiters, Token = "BoschGroup" });
        });
        model.Entity<Job>(e =>
        {
            e.Property(x => x.ExternalId).HasMaxLength(100);
            e.Property(x => x.Title).HasMaxLength(300);
            e.Property(x => x.Location).HasMaxLength(300);
            e.Property(x => x.Url).HasMaxLength(1000);
            e.Property(x => x.Reasons).HasMaxLength(1000);
            e.HasIndex(x => new { x.SourceId, x.ExternalId }).IsUnique();
            e.Property(x => x.QueueNote).HasMaxLength(500);
            e.HasIndex(x => new { x.Status, x.Score });
            e.HasIndex(x => x.Queue);
        });
        model.Entity<SearchPreferences>(e =>
        {
            e.ToTable("SearchPreferences");
            e.Property(x => x.Id).ValueGeneratedNever();
            foreach (var p in e.Metadata.GetProperties().Where(p => p.ClrType == typeof(string))) p.SetMaxLength(1000);
            e.HasData(new SearchPreferences());
        });
        model.Entity<AlertSettings>(e =>
        {
            e.ToTable("AlertSettings");
            e.Property(x => x.Id).ValueGeneratedNever();
            foreach (var p in e.Metadata.GetProperties().Where(p => p.ClrType == typeof(string))) p.SetMaxLength(200);
            e.HasData(new AlertSettings());
        });
        model.Entity<UserProfile>(e =>
        {
            e.Property(x => x.Id).ValueGeneratedNever();
            foreach (var p in e.Metadata.GetProperties().Where(p => p.ClrType == typeof(string))) p.SetMaxLength(200);
            foreach (var json in new[] { nameof(UserProfile.WorkJson), nameof(UserProfile.EducationJson) })
                e.Property<string>(json).HasMaxLength(-1).HasDefaultValue("[]");
            e.Ignore(x => x.Work).Ignore(x => x.Education);
            e.HasData(new UserProfile());
        });
        model.Entity<SavedAnswer>(e =>
        {
            e.Property(x => x.Question).HasMaxLength(400);
            e.Property(x => x.QuestionKey).HasMaxLength(400);
            e.Property(x => x.Answer).HasMaxLength(2000);
            e.HasIndex(x => x.QuestionKey).IsUnique();
        });
        model.Entity<CompanyAccount>(e =>
        {
            e.Property(x => x.CompanyName).HasMaxLength(200);
            e.Property(x => x.Site).HasMaxLength(300);
            e.Property(x => x.LoginEmail).HasMaxLength(254);
            e.HasIndex(x => x.Site).IsUnique();
        });
        model.Entity<JobApplication>(e =>
        {
            e.Property(x => x.JobKey).HasMaxLength(800);
            e.Property(x => x.JobUrl).HasMaxLength(2000);
            e.HasIndex(x => x.JobKey).IsUnique();
            e.HasIndex(x => x.SubmittedAt);
        });
        model.Entity<AgentSettings>(e =>
        {
            e.Property(x => x.Id).ValueGeneratedNever();
            e.HasData(new AgentSettings());
        });
        model.Entity<ActivityEntry>(e =>
        {
            e.Property(x => x.Action).HasMaxLength(60);
            e.Property(x => x.Site).HasMaxLength(300);
            e.Property(x => x.Detail).HasMaxLength(1000);
        });
    }
}
