using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using VelcoTranslate.Core.Patching.Models;

namespace VelcoTranslate.Core.Patching.Handlers;

/// <summary>
/// Static patch handler for Ren'Py (.rpy) script and translation files inside the game/ directory.
/// Preserves indentation, speaker tags, [variables], {tags}, and %s placeholders.
/// </summary>
public sealed partial class RenPyScriptHandler : IGamePatchHandler
{
    [GeneratedRegex(@"^(?<prefix>\s*(?:(?:[A-Za-z_][A-Za-z0-9_]*|old|new)\s+)?)""(?<text>(?:[^""\\]|\\.)+)""(?<suffix>\s*(?:#.*)?)$", RegexOptions.CultureInvariant)]
    private static partial Regex DialogueLineRegex();

    private static readonly string[] AssetExtensions =
    {
        ".png", ".jpg", ".jpeg", ".webp", ".ogg", ".mp3", ".wav", ".mp4", ".webm", ".ttf", ".otf", ".rpy", ".rpyc"
    };

    public string EngineName => "Ren'Py (.rpy)";
    public int Priority => 72;

    public GameDetectionResult Detect(string gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
            return new GameDetectionResult(false, EngineName, "Directory not found.", 0, Array.Empty<string>());

        string fullDir = Path.GetFullPath(gameDirectory);
        string gameSubDir = Path.Combine(fullDir, "game");
        if (!Directory.Exists(gameSubDir))
            return new GameDetectionResult(false, EngineName, "No Ren'Py 'game/' directory found.", 0, Array.Empty<string>());

        var files = Directory.EnumerateFiles(gameSubDir, "*.rpy", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(fullDir, f))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (files.Count == 0)
            return new GameDetectionResult(false, EngineName, "No .rpy script files found.", 0, Array.Empty<string>());

        int count = Extract(fullDir, files).Count;
        return new GameDetectionResult(
            true,
            EngineName,
            $"Detected {files.Count} Ren'Py .rpy file(s) ({count} entries).",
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

            string[] lines = File.ReadAllLines(fullPath);
            for (int i = 0; i < lines.Length; i++)
            {
                if (TryMatchTranslatableLine(lines[i], out _, out string text, out _))
                {
                    entries.Add(new PatchEntry($"{relPath}::L{i + 1}", UnescapeRpy(text), relPath));
                }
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

            string[] lines = File.ReadAllLines(fullPath);
            bool modified = false;

            for (int i = 0; i < lines.Length; i++)
            {
                string key = $"{relPath}::L{i + 1}";
                if (!translations.TryGetValue(key, out string? replacement) || string.IsNullOrWhiteSpace(replacement))
                    continue;

                if (TryMatchTranslatableLine(lines[i], out string prefix, out _, out string suffix))
                {
                    lines[i] = $"{prefix}\"{EscapeRpy(replacement)}\"{suffix}";
                    modified = true;
                    injected++;
                }
            }

            if (modified)
            {
                File.WriteAllLines(fullPath, lines);
            }
        }

        return injected;
    }

    private static bool TryMatchTranslatableLine(string line, out string prefix, out string text, out string suffix)
    {
        prefix = string.Empty;
        text = string.Empty;
        suffix = string.Empty;

        string trimmed = line.TrimStart();
        if (string.IsNullOrWhiteSpace(trimmed) ||
            trimmed.StartsWith('#') ||
            trimmed.StartsWith('$') ||
            trimmed.StartsWith("define ", StringComparison.Ordinal) ||
            trimmed.StartsWith("default ", StringComparison.Ordinal) ||
            trimmed.StartsWith("image ", StringComparison.Ordinal) ||
            trimmed.StartsWith("scene ", StringComparison.Ordinal) ||
            trimmed.StartsWith("show ", StringComparison.Ordinal) ||
            trimmed.StartsWith("play ", StringComparison.Ordinal) ||
            trimmed.StartsWith("python:", StringComparison.Ordinal))
        {
            return false;
        }

        Match match = DialogueLineRegex().Match(line);
        if (!match.Success) return false;

        string candidate = match.Groups["text"].Value;
        if (string.IsNullOrWhiteSpace(candidate)) return false;

        foreach (string ext in AssetExtensions)
        {
            if (candidate.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        prefix = match.Groups["prefix"].Value;
        text = candidate;
        suffix = match.Groups["suffix"].Value;
        return true;
    }

    private static string UnescapeRpy(string raw) => raw.Replace("\\\"", "\"");
    private static string EscapeRpy(string value) => value.Replace("\\\"", "\"").Replace("\"", "\\\"");
}
