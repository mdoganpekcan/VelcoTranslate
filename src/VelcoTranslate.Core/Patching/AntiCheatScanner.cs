namespace VelcoTranslate.Core.Patching;

public sealed record AntiCheatScanResult(bool IsDetected, string? MatchedSignature, string? MatchedPath);

public sealed class AntiCheatScanner
{
    private static readonly string[] KnownSignatures =
    [
        "easyanticheat_x64.dll",
        "easyanticheat.sys",
        "easyanticheat",
        "beclient_x64.dll",
        "beservice.exe",
        "battleye",
        "vgk.sys",
        "vgc.exe",
        "equ8",
        "ricochet",
        "gameguard",
        "xigncode",
        "punkbuster",
        "pbsvc.exe",
        "denuvo"
    ];

    public AntiCheatScanResult Scan(string gameDirectory, int maxDepth = 4)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
        {
            return new AntiCheatScanResult(false, null, null);
        }

        int effectiveMaxDepth = Math.Max(0, maxDepth);
        var queue = new Queue<(string Path, int Depth)>();
        queue.Enqueue((gameDirectory, 0));

        while (queue.Count > 0)
        {
            var (currentDir, depth) = queue.Dequeue();

            try
            {
                foreach (string filePath in Directory.EnumerateFiles(currentDir))
                {
                    string fileName = Path.GetFileName(filePath);
                    string? matched = MatchSignature(fileName);
                    if (matched is not null)
                    {
                        return new AntiCheatScanResult(true, matched, filePath);
                    }
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                // Skip unreadable directories without crashing the scan.
            }

            if (depth >= effectiveMaxDepth)
            {
                continue;
            }

            try
            {
                foreach (string subDir in Directory.EnumerateDirectories(currentDir))
                {
                    string dirName = Path.GetFileName(subDir);
                    string? matched = MatchSignature(dirName);
                    if (matched is not null)
                    {
                        return new AntiCheatScanResult(true, matched, subDir);
                    }

                    queue.Enqueue((subDir, depth + 1));
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                // Skip unreadable subdirectories without crashing the scan.
            }
        }

        return new AntiCheatScanResult(false, null, null);
    }

    private static string? MatchSignature(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        foreach (string signature in KnownSignatures)
        {
            if (name.Equals(signature, StringComparison.OrdinalIgnoreCase))
            {
                return signature;
            }
        }

        foreach (string signature in KnownSignatures)
        {
            if (name.Contains(signature, StringComparison.OrdinalIgnoreCase))
            {
                return signature;
            }
        }

        return null;
    }
}
