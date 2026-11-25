using VelcoTranslate.Core.Patching;

namespace VelcoTranslate.Tests.Patching;

public class RichTextSegmentHelperTests
{
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("_")]
    [InlineData("12345")]
    [InlineData("<header><img src=\"Data/GUI/Ingame/Terminals/logo_igto.tga\" width=\"125\" height=\"125\" align=\"left\">")]
    [InlineData("<br><br><br>")]
    [InlineData("<img src=\"Data/GUI/Ingame/Terminals/terminal-line.tga\" width=\"456\" height=\"5\" align=\"left\" nowarp=\"1\">")]
    public void ExtractSegments_SkipsTagOnlySpacersAndNumericLines(string line)
    {
        var segments = RichTextSegmentHelper.ExtractSegments(line);
        Assert.Empty(segments);
    }

    [Fact]
    public void ExtractAndInject_PreservesHtmlTagsAndOrder()
    {
        const string line = "<b>Author:</b><br><i>Ltn G. Wallace<br>IGTO repair unit</i><br>";

        var segments = RichTextSegmentHelper.ExtractSegments(line);
        Assert.Equal(3, segments.Count);
        Assert.Equal("Author:", segments[0].Text);
        Assert.Equal("Ltn G. Wallace", segments[1].Text);
        Assert.Equal("IGTO repair unit", segments[2].Text);

        var map = new Dictionary<int, string>
        {
            [0] = "Yazar:",
            [1] = "Tegmen G. Wallace",
            [2] = "IGTO tamir birimi"
        };

        (int updated, string modified) = RichTextSegmentHelper.InjectSegments(
            line,
            idx => map.TryGetValue(idx, out string? t) ? t : null);

        Assert.Equal(3, updated);
        Assert.Equal("<b>Yazar:</b><br><i>Tegmen G. Wallace<br>IGTO tamir birimi</i><br>", modified);
    }

    [Fact]
    public void ExtractAndInject_PreservesLeadingAndTrailingIndentation()
    {
        const string line = "\t  We were not able to warn the others. \r\n";

        var segments = RichTextSegmentHelper.ExtractSegments(line);
        Assert.Single(segments);
        Assert.Equal("We were not able to warn the others.", segments[0].Text);

        (int updated, string modified) = RichTextSegmentHelper.InjectSegments(
            line,
            idx => idx == 0 ? "Digerlerini\nuyaramadik." : null);

        Assert.Equal(1, updated);
        Assert.Equal("\t  Digerlerini uyaramadik. \r\n", modified);
    }
}
