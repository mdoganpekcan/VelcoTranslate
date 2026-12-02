using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using VelcoTranslate.Core.Patching.Models;

namespace VelcoTranslate.Core.Patching.Handlers;

/// <summary>
/// Static patch handler for RPG Maker MV (www/data/*.json) and RPG Maker MZ (data/*.json).
/// Preserves RPG Maker escape codes (\N[n], \C[n], \V[n], \I[n], \., \|, \\) and JSON layout.
/// </summary>
public sealed class RpgMakerJsonHandler : IGamePatchHandler
{
    private static readonly string[] TranslatableFieldNames =
    {
        "name", "nickname", "profile", "description",
        "message1", "message2", "message3", "message4",
        "gameTitle"
    };

    private static readonly HashSet<string> TranslatableFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Actors.json", "Classes.json", "Skills.json", "Items.json",
        "Weapons.json", "Armors.json", "Enemies.json", "States.json",
        "CommonEvents.json", "System.json"
    };

    public string EngineName => "RPG Maker (MV/MZ)";
    public int Priority => 75;

    public GameDetectionResult Detect(string gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
            return new GameDetectionResult(false, EngineName, "Directory not found.", 0, Array.Empty<string>());

        string fullDir = Path.GetFullPath(gameDirectory);
        string? dataDir = ResolveDataDirectory(fullDir);
        if (dataDir == null)
            return new GameDetectionResult(false, EngineName, "No RPG Maker MV/MZ data directory found.", 0, Array.Empty<string>());

        List<string> files = EnumerateTargetFiles(fullDir, dataDir);
        if (files.Count == 0)
            return new GameDetectionResult(false, EngineName, "No translatable RPG Maker JSON files found.", 0, Array.Empty<string>());

        int count = Extract(fullDir, files).Count;
        return new GameDetectionResult(
            true,
            EngineName,
            $"Detected {files.Count} RPG Maker JSON file(s) ({count} entries).",
            count,
            files);
    }

    public IReadOnlyList<PatchEntry> Extract(string gameDirectory, IReadOnlyList<string>? explicitFiles = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        string fullDir = Path.GetFullPath(gameDirectory);

        IEnumerable<string> relFiles = explicitFiles ?? Detect(fullDir).TargetFiles;
        var entries = new List<PatchEntry>();

        foreach (string relPath in relFiles)
        {
            string fullPath = Path.Combine(fullDir, relPath);
            if (!File.Exists(fullPath)) continue;

            try
            {
                JsonNode? root = JsonNode.Parse(File.ReadAllText(fullPath));
                if (root == null) continue;

                WalkNode(root, "$", relPath, entries, translations: null);
            }
            catch
            {
                // Skip malformed JSON files gracefully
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
        if (translations.Count == 0) return 0;

        string fullDir = Path.GetFullPath(gameDirectory);
        IEnumerable<string> relFiles = explicitFiles ?? Detect(fullDir).TargetFiles;
        int injected = 0;

        foreach (string relPath in relFiles)
        {
            string fullPath = Path.Combine(fullDir, relPath);
            if (!File.Exists(fullPath)) continue;

            try
            {
                JsonNode? root = JsonNode.Parse(File.ReadAllText(fullPath));
                if (root == null) continue;

                int fileUpdates = WalkNode(root, "$", relPath, entries: null, translations: translations);
                if (fileUpdates > 0)
                {
                    File.WriteAllText(fullPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = false }));
                    injected += fileUpdates;
                }
            }
            catch
            {
                // Skip malformed JSON files gracefully
            }
        }

        return injected;
    }

    private static string? ResolveDataDirectory(string fullDir)
    {
        string mvData = Path.Combine(fullDir, "www", "data");
        if (Directory.Exists(mvData) && File.Exists(Path.Combine(mvData, "System.json")))
            return mvData;

        string mzData = Path.Combine(fullDir, "data");
        if (Directory.Exists(mzData) && File.Exists(Path.Combine(mzData, "System.json")))
            return mzData;

        return null;
    }

    private static List<string> EnumerateTargetFiles(string fullDir, string dataDir)
    {
        var result = new List<string>();
        foreach (string file in Directory.EnumerateFiles(dataDir, "*.json", SearchOption.TopDirectoryOnly))
        {
            string name = Path.GetFileName(file);
            if (TranslatableFiles.Contains(name) ||
                (name.StartsWith("Map", StringComparison.OrdinalIgnoreCase) && !name.Equals("MapInfos.json", StringComparison.OrdinalIgnoreCase)))
            {
                result.Add(Path.GetRelativePath(fullDir, file));
            }
        }

        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }

    private static int WalkNode(
        JsonNode node,
        string path,
        string relPath,
        List<PatchEntry>? entries,
        IReadOnlyDictionary<string, string>? translations)
    {
        int updated = 0;

        if (node is JsonArray arr)
        {
            for (int i = 0; i < arr.Count; i++)
            {
                if (arr[i] is JsonNode child)
                {
                    updated += WalkNode(child, $"{path}[{i}]", relPath, entries, translations);
                }
            }
            return updated;
        }

        if (node is not JsonObject obj)
            return 0;

        // RPG Maker event commands (code 401 = Show Text, 405 = Scrolling Text, 102 = Show Choices)
        if (obj.TryGetPropertyValue("code", out var codeNode) &&
            codeNode is JsonValue codeVal &&
            codeVal.TryGetValue<int>(out int code) &&
            obj.TryGetPropertyValue("parameters", out var paramsNode) &&
            paramsNode is JsonArray paramsArr)
        {
            if ((code == 401 || code == 405) && paramsArr.Count > 0 && paramsArr[0] is JsonValue textVal && textVal.TryGetValue<string>(out string? line) && !string.IsNullOrWhiteSpace(line))
            {
                string key = $"{relPath}::{path}.parameters[0]";
                if (entries != null)
                {
                    entries.Add(new PatchEntry(key, line, relPath));
                }
                else if (translations != null && translations.TryGetValue(key, out string? replacement) && !string.IsNullOrWhiteSpace(replacement))
                {
                    paramsArr[0] = JsonValue.Create(replacement);
                    updated++;
                }
            }
            else if (code == 102 && paramsArr.Count > 0 && paramsArr[0] is JsonArray choicesArr)
            {
                for (int c = 0; c < choicesArr.Count; c++)
                {
                    if (choicesArr[c] is JsonValue choiceVal && choiceVal.TryGetValue<string>(out string? choiceText) && !string.IsNullOrWhiteSpace(choiceText))
                    {
                        string key = $"{relPath}::{path}.parameters[0][{c}]";
                        if (entries != null)
                        {
                            entries.Add(new PatchEntry(key, choiceText, relPath));
                        }
                        else if (translations != null && translations.TryGetValue(key, out string? replacement) && !string.IsNullOrWhiteSpace(replacement))
                        {
                            choicesArr[c] = JsonValue.Create(replacement);
                            updated++;
                        }
                    }
                }
            }
        }

        foreach (string field in TranslatableFieldNames)
        {
            if (obj.TryGetPropertyValue(field, out var valNode) &&
                valNode is JsonValue strVal &&
                strVal.TryGetValue<string>(out string? str) &&
                !string.IsNullOrWhiteSpace(str))
            {
                string key = $"{relPath}::{path}.{field}";
                if (entries != null)
                {
                    entries.Add(new PatchEntry(key, str, relPath));
                }
                else if (translations != null && translations.TryGetValue(key, out string? replacement) && !string.IsNullOrWhiteSpace(replacement))
                {
                    obj[field] = JsonValue.Create(replacement);
                    updated++;
                }
            }
        }

        foreach (var prop in obj.ToList())
        {
            if (prop.Value is JsonObject || prop.Value is JsonArray)
            {
                updated += WalkNode(prop.Value, $"{path}.{prop.Key}", relPath, entries, translations);
            }
        }

        return updated;
    }
}
