using VelcoTranslate.Core.Text;
using Xunit;

namespace VelcoTranslate.Tests;

public class OcrQualityScorerEdgeTests
{
    [Fact]
    public void IsGibberish_ValidShortSubtitles_ReturnFalse()
    {
        Assert.False(OcrQualityScorer.IsGibberish("Hmm."));
        Assert.False(OcrQualityScorer.IsGibberish("Shh."));
        Assert.False(OcrQualityScorer.IsGibberish("Mr."));
        Assert.False(OcrQualityScorer.IsGibberish("Why"));
        Assert.False(OcrQualityScorer.IsGibberish("I have a choice, do you?"));
        Assert.False(OcrQualityScorer.IsGibberish("You don't really have a choice, do you?"));
    }

    [Fact]
    public void IsGibberish_ValidParagraphWithSingleTypo_ReturnFalse()
    {
        string paragraph = "The water treatment facility provides clean water for the xqz colony today.";
        Assert.False(OcrQualityScorer.IsGibberish(paragraph));
    }

    [Fact]
    public void IsGibberish_AllGibberishWords_ReturnTrue()
    {
        Assert.True(OcrQualityScorer.IsGibberish("bdfg xqz rtp"));
    }

    [Fact]
    public void IsGibberish_StraySingleCharsOnly_ReturnTrue()
    {
        Assert.True(OcrQualityScorer.IsGibberish("x y z q"));
    }

    [Fact]
    public void CleanOcrText_DespacesSpacedSciFiFontAndBullets_ReturnsCleanSentence()
    {
        string raw = "S tay f ocused! W e • re dependİnq on y o U! Get dowen h erse!";
        string cleaned = TextStabilityDebouncer.CleanOcrText(raw);
        Assert.False(OcrQualityScorer.IsGibberish(cleaned));
        Assert.Contains("Stay focused", cleaned);
    }

    [Fact]
    public void IsGibberish_HeavilyGarbledRetroOcrLine_ReturnsTrue()
    {
        const string garbledRetro = "is tr— in the \"Nat er— Tr—eatrrier-tt c: vc: art IlK2 the hell is qira herse?!";
        Assert.True(OcrQualityScorer.IsGibberish(garbledRetro));
    }
}
