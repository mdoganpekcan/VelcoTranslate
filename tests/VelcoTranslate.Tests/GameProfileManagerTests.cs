using System;
using System.Collections.Generic;
using VelcoTranslate.Core.Caching;
using VelcoTranslate.Core.Models;
using Xunit;

namespace VelcoTranslate.Tests;

public class GameProfileManagerTests
{
    [Fact]
    public void ValidateProfileName_RejectsEmptyWhitespaceAndOverMaxLength()
    {
        var existing = new List<GameProfile> { new() { Id = "p1", GameName = "Witcher 3" } };

        Assert.False(GameProfileManager.ValidateProfileName("", existing).IsValid);
        Assert.False(GameProfileManager.ValidateProfileName("   ", existing).IsValid);
        Assert.False(GameProfileManager.ValidateProfileName(new string('A', GameProfileManager.MaxProfileNameLength + 1), existing).IsValid);

        var valid = GameProfileManager.ValidateProfileName("  Cyberpunk 2077  ", existing);
        Assert.True(valid.IsValid);
        Assert.Equal("Cyberpunk 2077", valid.NormalizedName);
    }

    [Fact]
    public void ValidateProfileName_RejectsCaseInsensitiveDuplicate_AndAllowsSelfWhenRenaming()
    {
        var existing = new List<GameProfile>
        {
            new() { Id = "p1", GameName = "Witcher 3" },
            new() { Id = "p2", GameName = "Cyberpunk 2077" }
        };

        Assert.False(GameProfileManager.ValidateProfileName("witcher 3", existing).IsValid);
        Assert.True(GameProfileManager.ValidateProfileName("witcher 3", existing, excludeProfileId: "p1").IsValid);
        Assert.False(GameProfileManager.ValidateProfileName("CYBERPUNK 2077", existing, excludeProfileId: "p1").IsValid);
    }

    [Fact]
    public void CreateProfile_AllThreeStarterTemplates_ApplyExpectedDefaultsAndStripSecrets()
    {
        var source = new GameProfile
        {
            Id = "src-id",
            GameName = "Source Game",
            FontSize = 31.0,
            LuminanceThreshold = 210,
            VisionMode = VisionExecutionMode.ForceRetroVision,
            GeminiApiKey = "secret-gemini",
            DeepLApiKey = "secret-deepl",
            OpenAiApiKey = "secret-openai",
            GlossaryTerms = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Geralt"] = "Geralt" }
        };

        // 1. CopyCurrent
        var copied = GameProfileManager.CreateProfile("Copied Game", ProfileStarterTemplate.CopyCurrent, source, "shadowgrounds.exe");
        Assert.NotEqual(source.Id, copied.Id);
        Assert.Equal("Copied Game", copied.GameName);
        Assert.Equal(31.0, copied.FontSize);
        Assert.Equal(210, copied.LuminanceThreshold);
        Assert.Equal(VisionExecutionMode.ForceRetroVision, copied.VisionMode);
        Assert.Equal("shadowgrounds", copied.TargetProcessName);
        Assert.Empty(copied.GeminiApiKey);
        Assert.Empty(copied.DeepLApiKey);
        Assert.Empty(copied.OpenAiApiKey);
        Assert.Equal("Geralt", copied.GlossaryTerms["Geralt"]);
        // Mutating copied glossary must not mutate source
        copied.GlossaryTerms["Ciri"] = "Ciri";
        Assert.False(source.GlossaryTerms.ContainsKey("Ciri"));

        // 2. ModernGameOcr
        var modern = GameProfileManager.CreateProfile("Modern Game", ProfileStarterTemplate.ModernGameOcr, source, null);
        Assert.Equal(VisionExecutionMode.Off, modern.VisionMode);
        Assert.Equal(OcrPreprocessPreset.Auto, modern.PreprocessPreset);
        Assert.Equal(185, modern.LuminanceThreshold);
        Assert.Equal("All", modern.TargetProcessName);

        // 3. RetroGameVision
        var retro = GameProfileManager.CreateProfile("Retro Game", ProfileStarterTemplate.RetroGameVision, source, "  DOSBox.EXE  ");
        Assert.Equal(VisionExecutionMode.SmartHybrid, retro.VisionMode);
        Assert.Equal(OcrPreprocessPreset.RetroWideColored, retro.PreprocessPreset);
        Assert.Equal(175, retro.LuminanceThreshold);
        Assert.Equal("DOSBox", retro.TargetProcessName);
    }

    [Fact]
    public void RenameAndDuplicateProfile_WorkCorrectlyAndStripSecrets()
    {
        var p1 = new GameProfile
        {
            Id = "id1",
            GameName = "Old Name",
            FontSize = 28.0,
            GeminiApiKey = "g-secret",
            DeepLApiKey = "d-secret",
            OpenAiApiKey = "o-secret"
        };
        var p2 = new GameProfile { Id = "id2", GameName = "Other Game" };
        var list = new List<GameProfile> { p1, p2 };

        var badRename = GameProfileManager.RenameProfile(p1, "other game", list);
        Assert.False(badRename.IsValid);
        Assert.Equal("Old Name", p1.GameName);

        var okRename = GameProfileManager.RenameProfile(p1, "  New Name  ", list);
        Assert.True(okRename.IsValid);
        Assert.Equal("New Name", p1.GameName);

        var dup = GameProfileManager.DuplicateProfile(p1, "New Name (Kopya)", list);
        Assert.NotEqual(p1.Id, dup.Id);
        Assert.Equal("New Name (Kopya)", dup.GameName);
        Assert.Equal(28.0, dup.FontSize);
        Assert.Empty(dup.GeminiApiKey);
        Assert.Empty(dup.DeepLApiKey);
        Assert.Empty(dup.OpenAiApiKey);
    }

    [Fact]
    public void CanDeleteProfile_GuardsLastRemainingProfile()
    {
        Assert.False(GameProfileManager.CanDeleteProfile(Array.Empty<GameProfile>()));
        Assert.False(GameProfileManager.CanDeleteProfile(new[] { new GameProfile() }));
        Assert.True(GameProfileManager.CanDeleteProfile(new[] { new GameProfile(), new GameProfile() }));
    }

    [Fact]
    public void CreateSanitizedExportCopy_RemovesAllApiKeysWithoutMutatingOriginal()
    {
        var original = new GameProfile
        {
            Id = "exp1",
            GameName = "Export Test",
            GeminiApiKey = "AIzaSecret",
            DeepLApiKey = "deepl-secret",
            OpenAiApiKey = "sk-secret",
            FontSize = 26.0
        };

        var sanitized = GameProfileManager.CreateSanitizedExportCopy(original);

        Assert.Equal("exp1", sanitized.Id);
        Assert.Equal("Export Test", sanitized.GameName);
        Assert.Equal(26.0, sanitized.FontSize);
        Assert.Empty(sanitized.GeminiApiKey);
        Assert.Empty(sanitized.DeepLApiKey);
        Assert.Empty(sanitized.OpenAiApiKey);

        // Original remains untouched
        Assert.Equal("AIzaSecret", original.GeminiApiKey);
        Assert.Equal("deepl-secret", original.DeepLApiKey);
        Assert.Equal("sk-secret", original.OpenAiApiKey);
    }

    [Fact]
    public void PrepareImportedProfile_StripsSecretsResolvesIdCollisionAndDisambiguatesName()
    {
        var existing = new List<GameProfile>
        {
            new() { Id = "same-id", GameName = "Shadowgrounds" },
            new() { Id = "id-2", GameName = "Shadowgrounds (2)" }
        };

        var imported = new GameProfile
        {
            Id = "same-id",
            GameName = "Shadowgrounds",
            TargetProcessName = "Shadowgrounds.exe",
            GeminiApiKey = "leaked-gemini",
            DeepLApiKey = "leaked-deepl",
            OpenAiApiKey = "leaked-openai"
        };

        var prepared = GameProfileManager.PrepareImportedProfile(imported, existing);

        Assert.NotEqual("same-id", prepared.Id);
        Assert.False(string.IsNullOrWhiteSpace(prepared.Id));
        Assert.Equal("Shadowgrounds (3)", prepared.GameName);
        Assert.Equal("Shadowgrounds", prepared.TargetProcessName);
        Assert.Empty(prepared.GeminiApiKey);
        Assert.Empty(prepared.DeepLApiKey);
        Assert.Empty(prepared.OpenAiApiKey);
    }

    [Fact]
    public void FindMatchingProfileForProcess_MatchesCaseInsensitivelyAndIgnoresAll()
    {
        var profiles = new List<GameProfile>
        {
            new() { Id = "p-all", GameName = "Default", TargetProcessName = "All" },
            new() { Id = "p-w3", GameName = "Witcher 3", TargetProcessName = "witcher3.exe" },
            new() { Id = "p-sg", GameName = "Shadowgrounds", TargetProcessName = "Shadowgrounds" }
        };

        Assert.Equal("p-w3", GameProfileManager.FindMatchingProfileForProcess("WITCHER3", profiles)?.Id);
        Assert.Equal("p-sg", GameProfileManager.FindMatchingProfileForProcess("shadowgrounds.EXE", profiles)?.Id);
        Assert.Null(GameProfileManager.FindMatchingProfileForProcess("All", profiles));
        Assert.Null(GameProfileManager.FindMatchingProfileForProcess("notepad", profiles));
    }

    [Fact]
    public void ProfileAutoSwitchTracker_HandlesMatchingSelfExclusionDedupAndCooldown()
    {
        var now = new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);
        var tracker = new ProfileAutoSwitchTracker(clock: () => now);

        var pDefault = new GameProfile { Id = "p0", GameName = "Default", TargetProcessName = "All" };
        var pWitcher = new GameProfile { Id = "p1", GameName = "Witcher 3", TargetProcessName = "witcher3" };
        var pCyber = new GameProfile { Id = "p2", GameName = "Cyberpunk", TargetProcessName = "Cyberpunk2077.exe" };
        var profiles = new List<GameProfile> { pDefault, pWitcher, pCyber };

        // Self-process is ignored
        Assert.Null(tracker.EvaluateForegroundProcess("VelcoTranslate.App", pDefault, profiles));
        Assert.Null(tracker.EvaluateForegroundProcess("VelcoTranslate.App.exe", pDefault, profiles));

        // Focusing Witcher switches from Default -> Witcher
        var match1 = tracker.EvaluateForegroundProcess("witcher3.exe", pDefault, profiles);
        Assert.NotNull(match1);
        Assert.Equal("p1", match1!.Id);

        // Consecutive poll on same process is deduplicated
        Assert.Null(tracker.EvaluateForegroundProcess("witcher3", pWitcher, profiles));

        // Focusing VelcoTranslate itself does not trigger a switch
        Assert.Null(tracker.EvaluateForegroundProcess("VelcoTranslate.App", pWitcher, profiles));

        // Manual override suppresses auto-switch for 15 seconds
        tracker.NotifyManualProfileSelection();
        Assert.True(tracker.IsInManualCooldown);
        Assert.Null(tracker.EvaluateForegroundProcess("Cyberpunk2077", pWitcher, profiles));

        // At +14s, still in cooldown
        now = now.AddSeconds(14);
        Assert.Null(tracker.EvaluateForegroundProcess("Cyberpunk2077", pWitcher, profiles));

        // At +15s, cooldown expired -> switches to Cyberpunk
        now = now.AddSeconds(1);
        Assert.False(tracker.IsInManualCooldown);
        var match2 = tracker.EvaluateForegroundProcess("Cyberpunk2077", pWitcher, profiles);
        Assert.NotNull(match2);
        Assert.Equal("p2", match2!.Id);

        // Disabled tracker never switches
        tracker.IsEnabled = false;
        Assert.Null(tracker.EvaluateForegroundProcess("witcher3", pCyber, profiles));
    }

    [Fact]
    public void FormatHotkeyDisplay_FormatsModifiersAndKeysCorrectly()
    {
        Assert.Equal("Yok", GameProfileManager.FormatHotkeyDisplay(0, 0));
        Assert.Equal("Alt+1", GameProfileManager.FormatHotkeyDisplay(1, 0x31));
        Assert.Equal("Ctrl+F1", GameProfileManager.FormatHotkeyDisplay(2, 0x70));
        Assert.Equal("Numpad1", GameProfileManager.FormatHotkeyDisplay(0, 0x61));
        Assert.Equal("Ctrl+Alt+Shift+A", GameProfileManager.FormatHotkeyDisplay(7, 0x41));
    }

    [Fact]
    public void ValidateProfileHotkey_EnforcesReservedForbiddenAndDuplicateRules()
    {
        var existing = new List<GameProfile>
        {
            new() { Id = "p1", GameName = "Witcher 3", HotkeyModifiers = 1, HotkeyVk = 0x31 }, // Alt+1
            new() { Id = "p2", GameName = "Shadowgrounds", HotkeyModifiers = 2, HotkeyVk = 0x70 } // Ctrl+F1
        };

        // None (0,0) is allowed
        var none = GameProfileManager.ValidateProfileHotkey(0, 0, existing);
        Assert.True(none.IsValid);
        Assert.Equal("Yok", none.NormalizedName);

        // Reserved bare F8/F9/F10 rejected, but Alt+F8 allowed
        Assert.False(GameProfileManager.ValidateProfileHotkey(0, 0x77, existing).IsValid);
        Assert.False(GameProfileManager.ValidateProfileHotkey(0, 0x78, existing).IsValid);
        Assert.False(GameProfileManager.ValidateProfileHotkey(0, 0x79, existing).IsValid);
        Assert.True(GameProfileManager.ValidateProfileHotkey(1, 0x77, existing).IsValid);

        // Bare modifiers and Escape/Tab/Enter/Space rejected
        Assert.False(GameProfileManager.ValidateProfileHotkey(0, 0x10, existing).IsValid);
        Assert.False(GameProfileManager.ValidateProfileHotkey(0, 0x11, existing).IsValid);
        Assert.False(GameProfileManager.ValidateProfileHotkey(0, 0x12, existing).IsValid);
        Assert.False(GameProfileManager.ValidateProfileHotkey(0, 0x1B, existing).IsValid);
        Assert.False(GameProfileManager.ValidateProfileHotkey(0, 0x09, existing).IsValid);
        Assert.False(GameProfileManager.ValidateProfileHotkey(0, 0x0D, existing).IsValid);
        Assert.False(GameProfileManager.ValidateProfileHotkey(0, 0x20, existing).IsValid);

        // Duplicate rejected, self excluded allowed
        Assert.False(GameProfileManager.ValidateProfileHotkey(1, 0x31, existing).IsValid);
        Assert.True(GameProfileManager.ValidateProfileHotkey(1, 0x31, existing, excludeProfileId: "p1").IsValid);
        Assert.False(GameProfileManager.ValidateProfileHotkey(2, 0x70, existing, excludeProfileId: "p1").IsValid);

        // Unused Numpad1 allowed
        var num1 = GameProfileManager.ValidateProfileHotkey(0, 0x61, existing);
        Assert.True(num1.IsValid);
        Assert.Equal("Numpad1", num1.NormalizedName);
    }

    [Fact]
    public async System.Threading.Tasks.Task ProfileHotkey_DuplicateExportImportAndStoragePersistence_WorkCleanlyInIsolatedTempDir()
    {
        var existing = new List<GameProfile>
        {
            new() { Id = "p1", GameName = "Shadowgrounds", HotkeyModifiers = 1, HotkeyVk = 0x31 }
        };

        // Duplicate clears hotkey to prevent collisions
        var dup = GameProfileManager.DuplicateProfile(existing[0], "Shadowgrounds (Kopya)", existing);
        Assert.Equal(0u, dup.HotkeyModifiers);
        Assert.Equal(0u, dup.HotkeyVk);

        // Export preserves hotkey
        var exported = GameProfileManager.CreateSanitizedExportCopy(existing[0]);
        Assert.Equal(1u, exported.HotkeyModifiers);
        Assert.Equal(0x31u, exported.HotkeyVk);

        // Import clears colliding hotkey, keeps non-colliding hotkey
        var collidingImport = GameProfileManager.PrepareImportedProfile(exported, existing);
        Assert.Equal(0u, collidingImport.HotkeyModifiers);
        Assert.Equal(0u, collidingImport.HotkeyVk);

        var nonColliding = new GameProfile { Id = "p9", GameName = "New Game", HotkeyModifiers = 2, HotkeyVk = 0x70 };
        var cleanImport = GameProfileManager.PrepareImportedProfile(nonColliding, existing);
        Assert.Equal(2u, cleanImport.HotkeyModifiers);
        Assert.Equal(0x70u, cleanImport.HotkeyVk);

        // Storage round-trip in isolated temp dir (never touches real AppData)
        string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "VtProfilesTest-" + Guid.NewGuid().ToString("N"));
        try
        {
            var storage = new ProfileStorageService(tempDir);
            Assert.True(await storage.SaveAsync(cleanImport));
            var loaded = await storage.LoadAsync(cleanImport.Id);
            Assert.NotNull(loaded);
            Assert.Equal(2u, loaded!.HotkeyModifiers);
            Assert.Equal(0x70u, loaded.HotkeyVk);
        }
        finally
        {
            if (System.IO.Directory.Exists(tempDir))
                System.IO.Directory.Delete(tempDir, recursive: true);
        }
    }
}
