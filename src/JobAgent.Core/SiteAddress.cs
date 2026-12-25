namespace JobAgent.Core;

public static class SiteAddress
{
    /// <summary>
    /// Reduces a page address to its exact origin. Secrets are looked up by this value, so a
    /// look-alike address never matches. Only HTTPS is allowed, except on this computer for testing.
    /// </summary>
    public static bool TryGetSite(string? url, out string site)
    {
        site = "";
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri)) return false;
        var secure = uri.Scheme == Uri.UriSchemeHttps;
        var localTest = uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback;
        if (!secure && !localTest) return false;
        if (uri.UserInfo.Length > 0 || uri.IdnHost.Length == 0) return false;

        var port = uri.IsDefaultPort ? "" : $":{uri.Port}";
        site = $"{uri.Scheme}://{uri.IdnHost.ToLowerInvariant()}{port}";
        return true;
    }

    /// <summary>Identifies a job so that tracking links to the same job count as one.</summary>
    public static bool TryGetJobKey(string? url, out string key)
    {
        key = "";
        if (!TryGetSite(url, out var site)) return false;
        var uri = new Uri(url!.Trim());
        var query = uri.Query.TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !IsTracking(p))
            .Order(StringComparer.Ordinal)
            .ToArray();
        key = site + uri.AbsolutePath.TrimEnd('/') + (query.Length > 0 ? "?" + string.Join('&', query) : "");
        return true;
    }

    private static bool IsTracking(string pair)
    {
        var name = pair.Split('=')[0].ToLowerInvariant();
        return name.StartsWith("utm_") || name is "source" or "src" or "ref" or "gh_src" or "lever-source";
    }
}
