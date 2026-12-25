using System.Text.Json;
using System.Text.RegularExpressions;
using JobAgent.Core;
using JobAgent.Infrastructure;
using Microsoft.Playwright;

namespace JobAgent.Agent;

public enum AgentStatus { Idle, Running, NeedsYou, ReadyForReview, Submitted, Stopped }
public enum FieldStatus { Filled, AlreadyFilled, NeedsYou, LeftEmpty }
/// <param name="Kind">How the question is answered, or empty when an answer cannot be saved for it.</param>
public record FieldResult(string Page, string Label, FieldStatus Status, string Kind = "", IReadOnlyList<string>? Options = null);

public interface IAgentProgress
{
    void Report(AgentStatus status, string message);
    void Report(FieldResult field);
    /// <summary>True once after the user clicked Continue in the app.</summary>
    bool TakeContinue() => false;
}

/// <param name="Unanswered">Required fields that are still empty.</param>
/// <param name="Sensitive">A salary, legal or personal question was answered by the agent or is on the last page.</param>
/// <param name="SensitiveSaved">Every such question got the answer that the user saved for exactly that question.</param>
/// <param name="RobotCheck">The page checks for robots, also when that only happens on sending.</param>
public record FormFacts(int Unanswered, bool Sensitive, bool RobotCheck, bool SensitiveSaved = false);

/// <summary>A safe, readable reason why the agent stopped.</summary>
public class AgentStopException(string message) : Exception(message);
/// <summary>The user did not answer in time.</summary>
public class AgentTimeoutException() : AgentStopException("The agent waited too long and stopped.");

/// <summary>
/// Signs in, or creates the account the user approved, and fills an application. It then leaves the form open for the user
/// to review. It presses Submit only when <see cref="Decide"/> says that every rule of the user is met.
/// </summary>
public partial class FormAgent(
    IPage page, VaultService vault, UserProfile profile, IReadOnlyList<SavedAnswer> answers, IAgentProgress progress)
{
    private const int MaxSteps = 40;
    private const int MaxHelp = 10;
    private const int MaxQuestion = 400;
    private static readonly string Reader = ReadScript();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private string _site = "";
    private string _jobUrl = "";
    private IReadOnlyList<SavedAnswer> _answers = answers;
    private bool _sensitive;
    /// <summary>Pages with a sensitive answer that did not come from the user's saved answers.</summary>
    private readonly HashSet<string> _unsaved = [];
    private readonly HashSet<string> _byAgent = [];
    private readonly HashSet<string> _addedHistory = [];
    /// <summary>The personal page that the user said is complete.</summary>
    private string _checkedPage = "";
    private DateTime _pressedAt;
    private bool _signedIn;
    private bool _created;
    private bool _creating;
    private bool _askedForEmail;
    private int _switches;

    public bool AllowSignIn { get; init; } = true;
    /// <summary>The form is not known. The user opens it, and the agent fills in the page that the user confirmed.</summary>
    public bool Assisted { get; init; }
    /// <summary>The user allows personal pages to be passed when every question on them has a saved answer.</summary>
    public bool TrustSavedAnswers { get; init; }
    /// <summary>Gets the answers again before each page, because the user can save new ones while the agent waits.</summary>
    public Func<CancellationToken, Task<IReadOnlyList<SavedAnswer>>>? ReloadAnswers { get; init; }
    /// <summary>How long a confirmation may take after the agent pressed Submit, before the user is asked to look.</summary>
    public TimeSpan ConfirmTimeout { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>Applies the user's rules to the finished form. Without it, nothing is ever submitted.</summary>
    public Func<FormFacts, CancellationToken, Task<ApplyDecision>>? Decide { get; init; }
    /// <summary>Runs just before the agent presses Submit.</summary>
    public Func<Task>? BeforeSubmit { get; init; }
    public bool PressedSubmit { get; private set; }
    public TimeSpan UserTimeout { get; init; } = TimeSpan.FromMinutes(15);
    public TimeSpan PageTimeout { get; init; } = TimeSpan.FromSeconds(10);

    public async Task RunAsync(string jobUrl, CancellationToken ct = default)
    {
        if (!SiteAddress.TryGetSite(jobUrl, out _site)) throw new AgentStopException("The job address is not valid.");
        _jobUrl = jobUrl;
        page.SetDefaultTimeout((float)PageTimeout.TotalMilliseconds);
        progress.Report(AgentStatus.Running, "Opening the job page.");
        await OpenAsync();
        if (!Assisted)
        {
            await WaitAsync(v => v.Known, PageTimeout, ct);
            await StepsAsync(ct);
            return;
        }
        await AskForFormAsync("Please open the application form in Chrome. Sign in or create an account there if the site asks for it. Then click Continue here.", ct);
        for (var asked = 0; ; asked++)
        {
            try
            {
                await StepsAsync(ct);
                return;
            }
            catch (AgentStopException ex) when (ex is not AgentTimeoutException && asked < MaxHelp && page.Context.Pages.Any(p => !p.IsClosed))
            {
                await AskForFormAsync($"{ex.Message} Please go to the page with the form in Chrome, then click Continue here.", ct);
            }
        }
    }

    private async Task AskForFormAsync(string message, CancellationToken ct)
    {
        progress.TakeContinue();
        progress.Report(AgentStatus.NeedsYou, message);
        var until = DateTime.UtcNow + UserTimeout;
        while (!progress.TakeContinue())
        {
            if (page.Context.Pages.All(p => p.IsClosed)) throw new AgentStopException("The browser was closed.");
            if (DateTime.UtcNow >= until) throw new AgentTimeoutException();
            await Task.Delay(300, ct);
        }
        progress.Report(AgentStatus.Running, "Thank you. Continuing.");
        await UseShownPageAsync();
    }

    /// <summary>Works on the tab the user is looking at. Clicking Continue confirms that its site is the right one.</summary>
    private async Task UseShownPageAsync()
    {
        foreach (var tab in page.Context.Pages.Where(p => !p.IsClosed).Reverse())
        {
            try { if (!await tab.EvaluateAsync<bool>("() => document.visibilityState === 'visible'")) continue; }
            catch (PlaywrightException) { continue; }
            page = tab;
            break;
        }
        page.SetDefaultTimeout((float)PageTimeout.TotalMilliseconds);
        if (!SiteAddress.TryGetSite(page.Url, out _site)) throw new AgentStopException("This page has no safe address.");
    }

    private async Task StepsAsync(CancellationToken ct)
    {
        for (var step = 0; step < MaxSteps; step++)
        {
            ct.ThrowIfCancellationRequested();
            var view = await SettledAsync(ct);
            if (_creating && !view.SecurityCheck && view.PasswordCount < 2)
            {
                await vault.MarkRegisteredAsync(_site, ct);
                (_creating, _created) = (false, true);
            }

            if (view.SecurityCheck)
            {
                await WaitForUserAsync("The site shows a security check. Please complete it in the browser.", v => !v.SecurityCheck, ct);
            }
            else if (view.PasswordCount > 0)
            {
                if (!AllowSignIn) throw new AgentStopException("This form asks for a login, which the agent does not use here.");
                await AccountAsync(view, ct);
            }
            else if (view.NextRef is null && !view.HasSubmit && !(Assisted && view.Fields.Count > 0))
            {
                throw new AgentStopException(view.Title.Length == 0
                    ? "The page stayed empty. Some sites refuse visitors for a while after many visits. Please try again later."
                    : "The agent does not recognise this page.");
            }
            else if (view.NextRef is not null && PersonalPage().IsMatch(view.Title))
            {
                await PersonalPageAsync(view, ct);
            }
            else
            {
                var missing = await FillAsync(view, ct);
                if (view.NextRef is null)
                {
                    await FinishAsync(missing, ct);
                    return;
                }
                if (missing.Count > 0)
                    await WaitForUserAsync($"Please complete: {string.Join(", ", missing)}. Then click Next. You can also answer in Job Agent.", v => Moved(view, v), ct);
                else
                    await NextAsync(view, ct);
            }
        }
        throw new AgentStopException("The application has too many steps.");
    }

    /// <summary>
    /// Fills a page with voluntary or legal questions only from answers saved for them. The user checks it, unless they
    /// allowed saved answers here and nothing is open.
    /// </summary>
    private async Task PersonalPageAsync(PageView view, CancellationToken ct)
    {
        var missing = await FillAsync(view, ct);
        var answered = view.Fields.Any(f => _byAgent.Contains($"{view.Title}|{f.Key}"));
        if (missing.Count == 0 && (_checkedPage == view.Title || TrustSavedAnswers && answered && !_unsaved.Contains(view.Title)))
        {
            await NextAsync(view, ct);
            return;
        }
        var open = missing.Count > 0 ? $" Still open: {string.Join(", ", missing)}." : "";
        if (await WaitForUserAsync($"Please complete \"{view.Title}\" yourself, then click Next.{open}", v => Moved(view, v), ct)) _checkedPage = view.Title;
    }

    private async Task OpenAsync()
    {
        await page.GotoAsync(_jobUrl);
        // Forms built in the browser can lose text that is typed before their scripts have started.
        try { await page.WaitForLoadStateAsync(LoadState.NetworkIdle, new() { Timeout = 5000 }); }
        catch (TimeoutException) { /* Some pages never become quiet. */ }
    }

    private async Task FinishAsync(List<string> missing, CancellationToken ct)
    {
        var message = missing.Count == 0
            ? "The form is filled in. Please review it in the browser. Nothing was submitted yet."
            : $"Please complete: {string.Join(", ", missing)}. Nothing was submitted yet.";
        if (Decide is not null)
        {
            // Read again, because some robot checks load only after the form was filled in.
            var view = await ReadAsync(ct);
            var decision = await Decide(new(missing.Count, _sensitive, view.BotCheck || view.SecurityCheck, _sensitive && _unsaved.Count == 0), ct);
            if (decision.Action == ApplyAction.Submit && view.SubmitRef is not null)
            {
                await SubmitAsync(view.SubmitRef, ct);
                return;
            }
            if (decision.Reasons.Count > 0) message += $" Why the agent did not send it: {string.Join(" ", decision.Reasons)}";
        }
        progress.Report(AgentStatus.ReadyForReview, message);
    }

    private async Task SubmitAsync(string reference, CancellationToken ct)
    {
        var button = At(reference);
        if (!SubmitText().IsMatch(await button.InnerTextAsync())) throw new AgentStopException("The Submit button changed, so it was not clicked.");
        progress.Report(AgentStatus.Running, "All your rules are met. Sending the application.");
        ct.ThrowIfCancellationRequested();
        if (BeforeSubmit is not null) await BeforeSubmit();
        // From here on the application counts as sent, even if the click reports an error.
        (PressedSubmit, _pressedAt) = (true, DateTime.UtcNow);
        try { await button.ClickAsync(); }
        catch (PlaywrightException) when (!page.IsClosed) { /* The page can change during the click. */ }
        catch (TimeoutException) { /* The user is asked to check the page when no confirmation follows. */ }
    }

    /// <summary>Handles a page with a password: creates the approved account once, or signs in once.</summary>
    private async Task AccountAsync(PageView view, CancellationToken ct)
    {
        var account = await vault.FindAsync(page.Url, ct);
        var create = account is { Registered: false } && !_created;
        var isCreatePage = view.PasswordCount > 1;
        if (account is not null && create != isCreatePage && (isCreatePage ? view.SignInLinkRef : view.CreateLinkRef) is { } link)
        {
            if (++_switches > 3) throw new AgentStopException("The agent does not recognise this sign-in page.");
            await At(link).ClickAsync();
            await WaitAsync(v => v.PasswordCount > 0 && v.PasswordCount > 1 != isCreatePage, PageTimeout, ct);
            return;
        }
        if (isCreatePage && create)
        {
            await CreateAccountAsync(view, ct);
            return;
        }
        if (isCreatePage && account is not null) throw new AgentStopException("The site asks for a new account, but your vault says that you already have one.");

        if (_signedIn)
        {
            if (!_created || _askedForEmail) throw new AgentStopException("The site did not accept the login. The agent will not try again.");
            // Many sites accept a new login only after the link in their email was opened.
            _askedForEmail = true;
            await WaitForUserAsync("Your account was created. The site may have sent an email with a link to confirm it. Open that link, then click Continue here.",
                v => v.PasswordCount == 0 && !v.SecurityCheck, ct);
            if ((await ReadAsync(ct)).PasswordCount == 0) return;
            _signedIn = false;
            await OpenAsync();
            return;
        }
        _signedIn = true;
        await SignInAsync(view, ct);
    }

    private async Task CreateAccountAsync(PageView view, CancellationToken ct)
    {
        if (_creating) throw new AgentStopException("The site did not accept the new account. The agent will not try again.");
        if (view.UserNameRef is null || view.CreateRef is null) throw new AgentStopException("The agent does not recognise this account page.");
        RefuseOtherTarget(view);
        progress.Report(AgentStatus.Running, "Creating your account on this site.");

        foreach (var field in view.Fields)
        {
            // The user approved the site's terms and privacy notice in the app. Offers and newsletters stay unticked.
            if (field.Kind == "checkbox" && !field.Filled && Terms().IsMatch(field.Label) && !Offers().IsMatch(field.Label)) await At(field.Ref).CheckAsync();
            else if (field.Kind == "text" && !field.Filled && field.Id != "email") await TryFillAsync(field, ct);
        }
        await UseLoginAsync(view, view.CreateRef, ct);
        _creating = true;
        if (await WaitAsync(v => v.PasswordCount < 2 || v.SecurityCheck || v.Error.Length > 0, PageTimeout, ct) &&
            await ReadAsync(ct) is { PasswordCount: > 1, SecurityCheck: false } now)
        {
            if (AlreadyExists().IsMatch(now.Error))
            {
                throw new AgentStopException("This site already has an account with your email. Save its password on the Vault page, then try again.");
            }
        }
        if ((await ReadAsync(ct)) is { PasswordCount: > 1, SecurityCheck: false })
            await WaitForUserAsync("The site wants something more for the new account. Please complete it in the browser and create the account there. Keep the password that is filled in.",
                v => v.PasswordCount < 2, ct);
    }

    private void RefuseOtherTarget(PageView view)
    {
        if (view.LoginTarget is not null && !IsApprovedSite(view.LoginTarget))
            throw new AgentStopException("The sign-in form sends the password to another site, so it was not filled in.");
    }

    private async Task SignInAsync(PageView view, CancellationToken ct)
    {
        if (view.PasswordCount > 1) throw new AgentStopException("There is no approved login for this site in your vault, and the site asks for a new account.");
        if (view.UserNameRef is null || view.SignInRef is null) throw new AgentStopException("The agent does not recognise this sign-in page.");
        RefuseOtherTarget(view);
        progress.Report(AgentStatus.Running, "Signing in.");
        await UseLoginAsync(view, view.SignInRef, ct);
        if (await WaitAsync(v => v.PasswordCount == 0 || v.SecurityCheck, PageTimeout, ct) && await vault.FindAsync(page.Url, ct) is { Registered: false }
            && (await ReadAsync(ct)).PasswordCount == 0) await vault.MarkRegisteredAsync(_site, ct);
    }

    /// <summary>Types the login into the page and clicks the button. The password goes nowhere else.</summary>
    private async Task UseLoginAsync(PageView view, string button, CancellationToken ct)
    {        var allowed = await vault.UseSecretAsync(page.Url, async secret =>
        {
            if (!IsApprovedSite(page.Url)) throw new AgentStopException("The page moved to another site.");
            try
            {
                await At(view.UserNameRef!).FillAsync(secret.UserName);
                foreach (var box in view.PasswordRefs) await At(box).FillAsync(secret.Password);
                await At(button).ClickAsync();
            }
            catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
            {
                // The original error can contain the typed text, so it must not be passed on or logged.
                throw new AgentStopException("The sign-in page could not be filled in.");
            }
        }, ct);
        if (!allowed) throw new AgentStopException("There is no approved login for this site in your vault.");
    }

    /// <summary>Fills what it can and returns the required fields that the user must complete.</summary>
    private async Task<List<string>> FillAsync(PageView view, CancellationToken ct)
    {
        progress.Report(AgentStatus.Running, $"Filling in \"{view.Title}\".");
        if (ReloadAnswers is not null) _answers = await ReloadAnswers(ct);
        var title = view.Title;
        _unsaved.Remove(title);
        var missing = new List<string>();
        void Add(PageField field, string name, FieldStatus status)
        {
            if (status == FieldStatus.NeedsYou) missing.Add(name);
            if (status == FieldStatus.Filled) _byAgent.Add($"{title}|{field.Key}");
            // A tick by the agent is always an agreement or a statement, so it counts as one.
            var sensitive = AnswerFinder.IsSensitive(field.Label) || field.Kind == "checkbox" && field.Section is null && status == FieldStatus.Filled;
            var isLastPage = view.NextRef is null;
            if (sensitive && (status is FieldStatus.Filled or FieldStatus.AlreadyFilled || isLastPage && status == FieldStatus.NeedsYou))
            {
                _sensitive = true;
                if (status != FieldStatus.Filled) _unsaved.Add(title);
            }
            var canSave = field.Section is null && field.Kind != "file" && field.Label.Length is > 0 and <= MaxQuestion;
            progress.Report(new FieldResult(title, name, status, canSave ? field.Kind : "", canSave ? field.Options : null));
        }

        // The resume goes first, because some sites read it and fill in other fields by themselves.
        var before = view.Fields.Where(f => f.Filled).Select(f => f.Key).ToHashSet();
        var resumes = new List<PageField>();
        var hasResume = await ShowsResumeAsync();
        foreach (var field in view.Fields.Where(f => f.Kind == "file" && !f.Filled && !(hasResume && IsResume(f))))
            if (await TryFillAsync(field, ct)) resumes.Add(field);
        if (resumes.Count > 0)
        {
            await Task.Delay(500, ct);
            await WaitAsync(v => !v.Busy, TimeSpan.FromSeconds(20), ct);
            var until = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < until && !await ShowsResumeAsync() && !(await ReadAsync(ct)).Fields.Any(f => f.Filled && f.Key == resumes[0].Key))
                await Task.Delay(300, ct);
            view = await ReadAsync(ct);
        }

        view = await FillHistoryAsync(view, ct);

        // A second pass checks that the page kept every value. What the site guessed from the resume is replaced.
        var tried = new Dictionary<string, bool>();
        for (var pass = 0; pass < 2; pass++)
        {
            foreach (var field in view.Fields.Where(f => f.Kind != "file" && f.Section is null && !before.Contains(f.Key) && (pass == 0 || !f.Filled)))
                if (tried.GetValueOrDefault(field.Key, true)) tried[field.Key] = await TryFillAsync(field, ct);
            view = await ReadAsync(ct);
        }

        foreach (var field in resumes)
        {
            // Some pages replace the file box with the file name after an upload.
            var box = view.Fields.Find(f => f.Key == field.Key);
            var done = box?.Filled == true || await ShowsResumeAsync();
            Add(field, done ? $"{field.Label}: {profile.ResumeName}" : field.Label, done ? FieldStatus.Filled : FieldStatus.NeedsYou);
        }
        foreach (var field in view.Fields.Where(f => resumes.All(r => r.Key != f.Key)))
            Add(field, field.Section is not null ? $"{(field.Section == "work" ? "Work experience" : "Education")} {field.Panel + 1}: {field.Label}"
                : field.Label.Length > 0 ? field.Label : "Field without a name",
                field.Kind == "file" && hasResume && IsResume(field) ? FieldStatus.AlreadyFilled
                : field.Filled ? tried.GetValueOrDefault(field.Key) || _byAgent.Contains($"{title}|{field.Key}") ? FieldStatus.Filled : FieldStatus.AlreadyFilled
                : field.Required ? FieldStatus.NeedsYou : FieldStatus.LeftEmpty);
        return missing;
    }

    /// <summary>
    /// Adds the saved jobs and degrees. When the site already filled them in from the resume, only empty fields of a job or
    /// degree that is clearly the same are completed.
    /// </summary>
    private async Task<PageView> FillHistoryAsync(PageView view, CancellationToken ct)
    {
        var (work, education) = (profile.Work, profile.Education);
        foreach (var (kind, count) in new[] { ("work", work.Count), ("education", education.Count) })
        {
            if (count == 0 || view.Sections.Find(s => s.Kind == kind) is not { } section) continue;
            bool Empty(int panel) => !view.Fields.Any(f => f.Section == kind && f.Panel == panel && f.Filled && f.Kind != "checkbox");
            if (Enumerable.Range(0, section.Panels).All(Empty) && _addedHistory.Add($"{view.Title}|{kind}"))
            {
                while (section.Panels < count && section.AddRef is { } add)
                {
                    var before = section.Panels;
                    await At(add).ClickAsync();
                    if (!await WaitAsync(v => v.Sections.Any(s => s.Kind == kind && s.Panels > before), PageTimeout, ct)) break;
                    view = await SettledAsync(ct);
                    section = view.Sections.Find(s => s.Kind == kind)!;
                }
            }

            var used = new HashSet<int>();
            for (var panel = 0; panel < section.Panels; panel++)
            {
                string? Of(int entry, string label) => kind == "work" ? HistoryAnswers.Find(work[entry], label) : HistoryAnswers.Find(education[entry], label);
                var texts = await PanelTextsAsync(view, kind, panel);
                var entry = Empty(panel) ? Enumerable.Range(0, count).Where(e => !used.Contains(e)).DefaultIfEmpty(-1).First()
                    : Enumerable.Range(0, count).Where(e => !used.Contains(e) && Same(kind == "work" ? [work[e].Company, work[e].Title] : [education[e].School], texts)).DefaultIfEmpty(-1).First();
                if (entry < 0) continue;
                used.Add(entry);

                // The tick for the current job goes first, because it takes the end date away. A second round catches late fields.
                for (var round = 0; round < 3; round++)
                {
                    foreach (var field in view.Fields.Where(f => f.Section == kind && f.Panel == panel && !f.Filled && (f.Kind == "checkbox") == (round == 0)))
                    {
                        if (Of(entry, field.Label) is not { } answer) continue;
                        if (field.Kind == "checkbox" ? await CheckAsync(field.Ref) : await FillWithAsync(field, answer, ct)) _byAgent.Add($"{view.Title}|{field.Key}");
                    }
                    view = await ReadAsync(ct);
                }
            }
        }
        return view;

        static bool Same(string[] names, List<string> texts) => names.All(n => texts.Contains(AnswerFinder.Simplify(n)));
    }

    private async Task<List<string>> PanelTextsAsync(PageView view, string kind, int panel)
    {
        var texts = new List<string>();
        foreach (var field in view.Fields.Where(f => f.Section == kind && f.Panel == panel && f.Filled && f.Kind == "text"))
            texts.Add(AnswerFinder.Simplify(await At(field.Ref).InputValueAsync()));
        return texts;
    }

    /// <summary>
    /// Waits until the user has sent the application, for as long as the page stays open. It only looks at the page, unless the
    /// user clicks Continue to have new answers filled in.
    /// </summary>
    public async Task WaitForSentAsync(CancellationToken ct = default)
    {
        var told = false;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (PressedSubmit && !told && DateTime.UtcNow - _pressedAt > ConfirmTimeout)
            {
                told = true;
                progress.Report(AgentStatus.NeedsYou, "The agent pressed Submit, but the site did not confirm it. Please check the page in Chrome. The agent keeps watching for the confirmation.");
            }
            if (!PressedSubmit && progress.TakeContinue()) await FillAgainAsync(ct);
            try
            {
                if (IsApprovedSite(page.Url) && (SentAddress().IsMatch(new Uri(page.Url).AbsolutePath) || await page.EvaluateAsync<bool>(SentScript))) return;
            }
            catch (PlaywrightException) when (!page.IsClosed) { /* The page is changing. */ }
            await Task.Delay(500, ct);
        }
    }

    private async Task FillAgainAsync(CancellationToken ct)
    {
        progress.Report(AgentStatus.Running, "Filling in the page again.");
        try
        {
            if (Assisted) await UseShownPageAsync();
            await StepsAsync(ct);
        }
        catch (Exception ex) when (ex is AgentStopException or TimeoutException)
        {
            progress.Report(AgentStatus.ReadyForReview, $"{(ex is AgentStopException ? ex.Message : "The page did not respond as expected.")} Please finish the form in Chrome.");
        }
    }

    // A thank-you text counts only when the form is gone, because a job text can also say "thank you".
    private const string SentScript =
        """
        () => {
          const shown = (e) => e.getBoundingClientRect().height > 0
          if (document.querySelector('form input:not([data-automation-id="beecatcher"])')) return false
          if ([...document.querySelectorAll('button,input[type=submit]')].some((b) => shown(b) && /^\s*submit/i.test(b.innerText || b.value))) return false
          return /thank(s| you) for (applying|your (application|interest)|taking)|application (has been |was )?(successfully )?(submitted|received)/i.test(document.body.innerText)
        }
        """;

    private async Task<bool> ShowsResumeAsync() => profile.ResumeName is { Length: > 0 } name && await page.GetByText(name).CountAsync() > 0;
    private static bool IsResume(PageField field) => Resume().IsMatch($"{field.Label} {field.Id} {field.Key}");

    private async Task<bool> TryFillAsync(PageField field, CancellationToken ct)
    {
        if (field.Kind == "checkbox") return await TickAsync(field);
        if (field.Kind == "file")
        {
            if (profile.ResumeFile is null || !IsResume(field)) return false;
            var type = profile.ResumeName!.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
                ? "application/pdf" : "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
            await At(field.Ref).SetInputFilesAsync(new FilePayload { Name = profile.ResumeName, MimeType = type, Buffer = profile.ResumeFile });
            return true;
        }

        var answer = AnswerFinder.Find(field.Label, field.Id, profile, _answers);
        return answer is not null && await FillWithAsync(field, answer, ct);
    }

    /// <summary>A tick usually means agreeing to something, so it needs an answer that the user saved for exactly this text.</summary>
    private async Task<bool> TickAsync(PageField field)
    {
        if (AnswerFinder.Saved(field.Label, _answers) is not { } answer) return false;
        if (field.Options.Count < 2) return AnswerFinder.IsYes(answer) && await CheckAsync(field.Ref);

        // Several choices: all the choices named in the answer must exist.
        int Find(string text) => field.Options.FindIndex(o => AnswerFinder.Simplify(o) == AnswerFinder.Simplify(text));
        var chosen = Find(answer) >= 0 ? [Find(answer)] : JobMatcher.Split(answer).Select(Find).ToList();
        if (chosen.Count == 0 || chosen.Contains(-1)) return false;
        foreach (var choice in chosen) if (!await CheckAsync(field.OptionRefs![choice])) return false;
        return true;
    }

    private async Task<bool> CheckAsync(string reference)
    {
        try
        {
            await At(reference).CheckAsync();
            return true;
        }
        catch (TimeoutException) { return false; }
    }

    private async Task<bool> FillWithAsync(PageField field, string answer, CancellationToken ct)
    {
        if (field.Kind == "date")
        {
            await At(field.Ref).ClickAsync();
            await At(field.Ref).PressSequentiallyAsync(answer, new() { Delay = 30 });
            return true;
        }
        if (field.Kind == "text")
        {
            await At(field.Ref).FillAsync(answer);
            return true;
        }
        if (field.Kind is "combo" or "place" or "menu" or "search") return await PickFromListAsync(field, answer, ct);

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
        if (field.Kind != "menu") await input.PressSequentiallyAsync(isPlace ? answer.Split(',')[0].Trim() : answer, new() { Delay = 20 });
        if (field.Kind == "search") await input.PressAsync("Enter");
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
        if (field.Kind != "menu") await input.FillAsync("");
        await page.Keyboard.PressAsync("Escape");
        return false;
    }

    private async Task NextAsync(PageView view, CancellationToken ct)
    {
        // The page is read again, because the numbers of its controls change when a site replaces the upload box.
        var now = await ReadAsync(ct);
        if (Moved(view, now)) return;
        if (now.NextRef is null) throw new AgentStopException("The Next button is gone, so the agent stopped.");
        // Some sites reuse one button for Next and Submit, so its text is checked again just before the click.
        var button = At(now.NextRef);
        if (!NextText().IsMatch(await button.InnerTextAsync())) throw new AgentStopException("The Next button changed, so it was not clicked.");
        await button.ClickAsync();
        if (!await WaitAsync(v => Moved(view, v), PageTimeout, ct))
            await WaitForUserAsync("The site needs something more on this page. Please complete it, then click Next.", v => Moved(view, v), ct);
    }

    /// <returns>True when the user clicked Continue in the app, false when the page itself moved on.</returns>
    private async Task<bool> WaitForUserAsync(string message, Func<PageView, bool> done, CancellationToken ct)
    {
        // A click from before this question does not answer it.
        progress.TakeContinue();
        progress.Report(AgentStatus.NeedsYou, message);
        var clicked = false;
        if (!await WaitAsync(v => done(v) || (clicked = progress.TakeContinue()), UserTimeout, ct)) throw new AgentTimeoutException();
        progress.Report(AgentStatus.Running, "Thank you. Continuing.");
        return clicked;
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

    /// <summary>Reads the page once it has stopped changing, because the buttons can appear before the questions.</summary>
    private async Task<PageView> SettledAsync(CancellationToken ct)
    {
        var until = DateTime.UtcNow + PageTimeout;
        var before = await ReadAsync(ct);
        while (true)
        {
            await Task.Delay(400, ct);
            var now = await ReadAsync(ct);
            if (!now.Busy && now.Title == before.Title && now.Fields.Count == before.Fields.Count || DateTime.UtcNow >= until) return now;
            before = now;
        }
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
                if (Assisted && view.Title.Length == 0) view = view with { Title = view.PageTitle };
                if (!IsApprovedSite(view.Address)) throw new AgentStopException("The page moved to another site, so the agent stopped.");
                var loaded = (view.Known || Assisted && view.Fields.Count > 0) && (view.SecurityCheck || view.Title.Length > 0);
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
    [GeneratedRegex(@"\b(terms|privacy|agree|acknowledge|consent|policy)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Terms();
    [GeneratedRegex(@"marketing|newsletter|promotion|offers|job alerts?|talent (community|network)|receive|text messages?|sms", RegexOptions.IgnoreCase)]
    private static partial Regex Offers();
    [GeneratedRegex(@"already (exists?|in use|registered|have an account|been used)|account exists", RegexOptions.IgnoreCase)]
    private static partial Regex AlreadyExists();
    [GeneratedRegex(@"^\s*submit\b", RegexOptions.IgnoreCase)]
    private static partial Regex SubmitText();
    [GeneratedRegex(@"/(thanks|confirmation|jobTasks/completed(/application)?)/?$", RegexOptions.IgnoreCase)]
    private static partial Regex SentAddress();
    [GeneratedRegex(@"^\s*(current )?location\b", RegexOptions.IgnoreCase)]
    private static partial Regex PlaceLabel();
    [GeneratedRegex(@"\b(resume|résumé|cv)\b|file-upload", RegexOptions.IgnoreCase)]
    private static partial Regex Resume();
    [GeneratedRegex(@"^\s*(next|continue|save and continue)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex NextText();

    private record PageView(
        string Title, string PageTitle, string Address, List<PageField> Fields, List<PageSection> Sections, bool SecurityCheck, bool BotCheck, string Error, int PasswordCount, string? UserNameRef,
        List<string> PasswordRefs, string? SignInRef, string? CreateRef, string? CreateLinkRef, string? SignInLinkRef, string? LoginTarget,
        string? NextRef, bool HasSubmit, string? SubmitRef, bool Busy)
    {
        public bool Known => SecurityCheck || PasswordCount > 0 || NextRef is not null || HasSubmit;
    }
    private record PageField(
        string Ref, string Kind, string Id, string Key, string Label, bool Required, bool Filled, List<string> Options, List<string>? OptionRefs,
        string? Section, int Panel);
    /// <param name="Kind">"work" or "education".</param>
    private record PageSection(string Kind, int Panels, string? AddRef);
}
