using System.IO;
using System.Text;
using System.Xml;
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
    public void JsonHandler_DottedAndNestedKeysDoNotCollide()
    {
        string path = Path.Combine(_tempDir, "collision.json");
        File.WriteAllText(path, """{"menu.play":"Flat Play","menu":{"play":"Nested Play"},"a/b~c":"Special"}""");

        var handler = new GenericTextHandler();
        var entries = handler.Extract(_tempDir, new[] { "collision.json" });

        Assert.Equal(3, entries.Count);
        Assert.Equal(3, entries.Select(e => e.Key).Distinct().Count());

        var map = entries.ToDictionary(
            e => e.Key,
            e => e.SourceText switch
            {
                "Flat Play" => "Düz Oyna",
                "Nested Play" => "İç Oyna",
                _ => "Özel"
            });

        int updated = handler.Inject(_tempDir, map, new[] { "collision.json" });
        Assert.Equal(3, updated);

        string result = File.ReadAllText(path);
        Assert.Contains("\"menu.play\": \"Düz Oyna\"", result);
        Assert.Contains("\"play\": \"İç Oyna\"", result);
        Assert.Contains("\"a/b~c\": \"Özel\"", result);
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
    public void PoHandler_MultilineMsgIdAndUntouchedEmptyHeader()
    {
        string path = Path.Combine(_tempDir, "multi.po");
        string poContent =
            "msgid \"\"\n" +
            "msgstr \"\"\n" +
            "\"Content-Type: text/plain; charset=UTF-8\\n\"\n" +
            "\n" +
            "msgid \"\"\n" +
            "\"Hello \"\n" +
            "\"World\"\n" +
            "msgstr \"\"\n";
        File.WriteAllText(path, poContent);

        var handler = new GenericTextHandler();
        var entries = handler.Extract(_tempDir, new[] { "multi.po" });

        Assert.Single(entries);
        Assert.Equal("Hello World", entries[0].SourceText);

        int updated = handler.Inject(
            _tempDir,
            new Dictionary<string, string> { [entries[0].Key] = "Merhaba Dünya" },
            new[] { "multi.po" });

        Assert.Equal(1, updated);
        string result = File.ReadAllText(path);
        Assert.Contains("\"Content-Type: text/plain; charset=UTF-8\\n\"", result);
        Assert.Contains("msgstr \"Merhaba Dünya\"", result);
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
    public void EncodingHelper_PreservesUtf8BomAndUtf16BeBom()
    {
        var utf8Bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        byte[] utf8Bytes = utf8Bom.GetPreamble().Concat(utf8Bom.GetBytes("Hello\n")).ToArray();
        var decodedUtf8 = EncodingHelper.DecodeBytes(utf8Bytes);
        byte[] reencodedUtf8 = EncodingHelper.EncodeBytes(decodedUtf8.Content, decodedUtf8.Encoding);
        Assert.Equal(0xEF, reencodedUtf8[0]);
        Assert.Equal(0xBB, reencodedUtf8[1]);
        Assert.Equal(0xBF, reencodedUtf8[2]);
        Assert.Equal("\n", decodedUtf8.NewLine);

        var utf16Be = new UnicodeEncoding(bigEndian: true, byteOrderMark: true);
        byte[] utf16BeBytes = utf16Be.GetPreamble().Concat(utf16Be.GetBytes("Merhaba\r\n")).ToArray();
        var decodedBe = EncodingHelper.DecodeBytes(utf16BeBytes);
        byte[] reencodedBe = EncodingHelper.EncodeBytes(decodedBe.Content, decodedBe.Encoding);
        Assert.Equal(0xFE, reencodedBe[0]);
        Assert.Equal(0xFF, reencodedBe[1]);
        Assert.Equal("\r\n", decodedBe.NewLine);
        Assert.Equal("Merhaba\r\n", decodedBe.Content);
    }

    [Fact]
    public void TxtHandler_PreservesHashAndSemicolonComments()
    {
        string path = Path.Combine(_tempDir, "notes.txt");
        File.WriteAllText(path, "# Header comment\n; Another comment\ntitle=Play\n");

        var handler = new GenericTextHandler();
        var entries = handler.Extract(_tempDir, new[] { "notes.txt" });

        Assert.Single(entries);
        Assert.Equal("Play", entries[0].SourceText);

        int updated = handler.Inject(
            _tempDir,
            new Dictionary<string, string> { [entries[0].Key] = "Oyna" },
            new[] { "notes.txt" });

        Assert.Equal(1, updated);
        string result = File.ReadAllText(path);
        Assert.Contains("# Header comment\n", result);
        Assert.Contains("; Another comment\n", result);
        Assert.Contains("title=Oyna\n", result);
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
    public void XmlHandler_PreservesCDataAndRejectsDtd()
    {
        string cdataPath = Path.Combine(_tempDir, "cdata.xml");
        File.WriteAllText(cdataPath, "<strings><item><![CDATA[<b>Hello</b>]]></item></strings>\n");

        var handler = new GenericTextHandler();
        var entries = handler.Extract(_tempDir, new[] { "cdata.xml" });
        Assert.Single(entries);
        Assert.Equal("<b>Hello</b>", entries[0].SourceText);

        int updated = handler.Inject(
            _tempDir,
            new Dictionary<string, string> { [entries[0].Key] = "<b>Merhaba</b>" },
            new[] { "cdata.xml" });

        Assert.Equal(1, updated);
        string cdataResult = File.ReadAllText(cdataPath);
        Assert.Contains("<![CDATA[<b>Merhaba</b>]]>", cdataResult);

        string dtdPath = Path.Combine(_tempDir, "dtd.xml");
        File.WriteAllText(dtdPath, "<!DOCTYPE foo [<!ENTITY xxe \"secret\">]><root><item>&xxe;</item></root>");

        var ex = Assert.Throws<InvalidDataException>(() => handler.Extract(_tempDir, new[] { "dtd.xml" }));
        Assert.Contains("dtd.xml", ex.Message);
        Assert.IsType<XmlException>(ex.InnerException);
    }

    [Fact]
    public void GenericTextHandler_SkipsMalformedJsonInDirectoryScanAndWrapsExplicitErrors()
    {
        string locDir = Path.Combine(_tempDir, "Localization");
        Directory.CreateDirectory(locDir);
        File.WriteAllText(Path.Combine(locDir, "good.json"), """{"play":"Play"}""");
        File.WriteAllText(Path.Combine(locDir, "broken.json"), """{ "play": """);

        var handler = new GenericTextHandler();

        var detection = handler.Detect(_tempDir);
        Assert.True(detection.IsDetected);
        Assert.Single(detection.TargetFiles);
        Assert.Equal("Localization/good.json", detection.TargetFiles[0]);
        Assert.Equal(1, detection.EstimatedEntries);

        var entries = handler.Extract(_tempDir);
        Assert.Single(entries);
        Assert.Equal("Localization/good.json", entries[0].RelativeFilePath);

        var ex = Assert.Throws<InvalidDataException>(() => handler.Extract(_tempDir, new[] { "Localization/broken.json" }));
        Assert.Contains("broken.json", ex.Message);
    }

    [Fact]
    public void GenericTextHandler_DeduplicatesExplicitFilesAndReturnsZeroWhenNoKeysMatch()
    {
        string path = Path.Combine(_tempDir, "en.json");
        string original = """{"play":"Play"}""";
        File.WriteAllText(path, original);

        var handler = new GenericTextHandler();
        var entries = handler.Extract(_tempDir, new[] { "en.json", "./en.json", ".\\en.json" });
        Assert.Single(entries);

        int updated = handler.Inject(_tempDir, new Dictionary<string, string> { ["nonexistent::key"] = "Nope" }, new[] { "en.json" });
        Assert.Equal(0, updated);
        Assert.Equal(original, File.ReadAllText(path));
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

    [Fact]
    public void EncodingHelper_TransliteratesNonLatin1TurkishCharsWithoutQuestionMarks()
    {
        string path = Path.Combine(_tempDir, "latin1.txt");
        // Seed with a Latin-1 byte sequence (0xE9 = 'é') that is invalid UTF-8 so Latin-1 is detected.
        byte[] latin1Original = Encoding.Latin1.GetBytes("title=Caf\u00E9 Menu\n");
        File.WriteAllBytes(path, latin1Original);

        var handler = new GenericTextHandler();
        var entries = handler.Extract(_tempDir, new[] { "latin1.txt" });
        Assert.Single(entries);

        var translations = new Dictionary<string, string>
        {
            [entries[0].Key] = "Çağrı Işık Şehir Özür İğne ĞŞ"
        };

        int updated = handler.Inject(_tempDir, translations, new[] { "latin1.txt" });
        Assert.Equal(1, updated);

        byte[] writtenBytes = File.ReadAllBytes(path);
        string decoded = Encoding.Latin1.GetString(writtenBytes);
        Assert.DoesNotContain('?', decoded);
        Assert.Contains("title=Çagri Isik Sehir Özür Igne GS", decoded);
    }

    [Fact]
    public void GenericTextHandler_SkipsDuplicateKeyJsonInDirectoryScan()
    {
        string locDir = Path.Combine(_tempDir, "Localization");
        Directory.CreateDirectory(locDir);
        File.WriteAllText(Path.Combine(locDir, "valid.json"), """{"play":"Play"}""");
        File.WriteAllText(Path.Combine(locDir, "dup.json"), """{"play":"Play","play":"Play Again"}""");

        var handler = new GenericTextHandler();
        var detection = handler.Detect(_tempDir);

        Assert.True(detection.IsDetected);
        Assert.Single(detection.TargetFiles);
        Assert.Equal("Localization/valid.json", detection.TargetFiles[0]);

        var entries = handler.Extract(_tempDir);
        Assert.Single(entries);
        Assert.Equal("Localization/valid.json", entries[0].RelativeFilePath);

        Assert.Throws<InvalidDataException>(() => handler.Extract(_tempDir, new[] { "Localization/dup.json" }));
    }

    [Fact]
    public void GenericTextHandler_SkipsNonLocalizationTextFilesAndNumericOnlyLines()
    {
        File.WriteAllText(Path.Combine(_tempDir, "README.txt"), "Welcome to the game readme\n");
        File.WriteAllText(Path.Combine(_tempDir, "steam_appid.txt"), "123456\n");
        File.WriteAllText(Path.Combine(_tempDir, "license.txt"), "MIT License\n");
        File.WriteAllText(Path.Combine(_tempDir, "dialogue.txt"), "12345\nversion=42\ngreeting=Hello Hero\n");

        var handler = new GenericTextHandler();
        var detection = handler.Detect(_tempDir);

        Assert.True(detection.IsDetected);
        Assert.Single(detection.TargetFiles);
        Assert.Equal("dialogue.txt", detection.TargetFiles[0]);
        Assert.Equal(1, detection.EstimatedEntries);

        var entries = handler.Extract(_tempDir);
        Assert.Single(entries);
        Assert.Equal("Hello Hero", entries[0].SourceText);
    }

    [Fact]
    public void GenericTextHandler_SkipsConfigAndProfileDirectoriesDuringAutoScan()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, "Config"));
        Directory.CreateDirectory(Path.Combine(_tempDir, "Profiles", "Default", "Config"));
        File.WriteAllText(Path.Combine(_tempDir, "Config", "options.txt"), "screen_width = 1920\nfullscreen = true\n");
        File.WriteAllText(Path.Combine(_tempDir, "Config", "keybinds.txt"), "move_up = w\n");
        File.WriteAllText(Path.Combine(_tempDir, "Profiles", "Default", "Config", "keybinds.txt"), "move_up = w\n");
        File.WriteAllText(Path.Combine(_tempDir, "ReadMe_patch102.txt"), "Patch notes\n");

        var handler = new GenericTextHandler();
        var detection = handler.Detect(_tempDir);

        Assert.False(detection.IsDetected);
        Assert.Empty(detection.TargetFiles);
    }

    [Fact]
    public void GenericTextHandler_ExcludesUnityUnrealLegalAndWebView2Files_WhileDetectingLocalizationFiles()
    {
        // Unity runtime / addressables metadata (must NOT be auto-detected)
        string unityDataDir = Path.Combine(_tempDir, "SonsOfTheForest_Data");
        string aaDir = Path.Combine(unityDataDir, "StreamingAssets", "aa");
        Directory.CreateDirectory(aaDir);
        File.WriteAllText(Path.Combine(unityDataDir, "ScriptingAssemblies.json"), """{"names":["Assembly-CSharp.dll"]}""");
        File.WriteAllText(Path.Combine(unityDataDir, "RuntimeInitializeOnLoads.json"), """{"root":[{"method":"Init"}]}""");
        File.WriteAllText(Path.Combine(aaDir, "catalog.json"), """{"m_LocatorId":"AddressablesMainContentCatalog"}""");

        // Unreal manifest & legal files (must NOT be auto-detected)
        File.WriteAllText(Path.Combine(_tempDir, "Manifest_UFSFiles_Win64.txt"), "Game/Content/Paks/pakchunk0.pak\t2025-01-01\n");
        string legalDir = Path.Combine(_tempDir, "Content", "Legal", "PrivacyPolicy");
        Directory.CreateDirectory(legalDir);
        File.WriteAllText(Path.Combine(legalDir, "PrivacyPolicy_en.txt"), "title=Privacy Policy\n");

        // WebView2 runtime JSONs (must NOT be auto-detected even inside locales/ folder)
        string webViewDir = Path.Combine(_tempDir, "Launcher", "service", "Microsoft_WebView2_FixedVersionRuntime", "locales");
        Directory.CreateDirectory(webViewDir);
        File.WriteAllText(Path.Combine(webViewDir, "en.json"), """{"browser":"Edge"}""");

        // Saved / Plugins / Engine localization files (must NOT be auto-detected)
        string savedDir = Path.Combine(_tempDir, "Saved", "Localization");
        string pluginsDir = Path.Combine(_tempDir, "Plugins", "SomePlugin", "Localization");
        string engineDir = Path.Combine(_tempDir, "Engine", "Content", "Localization");
        Directory.CreateDirectory(savedDir);
        Directory.CreateDirectory(pluginsDir);
        Directory.CreateDirectory(engineDir);
        File.WriteAllText(Path.Combine(savedDir, "en.json"), """{"k":"Saved"}""");
        File.WriteAllText(Path.Combine(pluginsDir, "en.json"), """{"k":"Plugin"}""");
        File.WriteAllText(Path.Combine(engineDir, "en.json"), """{"k":"Engine"}""");

        // Genuine localization files (MUST be auto-detected)
        string locDir = Path.Combine(_tempDir, "Localization");
        Directory.CreateDirectory(locDir);
        File.WriteAllText(Path.Combine(locDir, "en.json"), """{"play":"Play Game"}""");
        File.WriteAllText(Path.Combine(_tempDir, "en.po"), "msgid \"Start\"\nmsgstr \"\"\n");

        var handler = new GenericTextHandler();
        var detection = handler.Detect(_tempDir);

        Assert.True(detection.IsDetected);
        Assert.Equal(2, detection.TargetFiles.Count);
        Assert.Contains("Localization/en.json", detection.TargetFiles);
        Assert.Contains("en.po", detection.TargetFiles);

        // Explicit manual file selection must still work on any supported file inside the game directory.
        var explicitEntries = handler.Extract(_tempDir, new[] { "SonsOfTheForest_Data/ScriptingAssemblies.json" });
        Assert.Single(explicitEntries);
        Assert.Equal("Assembly-CSharp.dll", explicitEntries[0].SourceText);
    }

    [Fact]
    public void XmlHandler_ExtractsAndInjectsMixedContentRichText()
    {
        string path = Path.Combine(_tempDir, "mixed.xml");
        File.WriteAllText(path, "<strings><p>Hello <b>Marine</b>, welcome!</p></strings>\n");

        var handler = new GenericTextHandler();
        var entries = handler.Extract(_tempDir, new[] { "mixed.xml" });
        Assert.Equal(3, entries.Count);
        Assert.Contains(entries, e => e.SourceText == "Hello");
        Assert.Contains(entries, e => e.SourceText == "Marine");
        Assert.Contains(entries, e => e.SourceText == ", welcome!");

        var map = entries.ToDictionary(
            e => e.Key,
            e => e.SourceText switch
            {
                "Hello" => "Merhaba",
                "Marine" => "Asker",
                ", welcome!" => ", hoş geldin!",
                _ => e.SourceText
            });

        int updated = handler.Inject(_tempDir, map, new[] { "mixed.xml" });
        Assert.Equal(3, updated);

        string result = File.ReadAllText(path);
        Assert.Contains("<p>Merhaba <b>Asker</b>, hoş geldin!</p>", result);
    }

    [Fact]
    public void TxtHandler_ProtectsHtmlAttributesAndBracesInRichTextBlocks()
    {
        string path = Path.Combine(_tempDir, "rich.txt");
        File.WriteAllText(
            path,
            "entry_01\n{\n<img src=\"logo.tga\" width=\"125\">\n<b>Title</b>\n}\n");

        var handler = new GenericTextHandler();
        var entries = handler.Extract(_tempDir, new[] { "rich.txt" });

        Assert.Single(entries);
        Assert.Equal("Title", entries[0].SourceText);

        int updated = handler.Inject(
            _tempDir,
            new Dictionary<string, string> { [entries[0].Key] = "Başlık" },
            new[] { "rich.txt" });

        Assert.Equal(1, updated);
        string result = File.ReadAllText(path);
        Assert.Equal("entry_01\n{\n<img src=\"logo.tga\" width=\"125\">\n<b>Başlık</b>\n}\n", result);
    }
}
