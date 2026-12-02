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

                // Diskteki kopya asla düz-metin API anahtarı içermesin — profiller
                // paylaşılabilir ve anahtarsız kalmalıdır (anahtarlar tek merkezde şifreli saklanır).
                var profileForDisk = new GameProfile
                {
                    Id = profile.Id,
                    GameName = profile.GameName,
                    TargetWindowTitle = profile.TargetWindowTitle,
                    TargetProcessName = profile.TargetProcessName,
                    TrackWindowPosition = profile.TrackWindowPosition,
                    SelectedMonitorIndex = profile.SelectedMonitorIndex,
                    HotkeyModifiers = profile.HotkeyModifiers,
                    HotkeyVk = profile.HotkeyVk,
                    ActivePreset = profile.ActivePreset,
                    RoiTopPercent = profile.RoiTopPercent,
                    RoiBottomPercent = profile.RoiBottomPercent,
                    RoiLeftPercent = profile.RoiLeftPercent,
                    RoiRightPercent = profile.RoiRightPercent,
                    Region = profile.Region,
                    OverlayX = profile.OverlayX,
                    OverlayY = profile.OverlayY,
                    OverlayWidth = profile.OverlayWidth,
                    OverlayHeight = profile.OverlayHeight,
                    LuminanceThreshold = profile.LuminanceThreshold,
                    DetectYellowSubtitles = profile.DetectYellowSubtitles,
                    StabilityDebounceMs = profile.StabilityDebounceMs,
                    VisionMode = profile.VisionMode,
                    VisionQuietDebounceMs = profile.VisionQuietDebounceMs,
                    VisionCooldownMs = profile.VisionCooldownMs,
                    PreprocessPreset = profile.PreprocessPreset,
                    AutoSyncWithGameSubtitles = profile.AutoSyncWithGameSubtitles,
                    MinDisplayTimeBaseMs = profile.MinDisplayTimeBaseMs,
                    MinDisplayTimePerWordMs = profile.MinDisplayTimePerWordMs,
                    SourceLanguage = profile.SourceLanguage,
                    TargetLanguage = profile.TargetLanguage,
                    PreferredProvider = profile.PreferredProvider,
                    OcrEngine = profile.OcrEngine,
                    HardwareDevice = profile.HardwareDevice,
                    GeminiModel = profile.GeminiModel,
                    DeepLApiKey = string.Empty,
                    OpenAiBaseUrl = profile.OpenAiBaseUrl,
                    OpenAiModel = profile.OpenAiModel,
                    OpenAiApiKey = string.Empty,
                    LocalSidecarUrl = profile.LocalSidecarUrl,
                    MaskModeEnabled = profile.MaskModeEnabled,
                    PlacementMode = profile.PlacementMode,
                    StylePreset = profile.StylePreset,
                    AutoMatchGameFontSize = profile.AutoMatchGameFontSize,
                    MaskMicroFitEnabled = profile.MaskMicroFitEnabled,
                    AdaptiveMaskColorEnabled = profile.AdaptiveMaskColorEnabled,
                    SmoothTransitionsEnabled = profile.SmoothTransitionsEnabled,
                    ShowCacheIndicator = profile.ShowCacheIndicator,
                    FixedBottomOffsetPercent = profile.FixedBottomOffsetPercent,
                    OverlayVisible = profile.OverlayVisible,
                    ShowInScreenCapture = profile.ShowInScreenCapture,
                    FontFamilyName = profile.FontFamilyName,
                    FontSize = profile.FontSize,
                    FontWeightName = profile.FontWeightName,
                    IsBold = profile.IsBold,
                    ColorizeSpeakerName = profile.ColorizeSpeakerName,
                    SpeakerNameColor = profile.SpeakerNameColor,
                    ShowBorderFrame = profile.ShowBorderFrame,
                    BarWidthPercent = profile.BarWidthPercent,
                    BarPaddingPx = profile.BarPaddingPx,
                    TextColor = profile.TextColor,
                    TextStrokeColor = profile.TextStrokeColor,
                    TextStrokeThickness = profile.TextStrokeThickness,
                    TextShadowEnabled = profile.TextShadowEnabled,
                    BackgroundColor = profile.BackgroundColor,
                    OverlayOpacity = profile.OverlayOpacity,
                    OverlayCornerRadius = profile.OverlayCornerRadius,
                    TtsEnabled = profile.TtsEnabled,
                    TtsVolume = profile.TtsVolume,
                    GlossaryTerms = new Dictionary<string, string>(profile.GlossaryTerms, StringComparer.OrdinalIgnoreCase),
                    GeminiApiKey = string.Empty
                };

                string json = JsonSerializer.Serialize(profileForDisk, new JsonSerializerOptions { WriteIndented = true });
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
