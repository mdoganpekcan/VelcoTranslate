namespace VelcoTranslate.Core.Models;

public enum RoiPreset
{
    Auto = 0,
    BottomCenter = 1,
    WideBottom = 2,
    BottomHalf = 3,
    TopObjectives = 4,
    Custom = 5
}

/// <summary>
/// Preset-scoped image preprocessing strategies applied before WinRT OCR.
/// </summary>
public enum OcrPreprocessPreset
{
    /// <summary>
    /// Default 2x upscale + padding path. Does NOT auto-select RetroWideColored.
    /// </summary>
    Auto = 0,

    /// <summary>
    /// Retro wide sci-fi fonts: max(R,G,B) channel extraction + anisotropic scale (1.95x / 3.0x)
    /// + Otsu/local threshold + dark-text-on-white inversion + 16px white padding.
    /// </summary>
    RetroWideColored = 1,

    /// <summary>
    /// MORT HSV filter (S <= 12, V >= 75) isolates white text from colored background + 2x + 16px padding.
    /// </summary>
    WhiteTextHsv = 2,

    /// <summary>
    /// Contrast enhancement + 2x + 16px white padding for dark text on light backgrounds.
    /// </summary>
    DarkTextOnLight = 3,

    /// <summary>
    /// Pass-through original image + 16px white padding (scaleX = 1.0, scaleY = 1.0).
    /// </summary>
    Raw = 4
}

public enum SubtitlePlacement
{
    Cover = 0,
    Above = 1,
    Below = 2,
    Fixed = 3
}

public enum SubtitleStylePreset
{
    ObsidianCinema = 0,
    NetflixClean = 1,
    SoftMask = 2,
    Custom = 3
}

/// <summary>
/// Controls how Gemini Multimodal Vision AI is executed in the capture pipeline.
/// </summary>
public enum VisionExecutionMode
{
    Off = 0,
    SmartHybrid = 1,
    ForceRetroVision = 2
}

public static class RoiPresetBounds
{
    /// <summary>
    /// Returns normalized (Top, Bottom, Left, Right) fractions in [0..1] for each ROI preset.
    /// </summary>
    public static (double Top, double Bottom, double Left, double Right) GetNormalizedBounds(RoiPreset preset) => preset switch
    {
        RoiPreset.Auto => (0.72, 0.90, 0.12, 0.88),
        RoiPreset.BottomCenter => (0.72, 0.85, 0.16, 0.84),
        RoiPreset.WideBottom => (0.65, 0.94, 0.08, 0.92),
        RoiPreset.BottomHalf => (0.50, 0.98, 0.02, 0.98),
        RoiPreset.TopObjectives => (0.03, 0.22, 0.08, 0.92),
        _ => (0.72, 0.85, 0.16, 0.84)
    };
}

public class GameProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string GameName { get; set; } = "Genel Oyun";

    // Target Window & Multi-Monitor Tracking
    public string TargetWindowTitle { get; set; } = "Tüm Ekran (Desktop)";
    public string TargetProcessName { get; set; } = "All";
    public bool TrackWindowPosition { get; set; } = true;
    public int SelectedMonitorIndex { get; set; } = 0;

    // Per-Profile Global Hotkey (Modifiers: 1=Alt, 2=Ctrl, 4=Shift; Vk: Win32 virtual-key code, 0=none)
    public uint HotkeyModifiers { get; set; } = 0;
    public uint HotkeyVk { get; set; } = 0;

    // Dual-Box & Normalized ROI Presets
    public RoiPreset ActivePreset { get; set; } = RoiPreset.BottomCenter;
    public double RoiTopPercent { get; set; } = 72.0;
    public double RoiBottomPercent { get; set; } = 85.0;
    public double RoiLeftPercent { get; set; } = 16.0;
    public double RoiRightPercent { get; set; } = 84.0;

    public SubtitleRegion Region { get; set; } = new(360, 850, 1200, 160);
    public int OverlayX { get; set; } = 360;
    public int OverlayY { get; set; } = 850;
    public int OverlayWidth { get; set; } = 1200;
    public int OverlayHeight { get; set; } = 160;

    // Secondary ROI (Multi-ROI Tracking, e.g. Top Objectives / Hints)
    public bool EnableSecondaryRoi { get; set; } = false;
    public double SecondaryRoiTopPercent { get; set; } = 4.0;
    public double SecondaryRoiBottomPercent { get; set; } = 18.0;
    public double SecondaryRoiLeftPercent { get; set; } = 20.0;
    public double SecondaryRoiRightPercent { get; set; } = 80.0;
    public SubtitleRegion SecondaryRegion { get; set; } = new(384, 43, 1152, 151);

    // OCR & Vision Filters
    public byte LuminanceThreshold { get; set; } = 185;
    public bool DetectYellowSubtitles { get; set; } = true;
    public int StabilityDebounceMs { get; set; } = 130;

    private VisionExecutionMode _visionMode = VisionExecutionMode.Off;

    /// <summary>
    /// Vision AI execution strategy (Off, SmartHybrid, ForceRetroVision).
    /// </summary>
    public VisionExecutionMode VisionMode
    {
        get => _visionMode;
        set => _visionMode = value;
    }

    /// <summary>
    /// Minimum quiet duration (ms) with no significant pixel changes before dispatching a Vision frame.
    /// </summary>
    public int VisionQuietDebounceMs { get; set; } = 250;

    /// <summary>
    /// Minimum cooldown (ms) between consecutive Vision AI dispatches to protect API quota.
    /// </summary>
    public int VisionCooldownMs { get; set; } = 1200;

    /// <summary>
    /// Backward-compatible toggle synced with <see cref="VisionMode"/> (!= <see cref="VisionExecutionMode.Off"/>).
    /// </summary>
    public bool VisionAiEnabled
    {
        get => _visionMode != VisionExecutionMode.Off;
        set
        {
            if (value)
            {
                if (_visionMode == VisionExecutionMode.Off)
                {
                    _visionMode = VisionExecutionMode.SmartHybrid;
                }
            }
            else
            {
                _visionMode = VisionExecutionMode.Off;
            }
        }
    }

    /// <summary>
    /// Preset-scoped image preprocessing preset applied before OCR.
    /// </summary>
    public OcrPreprocessPreset PreprocessPreset { get; set; } = OcrPreprocessPreset.Auto;

    // Subtitle Presence & Reading Time Synchronization
    public bool AutoSyncWithGameSubtitles { get; set; } = true;
    public int MinDisplayTimeBaseMs { get; set; } = 1800; // Minimum 1.8 seconds
    public int MinDisplayTimePerWordMs { get; set; } = 260; // 260ms per word

    // Translation Engine & Languages
    public string SourceLanguage { get; set; } = "en";
    public string TargetLanguage { get; set; } = "tr";
    public string PreferredProvider { get; set; } = "Google Gemini (En İyi Çeviri Kalitesi)";
    public string OcrEngine { get; set; } = "WinRt"; // "WinRt" veya "RapidOcr"
    public string HardwareDevice { get; set; } = "Cpu"; // "Cpu" veya "DirectML_Gpu"
    public bool EnableTextStabilization { get; set; } = true;
    public bool EnableDialogueContext { get; set; } = true;
    public bool ForceWinRtOcr { get; set; } = false;
    
    // API Keys & Endpoints
    public string GeminiApiKey { get; set; } = string.Empty;
    private string _geminiModel = "gemini-2.5-flash";
    public string GeminiModel
    {
        get => _geminiModel;
        set => _geminiModel = string.IsNullOrWhiteSpace(value) ||
            string.Equals(value.Trim(), "gemini-3.5-flash-lite", StringComparison.OrdinalIgnoreCase)
            ? "gemini-2.5-flash"
            : value.Trim();
    }
    public string DeepLApiKey { get; set; } = string.Empty;
    public string OpenAiBaseUrl { get; set; } = "http://127.0.0.1:20128/v1";
    public string OpenAiModel { get; set; } = "gemini-3.8-flash";
    public string OpenAiApiKey { get; set; } = "none";
    public string LocalSidecarUrl { get; set; } = "http://127.0.0.1:5000/translate";

    // Visual Customization & Styling
    public bool MaskModeEnabled { get; set; } = false;
    public SubtitlePlacement PlacementMode { get; set; } = SubtitlePlacement.Cover;
    public SubtitleStylePreset StylePreset { get; set; } = SubtitleStylePreset.ObsidianCinema;
    public bool AutoMatchGameFontSize { get; set; } = true;
    public bool MaskMicroFitEnabled { get; set; } = true;
    public bool AdaptiveMaskColorEnabled { get; set; } = true;
    public bool SmoothTransitionsEnabled { get; set; } = true;
    public bool ShowCacheIndicator { get; set; } = false;
    public double FixedBottomOffsetPercent { get; set; } = 7.0;
    public bool OverlayVisible { get; set; } = true;
    public bool ShowInScreenCapture { get; set; } = false;
    public string FontFamilyName { get; set; } = "Segoe UI";
    public double FontSize { get; set; } = 23.0;
    public string FontWeightName { get; set; } = "SemiBold";
    public bool IsBold { get; set; } = true;
    public bool ColorizeSpeakerName { get; set; } = true;
    public string SpeakerNameColor { get; set; } = "#38BDF8";
    public bool ShowBorderFrame { get; set; } = true;
    public int BarWidthPercent { get; set; } = 0; // 0 = Otomatik, 20..100 = Manual %
    public int BarPaddingPx { get; set; } = 12;
    public string TextColor { get; set; } = "#FFFFFF";
    public string TextStrokeColor { get; set; } = "#000000";
    public double TextStrokeThickness { get; set; } = 2.0;
    public bool TextShadowEnabled { get; set; } = true;
    public string BackgroundColor { get; set; } = "#CC0B0E14";
    public double OverlayOpacity { get; set; } = 0.95;
    public double OverlayCornerRadius { get; set; } = 8.0;

    // Text-To-Speech (Seslendirme)
    public bool TtsEnabled { get; set; } = false;
    public double TtsVolume { get; set; } = 0.85;

    // Game Glossary (Oyun Terim ve İsim Koruma Sözlüğü)
    public Dictionary<string, string> GlossaryTerms { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // Per-profile OCR typo corrections, separate from GlossaryTerms.
    // e.g. "Ganymedc" -> "Ganymede", "watcr" -> "water"
    public Dictionary<string, string> OcrTypoCorrections { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
