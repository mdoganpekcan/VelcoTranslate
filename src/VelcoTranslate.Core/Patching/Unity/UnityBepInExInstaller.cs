using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using VelcoTranslate.Core.Patching.Handlers;

namespace VelcoTranslate.Core.Patching.Unity;

public sealed record UnityInstallManifest(
    DateTime InstalledUtc,
    string Backend,
    string Architecture,
    string BepInExVersion,
    string XUnityVersion,
    List<string> InstalledFiles);

public sealed record UnityInstallResult(
    bool Success,
    string Message,
    bool BlockedByAntiCheat,
    int ExtractedFileCount);

public sealed record UnityUninstallResult(
    bool Success,
    string Message,
    int RemovedFileCount);

public sealed class UnityBepInExInstaller
{
    private const string AutoTranslatorConfigRelativePath = "BepInEx/config/AutoTranslatorConfig.ini";

    private static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static readonly (string Key, string Value)[] ServiceIniEntries =
    [
        ("Endpoint", "GoogleTranslateV2")
    ];

    private static readonly (string Key, string Value)[] TextFrameworkIniEntries =
    [
        ("EnableUGUI", "True"),
        ("EnableNGUI", "True"),
        ("EnableTextMeshPro", "True"),
        ("EnableTextMesh", "True")
    ];

    private readonly UnityModPackageDownloader _downloader;
    private readonly AntiCheatScanner _antiCheatScanner;
    private readonly UnityGameInspector _gameInspector;

    public UnityBepInExInstaller(
        UnityModPackageDownloader? downloader = null,
        AntiCheatScanner? antiCheatScanner = null,
        UnityGameInspector? gameInspector = null)
    {
        _downloader = downloader ?? new UnityModPackageDownloader();
        _antiCheatScanner = antiCheatScanner ?? new AntiCheatScanner();
        _gameInspector = gameInspector ?? new UnityGameInspector();
    }

    public async Task<UnityInstallResult> InstallAsync(
        string gameDirectory,
        string targetLang = "tr",
        string sourceLang = "en",
        IProgress<string>? status = null,
        CancellationToken ct = default,
        bool enableTurkishFallbackFont = true,
        string fallbackOsFontName = "Segoe UI")
    {
        ct.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
        {
            return new UnityInstallResult(
                Success: false,
                Message: "Game directory does not exist.",
                BlockedByAntiCheat: false,
                ExtractedFileCount: 0);
        }

        if (!TryNormalizeLanguageCode(targetLang, out string normalizedTargetLang))
        {
            return new UnityInstallResult(
                Success: false,
                Message: $"Invalid target language code: '{targetLang}'.",
                BlockedByAntiCheat: false,
                ExtractedFileCount: 0);
        }

        if (!TryNormalizeLanguageCode(sourceLang, out string normalizedSourceLang))
        {
            return new UnityInstallResult(
                Success: false,
                Message: $"Invalid source language code: '{sourceLang}'.",
                BlockedByAntiCheat: false,
                ExtractedFileCount: 0);
        }

        string fullGameDir = Path.GetFullPath(gameDirectory);

        // 1. Fail-closed anti-cheat scan before any HTTP calls or disk writes.
        status?.Report("Scanning for anti-cheat software...");
        AntiCheatScanResult antiCheat = _antiCheatScanner.Scan(fullGameDir);
        if (antiCheat.IsDetected)
        {
            return new UnityInstallResult(
                Success: false,
                Message: $"Anti-cheat detected ({antiCheat.MatchedSignature}); installation blocked for safety.",
                BlockedByAntiCheat: true,
                ExtractedFileCount: 0);
        }

        // 2. Inspect Unity game structure before any HTTP calls or disk writes.
        status?.Report("Inspecting Unity game directory...");
        UnityGameInfo info = _gameInspector.Inspect(fullGameDir);
        if (!info.IsUnityGame ||
            info.Backend == UnityScriptingBackend.Unknown ||
            info.Architecture == UnityArchitecture.Unknown)
        {
            return new UnityInstallResult(
                Success: false,
                Message: "Selected directory is not a supported Unity game (unknown backend or architecture).",
                BlockedByAntiCheat: false,
                ExtractedFileCount: 0);
        }

        ct.ThrowIfCancellationRequested();

        var newlyInstalledFiles = new List<string>();
        var newlyInstalledSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var archivesToExtract = new List<string>(2);
            string bepInExVersion;

            if (!info.IsBepInExInstalled)
            {
                status?.Report($"Resolving BepInEx ({info.Backend} {info.Architecture})...");
                ResolvedModPackage bepInExPkg = await _downloader
                    .ResolveBepInExAsync(info.Backend, info.Architecture, ct)
                    .ConfigureAwait(false);
                string bepInExZipPath = await _downloader
                    .EnsureDownloadedAsync(bepInExPkg, status, ct)
                    .ConfigureAwait(false);

                archivesToExtract.Add(bepInExZipPath);
                bepInExVersion = bepInExPkg.Version;
            }
            else
            {
                status?.Report("Existing BepInEx installation detected; skipping BepInEx download.");
                bepInExVersion = "Pre-existing";
            }

            status?.Report($"Resolving XUnity.AutoTranslator ({info.Backend})...");
            ResolvedModPackage xUnityPkg = await _downloader
                .ResolveXUnityAsync(info.Backend, ct)
                .ConfigureAwait(false);
            string xUnityZipPath = await _downloader
                .EnsureDownloadedAsync(xUnityPkg, status, ct)
                .ConfigureAwait(false);

            archivesToExtract.Add(xUnityZipPath);
            string xUnityVersion = xUnityPkg.Version;

            ct.ThrowIfCancellationRequested();

            // 3. Validate EVERY non-directory entry in ALL archives before writing ANY file.
            status?.Report("Validating downloaded archives...");
            foreach (string zipPath in archivesToExtract)
            {
                ValidateArchiveEntries(fullGameDir, zipPath);
            }

            // 4. Extract validated archives without overwriting pre-existing user files.
            int extractedFileCount = 0;

            status?.Report("Extracting packages to game directory...");
            foreach (string zipPath in archivesToExtract)
            {
                ct.ThrowIfCancellationRequested();
                extractedFileCount += ExtractArchiveSafely(
                    fullGameDir,
                    zipPath,
                    newlyInstalledFiles,
                    newlyInstalledSet,
                    ct);
            }

            // 5. Configure AutoTranslatorConfig.ini and create translation stub file.
            status?.Report("Configuring XUnity.AutoTranslator...");
            ConfigureAutoTranslator(
                fullGameDir,
                normalizedTargetLang,
                normalizedSourceLang,
                enableTurkishFallbackFont,
                fallbackOsFontName,
                newlyInstalledFiles,
                newlyInstalledSet);

            // 6. Write .velco_unity_manifest.json atomically, preserving previously tracked files.
            status?.Report("Writing installation manifest...");
            WriteManifestAtomically(
                fullGameDir,
                info,
                bepInExVersion,
                xUnityVersion,
                newlyInstalledFiles);

            status?.Report("Installation complete.");
            return new UnityInstallResult(
                Success: true,
                Message: $"Installed successfully ({extractedFileCount} file(s) extracted).",
                BlockedByAntiCheat: false,
                ExtractedFileCount: extractedFileCount);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            RollbackInstalledFiles(fullGameDir, newlyInstalledFiles);
            throw;
        }
        catch (Exception ex) when (ex is InvalidOperationException
            or InvalidDataException
            or IOException
            or UnauthorizedAccessException
            or HttpRequestException
            or ArgumentException
            or JsonException
            or OperationCanceledException)
        {
            RollbackInstalledFiles(fullGameDir, newlyInstalledFiles);
            return new UnityInstallResult(
                Success: false,
                Message: $"Installation failed: {ex.Message}",
                BlockedByAntiCheat: false,
                ExtractedFileCount: 0);
        }
    }

    public UnityUninstallResult Uninstall(string gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
        {
            return new UnityUninstallResult(false, "Game directory does not exist.", 0);
        }

        string fullGameDir = Path.GetFullPath(gameDirectory);
        string manifestPath = PatchFileSystem.ResolveSafePath(fullGameDir, UnityGameInspector.InstallManifestFileName);

        if (!File.Exists(manifestPath))
        {
            return new UnityUninstallResult(false, "VelcoTranslate Unity install manifest was not found.", 0);
        }

        UnityInstallManifest? manifest;
        try
        {
            string json = File.ReadAllText(manifestPath);
            manifest = JsonSerializer.Deserialize<UnityInstallManifest>(json, ManifestJsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new UnityUninstallResult(false, $"Failed to read install manifest: {ex.Message}", 0);
        }

        if (manifest is null || manifest.InstalledFiles is null)
        {
            return new UnityUninstallResult(false, "Install manifest is invalid.", 0);
        }

        int removedFileCount = 0;
        var candidateDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (string relPath in manifest.InstalledFiles)
            {
                if (string.IsNullOrWhiteSpace(relPath))
                {
                    continue;
                }

                string resolvedPath;
                try
                {
                    resolvedPath = PatchFileSystem.ResolveSafePath(fullGameDir, relPath);
                }
                catch (InvalidOperationException)
                {
                    // Skip unsafe manifest entries that resolve outside the game directory.
                    continue;
                }

                if (string.Equals(resolvedPath, manifestPath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (File.Exists(resolvedPath))
                {
                    File.Delete(resolvedPath);
                    removedFileCount++;

                    string? parentDir = Path.GetDirectoryName(resolvedPath);
                    if (!string.IsNullOrEmpty(parentDir))
                    {
                        candidateDirs.Add(parentDir);
                    }
                }
            }

            PruneEmptyDirectories(fullGameDir, candidateDirs);

            if (File.Exists(manifestPath))
            {
                File.Delete(manifestPath);
            }

            return new UnityUninstallResult(
                Success: true,
                Message: $"Uninstalled successfully ({removedFileCount} file(s) removed).",
                RemovedFileCount: removedFileCount);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new UnityUninstallResult(
                Success: false,
                Message: $"Uninstall failed: {ex.Message}",
                RemovedFileCount: removedFileCount);
        }
    }

    private static bool TryNormalizeLanguageCode(string? lang, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(lang))
        {
            return false;
        }

        string trimmed = lang.Trim();
        if (trimmed.Length > 32)
        {
            return false;
        }

        foreach (char c in trimmed)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_')
            {
                return false;
            }
        }

        normalized = trimmed;
        return true;
    }

    private static bool IsDirectoryEntry(ZipArchiveEntry entry) =>
        string.IsNullOrEmpty(entry.Name) ||
        entry.FullName.EndsWith('/') ||
        entry.FullName.EndsWith('\\');

    private static void ValidateArchiveEntries(string fullGameDir, string zipPath)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            // Block drive letters and NTFS Alternate Data Streams (e.g. "winhttp.dll:evil").
            if (entry.FullName.Contains(':'))
            {
                throw new InvalidOperationException($"Archive entry '{entry.FullName}' contains an invalid ':' character.");
            }

            // Block rooted or leading-separator paths.
            if (Path.IsPathRooted(entry.FullName) ||
                entry.FullName.StartsWith('/') ||
                entry.FullName.StartsWith('\\'))
            {
                throw new InvalidOperationException($"Archive entry '{entry.FullName}' uses a rooted path.");
            }

            // Block Unix symlink entries (S_IFLNK = 0xA000 in upper 16 bits of ExternalAttributes).
            if (((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
            {
                throw new InvalidOperationException($"Archive entry '{entry.FullName}' is a symbolic link.");
            }

            if (IsDirectoryEntry(entry))
            {
                continue;
            }

            string destPath = PatchFileSystem.ResolveSafePath(fullGameDir, entry.FullName);
            EnsureNoReparsePointInParentPath(fullGameDir, destPath);
        }
    }

    private static int ExtractArchiveSafely(
        string fullGameDir,
        string zipPath,
        List<string> newlyInstalledFiles,
        HashSet<string> newlyInstalledSet,
        CancellationToken ct)
    {
        int extracted = 0;
        using var archive = ZipFile.OpenRead(zipPath);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();

            if (IsDirectoryEntry(entry))
            {
                continue;
            }

            string destPath = PatchFileSystem.ResolveSafePath(fullGameDir, entry.FullName);
            if (File.Exists(destPath))
            {
                // Preserve pre-existing user files and do not track them in InstalledFiles.
                continue;
            }

            EnsureNoReparsePointInParentPath(fullGameDir, destPath);

            string? parentDir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            string relPath = PatchFileSystem.NormalizeRelativePath(Path.GetRelativePath(fullGameDir, destPath));
            if (newlyInstalledSet.Add(relPath))
            {
                newlyInstalledFiles.Add(relPath);
            }

            entry.ExtractToFile(destPath, overwrite: false);
            extracted++;
        }

        return extracted;
    }

    private static void EnsureNoReparsePointInParentPath(string fullGameDir, string destPath)
    {
        string normalizedRoot = fullGameDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string rootPrefix = normalizedRoot + Path.DirectorySeparatorChar;

        string? current = Path.GetDirectoryName(destPath)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        while (!string.IsNullOrEmpty(current) &&
               !string.Equals(current, normalizedRoot, StringComparison.OrdinalIgnoreCase) &&
               current.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            if (Directory.Exists(current))
            {
                FileAttributes attrs = File.GetAttributes(current);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidOperationException($"Refusing to extract through reparse point directory: '{current}'.");
                }
            }

            current = Path.GetDirectoryName(current)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }

    private static void ConfigureAutoTranslator(
        string fullGameDir,
        string targetLang,
        string sourceLang,
        bool enableTurkishFallbackFont,
        string fallbackOsFontName,
        List<string> newlyInstalledFiles,
        HashSet<string> newlyInstalledSet)
    {
        string iniPath = PatchFileSystem.ResolveSafePath(fullGameDir, AutoTranslatorConfigRelativePath);
        string translationRelPath = $"BepInEx/Translation/{targetLang}/Text/_AutoGeneratedTranslations.txt";
        string translationPath = PatchFileSystem.ResolveSafePath(fullGameDir, translationRelPath);

        EnsureNoReparsePointInParentPath(fullGameDir, iniPath);
        EnsureNoReparsePointInParentPath(fullGameDir, translationPath);

        bool iniExistedBefore = File.Exists(iniPath);
        if (!iniExistedBefore)
        {
            string relIniPath = PatchFileSystem.NormalizeRelativePath(Path.GetRelativePath(fullGameDir, iniPath));
            if (newlyInstalledSet.Add(relIniPath))
            {
                newlyInstalledFiles.Add(relIniPath);
            }
        }

        string? configDir = Path.GetDirectoryName(iniPath);
        if (!string.IsNullOrEmpty(configDir))
        {
            Directory.CreateDirectory(configDir);
        }

        // Delegate [General] Language / FromLanguage setup to UnityAutoTranslatorHandler.
        UnityAutoTranslatorHandler.ConfigureAutoTranslatorIni(fullGameDir, targetLang, sourceLang);

        // Ensure [Service], [TextFrameworks], and optional [Behaviour] sections are configured while preserving other keys/sections.
        DetectedFileText detected = EncodingHelper.ReadWithEncoding(iniPath);
        List<string> lines = PatchFileSystem.SplitLines(detected.Content).ToList();

        UpsertIniSection(lines, "Service", ServiceIniEntries);
        UpsertIniSection(lines, "TextFrameworks", TextFrameworkIniEntries);

        if (enableTurkishFallbackFont &&
            targetLang.Equals("tr", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(fallbackOsFontName))
        {
            var behaviourEntries = new List<(string Key, string Value)>(3)
            {
                ("OverrideFont", fallbackOsFontName.Trim()),
                ("ForceUIResizing", "True")
            };

            string? relativeBundlePath = FindTextMeshProFallbackFontRelativePath(fullGameDir);
            if (!string.IsNullOrEmpty(relativeBundlePath))
            {
                behaviourEntries.Add(("FallbackFontTextMeshPro", relativeBundlePath));
            }

            UpsertIniSection(lines, "Behaviour", behaviourEntries);
        }

        string updatedContent = string.Join(detected.NewLine, lines);
        byte[] encoded = EncodingHelper.EncodeBytes(updatedContent, detected.Encoding);
        PatchFileSystem.WriteBytesAtomically(iniPath, encoded);

        if (!File.Exists(translationPath))
        {
            string canonicalRel = PatchFileSystem.NormalizeRelativePath(Path.GetRelativePath(fullGameDir, translationPath));
            if (newlyInstalledSet.Add(canonicalRel))
            {
                newlyInstalledFiles.Add(canonicalRel);
            }

            PatchFileSystem.WriteBytesAtomically(translationPath, Array.Empty<byte>());
        }
    }

    private static string? FindTextMeshProFallbackFontRelativePath(string fullGameDir)
    {
        string fontsDir = Path.Combine(fullGameDir, "BepInEx", "Fonts");
        if (!Directory.Exists(fontsDir))
        {
            return null;
        }

        foreach (string bundlePath in Directory.EnumerateFiles(fontsDir).OrderBy(static p => p, StringComparer.Ordinal))
        {
            string ext = Path.GetExtension(bundlePath);
            if (ext.Equals(".txt", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".md", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return PatchFileSystem.NormalizeRelativePath(Path.GetRelativePath(fullGameDir, bundlePath));
        }

        return null;
    }

    private static void UpsertIniSection(
        List<string> lines,
        string sectionName,
        IReadOnlyList<(string Key, string Value)> entries)
    {
        string sectionHeader = $"[{sectionName}]";
        int sectionStartIndex = -1;
        int sectionEndIndex = lines.Count;
        bool insideSection = false;
        var updatedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < lines.Count; i++)
        {
            string trimmed = lines[i].Trim();
            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                if (insideSection)
                {
                    sectionEndIndex = i;
                    insideSection = false;
                    break;
                }

                if (sectionStartIndex < 0 && trimmed.Equals(sectionHeader, StringComparison.OrdinalIgnoreCase))
                {
                    sectionStartIndex = i;
                    insideSection = true;
                }

                continue;
            }

            if (!insideSection || trimmed.Length == 0 || trimmed.StartsWith(';') || trimmed.StartsWith('#'))
            {
                continue;
            }

            int eq = lines[i].IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            string key = lines[i][..eq].Trim();
            foreach (var entry in entries)
            {
                if (key.Equals(entry.Key, StringComparison.OrdinalIgnoreCase))
                {
                    lines[i] = $"{entry.Key}={entry.Value}";
                    updatedKeys.Add(entry.Key);
                    break;
                }
            }
        }

        if (sectionStartIndex < 0)
        {
            if (lines.Count > 0 && !string.IsNullOrWhiteSpace(lines[^1]))
            {
                lines.Add(string.Empty);
            }

            lines.Add(sectionHeader);
            foreach (var entry in entries)
            {
                lines.Add($"{entry.Key}={entry.Value}");
            }
        }
        else
        {
            int insertIndex = sectionEndIndex;
            while (insertIndex > sectionStartIndex + 1 && string.IsNullOrWhiteSpace(lines[insertIndex - 1]))
            {
                insertIndex--;
            }

            foreach (var entry in entries)
            {
                if (!updatedKeys.Contains(entry.Key))
                {
                    lines.Insert(insertIndex++, $"{entry.Key}={entry.Value}");
                }
            }
        }
    }

    private static void WriteManifestAtomically(
        string fullGameDir,
        UnityGameInfo info,
        string bepInExVersion,
        string xUnityVersion,
        List<string> newlyInstalledFiles)
    {
        string manifestPath = PatchFileSystem.ResolveSafePath(fullGameDir, UnityGameInspector.InstallManifestFileName);

        var mergedFiles = new List<string>();
        var mergedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string effectiveBepInExVersion = bepInExVersion;

        if (File.Exists(manifestPath))
        {
            try
            {
                string existingJson = File.ReadAllText(manifestPath, Encoding.UTF8);
                UnityInstallManifest? existing = JsonSerializer.Deserialize<UnityInstallManifest>(existingJson, ManifestJsonOptions);
                if (existing is not null)
                {
                    if (string.Equals(effectiveBepInExVersion, "Pre-existing", StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(existing.BepInExVersion) &&
                        !string.Equals(existing.BepInExVersion, "Pre-existing", StringComparison.OrdinalIgnoreCase))
                    {
                        effectiveBepInExVersion = existing.BepInExVersion;
                    }

                    if (existing.InstalledFiles is not null)
                    {
                        foreach (string rel in existing.InstalledFiles)
                        {
                            if (string.IsNullOrWhiteSpace(rel))
                            {
                                continue;
                            }

                            string normalized = PatchFileSystem.NormalizeRelativePath(rel);
                            if (mergedSet.Add(normalized))
                            {
                                mergedFiles.Add(normalized);
                            }
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                // Ignore corrupt pre-existing manifest and write a clean one.
            }
        }

        foreach (string rel in newlyInstalledFiles)
        {
            if (mergedSet.Add(rel))
            {
                mergedFiles.Add(rel);
            }
        }

        var manifest = new UnityInstallManifest(
            InstalledUtc: DateTime.UtcNow,
            Backend: info.Backend.ToString(),
            Architecture: info.Architecture.ToString(),
            BepInExVersion: effectiveBepInExVersion,
            XUnityVersion: xUnityVersion,
            InstalledFiles: mergedFiles);

        byte[] manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, ManifestJsonOptions);
        PatchFileSystem.WriteBytesAtomically(manifestPath, manifestBytes);
    }

    private static void RollbackInstalledFiles(string fullGameDir, IReadOnlyList<string> newlyInstalledFiles)
    {
        if (newlyInstalledFiles.Count == 0)
        {
            return;
        }

        var candidateDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string relPath in newlyInstalledFiles)
        {
            if (string.IsNullOrWhiteSpace(relPath))
            {
                continue;
            }

            try
            {
                string resolvedPath = PatchFileSystem.ResolveSafePath(fullGameDir, relPath);
                if (File.Exists(resolvedPath))
                {
                    File.Delete(resolvedPath);
                }

                string? parentDir = Path.GetDirectoryName(resolvedPath);
                if (!string.IsNullOrEmpty(parentDir))
                {
                    candidateDirs.Add(parentDir);
                }
            }
            catch
            {
                // Best-effort rollback; never mask the original failure or cancellation.
            }
        }

        try
        {
            PruneEmptyDirectories(fullGameDir, candidateDirs);
        }
        catch
        {
            // Best-effort directory cleanup.
        }
    }

    private static void PruneEmptyDirectories(string fullGameDir, HashSet<string> candidateDirs)
    {
        string normalizedRoot = fullGameDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string rootPrefix = normalizedRoot + Path.DirectorySeparatorChar;

        foreach (string startDir in candidateDirs.OrderByDescending(static d => d.Length))
        {
            string? current = startDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            while (!string.IsNullOrEmpty(current) &&
                   !string.Equals(current, normalizedRoot, StringComparison.OrdinalIgnoreCase) &&
                   current.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(current))
                {
                    current = Path.GetDirectoryName(current)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    continue;
                }

                if (Directory.EnumerateFileSystemEntries(current).Any())
                {
                    break;
                }

                try
                {
                    Directory.Delete(current, recursive: false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    break;
                }

                current = Path.GetDirectoryName(current)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
        }
    }
}
