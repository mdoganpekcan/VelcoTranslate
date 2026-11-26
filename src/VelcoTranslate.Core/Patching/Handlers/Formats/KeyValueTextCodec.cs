using System.Globalization;
using System.Text.RegularExpressions;
using VelcoTranslate.Core.Patching.Models;

namespace VelcoTranslate.Core.Patching.Handlers.Formats;

internal static partial class KeyValueTextCodec
{
    [GeneratedRegex(@"<[^>]+>", RegexOptions.CultureInvariant)]
    private static partial Regex MarkupTagRegex();

    public static void Extract(string content, string relPath, List<PatchEntry> entries)
    {
        string[] lines = PatchFileSystem.SplitLines(content);

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (IsSkippableLine(line))
            {
                continue;
            }

            if (IsMarkupLine(line))
            {
                foreach (RichTextSegment seg in RichTextSegmentHelper.ExtractSegments(line))
                {
                    entries.Add(new PatchEntry($"{relPath}::line:{i}::seg:{seg.Index}", seg.Text, relPath));
                }

                continue;
            }

            int eqIndex = line.IndexOf('=');
            if (eqIndex < 0 && IsBlockHeaderBeforeOpeningBrace(lines, i))
            {
                continue;
            }

            string value = eqIndex > 0 ? line[(eqIndex + 1)..] : line;
            if (string.IsNullOrWhiteSpace(value) || IsNumericOnly(value))
            {
                continue;
            }

            entries.Add(new PatchEntry($"{relPath}::line:{i}", value, relPath));
        }
    }

    public static (int Updated, string? Content) Inject(
        DetectedFileText detected,
        string relPath,
        IReadOnlyDictionary<string, string> translations)
    {
        string[] lines = PatchFileSystem.SplitLines(detected.Content);
        int updated = 0;

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (IsSkippableLine(line))
            {
                continue;
            }

            if (IsMarkupLine(line))
            {
                (int segUpdated, string modifiedLine) = RichTextSegmentHelper.InjectSegments(
                    line,
                    segIndex => translations.TryGetValue($"{relPath}::line:{i}::seg:{segIndex}", out string? t) ? t : null);
                if (segUpdated > 0)
                {
                    lines[i] = modifiedLine;
                    updated += segUpdated;
                }

                continue;
            }

            string key = $"{relPath}::line:{i}";
            if (!translations.TryGetValue(key, out string? translated))
            {
                continue;
            }

            int eqIndex = line.IndexOf('=');
            lines[i] = eqIndex > 0 ? line[..(eqIndex + 1)] + translated : translated;
            updated++;
        }

        if (updated == 0)
        {
            return (0, null);
        }

        return (updated, string.Join(detected.NewLine, lines));
    }

    private static bool IsMarkupLine(string line)
    {
        Match tagMatch = MarkupTagRegex().Match(line);
        if (!tagMatch.Success)
        {
            return false;
        }

        int eqIndex = line.IndexOf('=');
        return eqIndex < 0 || tagMatch.Index < eqIndex;
    }

    private static bool IsSkippableLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return true;
        }

        string trimmed = line.TrimStart();
        if (trimmed.StartsWith('#') || trimmed.StartsWith(';') || trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            return true;
        }

        string trimmedAll = trimmed.TrimEnd();
        return trimmedAll is "{" or "}";
    }

    private static bool IsBlockHeaderBeforeOpeningBrace(string[] lines, int index)
    {
        for (int j = index + 1; j < lines.Length; j++)
        {
            string next = lines[j].Trim();
            if (next.Length == 0)
            {
                continue;
            }

            return next == "{";
        }

        return false;
    }

    private static bool IsNumericOnly(string value)
    {
        ReadOnlySpan<char> trimmed = value.AsSpan().Trim();
        return trimmed.Length > 0 &&
               decimal.TryParse(trimmed, NumberStyles.Number, CultureInfo.InvariantCulture, out _);
    }
}
