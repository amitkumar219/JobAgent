using System.Net;
using System.Text;
using JobAgent.Core;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using MimeKit;

namespace JobAgent.Infrastructure;

public record AlertInput(bool Enabled, int Hour, string? SmtpHost, int SmtpPort, string? SmtpUser, string? SendTo, string? Password);
public record AlertView(bool Enabled, int Hour, string SmtpHost, int SmtpPort, string SmtpUser, string SendTo, bool HasPassword, DateOnly? LastSentOn);

/// <summary>Emails new matches once a day. The email password is kept in Windows Credential Manager.</summary>
public class AlertService(JobAgentDb db, ISecretStore secrets, TimeProvider clock)
{
    // Not a web address, so the agent can never ask the vault for this password on a page.
    private const string SecretName = "email-alerts";
    private const int MaxJobs = 20;

    public async Task<AlertView> GetAsync(CancellationToken ct = default)
    {
        var a = await db.Alerts.AsNoTracking().SingleAsync(ct);
        return new(a.Enabled, a.Hour, a.SmtpHost, a.SmtpPort, a.SmtpUser, a.SendTo, FindPassword(a) is not null, a.LastSentOn);
    }

    public async Task<AlertView> SaveAsync(AlertInput input, CancellationToken ct = default)
    {
        var host = input.SmtpHost?.Trim() ?? "";
        var user = input.SmtpUser?.Trim() ?? "";
        var to = input.SendTo?.Trim() ?? "";
        if (input.Hour is < 0 or > 23) throw new UserInputException("Choose an hour from 0 to 23.");
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown || host.Length > 200) throw new UserInputException("Enter a valid email server.");
        if (input.SmtpPort is < 1 or > 65535) throw new UserInputException("Enter a valid port.");
        if (!IsEmail(user) || !IsEmail(to)) throw new UserInputException("Enter valid email addresses.");
        if (input.Password?.Length > 256) throw new UserInputException("The password is too long.");

        var alerts = await db.Alerts.SingleAsync(ct);
        // A saved password belongs to one server and user. If either changes, it must be typed again.
        var changed = alerts.SmtpHost != host || alerts.SmtpUser != user;
        var hasNew = !string.IsNullOrEmpty(input.Password);
        if (input.Enabled && !hasNew && (changed || FindPassword(alerts) is null))
            throw new UserInputException("Enter the email app password.");

        (alerts.Enabled, alerts.Hour, alerts.SmtpHost, alerts.SmtpPort, alerts.SmtpUser, alerts.SendTo) =
            (input.Enabled, input.Hour, host, input.SmtpPort, user, to);
        if (hasNew) secrets.Save(SecretName, new LoginSecret(user, input.Password!));
        else if (changed) secrets.Delete(SecretName);
        await db.SaveChangesAsync(ct);
        return await GetAsync(ct);
    }

    public async Task SendTestAsync(CancellationToken ct = default) =>
        await SendAsync(await db.Alerts.SingleAsync(ct), "Job Agent test", "Your job alerts are working.", "<p>Your job alerts are working.</p>", ct);

    /// <summary>Sends today's email if there are new matches, and returns how many it covers.</summary>
    public async Task<int> SendDailyAsync(CancellationToken ct = default)
    {
        var alerts = await db.Alerts.SingleAsync(ct);
        var min = await db.Search.Select(s => s.MinScore).SingleAsync(ct);
        var jobs = await db.Jobs.Include(j => j.Source)
            .Where(j => j.AlertedAt == null && j.ClosedAt == null && j.Source!.Enabled && j.Status == JobStatus.New && j.Score >= min)
            .OrderByDescending(j => j.Score).ThenByDescending(j => j.PostedAt).ToListAsync(ct);

        if (jobs.Count > 0)
        {
            var (text, html) = Compose(jobs);
            await SendAsync(alerts, $"{jobs.Count} new job match{(jobs.Count == 1 ? "" : "es")}", text, html, ct);
            foreach (var job in jobs) job.AlertedAt = clock.GetUtcNow();
            db.Activity.Add(new ActivityEntry { At = clock.GetUtcNow(), Action = "Job alert sent", Detail = $"{jobs.Count} new matches" });
        }
        alerts.LastSentOn = DateOnly.FromDateTime(clock.GetLocalNow().Date);
        await db.SaveChangesAsync(ct);
        return jobs.Count;
    }

    private static (string Text, string Html) Compose(List<Job> jobs)
    {
        var text = new StringBuilder();
        var html = new StringBuilder("<h2>New job matches</h2>");
        foreach (var j in jobs.Take(MaxJobs))
        {
            text.AppendLine($"{j.Score}% - {j.Title}, {j.Source!.Name}").AppendLine(j.Location).AppendLine(j.Reasons).AppendLine(j.Url).AppendLine();
            html.Append($"<p><a href=\"{E(j.Url)}\"><b>{E(j.Title)}</b></a> - {j.Score}%<br>{E(j.Source.Name)}, {E(j.Location)}<br><small>{E(j.Reasons)}</small></p>");
        }
        if (jobs.Count > MaxJobs)
        {
            var more = $"{jobs.Count - MaxJobs} more are in the Job Agent app.";
            text.AppendLine(more);
            html.Append($"<p>{more}</p>");
        }
        return (text.ToString(), html.ToString());
        static string E(string value) => WebUtility.HtmlEncode(value);
    }

    private async Task SendAsync(AlertSettings alerts, string subject, string text, string html, CancellationToken ct)
    {
        var secret = FindPassword(alerts) ?? throw new UserInputException("Save your email settings and app password first.");
        using var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Job Agent", alerts.SmtpUser));
        message.To.Add(MailboxAddress.Parse(alerts.SendTo));
        message.Subject = subject;
        message.Body = new BodyBuilder { TextBody = text, HtmlBody = html }.ToMessageBody();
        try
        {
            using var smtp = new SmtpClient { Timeout = 20000 };
            // Always encrypted, except to a test server on this computer.
            var security = alerts.SmtpHost is "localhost" or "127.0.0.1" ? SecureSocketOptions.None
                : alerts.SmtpPort == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;
            await smtp.ConnectAsync(alerts.SmtpHost, alerts.SmtpPort, security, ct);
            await smtp.AuthenticateAsync(secret.UserName, secret.Password, ct);
            await smtp.SendAsync(message, ct);
            await smtp.DisconnectAsync(true, ct);
        }
        catch (AuthenticationException)
        {
            throw new UserInputException("The email server did not accept the login. For Gmail, use an app password, not your normal password.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new UserInputException("The email could not be sent. Check the server, port and internet connection.");
        }
    }

    private LoginSecret? FindPassword(AlertSettings alerts) =>
        secrets.Find(SecretName) is { } secret && secret.UserName == alerts.SmtpUser ? secret : null;

    private static bool IsEmail(string text) =>
        text.Length <= 200 && MailboxAddress.TryParse(text, out var address) && address.Address == text && text.Contains('@');
}
