using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using VelcoTranslate.Core.Patching.Models;

namespace VelcoTranslate.Core.Patching.Handlers.Formats;

internal static class JsonTextCodec
{
    private static readonly JsonDocumentOptions ParseOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static void Extract(string content, string relPath, List<PatchEntry> entries)
    {
        JsonNode? root = JsonNode.Parse(content, documentOptions: ParseOptions);
        if (root is null)
        {
            return;
        }

        TraverseForExtract(root, string.Empty, relPath, entries);
    }

    public static (int Updated, string? Content) Inject(
        DetectedFileText detected,
        string relPath,
        IReadOnlyDictionary<string, string> translations)
    {
        JsonNode? root = JsonNode.Parse(detected.Content, documentOptions: ParseOptions);
        if (root is null)
        {
            return (0, null);
        }

        int updated = 0;
        if (root is JsonValue rootVal && rootVal.TryGetValue<string>(out string? rootStr) && !string.IsNullOrWhiteSpace(rootStr))
        {
            string rootKey = $"{relPath}::";
            if (translations.TryGetValue(rootKey, out string? translatedRoot))
            {
                root = JsonValue.Create(translatedRoot);
                updated = 1;
            }
        }
        else
        {
            updated = TraverseForInject(root, string.Empty, relPath, translations);
        }

        if (updated == 0 || root is null)
        {
            return (0, null);
        }

        string json = root.ToJsonString(WriteOptions);
        json = PatchFileSystem.NormalizeNewLines(json, detected.NewLine);
        return (updated, json);
    }

    private static void TraverseForExtract(JsonNode? node, string pointer, string relPath, List<PatchEntry> entries)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (KeyValuePair<string, JsonNode?> kvp in obj)
                {
                    TraverseForExtract(kvp.Value, AppendPointerSegment(pointer, kvp.Key), relPath, entries);
                }
                break;

            case JsonArray arr:
                for (int i = 0; i < arr.Count; i++)
                {
                    TraverseForExtract(arr[i], $"{pointer}/{i}", relPath, entries);
                }
                break;

            case JsonValue val when val.TryGetValue<string>(out string? str) && !string.IsNullOrWhiteSpace(str):
                entries.Add(new PatchEntry($"{relPath}::{pointer}", str, relPath));
                break;
        }
    }

    private static int TraverseForInject(
        JsonNode node,
        string pointer,
        string relPath,
        IReadOnlyDictionary<string, string> translations)
    {
        int updated = 0;

        if (node is JsonObject obj)
        {
            var keys = obj.Select(kvp => kvp.Key).ToList();
            foreach (string propName in keys)
            {
                JsonNode? child = obj[propName];
                string childPointer = AppendPointerSegment(pointer, propName);

                if (child is JsonValue val && val.TryGetValue<string>(out string? str) && !string.IsNullOrWhiteSpace(str))
                {
                    string entryKey = $"{relPath}::{childPointer}";
                    if (translations.TryGetValue(entryKey, out string? translated))
                    {
                        obj[propName] = JsonValue.Create(translated);
                        updated++;
                    }
                }
                else if (child is not null)
                {
                    updated += TraverseForInject(child, childPointer, relPath, translations);
                }
            }
        }
        else if (node is JsonArray arr)
        {
            for (int i = 0; i < arr.Count; i++)
            {
                JsonNode? child = arr[i];
                string childPointer = $"{pointer}/{i}";

                if (child is JsonValue val && val.TryGetValue<string>(out string? str) && !string.IsNullOrWhiteSpace(str))
                {
                    string entryKey = $"{relPath}::{childPointer}";
                    if (translations.TryGetValue(entryKey, out string? translated))
                    {
                        arr[i] = JsonValue.Create(translated);
                        updated++;
                    }
                }
                else if (child is not null)
                {
                    updated += TraverseForInject(child, childPointer, relPath, translations);
                }
            }
        }

        return updated;
    }

    // RFC 6901 JSON Pointer encoding: '~' -> '~0', '/' -> '~1'
    private static string AppendPointerSegment(string parentPointer, string segment)
    {
        string escaped = segment
            .Replace("~", "~0", StringComparison.Ordinal)
            .Replace("/", "~1", StringComparison.Ordinal);
        return $"{parentPointer}/{escaped}";
    }
}
