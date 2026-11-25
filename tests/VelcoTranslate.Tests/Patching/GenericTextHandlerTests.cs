using System.IO;
using System.Text;
using VelcoTranslate.Core.Patching;
using VelcoTranslate.Core.Patching.Handlers;

namespace VelcoTranslate.Tests.Patching;

public class GenericTextHandlerTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "vt_gen_" + Guid.NewGuid().ToString("N"));

    public GenericTextHandlerTests() => Directory.CreateDirectory(_tempDir);
    public void Dispose() { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); }

    [Fact]
    public void JsonHandler_ExtractsAndInjectsNestedStrings()
    {
        string path = Path.Combine(_tempDir, "en.json");
        File.WriteAllText(path, """{"menu":{"play":"Play","exit":"Exit"},"ver":1}""");

        var handler = new GenericTextHandler();
        var entries = handler.Extract(_tempDir, new[] { "en.json" });
        Assert.Equal(2, entries.Count);

        var map = entries.ToDictionary(e => e.Key, e => e.SourceText == "Play" ? "Oyna" : "Çıkış");
        int updated = handler.Inject(_tempDir, map, new[] { "en.json" });

        Assert.Equal(2, updated);
        string result = File.ReadAllText(path);
        Assert.Contains("Oyna", result);
        Assert.Contains("\"ver\": 1", result);
    }

    [Fact]
    public void PoHandler_ExtractsAndInjectsMsgStr()
    {
        string path = Path.Combine(_tempDir, "game.po");
        File.WriteAllText(path, "msgid \"New Game\"\nmsgstr \"\"\n");

        var handler = new GenericTextHandler();
        var entries = handler.Extract(_tempDir, new[] { "game.po" });
        Assert.Single(entries);

        handler.Inject(_tempDir, new Dictionary<string, string> { [entries[0].Key] = "Yeni Oyun" }, new[] { "game.po" });
        Assert.Contains("msgstr \"Yeni Oyun\"", File.ReadAllText(path));
    }

    [Fact]
    public void EncodingHelper_PreservesUtf16LeBomAndCrLf()
    {
        string path = Path.Combine(_tempDir, "legacy.txt");
        var utf16Bom = new UnicodeEncoding(bigEndian: false, byteOrderMark: true);
        File.WriteAllBytes(path, utf16Bom.GetPreamble().Concat(utf16Bom.GetBytes("title=Hello\r\nexit=Quit\r\n")).ToArray());

        var handler = new GenericTextHandler();
        var entries = handler.Extract(_tempDir, new[] { "legacy.txt" });
        var map = entries.ToDictionary(e => e.Key, e => "TR_" + e.SourceText);
        handler.Inject(_tempDir, map, new[] { "legacy.txt" });

        byte[] raw = File.ReadAllBytes(path);
        Assert.Equal(0xFF, raw[0]);
        Assert.Equal(0xFE, raw[1]);
        var decoded = EncodingHelper.DecodeBytes(raw);
        Assert.Equal("\r\n", decoded.NewLine);
        Assert.Contains("title=TR_Hello\r\n", decoded.Content);
    }

    [Fact]
    public void CsvHandler_ExtractsAndInjectsRfc4180QuotedFields()
    {
        string path = Path.Combine(_tempDir, "strings.csv");
        File.WriteAllText(path, "id,text\r\nmenu_play,\"Play, Now\"\r\nmenu_exit,\"Exit \"\"Game\"\"\"\r\n");

        var handler = new GenericTextHandler();
        var entries = handler.Extract(_tempDir, new[] { "strings.csv" });
        Assert.Equal(2, entries.Count);
        Assert.Equal("Play, Now", entries[0].SourceText);
        Assert.Equal("Exit \"Game\"", entries[1].SourceText);

        var map = new Dictionary<string, string>
        {
            [entries[0].Key] = "Oyna, Şimdi",
            [entries[1].Key] = "Çıkış \"Oyun\""
        };
        int updated = handler.Inject(_tempDir, map, new[] { "strings.csv" });

        Assert.Equal(2, updated);
        string result = File.ReadAllText(path);
        Assert.Contains("id,text\r\n", result);
        Assert.Contains("menu_play,\"Oyna, Şimdi\"\r\n", result);
        Assert.Contains("menu_exit,\"Çıkış \"\"Oyun\"\"\"\r\n", result);
    }

    [Fact]
    public void XmlHandler_ExtractsAndInjectsLeafTextNodes()
    {
        string path = Path.Combine(_tempDir, "loc.xml");
        File.WriteAllText(path, "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<strings>\n  <item id=\"1\">Start Game</item>\n  <item id=\"2\">Options</item>\n</strings>\n");

        var handler = new GenericTextHandler();
        var entries = handler.Extract(_tempDir, new[] { "loc.xml" });
        Assert.Equal(2, entries.Count);

        var map = entries.ToDictionary(e => e.Key, e => e.SourceText == "Start Game" ? "Oyunu Başlat" : "Ayarlar");
        int updated = handler.Inject(_tempDir, map, new[] { "loc.xml" });

        Assert.Equal(2, updated);
        string result = File.ReadAllText(path);
        Assert.Contains("<item id=\"1\">Oyunu Başlat</item>", result);
        Assert.Contains("<item id=\"2\">Ayarlar</item>", result);
    }

    [Fact]
    public void GenericTextHandler_RejectsPathTraversalInExplicitFiles()
    {
        var handler = new GenericTextHandler();
        Assert.Throws<InvalidOperationException>(() => handler.Extract(_tempDir, new[] { "..\\outside.txt" }));
        Assert.Throws<InvalidOperationException>(() =>
            handler.Inject(_tempDir, new Dictionary<string, string>(), new[] { "../outside.json" }));
    }

    [Fact]
    public void EncodingHelper_FallsBackToLatin1ForInvalidUtf8Bytes()
    {
        byte[] raw = { 0x43, 0x61, 0x66, 0xE9 }; // "Café" in Latin-1 (invalid UTF-8)
        var decoded = EncodingHelper.DecodeBytes(raw);

        Assert.Equal(Encoding.Latin1.CodePage, decoded.Encoding.CodePage);
        Assert.Equal("Café", decoded.Content);
        Assert.Equal(raw, EncodingHelper.EncodeBytes(decoded.Content, decoded.Encoding));
    }

    [Fact]
    public void Detect_FindsSupportedFilesAndSkipsBackups()
    {
        File.WriteAllText(Path.Combine(_tempDir, "en.json"), """{"k":"Hello"}""");
        File.WriteAllText(Path.Combine(_tempDir, "en.json.velcobak"), """{"k":"Hello"}""");
        File.WriteAllText(Path.Combine(_tempDir, ".velcopatch_manifest.json"), """{"k":"Ignore"}""");

        var handler = new GenericTextHandler();
        var detection = handler.Detect(_tempDir);

        Assert.True(detection.IsDetected);
        Assert.Equal("Generic Text", detection.EngineName);
        Assert.Single(detection.TargetFiles);
        Assert.Equal("en.json", detection.TargetFiles[0]);
        Assert.Equal(1, detection.EstimatedEntries);
    }
}
