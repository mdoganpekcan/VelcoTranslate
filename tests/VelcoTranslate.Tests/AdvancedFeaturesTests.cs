using VelcoTranslate.Core.Text;
using VelcoTranslate.Core.Translation;
using Xunit;

namespace VelcoTranslate.Tests;

public class AdvancedFeaturesTests
{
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
