using VelcoTranslate.Core.Text;
using Xunit;

namespace VelcoTranslate.Tests;

public class LevenshteinDistanceTests
{
    [Fact]
    public void Compute_SameStrings_ReturnsZero()
    {
        Assert.Equal(0, LevenshteinDistance.Compute("Hello", "Hello"));
        Assert.Equal(0, LevenshteinDistance.Compute("Geralt of Rivia", "geralt of rivia"));
    }

    [Fact]
    public void Compute_DifferentStrings_ReturnsCorrectDistance()
    {
        Assert.Equal(3, LevenshteinDistance.Compute("kitten", "sitting"));
        Assert.Equal(1, LevenshteinDistance.Compute("dialogue", "dialogue!"));
    }

    [Fact]
    public void CalculateSimilarity_Identical_ReturnsOne()
    {
        Assert.Equal(1.0, LevenshteinDistance.CalculateSimilarity("Quest Completed", "Quest Completed"));
    }

    [Fact]
    public void IsTypewriterExtension_PrefixStream_ReturnsTrue()
    {
        string p1 = "You must find";
        string p2 = "You must find the ancient artifact";

        Assert.True(LevenshteinDistance.IsTypewriterExtension(p1, p2));
    }

    [Fact]
    public void IsTypewriterExtension_DifferentSentence_ReturnsFalse()
    {
        string s1 = "Press E to interact";
        string s2 = "Game Saved";

        Assert.False(LevenshteinDistance.IsTypewriterExtension(s1, s2));
    }
}
