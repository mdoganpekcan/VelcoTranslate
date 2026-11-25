using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace VelcoTranslate.Core.Patching;

public readonly record struct RichTextSegment(int Index, int Start, int Length, string Text);

public static partial class RichTextSegmentHelper
{
    [GeneratedRegex(@"<[^>]+>", RegexOptions.CultureInvariant)]
    private static partial Regex TagRegex();

    public static IReadOnlyList<RichTextSegment> ExtractSegments(string line)
    {
        if (string.IsNullOrEmpty(line))
        {
            return Array.Empty<RichTextSegment>();
        }

        var segments = new List<RichTextSegment>();
        int cursor = 0;

        foreach (Match match in TagRegex().Matches(line))
        {
            TryAddSegment(line, cursor, match.Index, segments);
            cursor = match.Index + match.Length;
        }

        TryAddSegment(line, cursor, line.Length, segments);
        return segments;
    }

    public static (int Updated, string ModifiedLine) InjectSegments(
        string line,
        Func<int, string?> resolveTranslation)
    {
        ArgumentNullException.ThrowIfNull(resolveTranslation);

        IReadOnlyList<RichTextSegment> segments = ExtractSegments(line);
        if (segments.Count == 0)
        {
            return (0, line);
        }

        var sb = new StringBuilder(line.Length + 32);
        int cursor = 0;
        int updated = 0;

        foreach (RichTextSegment seg in segments)
        {
            sb.Append(line, cursor, seg.Start - cursor);

            string? translated = resolveTranslation(seg.Index);
            if (translated is not null)
            {
                sb.Append(SanitizeSegmentTranslation(translated));
                updated++;
            }
            else
            {
                sb.Append(line, seg.Start, seg.Length);
            }

            cursor = seg.Start + seg.Length;
        }

        sb.Append(line, cursor, line.Length - cursor);
        return (updated, updated > 0 ? sb.ToString() : line);
    }

    private static void TryAddSegment(string line, int runStart, int runEnd, List<RichTextSegment> segments)
    {
        int trimmedStart = runStart;
        while (trimmedStart < runEnd && char.IsWhiteSpace(line[trimmedStart]))
        {
            trimmedStart++;
        }

        int trimmedEnd = runEnd;
        while (trimmedEnd > trimmedStart && char.IsWhiteSpace(line[trimmedEnd - 1]))
        {
            trimmedEnd--;
        }

        if (trimmedEnd <= trimmedStart)
        {
            return;
        }

        string trimmed = line[trimmedStart..trimmedEnd];
        if (!IsTranslatableSegment(trimmed))
        {
            return;
        }

        segments.Add(new RichTextSegment(segments.Count, trimmedStart, trimmedEnd - trimmedStart, trimmed));
    }

    private static bool IsTranslatableSegment(string trimmed)
    {
        if (string.IsNullOrWhiteSpace(trimmed) || trimmed == "_")
        {
            return false;
        }

        if (decimal.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
        {
            return false;
        }

        foreach (char c in trimmed)
        {
            if (char.IsLetter(c))
            {
                return true;
            }
        }

        return false;
    }

    private static string SanitizeSegmentTranslation(string translated) =>
        translated
            .Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal);
}
