using System.IO;
using System.Text;
using VelcoTranslate.Core.Patching.Handlers;

namespace VelcoTranslate.Tests.Patching;

public class UnrealLocresHandlerTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "vt_ue_" + Guid.NewGuid().ToString("N"));

    public UnrealLocresHandlerTests() => Directory.CreateDirectory(_tempDir);
    public void Dispose() { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); }

    [Fact]
    public void DetectExtractAndInject_V3Locres_UpgradesAsciiToUtf16LeForTurkishCharacters()
    {
        string enDir = Path.Combine(_tempDir, "Content", "Localization", "Game", "en");
        Directory.CreateDirectory(enDir);
        string locresPath = Path.Combine(enDir, "Game.locres");

        byte[] originalBinary = BuildLocresBinary(
            version: 3,
            namespaces: new[]
            {
                new TestNamespace(
                    Hash: 0x11223344u,
                    Name: "MainMenu",
                    Keys: new[]
                    {
                        new TestKey(0xAABBCC01u, "Play", 0xDEADBEEFu, StringIndex: 0),
                        new TestKey(0xAABBCC02u, "Settings", 0xCAFEBABEu, StringIndex: 1)
                    })
            },
            strings: new[]
            {
                new TestString("Play Game", ForceUtf16: false, RefCount: 1),
                new TestString("Graphics Settings", ForceUtf16: false, RefCount: 1)
            });

        File.WriteAllBytes(locresPath, originalBinary);

        var handler = new UnrealLocresHandler();
        Assert.Equal("Unreal Engine (.locres)", handler.EngineName);
        Assert.Equal(70, handler.Priority);

        var detect = handler.Detect(_tempDir);
        Assert.True(detect.IsDetected);
        Assert.Equal("Unreal Engine (.locres)", detect.EngineName);
        Assert.Equal(2, detect.EstimatedEntries);
        Assert.Single(detect.TargetFiles);
        Assert.Equal("Content/Localization/Game/en/Game.locres", detect.TargetFiles[0]);

        var entries = handler.Extract(_tempDir);
        Assert.Equal(2, entries.Count);
        Assert.Equal("Play Game", entries[0].SourceText);
        Assert.Equal("Graphics Settings", entries[1].SourceText);
        Assert.Contains("MainMenu::Play", entries[0].Key);
        Assert.Contains("MainMenu::Settings", entries[1].Key);

        const string turkishPlay = "Oyunu Başlat — ğşıİöüç ĞŞÖÜÇ";
        const string turkishSettings = "Grafik Ayarları";

        int injected = handler.Inject(_tempDir, new Dictionary<string, string>
        {
            [entries[0].Key] = turkishPlay,
            [entries[1].Key] = turkishSettings
        });
        Assert.Equal(2, injected);

        // Verify binary layout: version 3 preserved, negative FString lengths used for UTF-16LE Turkish strings.
        byte[] updatedBinary = File.ReadAllBytes(locresPath);
        Assert.Equal(UnrealLocresHandler.LocresMagic, updatedBinary[..16]);
        Assert.Equal(3, updatedBinary[16]);

        using (var ms = new MemoryStream(updatedBinary))
        using (var br = new BinaryReader(ms))
        {
            ms.Position = 17;
            long stringArrayOffset = br.ReadInt64();
            uint entriesCount = br.ReadUInt32();
            Assert.Equal(2u, entriesCount);

            uint nsCount = br.ReadUInt32();
            Assert.Equal(1u, nsCount);
            Assert.Equal(0x11223344u, br.ReadUInt32()); // Namespace hash preserved
            _ = ReadTestFString(br); // MainMenu
            Assert.Equal(2u, br.ReadUInt32());

            Assert.Equal(0xAABBCC01u, br.ReadUInt32()); // Key 1 hash preserved
            _ = ReadTestFString(br);
            Assert.Equal(0xDEADBEEFu, br.ReadUInt32()); // SourceStringHash preserved
            Assert.Equal(0, br.ReadInt32());

            Assert.Equal(0xAABBCC02u, br.ReadUInt32()); // Key 2 hash preserved
            _ = ReadTestFString(br);
            Assert.Equal(0xCAFEBABEu, br.ReadUInt32()); // SourceStringHash preserved
            Assert.Equal(1, br.ReadInt32());

            // Inspect string table directly for negative UTF-16LE lengths.
            ms.Position = stringArrayOffset;
            Assert.Equal(2, br.ReadInt32());

            int len0 = br.ReadInt32();
            Assert.True(len0 < 0, "Expected negative FString length (UTF-16LE) for Turkish text.");
            Assert.Equal(-(turkishPlay.Length + 1), len0);
            byte[] utf16Bytes0 = br.ReadBytes((-len0) * 2);
            Assert.Equal(turkishPlay, Encoding.Unicode.GetString(utf16Bytes0, 0, utf16Bytes0.Length - 2));
            Assert.Equal(1, br.ReadInt32()); // RefCount preserved

            int len1 = br.ReadInt32();
            Assert.True(len1 < 0, "Expected negative FString length (UTF-16LE) for Turkish text.");
            Assert.Equal(-(turkishSettings.Length + 1), len1);
            byte[] utf16Bytes1 = br.ReadBytes((-len1) * 2);
            Assert.Equal(turkishSettings, Encoding.Unicode.GetString(utf16Bytes1, 0, utf16Bytes1.Length - 2));
            Assert.Equal(1, br.ReadInt32()); // RefCount preserved
        }

        // Round-trip re-extraction must yield the exact injected Turkish strings.
        var reExtracted = handler.Extract(_tempDir);
        Assert.Equal(2, reExtracted.Count);
        Assert.Equal(turkishPlay, reExtracted[0].SourceText);
        Assert.Equal(turkishSettings, reExtracted[1].SourceText);
    }

    [Fact]
    public void DetectExtractAndInject_V2Locres_PreservesSharedStringRefCountsWhenPartiallyTranslated()
    {
        string enUsDir = Path.Combine(_tempDir, "Localization", "en-US");
        Directory.CreateDirectory(enUsDir);
        string locresPath = Path.Combine(enUsDir, "UI.locres");

        // Two keys share string index 0 ("Confirm", RefCount = 2).
        byte[] binary = BuildLocresBinary(
            version: 2,
            namespaces: new[]
            {
                new TestNamespace(
                    Hash: 0x01020304u,
                    Name: "Dialog",
                    Keys: new[]
                    {
                        new TestKey(0x10u, "YesButton", 0xAA01u, StringIndex: 0),
                        new TestKey(0x20u, "AcceptButton", 0xAA02u, StringIndex: 0)
                    })
            },
            strings: new[]
            {
                new TestString("Confirm", ForceUtf16: false, RefCount: 2)
            });

        File.WriteAllBytes(locresPath, binary);

        var handler = new UnrealLocresHandler();
        var entries = handler.Extract(_tempDir);
        Assert.Equal(2, entries.Count);
        Assert.Equal("Confirm", entries[0].SourceText);
        Assert.Equal("Confirm", entries[1].SourceText);

        // Translate ONLY the first key — the second key must remain "Confirm"!
        int injected = handler.Inject(_tempDir, new Dictionary<string, string>
        {
            [entries[0].Key] = "Onayla"
        });
        Assert.Equal(1, injected);

        var reExtracted = handler.Extract(_tempDir);
        Assert.Equal(2, reExtracted.Count);
        Assert.Equal("Onayla", reExtracted[0].SourceText);
        Assert.Equal("Confirm", reExtracted[1].SourceText);

        // Verify string table now has 2 entries, each with RefCount = 1.
        byte[] updated = File.ReadAllBytes(locresPath);
        using var ms = new MemoryStream(updated);
        using var br = new BinaryReader(ms);
        ms.Position = 17;
        long stringTableOffset = br.ReadInt64();
        ms.Position = stringTableOffset;
        Assert.Equal(2, br.ReadInt32());
        Assert.Equal("Confirm", ReadTestFString(br));
        Assert.Equal(1, br.ReadInt32());
        Assert.Equal("Onayla", ReadTestFString(br));
        Assert.Equal(1, br.ReadInt32());
    }

    [Fact]
    public void DetectExtractAndInject_V1CompactLocres_RoundTripsCleanly()
    {
        string locresPath = Path.Combine(_tempDir, "Game.locres");
        byte[] binary = BuildLocresBinary(
            version: 1,
            namespaces: new[]
            {
                new TestNamespace(
                    Hash: 0u,
                    Name: "HUD",
                    Keys: new[]
                    {
                        new TestKey(0u, "Health", 0x12345678u, StringIndex: 0)
                    })
            },
            strings: new[]
            {
                new TestString("Health", ForceUtf16: false, RefCount: 1)
            });

        File.WriteAllBytes(locresPath, binary);

        var handler = new UnrealLocresHandler();
        var detect = handler.Detect(_tempDir);
        Assert.True(detect.IsDetected);
        Assert.Equal(1, detect.EstimatedEntries);

        var entries = handler.Extract(_tempDir);
        Assert.Single(entries);
        Assert.Equal("Health", entries[0].SourceText);

        int injected = handler.Inject(_tempDir, new Dictionary<string, string>
        {
            ["HUD::Health"] = "Sağlık"
        });
        Assert.Equal(1, injected);

        var reExtracted = handler.Extract(_tempDir);
        Assert.Single(reExtracted);
        Assert.Equal("Sağlık", reExtracted[0].SourceText);
    }

    [Fact]
    public void Detect_PrefersEnglishLocalePaths_AndSkipsVelcobakAndCorruptFiles()
    {
        string enDir = Path.Combine(_tempDir, "Content", "Localization", "Game", "en");
        string frDir = Path.Combine(_tempDir, "Content", "Localization", "Game", "fr");
        Directory.CreateDirectory(enDir);
        Directory.CreateDirectory(frDir);

        byte[] validEn = BuildLocresBinary(
            version: 3,
            namespaces: new[]
            {
                new TestNamespace(1u, "NS", new[] { new TestKey(2u, "K1", 3u, 0) })
            },
            strings: new[] { new TestString("Hello", false, 1) });

        byte[] validFr = BuildLocresBinary(
            version: 3,
            namespaces: new[]
            {
                new TestNamespace(1u, "NS", new[] { new TestKey(2u, "K1", 3u, 0) })
            },
            strings: new[] { new TestString("Bonjour", false, 1) });

        File.WriteAllBytes(Path.Combine(enDir, "Game.locres"), validEn);
        File.WriteAllBytes(Path.Combine(enDir, "Game.locres.velcobak"), validEn);
        File.WriteAllBytes(Path.Combine(enDir, "Corrupt.locres"), new byte[] { 0x00, 0x01, 0x02, 0x03, 0x04 });
        File.WriteAllBytes(Path.Combine(frDir, "Game.locres"), validFr);

        var handler = new UnrealLocresHandler();
        var detect = handler.Detect(_tempDir);
        Assert.True(detect.IsDetected);
        Assert.Single(detect.TargetFiles);
        Assert.Equal("Content/Localization/Game/en/Game.locres", detect.TargetFiles[0]);

        var entries = handler.Extract(_tempDir);
        Assert.Single(entries);
        Assert.Equal("Hello", entries[0].SourceText);
    }

    [Fact]
    public void Detect_ReturnsFalse_WhenOnlyCorruptLocresExists()
    {
        File.WriteAllBytes(Path.Combine(_tempDir, "Broken.locres"), Encoding.ASCII.GetBytes("not a locres binary"));

        var handler = new UnrealLocresHandler();
        var detect = handler.Detect(_tempDir);
        Assert.False(detect.IsDetected);
        Assert.Empty(detect.TargetFiles);

        var entries = handler.Extract(_tempDir);
        Assert.Empty(entries);
    }

    [Fact]
    public void Inject_SkipsRewriteWhenZeroEntriesMatch()
    {
        string locresPath = Path.Combine(_tempDir, "Game.locres");
        byte[] binary = BuildLocresBinary(
            version: 3,
            namespaces: new[]
            {
                new TestNamespace(1u, "NS", new[] { new TestKey(2u, "K1", 3u, 0) })
            },
            strings: new[] { new TestString("Untouched", false, 1) });

        File.WriteAllBytes(locresPath, binary);
        DateTime fixedTime = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(locresPath, fixedTime);

        var handler = new UnrealLocresHandler();
        int injected = handler.Inject(_tempDir, new Dictionary<string, string>
        {
            ["NonExistent::Key"] = "ShouldNotWrite"
        });

        Assert.Equal(0, injected);
        Assert.Equal(fixedTime, File.GetLastWriteTimeUtc(locresPath));
        Assert.Equal(binary, File.ReadAllBytes(locresPath));
    }

    [Fact]
    public void ExplicitFiles_RejectsPathTraversalAndThrowsOnCorruptExplicitFile()
    {
        string corruptPath = Path.Combine(_tempDir, "Corrupt.locres");
        File.WriteAllBytes(corruptPath, new byte[] { 1, 2, 3 });

        var handler = new UnrealLocresHandler();
        Assert.Throws<InvalidOperationException>(() => handler.Extract(_tempDir, new[] { "../outside.locres" }));
        Assert.Throws<InvalidOperationException>(() =>
            handler.Inject(_tempDir, new Dictionary<string, string> { ["k"] = "v" }, new[] { "../outside.locres" }));

        Assert.Throws<InvalidDataException>(() => handler.Extract(_tempDir, new[] { "Corrupt.locres" }));
        Assert.Throws<InvalidDataException>(() =>
            handler.Inject(_tempDir, new Dictionary<string, string> { ["k"] = "v" }, new[] { "Corrupt.locres" }));
    }

    private static byte[] BuildLocresBinary(
        byte version,
        TestNamespace[] namespaces,
        TestString[] strings)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);

        bw.Write(UnrealLocresHandler.LocresMagic);
        bw.Write(version);

        long offsetPos = ms.Position;
        bw.Write(0L);

        if (version >= 2)
        {
            uint totalKeys = 0;
            foreach (var ns in namespaces)
            {
                totalKeys += (uint)ns.Keys.Length;
            }

            bw.Write(totalKeys);
        }

        bw.Write((uint)namespaces.Length);
        foreach (var ns in namespaces)
        {
            if (version >= 2)
            {
                bw.Write(ns.Hash);
            }

            WriteTestFString(bw, ns.Name, forceUtf16: false);
            bw.Write((uint)ns.Keys.Length);
            foreach (var key in ns.Keys)
            {
                if (version >= 2)
                {
                    bw.Write(key.Hash);
                }

                WriteTestFString(bw, key.Key, forceUtf16: false);
                bw.Write(key.SourceStringHash);
                bw.Write(key.StringIndex);
            }
        }

        long stringArrayOffset = ms.Position;
        bw.Write(strings.Length);
        foreach (var str in strings)
        {
            WriteTestFString(bw, str.Text, str.ForceUtf16);
            if (version >= 2)
            {
                bw.Write(str.RefCount);
            }
        }

        bw.Flush();
        ms.Position = offsetPos;
        bw.Write(stringArrayOffset);
        bw.Flush();

        return ms.ToArray();
    }

    private static void WriteTestFString(BinaryWriter bw, string value, bool forceUtf16)
    {
        if (string.IsNullOrEmpty(value))
        {
            bw.Write(0);
            return;
        }

        bool needsUtf16 = forceUtf16 || value.Any(c => c > 0x7F);
        if (needsUtf16)
        {
            byte[] bytes = Encoding.Unicode.GetBytes(value);
            bw.Write(-((bytes.Length / 2) + 1));
            bw.Write(bytes);
            bw.Write((ushort)0);
        }
        else
        {
            byte[] bytes = Encoding.ASCII.GetBytes(value);
            bw.Write(bytes.Length + 1);
            bw.Write(bytes);
            bw.Write((byte)0);
        }
    }

    private static string ReadTestFString(BinaryReader br)
    {
        int len = br.ReadInt32();
        if (len == 0)
        {
            return string.Empty;
        }

        if (len > 0)
        {
            byte[] bytes = br.ReadBytes(len);
            return Encoding.UTF8.GetString(bytes, 0, len - 1);
        }

        byte[] utf16 = br.ReadBytes((-len) * 2);
        return Encoding.Unicode.GetString(utf16, 0, utf16.Length - 2);
    }

    private sealed record TestNamespace(uint Hash, string Name, TestKey[] Keys);
    private sealed record TestKey(uint Hash, string Key, uint SourceStringHash, int StringIndex);
    private sealed record TestString(string Text, bool ForceUtf16, int RefCount);
}
