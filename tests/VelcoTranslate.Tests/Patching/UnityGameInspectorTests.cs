using System.IO;
using VelcoTranslate.Core.Patching.Unity;

namespace VelcoTranslate.Tests.Patching;

public class UnityGameInspectorTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "vt_uinsp_" + Guid.NewGuid().ToString("N"));

    public UnityGameInspectorTests() => Directory.CreateDirectory(_tempDir);
    public void Dispose() { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); }

    private static byte[] CreateMinimalPeHeader(ushort machine)
    {
        byte[] buf = new byte[0x80];
        buf[0] = (byte)'M'; buf[1] = (byte)'Z';
        BitConverter.TryWriteBytes(buf.AsSpan(0x3C, 4), 0x40); // e_lfanew = 0x40
        buf[0x40] = (byte)'P'; buf[0x41] = (byte)'E';
        BitConverter.TryWriteBytes(buf.AsSpan(0x44, 2), machine);
        return buf;
    }

    [Fact]
    public void Inspect_DetectsMonoX64Game()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, "Raft_Data", "Managed"));
        File.WriteAllBytes(Path.Combine(_tempDir, "UnityPlayer.dll"), CreateMinimalPeHeader(0x8664));

        var info = new UnityGameInspector().Inspect(_tempDir);

        Assert.True(info.IsUnityGame);
        Assert.Equal(UnityScriptingBackend.Mono, info.Backend);
        Assert.Equal(UnityArchitecture.X64, info.Architecture);
        Assert.False(info.IsBepInExInstalled);
        Assert.False(info.IsXUnityInstalled);
        Assert.False(info.HasVelcoInstallManifest);
    }

    [Fact]
    public void Inspect_DetectsIl2CppX86Game_WithInstalledBepInExAndXUnity()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, "Game_Data", "il2cpp_data"));
        File.WriteAllBytes(Path.Combine(_tempDir, "GameAssembly.dll"), CreateMinimalPeHeader(0x014C));
        Directory.CreateDirectory(Path.Combine(_tempDir, "BepInEx", "core"));
        string xUnityDir = Path.Combine(_tempDir, "BepInEx", "plugins", "XUnity.AutoTranslator");
        Directory.CreateDirectory(xUnityDir);
        File.WriteAllBytes(Path.Combine(xUnityDir, "XUnity.Common.dll"), new byte[] { 1, 2, 3 });
        File.WriteAllText(Path.Combine(_tempDir, "winhttp.dll"), "stub");

        var info = new UnityGameInspector().Inspect(_tempDir);

        Assert.True(info.IsUnityGame);
        Assert.Equal(UnityScriptingBackend.Il2Cpp, info.Backend);
        Assert.Equal(UnityArchitecture.X86, info.Architecture);
        Assert.True(info.IsBepInExInstalled);
        Assert.True(info.IsXUnityInstalled);
        Assert.False(info.HasVelcoInstallManifest);
    }

    [Fact]
    public void Inspect_ReturnsFalseForIsXUnityInstalled_WhenXUnityDirectoryIsEmpty()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, "Game_Data", "Managed"));
        File.WriteAllBytes(Path.Combine(_tempDir, "UnityPlayer.dll"), CreateMinimalPeHeader(0x8664));
        Directory.CreateDirectory(Path.Combine(_tempDir, "BepInEx", "core"));
        Directory.CreateDirectory(Path.Combine(_tempDir, "BepInEx", "plugins", "XUnity.AutoTranslator"));
        File.WriteAllText(Path.Combine(_tempDir, "winhttp.dll"), "stub");

        var info = new UnityGameInspector().Inspect(_tempDir);

        Assert.True(info.IsUnityGame);
        Assert.True(info.IsBepInExInstalled);
        Assert.False(info.IsXUnityInstalled);
    }

    [Fact]
    public void DetectPeArchitecture_ReturnsUnknownOnTruncatedFile()
    {
        string path = Path.Combine(_tempDir, "broken.dll");
        File.WriteAllBytes(path, new byte[] { 0x4D, 0x5A });
        Assert.Equal(UnityArchitecture.Unknown, UnityGameInspector.DetectPeArchitecture(path));
    }

    [Fact]
    public void Inspect_DetectsVelcoInstallManifest_AndPluginCoreDll()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, "MyGame_Data", "Managed"));
        Directory.CreateDirectory(Path.Combine(_tempDir, "BepInEx", "core"));
        Directory.CreateDirectory(Path.Combine(_tempDir, "BepInEx", "plugins"));
        File.WriteAllText(Path.Combine(_tempDir, "doorstop_config.ini"), "[General]");
        File.WriteAllBytes(Path.Combine(_tempDir, "BepInEx", "plugins", "XUnity.AutoTranslator.Plugin.Core.dll"), new byte[] { 1, 2, 3 });
        File.WriteAllText(Path.Combine(_tempDir, UnityGameInspector.InstallManifestFileName), "{}");

        var info = new UnityGameInspector().Inspect(_tempDir);

        Assert.True(info.IsUnityGame);
        Assert.Equal(UnityScriptingBackend.Mono, info.Backend);
        Assert.Equal(UnityArchitecture.X64, info.Architecture); // Defaults to X64 when no PE binary is present
        Assert.True(info.IsBepInExInstalled);
        Assert.True(info.IsXUnityInstalled);
        Assert.True(info.HasVelcoInstallManifest);
    }

    [Fact]
    public void Inspect_FallsBackToRootExe_ExcludingUnityCrashHandler()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, "MyGame_Data", "Managed"));
        File.WriteAllBytes(Path.Combine(_tempDir, "UnityCrashHandler64.exe"), CreateMinimalPeHeader(0x8664));
        File.WriteAllBytes(Path.Combine(_tempDir, "MyGame.exe"), CreateMinimalPeHeader(0x014C));

        var info = new UnityGameInspector().Inspect(_tempDir);

        Assert.True(info.IsUnityGame);
        Assert.Equal(UnityArchitecture.X86, info.Architecture);
    }

    [Fact]
    public void Inspect_ReturnsNonUnityGame_ForEmptyOrMissingDirectory()
    {
        var inspector = new UnityGameInspector();

        var emptyInfo = inspector.Inspect(_tempDir);
        Assert.False(emptyInfo.IsUnityGame);
        Assert.Equal(UnityScriptingBackend.Unknown, emptyInfo.Backend);
        Assert.Equal(UnityArchitecture.Unknown, emptyInfo.Architecture);

        var missingInfo = inspector.Inspect(Path.Combine(_tempDir, "does_not_exist"));
        Assert.False(missingInfo.IsUnityGame);
        Assert.Equal(UnityScriptingBackend.Unknown, missingInfo.Backend);
        Assert.Equal(UnityArchitecture.Unknown, missingInfo.Architecture);
    }

    [Fact]
    public void DetectPeArchitecture_HandlesMissingInvalidAndOutOfBoundsHeaders()
    {
        // Missing file
        Assert.Equal(UnityArchitecture.Unknown, UnityGameInspector.DetectPeArchitecture(Path.Combine(_tempDir, "missing.dll")));

        // Invalid DOS signature
        string badDos = Path.Combine(_tempDir, "baddos.dll");
        byte[] badDosBytes = CreateMinimalPeHeader(0x8664);
        badDosBytes[0] = (byte)'X';
        File.WriteAllBytes(badDos, badDosBytes);
        Assert.Equal(UnityArchitecture.Unknown, UnityGameInspector.DetectPeArchitecture(badDos));

        // Invalid PE signature
        string badPe = Path.Combine(_tempDir, "badpe.dll");
        byte[] badPeBytes = CreateMinimalPeHeader(0x8664);
        badPeBytes[0x42] = 0xFF;
        File.WriteAllBytes(badPe, badPeBytes);
        Assert.Equal(UnityArchitecture.Unknown, UnityGameInspector.DetectPeArchitecture(badPe));

        // Negative e_lfanew
        string negOffset = Path.Combine(_tempDir, "negoffset.dll");
        byte[] negBytes = CreateMinimalPeHeader(0x8664);
        BitConverter.TryWriteBytes(negBytes.AsSpan(0x3C, 4), -16);
        File.WriteAllBytes(negOffset, negBytes);
        Assert.Equal(UnityArchitecture.Unknown, UnityGameInspector.DetectPeArchitecture(negOffset));

        // Out-of-bounds e_lfanew (including near int.MaxValue overflow check)
        string oobOffset = Path.Combine(_tempDir, "oob.dll");
        byte[] oobBytes = CreateMinimalPeHeader(0x8664);
        BitConverter.TryWriteBytes(oobBytes.AsSpan(0x3C, 4), int.MaxValue);
        File.WriteAllBytes(oobOffset, oobBytes);
        Assert.Equal(UnityArchitecture.Unknown, UnityGameInspector.DetectPeArchitecture(oobOffset));

        // Unknown machine value
        string unknownMachine = Path.Combine(_tempDir, "arm64.dll");
        File.WriteAllBytes(unknownMachine, CreateMinimalPeHeader(0xAA64));
        Assert.Equal(UnityArchitecture.Unknown, UnityGameInspector.DetectPeArchitecture(unknownMachine));
    }
}
