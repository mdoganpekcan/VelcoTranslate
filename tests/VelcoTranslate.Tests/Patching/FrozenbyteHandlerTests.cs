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
        using var ms = new MemoryStream();
        untouched!.Open().CopyTo(ms);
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
}
