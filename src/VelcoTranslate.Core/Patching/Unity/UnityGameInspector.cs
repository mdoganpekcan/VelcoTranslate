using System.Buffers.Binary;

namespace VelcoTranslate.Core.Patching.Unity;

public sealed class UnityGameInspector
{
    public const string InstallManifestFileName = ".velco_unity_manifest.json";

    private const ushort ImageFileMachineAmd64 = 0x8664;
    private const ushort ImageFileMachineI386 = 0x014C;
    private const int DosHeaderMinLength = 0x40;
    private const int PeOffsetLocation = 0x3C;
    private const int PeSignatureAndMachineLength = 6;

    public UnityGameInfo Inspect(string gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
        {
            return new UnityGameInfo(
                IsUnityGame: false,
                Backend: UnityScriptingBackend.Unknown,
                Architecture: UnityArchitecture.Unknown,
                IsBepInExInstalled: false,
                IsXUnityInstalled: false,
                HasVelcoInstallManifest: false);
        }

        string fullGameDir = Path.GetFullPath(gameDirectory);

        string[] dataDirs = GetDataDirectories(fullGameDir);
        bool hasDataDir = dataDirs.Length > 0;
        bool hasUnityPlayer = File.Exists(Path.Combine(fullGameDir, "UnityPlayer.dll"));
        bool hasGameAssembly = File.Exists(Path.Combine(fullGameDir, "GameAssembly.dll"));
        bool hasManagedDir = dataDirs.Any(d => Directory.Exists(Path.Combine(d, "Managed")));
        bool hasIl2CppDataDir = dataDirs.Any(d => Directory.Exists(Path.Combine(d, "il2cpp_data")));

        bool isUnityGame = hasDataDir && (hasUnityPlayer || hasGameAssembly || hasManagedDir || hasIl2CppDataDir);

        bool hasMonoBleedingEdge = Directory.Exists(Path.Combine(fullGameDir, "MonoBleedingEdge"));
        UnityScriptingBackend backend;
        if (hasGameAssembly || hasIl2CppDataDir)
        {
            backend = UnityScriptingBackend.Il2Cpp;
        }
        else if (hasMonoBleedingEdge || hasManagedDir)
        {
            backend = UnityScriptingBackend.Mono;
        }
        else
        {
            backend = UnityScriptingBackend.Unknown;
        }

        UnityArchitecture architecture = isUnityGame
            ? DetectGameArchitecture(fullGameDir)
            : UnityArchitecture.Unknown;

        bool isBepInExInstalled =
            Directory.Exists(Path.Combine(fullGameDir, "BepInEx", "core")) &&
            (File.Exists(Path.Combine(fullGameDir, "winhttp.dll")) ||
             File.Exists(Path.Combine(fullGameDir, "doorstop_config.ini")));

        string pluginsDir = Path.Combine(fullGameDir, "BepInEx", "plugins");
        bool isXUnityInstalled =
            HasXUnityDirectoryContents(Path.Combine(pluginsDir, "XUnity.AutoTranslator")) ||
            HasXUnityPluginCoreDll(pluginsDir);

        bool hasVelcoInstallManifest = File.Exists(Path.Combine(fullGameDir, InstallManifestFileName));

        return new UnityGameInfo(
            IsUnityGame: isUnityGame,
            Backend: backend,
            Architecture: architecture,
            IsBepInExInstalled: isBepInExInstalled,
            IsXUnityInstalled: isXUnityInstalled,
            HasVelcoInstallManifest: hasVelcoInstallManifest);
    }

    public static UnityArchitecture DetectPeArchitecture(string binaryPath)
    {
        if (string.IsNullOrWhiteSpace(binaryPath) || !File.Exists(binaryPath))
        {
            return UnityArchitecture.Unknown;
        }

        try
        {
            using var fs = new FileStream(binaryPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length < DosHeaderMinLength)
            {
                return UnityArchitecture.Unknown;
            }

            Span<byte> dosHeader = stackalloc byte[DosHeaderMinLength];
            if (fs.ReadAtLeast(dosHeader, DosHeaderMinLength, throwOnEndOfStream: false) < DosHeaderMinLength)
            {
                return UnityArchitecture.Unknown;
            }

            if (dosHeader[0] != (byte)'M' || dosHeader[1] != (byte)'Z')
            {
                return UnityArchitecture.Unknown;
            }

            int peOffset = BinaryPrimitives.ReadInt32LittleEndian(dosHeader.Slice(PeOffsetLocation, 4));
            if (peOffset < 0 || (long)peOffset + PeSignatureAndMachineLength > fs.Length)
            {
                return UnityArchitecture.Unknown;
            }

            fs.Seek(peOffset, SeekOrigin.Begin);
            Span<byte> peHeader = stackalloc byte[PeSignatureAndMachineLength];
            if (fs.ReadAtLeast(peHeader, PeSignatureAndMachineLength, throwOnEndOfStream: false) < PeSignatureAndMachineLength)
            {
                return UnityArchitecture.Unknown;
            }

            if (peHeader[0] != (byte)'P' ||
                peHeader[1] != (byte)'E' ||
                peHeader[2] != 0 ||
                peHeader[3] != 0)
            {
                return UnityArchitecture.Unknown;
            }

            ushort machine = BinaryPrimitives.ReadUInt16LittleEndian(peHeader.Slice(4, 2));
            return machine switch
            {
                ImageFileMachineAmd64 => UnityArchitecture.X64,
                ImageFileMachineI386 => UnityArchitecture.X86,
                _ => UnityArchitecture.Unknown
            };
        }
        catch
        {
            return UnityArchitecture.Unknown;
        }
    }

    private static string[] GetDataDirectories(string fullGameDir)
    {
        try
        {
            return Directory.GetDirectories(fullGameDir, "*_Data", SearchOption.TopDirectoryOnly);
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static UnityArchitecture DetectGameArchitecture(string fullGameDir)
    {
        UnityArchitecture arch = DetectPeArchitecture(Path.Combine(fullGameDir, "UnityPlayer.dll"));
        if (arch != UnityArchitecture.Unknown)
        {
            return arch;
        }

        arch = DetectPeArchitecture(Path.Combine(fullGameDir, "GameAssembly.dll"));
        if (arch != UnityArchitecture.Unknown)
        {
            return arch;
        }

        try
        {
            foreach (string exePath in Directory.EnumerateFiles(fullGameDir, "*.exe", SearchOption.TopDirectoryOnly))
            {
                string fileName = Path.GetFileName(exePath);
                if (fileName.StartsWith("UnityCrashHandler", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                arch = DetectPeArchitecture(exePath);
                if (arch != UnityArchitecture.Unknown)
                {
                    return arch;
                }
            }
        }
        catch
        {
            // Fall through to default architecture if enumeration fails.
        }

        return UnityArchitecture.X64;
    }

    private static bool HasXUnityDirectoryContents(string xUnityDir)
    {
        if (!Directory.Exists(xUnityDir))
        {
            return false;
        }

        try
        {
            return Directory.EnumerateFiles(xUnityDir, "*.dll", SearchOption.TopDirectoryOnly).Any() ||
                   Directory.EnumerateDirectories(xUnityDir, "*", SearchOption.TopDirectoryOnly).Any();
        }
        catch
        {
            return false;
        }
    }

    private static bool HasXUnityPluginCoreDll(string pluginsDir)
    {
        if (!Directory.Exists(pluginsDir))
        {
            return false;
        }

        if (File.Exists(Path.Combine(pluginsDir, "XUnity.AutoTranslator.Plugin.Core.dll")))
        {
            return true;
        }

        try
        {
            return Directory.EnumerateFiles(
                pluginsDir,
                "XUnity.AutoTranslator.Plugin.Core.dll",
                SearchOption.AllDirectories).Any();
        }
        catch
        {
            return false;
        }
    }
}
