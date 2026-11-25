using System.Buffers;
using System.Globalization;
using System.Text;
using VelcoTranslate.Core.Patching.Models;

namespace VelcoTranslate.Core.Patching.Handlers.Formats;

internal static class CsvTextCodec
{
    private static readonly SearchValues<char> CsvSpecialChars = SearchValues.Create(",\"\r\n");

    public static void Extract(string content, string relPath, List<PatchEntry> entries)
    {
        (List<List<string>> rows, _) = ParseCsv(content);
        if (rows.Count == 0)
        {
            return;
        }

        int startRow = rows.Count > 1 ? 1 : 0;
        for (int r = startRow; r < rows.Count; r++)
        {
            List<string> row = rows[r];
            int startCol = row.Count > 1 ? 1 : 0;

            for (int c = startCol; c < row.Count; c++)
            {
                string cell = row[c];
                if (string.IsNullOrWhiteSpace(cell) || IsPurelyNumeric(cell))
                {
                    continue;
                }

                entries.Add(new PatchEntry($"{relPath}::row:{r}:col:{c}", cell, relPath));
            }
        }
    }

    public static (int Updated, string? Content) Inject(
        DetectedFileText detected,
        string relPath,
        IReadOnlyDictionary<string, string> translations)
    {
        (List<List<string>> rows, bool hasTrailingNewLine) = ParseCsv(detected.Content);
        if (rows.Count == 0)
        {
            return (0, null);
        }

        int updated = 0;
        int startRow = rows.Count > 1 ? 1 : 0;

        for (int r = startRow; r < rows.Count; r++)
        {
            List<string> row = rows[r];
            int startCol = row.Count > 1 ? 1 : 0;

            for (int c = startCol; c < row.Count; c++)
            {
                string key = $"{relPath}::row:{r}:col:{c}";
                if (translations.TryGetValue(key, out string? translated))
                {
                    row[c] = translated;
                    updated++;
                }
            }
        }

        if (updated == 0)
        {
            return (0, null);
        }

        return (updated, SerializeCsv(rows, detected.NewLine, hasTrailingNewLine));
    }

    private static (List<List<string>> Rows, bool HasTrailingNewLine) ParseCsv(string content)
    {
        var rows = new List<List<string>>();
        if (string.IsNullOrEmpty(content))
        {
            return (rows, false);
        }

        bool hasTrailingNewLine = content.EndsWith("\r\n", StringComparison.Ordinal) || content.EndsWith('\n');
        var currentRow = new List<string>();
        var currentField = new StringBuilder();
        bool inQuotes = false;
        int i = 0;

        while (i < content.Length)
        {
            char ch = content[i];

            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < content.Length && content[i + 1] == '"')
                    {
                        currentField.Append('"');
                        i += 2;
                    }
                    else
                    {
                        inQuotes = false;
                        i++;
                    }
                }
                else
                {
                    currentField.Append(ch);
                    i++;
                }
            }
            else
            {
                if (ch == '"' && currentField.Length == 0)
                {
                    inQuotes = true;
                    i++;
                }
                else if (ch == ',')
                {
                    currentRow.Add(currentField.ToString());
                    currentField.Clear();
                    i++;
                }
                else if (ch == '\r' || ch == '\n')
                {
                    currentRow.Add(currentField.ToString());
                    currentField.Clear();
                    rows.Add(currentRow);
                    currentRow = new List<string>();

                    if (ch == '\r' && i + 1 < content.Length && content[i + 1] == '\n')
                    {
                        i += 2;
                    }
                    else
                    {
                        i++;
                    }
                }
                else
                {
                    currentField.Append(ch);
                    i++;
                }
            }
        }

        if (currentField.Length > 0 || currentRow.Count > 0)
        {
            currentRow.Add(currentField.ToString());
            rows.Add(currentRow);
        }

        return (rows, hasTrailingNewLine);
    }

    private static string SerializeCsv(List<List<string>> rows, string newLine, bool hasTrailingNewLine)
    {
        var sb = new StringBuilder();
        for (int r = 0; r < rows.Count; r++)
        {
            if (r > 0)
            {
                sb.Append(newLine);
            }

            List<string> row = rows[r];
            for (int c = 0; c < row.Count; c++)
            {
                if (c > 0)
                {
                    sb.Append(',');
                }

                sb.Append(EscapeCsvField(row[c]));
            }
        }

        if (hasTrailingNewLine && rows.Count > 0)
        {
            sb.Append(newLine);
        }

        return sb.ToString();
    }

    private static string EscapeCsvField(string field)
    {
        if (field.AsSpan().IndexOfAny(CsvSpecialChars) >= 0)
        {
            return "\"" + field.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        }

        return field;
    }

    private static bool IsPurelyNumeric(string value) =>
        double.TryParse(value.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out _);
}
