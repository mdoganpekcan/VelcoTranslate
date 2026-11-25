using VelcoTranslate.Core.Patching;

namespace VelcoTranslate.Tests.Patching;

public class PlaceholderTokenizerTests
{
    private readonly PlaceholderTokenizer _tokenizer = new();

    [Theory]
    [InlineData("Hello %s, you have %d ammo!")]
    [InlineData("Damage: %.2f | Crit: %1$s %%")]
    [InlineData("Press {0} to interact with {player_name}.")]
    [InlineData("<color=#FF0000>Warning!</color>\nLine 2\tTabbed")]
    [InlineData("[b]Mission[/b]: Collect $(item_count) cells.")]
    public void MaskAndUnmask_RoundTripsAllFormatTokens(string input)
    {
        var masked = _tokenizer.Mask(input);
        Assert.NotEmpty(masked.Tokens);
        Assert.Contains("<v0/>", masked.Text);

        var unmasked = _tokenizer.Unmask(masked.Text, masked.Tokens);
        Assert.True(unmasked.IsValid);
        Assert.Equal(input, unmasked.Text);
    }

    [Fact]
    public void Unmask_ReturnsInvalid_WhenTokenDroppedByTranslator()
    {
        var masked = _tokenizer.Mask("Hello %s, score: {0}");
        string brokenTranslation = "Merhaba <v0/>, puan:"; // <v1/> dropped

        var result = _tokenizer.Unmask(brokenTranslation, masked.Tokens);

        Assert.False(result.IsValid);
        Assert.NotNull(result.ErrorReason);
    }

    [Fact]
    public void TurkishAsciiFallback_MapsAllTurkishCharacters()
    {
        string input = "Çığlık atan şövalye güneşli İstanbul'da üşüdü. ĞŞİÖÜÇ";
        string expected = "Ciglik atan sovalye gunesli Istanbul'da usudu. GSIOUC";
        Assert.Equal(expected, TurkishAsciiFallback.Apply(input));
    }
}
