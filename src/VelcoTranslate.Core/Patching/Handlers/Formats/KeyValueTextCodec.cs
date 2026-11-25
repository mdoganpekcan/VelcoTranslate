using VelcoTranslate.Core.Patching.Models;

namespace VelcoTranslate.Core.Patching.Handlers.Formats;

internal static class KeyValueTextCodec
{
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

            int eqIndex = line.IndexOf('=');
            string value = eqIndex > 0 ? line[(eqIndex + 1)..] : line;
            if (string.IsNullOrWhiteSpace(value))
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

    private static bool IsSkippableLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return true;
        }

        string trimmed = line.TrimStart();
        return trimmed.StartsWith('#') || trimmed.StartsWith(';');
    }
}
