using System.Security.Cryptography;
using System.Text;
using JobAgent.Core;
using Microsoft.EntityFrameworkCore;

namespace JobAgent.Infrastructure;

public record SearchInput(
    string? Titles, string? Skills, string? Locations, string? ExcludeWords, int? YearsExperience, int MinScore);

public record JobInput(string? Company, string? Title, string? Location, string? Url, string? Description);

public record JobItem(
    int Id, string Title, string Company, string Location, string Url, int? Score, string Reasons, JobStatus Status,
    DateTimeOffset? PostedAt, DateTimeOffset FirstSeenAt, bool Closed, bool Queued);

/// <param name="Needed">How many liked and how many hidden jobs are needed before learning starts.</param>
public record LearningView(int Liked, int Hidden, int Needed, bool Active, double? Quality, bool ComparesResume);

public class JobSearchService(JobAgentDb db, JobFeeds feeds, TimeProvider clock)
{
    private const int AtOnce = 4;
    /// <summary>Points the resume and the user's choices can each add or take away.</summary>
    private const int MaxChange = 10;

    /// <summary>
    /// Checks every followed company and returns how many new jobs match the search.
    /// One failing company does not stop the others.
    /// </summary>
    public async Task<int> CollectAsync(CancellationToken ct = default)
    {
        var started = clock.GetUtcNow();
        var preferences = await db.Search.AsNoTracking().SingleAsync(ct);
        var matcher = new JobMatcher(preferences);
        using var slots = new SemaphoreSlim(AtOnce);
        var reads = new List<(JobSource Source, Task<FeedResult> Read)>();
        foreach (var source in await db.Sources.Where(s => s.Enabled && s.Feed != FeedType.Manual).OrderBy(s => s.Id).ToListAsync(ct))
        {
            var known = await db.Jobs.Where(j => j.SourceId == source.Id && j.ClosedAt == null).ToDictionaryAsync(j => j.ExternalId, j => j.Url, ct);
            var query = new FeedQuery(JobMatcher.Split(preferences.Titles), matcher.SearchPlace, matcher.MayMatch, known);
            reads.Add((source, ReadAsync(source.Feed, source.Token, query)));
        }
        async Task<FeedResult> ReadAsync(FeedType feed, string token, FeedQuery query)
        {
            await slots.WaitAsync(ct);
            try { return await feeds.ReadAsync(feed, token, query, ct); }
            finally { slots.Release(); }
        }
        // Reading runs side by side. Saving does not, because a database context works on one thing at a time.
        await Task.WhenAll(reads.Select(r => r.Read)).ContinueWith(_ => { }, CancellationToken.None);
        ct.ThrowIfCancellationRequested();

        foreach (var (source, read) in reads)
        {
            try
            {
                await UpdateAsync(source, await read, ct);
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

    private async Task UpdateAsync(JobSource source, FeedResult result, CancellationToken ct)
    {
        var (found, closed) = result;
        var known = await db.Jobs.Where(j => j.SourceId == source.Id).ToDictionaryAsync(j => j.ExternalId, ct);
        if (closed is null && found.Count == 0 && known.Values.Any(j => j.ClosedAt is null))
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
        foreach (var gone in known.Values.Where(j => closed is null || closed.Contains(j.ExternalId))) gone.ClosedAt ??= now;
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
        var search = await db.Search.SingleAsync(ct);
        var matcher = new JobMatcher(search);
        var jobs = await db.Jobs.Where(j => j.ClosedAt == null).ToListAsync(ct);
        var fit = await ReadResumeAsync(ct) is { } resume ? ResumeFit.Rank(resume, jobs.Select(j => j.Description).ToList()) : new double?[jobs.Count];
        var (likes, quality) = await LearnAsync(ct);
        search.LearnedQuality = quality;

        for (var i = 0; i < jobs.Count; i++)
        {
            var job = jobs[i];
            if (matcher.Match(job.Title, job.Location, job.Description) is not { } match)
            {
                (job.Score, job.Reasons) = (null, "");
                continue;
            }
            // The user's own rules decide most of the score. The resume and learned choices only move it a little.
            var (score, reasons) = ((double)match.Score, match.Reasons);
            if (fit[i] is { } closer)
            {
                score += (closer - 0.5) * 2 * MaxChange;
                reasons += $" Closer to your resume than {Math.Round(closer * 100)}% of all jobs found.";
            }
            if (likes is not null)
            {
                var chance = likes(JobTaste.TextOf(job.Title, job.Description));
                score += (chance - 0.5) * 2 * MaxChange;
                if (chance >= 0.65) reasons += " Similar to jobs you saved or applied for.";
                else if (chance <= 0.35) reasons += " Similar to jobs you hid.";
            }
            job.Score = (int)Math.Round(Math.Clamp(score, 0, Math.Max(match.Limit, match.Score)));
            job.Reasons = reasons[..Math.Min(reasons.Length, 1000)];
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task<string?> ReadResumeAsync(CancellationToken ct)
    {
        var file = await db.Profiles.Select(p => new { p.ResumeName, p.ResumeFile }).SingleAsync(ct);
        if (file.ResumeName is null || file.ResumeFile is null) return null;
        try { return ResumeFiles.ReadText(file.ResumeName, file.ResumeFile); }
        catch (UserInputException) { return null; }
    }

    private async Task<(Func<string, float>? Predict, double? Quality)> LearnAsync(CancellationToken ct)
    {
        const int latest = 300;
        async Task<List<string>> Texts(bool hidden) =>
            (await db.Jobs.Where(j => hidden ? j.Status == JobStatus.Hidden : j.Status == JobStatus.Saved || j.Status == JobStatus.Applied)
                .OrderByDescending(j => j.Id).Take(latest).Select(j => new { j.Title, j.Description }).ToListAsync(ct))
            .Select(j => JobTaste.TextOf(j.Title, j.Description)).ToList();
        return JobTaste.Learn(await Texts(false), await Texts(true));
    }

    public async Task<LearningView> LearningAsync(CancellationToken ct = default)
    {
        var liked = await db.Jobs.CountAsync(j => j.Status == JobStatus.Saved || j.Status == JobStatus.Applied, ct);
        var hidden = await db.Jobs.CountAsync(j => j.Status == JobStatus.Hidden, ct);
        var quality = await db.Search.Select(s => s.LearnedQuality).SingleAsync(ct);
        return new(liked, hidden, JobTaste.MinEach, quality >= JobTaste.MinQuality, quality, await ReadResumeAsync(ct) is not null);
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
                j.PostedAt, j.FirstSeenAt, j.ClosedAt != null, j.Queue == QueueState.Queued)).ToListAsync(ct);
    }

    /// <summary>Applied jobs are also recorded for the apply rules, so the agent never applies twice.</summary>
    public async Task<bool> SetStatusAsync(int id, JobStatus status, CancellationToken ct = default, bool byAgent = false)
    {
        if (!Enum.IsDefined(status)) throw new UserInputException("Unknown job status.");
        var job = await db.Jobs.FindAsync([id], ct);
        if (job is null) return false;
        // The agent pressed Submit and the user now says that it worked, so it is still the agent's application.
        byAgent |= job.SubmitPressedAt is not null;
        if (status is JobStatus.Applied or JobStatus.Hidden) (job.Queue, job.QueueNote) = (QueueState.None, "");
        if (SiteAddress.TryGetJobKey(job.Url, out var key) && key.Length <= 800)
        {
            var record = await db.Applications.SingleOrDefaultAsync(a => a.JobKey == key, ct);
            if (status == JobStatus.Applied && record is null)
                db.Applications.Add(new JobApplication { JobKey = key, JobUrl = job.Url, SubmittedAt = clock.GetUtcNow(), ByAgent = byAgent });
            else if (status != JobStatus.Applied && job.Status == JobStatus.Applied && record is not null)
                db.Applications.Remove(record);
        }
        job.Status = status;
        job.SubmitPressedAt = null;
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<JobSource> AddSourceAsync(string? name, string? url, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 200) throw new UserInputException("Enter a company name of up to 200 characters.");
        if (!JobFeeds.TryParseBoard(url, out var feed, out var token))
            throw new UserInputException("Enter the address of the company's job page, starting with https://");
        if (await db.Sources.AnyAsync(s => s.Feed == feed && s.Token == token, ct))
            throw new UserInputException("This company is already in your list.");
        try { await feeds.CheckAsync(feed, token, ct); }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is not OutOfMemoryException)
        {
            throw new UserInputException(feed == FeedType.Website
                ? "This site does not offer its jobs in a form the app can read, or it refuses programs. You can still add single jobs by link on the Jobs page."
                : "No public job feed was found at that address.");
        }
        var source = new JobSource { Name = name.Trim(), Feed = feed, Token = token };
        db.Sources.Add(source);
        await db.SaveChangesAsync(ct);
        return source;
    }

    /// <summary>Adds one job by hand, for company sites that cannot be read. It goes to Saved.</summary>
    public async Task<int> AddJobAsync(JobInput input, CancellationToken ct = default)
    {
        string company = input.Company?.Trim() ?? "", title = input.Title?.Trim() ?? "", url = input.Url?.Trim() ?? "";
        var token = AnswerFinder.Simplify(company);
        if (token.Length == 0 || company.Length > 100) throw new UserInputException("Enter a company name of up to 100 characters.");
        if (title.Length is 0 or > 300) throw new UserInputException("Enter a job title of up to 300 characters.");
        if (input.Location?.Length > 300 || input.Description?.Length > 20000) throw new UserInputException("The place or the job text is too long.");
        if (url.Length > 1000 || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || !SiteAddress.TryGetJobKey(url, out var key))
            throw new UserInputException("Enter the full job address, starting with https://");
        if (await db.Jobs.AnyAsync(j => j.Url == url, ct)) throw new UserInputException("This job is already in your list.");

        var source = await db.Sources.SingleOrDefaultAsync(s => s.Feed == FeedType.Manual && s.Token == token, ct)
            ?? db.Sources.Add(new JobSource { Name = company, Feed = FeedType.Manual, Token = token }).Entity;
        var job = new Job
        {
            Source = source, ExternalId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))), Title = title, Url = url,
            Location = input.Location?.Trim() ?? "", Description = input.Description?.Trim() ?? "", FirstSeenAt = clock.GetUtcNow(), Status = JobStatus.Saved,
        };
        db.Jobs.Add(job);
        await db.SaveChangesAsync(ct);
        await ScoreAsync(ct);
        return job.Id;
    }

    private static string List(string? text)
    {
        var list = string.Join(", ", JobMatcher.Split(text ?? ""));
        return list.Length <= 1000 ? list : throw new UserInputException("Each list can have up to 1000 characters.");
    }
}
