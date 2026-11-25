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
        "denuvo",
        // Tencent ACE (Anti-Cheat Expert) — e.g. Delta Force
        "anticheatexpert",
        "ace-base",
        "ace-core",
        "ace-game",
        "ace-idw64.dll",
        "ace-service64.exe",
        "ace-setup64.exe",
        "ace_guard",
        "sguard64",
        "sguardsvc",
        "sguardagent",
        // Other common anti-cheat engines
        "nprotect",
        "wellbia",
        "hyperion",
        "fairfight",
        "mhyprot",
        "hoyokprotect",
        "neacsafe",
        "blackcipher"
    ];

    private static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe",
        ".dll",
        ".sys"
    };

    public AntiCheatScanResult Scan(string gameDirectory, int maxDepth = 5)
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
                    string? matched = MatchSignature(fileName, isDirectory: false);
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
                    string? matched = MatchSignature(dirName, isDirectory: true);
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

    private static string? MatchSignature(string name, bool isDirectory)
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

        if (!isDirectory && !BinaryExtensions.Contains(Path.GetExtension(name)))
        {
            return null;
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
