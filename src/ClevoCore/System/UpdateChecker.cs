using System.Net.Http;
using System.Text.Json;

namespace ClevoCore.Windows;

public readonly record struct UpdateCheckResult(
    bool Succeeded,
    bool UpdateAvailable,
    string LatestTag,
    string ReleaseUrl,
    string? ErrorMessage = null);

/// <summary>
/// Manual, on-demand GitHub Releases update checker (zero background network calls).
/// </summary>
public static class UpdateChecker
{
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/hilalglitchly/Project-CCCAA7P/releases/latest";
    public const string RepoReleasesPrefix = "https://github.com/hilalglitchly/Project-CCCAA7P/";

    public static async Task<UpdateCheckResult> CheckLatestAsync(Version currentVersion, CancellationToken ct = default)
    {
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
            using var req = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
            req.Headers.UserAgent.ParseAdd($"ProjectCCCAA7P/{currentVersion.ToString(3)}");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");

            using HttpResponseMessage resp = await client.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(false, false, "", "", $"HTTP {(int)resp.StatusCode}");
            }

            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseLatestRelease(json, currentVersion);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new UpdateCheckResult(false, false, "", "", "Offline");
        }
    }

    public static UpdateCheckResult ParseLatestRelease(string json, Version currentVersion)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            string tag = root.TryGetProperty("tag_name", out JsonElement tagEl) ? (tagEl.GetString() ?? "").Trim() : "";
            string url = root.TryGetProperty("html_url", out JsonElement urlEl) ? (urlEl.GetString() ?? "").Trim() : "";

            if (!TryParseTagVersion(tag, out Version? latest))
            {
                return new UpdateCheckResult(false, false, tag, "", "Invalid tag");
            }

            // Trust boundary: only allow opening official repository URLs.
            string safeUrl = url.StartsWith(RepoReleasesPrefix, StringComparison.OrdinalIgnoreCase)
                ? url
                : RepoReleasesPrefix + "releases";

            Version cur = new(currentVersion.Major, currentVersion.Minor, Math.Max(0, currentVersion.Build));
            return new UpdateCheckResult(true, latest > cur, tag, safeUrl);
        }
        catch (JsonException)
        {
            return new UpdateCheckResult(false, false, "", "", "Parse error");
        }
    }

    public static bool TryParseTagVersion(string? tag, out Version? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(tag)) return false;
        string s = tag.Trim().TrimStart('v', 'V');
        int dash = s.IndexOf('-');
        if (dash > 0) s = s[..dash];
        if (!Version.TryParse(s, out Version? parsed)) return false;
        version = new Version(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build));
        return true;
    }
}
