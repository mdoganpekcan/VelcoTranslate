using System.Text;
using VelcoTranslate.Core.Diagnostics;
using VelcoTranslate.Core.Patching.Models;

namespace VelcoTranslate.Core.Patching.Handlers;

public sealed class UnrealLocresHandler : IGamePatchHandler
{
    public static readonly byte[] LocresMagic =
    {
        0x0E, 0x14, 0x74, 0x75,
        0x67, 0x4A, 0x03, 0xFC,
        0x4A, 0x15, 0x90, 0x9D,
        0xC3, 0x37, 0x7F, 0x1B
    };

    private const byte VersionCompact = 1;
    private const byte VersionOptimized = 2;
    private const byte VersionOptimizedCityHash64Utf16 = 3;
    private const int MinHeaderBytes = 16 + 1 + 8; // Magic + Version + StringArrayOffset
    private const int MaxReasonableCount = 10_000_000;

    public string EngineName => "Unreal Engine (.locres)";

    public int Priority => 70;

    public GameDetectionResult Detect(string gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
        {
            return new GameDetectionResult(false, EngineName, "Directory not found.", 0, Array.Empty<string>());
        }

        string fullGameDir = Path.GetFullPath(gameDirectory);
        List<TargetFile> candidates = EnumerateTargets(fullGameDir);

        int estimatedEntries = 0;
        var validFiles = new List<string>(candidates.Count);

        foreach (TargetFile target in candidates)
        {
            try
            {
                LocresDocument doc = ReadLocres(File.ReadAllBytes(target.FullPath));
                int entryCount = CountExtractableEntries(doc);
                if (entryCount > 0)
                {
                    Log.Info("PATCHER", $"[UNREAL] Detected target='{target.RelativePath}' version={doc.Version} entries={entryCount}");
                    validFiles.Add(target.RelativePath);
                    estimatedEntries += entryCount;
                }
            }
            catch (Exception ex) when (IsLocresOrIoException(ex))
            {
                Log.Warn("PATCHER", $"[TRACE][UNREAL] Target='{target.RelativePath}' skipped due to {ex.GetType().Name}: {ex.Message}");
            }
        }

        if (validFiles.Count == 0)
        {
            return new GameDetectionResult(false, EngineName, "No Unreal Engine .locres files found.", 0, Array.Empty<string>());
        }

        return new GameDetectionResult(
            true,
            EngineName,
            $"Detected {validFiles.Count} Unreal Engine .locres file(s).",
            estimatedEntries,
            validFiles);
    }

    public IReadOnlyList<PatchEntry> Extract(string gameDirectory, IReadOnlyList<string>? explicitFiles = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);

        string fullGameDir = Path.GetFullPath(gameDirectory);
        bool isExplicit = explicitFiles is not null;
        List<TargetFile> targets = ResolveTargets(fullGameDir, explicitFiles);
        var entries = new List<PatchEntry>();

        foreach (TargetFile target in targets)
        {
            try
            {
                LocresDocument doc = ReadLocres(File.ReadAllBytes(target.FullPath));
                foreach (LocresNamespace ns in doc.Namespaces)
                {
                    foreach (LocresKeyEntry keyEntry in ns.Keys)
                    {
                        string text = doc.LocalizedStrings[keyEntry.LocalizedStringIndex].Text;
                        if (string.IsNullOrWhiteSpace(text))
                        {
                            continue;
                        }

                        string fullKey = BuildEntryKey(target.RelativePath, ns.Name, keyEntry.Key);
                        entries.Add(new PatchEntry(fullKey, text, target.RelativePath));
                    }
                }
            }
            catch (Exception ex) when (!isExplicit && IsLocresOrIoException(ex))
            {
                Log.Warn("PATCHER", $"[TRACE][UNREAL] Extract skipped '{target.RelativePath}' due to {ex.GetType().Name}: {ex.Message}");
            }
        }

        return entries;
    }

    public int Inject(
        string gameDirectory,
        IReadOnlyDictionary<string, string> translations,
        IReadOnlyList<string>? explicitFiles = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        ArgumentNullException.ThrowIfNull(translations);

        if (translations.Count == 0)
        {
            return 0;
        }

        string fullGameDir = Path.GetFullPath(gameDirectory);
        bool isExplicit = explicitFiles is not null;
        List<TargetFile> targets = ResolveTargets(fullGameDir, explicitFiles);
        int totalUpdated = 0;

        foreach (TargetFile target in targets)
        {
            try
            {
                LocresDocument doc = ReadLocres(File.ReadAllBytes(target.FullPath));
                int fileUpdated = ApplyTranslations(doc, target.RelativePath, translations);
                if (fileUpdated == 0)
                {
                    continue;
                }

                byte[] rebuilt = WriteLocres(doc);
                PatchFileSystem.WriteBytesAtomically(target.FullPath, rebuilt);
                totalUpdated += fileUpdated;
            }
            catch (Exception ex) when (!isExplicit && IsLocresOrIoException(ex))
            {
                Log.Warn("PATCHER", $"[TRACE][UNREAL] Inject skipped '{target.RelativePath}' due to {ex.GetType().Name}: {ex.Message}");
            }
        }

        return totalUpdated;
    }

    private static int ApplyTranslations(
        LocresDocument doc,
        string relativePath,
        IReadOnlyDictionary<string, string> translations)
    {
        int updated = 0;

        foreach (LocresNamespace ns in doc.Namespaces)
        {
            foreach (LocresKeyEntry keyEntry in ns.Keys)
            {
                string fullKey = BuildEntryKey(relativePath, ns.Name, keyEntry.Key);
                string shortKey = $"{ns.Name}::{keyEntry.Key}";

                if (!translations.TryGetValue(fullKey, out string? translated) &&
                    !translations.TryGetValue(shortKey, out translated))
                {
                    continue;
                }

                bool needsUtf16 = NeedsUtf16(translated);
                LocresStringEntry currentSlot = doc.LocalizedStrings[keyEntry.LocalizedStringIndex];

                if (currentSlot.RefCount <= 1)
                {
                    currentSlot.Text = translated;
                    currentSlot.IsUtf16 = needsUtf16;
                }
                else
                {
                    // Detach from shared string slot so other keys referencing the same slot are not overwritten.
                    currentSlot.RefCount = Math.Max(0, currentSlot.RefCount - 1);
                    int newIndex = doc.LocalizedStrings.Count;
                    doc.LocalizedStrings.Add(new LocresStringEntry(translated, needsUtf16, 1));
                    keyEntry.LocalizedStringIndex = newIndex;
                }

                updated++;
            }
        }

        return updated;
    }

    private static List<TargetFile> ResolveTargets(string fullGameDir, IReadOnlyList<string>? explicitFiles)
    {
        if (explicitFiles is null)
        {
            return EnumerateTargets(fullGameDir);
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<TargetFile>(explicitFiles.Count);

        foreach (string relativePath in explicitFiles)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
            {
                continue;
            }

            string fullPath = PatchFileSystem.ResolveSafePath(fullGameDir, relativePath);
            if (!File.Exists(fullPath) || IsIgnoredFileName(Path.GetFileName(fullPath)))
            {
                continue;
            }

            if (!Path.GetExtension(fullPath).Equals(".locres", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string canonicalRel = PatchFileSystem.NormalizeRelativePath(Path.GetRelativePath(fullGameDir, fullPath));
            if (seen.Add(canonicalRel))
            {
                result.Add(new TargetFile(canonicalRel, fullPath));
            }
        }

        return result;
    }

    private static List<TargetFile> EnumerateTargets(string fullGameDir)
    {
        var allCandidates = new List<TargetFile>();
        if (!Directory.Exists(fullGameDir))
        {
            return allCandidates;
        }

        foreach (string fullPath in Directory.EnumerateFiles(fullGameDir, "*.locres", SearchOption.AllDirectories))
        {
            if (IsIgnoredFileName(Path.GetFileName(fullPath)))
            {
                continue;
            }

            string relPath = PatchFileSystem.NormalizeRelativePath(Path.GetRelativePath(fullGameDir, fullPath));
            if (relPath.StartsWith(".git/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            allCandidates.Add(new TargetFile(relPath, fullPath));
        }

        allCandidates.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.RelativePath, b.RelativePath));

        var englishPreferred = allCandidates.Where(c => IsEnglishLocalePath(c.RelativePath)).ToList();
        return englishPreferred.Count > 0 ? englishPreferred : allCandidates;
    }

    private static bool IsEnglishLocalePath(string normalizedRelativePath)
    {
        string[] segments = normalizedRelativePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < segments.Length - 1; i++)
        {
            string seg = segments[i];
            if (seg.Equals("en", StringComparison.OrdinalIgnoreCase) ||
                seg.Equals("en-US", StringComparison.OrdinalIgnoreCase) ||
                seg.Equals("en_US", StringComparison.OrdinalIgnoreCase) ||
                seg.Equals("en-GB", StringComparison.OrdinalIgnoreCase) ||
                seg.Equals("en_GB", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string BuildEntryKey(string relativePath, string nsName, string keyName) =>
        $"{relativePath}::{nsName}::{keyName}";

    private static int CountExtractableEntries(LocresDocument doc)
    {
        int count = 0;
        foreach (LocresNamespace ns in doc.Namespaces)
        {
            foreach (LocresKeyEntry keyEntry in ns.Keys)
            {
                if (!string.IsNullOrWhiteSpace(doc.LocalizedStrings[keyEntry.LocalizedStringIndex].Text))
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static LocresDocument ReadLocres(byte[] data)
    {
        if (data.Length < MinHeaderBytes)
        {
            throw new InvalidDataException("Unreal .locres file is too short to contain a valid header.");
        }

        for (int i = 0; i < LocresMagic.Length; i++)
        {
            if (data[i] != LocresMagic[i])
            {
                throw new InvalidDataException("Unreal .locres magic header mismatch.");
            }
        }

        using var ms = new MemoryStream(data, writable: false);
        using var reader = new BinaryReader(ms, Encoding.UTF8, leaveOpen: true);

        ms.Position = LocresMagic.Length;
        byte version = reader.ReadByte();
        if (version is < VersionCompact or > VersionOptimizedCityHash64Utf16)
        {
            throw new InvalidDataException($"Unsupported Unreal .locres version: {version}.");
        }

        long localizedStringArrayOffset = reader.ReadInt64();
        if (localizedStringArrayOffset < MinHeaderBytes || localizedStringArrayOffset > ms.Length)
        {
            throw new InvalidDataException($"Invalid .locres string table offset: {localizedStringArrayOffset}.");
        }

        long namespacesStartPos = ms.Position;

        // Read localized string array first so we can validate key indices while parsing namespaces.
        ms.Position = localizedStringArrayOffset;
        int stringCount = reader.ReadInt32();
        if (stringCount < 0 || stringCount > MaxReasonableCount)
        {
            throw new InvalidDataException($"Invalid .locres localized string count: {stringCount}.");
        }

        var localizedStrings = new List<LocresStringEntry>(stringCount);
        for (int i = 0; i < stringCount; i++)
        {
            (string text, bool isUtf16) = ReadFString(reader);
            int refCount = version >= VersionOptimized ? reader.ReadInt32() : 1;
            localizedStrings.Add(new LocresStringEntry(text, isUtf16, refCount));
        }

        // Read namespaces and keys.
        ms.Position = namespacesStartPos;
        if (version >= VersionOptimized)
        {
            _ = reader.ReadUInt32(); // EntriesCount
        }

        uint namespaceCount = reader.ReadUInt32();
        if (namespaceCount > MaxReasonableCount)
        {
            throw new InvalidDataException($"Invalid .locres namespace count: {namespaceCount}.");
        }

        var namespaces = new List<LocresNamespace>((int)namespaceCount);
        for (uint n = 0; n < namespaceCount; n++)
        {
            uint nsHash = version >= VersionOptimized ? reader.ReadUInt32() : 0;
            (string nsName, bool nsIsUtf16) = ReadFString(reader);
            uint keyCount = reader.ReadUInt32();
            if (keyCount > MaxReasonableCount)
            {
                throw new InvalidDataException($"Invalid .locres key count: {keyCount}.");
            }

            var keys = new List<LocresKeyEntry>((int)keyCount);
            for (uint k = 0; k < keyCount; k++)
            {
                uint keyHash = version >= VersionOptimized ? reader.ReadUInt32() : 0;
                (string keyName, bool keyIsUtf16) = ReadFString(reader);
                uint sourceStringHash = reader.ReadUInt32();
                int localizedStringIndex = reader.ReadInt32();

                if (localizedStringIndex < 0 || localizedStringIndex >= localizedStrings.Count)
                {
                    throw new InvalidDataException(
                        $"Out-of-range localized string index {localizedStringIndex} (table size {localizedStrings.Count}).");
                }

                keys.Add(new LocresKeyEntry(keyHash, keyName, keyIsUtf16, sourceStringHash, localizedStringIndex));
            }

            namespaces.Add(new LocresNamespace(nsHash, nsName, nsIsUtf16, keys));
        }

        return new LocresDocument(version, namespaces, localizedStrings);
    }

    private static byte[] WriteLocres(LocresDocument doc)
    {
        using var ms = new MemoryStream();
        using var writer = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);

        writer.Write(LocresMagic);
        writer.Write(doc.Version);

        long offsetPlaceholderPos = ms.Position;
        writer.Write(0L); // Placeholder for LocalizedStringArrayOffset

        if (doc.Version >= VersionOptimized)
        {
            uint totalEntries = 0;
            foreach (LocresNamespace ns in doc.Namespaces)
            {
                totalEntries += (uint)ns.Keys.Count;
            }

            writer.Write(totalEntries);
        }

        writer.Write((uint)doc.Namespaces.Count);
        foreach (LocresNamespace ns in doc.Namespaces)
        {
            if (doc.Version >= VersionOptimized)
            {
                writer.Write(ns.Hash);
            }

            WriteFString(writer, ns.Name, ns.IsUtf16);
            writer.Write((uint)ns.Keys.Count);

            foreach (LocresKeyEntry keyEntry in ns.Keys)
            {
                if (doc.Version >= VersionOptimized)
                {
                    writer.Write(keyEntry.Hash);
                }

                WriteFString(writer, keyEntry.Key, keyEntry.IsUtf16);
                writer.Write(keyEntry.SourceStringHash);
                writer.Write(keyEntry.LocalizedStringIndex);
            }
        }

        long stringArrayOffset = ms.Position;
        writer.Write(doc.LocalizedStrings.Count);
        foreach (LocresStringEntry strEntry in doc.LocalizedStrings)
        {
            WriteFString(writer, strEntry.Text, strEntry.IsUtf16 || NeedsUtf16(strEntry.Text));
            if (doc.Version >= VersionOptimized)
            {
                writer.Write(strEntry.RefCount);
            }
        }

        writer.Flush();
        ms.Position = offsetPlaceholderPos;
        writer.Write(stringArrayOffset);
        writer.Flush();

        return ms.ToArray();
    }

    private static (string Text, bool IsUtf16) ReadFString(BinaryReader reader)
    {
        int length = reader.ReadInt32();
        if (length == 0)
        {
            return (string.Empty, false);
        }

        long remaining = reader.BaseStream.Length - reader.BaseStream.Position;
        if (length > 0)
        {
            if (length > remaining)
            {
                throw new InvalidDataException($"FString ASCII/UTF-8 length {length} exceeds remaining bytes {remaining}.");
            }

            byte[] bytes = reader.ReadBytes(length);
            if (bytes.Length != length)
            {
                throw new InvalidDataException("Unexpected end of stream while reading ASCII/UTF-8 FString.");
            }

            int decodedLen = bytes[length - 1] == 0 ? length - 1 : length;
            return (Encoding.UTF8.GetString(bytes, 0, decodedLen), false);
        }

        if (length == int.MinValue)
        {
            throw new InvalidDataException("Invalid FString length (int.MinValue).");
        }

        int charCount = -length;
        long byteCountLong = (long)charCount * 2L;
        if (byteCountLong > remaining)
        {
            throw new InvalidDataException($"FString UTF-16LE byte length {byteCountLong} exceeds remaining bytes {remaining}.");
        }

        int byteCount = (int)byteCountLong;
        byte[] utf16Bytes = reader.ReadBytes(byteCount);
        if (utf16Bytes.Length != byteCount)
        {
            throw new InvalidDataException("Unexpected end of stream while reading UTF-16LE FString.");
        }

        int decodedBytes = byteCount >= 2 && utf16Bytes[byteCount - 2] == 0 && utf16Bytes[byteCount - 1] == 0
            ? byteCount - 2
            : byteCount;
        return (Encoding.Unicode.GetString(utf16Bytes, 0, decodedBytes), true);
    }

    private static void WriteFString(BinaryWriter writer, string value, bool forceUtf16)
    {
        if (string.IsNullOrEmpty(value))
        {
            writer.Write(0);
            return;
        }

        if (forceUtf16 || NeedsUtf16(value))
        {
            byte[] utf16Bytes = Encoding.Unicode.GetBytes(value);
            int charCountWithNull = (utf16Bytes.Length / 2) + 1;
            writer.Write(-charCountWithNull);
            writer.Write(utf16Bytes);
            writer.Write((ushort)0);
        }
        else
        {
            byte[] asciiBytes = Encoding.ASCII.GetBytes(value);
            writer.Write(asciiBytes.Length + 1);
            writer.Write(asciiBytes);
            writer.Write((byte)0);
        }
    }

    private static bool NeedsUtf16(string value)
    {
        foreach (char c in value)
        {
            if (c > 0x7F)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsIgnoredFileName(string fileName) =>
        fileName.Equals(BackupManager.ManifestFileName, StringComparison.OrdinalIgnoreCase) ||
        fileName.EndsWith(BackupManager.BackupExtension, StringComparison.OrdinalIgnoreCase);

    private static bool IsLocresOrIoException(Exception ex) =>
        ex is InvalidDataException or EndOfStreamException or IOException or UnauthorizedAccessException;

    private readonly record struct TargetFile(string RelativePath, string FullPath);

    private sealed class LocresDocument(
        byte version,
        List<LocresNamespace> namespaces,
        List<LocresStringEntry> localizedStrings)
    {
        public byte Version { get; } = version;
        public List<LocresNamespace> Namespaces { get; } = namespaces;
        public List<LocresStringEntry> LocalizedStrings { get; } = localizedStrings;
    }

    private sealed class LocresNamespace(uint hash, string name, bool isUtf16, List<LocresKeyEntry> keys)
    {
        public uint Hash { get; } = hash;
        public string Name { get; } = name;
        public bool IsUtf16 { get; } = isUtf16;
        public List<LocresKeyEntry> Keys { get; } = keys;
    }

    private sealed class LocresKeyEntry(
        uint hash,
        string key,
        bool isUtf16,
        uint sourceStringHash,
        int localizedStringIndex)
    {
        public uint Hash { get; } = hash;
        public string Key { get; } = key;
        public bool IsUtf16 { get; } = isUtf16;
        public uint SourceStringHash { get; } = sourceStringHash;
        public int LocalizedStringIndex { get; set; } = localizedStringIndex;
    }

    private sealed class LocresStringEntry(string text, bool isUtf16, int refCount)
    {
        public string Text { get; set; } = text;
        public bool IsUtf16 { get; set; } = isUtf16;
        public int RefCount { get; set; } = refCount;
    }
}
