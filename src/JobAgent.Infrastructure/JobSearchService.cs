using JobAgent.Core;
using Microsoft.EntityFrameworkCore;

namespace JobAgent.Infrastructure;

public record SearchInput(
    string? Titles, string? Skills, string? Locations, string? ExcludeWords, int? YearsExperience, int MinScore);

public record JobItem(
    int Id, string Title, string Company, string Location, string Url, int? Score, string Reasons, JobStatus Status,
    DateTimeOffset? PostedAt, DateTimeOffset FirstSeenAt, bool Closed);

public class JobSearchService(JobAgentDb db, JobFeeds feeds, TimeProvider clock)
{
    /// <summary>
    /// Checks every followed company and returns how many new jobs match the search.
    /// One failing company does not stop the others.
    /// </summary>
    public async Task<int> CollectAsync(CancellationToken ct = default)
    {
        var started = clock.GetUtcNow();
        foreach (var source in await db.Sources.Where(s => s.Enabled).OrderBy(s => s.Id).ToListAsync(ct))
        {
            try
            {
                var found = await feeds.ReadAsync(source.Feed, source.Token, ct);
                await UpdateAsync(source, found, ct);
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or DbUpdateException) || ex is TaskCanceledException && !ct.IsCancellationRequested)
            {
                source.LastError = "The last check failed. Existing jobs were kept.";
            }
            await db.SaveChangesAsync(ct);
        }
        await ScoreAsync(ct);
        var search = await db.Search.SingleAsync(ct);
        search.LastCheckedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return await db.Jobs.CountAsync(j => j.FirstSeenAt >= started && j.Score >= search.MinScore, ct);
    }

    private async Task UpdateAsync(JobSource source, List<FeedJob> found, CancellationToken ct)
    {
        var known = await db.Jobs.Where(j => j.SourceId == source.Id).ToDictionaryAsync(j => j.ExternalId, ct);
        if (found.Count == 0 && known.Values.Any(j => j.ClosedAt is null))
        {
            // An empty list is more often a fault than every job closing at once.
            source.LastError = "The company returned no jobs. Existing jobs were kept.";
            return;
        }

        var now = clock.GetUtcNow();
        foreach (var item in found)
        {
            if (!known.Remove(item.ExternalId, out var job))
            {
                job = new Job
                {
                    SourceId = source.Id, ExternalId = item.ExternalId, FirstSeenAt = now,
                    Title = "", Location = "", Url = "", Description = "",
                };
                db.Jobs.Add(job);
            }
            (job.Title, job.Location, job.Url, job.Description, job.PostedAt, job.ClosedAt) =
                (item.Title, item.Location, item.Url, item.Description, item.PostedAt, null);
        }
        foreach (var gone in known.Values) gone.ClosedAt ??= now;
        source.LastError = null;
    }

    public async Task<SearchPreferences> SaveSearchAsync(SearchInput input, CancellationToken ct = default)
    {
        if (JobMatcher.Split(input.Titles ?? "").Count == 0) throw new UserInputException("Enter at least one job title.");
        if (input.YearsExperience is < 0 or > 50) throw new UserInputException("Years of experience must be 0 to 50.");
        if (input.MinScore is < 0 or > 100) throw new UserInputException("The minimum match must be 0 to 100.");
        var search = await db.Search.SingleAsync(ct);
        search.Titles = List(input.Titles);
        search.Skills = List(input.Skills);
        search.Locations = List(input.Locations);
        search.ExcludeWords = List(input.ExcludeWords);
        search.YearsExperience = input.YearsExperience;
        search.MinScore = input.MinScore;
        await db.SaveChangesAsync(ct);
        await ScoreAsync(ct);
        return search;
    }

    private async Task ScoreAsync(CancellationToken ct)
    {
        var matcher = new JobMatcher(await db.Search.SingleAsync(ct));
        foreach (var job in await db.Jobs.Where(j => j.ClosedAt == null).ToListAsync(ct))
        {
            var match = matcher.Match(job.Title, job.Location, job.Description);
            job.Score = match?.Score;
            job.Reasons = match is null ? "" : match.Reasons[..Math.Min(match.Reasons.Length, 1000)];
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task<List<JobItem>> ListAsync(JobStatus status, CancellationToken ct = default)
    {
        var jobs = db.Jobs.Where(j => j.Status == status);
        if (status == JobStatus.New)
        {
            var min = await db.Search.Select(s => s.MinScore).SingleAsync(ct);
            jobs = jobs.Where(j => j.ClosedAt == null && j.Source!.Enabled && j.Score >= min);
        }
        return await jobs.OrderByDescending(j => j.Score).ThenByDescending(j => j.PostedAt).Take(200)
            .Select(j => new JobItem(j.Id, j.Title, j.Source!.Name, j.Location, j.Url, j.Score, j.Reasons, j.Status,
                j.PostedAt, j.FirstSeenAt, j.ClosedAt != null)).ToListAsync(ct);
    }

    /// <summary>Applied jobs are also recorded for the apply rules, so the agent never applies twice.</summary>
    public async Task<bool> SetStatusAsync(int id, JobStatus status, CancellationToken ct = default, bool byAgent = false)
    {
        if (!Enum.IsDefined(status)) throw new UserInputException("Unknown job status.");
        var job = await db.Jobs.FindAsync([id], ct);
        if (job is null) return false;
        if (SiteAddress.TryGetJobKey(job.Url, out var key) && key.Length <= 800)
        {
            var record = await db.Applications.SingleOrDefaultAsync(a => a.JobKey == key, ct);
            if (status == JobStatus.Applied && record is null)
                db.Applications.Add(new JobApplication { JobKey = key, JobUrl = job.Url, SubmittedAt = clock.GetUtcNow(), ByAgent = byAgent });
            else if (status != JobStatus.Applied && job.Status == JobStatus.Applied && record is not null)
                db.Applications.Remove(record);
        }
        job.Status = status;
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<JobSource> AddSourceAsync(string? name, string? url, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 200) throw new UserInputException("Enter a company name of up to 200 characters.");
        if (!JobFeeds.TryParseBoard(url, out var feed, out var token))
            throw new UserInputException("Enter a job page address that starts with https://boards.greenhouse.io/, https://job-boards.greenhouse.io/ or https://jobs.lever.co/");
        if (await db.Sources.AnyAsync(s => s.Feed == feed && s.Token == token, ct))
            throw new UserInputException("This company is already in your list.");
        try { await feeds.ReadAsync(feed, token, ct); }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is not OutOfMemoryException)
        {
            throw new UserInputException("No public job feed was found at that address.");
        }
        var source = new JobSource { Name = name.Trim(), Feed = feed, Token = token };
        db.Sources.Add(source);
        await db.SaveChangesAsync(ct);
        return source;
    }

    private static string List(string? text)
    {
        var list = string.Join(", ", JobMatcher.Split(text ?? ""));
        return list.Length <= 1000 ? list : throw new UserInputException("Each list can have up to 1000 characters.");
    }
}
