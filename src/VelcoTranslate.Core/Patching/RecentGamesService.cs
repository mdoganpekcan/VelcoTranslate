using System.Text.Json;

namespace VelcoTranslate.Core.Patching;

public sealed record RecentGameEntry(
    string Name,
    string DirectoryPath,
    string EngineTag,
    DateTime LastUsedUtc);

/// <summary>
/// Persists up to 8 recently analyzed games under %APPDATA%\VelcoTranslate\recent_games.json
/// so the sidebar can display one-click quick access with engine badges.
/// </summary>
public sealed class RecentGamesService
{
    public const int MaxEntries = 8;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _filePath;
    private readonly object _lock = new();

    public RecentGamesService(string? customFilePath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(customFilePath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "VelcoTranslate",
                "recent_games.json")
            : Path.GetFullPath(customFilePath);
    }

    public IReadOnlyList<RecentGameEntry> Load()
    {
        lock (_lock)
        {
            if (!File.Exists(_filePath))
            {
                return Array.Empty<RecentGameEntry>();
            }

            try
            {
                string json = File.ReadAllText(_filePath);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return Array.Empty<RecentGameEntry>();
                }

                List<RecentGameEntry>? items = JsonSerializer.Deserialize<List<RecentGameEntry>>(json, JsonOptions);
                if (items is null || items.Count == 0)
                {
                    return Array.Empty<RecentGameEntry>();
                }

                return items
                    .Where(i => !string.IsNullOrWhiteSpace(i.DirectoryPath))
                    .OrderByDescending(i => i.LastUsedUtc)
                    .Take(MaxEntries)
                    .ToList();
            }
            catch
            {
                return Array.Empty<RecentGameEntry>();
            }
        }
    }

    public IReadOnlyList<RecentGameEntry> Record(string directoryPath, string? engineName, bool isUnityGame)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return Load();
        }

        string fullPath = Path.GetFullPath(directoryPath.Trim())
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string name = Path.GetFileName(fullPath);
        if (string.IsNullOrWhiteSpace(name))
        {
            name = fullPath;
        }

        string tag = DeriveEngineTag(engineName, isUnityGame);

        lock (_lock)
        {
            var existing = Load()
                .Where(e => !string.Equals(
                    e.DirectoryPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    fullPath,
                    StringComparison.OrdinalIgnoreCase))
                .ToList();

            existing.Insert(0, new RecentGameEntry(name, fullPath, tag, DateTime.UtcNow));
            if (existing.Count > MaxEntries)
            {
                existing = existing.Take(MaxEntries).ToList();
            }

            try
            {
                string? dir = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string json = JsonSerializer.Serialize(existing, JsonOptions);
                string tmp = _filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, _filePath, overwrite: true);
            }
            catch
            {
                // Best-effort persistence; never crash UI on disk write errors.
            }

            return existing;
        }
    }

    public static string DeriveEngineTag(string? engineName, bool isUnityGame)
    {
        if (isUnityGame || (!string.IsNullOrWhiteSpace(engineName) && engineName.Contains("Unity", StringComparison.OrdinalIgnoreCase)))
        {
            return "Unity";
        }

        if (string.IsNullOrWhiteSpace(engineName))
        {
            return "Oyun";
        }

        if (engineName.Contains("Frozenbyte", StringComparison.OrdinalIgnoreCase))
        {
            return "FBZ";
        }

        if (engineName.Contains("Unreal Engine 3", StringComparison.OrdinalIgnoreCase))
        {
            return "UE3";
        }

        if (engineName.Contains("Unreal", StringComparison.OrdinalIgnoreCase))
        {
            return "UE4/5";
        }

        if (engineName.Contains("CryEngine", StringComparison.OrdinalIgnoreCase))
        {
            return "Cry";
        }

        return "TXT";
    }
}
