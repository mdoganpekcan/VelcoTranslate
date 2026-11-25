using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VelcoTranslate.Core.Patching;

public sealed record PatchBackupManifest(string GameDirectory, DateTime CreatedUtc, List<BackedUpFileEntry> Files);

public sealed record BackedUpFileEntry(string RelativePath, string BackupRelativePath, string OriginalSha256);

public sealed record RestoreResult(bool Success, int RestoredCount, string? ErrorMessage);

public sealed class BackupManager
{
    public const string BackupExtension = ".velcobak";
    public const string ManifestFileName = ".velcopatch_manifest.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public bool HasActiveBackup(string gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory))
        {
            return false;
        }

        return File.Exists(GetManifestPath(gameDirectory));
    }

    public PatchBackupManifest BackupFiles(string gameDirectory, IEnumerable<string> relativeFilePaths)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        ArgumentNullException.ThrowIfNull(relativeFilePaths);

        string fullGameDir = Path.GetFullPath(gameDirectory);
        string manifestPath = GetManifestPath(fullGameDir);

        PatchBackupManifest? existingManifest = null;
        if (File.Exists(manifestPath))
        {
            existingManifest = TryReadManifest(manifestPath);
            if (existingManifest?.Files is null)
            {
                throw new InvalidDataException($"Existing backup manifest is corrupted or unreadable: {manifestPath}");
            }
        }

        DateTime createdUtc = existingManifest?.CreatedUtc ?? DateTime.UtcNow;
        var entries = existingManifest is not null
            ? new List<BackedUpFileEntry>(existingManifest.Files)
            : new List<BackedUpFileEntry>();

        var existingPaths = new HashSet<string>(
            entries.Select(e => CanonicalizeRelativePath(fullGameDir, e.RelativePath)),
            StringComparer.OrdinalIgnoreCase);

        foreach (string relativePath in relativeFilePaths)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
            {
                continue;
            }

            string fullPath = PatchFileSystem.ResolveSafePath(fullGameDir, relativePath);
            if (!File.Exists(fullPath))
            {
                throw new FileNotFoundException($"File to back up was not found: {fullPath}", fullPath);
            }

            string canonicalRelativePath = PatchFileSystem.NormalizeRelativePath(Path.GetRelativePath(fullGameDir, fullPath));
            string backupFullPath = fullPath + BackupExtension;
            string backupRelativePath = canonicalRelativePath + BackupExtension;

            if (!File.Exists(backupFullPath))
            {
                File.Copy(fullPath, backupFullPath, overwrite: false);
            }

            if (existingPaths.Add(canonicalRelativePath))
            {
                string originalSha256 = ComputeSha256Hex(backupFullPath);
                entries.Add(new BackedUpFileEntry(canonicalRelativePath, backupRelativePath, originalSha256));
            }
        }

        var manifest = new PatchBackupManifest(fullGameDir, createdUtc, entries);
        WriteManifestAtomically(manifestPath, manifest);
        return manifest;
    }

    public RestoreResult RestoreAll(string gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory))
        {
            return new RestoreResult(false, 0, "Game directory path is empty.");
        }

        string fullGameDir = Path.GetFullPath(gameDirectory);
        string manifestPath = GetManifestPath(fullGameDir);

        if (!File.Exists(manifestPath))
        {
            return new RestoreResult(false, 0, "No active backup manifest found.");
        }

        PatchBackupManifest? manifest = TryReadManifest(manifestPath);
        if (manifest?.Files is null)
        {
            return new RestoreResult(false, 0, "Backup manifest is corrupted or unreadable.");
        }

        int restoredCount = 0;
        var errors = new List<string>();
        var backupsToDelete = new List<string>(manifest.Files.Count);

        // Phase 1: Copy all backups back to original paths without deleting .velcobak files.
        // If any file fails (e.g., locked), retrying RestoreAll remains completely idempotent.
        foreach (BackedUpFileEntry entry in manifest.Files)
        {
            try
            {
                string originalFullPath = PatchFileSystem.ResolveSafePath(fullGameDir, entry.RelativePath);
                string backupFullPath = PatchFileSystem.ResolveSafePath(fullGameDir, entry.BackupRelativePath);

                if (!File.Exists(backupFullPath))
                {
                    errors.Add($"Missing backup file: {entry.BackupRelativePath}");
                    continue;
                }

                string? targetDir = Path.GetDirectoryName(originalFullPath);
                if (!string.IsNullOrEmpty(targetDir))
                {
                    Directory.CreateDirectory(targetDir);
                }

                File.Copy(backupFullPath, originalFullPath, overwrite: true);
                backupsToDelete.Add(backupFullPath);
                restoredCount++;
            }
            catch (Exception ex)
            {
                errors.Add($"Failed to restore '{entry.RelativePath}': {ex.Message}");
            }
        }

        if (errors.Count > 0)
        {
            return new RestoreResult(false, restoredCount, string.Join("; ", errors));
        }

        // Phase 2: All restores succeeded; remove .velcobak files and manifest.
        foreach (string backupFullPath in backupsToDelete)
        {
            try
            {
                if (File.Exists(backupFullPath))
                {
                    File.Delete(backupFullPath);
                }
            }
            catch (Exception ex)
            {
                errors.Add($"Restored file but failed to delete backup '{backupFullPath}': {ex.Message}");
            }
        }

        if (errors.Count > 0)
        {
            return new RestoreResult(false, restoredCount, string.Join("; ", errors));
        }

        try
        {
            File.Delete(manifestPath);
        }
        catch (Exception ex)
        {
            return new RestoreResult(false, restoredCount, $"Restored files but failed to delete manifest: {ex.Message}");
        }

        return new RestoreResult(true, restoredCount, null);
    }

    private static string GetManifestPath(string gameDirectory) =>
        Path.Combine(gameDirectory, ManifestFileName);

    private static string CanonicalizeRelativePath(string fullGameDir, string relativePath)
    {
        string fullPath = PatchFileSystem.ResolveSafePath(fullGameDir, relativePath);
        return PatchFileSystem.NormalizeRelativePath(Path.GetRelativePath(fullGameDir, fullPath));
    }

    private static PatchBackupManifest? TryReadManifest(string manifestPath)
    {
        if (!File.Exists(manifestPath))
        {
            return null;
        }

        try
        {
            string json = File.ReadAllText(manifestPath);
            return JsonSerializer.Deserialize<PatchBackupManifest>(json, JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void WriteManifestAtomically(string manifestPath, PatchBackupManifest manifest)
    {
        string json = JsonSerializer.Serialize(manifest, JsonOptions);
        PatchFileSystem.WriteBytesAtomically(manifestPath, Encoding.UTF8.GetBytes(json));
    }

    private static string ComputeSha256Hex(string filePath)
    {
        using FileStream stream = File.OpenRead(filePath);
        byte[] hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash);
    }
}
