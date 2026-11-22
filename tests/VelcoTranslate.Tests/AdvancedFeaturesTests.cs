using VelcoTranslate.Core.Engine;
using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Text;
using VelcoTranslate.Core.Translation;
using Xunit;

namespace VelcoTranslate.Tests;

public class AdvancedFeaturesTests
{
    [Fact]
    public void GameProfile_VisionAiEnabled_DefaultsToFalseAndCanBeToggled()
    {
        var profile = new GameProfile();
        Assert.False(profile.VisionAiEnabled);

        profile.VisionAiEnabled = true;
        Assert.True(profile.VisionAiEnabled);

        profile.VisionAiEnabled = false;
        Assert.False(profile.VisionAiEnabled);
    }

    [Fact]
    public async Task TranslationEngine_VisionAiMode_EncodesAndRoutesToTranslateImageAsync()
    {
        // Arrange: Vision AI modu açık profil ve sahte translation manager
        var profile = new GameProfile
        {
            VisionAiEnabled = true,
            SourceLanguage = "en",
            TargetLanguage = "tr"
        };

        var calls = new List<string>();
        var fakeManager = new FakeTranslationManagerForVision
        {
            TranslateImageAsyncStub = async (base64, src, tgt, ct) =>
            {
                calls.Add(base64);
                return new TranslationResult("", "Merhaba Dünya", "Fake", 0, false, true);
            }
        };

        var engine = new TranslationEngine(ocrEngine: null, translationManager: fakeManager)
        {
            CurrentProfile = profile
        };

        // Act: 1x1 lik geçerli bir BGRA karesi oluştur (siyah piksel, 4 bayt)
        byte[] bgra = new byte[] { 0, 0, 0, 255 };
        var result = await engine.SnipAndTranslateAsync(new SubtitleRegion(0, 0, 1, 1), CancellationToken.None);

        // Assert
        Assert.NotNull(result);
        Assert.True(result.IsSuccess);
        Assert.Equal("Merhaba Dünya", result.TranslatedText);
        Assert.Single(calls);
        Assert.NotEmpty(calls[0]);
    }

    // --- Test yardımcıları (bu sınıfa özel) ---

    private sealed class FakeTranslationManagerForVision : TranslationManager
    {
        public Func<string, string, string, CancellationToken, Task<TranslationResult>>? TranslateImageAsyncStub { get; set; }

        public override Task<TranslationResult> TranslateImageAsync(string base64Image, string sourceLanguage, string targetLanguage, CancellationToken ct = default)
        {
            if (TranslateImageAsyncStub != null)
                return TranslateImageAsyncStub(base64Image, sourceLanguage, targetLanguage, ct);
            return Task.FromResult(new TranslationResult("", "stub", "Fake", 0, false, true));
        }
    }

    [Fact]
    public void GameGlossary_ProtectsAndRestoresTerms()
    {
        var glossary = new GameGlossary();
        glossary.AddOrUpdateTerm("Geralt", "Geralt");
        glossary.AddOrUpdateTerm("Witcher", "Efsunger");

        string original = "Geralt is a famous Witcher of Rivia.";
        string protectedText = glossary.ProtectTerms(original, out var replacements);

        Assert.Contains("[[VT_", protectedText);
        Assert.Equal(2, replacements.Count);

        // Simulate translation preserving placeholders
        string mockTranslated = protectedText
            .Replace("is a famous", "ünlü bir")
            .Replace("of Rivia.", "Rivyalı.");

        string restored = glossary.RestoreTerms(mockTranslated, replacements);

        Assert.Contains("Geralt", restored);
        Assert.Contains("Efsunger", restored);
        Assert.DoesNotContain("[[VT_", restored);
    }

    [Fact]
    public async Task LocalDictionary_TranslatesHighFrequencyGamingPhraseInstantaneously()
    {
        var provider = new LocalDictionaryTranslationProvider();

        var res1 = await provider.TranslateAsync("Quest Completed", "en", "tr");
        Assert.True(res1.IsSuccess);
        Assert.Equal("Görev Tamamlandı", res1.TranslatedText);

        var res2 = await provider.TranslateAsync("Follow me", "en", "tr");
        Assert.True(res2.IsSuccess);
        Assert.Equal("Beni takip et", res2.TranslatedText);
    }
}
