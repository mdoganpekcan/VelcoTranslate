using System;
using System.Collections.Generic;
using System.IO;
using VelcoTranslate.Core.Caching;
using VelcoTranslate.Core.Diagnostics;
using Xunit;

namespace VelcoTranslate.Tests;

public class SecurityHardeningTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "vt_sec_" + Guid.NewGuid().ToString("N"));

    public SecurityHardeningTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void SecretRedactor_MasksQueryKeysHeadersAndKnownPrefixes_WhilePreservingNormalLogs()
    {
        string input =
            "POST https://generativelanguage.googleapis.com/v1beta/models?key=AIzaSyTest12345678901234567890 " +
            "Authorization: Bearer sk-proj-abcdef1234567890abcd " +
            "DeepL-Auth-Key: secret-deepl-token-999 " +
            "ghp_abcdefghijklmnopqrstuvwxyz012345";

        string redacted = SecretRedactor.Redact(input);

        Assert.DoesNotContain("AIzaSyTest12345678901234567890", redacted);
        Assert.DoesNotContain("sk-proj-abcdef1234567890abcd", redacted);
        Assert.DoesNotContain("secret-deepl-token-999", redacted);
        Assert.DoesNotContain("ghp_abcdefghijklmnopqrstuvwxyz012345", redacted);
        Assert.Contains("?key=[REDACTED]", redacted);
        Assert.Contains("Authorization: Bearer [REDACTED]", redacted);
        Assert.Contains("DeepL-Auth-Key: [REDACTED]", redacted);
        Assert.Contains("[REDACTED_KEY]", redacted);

        const string normalLog = "[PATCHER] Shadowgrounds yaması tamamlandı: 1088/1088 satır.";
        Assert.Equal(normalLog, SecretRedactor.Redact(normalLog));
    }

    [Fact]
    public void AppSettingsService_WithSecretStore_StoresZeroKeyMaterialInJson_AndSupportsEnvOverride()
    {
        string settingsPath = Path.Combine(_tempDir, "appsettings.json");
        var fakeStore = new InMemorySecretStore();
        var envVars = new Dictionary<string, string?>(StringComparer.Ordinal);
        var service = new AppSettingsService(settingsPath, fakeStore, k => envVars.TryGetValue(k, out string? v) ? v : null);

        service.Save(new AppSettings
        {
            GeminiApiKey = "gemini-live-secret",
            DeepLApiKey = "deepl-live-secret",
            OpenAiApiKey = "openai-live-secret"
        });

        string diskJson = File.ReadAllText(settingsPath);
        Assert.DoesNotContain("gemini-live-secret", diskJson);
        Assert.DoesNotContain("deepl-live-secret", diskJson);
        Assert.DoesNotContain("openai-live-secret", diskJson);
        Assert.DoesNotContain("dpapi:", diskJson);

        AppSettings loaded = service.Load();
        Assert.Equal("gemini-live-secret", loaded.GeminiApiKey);
        Assert.Equal("deepl-live-secret", loaded.DeepLApiKey);
        Assert.Equal("openai-live-secret", loaded.OpenAiApiKey);

        // Environment variable overrides stored key without mutating credential store.
        envVars["VELCO_GEMINI_API_KEY"] = "env-override-gemini";
        AppSettings envLoaded = service.Load();
        Assert.Equal("env-override-gemini", envLoaded.GeminiApiKey);
        envVars.Clear();

        // Clearing a key removes it from the secret store.
        loaded.DeepLApiKey = string.Empty;
        service.Save(loaded);
        Assert.False(fakeStore.TryRead("VelcoTranslate:DeepLApiKey", out _));
    }

    [Fact]
    public void AppSettingsService_MigratesLegacyDpapiKey_FromJsonToSecretStore()
    {
        string settingsPath = Path.Combine(_tempDir, "appsettings.json");

        // Write legacy DPAPI settings without secretStore.
        var legacyService = new AppSettingsService(settingsPath);
        legacyService.Save(new AppSettings { GeminiApiKey = "legacy-dpapi-key" });
        Assert.Contains("dpapi:", File.ReadAllText(settingsPath));

        // Load and re-save with secretStore enabled -> key moves out of JSON.
        var fakeStore = new InMemorySecretStore();
        var modernService = new AppSettingsService(settingsPath, fakeStore, _ => null);
        AppSettings migrated = modernService.Load();
        Assert.Equal("legacy-dpapi-key", migrated.GeminiApiKey);

        modernService.Save(migrated);
        Assert.DoesNotContain("dpapi:", File.ReadAllText(settingsPath));
        Assert.True(fakeStore.TryRead("VelcoTranslate:GeminiApiKey", out string stored));
        Assert.Equal("legacy-dpapi-key", stored);
    }

    [Fact]
    public void WindowsCredentialStore_RoundTripsAndDeletesTestCredential()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string target = "VelcoTranslate:UnitTest:" + Guid.NewGuid().ToString("N");
        var store = new WindowsCredentialStore();
        try
        {
            Assert.False(store.TryRead(target, out _));
            Assert.True(store.Write(target, "test-credential-value-42"));
            Assert.True(store.TryRead(target, out string actual));
            Assert.Equal("test-credential-value-42", actual);
        }
        finally
        {
            Assert.True(store.Delete(target));
            Assert.False(store.TryRead(target, out _));
        }
    }

    private sealed class InMemorySecretStore : ISecretStore
    {
        private readonly Dictionary<string, string> _entries = new(StringComparer.Ordinal);

        public bool TryRead(string targetName, out string secret) =>
            _entries.TryGetValue(targetName, out secret!);

        public bool Write(string targetName, string secret)
        {
            if (string.IsNullOrWhiteSpace(secret))
            {
                return Delete(targetName);
            }

            _entries[targetName] = secret;
            return true;
        }

        public bool Delete(string targetName) => _entries.Remove(targetName);
    }
}
