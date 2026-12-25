using JobAgent.Core;
using Microsoft.EntityFrameworkCore;

namespace JobAgent.Infrastructure;

/// <summary>A problem the user can fix. The message is safe to show.</summary>
public class UserInputException(string message) : Exception(message);

public class VaultService(JobAgentDb db, ISecretStore secrets, TimeProvider clock)
{
    /// <summary>Saves an approved company. With no password given, a new random one is created.</summary>
    public async Task<CompanyAccount> AddAsync(
        string? companyName, string? siteUrl, string? loginEmail, string? password, bool approved, CancellationToken ct = default)
    {
        if (!approved) throw new UserInputException("Please approve this company, including its terms and privacy notice.");
        if (string.IsNullOrWhiteSpace(companyName) || companyName.Trim().Length > 200)
            throw new UserInputException("Enter a company name of up to 200 characters.");
        if (!SiteAddress.TryGetSite(siteUrl, out var site) || site.Length > 300)
            throw new UserInputException("Enter the full career site address, starting with https://");
        if (string.IsNullOrWhiteSpace(loginEmail) || !loginEmail.Contains('@') || loginEmail.Trim().Length > 254)
            throw new UserInputException("Enter a valid login email.");
        if (password?.Length > 256) throw new UserInputException("The password is too long.");
        if (await db.Accounts.AnyAsync(a => a.Site == site, ct))
            throw new UserInputException("This site is already in your vault.");

        var account = new CompanyAccount
        {
            CompanyName = companyName.Trim(),
            Site = site,
            LoginEmail = loginEmail.Trim(),
            ApprovedAt = clock.GetUtcNow(),
        };
        var generated = string.IsNullOrEmpty(password);
        account.Registered = !generated;
        db.Accounts.Add(account);
        Log("Account saved", site, generated ? "New random password created" : "Existing password saved");

        // The unique index decides first, so a clash can never overwrite an existing password.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        secrets.Save(site, new LoginSecret(account.LoginEmail, generated ? PasswordGenerator.Create() : password!));
        await transaction.CommitAsync(ct);
        return account;
    }

    /// <summary>
    /// Gives the login to <paramref name="use"/> only when the page is exactly the approved site.
    /// Every request is logged, including refused ones. Never pass the secret to an AI model.
    /// </summary>
    public async Task<bool> UseSecretAsync(string pageUrl, Func<LoginSecret, Task> use, CancellationToken ct = default)
    {
        var valid = SiteAddress.TryGetSite(pageUrl, out var site);
        var account = valid ? await db.Accounts.SingleOrDefaultAsync(a => a.Site == site, ct) : null;
        var secret = account is null ? null : secrets.Find(site);
        if (account is null || secret is null)
        {
            Log("Password refused", valid ? site[..Math.Min(site.Length, 300)] : null, "No approved login for this exact address");
            await db.SaveChangesAsync(ct);
            return false;
        }

        account.LastUsedAt = clock.GetUtcNow();
        Log("Password used", site, null);
        await db.SaveChangesAsync(ct);
        await use(secret);
        return true;
    }

    /// <summary>What is known about the account of a page's exact site, without the password.</summary>
    public async Task<CompanyAccount?> FindAsync(string pageUrl, CancellationToken ct = default) =>
        SiteAddress.TryGetSite(pageUrl, out var site) ? await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Site == site, ct) : null;

    /// <summary>Remembers that the account now exists on the site, so it is never created twice.</summary>
    public async Task MarkRegisteredAsync(string site, CancellationToken ct = default)
    {
        var account = await db.Accounts.SingleAsync(a => a.Site == site, ct);
        if (account.Registered) return;
        account.Registered = true;
        Log("Account created on site", site, null);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Replaces the password, for example when the user already had an account on the site.</summary>
    public async Task<bool> ChangePasswordAsync(int id, string? password, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(password) || password.Length > 256) throw new UserInputException("Enter a password of up to 256 characters.");
        var account = await db.Accounts.FindAsync([id], ct);
        if (account is null) return false;
        secrets.Save(account.Site, new LoginSecret(account.LoginEmail, password));
        account.Registered = true;
        Log("Password replaced", account.Site, null);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> DeleteAsync(int id, CancellationToken ct = default)
    {
        var account = await db.Accounts.FindAsync([id], ct);
        if (account is null) return false;
        secrets.Delete(account.Site);
        db.Accounts.Remove(account);
        Log("Account deleted", account.Site, null);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task DeleteAllAsync(CancellationToken ct = default)
    {
        secrets.DeleteAll();
        db.Accounts.RemoveRange(await db.Accounts.ToListAsync(ct));
        Log("All accounts deleted", null, null);
        await db.SaveChangesAsync(ct);
    }

    private void Log(string action, string? site, string? detail) =>
        db.Activity.Add(new ActivityEntry { At = clock.GetUtcNow(), Action = action, Site = site, Detail = detail });
}
