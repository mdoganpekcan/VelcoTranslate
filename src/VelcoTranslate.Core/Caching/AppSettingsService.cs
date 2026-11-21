using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.ML.OnnxRuntime;

namespace VelcoTranslate.Core.Caching;

/// <summary>
/// Global uygulama ayarlarını %APPDATA%\VelcoTranslate\appsettings.json altında
/// atomik ve thread-safe olarak saklar. Tüm profiller bu ayarları paylaşır.
/// </summary>
public class AppSettings
{
    public string GeminiApiKey { get; set; } = string.Empty;
    public string GeminiModel { get; set; } = "gemini-2.5-flash";
    public string DeepLApiKey { get; set; } = string.Empty;
    public string OpenAiBaseUrl { get; set; } = string.Empty;
    public string OpenAiModel { get; set; } = string.Empty;
    public string PreferredProvider { get; set; } = "Gemini";
    public string OcrEngine { get; set; } = "WinRt"; // "WinRt" veya "RapidOcr"
    public string HardwareDevice { get; set; } = "Cpu"; // "Cpu" veya "DirectML_Gpu"
    public string LastSelectedProfileName { get; set; } = string.Empty;
}

/// <summary>
/// ONNX Runtime SessionOptions'i secilen donanima gore yapilandirir.
/// DirectML_Gpu -> AppendExecutionProvider_DML(0), Cpu -> daraltilmis intra-op thread sayisi.
/// </summary>
public static class OnnxSessionOptions
{
    public static void Configure(SessionOptions options, string hardwareDevice)
    {
        if (options == null) throw new ArgumentNullException(nameof(options));

        if (string.Equals(hardwareDevice, "DirectML_Gpu", StringComparison.OrdinalIgnoreCase))
        {
            options.AppendExecutionProvider_DML(0);
        }
        else
        {
            // CPU: fazla thread sayisi oyun FPS'ini dusurmez, dar bir havuz yeterlidir.
            options.IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
        }
    }
}

public class AppSettingsService
{
    private static readonly string AppDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "VelcoTranslate");
    private static readonly string SettingsFile = Path.Combine(AppDir, "appsettings.json");
    private static readonly object _fileLock = new();
    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public AppSettings Load()
    {
        lock (_fileLock)
        {
            if (!File.Exists(SettingsFile))
                return new AppSettings();

            string json = File.ReadAllText(SettingsFile);
            if (string.IsNullOrWhiteSpace(json))
                return new AppSettings();

            try
            {
                var settings = JsonSerializer.Deserialize<AppSettings>(json, _jsonOptions);
                return settings ?? new AppSettings();
            }
            catch
            {
                // Bozuk dosya durumunda sıfırdan başla, exception fırlatma
                return new AppSettings();
            }
        }
    }

    public void Save(AppSettings settings)
    {
        if (settings == null) throw new ArgumentNullException(nameof(settings));

        lock (_fileLock)
        {
            if (!Directory.Exists(AppDir))
                Directory.CreateDirectory(AppDir);

            string json = JsonSerializer.Serialize(settings, _jsonOptions);
            string tmp = SettingsFile + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, SettingsFile, overwrite: true);
        }
    }

    public Task<AppSettings> LoadAsync() => Task.FromResult(Load());

    public Task SaveAsync(AppSettings settings)
    {
        Save(settings);
        return Task.CompletedTask;
    }
}
