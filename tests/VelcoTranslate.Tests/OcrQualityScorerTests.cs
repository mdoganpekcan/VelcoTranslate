using VelcoTranslate.Core.Text;
using Xunit;

namespace VelcoTranslate.Tests;

public class OcrQualityScorerTests
{
    [Fact]
    public void IsGibberish_VowelLessWord_ReturnsTrue()
    {
        Assert.True(OcrQualityScorer.IsGibberish("bcdfg hijk"));
    }

    [Fact]
    public void IsGibberish_NormalSentence_ReturnsFalse()
    {
        Assert.False(OcrQualityScorer.IsGibberish("Hello world, how are you?"));
    }

    [Fact]
    public void IsGibberish_ShortAcronym_ReturnsFalse()
    {
        Assert.False(OcrQualityScorer.IsGibberish("FBI agent"));
    }

    [Fact]
    public void IsGibberish_StraySingleChars_ReturnsTrue()
    {
        Assert.True(OcrQualityScorer.IsGibberish("a b c d"));
    }

    [Fact]
    public void IsGibberish_EmptyOrWhiteSpace_ReturnsTrue()
    {
        Assert.True(OcrQualityScorer.IsGibberish(""));
        Assert.True(OcrQualityScorer.IsGibberish("   "));
    }

    [Fact]
    public void ScoreReadability_CommonWords_HighScore()
    {
        double score = OcrQualityScorer.ScoreReadability("the quick brown fox");
        Assert.True(score > 0.5);
    }

    [Fact]
    public void ScoreReadability_GarbledOcr_LowScore()
    {
        double score = OcrQualityScorer.ScoreReadability("ancigish abot me2");
        Assert.True(score < 0.5);
    }

    [Fact]
    public void IsGibberish_RetroGarbledMissionObjectiveWithHallucinatedUmlaut_ReturnsTrue()
    {
        Assert.True(OcrQualityScorer.IsGibberish("fac:illtv MISSION OBüECTIVE Fac:illty'"));
        Assert.True(OcrQualityScorer.IsGibberish("MISSION OBüECTIVE Faclllty'Nala"));
    }

    [Fact]
    public void IsGibberish_ShortCorruptedAllCapsMissionObjective_ReturnsTrue()
    {
        Assert.True(OcrQualityScorer.IsGibberish("MISSION OBüECTIVE"));
        Assert.False(OcrQualityScorer.IsGibberish("MISSION OBJECTIVE"));
        Assert.False(OcrQualityScorer.IsGibberish("DON'T MOVE"));
    }
}
