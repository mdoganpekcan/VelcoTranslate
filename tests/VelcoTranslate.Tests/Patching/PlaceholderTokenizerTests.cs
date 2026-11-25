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

    [Fact]
    public void MaskAndUnmask_PreservesLiteralEscapedSequences()
    {
        string input = @"Line 1\nLine 2\tTabbed\r\n";

        var masked = _tokenizer.Mask(input);

        Assert.Equal(new[] { @"\n", @"\t", @"\r", @"\n" }, masked.Tokens);
        Assert.Equal("Line 1<v0/>Line 2<v1/>Tabbed<v2/><v3/>", masked.Text);

        var unmasked = _tokenizer.Unmask(masked.Text, masked.Tokens);
        Assert.True(unmasked.IsValid);
        Assert.Equal(input, unmasked.Text);
    }

    [Fact]
    public void Unmask_Succeeds_WhenTokensAreReordered()
    {
        var masked = _tokenizer.Mask("Player {0} dealt %d damage");
        string reorderedTranslation = "<v1/> hasar veren oyuncu: <v0/>";

        var result = _tokenizer.Unmask(reorderedTranslation, masked.Tokens);

        Assert.True(result.IsValid);
        Assert.Null(result.ErrorReason);
        Assert.Equal("%d hasar veren oyuncu: {0}", result.Text);
    }

    [Fact]
    public void Unmask_ReturnsInvalid_WhenTokenIsDuplicated()
    {
        var masked = _tokenizer.Mask("Hello %s, score: {0}");
        string duplicatedTranslation = "Merhaba <v0/>, <v0/> puan: <v1/>";

        var result = _tokenizer.Unmask(duplicatedTranslation, masked.Tokens);

        Assert.False(result.IsValid);
        Assert.NotNull(result.ErrorReason);
        Assert.Contains("<v0/>", result.ErrorReason);
    }

    [Fact]
    public void Unmask_ReturnsInvalid_WhenHallucinatedTokenIsPresent()
    {
        var masked = _tokenizer.Mask("Hello %s");
        string hallucinatedTranslation = "Merhaba <v0/> <v99/>";

        var result = _tokenizer.Unmask(hallucinatedTranslation, masked.Tokens);

        Assert.False(result.IsValid);
        Assert.NotNull(result.ErrorReason);
        Assert.Contains("<v99/>", result.ErrorReason);
    }

    [Fact]
    public void MaskAndUnmask_HandlesPlainStringWithZeroTokens()
    {
        const string input = "Just a plain sentence.";

        var masked = _tokenizer.Mask(input);

        Assert.Empty(masked.Tokens);
        Assert.Equal(input, masked.Text);

        var unmasked = _tokenizer.Unmask("Sadece duz bir cumle.", masked.Tokens);
        Assert.True(unmasked.IsValid);
        Assert.Equal("Sadece duz bir cumle.", unmasked.Text);
    }

    [Fact]
    public void Unmask_DoesNotOverwriteLiteralTokenTagInsideReplacementValue()
    {
        var tokens = new[] { "<v1/>", "WORLD" };
        var result = _tokenizer.Unmask("A <v0/> B <v1/>", tokens);

        Assert.True(result.IsValid);
        Assert.Equal("A <v1/> B WORLD", result.Text);
    }

    [Fact]
    public void TurkishAsciiFallback_ReturnsSameReference_WhenNoTurkishCharsPresent()
    {
        string input = "Plain ASCII text 12345!";
        Assert.Same(input, TurkishAsciiFallback.Apply(input));
    }
}
