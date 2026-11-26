using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.ML.OnnxRuntime;
using VelcoTranslate.Core.Models;

namespace VelcoTranslate.Core.Caching;

/// <summary>
/// Global uygulama ayarlarını %APPDATA%\VelcoTranslate\appsettings.json altında
/// atomik ve thread-safe olarak saklar. Tüm profiller bu ayarları paylaşır.
/// </summary>
public class AppSettings
{
    public int SchemaVersion { get; set; } = 2;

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
    public string OpenAiApiKey { get; set; } = string.Empty;
    public string OpenAiBaseUrl { get; set; } = string.Empty;
    public string OpenAiModel { get; set; } = string.Empty;

    public string PreferredProvider { get; set; } = "Gemini";

    // --- Vision-LLM (Gemini Vision) ayarları ---
    public uint VisionHotkeyModifiers { get; set; } = 0;
    public uint VisionHotkeyVk { get; set; } = 0;
    public bool VisionPrivacyConsentAccepted { get; set; } = false;
    public int DailyVisionRequestLimit { get; set; } = 500;
    public string VisionUsageDate { get; set; } = string.Empty;
    public int VisionUsageCount { get; set; } = 0;
    public bool VisionAiEnabled { get; set; } = false;
    public string OcrEngine { get; set; } = "WinRt"; // "WinRt" veya "RapidOcr"
    public string HardwareDevice { get; set; } = "Cpu"; // "Cpu" veya "DirectML_Gpu"
    public OcrPreprocessPreset PreprocessPreset { get; set; } = OcrPreprocessPreset.Auto;
    public string LastSelectedProfileName { get; set; } = string.Empty;
    public bool AutoSwitchProfileEnabled { get; set; } = true;

    public bool EnableTextStabilization { get; set; } = true;
    public bool ForceWinRtOcr { get; set; } = false;

    // Runtime özellikler (JSON'a yazılmaz):
    [System.Text.Json.Serialization.JsonIgnore]
    public bool NeedsKeyReentry { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string MigrationNotice { get; set; } = string.Empty;
}

/// <summary>
/// ONNX Runtime SessionOptions'i secilen donanima gore yapilandirir.
/// Tek CPU Onnx Runtime modu kullanilir; DirectML kalmayan eski ayarlar
/// zarifce CPU profiline dusenler, asla exception firlatmaz.
/// </summary>
public static class OnnxSessionOptions
{
    public static void Configure(SessionOptions options, string hardwareDevice)
    {
        if (options == null) throw new ArgumentNullException(nameof(options));

        if (string.Equals(hardwareDevice, "CpuLow", StringComparison.OrdinalIgnoreCase)
            || string.Equals(hardwareDevice, "Cpu2", StringComparison.OrdinalIgnoreCase))
        {
            options.IntraOpNumThreads = 2;
        }
        else if (string.Equals(hardwareDevice, "CpuHigh", StringComparison.OrdinalIgnoreCase)
                 || string.Equals(hardwareDevice, "Cpu4", StringComparison.OrdinalIgnoreCase))
        {
            options.IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 2, 4);
        }
        else
        {
            // Cpu, DirectML_Gpu veya bilinmeyen herhangi bir deger -> guvenli CPU profiline dustur.
            options.IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
        }
    }
}

public class AppSettingsService
{
    private static string AppDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "VelcoTranslate");
    private static string SettingsFile = Path.Combine(AppDir, "appsettings.json");
    private static readonly object _fileLock = new();
    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly string GeminiCredentialTarget = "VelcoTranslate:GeminiApiKey";
    private static readonly string DeepLCredentialTarget = "VelcoTranslate:DeepLApiKey";
    private static readonly string OpenAiCredentialTarget = "VelcoTranslate:OpenAiApiKey";

    private const string GeminiEnvVar = "VELCO_GEMINI_API_KEY";
    private const string DeepLEnvVar = "VELCO_DEEPL_API_KEY";
    private const string OpenAiEnvVar = "VELCO_OPENAI_API_KEY";

    private readonly string? _customSettingsFile;
    private readonly ISecretStore? _secretStore;
    private readonly Func<string, string?> _envReader;

    private string EffectiveSettingsFile => _customSettingsFile ?? SettingsFile;
    private string EffectiveAppDir => _customSettingsFile != null
        ? (Path.GetDirectoryName(_customSettingsFile) ?? AppDir)
        : AppDir;

    public AppSettingsService(
        string? customSettingsFilePath = null,
        ISecretStore? secretStore = null,
        Func<string, string?>? envReader = null)
    {
        if (!string.IsNullOrWhiteSpace(customSettingsFilePath))
        {
            _customSettingsFile = customSettingsFilePath;
            _secretStore = secretStore;
        }
        else
        {
            _secretStore = secretStore ?? new WindowsCredentialStore();
        }

        _envReader = envReader ?? Environment.GetEnvironmentVariable;
    }

    public AppSettings Load()
    {
        lock (_fileLock)
        {
            string settingsFile = EffectiveSettingsFile;
            AppSettings settings;
            if (!File.Exists(settingsFile))
            {
                settings = new AppSettings();
            }
            else
            {
                string json = File.ReadAllText(settingsFile);
                if (string.IsNullOrWhiteSpace(json))
                {
                    settings = new AppSettings();
                }
                else
                {
                    try
                    {
                        settings = JsonSerializer.Deserialize<AppSettings>(json, _jsonOptions) ?? new AppSettings();
                    }
                    catch
                    {
                        // Bozuk dosya durumunda sıfırdan başla, exception fırlatma
                        settings = new AppSettings();
                    }
                }
            }

            settings.GeminiApiKey = ResolveSecret(settings.GeminiApiKey, GeminiCredentialTarget, GeminiEnvVar, out bool gFailed);
            settings.DeepLApiKey = ResolveSecret(settings.DeepLApiKey, DeepLCredentialTarget, DeepLEnvVar, out bool dFailed);
            settings.OpenAiApiKey = ResolveSecret(settings.OpenAiApiKey, OpenAiCredentialTarget, OpenAiEnvVar, out bool oFailed);

            settings.NeedsKeyReentry = gFailed || dFailed || oFailed;
            if (settings.NeedsKeyReentry)
            {
                settings.MigrationNotice = "Bazı API anahtarları çözülemedi. Lütfen ayarlardan tekrar giriniz.";
            }

            return settings;
        }
    }

    private string ResolveSecret(string storedJsonValue, string credentialTarget, string envVarName, out bool failed)
    {
        failed = false;

        string? envValue = _envReader(envVarName);
        if (!string.IsNullOrWhiteSpace(envValue))
        {
            return envValue.Trim();
        }

        if (_secretStore is not null &&
            _secretStore.TryRead(credentialTarget, out string credSecret) &&
            !string.IsNullOrEmpty(credSecret))
        {
            return credSecret;
        }

        return SecretProtector.Unprotect(storedJsonValue, out failed);
    }

    public void Save(AppSettings settings)
    {
        if (settings == null) throw new ArgumentNullException(nameof(settings));

        lock (_fileLock)
        {
            string appDir = EffectiveAppDir;
            string settingsFile = EffectiveSettingsFile;

            if (!Directory.Exists(appDir))
                Directory.CreateDirectory(appDir);

            // Shallow copy so caller's in-memory settings object stays plaintext and is never mutated.
            var persisted = new AppSettings
            {
                SchemaVersion = settings.SchemaVersion,
                GeminiApiKey = PersistSecret(settings.GeminiApiKey, GeminiCredentialTarget),
                GeminiModel = settings.GeminiModel,
                DeepLApiKey = PersistSecret(settings.DeepLApiKey, DeepLCredentialTarget),
                OpenAiApiKey = PersistSecret(settings.OpenAiApiKey, OpenAiCredentialTarget),
                OpenAiBaseUrl = settings.OpenAiBaseUrl,
                OpenAiModel = settings.OpenAiModel,
                PreferredProvider = settings.PreferredProvider,
                VisionHotkeyModifiers = settings.VisionHotkeyModifiers,
                VisionHotkeyVk = settings.VisionHotkeyVk,
                VisionPrivacyConsentAccepted = settings.VisionPrivacyConsentAccepted,
                DailyVisionRequestLimit = settings.DailyVisionRequestLimit,
                VisionUsageDate = settings.VisionUsageDate,
                VisionUsageCount = settings.VisionUsageCount,
                VisionAiEnabled = settings.VisionAiEnabled,
                OcrEngine = settings.OcrEngine,
                HardwareDevice = settings.HardwareDevice,
                PreprocessPreset = settings.PreprocessPreset,
                LastSelectedProfileName = settings.LastSelectedProfileName,
                AutoSwitchProfileEnabled = settings.AutoSwitchProfileEnabled,
                EnableTextStabilization = settings.EnableTextStabilization,
                ForceWinRtOcr = settings.ForceWinRtOcr
            };

            string json = JsonSerializer.Serialize(persisted, _jsonOptions);
            string tmp = settingsFile + ".tmp";
            File.WriteAllText(tmp, json);

            // Doğrula: geçici dosyayı tekrar okuyup çözebiliyor muyuz?
            string verifyJson = File.ReadAllText(tmp);
            _ = JsonSerializer.Deserialize<AppSettings>(verifyJson, _jsonOptions);

            File.Move(tmp, settingsFile, overwrite: true);
            // Hiçbir .bak bırakma.
        }
    }

    private string PersistSecret(string plaintext, string credentialTarget)
    {
        if (_secretStore is null)
        {
            return SecretProtector.Protect(plaintext);
        }

        if (string.IsNullOrWhiteSpace(plaintext))
        {
            _secretStore.Delete(credentialTarget);
            return string.Empty;
        }

        if (_secretStore.Write(credentialTarget, plaintext))
        {
            return string.Empty;
        }

        // Fallback to DPAPI in appsettings.json if Credential Manager write fails.
        return SecretProtector.Protect(plaintext);
    }

    public Task<AppSettings> LoadAsync() => Task.FromResult(Load());

    public Task SaveAsync(AppSettings settings)
    {
        Save(settings);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Eski Profiles/*.json dosyalarındaki düz-metin API anahtarlarını sağlayıcı bazında
    /// tek bir şifreli appsettings.json'a toplar, çakışma varsa ilk/aktif profili korur,
    /// ardından tüm profil dosyalarından anahtarları "" yapar ve session.log'u bir kez arşivler.
    /// </summary>
    public void MigrateLegacyProfileKeys(string profilesDir)
    {
        if (string.IsNullOrWhiteSpace(profilesDir) || !Directory.Exists(profilesDir))
            return;

        var profileFiles = Directory.GetFiles(profilesDir, "*.json");
        string settingsFileName = Path.GetFileName(EffectiveSettingsFile);

        string? firstGemini = null, firstDeepL = null, firstOpenAi = null;
        var noticeParts = new System.Collections.Generic.List<string>();

        foreach (string file in profileFiles)
        {
            if (Path.GetFileName(file).Equals(settingsFileName, StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                string json = File.ReadAllText(file);
                var profile = JsonSerializer.Deserialize<AppSettings>(json, _jsonOptions);
                if (profile == null) continue;

                if (firstGemini == null && !string.IsNullOrEmpty(profile.GeminiApiKey))
                {
                    firstGemini = profile.GeminiApiKey;
                }
                else if (!string.IsNullOrEmpty(profile.GeminiApiKey) && firstGemini != profile.GeminiApiKey)
                {
                    noticeParts.Add($"Gemini anahtarı '{Path.GetFileNameWithoutExtension(file)}' profili ile çakıştı; ilk profil korundu.");
                }

                if (firstDeepL == null && !string.IsNullOrEmpty(profile.DeepLApiKey))
                {
                    firstDeepL = profile.DeepLApiKey;
                }
                else if (!string.IsNullOrEmpty(profile.DeepLApiKey) && firstDeepL != profile.DeepLApiKey)
                {
                    noticeParts.Add($"DeepL anahtarı '{Path.GetFileNameWithoutExtension(file)}' profili ile çakıştı; ilk profil korundu.");
                }

                if (firstOpenAi == null && !string.IsNullOrEmpty(profile.OpenAiApiKey))
                {
                    firstOpenAi = profile.OpenAiApiKey;
                }
                else if (!string.IsNullOrEmpty(profile.OpenAiApiKey) && firstOpenAi != profile.OpenAiApiKey)
                {
                    noticeParts.Add($"OpenAI anahtarı '{Path.GetFileNameWithoutExtension(file)}' profili ile çakıştı; ilk profil korundu.");
                }
            }
            catch
            {
                // Bozuk profil dosyasını atla, asla fırlatma.
            }
        }

        // No legacy plaintext keys found in any profile file -> do NOT touch or overwrite appsettings.json.
        if (firstGemini == null && firstDeepL == null && firstOpenAi == null)
            return;

        var merged = Load();
        merged.SchemaVersion = 2;
        if (string.IsNullOrEmpty(merged.GeminiApiKey) && !string.IsNullOrEmpty(firstGemini))
            merged.GeminiApiKey = firstGemini;
        if (string.IsNullOrEmpty(merged.DeepLApiKey) && !string.IsNullOrEmpty(firstDeepL))
            merged.DeepLApiKey = firstDeepL;
        if (string.IsNullOrEmpty(merged.OpenAiApiKey) && !string.IsNullOrEmpty(firstOpenAi))
            merged.OpenAiApiKey = firstOpenAi;
        if (noticeParts.Count > 0)
            merged.MigrationNotice = string.Join(" ", noticeParts);

        Save(merged);

        // Tüm profil dosyalarından anahtarları temizle (düz metin kalmasın).
        foreach (string file in profileFiles)
        {
            if (Path.GetFileName(file).Equals(settingsFileName, StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                string json = File.ReadAllText(file);
                var profile = JsonSerializer.Deserialize<AppSettings>(json, _jsonOptions);
                if (profile == null) continue;

                bool changed = false;
                if (!string.IsNullOrEmpty(profile.GeminiApiKey)) { profile.GeminiApiKey = string.Empty; changed = true; }
                if (!string.IsNullOrEmpty(profile.DeepLApiKey)) { profile.DeepLApiKey = string.Empty; changed = true; }
                if (!string.IsNullOrEmpty(profile.OpenAiApiKey)) { profile.OpenAiApiKey = string.Empty; changed = true; }

                if (changed)
                {
                    string tmp = file + ".tmp";
                    File.WriteAllText(tmp, JsonSerializer.Serialize(profile, _jsonOptions));
                    File.Move(tmp, file, overwrite: true);
                }
            }
            catch
            {
                // Atla, asla fırlatma.
            }
        }

        // Eski session.log varsa bir kez arşivle/temizle.
        string sessionLog = Path.Combine(profilesDir, "..", "session.log");
        if (File.Exists(sessionLog))
        {
            try
            {
                string archive = sessionLog + ".archive-" + DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss");
                File.Move(sessionLog, archive);
            }
            catch
            {
                // Arşivleme başarısız olsa da anahtar taşınması devam eder.
            }
        }
    }
}
