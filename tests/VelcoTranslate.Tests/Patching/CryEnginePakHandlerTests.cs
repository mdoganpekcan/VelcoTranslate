using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using VelcoTranslate.Core.Patching.Handlers;

namespace VelcoTranslate.Tests.Patching;

public class CryEnginePakHandlerTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "vt_cry_" + Guid.NewGuid().ToString("N"));

    public CryEnginePakHandlerTests() => Directory.CreateDirectory(_tempDir);
    public void Dispose() { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); }

    [Fact]
    public void DetectExtractAndInject_HandlesCryXmlBWorkbookAndFlatDialogTables_PreservingUntouchedEntries()
    {
        string localizedDir = Path.Combine(_tempDir, "Game", "Localized");
        Directory.CreateDirectory(localizedDir);
        string pakPath = Path.Combine(localizedDir, "english_xml.pak");

        byte[] menusCryXmlB = BuildCryXmlB(
            new MockNode("Workbook", "", new[] { ("xmlns", "urn:schemas-microsoft-com:office:spreadsheet") }, new[]
            {
                new MockNode("Worksheet", "", new[] { ("ss:Name", "Sheet1") }, new[]
                {
                    new MockNode("Table", "", Array.Empty<(string, string)>(), new[]
                    {
                        // Header row: col2=KEY, col3=ORIGINAL TEXT, col4=TRANSLATED TEXT
                        new MockNode("Row", "", Array.Empty<(string, string)>(), new[]
                        {
                            new MockNode("Cell", "", Array.Empty<(string, string)>(), Array.Empty<MockNode>()),
                            new MockNode("Cell", "", Array.Empty<(string, string)>(), new[] { new MockNode("Data", "KEY") }),
                            new MockNode("Cell", "", Array.Empty<(string, string)>(), new[] { new MockNode("Data", "ORIGINAL TEXT") }),
                            new MockNode("Cell", "", Array.Empty<(string, string)>(), new[] { new MockNode("Data", "TRANSLATED TEXT") })
                        }),
                        // Row with ORIGINAL TEXT only (like SGW2 text_ui_menus.xml)
                        new MockNode("Row", "", Array.Empty<(string, string)>(), new[]
                        {
                            new MockNode("Cell", "", Array.Empty<(string, string)>(), Array.Empty<MockNode>()),
                            new MockNode("Cell", "", Array.Empty<(string, string)>(), new[] { new MockNode("Data", "ui_MainMenu") }),
                            new MockNode("Cell", "", Array.Empty<(string, string)>(), new[] { new MockNode("Data", "Main Menu") }),
                            new MockNode("Cell", "", Array.Empty<(string, string)>(), Array.Empty<MockNode>())
                        }),
                        // Row using ss:Index="2" and TRANSLATED TEXT populated (like SGW2 pc_keyboard.xml)
                        new MockNode("Row", "", Array.Empty<(string, string)>(), new[]
                        {
                            new MockNode("Cell", "", new[] { ("ss:Index", "2") }, new[] { new MockNode("Data", "key_escape") }),
                            new MockNode("Cell", "", Array.Empty<(string, string)>(), Array.Empty<MockNode>()),
                            new MockNode("Cell", "", Array.Empty<(string, string)>(), new[] { new MockNode("Data", "Escape Key") })
                        }),
                        // Non-translatable rows: numeric, pure tag, @ref
                        new MockNode("Row", "", Array.Empty<(string, string)>(), new[]
                        {
                            new MockNode("Cell", "", new[] { ("ss:Index", "2") }, new[] { new MockNode("Data", "ui_Num") }),
                            new MockNode("Cell", "", Array.Empty<(string, string)>(), new[] { new MockNode("Data", "42") })
                        }),
                        new MockNode("Row", "", Array.Empty<(string, string)>(), new[]
                        {
                            new MockNode("Cell", "", new[] { ("ss:Index", "2") }, new[] { new MockNode("Data", "ui_Tag") }),
                            new MockNode("Cell", "", Array.Empty<(string, string)>(), new[] { new MockNode("Data", "<CreditsLogo>") })
                        }),
                        new MockNode("Row", "", Array.Empty<(string, string)>(), new[]
                        {
                            new MockNode("Cell", "", new[] { ("ss:Index", "2") }, new[] { new MockNode("Data", "ui_Ref") }),
                            new MockNode("Cell", "", Array.Empty<(string, string)>(), new[] { new MockNode("Data", "@ui_OtherKey") })
                        })
                    })
                })
            }));

        byte[] dialogCryXmlB = BuildCryXmlB(
            new MockNode("Tables", "", Array.Empty<(string, string)>(), new[]
            {
                new MockNode("Table", "", Array.Empty<(string, string)>(), new[]
                {
                    new MockNode("Row", "PICK UP\nAUDIO_FILENAME\nORIGINAL ACTOR LINE\nVOLUME\nORIGINAL TEXT\nTRANSLATED TEXT"),
                    new MockNode("Row", ""),
                    new MockNode("Row", "CS\nSarajevo_1/Dispatch_01\n\n1\n\nSolid copy, Uniform."),
                    new MockNode("Row", "CS\nSarajevo_1/Dispatch_02\n\n1\nHold your fire!\n")
                })
            }));

        byte[] doNotTranslateCryXmlB = BuildCryXmlB(
            new MockNode("Workbook", "", Array.Empty<(string, string)>(), new[]
            {
                new MockNode("Table", "", Array.Empty<(string, string)>(), new[]
                {
                    new MockNode("Row", "", Array.Empty<(string, string)>(), new[]
                    {
                        new MockNode("Cell", "", new[] { ("ss:Index", "2") }, new[] { new MockNode("Data", "KEY") }),
                        new MockNode("Cell", "", Array.Empty<(string, string)>(), new[] { new MockNode("Data", "TRANSLATED TEXT") })
                    }),
                    new MockNode("Row", "", Array.Empty<(string, string)>(), new[]
                    {
                        new MockNode("Cell", "", new[] { ("ss:Index", "2") }, new[] { new MockNode("Data", "ui_Internal") }),
                        new MockNode("Cell", "", Array.Empty<(string, string)>(), new[] { new MockNode("Data", "Do Not Touch") })
                    })
                })
            }));

        byte[] eulaBytes = Encoding.UTF8.GetBytes("<html><body>EULA Terms</body></html>");

        using (var zip = ZipFile.Open(pakPath, ZipArchiveMode.Create))
        {
            WriteZipEntry(zip, "languages/text_ui_menus.xml", menusCryXmlB, CompressionLevel.NoCompression);
            WriteZipEntry(zip, "languages/dialog_recording_list.xml", dialogCryXmlB, CompressionLevel.NoCompression);
            WriteZipEntry(zip, "languages/do_not_translate.xml", doNotTranslateCryXmlB, CompressionLevel.NoCompression);
            WriteZipEntry(zip, "languages/EULA.htm", eulaBytes, CompressionLevel.NoCompression);
        }

        var handler = new CryEnginePakHandler();
        Assert.Equal("CryEngine (.pak)", handler.EngineName);
        Assert.Equal(90, handler.Priority);

        var detect = handler.Detect(_tempDir);
        Assert.True(detect.IsDetected);
        Assert.Equal("CryEngine (.pak)", detect.EngineName);
        Assert.Equal(4, detect.EstimatedEntries);
        Assert.Single(detect.TargetFiles);
        Assert.Equal("Game/Localized/english_xml.pak", detect.TargetFiles[0]);

        var entries = handler.Extract(_tempDir);
        Assert.Equal(4, entries.Count);
        Assert.Contains(entries, e => e.SourceText == "Main Menu");
        Assert.Contains(entries, e => e.SourceText == "Escape Key");
        Assert.Contains(entries, e => e.SourceText == "Solid copy, Uniform.");
        Assert.Contains(entries, e => e.SourceText == "Hold your fire!");
        Assert.DoesNotContain(entries, e => e.SourceText == "Do Not Touch");

        var translations = new Dictionary<string, string>();
        foreach (var entry in entries)
        {
            translations[entry.Key] = entry.SourceText switch
            {
                "Main Menu" => "Ana Menü",
                "Escape Key" => "Çıkış Tuşu",
                "Solid copy, Uniform." => "Anlaşıldı, Üniforma.\nDevam et.",
                "Hold your fire!" => "Ateş etme!",
                _ => entry.SourceText
            };
        }

        int injected = handler.Inject(_tempDir, translations);
        Assert.Equal(4, injected);

        // Verify round-trip extraction from rebuilt CryXmlB pak
        var reExtracted = handler.Extract(_tempDir);
        Assert.Equal(4, reExtracted.Count);
        Assert.Contains(reExtracted, e => e.SourceText == "Ana Menü");
        Assert.Contains(reExtracted, e => e.SourceText == "Çıkış Tuşu");
        Assert.Contains(reExtracted, e => e.SourceText == "Anlaşıldı, Üniforma. Devam et.");
        Assert.Contains(reExtracted, e => e.SourceText == "Ateş etme!");

        // Verify untouched entries and NoCompression (Store) preservation
        using var verifyZip = ZipFile.OpenRead(pakPath);
        var eulaEntry = verifyZip.GetEntry("languages/EULA.htm");
        Assert.NotNull(eulaEntry);
        Assert.Equal(eulaEntry!.Length, eulaEntry.CompressedLength);
        Assert.Equal(eulaBytes, ReadAllBytes(eulaEntry));

        var dntEntry = verifyZip.GetEntry("languages/do_not_translate.xml");
        Assert.NotNull(dntEntry);
        Assert.Equal(doNotTranslateCryXmlB, ReadAllBytes(dntEntry!));

        var updatedMenuEntry = verifyZip.GetEntry("languages/text_ui_menus.xml");
        Assert.NotNull(updatedMenuEntry);
        Assert.Equal(updatedMenuEntry!.Length, updatedMenuEntry.CompressedLength);
        byte[] updatedMenuBytes = ReadAllBytes(updatedMenuEntry);
        Assert.Equal("CryXmlB\0", Encoding.ASCII.GetString(updatedMenuBytes, 0, 8));
    }

    [Fact]
    public void DetectExtractAndInject_SupportsPlainTextSpreadsheetMlXmlAndPreservesCDataAndAttributes()
    {
        string localizedDir = Path.Combine(_tempDir, "DLC1", "Localized");
        Directory.CreateDirectory(localizedDir);
        string pakPath = Path.Combine(localizedDir, "english_xml.pak");

        string xmlContent =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" +
            "<Workbook xmlns=\"urn:schemas-microsoft-com:office:spreadsheet\" xmlns:ss=\"urn:schemas-microsoft-com:office:spreadsheet\">\r\n" +
            "  <Worksheet ss:Name=\"Sheet1\">\r\n" +
            "    <Table ss:ExpandedColumnCount=\"4\" ss:ExpandedRowCount=\"3\">\r\n" +
            "      <Row><Cell/><Cell><Data ss:Type=\"String\">KEY</Data></Cell><Cell><Data ss:Type=\"String\">ORIGINAL TEXT</Data></Cell><Cell><Data ss:Type=\"String\">TRANSLATED TEXT</Data></Cell></Row>\r\n" +
            "      <Row><Cell ss:Index=\"2\"><Data ss:Type=\"String\">ui_start</Data></Cell><Cell><Data ss:Type=\"String\"><![CDATA[Start & Play]]></Data></Cell><Cell/></Row>\r\n" +
            "      <Row><Cell ss:Index=\"2\"><Data ss:Type=\"String\">ui_count</Data></Cell><Cell><Data ss:Type=\"Number\">99</Data></Cell><Cell/></Row>\r\n" +
            "    </Table>\r\n" +
            "  </Worksheet>\r\n" +
            "</Workbook>\r\n";

        using (var zip = ZipFile.Open(pakPath, ZipArchiveMode.Create))
        {
            WriteZipEntry(zip, "languages/dlc_text_ui_menus.xml", Encoding.UTF8.GetBytes(xmlContent), CompressionLevel.Optimal);
        }

        var handler = new CryEnginePakHandler();
        var detect = handler.Detect(_tempDir);
        Assert.True(detect.IsDetected);
        Assert.Equal(1, detect.EstimatedEntries);

        var entries = handler.Extract(_tempDir);
        Assert.Single(entries);
        Assert.Equal("Start & Play", entries[0].SourceText);

        int injected = handler.Inject(_tempDir, new Dictionary<string, string>
        {
            [entries[0].Key] = "Başlat & Oyna"
        });
        Assert.Equal(1, injected);

        using var verifyZip = ZipFile.OpenRead(pakPath);
        var updatedEntry = verifyZip.GetEntry("languages/dlc_text_ui_menus.xml");
        Assert.NotNull(updatedEntry);
        string updatedXml = Encoding.UTF8.GetString(ReadAllBytes(updatedEntry!));

        Assert.Contains("<![CDATA[Başlat & Oyna]]>", updatedXml);
        Assert.Contains("ss:ExpandedColumnCount=\"4\"", updatedXml);
        Assert.Contains("ui_start", updatedXml);
        Assert.Contains("99", updatedXml);

        // Verify valid XML structure
        var parsed = XDocument.Parse(updatedXml);
        Assert.NotNull(parsed.Root);
    }

    [Fact]
    public void Inject_DoesNotRewriteArchiveWhenZeroEntriesMatch()
    {
        string localizedDir = Path.Combine(_tempDir, "Game", "Localized");
        Directory.CreateDirectory(localizedDir);
        string pakPath = Path.Combine(localizedDir, "english_xml.pak");

        string xmlContent =
            "<Workbook><Table>" +
            "<Row><Cell><Data>KEY</Data></Cell><Cell><Data>ORIGINAL TEXT</Data></Cell></Row>" +
            "<Row><Cell><Data>ui_ok</Data></Cell><Cell><Data>Confirm</Data></Cell></Row>" +
            "</Table></Workbook>";

        using (var zip = ZipFile.Open(pakPath, ZipArchiveMode.Create))
        {
            WriteZipEntry(zip, "languages/ui.xml", Encoding.UTF8.GetBytes(xmlContent), CompressionLevel.NoCompression);
        }

        byte[] originalBytes = File.ReadAllBytes(pakPath);
        DateTime fixedTime = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(pakPath, fixedTime);

        var handler = new CryEnginePakHandler();
        int injected = handler.Inject(_tempDir, new Dictionary<string, string>
        {
            ["nonexistent::key"] = "Onayla"
        });

        Assert.Equal(0, injected);
        Assert.Equal(fixedTime, File.GetLastWriteTimeUtc(pakPath));
        Assert.Equal(originalBytes, File.ReadAllBytes(pakPath));
    }

    [Fact]
    public void Detect_SkipsNonZipPakVelcobakAndDtdXmlGracefully()
    {
        string localizedDir = Path.Combine(_tempDir, "Game", "Localized");
        Directory.CreateDirectory(localizedDir);

        // Non-ZIP .pak (e.g., Unreal Engine .pak)
        File.WriteAllBytes(Path.Combine(localizedDir, "english_nonzip.pak"), new byte[] { 0x5A, 0x6F, 0x12, 0xE1, 0x00, 0x01 });
        // Backup and manifest files
        File.WriteAllText(Path.Combine(localizedDir, "english_xml.pak.velcobak"), "backup");
        File.WriteAllText(Path.Combine(localizedDir, "velcotranslate.backup.manifest.json"), "{}");

        // ZIP .pak containing XML with forbidden DTD
        string dtdPakPath = Path.Combine(localizedDir, "english_dtd.pak");
        using (var zip = ZipFile.Open(dtdPakPath, ZipArchiveMode.Create))
        {
            string dtdXml = "<!DOCTYPE foo [<!ENTITY xxe \"boom\">]><Workbook><Table><Row><Cell><Data>&xxe;</Data></Cell></Row></Table></Workbook>";
            WriteZipEntry(zip, "languages/bad.xml", Encoding.UTF8.GetBytes(dtdXml), CompressionLevel.NoCompression);
        }

        var handler = new CryEnginePakHandler();
        var detect = handler.Detect(_tempDir);
        Assert.False(detect.IsDetected);
        Assert.Empty(detect.TargetFiles);
    }

    [Fact]
    public void ExplicitFiles_RejectsPathTraversalAndPropagatesCorruptArchive()
    {
        string corruptPak = Path.Combine(_tempDir, "corrupt.pak");
        File.WriteAllText(corruptPak, "not a zip archive");

        var handler = new CryEnginePakHandler();

        Assert.Throws<InvalidOperationException>(() => handler.Extract(_tempDir, new[] { "../outside.pak" }));
        Assert.Throws<InvalidOperationException>(() =>
            handler.Inject(_tempDir, new Dictionary<string, string> { ["k"] = "v" }, new[] { "../outside.pak" }));

        Assert.Throws<InvalidDataException>(() => handler.Extract(_tempDir, new[] { "corrupt.pak" }));
        Assert.Throws<InvalidDataException>(() =>
            handler.Inject(_tempDir, new Dictionary<string, string> { ["k"] = "v" }, new[] { "corrupt.pak" }));
    }

    private static void WriteZipEntry(ZipArchive zip, string path, byte[] data, CompressionLevel level)
    {
        ZipArchiveEntry entry = zip.CreateEntry(path, level);
        using Stream stream = entry.Open();
        stream.Write(data, 0, data.Length);
    }

    private static byte[] ReadAllBytes(ZipArchiveEntry entry)
    {
        using Stream stream = entry.Open();
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    private sealed class MockNode
    {
        public string Tag { get; }
        public string Content { get; }
        public (string Key, string Value)[] Attributes { get; }
        public MockNode[] Children { get; }

        public MockNode(string tag, string content = "", (string, string)[]? attributes = null, MockNode[]? children = null)
        {
            Tag = tag;
            Content = content;
            Attributes = attributes ?? Array.Empty<(string, string)>();
            Children = children ?? Array.Empty<MockNode>();
        }
    }

    private static byte[] BuildCryXmlB(MockNode root)
    {
        var flatNodes = new List<(MockNode Node, int Parent, int FirstAttr, int FirstChild)>();
        var flatAttrs = new List<(string Key, string Value)>();
        var flatChildren = new List<int>();

        void Flatten(MockNode node, int parentIndex)
        {
            int myIndex = flatNodes.Count;
            int firstAttr = flatAttrs.Count;
            foreach (var attr in node.Attributes)
            {
                flatAttrs.Add(attr);
            }

            flatNodes.Add((node, parentIndex, firstAttr, 0));
            int[] childIndices = new int[node.Children.Length];
            for (int i = 0; i < node.Children.Length; i++)
            {
                childIndices[i] = flatNodes.Count;
                Flatten(node.Children[i], myIndex);
            }

            int firstChild = flatChildren.Count;
            flatChildren.AddRange(childIndices);
            flatNodes[myIndex] = (node, parentIndex, firstAttr, firstChild);
        }

        Flatten(root, -1);

        var stringPool = new Dictionary<string, int>(StringComparer.Ordinal);
        using var stringStream = new MemoryStream();

        int Intern(string text)
        {
            if (stringPool.TryGetValue(text, out int offset))
            {
                return offset;
            }

            offset = (int)stringStream.Position;
            byte[] utf8 = Encoding.UTF8.GetBytes(text);
            stringStream.Write(utf8, 0, utf8.Length);
            stringStream.WriteByte(0);
            stringPool[text] = offset;
            return offset;
        }

        Intern(string.Empty);
        var tagOffsets = flatNodes.Select(n => Intern(n.Node.Tag)).ToArray();
        var contentOffsets = flatNodes.Select(n => Intern(n.Node.Content)).ToArray();
        var attrOffsets = flatAttrs.Select(a => (Key: Intern(a.Key), Value: Intern(a.Value))).ToArray();
        byte[] stringBytes = stringStream.ToArray();

        const int headerSize = 44;
        const int nodeSize = 28;
        const int attrSize = 8;

        int nodeOffset = headerSize;
        int childOffset = nodeOffset + flatNodes.Count * nodeSize;
        int attrOffset = childOffset + flatChildren.Count * 4;
        int stringOffset = attrOffset + flatAttrs.Count * attrSize;
        int totalSize = stringOffset + stringBytes.Length;

        byte[] output = new byte[totalSize];
        Span<byte> span = output;

        "CryXmlB\0"u8.CopyTo(span);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(8, 4), totalSize);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(12, 4), nodeOffset);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(16, 4), flatNodes.Count);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(20, 4), attrOffset);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(24, 4), flatAttrs.Count);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(28, 4), childOffset);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(32, 4), flatChildren.Count);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(36, 4), stringOffset);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(40, 4), stringBytes.Length);

        for (int i = 0; i < flatNodes.Count; i++)
        {
            int o = nodeOffset + i * nodeSize;
            var entry = flatNodes[i];
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(o, 4), tagOffsets[i]);
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(o + 4, 4), contentOffsets[i]);
            BinaryPrimitives.WriteInt16LittleEndian(span.Slice(o + 8, 2), (short)entry.Node.Attributes.Length);
            BinaryPrimitives.WriteInt16LittleEndian(span.Slice(o + 10, 2), (short)entry.Node.Children.Length);
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(o + 12, 4), entry.Parent);
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(o + 16, 4), entry.FirstAttr);
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(o + 20, 4), entry.FirstChild);
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(o + 24, 4), 0);
        }

        for (int i = 0; i < flatChildren.Count; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(childOffset + i * 4, 4), flatChildren[i]);
        }

        for (int i = 0; i < flatAttrs.Count; i++)
        {
            int o = attrOffset + i * attrSize;
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(o, 4), attrOffsets[i].Key);
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(o + 4, 4), attrOffsets[i].Value);
        }

        Buffer.BlockCopy(stringBytes, 0, output, stringOffset, stringBytes.Length);
        return output;
    }
}
