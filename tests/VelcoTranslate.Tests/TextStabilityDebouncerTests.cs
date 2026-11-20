using VelcoTranslate.Core.Text;
using Xunit;

namespace VelcoTranslate.Tests;

public class TextStabilityDebouncerTests
{
    [Fact]
    public void CleanOcrText_RemovesNoiseAndNewlines()
    {
        string raw = "  _Hello world!\r\nHow are you?`~  ";
        string cleaned = TextStabilityDebouncer.CleanOcrText(raw);

        Assert.Equal("Hello world! How are you?", cleaned);
    }

    [Fact]
    public async Task ProcessIncomingText_DebouncesTypewriterEffect()
    {
        var debouncer = new TextStabilityDebouncer(debounceMs: 80);

        // First frame: initial fragment
        bool r1 = debouncer.ProcessIncomingText("Watch", out string s1);
        Assert.False(r1);
        Assert.Empty(s1);

        // Second frame: typewriter streaming more text
        bool r2 = debouncer.ProcessIncomingText("Watch out for the", out string s2);
        Assert.False(r2);
        Assert.Empty(s2);

        // Third frame: full sentence arrives
        bool r3 = debouncer.ProcessIncomingText("Watch out for the dragon!", out string s3);
        Assert.False(r3);
        Assert.Empty(s3);

        // Wait for debounce period
        await Task.Delay(100);

        // Same sentence remains stable
        bool r4 = debouncer.ProcessIncomingText("Watch out for the dragon!", out string s4);
        Assert.True(r4);
        Assert.Equal("Watch out for the dragon!", s4);
    }
}
