using VelcoTranslate.Core.Models;

namespace VelcoTranslate.Core.Caching;

/// <summary>
/// Starter templates available when creating a new game profile.
/// </summary>
public enum ProfileStarterTemplate
{
    CopyCurrent = 0,
    ModernGameOcr = 1,
    RetroGameVision = 2
}

/// <summary>
/// Validation outcome for a game profile name.
/// </summary>
public record ProfileValidationResult(bool IsValid, string? ErrorMessage, string NormalizedName);

/// <summary>
/// Pure domain service for creating, validating, renaming, duplicating, sanitizing,
/// importing, and process-matching <see cref="GameProfile"/> instances.
/// </summary>
public static class GameProfileManager
{
    public const int MaxProfileNameLength = 64;

    /// <summary>
    /// Normalizes a process name for storage and matching (strips .exe, maps unbound/monitor values to "All").
    /// </summary>
    public static string NormalizeProcessName(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
            return "All";

        string trimmed = processName.Trim();
        if (trimmed.Equals("All", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Monitor", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Yok", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Bağlı Değil (All)", StringComparison.OrdinalIgnoreCase))
        {
            return "All";
        }

        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^4].Trim();
        }

        return string.IsNullOrWhiteSpace(trimmed) ? "All" : trimmed;
    }

    /// <summary>
    /// Validates a profile name against empty, length, and case-insensitive uniqueness constraints.
    /// </summary>
    public static ProfileValidationResult ValidateProfileName(
        string? name,
        IEnumerable<GameProfile> existing,
        string? excludeProfileId = null)
    {
        string trimmed = (name ?? string.Empty).Trim();

        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return new ProfileValidationResult(false, "Profil adı boş olamaz.", string.Empty);
        }

        if (trimmed.Length > MaxProfileNameLength)
        {
            return new ProfileValidationResult(
                false,
                $"Profil adı en fazla {MaxProfileNameLength} karakter olabilir.",
                trimmed);
        }

        if (existing != null)
        {
            foreach (var profile in existing)
            {
                if (profile == null) continue;
                if (!string.IsNullOrWhiteSpace(excludeProfileId) &&
                    string.Equals(profile.Id, excludeProfileId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (string.Equals(profile.GameName?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return new ProfileValidationResult(false, "Bu isimde bir profil zaten mevcut.", trimmed);
                }
            }
        }

        return new ProfileValidationResult(true, null, trimmed);
    }

    /// <summary>
    /// Formats a (modifiers, vk) hotkey pair into a user-friendly label (e.g. "Alt+1", "Ctrl+F1", "Numpad1", "Yok").
    /// Modifiers bitmask: 1=Alt, 2=Ctrl, 4=Shift.
    /// </summary>
    public static string FormatHotkeyDisplay(uint modifiers, uint vk)
    {
        if (vk == 0)
            return "Yok";

        var parts = new List<string>(4);
        if ((modifiers & 2) != 0) parts.Add("Ctrl");
        if ((modifiers & 1) != 0) parts.Add("Alt");
        if ((modifiers & 4) != 0) parts.Add("Shift");

        parts.Add(FormatVirtualKeyName(vk));
        return string.Join("+", parts);
    }

    private static string FormatVirtualKeyName(uint vk)
    {
        if (vk >= 0x30 && vk <= 0x39)
            return ((char)vk).ToString();
        if (vk >= 0x41 && vk <= 0x5A)
            return ((char)vk).ToString();
        if (vk >= 0x60 && vk <= 0x69)
            return $"Numpad{vk - 0x60}";
        if (vk >= 0x70 && vk <= 0x7B)
            return $"F{vk - 0x6F}";

        return vk switch
        {
            0x6A => "Numpad*",
            0x6B => "Numpad+",
            0x6D => "Numpad-",
            0x6E => "Numpad.",
            0x6F => "Numpad/",
            0x21 => "PageUp",
            0x22 => "PageDown",
            0x23 => "End",
            0x24 => "Home",
            0x25 => "Left",
            0x26 => "Up",
            0x27 => "Right",
            0x28 => "Down",
            0x2D => "Insert",
            0x2E => "Delete",
            0xBA => ";",
            0xBB => "=",
            0xBC => ",",
            0xBD => "-",
            0xBE => ".",
            0xBF => "/",
            0xC0 => "~",
            0xDB => "[",
            0xDC => "\\",
            0xDD => "]",
            0xDE => "'",
            _ => $"Key(0x{vk:X2})"
        };
    }

    /// <summary>
    /// Validates a per-profile global hotkey against reserved system keys, forbidden keys, and collisions.
    /// </summary>
    public static ProfileValidationResult ValidateProfileHotkey(
        uint modifiers,
        uint vk,
        IEnumerable<GameProfile> existing,
        string? excludeProfileId = null)
    {
        uint normMods = modifiers & 0x7u;

        if (normMods == 0 && vk == 0)
        {
            return new ProfileValidationResult(true, null, "Yok");
        }

        if (vk == 0)
        {
            return new ProfileValidationResult(false, "Geçerli bir kısayol tuşu seçin.", "Yok");
        }

        // Reject bare modifier keys (Shift, Ctrl, Alt, Win)
        if (vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5)
        {
            return new ProfileValidationResult(false, "Tek başına değiştirici tuş (Ctrl/Alt/Shift) atanamaz.", "Yok");
        }

        // Reject Escape, Tab, Enter, Space
        if (vk is 0x1B or 0x09 or 0x0D or 0x20)
        {
            return new ProfileValidationResult(false, "Escape, Tab, Enter ve Space tuşları kısayol olarak atanamaz.", "Yok");
        }

        // Reject reserved system hotkeys (bare F8, F9, F10)
        if (normMods == 0 && vk is 0x77 or 0x78 or 0x79)
        {
            return new ProfileValidationResult(false, "F8, F9 ve F10 sistem kısayolları için ayrılmıştır (Alt/Ctrl/Shift ile birlikte kullanabilirsiniz).", FormatHotkeyDisplay(normMods, vk));
        }

        string display = FormatHotkeyDisplay(normMods, vk);

        if (existing != null)
        {
            foreach (var profile in existing)
            {
                if (profile == null || profile.HotkeyVk == 0) continue;
                if (!string.IsNullOrWhiteSpace(excludeProfileId) &&
                    string.Equals(profile.Id, excludeProfileId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if ((profile.HotkeyModifiers & 0x7u) == normMods && profile.HotkeyVk == vk)
                {
                    return new ProfileValidationResult(
                        false,
                        $"'{display}' kısayolu zaten '{profile.GameName}' profiline atanmış.",
                        display);
                }
            }
        }

        return new ProfileValidationResult(true, null, display);
    }

    /// <summary>
    /// Creates a new <see cref="GameProfile"/> using the requested starter template without copying plaintext API keys.
    /// </summary>
    public static GameProfile CreateProfile(
        string name,
        ProfileStarterTemplate template,
        GameProfile? sourceProfile,
        string? targetProcessName = null)
    {
        string trimmedName = (name ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmedName))
            throw new ArgumentException("Profile name cannot be empty.", nameof(name));
        if (trimmedName.Length > MaxProfileNameLength)
            throw new ArgumentException($"Profile name cannot exceed {MaxProfileNameLength} characters.", nameof(name));

        GameProfile profile;
        switch (template)
        {
            case ProfileStarterTemplate.CopyCurrent when sourceProfile != null:
                profile = CloneWithoutSecrets(sourceProfile);
                profile.Id = GenerateId();
                profile.GameName = trimmedName;
                profile.HotkeyModifiers = 0;
                profile.HotkeyVk = 0;
                break;

            case ProfileStarterTemplate.ModernGameOcr:
                profile = new GameProfile
                {
                    Id = GenerateId(),
                    GameName = trimmedName,
                    VisionMode = VisionExecutionMode.Off,
                    PreprocessPreset = OcrPreprocessPreset.Auto,
                    LuminanceThreshold = 185,
                    GeminiApiKey = string.Empty,
                    DeepLApiKey = string.Empty,
                    OpenAiApiKey = string.Empty
                };
                break;

            case ProfileStarterTemplate.RetroGameVision:
                profile = new GameProfile
                {
                    Id = GenerateId(),
                    GameName = trimmedName,
                    VisionMode = VisionExecutionMode.SmartHybrid,
                    PreprocessPreset = OcrPreprocessPreset.RetroWideColored,
                    LuminanceThreshold = 175,
                    GeminiApiKey = string.Empty,
                    DeepLApiKey = string.Empty,
                    OpenAiApiKey = string.Empty
                };
                break;

            default:
                profile = new GameProfile
                {
                    Id = GenerateId(),
                    GameName = trimmedName,
                    GeminiApiKey = string.Empty,
                    DeepLApiKey = string.Empty,
                    OpenAiApiKey = string.Empty
                };
                break;
        }

        profile.TargetProcessName = NormalizeProcessName(targetProcessName);
        return profile;
    }

    /// <summary>
    /// Validates and renames an existing profile in place.
    /// </summary>
    public static ProfileValidationResult RenameProfile(
        GameProfile profile,
        string newName,
        IEnumerable<GameProfile> existing)
    {
        if (profile == null) throw new ArgumentNullException(nameof(profile));

        var validation = ValidateProfileName(newName, existing, excludeProfileId: profile.Id);
        if (validation.IsValid)
        {
            profile.GameName = validation.NormalizedName;
        }

        return validation;
    }

    /// <summary>
    /// Deep-clones an existing profile with a new unique Id, validated name, and blank API keys.
    /// </summary>
    public static GameProfile DuplicateProfile(
        GameProfile source,
        string newName,
        IEnumerable<GameProfile> existing)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));

        var existingList = existing?.Where(p => p != null).ToList() ?? new List<GameProfile>();
        var validation = ValidateProfileName(newName, existingList);
        if (!validation.IsValid)
        {
            throw new ArgumentException(validation.ErrorMessage, nameof(newName));
        }

        var existingIds = new HashSet<string>(
            existingList.Select(p => p.Id ?? string.Empty),
            StringComparer.OrdinalIgnoreCase);

        var clone = CloneWithoutSecrets(source);
        clone.Id = GenerateUniqueId(existingIds);
        clone.GameName = validation.NormalizedName;
        clone.HotkeyModifiers = 0;
        clone.HotkeyVk = 0;
        return clone;
    }

    /// <summary>
    /// Returns true only when more than one profile exists (guards against deleting the last profile).
    /// </summary>
    public static bool CanDeleteProfile(IReadOnlyCollection<GameProfile>? profiles)
    {
        return profiles != null && profiles.Count > 1;
    }

    /// <summary>
    /// Returns a deep clone with all API key fields cleared so exported JSON never leaks secrets.
    /// </summary>
    public static GameProfile CreateSanitizedExportCopy(GameProfile profile)
    {
        if (profile == null) throw new ArgumentNullException(nameof(profile));
        return CloneWithoutSecrets(profile);
    }

    /// <summary>
    /// Sanitizes an imported profile: strips API keys, resolves empty/colliding Id, and disambiguates duplicate GameName.
    /// </summary>
    public static GameProfile PrepareImportedProfile(GameProfile imported, IEnumerable<GameProfile> existing)
    {
        if (imported == null) throw new ArgumentNullException(nameof(imported));

        var existingList = existing?.Where(p => p != null).ToList() ?? new List<GameProfile>();
        var existingIds = new HashSet<string>(
            existingList.Select(p => p.Id ?? string.Empty),
            StringComparer.OrdinalIgnoreCase);
        var existingNames = new HashSet<string>(
            existingList.Select(p => (p.GameName ?? string.Empty).Trim()),
            StringComparer.OrdinalIgnoreCase);

        var copy = CloneWithoutSecrets(imported);

        if (string.IsNullOrWhiteSpace(copy.Id) || existingIds.Contains(copy.Id))
        {
            copy.Id = GenerateUniqueId(existingIds);
        }

        string baseName = (copy.GameName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(baseName))
        {
            baseName = "İçe Aktarılan Profil";
        }

        if (baseName.Length > MaxProfileNameLength)
        {
            baseName = baseName[..MaxProfileNameLength].Trim();
        }

        string candidateName = baseName;
        int suffix = 2;
        while (existingNames.Contains(candidateName))
        {
            string tag = $" ({suffix++})";
            int maxBaseLen = Math.Max(1, MaxProfileNameLength - tag.Length);
            string trimmedBase = baseName.Length > maxBaseLen ? baseName[..maxBaseLen].TrimEnd() : baseName;
            candidateName = trimmedBase + tag;
        }

        copy.GameName = candidateName;
        copy.TargetProcessName = NormalizeProcessName(copy.TargetProcessName);
        if (copy.HotkeyVk != 0 && !ValidateProfileHotkey(copy.HotkeyModifiers, copy.HotkeyVk, existingList).IsValid)
        {
            copy.HotkeyModifiers = 0;
            copy.HotkeyVk = 0;
        }
        return copy;
    }

    /// <summary>
    /// Finds the first profile whose <see cref="GameProfile.TargetProcessName"/> matches the given process name
    /// (case-insensitive, ignoring ".exe" suffixes and ignoring unbound "All" profiles).
    /// </summary>
    public static GameProfile? FindMatchingProfileForProcess(
        string? processName,
        IReadOnlyList<GameProfile>? profiles)
    {
        if (profiles == null || profiles.Count == 0)
            return null;

        string normalizedTarget = NormalizeProcessName(processName);
        if (normalizedTarget.Equals("All", StringComparison.OrdinalIgnoreCase))
            return null;

        foreach (var profile in profiles)
        {
            if (profile == null) continue;
            string profileProc = NormalizeProcessName(profile.TargetProcessName);
            if (profileProc.Equals("All", StringComparison.OrdinalIgnoreCase))
                continue;

            if (profileProc.Equals(normalizedTarget, StringComparison.OrdinalIgnoreCase))
            {
                return profile;
            }
        }

        return null;
    }

    private static string GenerateId() => Guid.NewGuid().ToString("N")[..8];

    private static string GenerateUniqueId(HashSet<string> existingIds)
    {
        string id;
        do
        {
            id = GenerateId();
        }
        while (existingIds.Contains(id));
        return id;
    }

    private static GameProfile CloneWithoutSecrets(GameProfile src)
    {
        return new GameProfile
        {
            Id = src.Id,
            GameName = src.GameName,
            TargetWindowTitle = src.TargetWindowTitle,
            TargetProcessName = src.TargetProcessName,
            TrackWindowPosition = src.TrackWindowPosition,
            SelectedMonitorIndex = src.SelectedMonitorIndex,
            HotkeyModifiers = src.HotkeyModifiers,
            HotkeyVk = src.HotkeyVk,
            ActivePreset = src.ActivePreset,
            RoiTopPercent = src.RoiTopPercent,
            RoiBottomPercent = src.RoiBottomPercent,
            RoiLeftPercent = src.RoiLeftPercent,
            RoiRightPercent = src.RoiRightPercent,
            Region = new SubtitleRegion(src.Region.X, src.Region.Y, src.Region.Width, src.Region.Height),
            OverlayX = src.OverlayX,
            OverlayY = src.OverlayY,
            OverlayWidth = src.OverlayWidth,
            OverlayHeight = src.OverlayHeight,
            EnableSecondaryRoi = src.EnableSecondaryRoi,
            SecondaryRoiTopPercent = src.SecondaryRoiTopPercent,
            SecondaryRoiBottomPercent = src.SecondaryRoiBottomPercent,
            SecondaryRoiLeftPercent = src.SecondaryRoiLeftPercent,
            SecondaryRoiRightPercent = src.SecondaryRoiRightPercent,
            SecondaryRegion = new SubtitleRegion(src.SecondaryRegion.X, src.SecondaryRegion.Y, src.SecondaryRegion.Width, src.SecondaryRegion.Height),
            LuminanceThreshold = src.LuminanceThreshold,
            DetectYellowSubtitles = src.DetectYellowSubtitles,
            StabilityDebounceMs = src.StabilityDebounceMs,
            VisionMode = src.VisionMode,
            VisionQuietDebounceMs = src.VisionQuietDebounceMs,
            VisionCooldownMs = src.VisionCooldownMs,
            PreprocessPreset = src.PreprocessPreset,
            AutoSyncWithGameSubtitles = src.AutoSyncWithGameSubtitles,
            MinDisplayTimeBaseMs = src.MinDisplayTimeBaseMs,
            MinDisplayTimePerWordMs = src.MinDisplayTimePerWordMs,
            SourceLanguage = src.SourceLanguage,
            TargetLanguage = src.TargetLanguage,
            PreferredProvider = src.PreferredProvider,
            OcrEngine = src.OcrEngine,
            HardwareDevice = src.HardwareDevice,
            EnableTextStabilization = src.EnableTextStabilization,
            EnableDialogueContext = src.EnableDialogueContext,
            ForceWinRtOcr = src.ForceWinRtOcr,
            GeminiApiKey = string.Empty,
            GeminiModel = src.GeminiModel,
            DeepLApiKey = string.Empty,
            OpenAiBaseUrl = src.OpenAiBaseUrl,
            OpenAiModel = src.OpenAiModel,
            OpenAiApiKey = string.Empty,
            LocalSidecarUrl = src.LocalSidecarUrl,
            MaskModeEnabled = src.MaskModeEnabled,
            PlacementMode = src.PlacementMode,
            StylePreset = src.StylePreset,
            AutoMatchGameFontSize = src.AutoMatchGameFontSize,
            MaskMicroFitEnabled = src.MaskMicroFitEnabled,
            AdaptiveMaskColorEnabled = src.AdaptiveMaskColorEnabled,
            SmoothTransitionsEnabled = src.SmoothTransitionsEnabled,
            ShowCacheIndicator = src.ShowCacheIndicator,
            FixedBottomOffsetPercent = src.FixedBottomOffsetPercent,
            OverlayVisible = src.OverlayVisible,
            ShowInScreenCapture = src.ShowInScreenCapture,
            FontFamilyName = src.FontFamilyName,
            FontSize = src.FontSize,
            FontWeightName = src.FontWeightName,
            IsBold = src.IsBold,
            ColorizeSpeakerName = src.ColorizeSpeakerName,
            SpeakerNameColor = src.SpeakerNameColor,
            ShowBorderFrame = src.ShowBorderFrame,
            BarWidthPercent = src.BarWidthPercent,
            BarPaddingPx = src.BarPaddingPx,
            TextColor = src.TextColor,
            TextStrokeColor = src.TextStrokeColor,
            TextStrokeThickness = src.TextStrokeThickness,
            TextShadowEnabled = src.TextShadowEnabled,
            BackgroundColor = src.BackgroundColor,
            OverlayOpacity = src.OverlayOpacity,
            OverlayCornerRadius = src.OverlayCornerRadius,
            TtsEnabled = src.TtsEnabled,
            TtsVolume = src.TtsVolume,
            GlossaryTerms = new Dictionary<string, string>(src.GlossaryTerms, StringComparer.OrdinalIgnoreCase),
            OcrTypoCorrections = new Dictionary<string, string>(src.OcrTypoCorrections, StringComparer.OrdinalIgnoreCase)
        };
    }
}
