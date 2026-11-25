namespace VelcoTranslate.Core.Patching.Unity;

public enum UnityScriptingBackend
{
    Unknown,
    Mono,
    Il2Cpp
}

public enum UnityArchitecture
{
    Unknown,
    X64,
    X86
}

public sealed record UnityGameInfo(
    bool IsUnityGame,
    UnityScriptingBackend Backend,
    UnityArchitecture Architecture,
    bool IsBepInExInstalled,
    bool IsXUnityInstalled,
    bool HasVelcoInstallManifest);
