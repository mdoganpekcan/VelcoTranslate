using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using VelcoTranslate.Core.Caching;
using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Patching;
using VelcoTranslate.Core.Patching.Models;
using VelcoTranslate.Core.Text;
using VelcoTranslate.Core.Translation;
using Xunit;

namespace VelcoTranslate.Tests;

public class GlossaryIntegrationTests
{
    private sealed class EchoProvider : ITranslationProvider
    {
        public string Name => "Echo";
        public Task<TranslationResult> TranslateAsync(string text, string sourceLanguage, string targetLanguage, CancellationToken ct = default)
        {
            // Simulate batch translation returning [0] ... preserving placeholders
            return Task.FromResult(new TranslationResult(text, text.Replace("Find the", "Bul"), Name, 10, false, true));
        }
    }

    [Fact]
    public void GameProfileManager_PreservesGlossaryTerms_OnExportAndDuplicate()
    {
        var profile = new GameProfile
        {
            Id = "g1",
            GameName = "Witcher Test",
            GeminiApiKey = "secret",
            GlossaryTerms = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Geralt"] = "Geralt",
                ["Witcher"] = "Witcher"
            }
        };

        var exported = GameProfileManager.CreateSanitizedExportCopy(profile);
        Assert.Equal(string.Empty, exported.GeminiApiKey);
        Assert.Equal(2, exported.GlossaryTerms.Count);
        Assert.Equal("Geralt", exported.GlossaryTerms["Geralt"]);

        var dup = GameProfileManager.DuplicateProfile(profile, "Witcher Test 2", new[] { profile });
        Assert.Equal(2, dup.GlossaryTerms.Count);
        Assert.Equal("Witcher", dup.GlossaryTerms["Witcher"]);
    }

    [Fact]
    public async Task BatchTranslationService_ProtectsAndRestoresGlossaryTerms()
    {
        string tempDb = Path.Combine(Path.GetTempPath(), $"vt_glossary_batch_{Guid.NewGuid():N}.db");
        try
        {
            using var cache = new SqlitePatchCache(tempDb);
            var service = new BatchTranslationService();
            var glossary = new GameGlossary();
            glossary.AddOrUpdateTerm("Nanosuit", "Nano Giysi");

            var entries = new[]
            {
                new PatchEntry("k1", "Find the Nanosuit now.", "test.txt")
            };

            var summary = await service.TranslateEntriesAsync(
                entries,
                new EchoProvider(),
                cache,
                glossary,
                new PatchOptions { TargetLanguage = "tr", BatchSize = 5 });

            Assert.Null(summary.FatalError);
            Assert.True(summary.TranslationsByKey.TryGetValue("k1", out string? translated));
            Assert.Contains("Nano Giysi", translated);
        }
        finally
        {
            if (File.Exists(tempDb))
            {
                try { File.Delete(tempDb); } catch { }
            }
        }
    }
}
