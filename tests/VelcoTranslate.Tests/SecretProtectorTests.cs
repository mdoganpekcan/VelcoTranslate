using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using VelcoTranslate.Core.Caching;
using VelcoTranslate.Core.Translation;
using Xunit;

namespace VelcoTranslate.Tests;

public class SecretProtectorTests
{
    [Fact]
    public void SecretProtector_RoundTripsAndHandlesCorruptCiphertext()
    {
        // 1. Boş string boş döner.
        Assert.Equal(string.Empty, SecretProtector.Protect(string.Empty));

        // 2. Normal metin şifrelenir ve çözülebilir.
        string plain = "sk-test-1234567890abcdef";
        string protectedText = SecretProtector.Protect(plain);
        Assert.StartsWith("dpapi:", protectedText);
        Assert.NotEqual(plain, protectedText);

        bool ok = SecretProtector.Unprotect(protectedText, out bool failed) == plain;
        Assert.True(ok);
        Assert.False(failed);

        // 3. Zaten "dpapi:" ile başlıyorsa aynen döner (idempotent).
        string again = SecretProtector.Protect(protectedText);
        Assert.Equal(protectedText, again);

        // 4. Bozuk DPAPI şifretext: failed = true, "" döner, exception fırlatılmaz.
        string corrupt = "dpapi:!!!not-valid-base64!!!";
        string result = SecretProtector.Unprotect(corrupt, out bool corruptFailed);
        Assert.Equal(string.Empty, result);
        Assert.True(corruptFailed);

        // 5. DPAPI dışı değer düz metin olarak kabul edilir (legacy migration path).
        string legacy = "plaintext-key-123";
        string legacyResult = SecretProtector.Unprotect(legacy, out bool legacyFailed);
        Assert.Equal(legacy, legacyResult);
        Assert.False(legacyFailed);
    }

    [Fact]
    public void Migration_MovesAllThreeProviderKeysAndLeavesZeroPlaintextInActiveFiles()
    {
        // Hermetik: statik AppDir / SettingsFile alanlarını geçici dizine yönlendir,
        // gerçek %APPDATA%/VelcoTranslate dosyasına yazma.
        var tempDir = Path.Combine(Path.GetTempPath(), "VtMig-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            typeof(AppSettingsService)
                .GetField("AppDir", BindingFlags.NonPublic | BindingFlags.Static)!
                .SetValue(null, tempDir);
            typeof(AppSettingsService)
                .GetField("SettingsFile", BindingFlags.NonPublic | BindingFlags.Static)!
                .SetValue(null, Path.Combine(tempDir, "appsettings.json"));

            var profileA = new AppSettings { GeminiApiKey = "GEMINI_KEY_A", DeepLApiKey = "DEEPL_KEY_A", OpenAiApiKey = "OPENAI_KEY_A", SchemaVersion = 2 };
            var profileB = new AppSettings { GeminiApiKey = "GEMINI_KEY_B", DeepLApiKey = "DEEPL_KEY_B", OpenAiApiKey = "OPENAI_KEY_B", SchemaVersion = 2 };
            var writeOpts = new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
            File.WriteAllText(Path.Combine(tempDir, "profileA.json"), JsonSerializer.Serialize(profileA, writeOpts));
            File.WriteAllText(Path.Combine(tempDir, "profileB.json"), JsonSerializer.Serialize(profileB, writeOpts));
            File.WriteAllText(Path.Combine(tempDir, "session.log"), "old log content");

            var service = new AppSettingsService();
            service.MigrateLegacyProfileKeys(tempDir);

            // appsettings.json oluşturulmuş, anahtarlar DPAPI-şifreli, plaintext yok.
            var settingsPath = Path.Combine(tempDir, "appsettings.json");
            Assert.True(File.Exists(settingsPath));
            string settingsJson = File.ReadAllText(settingsPath);
            var merged = JsonSerializer.Deserialize<AppSettings>(settingsJson,
                new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            Assert.NotNull(merged);

            Assert.StartsWith("dpapi:", merged.GeminiApiKey);
            Assert.StartsWith("dpapi:", merged.DeepLApiKey);
            Assert.StartsWith("dpapi:", merged.OpenAiApiKey);
            Assert.DoesNotContain("GEMINI_KEY_A", settingsJson);
            Assert.DoesNotContain("DEEPL_KEY_A", settingsJson);
            Assert.DoesNotContain("OPENAI_KEY_A", settingsJson);

            // Round-trip: çözüldüğünde ilk profilin değerleri (çakışmada ilk/aktif profil kazanır).
            bool gf = false, df = false, of = false;
            Assert.Equal("GEMINI_KEY_A", SecretProtector.Unprotect(merged.GeminiApiKey, out gf));
            Assert.Equal("DEEPL_KEY_A", SecretProtector.Unprotect(merged.DeepLApiKey, out df));
            Assert.Equal("OPENAI_KEY_A", SecretProtector.Unprotect(merged.OpenAiApiKey, out of));
            Assert.False(gf || df || of);

            // Profil dosyaları: düz-metin anahtar sıfırlanmış.
            // appsettings.json ise hedef dosyadır ve şifreli (dpapi:) anahtarlar içermelidir, kontrol dışı.
            foreach (string file in Directory.GetFiles(tempDir, "*.json"))
            {
                if (Path.GetFileName(file).Equals("appsettings.json", StringComparison.OrdinalIgnoreCase)) continue;
                string content = File.ReadAllText(file);
                var p = JsonSerializer.Deserialize<AppSettings>(content,
                    new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                Assert.NotNull(p);
                Assert.Equal(string.Empty, p.GeminiApiKey);
                Assert.Equal(string.Empty, p.DeepLApiKey);
                Assert.Equal(string.Empty, p.OpenAiApiKey);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class CapturingHandler : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            LastRequest = request;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"merhaba\"}]}}]}")
            });
        }
    }

    [Fact]
    public void GeminiProvider_UsesHeaderAndDoesNotLeakApiKeyInUrl()
    {
        var provider = new GeminiTranslationProvider { ApiKey = "test-secret-key-123" };

        // Statik _httpClient'ı test locality handler'ına bağla (gerçek ağ yok).
        var httpClientField = typeof(GeminiTranslationProvider)
            .GetField("_httpClient", BindingFlags.NonPublic | BindingFlags.Static)!;
        var originalClient = httpClientField.GetValue(null);
        try
        {
            var handler = new CapturingHandler();
            httpClientField.SetValue(null, new HttpClient(handler));

            var result = provider.TranslateAsync("hello", "en", "tr", CancellationToken.None)
                .GetAwaiter().GetResult();

            Assert.True(result.IsSuccess);
            Assert.NotNull(handler.LastRequest);
            Assert.True(handler.LastRequest.Headers.Contains("x-goog-api-key"));
            Assert.Contains("test-secret-key-123", handler.LastRequest.Headers.GetValues("x-goog-api-key"));
            // API anahtarı URL'de/sorgu dizgesinde görünmemeli.
            Assert.DoesNotContain("test-secret-key-123", handler.LastRequest.RequestUri!.ToString());
        }
        finally
        {
            httpClientField.SetValue(null, originalClient);
        }
    }

    [Fact]
    public void MigrateLegacyProfileKeys_EmptyOrAlreadyMigratedProfiles_DoesNotOverwriteExistingSettings()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "VtNoWipe-" + Guid.NewGuid().ToString("N"));
        var profilesDir = Path.Combine(tempDir, "Profiles");
        Directory.CreateDirectory(profilesDir);
        try
        {
            string settingsPath = Path.Combine(tempDir, "appsettings.json");
            var service = new AppSettingsService(settingsPath);

            var existing = new AppSettings
            {
                GeminiApiKey = "AIzaSy-EXISTING-GEMINI-KEY",
                DeepLApiKey = "DEEPL-EXISTING-KEY",
                OpenAiApiKey = "OPENAI-EXISTING-KEY",
                GeminiModel = "gemini-2.5-pro",
                PreferredProvider = "Gemini",
                OcrEngine = "RapidOcr",
                VisionAiEnabled = true,
                VisionPrivacyConsentAccepted = true,
                VisionUsageCount = 7,
                DailyVisionRequestLimit = 75,
                LastSelectedProfileName = "Cyberpunk 2077"
            };
            service.Save(existing);

            // Already-migrated profile files with empty API keys
            var writeOpts = new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
            File.WriteAllText(
                Path.Combine(profilesDir, "default.json"),
                JsonSerializer.Serialize(new AppSettings { GeminiApiKey = "", DeepLApiKey = "", OpenAiApiKey = "" }, writeOpts));

            // Running migration must NOT touch or wipe appsettings.json
            service.MigrateLegacyProfileKeys(profilesDir);

            var reloaded = service.Load();
            Assert.Equal("AIzaSy-EXISTING-GEMINI-KEY", reloaded.GeminiApiKey);
            Assert.Equal("DEEPL-EXISTING-KEY", reloaded.DeepLApiKey);
            Assert.Equal("OPENAI-EXISTING-KEY", reloaded.OpenAiApiKey);
            Assert.Equal("gemini-2.5-pro", reloaded.GeminiModel);
            Assert.Equal("RapidOcr", reloaded.OcrEngine);
            Assert.True(reloaded.VisionAiEnabled);
            Assert.True(reloaded.VisionPrivacyConsentAccepted);
            Assert.Equal(7, reloaded.VisionUsageCount);
            Assert.Equal(75, reloaded.DailyVisionRequestLimit);
            Assert.Equal("Cyberpunk 2077", reloaded.LastSelectedProfileName);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void Save_DoesNotMutateCallerObject_AndRepeatedSavesPreservePlaintextKeys()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "VtSaveNoMutate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string settingsPath = Path.Combine(tempDir, "appsettings.json");
            var service = new AppSettingsService(settingsPath);

            var liveSettings = new AppSettings
            {
                GeminiApiKey = "AIzaSy-LIVE-KEY-123",
                DeepLApiKey = "DEEPL-LIVE-KEY-456",
                OpenAiApiKey = "OPENAI-LIVE-KEY-789",
                VisionPrivacyConsentAccepted = true,
                VisionUsageCount = 3
            };

            // Save repeatedly with the same live instance
            service.Save(liveSettings);
            Assert.Equal("AIzaSy-LIVE-KEY-123", liveSettings.GeminiApiKey);
            Assert.Equal("DEEPL-LIVE-KEY-456", liveSettings.DeepLApiKey);
            Assert.Equal("OPENAI-LIVE-KEY-789", liveSettings.OpenAiApiKey);

            liveSettings.VisionUsageCount = 4;
            service.Save(liveSettings);
            Assert.Equal("AIzaSy-LIVE-KEY-123", liveSettings.GeminiApiKey);
            Assert.Equal("DEEPL-LIVE-KEY-456", liveSettings.DeepLApiKey);
            Assert.Equal("OPENAI-LIVE-KEY-789", liveSettings.OpenAiApiKey);

            // On disk, keys must be encrypted (no plaintext)
            string diskJson = File.ReadAllText(settingsPath);
            Assert.DoesNotContain("AIzaSy-LIVE-KEY-123", diskJson);
            Assert.DoesNotContain("DEEPL-LIVE-KEY-456", diskJson);
            Assert.DoesNotContain("OPENAI-LIVE-KEY-789", diskJson);

            // Reloading decrypts exact original plaintext keys and updated metadata
            var loaded = service.Load();
            Assert.False(loaded.NeedsKeyReentry);
            Assert.Equal("AIzaSy-LIVE-KEY-123", loaded.GeminiApiKey);
            Assert.Equal("DEEPL-LIVE-KEY-456", loaded.DeepLApiKey);
            Assert.Equal("OPENAI-LIVE-KEY-789", loaded.OpenAiApiKey);
            Assert.True(loaded.VisionPrivacyConsentAccepted);
            Assert.Equal(4, loaded.VisionUsageCount);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }
}
