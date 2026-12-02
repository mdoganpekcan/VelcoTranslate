using System.Collections.Generic;
using VelcoTranslate.Core.Caching;
using VelcoTranslate.Core.Interop;
using VelcoTranslate.Core.Models;
using Xunit;

namespace VelcoTranslate.Tests;

public class MultiRoiTests
{
    [Fact]
    public void GameProfileManager_PreservesSecondaryRoi_OnDuplicateAndSanitizedExport()
    {
        var source = new GameProfile
        {
            Id = "p1",
            GameName = "Test Game",
            EnableSecondaryRoi = true,
            SecondaryRoiTopPercent = 5.0,
            SecondaryRoiBottomPercent = 20.0,
            SecondaryRoiLeftPercent = 15.0,
            SecondaryRoiRightPercent = 85.0,
            SecondaryRegion = new SubtitleRegion(288, 54, 1344, 162),
            GeminiApiKey = "secret-key"
        };

        var copy = GameProfileManager.CreateSanitizedExportCopy(source);
        Assert.Equal(string.Empty, copy.GeminiApiKey);
        Assert.True(copy.EnableSecondaryRoi);
        Assert.Equal(source.SecondaryRegion, copy.SecondaryRegion);
        Assert.Equal(5.0, copy.SecondaryRoiTopPercent);

        var dup = GameProfileManager.DuplicateProfile(source, "Test Game Copy", new List<GameProfile> { source });
        Assert.True(dup.EnableSecondaryRoi);
        Assert.Equal(source.SecondaryRegion, dup.SecondaryRegion);
    }

    [Fact]
    public void VirtualScreenMapper_MapsSecondaryRegionRelativeToWindow()
    {
        var relative = new SubtitleRegion(100, 40, 600, 120);
        var mapped = VirtualScreenMapper.ToEffectiveAbsoluteRegion(
            relative,
            isWindowTracked: true,
            windowLeft: 200,
            windowTop: 100,
            windowWidth: 1920,
            windowHeight: 1080);

        Assert.Equal(300, mapped.X);
        Assert.Equal(140, mapped.Y);
        Assert.Equal(600, mapped.Width);
        Assert.Equal(120, mapped.Height);
        Assert.True(mapped.IsValid);
    }
}
