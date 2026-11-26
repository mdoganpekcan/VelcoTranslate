using System.IO;
using System.IO.Compression;
using System.Text;
using VelcoTranslate.Core.Patching.Handlers;

namespace VelcoTranslate.Tests.Patching;

public class FrozenbyteHandlerTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "vt_fb_" + Guid.NewGuid().ToString("N"));

    public FrozenbyteHandlerTests() => Directory.CreateDirectory(_tempDir);
    public void Dispose() { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); }

    [Fact]
    public void DetectExtractAndInject_UpdatesFbzArchivePreservingOtherFiles()
    {
        string fbzPath = Path.Combine(_tempDir, "Data1.fbz");
        using (var zip = ZipFile.Open(fbzPath, ZipArchiveMode.Create))
        {
            var locEntry = zip.CreateEntry("data/locale/en/subtitles.txt");
            using (var sw = new StreamWriter(locEntry.Open(), Encoding.UTF8))
            {
                sw.WriteLine("// Comment line");
                sw.WriteLine("intro_01 = \"Stay alert, marine!\"");
                sw.WriteLine("intro_02 = \"Power is out.\"");
            }

            var other = zip.CreateEntry("data/textures/logo.bin", CompressionLevel.NoCompression);
            using var bw = other.Open();
            bw.Write(new byte[] { 1, 2, 3, 4 });
        }

        var handler = new FrozenbyteHandler();
        Assert.Equal("Frozenbyte (Shadowgrounds)", handler.EngineName);
        Assert.Equal(100, handler.Priority);

        var detect = handler.Detect(_tempDir);
        Assert.True(detect.IsDetected);
        Assert.Contains("Frozenbyte", detect.EngineName);
        Assert.Equal(2, detect.EstimatedEntries);
        Assert.Contains("Data1.fbz", detect.TargetFiles);

        var entries = handler.Extract(_tempDir);
        Assert.Equal(2, entries.Count);
        Assert.Equal("Stay alert, marine!", entries[0].SourceText);
        Assert.Equal("Power is out.", entries[1].SourceText);

        var translations = new Dictionary<string, string>
        {
            [entries[0].Key] = "Dikkatli ol, asker!",
            [entries[1].Key] = "Elektrik kesildi."
        };

        int injected = handler.Inject(_tempDir, translations);
        Assert.Equal(2, injected);

        // Verify archive integrity and untouched binary entry
        using var verifyZip = ZipFile.OpenRead(fbzPath);
        var updatedSub = verifyZip.GetEntry("data/locale/en/subtitles.txt");
        Assert.NotNull(updatedSub);
        using (var sr = new StreamReader(updatedSub!.Open(), Encoding.UTF8))
        {
            string content = sr.ReadToEnd();
            Assert.Contains("// Comment line", content);
            Assert.Contains("intro_01 = \"Dikkatli ol, asker!\"", content);
            Assert.Contains("intro_02 = \"Elektrik kesildi.\"", content);
        }

        var untouched = verifyZip.GetEntry("data/textures/logo.bin");
        Assert.NotNull(untouched);
        Assert.Equal(untouched!.Length, untouched.CompressedLength);
        using var ms = new MemoryStream();
        using var untouchedStream = untouched.Open();
        untouchedStream.CopyTo(ms);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, ms.ToArray());
    }

    [Fact]
    public void DetectExtractAndInject_SupportsLooseLocaleDirectory()
    {
        string localeDir = Path.Combine(_tempDir, "Data", "Locale", "EN");
        Directory.CreateDirectory(localeDir);
        string txtPath = Path.Combine(localeDir, "menu.txt");

        var utf8Bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        string original =
            "# Header comment\r\n" +
            "// Secondary comment\r\n" +
            "\r\n" +
            "menu_play = \"Play Game\"\r\n" +
            "menu_quit = Exit\r\n";
        File.WriteAllBytes(txtPath, utf8Bom.GetPreamble().Concat(utf8Bom.GetBytes(original)).ToArray());

        var handler = new FrozenbyteHandler();
        var detect = handler.Detect(_tempDir);
        Assert.True(detect.IsDetected);
        Assert.Equal(2, detect.EstimatedEntries);
        Assert.Single(detect.TargetFiles);

        var entries = handler.Extract(_tempDir);
        Assert.Equal(2, entries.Count);
        Assert.Equal("Play Game", entries[0].SourceText);
        Assert.Equal("Exit", entries[1].SourceText);

        var translations = new Dictionary<string, string>
        {
            [entries[0].Key] = "Oyunu Baslat",
            [entries[1].Key] = "Cikis"
        };

        int injected = handler.Inject(_tempDir, translations);
        Assert.Equal(2, injected);

        byte[] updatedBytes = File.ReadAllBytes(txtPath);
        Assert.Equal(0xEF, updatedBytes[0]);
        Assert.Equal(0xBB, updatedBytes[1]);
        Assert.Equal(0xBF, updatedBytes[2]);

        string updatedText = Encoding.UTF8.GetString(updatedBytes, 3, updatedBytes.Length - 3);
        Assert.Contains("\r\n", updatedText);
        Assert.Contains("# Header comment\r\n", updatedText);
        Assert.Contains("// Secondary comment\r\n", updatedText);
        Assert.Contains("menu_play = \"Oyunu Baslat\"\r\n", updatedText);
        Assert.Contains("menu_quit = Cikis\r\n", updatedText);
    }

    [Fact]
    public void ExtractAndInject_PreservesEscapedQuotesAndEscapeSequences()
    {
        string localeDir = Path.Combine(_tempDir, "data", "locale", "en");
        Directory.CreateDirectory(localeDir);
        string txtPath = Path.Combine(localeDir, "dialog.txt");

        string original =
            "line_01 = \"He said \\\"Stay back!\\\"\" // keep comment\n" +
            "line_02 = \"First line\\nSecond line\"\n";
        File.WriteAllText(txtPath, original, new UTF8Encoding(false));

        var handler = new FrozenbyteHandler();
        var entries = handler.Extract(_tempDir);
        Assert.Equal(2, entries.Count);
        Assert.Equal("He said \"Stay back!\"", entries[0].SourceText);
        Assert.Equal("First line\\nSecond line", entries[1].SourceText);

        var translations = new Dictionary<string, string>
        {
            [entries[0].Key] = "Dedi ki \"Geri dur!\"",
            [entries[1].Key] = "Birinci satir\\nIkinci satir"
        };

        int injected = handler.Inject(_tempDir, translations);
        Assert.Equal(2, injected);

        string updated = File.ReadAllText(txtPath, new UTF8Encoding(false));
        Assert.Equal(
            "line_01 = \"Dedi ki \\\"Geri dur!\\\"\" // keep comment\n" +
            "line_02 = \"Birinci satir\\nIkinci satir\"\n",
            updated);
    }

    [Fact]
    public void Inject_DoesNotRewriteArchiveWhenNoKeysMatch()
    {
        string fbzPath = Path.Combine(_tempDir, "Data1.fbz");
        using (var zip = ZipFile.Open(fbzPath, ZipArchiveMode.Create))
        {
            var locEntry = zip.CreateEntry("data/locale/en/subtitles.txt");
            using var sw = new StreamWriter(locEntry.Open(), new UTF8Encoding(false));
            sw.WriteLine("intro_01 = \"Stay alert!\"");
        }

        byte[] originalBytes = File.ReadAllBytes(fbzPath);
        DateTime fixedTime = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(fbzPath, fixedTime);

        var handler = new FrozenbyteHandler();
        int injected = handler.Inject(_tempDir, new Dictionary<string, string>
        {
            ["nonexistent::key"] = "Translated"
        });

        Assert.Equal(0, injected);
        Assert.Equal(fixedTime, File.GetLastWriteTimeUtc(fbzPath));
        Assert.Equal(originalBytes, File.ReadAllBytes(fbzPath));
    }

    [Fact]
    public void Detect_SkipsInvalidFbzAndVelcobakFilesGracefully()
    {
        File.WriteAllText(Path.Combine(_tempDir, "Corrupt.fbz"), "not a valid zip archive");
        File.WriteAllText(Path.Combine(_tempDir, "Data1.fbz.velcobak"), "backup file");

        string localeDir = Path.Combine(_tempDir, "data", "locale", "en");
        Directory.CreateDirectory(localeDir);
        File.WriteAllText(Path.Combine(localeDir, "subtitles.txt.velcobak"), "intro_01 = \"Backup\"");

        var handler = new FrozenbyteHandler();
        var detect = handler.Detect(_tempDir);

        Assert.False(detect.IsDetected);
        Assert.Empty(detect.TargetFiles);
    }

    [Fact]
    public void ExplicitFiles_ExtractsAndInjectsOnlySpecifiedArchive_AndRejectsTraversalOrCorruptArchive()
    {
        string fbz1 = Path.Combine(_tempDir, "Data1.fbz");
        using (var zip = ZipFile.Open(fbz1, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("data/locale/en/a.txt");
            using var sw = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            sw.WriteLine("k1 = \"One\"");
        }

        string fbz2 = Path.Combine(_tempDir, "Data2.fbz");
        using (var zip = ZipFile.Open(fbz2, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("data/locale/en/b.txt");
            using var sw = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            sw.WriteLine("k2 = \"Two\"");
        }

        string corruptFbz = Path.Combine(_tempDir, "Corrupt.fbz");
        File.WriteAllText(corruptFbz, "not a zip");

        var handler = new FrozenbyteHandler();

        var extracted = handler.Extract(_tempDir, new[] { "Data1.fbz" });
        Assert.Single(extracted);
        Assert.Equal("One", extracted[0].SourceText);
        Assert.Equal("Data1.fbz", extracted[0].RelativeFilePath);

        int injected = handler.Inject(
            _tempDir,
            new Dictionary<string, string> { [extracted[0].Key] = "Bir" },
            new[] { "Data1.fbz" });
        Assert.Equal(1, injected);

        // Path traversal must be rejected
        Assert.Throws<InvalidOperationException>(() => handler.Extract(_tempDir, new[] { "../outside.fbz" }));
        Assert.Throws<InvalidOperationException>(() =>
            handler.Inject(_tempDir, new Dictionary<string, string> { ["k"] = "v" }, new[] { "../outside.fbz" }));

        // Explicitly requested corrupt .fbz must throw InvalidDataException
        Assert.Throws<InvalidDataException>(() => handler.Extract(_tempDir, new[] { "Corrupt.fbz" }));
        Assert.Throws<InvalidDataException>(() =>
            handler.Inject(_tempDir, new Dictionary<string, string> { ["k"] = "v" }, new[] { "Corrupt.fbz" }));
    }

    [Fact]
    public void Inject_EscapesActualNewlinesAndTrailingBackslashes()
    {
        string localeDir = Path.Combine(_tempDir, "data", "locale", "en");
        Directory.CreateDirectory(localeDir);
        string txtPath = Path.Combine(localeDir, "edge.txt");

        string original =
            "quoted_nl = \"Line A\"\n" +
            "quoted_bs = \"Path\"\n" +
            "unquoted_nl = Plain\n";
        File.WriteAllText(txtPath, original, new UTF8Encoding(false));

        var handler = new FrozenbyteHandler();
        var entries = handler.Extract(_tempDir);
        Assert.Equal(3, entries.Count);

        var translations = new Dictionary<string, string>
        {
            [entries[0].Key] = "Satir 1\r\nSatir 2\nSatir 3",
            [entries[1].Key] = "Klasor\\",
            [entries[2].Key] = "Duz 1\nDuz 2"
        };

        int injected = handler.Inject(_tempDir, translations);
        Assert.Equal(3, injected);

        string updated = File.ReadAllText(txtPath, new UTF8Encoding(false));
        Assert.Equal(
            "quoted_nl = \"Satir 1\\nSatir 2\\nSatir 3\"\n" +
            "quoted_bs = \"Klasor\\\\\"\n" +
            "unquoted_nl = Duz 1\\nDuz 2\n",
            updated);

        // Round-trip extract confirms valid syntax and preserved values
        var reExtracted = handler.Extract(_tempDir);
        Assert.Equal(3, reExtracted.Count);
        Assert.Equal("Satir 1\\nSatir 2\\nSatir 3", reExtracted[0].SourceText);
        Assert.Equal("Klasor\\", reExtracted[1].SourceText);
        Assert.Equal("Duz 1\\nDuz 2", reExtracted[2].SourceText);
    }

    [Fact]
    public void ExtractAndInject_PreservesLatin1EncodingInsideFbzArchive()
    {
        string fbzPath = Path.Combine(_tempDir, "Latin1.fbz");
        string sourceLine = "msg_01 = \"Caf\u00E9 ouvert\"\n";
        byte[] latin1Bytes = Encoding.Latin1.GetBytes(sourceLine);

        using (var zip = ZipFile.Open(fbzPath, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("data/locale/en/subtitles.txt");
            using var stream = entry.Open();
            stream.Write(latin1Bytes, 0, latin1Bytes.Length);
        }

        var handler = new FrozenbyteHandler();
        var entries = handler.Extract(_tempDir);
        Assert.Single(entries);
        Assert.Equal("Caf\u00E9 ouvert", entries[0].SourceText);

        int injected = handler.Inject(_tempDir, new Dictionary<string, string>
        {
            [entries[0].Key] = "R\u00E9sum\u00E9"
        });
        Assert.Equal(1, injected);

        using var verifyZip = ZipFile.OpenRead(fbzPath);
        var updatedEntry = verifyZip.GetEntry("data/locale/en/subtitles.txt");
        Assert.NotNull(updatedEntry);
        using var ms = new MemoryStream();
        using (var stream = updatedEntry!.Open())
        {
            stream.CopyTo(ms);
        }

        byte[] expectedLatin1 = Encoding.Latin1.GetBytes("msg_01 = \"R\u00E9sum\u00E9\"\n");
        Assert.Equal(expectedLatin1, ms.ToArray());
    }

    [Fact]
    public void DetectAndExtract_SupportsPluralLocalesPath_AndSkipsMetadataAndBraceBlocks()
    {
        string fbzPath = Path.Combine(_tempDir, "Data1.fbz");
        using (var zip = ZipFile.Open(fbzPath, ZipArchiveMode.Create))
        {
            var cinematic = zip.CreateEntry("Data/Locales/en/cinematic_m1.txt");
            using (var sw = new StreamWriter(cinematic.Open(), Encoding.UTF8))
            {
                sw.WriteLine("cinematic_screen_intro_textarea_0_text_amount = 28");
                sw.WriteLine("cinematic_screen_intro_textarea_0_text_0_insert_time = 4000");
                sw.WriteLine("cinematic_screen_intro_textarea_0_text_0 = Celebrating mankind's achievement.");
            }

            var logs = zip.CreateEntry("Data/Locales/en/logs.txt");
            using (var sw = new StreamWriter(logs.Open(), Encoding.UTF8))
            {
                sw.WriteLine("log_entry_desc_mission01log1 = Facilities Inspected");
                sw.WriteLine("log_entry_type_mission01log1 = 0");
                sw.WriteLine("log_entry_style_mission01log1 = terminal");
                sw.WriteLine("log_entry_text_mission01log1");
                sw.WriteLine("{");
                sw.WriteLine("<img src=\"Data/GUI/logo.tga\" width=\"125\" height=\"125\">");
                sw.WriteLine("}");
            }
        }

        var handler = new FrozenbyteHandler();
        var detect = handler.Detect(_tempDir);
        Assert.True(detect.IsDetected);
        Assert.Equal(2, detect.EstimatedEntries);

        var entries = handler.Extract(_tempDir);
        Assert.Equal(2, entries.Count);
        Assert.Contains(entries, e => e.SourceText == "Celebrating mankind's achievement.");
        Assert.Contains(entries, e => e.SourceText == "Facilities Inspected");
    }

    [Fact]
    public void ExtractAndInject_TranslatesShadowgroundsPdaUpgradeAndCinematicBraceBlocks()
    {
        string fbzPath = Path.Combine(_tempDir, "Data2.fbz");
        using (var zip = ZipFile.Open(fbzPath, ZipArchiveMode.Create))
        {
            var logs = zip.CreateEntry("Data/Locales/en/logs.txt");
            using (var sw = new StreamWriter(logs.Open(), new UTF8Encoding(false)))
            {
                sw.WriteLine("log_entry_desc_mission01log1 = Facilities Inspected");
                sw.WriteLine("log_entry_type_mission01log1 = 0");
                sw.WriteLine("log_entry_style_mission01log1 = terminal");
                sw.WriteLine("log_entry_text_mission01log1");
                sw.WriteLine("{");
                sw.WriteLine("<header><img src=\"Data/GUI/Ingame/Terminals/logo_igto.tga\" width=\"125\" height=\"125\" align=\"left\">");
                sw.WriteLine("<b>Author:</b><br><i>Ltn G. Wallace<br>IGTO repair unit</i><br>");
                sw.WriteLine("<b>Date:</b><br><i>15 June 2096</i><br></header>");
                sw.WriteLine("<br><br><b>Facilities Inspected</b>");
                sw.WriteLine("<img src=\"Data/GUI/Ingame/Terminals/terminal-line.tga\" width=\"456\" height=\"5\" align=\"left\" nowarp=\"1\">");
                sw.WriteLine("IGTO General Paul Hagen has inspected all facilities on Ganymede.");
                sw.WriteLine("<br><br><br>");
                sw.WriteLine("}");
            }

            var upgrades = zip.CreateEntry("Data/Locales/en/upgrade_descriptions.txt");
            using (var sw = new StreamWriter(upgrades.Open(), new UTF8Encoding(false)))
            {
                sw.WriteLine("upgrade_weapon_desc_weapon_0");
                sw.WriteLine("{");
                sw.WriteLine("HP2 PISTOL");
                sw.WriteLine("_");
                sw.WriteLine("Wareng HP2 Pistols are designed for police and military use.");
                sw.WriteLine("}");
            }
        }

        var handler = new FrozenbyteHandler();
        var detect = handler.Detect(_tempDir);
        Assert.True(detect.IsDetected);

        var entries = handler.Extract(_tempDir);
        Assert.Contains(entries, e => e.SourceText == "Facilities Inspected");
        Assert.Contains(entries, e => e.SourceText == "Author:");
        Assert.Contains(entries, e => e.SourceText == "Ltn G. Wallace");
        Assert.Contains(entries, e => e.SourceText == "IGTO repair unit");
        Assert.Contains(entries, e => e.SourceText == "Date:");
        Assert.Contains(entries, e => e.SourceText == "15 June 2096");
        Assert.Contains(entries, e => e.SourceText == "IGTO General Paul Hagen has inspected all facilities on Ganymede.");
        Assert.Contains(entries, e => e.SourceText == "HP2 PISTOL");
        Assert.Contains(entries, e => e.SourceText == "Wareng HP2 Pistols are designed for police and military use.");
        Assert.DoesNotContain(entries, e => e.SourceText == "_");
        Assert.DoesNotContain(entries, e => e.SourceText.Contains("logo_igto.tga"));

        var translations = entries.ToDictionary(
            e => e.Key,
            e => e.SourceText switch
            {
                "Author:" => "Yazar:",
                "Ltn G. Wallace" => "Tegmen G. Wallace",
                "IGTO repair unit" => "IGTO tamir birimi",
                "Date:" => "Tarih:",
                "15 June 2096" => "15 Haziran 2096",
                "Facilities Inspected" => "Denetlenen Tesisler",
                "IGTO General Paul Hagen has inspected all facilities on Ganymede." => "IGTO Generali Paul Hagen Ganymede tesislerini denetledi.",
                "HP2 PISTOL" => "HP2 TABANCA",
                "Wareng HP2 Pistols are designed for police and military use." => "Wareng HP2 Tabancalar polis ve askeri kullanim icindir.",
                _ => e.SourceText
            });

        int injected = handler.Inject(_tempDir, translations);
        Assert.Equal(entries.Count, injected);

        using var verifyZip = ZipFile.OpenRead(fbzPath);
        using var logsReader = new StreamReader(verifyZip.GetEntry("Data/Locales/en/logs.txt")!.Open(), Encoding.UTF8);
        string updatedLogs = logsReader.ReadToEnd();
        Assert.Contains("<header><img src=\"Data/GUI/Ingame/Terminals/logo_igto.tga\" width=\"125\" height=\"125\" align=\"left\">", updatedLogs);
        Assert.Contains("<b>Yazar:</b><br><i>Tegmen G. Wallace<br>IGTO tamir birimi</i><br>", updatedLogs);
        Assert.Contains("<b>Tarih:</b><br><i>15 Haziran 2096</i><br></header>", updatedLogs);
        Assert.Contains("<br><br><b>Denetlenen Tesisler</b>", updatedLogs);
        Assert.Contains("IGTO Generali Paul Hagen Ganymede tesislerini denetledi.", updatedLogs);

        using var upgradesReader = new StreamReader(verifyZip.GetEntry("Data/Locales/en/upgrade_descriptions.txt")!.Open(), Encoding.UTF8);
        string updatedUpgrades = upgradesReader.ReadToEnd();
        Assert.Contains("HP2 TABANCA", updatedUpgrades);
        Assert.Contains("\n_\n", updatedUpgrades.Replace("\r\n", "\n"));
        Assert.Contains("Wareng HP2 Tabancalar polis ve askeri kullanim icindir.", updatedUpgrades);
    }
}
