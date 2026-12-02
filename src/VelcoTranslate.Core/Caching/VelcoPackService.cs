using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace VelcoTranslate.Core.Caching;

public sealed record VelcoPackMetadata(
    int FormatVersion,
    string GameName,
    string SourceLanguage,
    string TargetLanguage,
    string Author,
    DateTimeOffset CreatedUtc,
    int EntryCount);

public sealed record VelcoPackDocument(
    VelcoPackMetadata Metadata,
    Dictionary<string, string> Entries);

/// <summary>
/// Exports and imports shareable GZip-compressed .velcopack translation packs
/// so players can share cached/localized game strings for instant 0 ms lookups.
/// </summary>
public static class VelcoPackService
{
    public const int CurrentFormatVersion = 1;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    public static void ExportToFile(
        string filePath,
        VelcoPackMetadata metadata,
        IReadOnlyDictionary<string, string> entries)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(entries);

        var cleanEntries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in entries)
        {
            if (!string.IsNullOrWhiteSpace(kvp.Key) && !string.IsNullOrWhiteSpace(kvp.Value))
            {
                cleanEntries[kvp.Key.Trim()] = kvp.Value.Trim();
            }
        }

        var normalizedMeta = metadata with
        {
            FormatVersion = CurrentFormatVersion,
            EntryCount = cleanEntries.Count
        };

        var doc = new VelcoPackDocument(normalizedMeta, cleanEntries);
        byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(doc, JsonOptions);

        string? dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrWhiteSpace(dir) && !Directory.Exists(dir))
            Directory.CreateDirectory(dir);

        string tempPath = $"{filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var gzip = new GZipStream(fs, CompressionLevel.Optimal))
            {
                gzip.Write(jsonBytes, 0, jsonBytes.Length);
            }

            File.Move(tempPath, filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
        }
    }

    public static VelcoPackDocument ImportFromFile(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (!File.Exists(filePath))
            throw new FileNotFoundException("VelcoPack file not found.", filePath);

        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var gzip = new GZipStream(fs, CompressionMode.Decompress);
            using var reader = new StreamReader(gzip, Encoding.UTF8);
            string json = reader.ReadToEnd();

            VelcoPackDocument? doc = JsonSerializer.Deserialize<VelcoPackDocument>(json, JsonOptions);
            if (doc == null || doc.Metadata == null || doc.Entries == null)
                throw new InvalidDataException("Invalid .velcopack structure.");

            if (doc.Metadata.FormatVersion != CurrentFormatVersion)
                throw new InvalidDataException($"Unsupported .velcopack version: {doc.Metadata.FormatVersion}.");

            return doc;
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception ex) when (ex is JsonException or EndOfStreamException)
        {
            throw new InvalidDataException($"Corrupt .velcopack file: {ex.Message}", ex);
        }
    }

    public static VelcoPackMetadata ExportFromDiskCache(
        string filePath,
        DiskCacheService cache,
        string gameName,
        string sourceLanguage = "en",
        string targetLanguage = "tr",
        string author = "VelcoTranslate")
    {
        ArgumentNullException.ThrowIfNull(cache);
        IReadOnlyDictionary<string, string> entries = cache.ExportAll();
        var meta = new VelcoPackMetadata(
            CurrentFormatVersion,
            string.IsNullOrWhiteSpace(gameName) ? "Unknown Game" : gameName.Trim(),
            sourceLanguage,
            targetLanguage,
            string.IsNullOrWhiteSpace(author) ? "VelcoTranslate" : author.Trim(),
            DateTimeOffset.UtcNow,
            entries.Count);

        ExportToFile(filePath, meta, entries);
        return meta with { EntryCount = entries.Count };
    }

    public static (VelcoPackMetadata Metadata, int ImportedCount) ImportIntoDiskCache(
        string filePath,
        DiskCacheService cache,
        bool overwriteExisting = false)
    {
        ArgumentNullException.ThrowIfNull(cache);
        VelcoPackDocument doc = ImportFromFile(filePath);
        int imported = cache.ImportRange(doc.Entries, overwriteExisting);
        return (doc.Metadata, imported);
    }
}
