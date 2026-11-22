using System;
using Microsoft.ML.OnnxRuntime;
using VelcoTranslate.Core.Caching;
using VelcoTranslate.Core.Translation;
using Xunit;

namespace VelcoTranslate.Tests;

public class OnnxCleanupTests
{
    [Fact(DisplayName = "OnnxSessionOptions_LegacyDirectMlSetting_MapsSafelyToCpu")]
    [Trait("Category", "Unit")]
    public void OnnxSessionOptions_LegacyDirectMlSetting_MapsSafelyToCpu()
    {
        var options = new SessionOptions();
        Exception? ex = Record.Exception(() => OnnxSessionOptions.Configure(options, "DirectML_Gpu"));
        Assert.Null(ex);
        Assert.InRange(options.IntraOpNumThreads, 1, 4);
    }

    [Fact(DisplayName = "OnnxSessionOptions_CpuLowAndHigh_ConfigureThreadsWithoutThrowing")]
    [Trait("Category", "Unit")]
    public void OnnxSessionOptions_CpuLowAndHigh_ConfigureThreadsWithoutThrowing()
    {
        var low = new SessionOptions();
        OnnxSessionOptions.Configure(low, "CpuLow");
        Assert.Equal(2, low.IntraOpNumThreads);

        var lowAlias = new SessionOptions();
        OnnxSessionOptions.Configure(lowAlias, "Cpu2");
        Assert.Equal(2, lowAlias.IntraOpNumThreads);

        var high = new SessionOptions();
        OnnxSessionOptions.Configure(high, "CpuHigh");
        Assert.InRange(high.IntraOpNumThreads, 2, 4);

        var highAlias = new SessionOptions();
        OnnxSessionOptions.Configure(highAlias, "Cpu4");
        Assert.InRange(highAlias.IntraOpNumThreads, 2, 4);
    }

    [Fact(DisplayName = "MarianTranslationProvider_InstantiatesCleanlyWithoutModels")]
    [Trait("Category", "Unit")]
    public void MarianTranslationProvider_InstantiatesCleanlyWithoutModels()
    {
        Exception? ex = Record.Exception(() => new MarianTranslationProvider());
        Assert.Null(ex);
    }
}
