using System.Text.Json;
using VelcoTranslate.Core.Models;

namespace VelcoTranslate.Core.Caching;

/// <summary>
/// Persistent disk storage for GameProfile instances.
/// Profiles are stored as individual JSON files under %APPDATA%/VelcoTranslate/Profiles/.
/// All operations are thread-safe and never throw on corrupt files.
/// </summary>
public class ProfileStorageService
{
    private readonly string _profilesDir;
    private readonly object _lock = new();

    public ProfileStorageService(string? customDir = null)
    {
        if (!string.IsNullOrWhiteSpace(customDir))
        {
            _profilesDir = customDir;
        }
        else
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            _profilesDir = Path.Combine(appData, "VelcoTranslate", "Profiles");
        }

        if (!Directory.Exists(_profilesDir))
        {
            Directory.CreateDirectory(_profilesDir);
        }
    }

    private static string ProfileFilePath(string dir, string profileId) =>
        Path.Combine(dir, $"{profileId}.json");

    public async Task<bool> SaveAsync(GameProfile profile, CancellationToken ct = default)
    {
        if (profile == null) return false;
        if (string.IsNullOrWhiteSpace(profile.Id)) return false;

        lock (_lock)
        {
            try
            {
                string filePath = ProfileFilePath(_profilesDir, profile.Id);
                string tmpPath = filePath + ".tmp";

                string json = JsonSerializer.Serialize(profile, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(tmpPath, json);
                File.Move(tmpPath, filePath, overwrite: true);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    public async Task<GameProfile?> LoadAsync(string profileId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(profileId)) return null;

        lock (_lock)
        {
            try
            {
                string filePath = ProfileFilePath(_profilesDir, profileId);
                if (!File.Exists(filePath)) return null;

                string json = File.ReadAllText(filePath);
                var profile = JsonSerializer.Deserialize<GameProfile>(json);
                if (profile == null) return null;
                if (string.IsNullOrWhiteSpace(profile.Id)) profile.Id = profileId;
                return profile;
            }
            catch
            {
                // Corrupt file — never throw, return null
                return null;
            }
        }
    }

    public async Task<bool> DeleteAsync(string profileId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(profileId)) return false;

        lock (_lock)
        {
            try
            {
                string filePath = ProfileFilePath(_profilesDir, profileId);
                if (!File.Exists(filePath)) return false;

                File.Delete(filePath);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    public async Task<List<GameProfile>> GetAllProfilesAsync(CancellationToken ct = default)
    {
        lock (_lock)
        {
            try
            {
                var result = new List<GameProfile>();
                if (!Directory.Exists(_profilesDir)) return result;

                foreach (string file in Directory.GetFiles(_profilesDir, "*.json"))
                {
                    try
                    {
                        string json = File.ReadAllText(file);
                        var profile = JsonSerializer.Deserialize<GameProfile>(json);
                        if (profile != null)
                        {
                            if (string.IsNullOrWhiteSpace(profile.Id))
                            {
                                string fileName = Path.GetFileNameWithoutExtension(file);
                                profile.Id = fileName;
                            }
                            result.Add(profile);
                        }
                    }
                    catch
                    {
                        // Skip corrupt profile files, never throw
                    }
                }

                return result;
            }
            catch
            {
                return new List<GameProfile>();
            }
        }
    }
}
