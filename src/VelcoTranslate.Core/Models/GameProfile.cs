namespace VelcoTranslate.Core.Models;

public class GameProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string GameName { get; set; } = "Genel Oyun";

    // Target Window Tracking
    public string TargetWindowTitle { get; set; } = "Tüm Ekran (Desktop)";
    public string TargetProcessName { get; set; } = "All";
    public bool TrackWindowPosition { get; set; } = true;

    // Dual-Box: OCR Source Region vs Translation Overlay Region
    public SubtitleRegion Region { get; set; } = new(360, 850, 1200, 160);
    public int OverlayX { get; set; } = 360;
    public int OverlayY { get; set; } = 850;
    public int OverlayWidth { get; set; } = 1200;
    public int OverlayHeight { get; set; } = 160;

    // OCR & Vision Filters
    public byte LuminanceThreshold { get; set; } = 185;
    public bool DetectYellowSubtitles { get; set; } = true;
    public int StabilityDebounceMs { get; set; } = 130;

    // Translation Engine & Languages
    public string SourceLanguage { get; set; } = "en";
    public string TargetLanguage { get; set; } = "tr";
    public string PreferredProvider { get; set; } = "Google Translate (Web)";
    public string DeepLApiKey { get; set; } = string.Empty;
    public string OpenAiBaseUrl { get; set; } = "http://127.0.0.1:20128/v1";
    public string OpenAiModel { get; set; } = "gemini-3.8-flash";
    public string OpenAiApiKey { get; set; } = "none";
    public string LocalSidecarUrl { get; set; } = "http://127.0.0.1:5000/translate";

    // Visual Customization & Styling
    public bool MaskModeEnabled { get; set; } = false;
    public string FontFamilyName { get; set; } = "Segoe UI";
    public double FontSize { get; set; } = 23.0;
    public string FontWeightName { get; set; } = "SemiBold";
    public string TextColor { get; set; } = "#FFFFFF";
    public string TextStrokeColor { get; set; } = "#000000";
    public double TextStrokeThickness { get; set; } = 2.0;
    public bool TextShadowEnabled { get; set; } = true;
    public string BackgroundColor { get; set; } = "#CC0B0E14";
    public double OverlayOpacity { get; set; } = 0.95;
    public double OverlayCornerRadius { get; set; } = 8.0;

    // Auto-Hide Inactivity
    public double AutoHideSeconds { get; set; } = 3.5;

    // Text-To-Speech (Seslendirme)
    public bool TtsEnabled { get; set; } = false;
    public double TtsVolume { get; set; } = 0.85;

    // Game Glossary (Oyun Terim ve İsim Koruma Sözlüğü)
    public Dictionary<string, string> GlossaryTerms { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
