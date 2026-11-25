using System.Text;
using VelcoTranslate.Core.Patching.Models;

namespace VelcoTranslate.Core.Patching.Handlers.Formats;

internal static class PoTextCodec
{
    private sealed record PoBlock(int EntryIndex, string MsgId, int MsgStrStartLine, int MsgStrEndLine);

    public static void Extract(string content, string relPath, List<PatchEntry> entries)
    {
        string[] lines = PatchFileSystem.SplitLines(content);
        List<PoBlock> blocks = ParseBlocks(lines);

        foreach (PoBlock block in blocks)
        {
            if (string.IsNullOrEmpty(block.MsgId))
            {
                continue;
            }

            entries.Add(new PatchEntry($"{relPath}::po:{block.EntryIndex}", block.MsgId, relPath));
        }
    }

    public static (int Updated, string? Content) Inject(
        DetectedFileText detected,
        string relPath,
        IReadOnlyDictionary<string, string> translations)
    {
        string[] lines = PatchFileSystem.SplitLines(detected.Content);
        List<PoBlock> blocks = ParseBlocks(lines);

        var replacements = new Dictionary<int, (int EndLine, string NewLineText)>();
        int updated = 0;

        foreach (PoBlock block in blocks)
        {
            if (string.IsNullOrEmpty(block.MsgId))
            {
                continue;
            }

            string key = $"{relPath}::po:{block.EntryIndex}";
            if (translations.TryGetValue(key, out string? translated))
            {
                replacements[block.MsgStrStartLine] = (block.MsgStrEndLine, $"msgstr \"{Escape(translated)}\"");
                updated++;
            }
        }

        if (updated == 0)
        {
            return (0, null);
        }

        var outputLines = new List<string>(lines.Length);
        int i = 0;
        while (i < lines.Length)
        {
            if (replacements.TryGetValue(i, out (int EndLine, string NewLineText) rep))
            {
                outputLines.Add(rep.NewLineText);
                i = rep.EndLine + 1;
            }
            else
            {
                outputLines.Add(lines[i]);
                i++;
            }
        }

        return (updated, string.Join(detected.NewLine, outputLines));
    }

    private static List<PoBlock> ParseBlocks(string[] lines)
    {
        var blocks = new List<PoBlock>();
        int entryIndex = 0;
        int i = 0;

        while (i < lines.Length)
        {
            string trimmed = lines[i].Trim();
            if (!trimmed.StartsWith("msgid ", StringComparison.Ordinal))
            {
                i++;
                continue;
            }

            var msgIdBuilder = new StringBuilder();
            if (TryExtractQuotedLiteral(trimmed["msgid ".Length..], out string firstPart))
            {
                msgIdBuilder.Append(Unescape(firstPart));
            }

            i++;
            while (i < lines.Length && TryExtractQuotedLiteral(lines[i].Trim(), out string contPart))
            {
                msgIdBuilder.Append(Unescape(contPart));
                i++;
            }

            if (i < lines.Length && lines[i].Trim().StartsWith("msgstr ", StringComparison.Ordinal))
            {
                int msgStrStart = i;
                int msgStrEnd = i;
                i++;

                while (i < lines.Length && TryExtractQuotedLiteral(lines[i].Trim(), out _))
                {
                    msgStrEnd = i;
                    i++;
                }

                blocks.Add(new PoBlock(entryIndex++, msgIdBuilder.ToString(), msgStrStart, msgStrEnd));
            }
        }

        return blocks;
    }

    private static bool TryExtractQuotedLiteral(string text, out string inner)
    {
        string trimmed = text.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
        {
            inner = trimmed[1..^1];
            return true;
        }

        inner = string.Empty;
        return false;
    }

    private static string Unescape(string escaped)
    {
        var sb = new StringBuilder(escaped.Length);
        for (int i = 0; i < escaped.Length; i++)
        {
            if (escaped[i] == '\\' && i + 1 < escaped.Length)
            {
                char next = escaped[++i];
                sb.Append(next switch
                {
                    'n' => '\n',
                    'r' => '\r',
                    't' => '\t',
                    '"' => '"',
                    '\\' => '\\',
                    _ => next
                });
            }
            else
            {
                sb.Append(escaped[i]);
            }
        }

        return sb.ToString();
    }

    private static string Escape(string raw)
    {
        return raw
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\t", "\\t", StringComparison.Ordinal);
    }
}
