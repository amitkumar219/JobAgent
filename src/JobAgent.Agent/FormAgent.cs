using System.Text.Json;
using System.Text.RegularExpressions;
using JobAgent.Core;
using JobAgent.Infrastructure;
using Microsoft.Playwright;

namespace JobAgent.Agent;

public enum AgentStatus { Idle, Running, NeedsYou, ReadyForReview, Submitted, Stopped }
public enum FieldStatus { Filled, AlreadyFilled, NeedsYou, LeftEmpty }
public record FieldResult(string Page, string Label, FieldStatus Status);

public interface IAgentProgress
{
    void Report(AgentStatus status, string message);
    void Report(FieldResult field);
}

/// <summary>A safe, readable reason why the agent stopped.</summary>
public class AgentStopException(string message) : Exception(message);

/// <summary>
/// Signs in and fills an application, then leaves it open for the user to review.
/// It clicks only "Sign in", "Next" and choices in lists. There is no code path that presses Submit.
/// </summary>
public partial class FormAgent(
    IPage page, VaultService vault, UserProfile profile, IReadOnlyList<SavedAnswer> answers, IAgentProgress progress)
{
    private const int MaxSteps = 40;
    private static readonly string Reader = ReadScript();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private string _site = "";

    public bool AllowSignIn { get; init; } = true;
    public TimeSpan UserTimeout { get; init; } = TimeSpan.FromMinutes(15);
    public TimeSpan PageTimeout { get; init; } = TimeSpan.FromSeconds(10);

    public async Task RunAsync(string jobUrl, CancellationToken ct = default)
    {
        if (!SiteAddress.TryGetSite(jobUrl, out _site)) throw new AgentStopException("The job address is not valid.");
        page.SetDefaultTimeout((float)PageTimeout.TotalMilliseconds);
        progress.Report(AgentStatus.Running, "Opening the job page.");
        await page.GotoAsync(jobUrl);
        // Forms built in the browser can lose text that is typed before their scripts have started.
        try { await page.WaitForLoadStateAsync(LoadState.NetworkIdle, new() { Timeout = 5000 }); }
        catch (TimeoutException) { /* Some pages never become quiet. */ }

        var triedSignIn = false;
        for (var step = 0; step < MaxSteps; step++)
        {
            ct.ThrowIfCancellationRequested();
            var view = await ReadAsync(ct);

            if (view.SecurityCheck)
            {
                await WaitForUserAsync("The site shows a security check. Please complete it in the browser.", v => !v.SecurityCheck, ct);
            }
            else if (view.PasswordCount > 0)
            {
                if (!AllowSignIn) throw new AgentStopException("This form asks for a login, which the agent does not use here.");
                if (triedSignIn) throw new AgentStopException("The site did not accept the login. The agent will not try again.");
                triedSignIn = true;
                await SignInAsync(view, ct);
            }
            else if (view.NextRef is null && !view.HasSubmit)
            {
                throw new AgentStopException("The agent does not recognise this page.");
            }
            else if (view.NextRef is not null && PersonalPage().IsMatch(view.Title))
            {
                await WaitForUserAsync($"Please complete \"{view.Title}\" yourself, then click Next.", v => Moved(view, v), ct);
            }
            else
            {
                var missing = await FillAsync(view, ct);
                if (view.NextRef is null)
                {
                    progress.Report(AgentStatus.ReadyForReview, missing.Count == 0
                        ? "The form is filled in. Please review it in the browser. Nothing was submitted yet."
                        : $"Please complete: {string.Join(", ", missing)}. Nothing was submitted yet.");
                    return;
                }
                if (missing.Count > 0)
                    await WaitForUserAsync($"Please complete: {string.Join(", ", missing)}. Then click Next.", v => Moved(view, v), ct);
                else
                    await NextAsync(view, ct);
            }
        }
        throw new AgentStopException("The application has too many steps.");
    }

    private async Task SignInAsync(PageView view, CancellationToken ct)
    {
        if (view.PasswordCount > 1) throw new AgentStopException("The site asks for a new account. The agent cannot create accounts yet.");
        if (view.UserNameRef is null || view.PasswordRef is null || view.SignInRef is null)
            throw new AgentStopException("The agent does not recognise this sign-in page.");
        if (view.LoginTarget is not null && !IsApprovedSite(view.LoginTarget))
            throw new AgentStopException("The sign-in form sends the password to another site, so it was not filled in.");

        progress.Report(AgentStatus.Running, "Signing in.");
        var allowed = await vault.UseSecretAsync(page.Url, async secret =>
        {
            if (!IsApprovedSite(page.Url)) throw new AgentStopException("The page moved to another site.");
            try
            {
                await At(view.UserNameRef).FillAsync(secret.UserName);
                await At(view.PasswordRef).FillAsync(secret.Password);
                await At(view.SignInRef).ClickAsync();
            }
            catch (PlaywrightException)
            {
                // The original error can contain the typed text, so it must not be passed on or logged.
                throw new AgentStopException("The sign-in page could not be filled in.");
            }
        }, ct);
        if (!allowed) throw new AgentStopException("There is no approved login for this site in your vault.");
        await WaitAsync(v => v.PasswordCount == 0 || v.SecurityCheck, PageTimeout, ct);
    }

    /// <summary>Fills what it can and returns the required fields that the user must complete.</summary>
    private async Task<List<string>> FillAsync(PageView view, CancellationToken ct)
    {
        progress.Report(AgentStatus.Running, $"Filling in \"{view.Title}\".");
        var title = view.Title;
        var missing = new List<string>();
        void Add(PageField field, string name, FieldStatus status)
        {
            if (status == FieldStatus.NeedsYou) missing.Add(name);
            progress.Report(new FieldResult(title, name, status));
        }

        // The resume goes first, because some sites read it and fill in other fields by themselves.
        var before = view.Fields.Where(f => f.Filled).Select(f => f.Key).ToHashSet();
        var resumes = new List<PageField>();
        foreach (var field in view.Fields.Where(f => f.Kind == "file" && !f.Filled))
            if (await TryFillAsync(field, ct)) resumes.Add(field);
        if (resumes.Count > 0)
        {
            await Task.Delay(500, ct);
            await WaitAsync(v => !v.Busy, TimeSpan.FromSeconds(20), ct);
            view = await ReadAsync(ct);
        }

        // A second pass checks that the page kept every value. What the site guessed from the resume is replaced.
        var tried = new Dictionary<string, bool>();
        for (var pass = 0; pass < 2; pass++)
        {
            foreach (var field in view.Fields.Where(f => f.Kind != "file" && !before.Contains(f.Key) && (pass == 0 || !f.Filled)))
                if (tried.GetValueOrDefault(field.Key, true)) tried[field.Key] = await TryFillAsync(field, ct);
            view = await ReadAsync(ct);
        }

        foreach (var field in resumes)
        {
            // Some pages replace the file box with the file name after an upload.
            var box = view.Fields.Find(f => f.Key == field.Key);
            var done = box?.Filled ?? await page.GetByText(profile.ResumeName!).CountAsync() > 0;
            Add(field, done ? $"{field.Label}: {profile.ResumeName}" : field.Label, done ? FieldStatus.Filled : FieldStatus.NeedsYou);
        }
        foreach (var field in view.Fields.Where(f => resumes.All(r => r.Key != f.Key)))
            Add(field, field.Label.Length > 0 ? field.Label : "Field without a name",
                field.Filled ? tried.GetValueOrDefault(field.Key) ? FieldStatus.Filled : FieldStatus.AlreadyFilled
                : field.Required ? FieldStatus.NeedsYou : FieldStatus.LeftEmpty);
        return missing;
    }

    /// <summary>
    /// Waits until the user has sent the application, for as long as the page stays open. It only looks at the page.
    /// </summary>
    public async Task WaitForSentAsync(CancellationToken ct = default)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (IsApprovedSite(page.Url) && (SentAddress().IsMatch(new Uri(page.Url).AbsolutePath) || await page.EvaluateAsync<bool>(SentScript))) return;
            }
            catch (PlaywrightException) when (!page.IsClosed) { /* The page is changing. */ }
            await Task.Delay(500, ct);
        }
    }

    // A thank-you text counts only when the form is gone, because a job text can also say "thank you".
    private const string SentScript =
        "() => !document.querySelector('form input') && /thank(s| you) for (applying|your (application|interest)|taking)|application (has been |was )?(submitted|received)/i.test(document.body.innerText)";

    private async Task<bool> TryFillAsync(PageField field, CancellationToken ct)
    {
        // A tick usually means agreeing to something, so it is always left to the user.
        if (field.Kind == "checkbox") return false;
        if (field.Kind == "file")
        {
            if (profile.ResumeFile is null || !Resume().IsMatch($"{field.Label} {field.Id} {field.Key}")) return false;
            var type = profile.ResumeName!.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
                ? "application/pdf" : "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
            await At(field.Ref).SetInputFilesAsync(new FilePayload { Name = profile.ResumeName, MimeType = type, Buffer = profile.ResumeFile });
            return true;
        }

        var answer = AnswerFinder.Find(field.Label, field.Id, profile, answers);
        if (answer is null) return false;
        if (field.Kind == "text")
        {
            await At(field.Ref).FillAsync(answer);
            return true;
        }
        if (field.Kind is "combo" or "place") return await PickFromListAsync(field, answer, ct);

        var choice = field.Options.FindIndex(o => AnswerFinder.Simplify(o) == AnswerFinder.Simplify(answer));
        if (choice < 0) return false;
        if (field.Kind == "select") await At(field.Ref).SelectOptionAsync(new SelectOptionValue { Label = field.Options[choice] });
        else await At(field.OptionRefs![choice]).CheckAsync();
        return true;
    }

    /// <summary>Searches a list that opens while typing. Only a choice that says the same as the answer is clicked.</summary>
    private async Task<bool> PickFromListAsync(PageField field, string answer, CancellationToken ct)
    {
        var isPlace = field.Kind == "place" || PlaceLabel().IsMatch(field.Label);
        var input = At(field.Ref);
        await input.ClickAsync();
        await input.PressSequentiallyAsync(isPlace ? answer.Split(',')[0].Trim() : answer, new() { Delay = 20 });
        var choices = page.Locator("[role=option]:visible, .dropdown-results > *:visible");
        var until = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < until)
        {
            var match = (await choices.AllInnerTextsAsync()).ToList().FindIndex(c => ListChoice.Matches(c, answer, isPlace));
            if (match >= 0)
            {
                await choices.Nth(match).ClickAsync();
                return true;
            }
            await Task.Delay(250, ct);
        }
        await input.FillAsync("");
        await input.PressAsync("Escape");
        return false;
    }

    private async Task NextAsync(PageView view, CancellationToken ct)
    {
        // Some sites reuse one button for Next and Submit, so its text is checked again just before the click.
        var button = At(view.NextRef!);
        if (!NextText().IsMatch(await button.InnerTextAsync())) throw new AgentStopException("The Next button changed, so it was not clicked.");
        await button.ClickAsync();
        if (!await WaitAsync(v => Moved(view, v), PageTimeout, ct))
            await WaitForUserAsync("The site needs something more on this page. Please complete it, then click Next.", v => Moved(view, v), ct);
    }

    private async Task WaitForUserAsync(string message, Func<PageView, bool> done, CancellationToken ct)
    {
        progress.Report(AgentStatus.NeedsYou, message);
        if (!await WaitAsync(done, UserTimeout, ct)) throw new AgentStopException("The agent waited too long and stopped.");
        progress.Report(AgentStatus.Running, "Thank you. Continuing.");
    }

    private async Task<bool> WaitAsync(Func<PageView, bool> done, TimeSpan limit, CancellationToken ct)
    {
        var until = DateTime.UtcNow + limit;
        while (DateTime.UtcNow < until)
        {
            if (done(await ReadAsync(ct))) return true;
            await Task.Delay(300, ct);
        }
        return false;
    }

    private async Task<PageView> ReadAsync(CancellationToken ct)
    {
        var until = DateTime.UtcNow + PageTimeout;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            PageView? view = null;
            try { view = JsonSerializer.Deserialize<PageView>(await page.EvaluateAsync<string>(Reader), Json); }
            catch (PlaywrightException) when (!page.IsClosed && DateTime.UtcNow < until) { /* The page is still changing. */ }

            if (view is not null)
            {
                if (!IsApprovedSite(view.Address)) throw new AgentStopException("The page moved to another site, so the agent stopped.");
                var loaded = view.Title.Length > 0 && (view.SecurityCheck || view.PasswordCount > 0 || view.NextRef is not null || view.HasSubmit);
                if (loaded || DateTime.UtcNow >= until) return view;
            }
            await Task.Delay(200, ct);
        }
    }

    private bool IsApprovedSite(string url) => SiteAddress.TryGetSite(url, out var site) && site == _site;
    private ILocator At(string reference) => page.Locator($"[data-jobagent=\"{reference}\"]");
    private static bool Moved(PageView before, PageView now) =>
        now.Title.Length > 0 && (now.Title != before.Title || now.Address != before.Address);

    private static string ReadScript()
    {
        using var stream = typeof(FormAgent).Assembly.GetManifestResourceStream("PageReader.js")!;
        using var reader = new StreamReader(stream);
        var text = reader.ReadToEnd();
        return text[text.IndexOf("() =>", StringComparison.Ordinal)..];
    }

    [GeneratedRegex("voluntary|disclosure|self.?identif|equal opportunity", RegexOptions.IgnoreCase)]
    private static partial Regex PersonalPage();
    [GeneratedRegex(@"/(thanks|confirmation)/?$", RegexOptions.IgnoreCase)]
    private static partial Regex SentAddress();
    [GeneratedRegex(@"^\s*(current )?location\b", RegexOptions.IgnoreCase)]
    private static partial Regex PlaceLabel();
    [GeneratedRegex(@"\b(resume|résumé|cv)\b|file-upload", RegexOptions.IgnoreCase)]
    private static partial Regex Resume();
    [GeneratedRegex(@"^\s*(next|continue|save and continue)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex NextText();

    private record PageView(
        string Title, string Address, List<PageField> Fields, bool SecurityCheck, int PasswordCount, string? UserNameRef,
        string? PasswordRef, string? SignInRef, string? LoginTarget, string? NextRef, bool HasSubmit, bool Busy);
    private record PageField(
        string Ref, string Kind, string Id, string Key, string Label, bool Required, bool Filled, List<string> Options, List<string>? OptionRefs);
}
