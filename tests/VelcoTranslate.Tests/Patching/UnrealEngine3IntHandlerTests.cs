using System.IO;
using System.Text;
using VelcoTranslate.Core.Patching;
using VelcoTranslate.Core.Patching.Handlers;

namespace VelcoTranslate.Tests.Patching;

public class UnrealEngine3IntHandlerTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "vt_ue3_" + Guid.NewGuid().ToString("N"));

    public UnrealEngine3IntHandlerTests() => Directory.CreateDirectory(_tempDir);
    public void Dispose() { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); }

    [Fact]
    public void DetectExtractInject_PreservesUtf16LeBomAndSkipsTechnicalSections()
    {
        string intDir = Path.Combine(_tempDir, "OLGame", "Localization", "INT");
        Directory.CreateDirectory(intDir);

        string subPath = Path.Combine(intDir, "OLSubtitles.int");
        string editorPath = Path.Combine(intDir, "oleditor.int");

        var utf16Bom = new UnicodeEncoding(bigEndian: false, byteOrderMark: true);
        string content = string.Join("\r\n",
            "[FontLib]",
            "FontLib=OLFonts.fonts_en",
            "[Fonts]",
            "NormalFont=Arial",
            "[Script]",
            "VO_01=You can't fight them. Press {OLA_Run} to run.\\nHide now!",
            "VO_02=Please.",
            "NumericMeta=42",
            "AssetRef=OLFrontEnd.udk_ime",
            "");

        File.WriteAllBytes(subPath, utf16Bom.GetPreamble().Concat(utf16Bom.GetBytes(content)).ToArray());
        File.WriteAllText(editorPath, "[Editor]\nTitle=Editor Tool\n");

        var handler = new UnrealEngine3IntHandler();
        var detection = handler.Detect(_tempDir);

        Assert.True(detection.IsDetected);
        Assert.Single(detection.TargetFiles);
        Assert.Equal("OLGame/Localization/INT/OLSubtitles.int", detection.TargetFiles[0]);
        Assert.Equal(2, detection.EstimatedEntries);

        var entries = handler.Extract(_tempDir);
        Assert.Equal(2, entries.Count);
        Assert.Equal("You can't fight them. Press {OLA_Run} to run.\\nHide now!", entries[0].SourceText);
        Assert.Equal("Please.", entries[1].SourceText);

        var map = new Dictionary<string, string>
        {
            [entries[0].Key] = "Onlarla savaşamazsın. Koşmak için {OLA_Run} tuşuna bas.\\nŞimdi saklan!",
            [entries[1].Key] = "Lütfen."
        };

        int injected = handler.Inject(_tempDir, map);
        Assert.Equal(2, injected);

        byte[] raw = File.ReadAllBytes(subPath);
        Assert.Equal(0xFF, raw[0]);
        Assert.Equal(0xFE, raw[1]);

        var decoded = EncodingHelper.DecodeBytes(raw);
        Assert.Equal("\r\n", decoded.NewLine);
        Assert.Contains("FontLib=OLFonts.fonts_en", decoded.Content);
        Assert.Contains("NormalFont=Arial", decoded.Content);
        Assert.Contains("VO_01=Onlarla savaşamazsın. Koşmak için {OLA_Run} tuşuna bas.\\nŞimdi saklan!", decoded.Content);
        Assert.Contains("VO_02=Lütfen.", decoded.Content);
        Assert.Contains("AssetRef=OLFrontEnd.udk_ime", decoded.Content);
    }

    [Fact]
    public void Detect_SkipsEngineLocalizationFolder()
    {
        string engineIntDir = Path.Combine(_tempDir, "Engine", "Localization", "INT");
        Directory.CreateDirectory(engineIntDir);
        File.WriteAllText(Path.Combine(engineIntDir, "Launch.int"), "[General]\nStart=Start\n");

        var detection = new UnrealEngine3IntHandler().Detect(_tempDir);
        Assert.False(detection.IsDetected);
    }
}
