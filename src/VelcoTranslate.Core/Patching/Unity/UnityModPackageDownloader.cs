using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;

namespace VelcoTranslate.Core.Patching.Unity;

public sealed record ResolvedModPackage(
    string Name,
    string Version,
    string DownloadUrl,
    string FileName);

public sealed class UnityModPackageDownloader
{
    private const string BepInExLatestUrl = "https://api.github.com/repos/BepInEx/BepInEx/releases/latest";
    private const string BepInExReleasesUrl = "https://api.github.com/repos/BepInEx/BepInEx/releases?per_page=50";
    private const string XUnityLatestUrl = "https://api.github.com/repos/bbepis/XUnity.AutoTranslator/releases/latest";

    private const string UserAgentValue = "VelcoTranslate-Patcher";
    private const string GitHubAcceptValue = "application/vnd.github+json";

    private static readonly HttpClient SharedHttpClient = new()
    {
        Timeout = TimeSpan.FromMinutes(3)
    };

    private readonly HttpClient _httpClient;
    private readonly string _cacheDirectory;

    public static string DefaultCacheDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "VelcoTranslate",
        "UnityPackages");

    public UnityModPackageDownloader(HttpClient? httpClient = null, string? cacheDirectory = null)
    {
        _httpClient = httpClient ?? SharedHttpClient;
        _cacheDirectory = string.IsNullOrWhiteSpace(cacheDirectory)
            ? DefaultCacheDirectory
            : cacheDirectory;
    }

    public async Task<ResolvedModPackage> ResolveBepInExAsync(
        UnityScriptingBackend backend,
        UnityArchitecture arch,
        CancellationToken ct = default)
    {
        if (backend is not (UnityScriptingBackend.Mono or UnityScriptingBackend.Il2Cpp))
            throw new ArgumentOutOfRangeException(nameof(backend), backend, "Unity scripting backend must be Mono or Il2Cpp.");

        if (arch is not (UnityArchitecture.X64 or UnityArchitecture.X86))
            throw new ArgumentOutOfRangeException(nameof(arch), arch, "Unity architecture must be X64 or X86.");

        if (backend == UnityScriptingBackend.Mono)
        {
            using var doc = await GetJsonDocumentAsync(BepInExLatestUrl, ct).ConfigureAwait(false);
            string primaryPrefix = arch == UnityArchitecture.X64 ? "BepInEx_win_x64_" : "BepInEx_win_x86_";
            string fallbackPrefix = arch == UnityArchitecture.X64 ? "BepInEx_x64_" : "BepInEx_x86_";

            var resolved = TryMatchReleaseAsset(
                doc.RootElement,
                "BepInEx",
                name => name.StartsWith(primaryPrefix, StringComparison.OrdinalIgnoreCase)
                     && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                ?? TryMatchReleaseAsset(
                    doc.RootElement,
                    "BepInEx",
                    name => name.StartsWith(fallbackPrefix, StringComparison.OrdinalIgnoreCase)
                         && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));

            return resolved ?? throw new InvalidOperationException(
                $"No matching BepInEx Mono ({arch}) release asset found in latest GitHub release.");
        }
        else
        {
            using var doc = await GetJsonDocumentAsync(BepInExReleasesUrl, ct).ConfigureAwait(false);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("Unexpected GitHub releases response format for BepInEx IL2CPP.");

            string prefix = arch == UnityArchitecture.X64
                ? "BepInEx-Unity.IL2CPP-win-x64-"
                : "BepInEx-Unity.IL2CPP-win-x86-";

            foreach (var release in doc.RootElement.EnumerateArray())
            {
                if (release.TryGetProperty("draft", out var draftProp) && draftProp.ValueKind == JsonValueKind.True)
                    continue;

                var resolved = TryMatchReleaseAsset(
                    release,
                    "BepInEx",
                    name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                         && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));

                if (resolved != null)
                    return resolved;
            }

            throw new InvalidOperationException(
                $"No matching BepInEx IL2CPP ({arch}) release asset found in recent GitHub releases.");
        }
    }

    public async Task<ResolvedModPackage> ResolveXUnityAsync(
        UnityScriptingBackend backend,
        CancellationToken ct = default)
    {
        if (backend is not (UnityScriptingBackend.Mono or UnityScriptingBackend.Il2Cpp))
            throw new ArgumentOutOfRangeException(nameof(backend), backend, "Unity scripting backend must be Mono or Il2Cpp.");

        using var doc = await GetJsonDocumentAsync(XUnityLatestUrl, ct).ConfigureAwait(false);

        Func<string, bool> matcher = backend == UnityScriptingBackend.Mono
            ? name => name.StartsWith("XUnity.AutoTranslator-BepInEx-", StringComparison.OrdinalIgnoreCase)
                   && !name.Contains("IL2CPP", StringComparison.OrdinalIgnoreCase)
                   && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
            : name => name.StartsWith("XUnity.AutoTranslator-BepInEx-IL2CPP-", StringComparison.OrdinalIgnoreCase)
                   && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

        return TryMatchReleaseAsset(doc.RootElement, "XUnity.AutoTranslator", matcher)
            ?? throw new InvalidOperationException(
                $"No matching XUnity.AutoTranslator ({backend}) release asset found in latest GitHub release.");
    }

    public async Task<string> EnsureDownloadedAsync(
        ResolvedModPackage package,
        IProgress<string>? status = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        ValidateFileName(package.FileName);

        if (string.IsNullOrWhiteSpace(package.DownloadUrl)
            || !Uri.TryCreate(package.DownloadUrl, UriKind.Absolute, out Uri? downloadUri)
            || !string.Equals(downloadUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Package download URL must be a valid HTTPS URL.", nameof(package));
        }

        Directory.CreateDirectory(_cacheDirectory);

        string fullCacheRoot = Path.GetFullPath(_cacheDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string targetPath = Path.Combine(_cacheDirectory, package.FileName);
        string fullTargetPath = Path.GetFullPath(targetPath);

        if (!fullTargetPath.StartsWith(fullCacheRoot, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Package file name resolves outside the cache directory.", nameof(package));

        if (File.Exists(targetPath) && IsValidZip(targetPath))
        {
            status?.Report($"Using cached {package.Name} ({package.Version})...");
            return targetPath;
        }

        status?.Report($"Downloading {package.Name} ({package.Version})...");
        string tmpPath = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";

        try
        {
            using var request = CreateRequest(package.DownloadUrl);
            using var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            await using (var fs = new FileStream(
                tmpPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                useAsync: true))
            {
                await using var contentStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await contentStream.CopyToAsync(fs, ct).ConfigureAwait(false);
                await fs.FlushAsync(ct).ConfigureAwait(false);
            }

            using (var _ = ZipFile.OpenRead(tmpPath))
            {
                // Opening succeeds only if the archive's central directory is valid.
            }

            File.Move(tmpPath, targetPath, overwrite: true);
            status?.Report($"Downloaded {package.Name} ({package.Version}).");
            return targetPath;
        }
        finally
        {
            try
            {
                if (File.Exists(tmpPath))
                    File.Delete(tmpPath);
            }
            catch
            {
                // Best-effort temp file cleanup.
            }
        }
    }

    private async Task<JsonDocument> GetJsonDocumentAsync(string url, CancellationToken ct)
    {
        using var request = CreateRequest(url);
        using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
    }

    private static HttpRequestMessage CreateRequest(string url)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd(UserAgentValue);
        request.Headers.Accept.ParseAdd(GitHubAcceptValue);
        return request;
    }

    private static ResolvedModPackage? TryMatchReleaseAsset(
        JsonElement release,
        string packageName,
        Func<string, bool> assetMatcher)
    {
        if (release.ValueKind != JsonValueKind.Object)
            return null;

        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            return null;

        string version = release.TryGetProperty("tag_name", out var tagProp) && tagProp.ValueKind == JsonValueKind.String
            ? tagProp.GetString() ?? "unknown"
            : "unknown";

        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object)
                continue;

            string? fileName = asset.TryGetProperty("name", out var nameProp) && nameProp.ValueKind == JsonValueKind.String
                ? nameProp.GetString()
                : null;
            string? downloadUrl = asset.TryGetProperty("browser_download_url", out var urlProp) && urlProp.ValueKind == JsonValueKind.String
                ? urlProp.GetString()
                : null;

            if (string.IsNullOrWhiteSpace(fileName) || string.IsNullOrWhiteSpace(downloadUrl))
                continue;

            if (assetMatcher(fileName))
                return new ResolvedModPackage(packageName, version, downloadUrl, fileName);
        }

        return null;
    }

    private static void ValidateFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            throw new ArgumentException("Package file name cannot be empty.", nameof(fileName));

        if (fileName is "." or ".."
            || fileName.Contains("..", StringComparison.Ordinal)
            || fileName.Contains('/')
            || fileName.Contains('\\')
            || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal))
        {
            throw new ArgumentException($"Invalid or unsafe package file name: '{fileName}'.", nameof(fileName));
        }
    }

    private static bool IsValidZip(string path)
    {
        try
        {
            using var archive = ZipFile.OpenRead(path);
            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }
}
