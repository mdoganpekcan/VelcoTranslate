using System;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace VelcoTranslate.Core.Diagnostics;

public sealed record UpdateCheckResult(
    bool IsUpdateAvailable,
    string CurrentVersion,
    string LatestVersion,
    string ReleaseUrl,
    string ReleaseNotes,
    string? ErrorMessage = null);

/// <summary>
/// Non-blocking GitHub Releases update checker (mdoganpekcan/VelcoTranslate).
/// Fails silently/gracefully when offline or rate-limited and never blocks startup.
/// </summary>
public sealed class UpdateCheckService
{
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/mdoganpekcan/VelcoTranslate/releases/latest";

    private static readonly HttpClient DefaultHttpClient = new() { Timeout = TimeSpan.FromSeconds(5) };
    private readonly HttpClient _httpClient;
    private readonly string _currentVersion;

    public UpdateCheckService(HttpClient? httpClient = null, string? currentVersion = null)
    {
        _httpClient = httpClient ?? DefaultHttpClient;
        _currentVersion = !string.IsNullOrWhiteSpace(currentVersion)
            ? currentVersion.Trim()
            : Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "1.0.0";
    }

    public static bool IsNewerVersion(string? latestTag, string? currentVersion)
    {
        if (!TryParseSemver(latestTag, out var latest) || !TryParseSemver(currentVersion, out var current))
            return false;

        return latest > current;
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
            request.Headers.UserAgent.ParseAdd("VelcoTranslate-Updater/1.0");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");

            using var response = await _httpClient.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(
                    false,
                    _currentVersion,
                    _currentVersion,
                    string.Empty,
                    string.Empty,
                    $"HTTP {(int)response.StatusCode}");
            }

            string json = await response.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string tag = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() ?? string.Empty : string.Empty;
            string htmlUrl = root.TryGetProperty("html_url", out var urlProp) ? urlProp.GetString() ?? string.Empty : string.Empty;
            string body = root.TryGetProperty("body", out var bodyProp) ? bodyProp.GetString() ?? string.Empty : string.Empty;

            bool newer = IsNewerVersion(tag, _currentVersion);
            return new UpdateCheckResult(newer, _currentVersion, tag, htmlUrl, body);
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(false, _currentVersion, _currentVersion, string.Empty, string.Empty, ex.Message);
        }
    }

    private static bool TryParseSemver(string? raw, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string cleaned = raw.Trim();
        if (cleaned.StartsWith('v') || cleaned.StartsWith('V'))
            cleaned = cleaned[1..];

        int dashIdx = cleaned.IndexOf('-');
        if (dashIdx >= 0)
            cleaned = cleaned[..dashIdx];

        int plusIdx = cleaned.IndexOf('+');
        if (plusIdx >= 0)
            cleaned = cleaned[..plusIdx];

        if (!Version.TryParse(cleaned, out var parsed) || parsed == null)
            return false;

        int major = Math.Max(0, parsed.Major);
        int minor = Math.Max(0, parsed.Minor);
        int build = Math.Max(0, parsed.Build);
        version = new Version(major, minor, build);
        return true;
    }
}
