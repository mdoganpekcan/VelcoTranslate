namespace VelcoTranslate.Core.Patching;

internal static class PatchFileSystem
{
    public static string NormalizeRelativePath(string relativePath) =>
        relativePath.Replace('\\', '/').TrimStart('/');

    public static string ResolveSafePath(string fullGameDir, string relativePath)
    {
        string combined = Path.GetFullPath(Path.Combine(fullGameDir, relativePath));
        string normalizedRoot = fullGameDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;

        if (!combined.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Path '{relativePath}' resolves outside the game directory.");
        }

        return combined;
    }

    public static void WriteBytesAtomically(string targetPath, byte[] bytes)
    {
        string? dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tempPath = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(tempPath, bytes);
            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* best-effort cleanup */ }
            }

            throw;
        }
    }

    public static string[] SplitLines(string content) =>
        content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    public static string NormalizeNewLines(string text, string targetNewLine)
    {
        string lf = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        return targetNewLine == "\n" ? lf : lf.Replace("\n", targetNewLine, StringComparison.Ordinal);
    }
}
