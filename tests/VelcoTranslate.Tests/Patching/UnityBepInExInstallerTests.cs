using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using VelcoTranslate.Core.Patching.Unity;

namespace VelcoTranslate.Tests.Patching;

public sealed class UnityBepInExInstallerTests : IDisposable
{
    private const string BepInExLatestUrl = "https://api.github.com/repos/BepInEx/BepInEx/releases/latest";
    private const string XUnityLatestUrl = "https://api.github.com/repos/bbepis/XUnity.AutoTranslator/releases/latest";
    private const string BepInExDownloadUrl = "https://example.test/downloads/BepInEx_win_x64_5.4.23.5.zip";
    private const string XUnityDownloadUrl = "https://example.test/downloads/XUnity.AutoTranslator-BepInEx-5.6.3.1.zip";

    private const string BepInExLatestJson = """
    {
      "tag_name": "v5.4.23.5",
      "assets": [
        {
          "name": "BepInEx_win_x64_5.4.23.5.zip",
          "browser_download_url": "https://example.test/downloads/BepInEx_win_x64_5.4.23.5.zip"
        }
      ]
    }
    """;

    private const string XUnityLatestJson = """
    {
      "tag_name": "v5.6.3.1",
      "assets": [
        {
          "name": "XUnity.AutoTranslator-BepInEx-5.6.3.1.zip",
          "browser_download_url": "https://example.test/downloads/XUnity.AutoTranslator-BepInEx-5.6.3.1.zip"
        }
      ]
    }
    """;

    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "vt_uinst_" + Guid.NewGuid().ToString("N"));
    private readonly string _cacheDir;
    private readonly string _gameDir;

    public UnityBepInExInstallerTests()
    {
        _cacheDir = Path.Combine(_tempRoot, "cache");
        _gameDir = Path.Combine(_tempRoot, "games", "MyUnityGame");
        Directory.CreateDirectory(_cacheDir);
        Directory.CreateDirectory(_gameDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    private sealed class FakeHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public FakeHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
            => _responder = responder;

        public int RequestCount { get; private set; }
        public List<string> RequestedUrls { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            RequestedUrls.Add(request.RequestUri?.AbsoluteUri ?? string.Empty);
            return Task.FromResult(_responder(request));
        }
    }

    private static byte[] CreateMinimalPeHeader(ushort machine)
    {
        byte[] buf = new byte[0x80];
        buf[0] = (byte)'M';
        buf[1] = (byte)'Z';
        BitConverter.TryWriteBytes(buf.AsSpan(0x3C, 4), 0x40);
        buf[0x40] = (byte)'P';
        buf[0x41] = (byte)'E';
        BitConverter.TryWriteBytes(buf.AsSpan(0x44, 2), machine);
        return buf;
    }

    private static void SetupMonoX64UnityGame(string gameDir)
    {
        Directory.CreateDirectory(Path.Combine(gameDir, "MyGame_Data", "Managed"));
        File.WriteAllBytes(Path.Combine(gameDir, "UnityPlayer.dll"), CreateMinimalPeHeader(0x8664));
    }

    private static byte[] CreateZipBytes(params (string EntryName, string Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (entryName, content) in entries)
            {
                ZipArchiveEntry entry = archive.CreateEntry(entryName);
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                writer.Write(content);
            }
        }

        return ms.ToArray();
    }

    private static FakeHttpMessageHandler CreateStandardHandler(byte[] bepInExZip, byte[] xUnityZip)
    {
        return new FakeHttpMessageHandler(req =>
        {
            string url = req.RequestUri?.AbsoluteUri ?? string.Empty;
            return url switch
            {
                BepInExLatestUrl => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(BepInExLatestJson, Encoding.UTF8, "application/json")
                },
                XUnityLatestUrl => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(XUnityLatestJson, Encoding.UTF8, "application/json")
                },
                BepInExDownloadUrl => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(bepInExZip)
                },
                XUnityDownloadUrl => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(xUnityZip)
                },
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        });
    }

    [Fact]
    public async Task InstallAsync_FailsClosedWhenAntiCheatPresent()
    {
        SetupMonoX64UnityGame(_gameDir);
        File.WriteAllBytes(Path.Combine(_gameDir, "EasyAntiCheat_x64.dll"), new byte[] { 0x4D, 0x5A });

        string[] filesBefore = Directory.GetFiles(_gameDir, "*", SearchOption.AllDirectories);

        var handler = new FakeHttpMessageHandler(_ => throw new InvalidOperationException("HTTP must not be called when anti-cheat is detected."));
        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _cacheDir);
        var installer = new UnityBepInExInstaller(downloader);

        UnityInstallResult result = await installer.InstallAsync(_gameDir);

        Assert.False(result.Success);
        Assert.True(result.BlockedByAntiCheat);
        Assert.Equal(0, result.ExtractedFileCount);
        Assert.Equal(0, handler.RequestCount);

        string[] filesAfter = Directory.GetFiles(_gameDir, "*", SearchOption.AllDirectories);
        Assert.Equal(filesBefore.OrderBy(static x => x), filesAfter.OrderBy(static x => x));
        Assert.False(Directory.Exists(Path.Combine(_gameDir, "BepInEx")));
        Assert.False(File.Exists(Path.Combine(_gameDir, UnityGameInspector.InstallManifestFileName)));
    }

    [Fact]
    public async Task InstallAsync_ExtractsBepInExAndXUnity_WritesTurkishIni_AndUninstallsCleanly()
    {
        SetupMonoX64UnityGame(_gameDir);

        byte[] bepInExZip = CreateZipBytes(
            ("winhttp.dll", "winhttp-stub"),
            ("doorstop_config.ini", "[General]\nenabled=true"),
            ("BepInEx/core/BepInEx.dll", "bepinex-core"));
        byte[] xUnityZip = CreateZipBytes(
            ("BepInEx/plugins/XUnity.AutoTranslator/XUnity.AutoTranslator.Plugin.Core.dll", "xunity-core"));

        var handler = CreateStandardHandler(bepInExZip, xUnityZip);
        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _cacheDir);
        var installer = new UnityBepInExInstaller(downloader);

        UnityInstallResult installResult = await installer.InstallAsync(_gameDir, targetLang: "tr", sourceLang: "en");

        Assert.True(installResult.Success, installResult.Message);
        Assert.False(installResult.BlockedByAntiCheat);
        Assert.Equal(4, installResult.ExtractedFileCount);

        // Verify extracted files
        Assert.True(File.Exists(Path.Combine(_gameDir, "winhttp.dll")));
        Assert.True(File.Exists(Path.Combine(_gameDir, "doorstop_config.ini")));
        Assert.True(File.Exists(Path.Combine(_gameDir, "BepInEx", "core", "BepInEx.dll")));
        Assert.True(File.Exists(Path.Combine(_gameDir, "BepInEx", "plugins", "XUnity.AutoTranslator", "XUnity.AutoTranslator.Plugin.Core.dll")));

        // Verify AutoTranslatorConfig.ini
        string iniPath = Path.Combine(_gameDir, "BepInEx", "config", "AutoTranslatorConfig.ini");
        Assert.True(File.Exists(iniPath));
        string iniContent = File.ReadAllText(iniPath, Encoding.UTF8);
        Assert.Contains("Language=tr", iniContent, StringComparison.Ordinal);
        Assert.Contains("FromLanguage=en", iniContent, StringComparison.Ordinal);
        Assert.Contains("Endpoint=GoogleTranslateV2", iniContent, StringComparison.Ordinal);
        Assert.Contains("EnableUGUI=True", iniContent, StringComparison.Ordinal);
        Assert.Contains("EnableNGUI=True", iniContent, StringComparison.Ordinal);
        Assert.Contains("EnableTextMeshPro=True", iniContent, StringComparison.Ordinal);
        Assert.Contains("EnableTextMesh=True", iniContent, StringComparison.Ordinal);

        // Verify empty translation stub (UTF-8 without BOM)
        string translationPath = Path.Combine(_gameDir, "BepInEx", "Translation", "tr", "Text", "_AutoGeneratedTranslations.txt");
        Assert.True(File.Exists(translationPath));
        Assert.Empty(File.ReadAllBytes(translationPath));

        // Verify manifest
        string manifestPath = Path.Combine(_gameDir, UnityGameInspector.InstallManifestFileName);
        Assert.True(File.Exists(manifestPath));
        UnityInstallManifest? manifest = JsonSerializer.Deserialize<UnityInstallManifest>(File.ReadAllText(manifestPath, Encoding.UTF8));
        Assert.NotNull(manifest);
        Assert.Equal("Mono", manifest.Backend);
        Assert.Equal("X64", manifest.Architecture);
        Assert.Equal("v5.4.23.5", manifest.BepInExVersion);
        Assert.Equal("v5.6.3.1", manifest.XUnityVersion);
        Assert.Equal(6, manifest.InstalledFiles.Count);

        // Uninstall cleanly
        UnityUninstallResult uninstallResult = installer.Uninstall(_gameDir);

        Assert.True(uninstallResult.Success, uninstallResult.Message);
        Assert.Equal(6, uninstallResult.RemovedFileCount);
        Assert.False(File.Exists(Path.Combine(_gameDir, "winhttp.dll")));
        Assert.False(File.Exists(Path.Combine(_gameDir, "doorstop_config.ini")));
        Assert.False(Directory.Exists(Path.Combine(_gameDir, "BepInEx")));
        Assert.False(File.Exists(manifestPath));

        // Original game files and root directory remain intact
        Assert.True(Directory.Exists(_gameDir));
        Assert.True(File.Exists(Path.Combine(_gameDir, "UnityPlayer.dll")));
        Assert.True(Directory.Exists(Path.Combine(_gameDir, "MyGame_Data", "Managed")));
    }

    [Fact]
    public async Task InstallAndUninstall_PreservesPreExistingUserModFiles()
    {
        SetupMonoX64UnityGame(_gameDir);

        string userModPath = Path.Combine(_gameDir, "BepInEx", "plugins", "UserMod.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(userModPath)!);
        File.WriteAllText(userModPath, "user-mod-binary");

        string preExistingIniPath = Path.Combine(_gameDir, "BepInEx", "config", "AutoTranslatorConfig.ini");
        Directory.CreateDirectory(Path.GetDirectoryName(preExistingIniPath)!);
        File.WriteAllText(
            preExistingIniPath,
            "[General]\r\nLanguage=ja\r\nCustomKey=PreserveMe\r\n\r\n[UserCustomSection]\r\nFlag=42\r\n",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        string preExistingWinHttp = Path.Combine(_gameDir, "winhttp.dll");
        File.WriteAllText(preExistingWinHttp, "custom-winhttp");

        byte[] bepInExZip = CreateZipBytes(
            ("winhttp.dll", "bepinex-winhttp-should-not-overwrite"),
            ("BepInEx/core/BepInEx.dll", "bepinex-core"));
        byte[] xUnityZip = CreateZipBytes(
            ("BepInEx/plugins/XUnity.AutoTranslator/XUnity.AutoTranslator.Plugin.Core.dll", "xunity-core"));

        var handler = CreateStandardHandler(bepInExZip, xUnityZip);
        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _cacheDir);
        var installer = new UnityBepInExInstaller(downloader);

        UnityInstallResult installResult = await installer.InstallAsync(_gameDir);

        Assert.True(installResult.Success, installResult.Message);
        // winhttp.dll was skipped because it pre-existed; only BepInEx.dll + XUnity dll were extracted.
        Assert.Equal(2, installResult.ExtractedFileCount);
        Assert.Equal("custom-winhttp", File.ReadAllText(preExistingWinHttp));
        Assert.Equal("user-mod-binary", File.ReadAllText(userModPath));

        string iniContent = File.ReadAllText(preExistingIniPath, Encoding.UTF8);
        Assert.Contains("Language=tr", iniContent, StringComparison.Ordinal);
        Assert.Contains("FromLanguage=en", iniContent, StringComparison.Ordinal);
        Assert.Contains("CustomKey=PreserveMe", iniContent, StringComparison.Ordinal);
        Assert.Contains("[UserCustomSection]", iniContent, StringComparison.Ordinal);
        Assert.Contains("Flag=42", iniContent, StringComparison.Ordinal);
        Assert.Contains("Endpoint=GoogleTranslateV2", iniContent, StringComparison.Ordinal);
        Assert.Contains("EnableTextMeshPro=True", iniContent, StringComparison.Ordinal);

        UnityUninstallResult uninstallResult = installer.Uninstall(_gameDir);

        Assert.True(uninstallResult.Success, uninstallResult.Message);
        // Removed: BepInEx.dll, XUnity.AutoTranslator.Plugin.Core.dll, _AutoGeneratedTranslations.txt
        Assert.Equal(3, uninstallResult.RemovedFileCount);

        // Pre-existing user files and config must survive uninstall untouched!
        Assert.True(File.Exists(userModPath));
        Assert.Equal("user-mod-binary", File.ReadAllText(userModPath));
        Assert.True(File.Exists(preExistingWinHttp));
        Assert.Equal("custom-winhttp", File.ReadAllText(preExistingWinHttp));
        Assert.True(File.Exists(preExistingIniPath));

        // Newly installed files and empty dirs must be removed
        Assert.False(File.Exists(Path.Combine(_gameDir, "BepInEx", "core", "BepInEx.dll")));
        Assert.False(Directory.Exists(Path.Combine(_gameDir, "BepInEx", "core")));
        Assert.False(Directory.Exists(Path.Combine(_gameDir, "BepInEx", "plugins", "XUnity.AutoTranslator")));
        Assert.False(Directory.Exists(Path.Combine(_gameDir, "BepInEx", "Translation")));
        Assert.False(File.Exists(Path.Combine(_gameDir, UnityGameInspector.InstallManifestFileName)));
    }

    [Fact]
    public async Task InstallAsync_RejectsZipSlipEntry()
    {
        SetupMonoX64UnityGame(_gameDir);
        string[] filesBefore = Directory.GetFiles(_gameDir, "*", SearchOption.AllDirectories);

        // First archive is benign, second archive contains a Zip-Slip entry -> 0 files should be written at all.
        byte[] bepInExZip = CreateZipBytes(
            ("winhttp.dll", "winhttp-stub"),
            ("BepInEx/core/BepInEx.dll", "bepinex-core"));
        byte[] maliciousXUnityZip = CreateZipBytes(
            ("BepInEx/plugins/XUnity.AutoTranslator/XUnity.AutoTranslator.Plugin.Core.dll", "ok"),
            ("../../evil.dll", "malicious-payload"));

        var handler = CreateStandardHandler(bepInExZip, maliciousXUnityZip);
        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _cacheDir);
        var installer = new UnityBepInExInstaller(downloader);

        UnityInstallResult result = await installer.InstallAsync(_gameDir);

        Assert.False(result.Success);
        Assert.False(result.BlockedByAntiCheat);
        Assert.Equal(0, result.ExtractedFileCount);

        // Verify 0 files written outside game directory
        Assert.False(File.Exists(Path.Combine(_tempRoot, "evil.dll")));
        Assert.False(File.Exists(Path.Combine(_tempRoot, "games", "evil.dll")));

        // Verify 0 files written inside game directory
        string[] filesAfter = Directory.GetFiles(_gameDir, "*", SearchOption.AllDirectories);
        Assert.Equal(filesBefore.OrderBy(static x => x), filesAfter.OrderBy(static x => x));
        Assert.False(File.Exists(Path.Combine(_gameDir, "winhttp.dll")));
        Assert.False(Directory.Exists(Path.Combine(_gameDir, "BepInEx")));
        Assert.False(File.Exists(Path.Combine(_gameDir, UnityGameInspector.InstallManifestFileName)));
    }

    [Fact]
    public async Task InstallAsync_RejectsNonUnityDirectory_WithZeroHttpCallsAndZeroWrites()
    {
        var handler = new FakeHttpMessageHandler(_ => throw new InvalidOperationException("HTTP must not be called for non-Unity directories."));
        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _cacheDir);
        var installer = new UnityBepInExInstaller(downloader);

        UnityInstallResult result = await installer.InstallAsync(_gameDir);

        Assert.False(result.Success);
        Assert.False(result.BlockedByAntiCheat);
        Assert.Equal(0, result.ExtractedFileCount);
        Assert.Equal(0, handler.RequestCount);
        Assert.Empty(Directory.GetFileSystemEntries(_gameDir));
    }

    [Theory]
    [InlineData("../evil")]
    [InlineData("tr/../../evil")]
    [InlineData("tr\\evil")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("tr\n[Injected]")]
    public async Task InstallAsync_RejectsInvalidLanguageCodes(string badLang)
    {
        SetupMonoX64UnityGame(_gameDir);

        var handler = new FakeHttpMessageHandler(_ => throw new InvalidOperationException("HTTP must not be called for invalid language codes."));
        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _cacheDir);
        var installer = new UnityBepInExInstaller(downloader);

        UnityInstallResult targetResult = await installer.InstallAsync(_gameDir, targetLang: badLang, sourceLang: "en");
        Assert.False(targetResult.Success);
        Assert.Equal(0, handler.RequestCount);

        UnityInstallResult sourceResult = await installer.InstallAsync(_gameDir, targetLang: "tr", sourceLang: badLang);
        Assert.False(sourceResult.Success);
        Assert.Equal(0, handler.RequestCount);
    }

    [Fact]
    public async Task InstallAsync_SkipsBepInExDownload_WhenBepInExAlreadyInstalled()
    {
        SetupMonoX64UnityGame(_gameDir);
        Directory.CreateDirectory(Path.Combine(_gameDir, "BepInEx", "core"));
        File.WriteAllText(Path.Combine(_gameDir, "winhttp.dll"), "existing-winhttp");

        byte[] xUnityZip = CreateZipBytes(
            ("BepInEx/plugins/XUnity.AutoTranslator/XUnity.AutoTranslator.Plugin.Core.dll", "xunity-core"));

        var handler = new FakeHttpMessageHandler(req =>
        {
            string url = req.RequestUri?.AbsoluteUri ?? string.Empty;
            if (url.Contains("BepInEx/BepInEx", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("BepInEx should not be resolved when already installed.");
            }

            return url switch
            {
                XUnityLatestUrl => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(XUnityLatestJson, Encoding.UTF8, "application/json")
                },
                XUnityDownloadUrl => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(xUnityZip)
                },
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        });

        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _cacheDir);
        var installer = new UnityBepInExInstaller(downloader);

        UnityInstallResult result = await installer.InstallAsync(_gameDir);

        Assert.True(result.Success, result.Message);
        Assert.Equal(1, result.ExtractedFileCount);
        Assert.DoesNotContain(handler.RequestedUrls, u => u.Contains("BepInEx/BepInEx", StringComparison.OrdinalIgnoreCase));

        string manifestPath = Path.Combine(_gameDir, UnityGameInspector.InstallManifestFileName);
        UnityInstallManifest? manifest = JsonSerializer.Deserialize<UnityInstallManifest>(File.ReadAllText(manifestPath, Encoding.UTF8));
        Assert.NotNull(manifest);
        Assert.Equal("Pre-existing", manifest.BepInExVersion);
        Assert.Equal("v5.6.3.1", manifest.XUnityVersion);
    }

    [Fact]
    public async Task InstallAsync_ReinstallPreservesPreviouslyTrackedFilesInManifest()
    {
        SetupMonoX64UnityGame(_gameDir);

        byte[] bepInExZip = CreateZipBytes(
            ("winhttp.dll", "winhttp-stub"),
            ("BepInEx/core/BepInEx.dll", "bepinex-core"));
        byte[] xUnityZip = CreateZipBytes(
            ("BepInEx/plugins/XUnity.AutoTranslator/XUnity.AutoTranslator.Plugin.Core.dll", "xunity-core"));

        var handler = CreateStandardHandler(bepInExZip, xUnityZip);
        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _cacheDir);
        var installer = new UnityBepInExInstaller(downloader);

        UnityInstallResult firstInstall = await installer.InstallAsync(_gameDir);
        Assert.True(firstInstall.Success, firstInstall.Message);

        // Second install skips already-existing files, but must preserve previously tracked manifest entries and BepInExVersion.
        UnityInstallResult secondInstall = await installer.InstallAsync(_gameDir);
        Assert.True(secondInstall.Success, secondInstall.Message);
        Assert.Equal(0, secondInstall.ExtractedFileCount);

        string manifestPath = Path.Combine(_gameDir, UnityGameInspector.InstallManifestFileName);
        UnityInstallManifest? manifest = JsonSerializer.Deserialize<UnityInstallManifest>(File.ReadAllText(manifestPath, Encoding.UTF8));
        Assert.NotNull(manifest);
        Assert.Equal("v5.4.23.5", manifest.BepInExVersion);

        UnityUninstallResult uninstallResult = installer.Uninstall(_gameDir);
        Assert.True(uninstallResult.Success, uninstallResult.Message);
        Assert.Equal(5, uninstallResult.RemovedFileCount);
        Assert.False(File.Exists(Path.Combine(_gameDir, "winhttp.dll")));
        Assert.False(Directory.Exists(Path.Combine(_gameDir, "BepInEx")));
    }

    [Fact]
    public void Uninstall_ReturnsFalse_WhenManifestMissingOrCorrupt()
    {
        var installer = new UnityBepInExInstaller();

        // Missing manifest
        UnityUninstallResult missingResult = installer.Uninstall(_gameDir);
        Assert.False(missingResult.Success);
        Assert.Equal(0, missingResult.RemovedFileCount);

        // Corrupt JSON manifest
        string manifestPath = Path.Combine(_gameDir, UnityGameInspector.InstallManifestFileName);
        File.WriteAllText(manifestPath, "{ not-valid-json");

        UnityUninstallResult corruptResult = installer.Uninstall(_gameDir);
        Assert.False(corruptResult.Success);
        Assert.Equal(0, corruptResult.RemovedFileCount);
    }

    [Theory]
    [InlineData("winhttp.dll:evil")]
    [InlineData("..\\..\\evil.dll")]
    [InlineData("/etc/passwd")]
    [InlineData("\\Windows\\System32\\evil.dll")]
    public async Task InstallAsync_RejectsMaliciousZipEntries(string maliciousEntryName)
    {
        SetupMonoX64UnityGame(_gameDir);
        string[] filesBefore = Directory.GetFiles(_gameDir, "*", SearchOption.AllDirectories);

        byte[] bepInExZip = CreateZipBytes(
            ("winhttp.dll", "winhttp-stub"),
            ("BepInEx/core/BepInEx.dll", "bepinex-core"));
        byte[] maliciousXUnityZip = CreateZipBytes(
            ("BepInEx/plugins/XUnity.AutoTranslator/XUnity.AutoTranslator.Plugin.Core.dll", "ok"),
            (maliciousEntryName, "malicious-payload"));

        var handler = CreateStandardHandler(bepInExZip, maliciousXUnityZip);
        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _cacheDir);
        var installer = new UnityBepInExInstaller(downloader);

        UnityInstallResult result = await installer.InstallAsync(_gameDir);

        Assert.False(result.Success);
        Assert.False(result.BlockedByAntiCheat);
        Assert.Equal(0, result.ExtractedFileCount);

        string[] filesAfter = Directory.GetFiles(_gameDir, "*", SearchOption.AllDirectories);
        Assert.Equal(filesBefore.OrderBy(static x => x), filesAfter.OrderBy(static x => x));
        Assert.False(File.Exists(Path.Combine(_gameDir, "winhttp.dll")));
        Assert.False(Directory.Exists(Path.Combine(_gameDir, "BepInEx")));
        Assert.False(File.Exists(Path.Combine(_gameDir, UnityGameInspector.InstallManifestFileName)));
    }

    [Fact]
    public async Task InstallAsync_RejectsUnixSymlinkZipEntry()
    {
        SetupMonoX64UnityGame(_gameDir);
        string[] filesBefore = Directory.GetFiles(_gameDir, "*", SearchOption.AllDirectories);

        byte[] bepInExZip = CreateZipBytes(
            ("winhttp.dll", "winhttp-stub"));

        byte[] symlinkXUnityZip;
        using (var ms = new MemoryStream())
        {
            using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                ZipArchiveEntry entry = archive.CreateEntry("BepInEx/plugins/link.dll");
                entry.ExternalAttributes = 0xA1FF << 16; // Unix S_IFLNK (0xA000) | 0777
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                writer.Write("../../outside.dll");
            }

            symlinkXUnityZip = ms.ToArray();
        }

        var handler = CreateStandardHandler(bepInExZip, symlinkXUnityZip);
        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _cacheDir);
        var installer = new UnityBepInExInstaller(downloader);

        UnityInstallResult result = await installer.InstallAsync(_gameDir);

        Assert.False(result.Success);
        Assert.False(result.BlockedByAntiCheat);
        Assert.Equal(0, result.ExtractedFileCount);

        string[] filesAfter = Directory.GetFiles(_gameDir, "*", SearchOption.AllDirectories);
        Assert.Equal(filesBefore.OrderBy(static x => x), filesAfter.OrderBy(static x => x));
        Assert.False(File.Exists(Path.Combine(_gameDir, "winhttp.dll")));
    }

    [Fact]
    public async Task InstallAsync_HandlesDuplicateIniSectionHeaderCleanly()
    {
        SetupMonoX64UnityGame(_gameDir);

        string iniPath = Path.Combine(_gameDir, "BepInEx", "config", "AutoTranslatorConfig.ini");
        Directory.CreateDirectory(Path.GetDirectoryName(iniPath)!);
        File.WriteAllText(
            iniPath,
            "[General]\r\nLanguage=ja\r\n\r\n[Service]\r\nCustomServiceKey=KeepMe\r\n\r\n[UserSection]\r\nKeepIntact=1\r\n\r\n[Service]\r\nDuplicateKey=LeaveAlone\r\n",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        byte[] bepInExZip = CreateZipBytes(("winhttp.dll", "winhttp-stub"));
        byte[] xUnityZip = CreateZipBytes(("BepInEx/plugins/XUnity.AutoTranslator/XUnity.AutoTranslator.Plugin.Core.dll", "xunity-core"));

        var handler = CreateStandardHandler(bepInExZip, xUnityZip);
        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _cacheDir);
        var installer = new UnityBepInExInstaller(downloader);

        UnityInstallResult result = await installer.InstallAsync(_gameDir);
        Assert.True(result.Success, result.Message);

        string iniContent = File.ReadAllText(iniPath, Encoding.UTF8);
        int firstServiceIdx = iniContent.IndexOf("[Service]", StringComparison.Ordinal);
        int endpointIdx = iniContent.IndexOf("Endpoint=GoogleTranslateV2", StringComparison.Ordinal);
        int userSectionIdx = iniContent.IndexOf("[UserSection]", StringComparison.Ordinal);
        int keepIntactIdx = iniContent.IndexOf("KeepIntact=1", StringComparison.Ordinal);

        Assert.True(firstServiceIdx >= 0);
        Assert.True(endpointIdx > firstServiceIdx, "Endpoint should be inside the first [Service] section.");
        Assert.True(endpointIdx < userSectionIdx, "Endpoint must be inserted before [UserSection], not into an unrelated section.");
        Assert.True(keepIntactIdx > userSectionIdx);
        Assert.Contains("CustomServiceKey=KeepMe", iniContent, StringComparison.Ordinal);
        Assert.Contains("DuplicateKey=LeaveAlone", iniContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InstallAsync_ReturnsFailure_OnMalformedJsonResponse()
    {
        SetupMonoX64UnityGame(_gameDir);

        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{ not-valid-json", Encoding.UTF8, "application/json")
        });

        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _cacheDir);
        var installer = new UnityBepInExInstaller(downloader);

        UnityInstallResult result = await installer.InstallAsync(_gameDir);

        Assert.False(result.Success);
        Assert.False(result.BlockedByAntiCheat);
        Assert.Equal(0, result.ExtractedFileCount);
    }

    [Fact]
    public async Task InstallAsync_ReturnsFailure_OnHttpTimeout()
    {
        SetupMonoX64UnityGame(_gameDir);

        var handler = new FakeHttpMessageHandler(_ => throw new TaskCanceledException("The request timed out."));
        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _cacheDir);
        var installer = new UnityBepInExInstaller(downloader);

        UnityInstallResult result = await installer.InstallAsync(_gameDir, ct: CancellationToken.None);

        Assert.False(result.Success);
        Assert.False(result.BlockedByAntiCheat);
        Assert.Equal(0, result.ExtractedFileCount);
    }

    [Fact]
    public async Task InstallAsync_ThrowsOperationCanceledException_WhenCallerTokenCancelled()
    {
        SetupMonoX64UnityGame(_gameDir);

        var handler = new FakeHttpMessageHandler(_ => throw new InvalidOperationException("HTTP must not be called when already cancelled."));
        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _cacheDir);
        var installer = new UnityBepInExInstaller(downloader);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() => installer.InstallAsync(_gameDir, ct: cts.Token));
        Assert.Equal(0, handler.RequestCount);
    }

    [Fact]
    public void Uninstall_SkipsTamperedOutOfRootManifestEntry()
    {
        SetupMonoX64UnityGame(_gameDir);

        string outsideFile = Path.Combine(_tempRoot, "outside_secret.txt");
        File.WriteAllText(outsideFile, "do-not-delete");

        string insideFile = Path.Combine(_gameDir, "winhttp.dll");
        File.WriteAllText(insideFile, "installed-file");

        var tamperedManifest = new UnityInstallManifest(
            InstalledUtc: DateTime.UtcNow,
            Backend: "Mono",
            Architecture: "X64",
            BepInExVersion: "v5.4.23.5",
            XUnityVersion: "v5.6.3.1",
            InstalledFiles:
            [
                "../outside_secret.txt",
                "../../outside_secret.txt",
                "winhttp.dll"
            ]);

        string manifestPath = Path.Combine(_gameDir, UnityGameInspector.InstallManifestFileName);
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(tamperedManifest));

        var installer = new UnityBepInExInstaller();
        UnityUninstallResult result = installer.Uninstall(_gameDir);

        Assert.True(result.Success, result.Message);
        Assert.Equal(1, result.RemovedFileCount);
        Assert.True(File.Exists(outsideFile), "Out-of-root file must never be deleted.");
        Assert.False(File.Exists(insideFile));
        Assert.False(File.Exists(manifestPath));
    }

    [Fact]
    public async Task InstallAsync_RollsBackArchive1Files_WhenMidInstallFails()
    {
        SetupMonoX64UnityGame(_gameDir);
        string[] filesBefore = Directory.GetFiles(_gameDir, "*", SearchOption.AllDirectories);

        // Archive 1 extracts valid BepInEx files plus a regular file at BepInEx/plugins/conflict.
        // Archive 2 passes pre-validation, then fails with IOException when creating directory BepInEx/plugins/conflict.
        byte[] bepInExZip = CreateZipBytes(
            ("winhttp.dll", "winhttp-stub"),
            ("BepInEx/core/BepInEx.dll", "bepinex-core"),
            ("BepInEx/plugins/conflict", "file-blocking-directory"));
        byte[] xUnityZip = CreateZipBytes(
            ("BepInEx/plugins/conflict/XUnity.AutoTranslator.Plugin.Core.dll", "xunity-core"));

        var handler = CreateStandardHandler(bepInExZip, xUnityZip);
        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _cacheDir);
        var installer = new UnityBepInExInstaller(downloader);

        UnityInstallResult result = await installer.InstallAsync(_gameDir);

        Assert.False(result.Success);
        Assert.False(result.BlockedByAntiCheat);
        Assert.Equal(0, result.ExtractedFileCount);

        // Archive 1 files must be rolled back and empty BepInEx directories pruned.
        Assert.False(File.Exists(Path.Combine(_gameDir, "winhttp.dll")));
        Assert.False(File.Exists(Path.Combine(_gameDir, "BepInEx", "core", "BepInEx.dll")));
        Assert.False(File.Exists(Path.Combine(_gameDir, "BepInEx", "plugins", "conflict")));
        Assert.False(Directory.Exists(Path.Combine(_gameDir, "BepInEx")));
        Assert.False(File.Exists(Path.Combine(_gameDir, UnityGameInspector.InstallManifestFileName)));

        string[] filesAfter = Directory.GetFiles(_gameDir, "*", SearchOption.AllDirectories);
        Assert.Equal(filesBefore.OrderBy(static x => x), filesAfter.OrderBy(static x => x));
    }

    [Fact]
    public async Task InstallAsync_IL2CPP_X64_ExtractsBepInEx6AndXUnityIL2CPP_AndUninstallsCleanly()
    {
        Directory.CreateDirectory(Path.Combine(_gameDir, "Game_Data", "il2cpp_data"));
        File.WriteAllBytes(Path.Combine(_gameDir, "GameAssembly.dll"), CreateMinimalPeHeader(0x8664));
        File.WriteAllBytes(Path.Combine(_gameDir, "UnityPlayer.dll"), CreateMinimalPeHeader(0x8664));

        const string bepInExReleasesUrl = "https://api.github.com/repos/BepInEx/BepInEx/releases?per_page=50";
        const string bepInEx6DownloadUrl = "https://example.test/downloads/BepInEx-Unity.IL2CPP-win-x64-6.0.0-pre.2.zip";
        const string xUnityIl2CppDownloadUrl = "https://example.test/downloads/XUnity.AutoTranslator-BepInEx-IL2CPP-5.6.3.1.zip";

        const string bepInExReleasesJson = """
        [
          {
            "tag_name": "v6.0.0-pre.2",
            "draft": false,
            "prerelease": true,
            "assets": [
              {
                "name": "BepInEx-Unity.IL2CPP-win-x64-6.0.0-pre.2.zip",
                "browser_download_url": "https://example.test/downloads/BepInEx-Unity.IL2CPP-win-x64-6.0.0-pre.2.zip"
              }
            ]
          }
        ]
        """;

        const string xUnityIl2CppLatestJson = """
        {
          "tag_name": "v5.6.3.1",
          "assets": [
            {
              "name": "XUnity.AutoTranslator-BepInEx-5.6.3.1.zip",
              "browser_download_url": "https://example.test/downloads/XUnity.AutoTranslator-BepInEx-5.6.3.1.zip"
            },
            {
              "name": "XUnity.AutoTranslator-BepInEx-IL2CPP-5.6.3.1.zip",
              "browser_download_url": "https://example.test/downloads/XUnity.AutoTranslator-BepInEx-IL2CPP-5.6.3.1.zip"
            }
          ]
        }
        """;

        byte[] bepInEx6Zip = CreateZipBytes(
            ("winhttp.dll", "bepinex6-winhttp"),
            ("doorstop_config.ini", "[General]\nenabled=true"),
            ("BepInEx/core/BepInEx.Unity.IL2CPP.dll", "bepinex6-il2cpp-core"));
        byte[] xUnityIl2CppZip = CreateZipBytes(
            ("BepInEx/plugins/XUnity.AutoTranslator/XUnity.AutoTranslator.Plugin.Core.dll", "xunity-il2cpp-core"));

        var handler = new FakeHttpMessageHandler(req =>
        {
            string url = req.RequestUri?.AbsoluteUri ?? string.Empty;
            return url switch
            {
                bepInExReleasesUrl => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(bepInExReleasesJson, Encoding.UTF8, "application/json")
                },
                XUnityLatestUrl => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(xUnityIl2CppLatestJson, Encoding.UTF8, "application/json")
                },
                bepInEx6DownloadUrl => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(bepInEx6Zip)
                },
                xUnityIl2CppDownloadUrl => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(xUnityIl2CppZip)
                },
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        });

        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _cacheDir);
        var installer = new UnityBepInExInstaller(downloader);

        UnityInstallResult installResult = await installer.InstallAsync(_gameDir, targetLang: "tr", sourceLang: "en");

        Assert.True(installResult.Success, installResult.Message);
        Assert.False(installResult.BlockedByAntiCheat);
        Assert.Equal(4, installResult.ExtractedFileCount);

        // Verify BepInEx 6 IL2CPP & XUnity IL2CPP files
        Assert.True(File.Exists(Path.Combine(_gameDir, "winhttp.dll")));
        Assert.True(File.Exists(Path.Combine(_gameDir, "doorstop_config.ini")));
        Assert.True(File.Exists(Path.Combine(_gameDir, "BepInEx", "core", "BepInEx.Unity.IL2CPP.dll")));
        Assert.True(File.Exists(Path.Combine(_gameDir, "BepInEx", "plugins", "XUnity.AutoTranslator", "XUnity.AutoTranslator.Plugin.Core.dll")));

        // Verify Turkish AutoTranslatorConfig.ini
        string iniPath = Path.Combine(_gameDir, "BepInEx", "config", "AutoTranslatorConfig.ini");
        Assert.True(File.Exists(iniPath));
        string iniContent = File.ReadAllText(iniPath, Encoding.UTF8);
        Assert.Contains("Language=tr", iniContent, StringComparison.Ordinal);
        Assert.Contains("FromLanguage=en", iniContent, StringComparison.Ordinal);
        Assert.Contains("Endpoint=GoogleTranslateV2", iniContent, StringComparison.Ordinal);
        Assert.Contains("EnableTextMeshPro=True", iniContent, StringComparison.Ordinal);

        // Verify manifest records IL2CPP + X64 + versions
        string manifestPath = Path.Combine(_gameDir, UnityGameInspector.InstallManifestFileName);
        Assert.True(File.Exists(manifestPath));
        UnityInstallManifest? manifest = JsonSerializer.Deserialize<UnityInstallManifest>(File.ReadAllText(manifestPath, Encoding.UTF8));
        Assert.NotNull(manifest);
        Assert.Equal("Il2Cpp", manifest.Backend);
        Assert.Equal("X64", manifest.Architecture);
        Assert.Equal("v6.0.0-pre.2", manifest.BepInExVersion);
        Assert.Equal("v5.6.3.1", manifest.XUnityVersion);
        Assert.Equal(6, manifest.InstalledFiles.Count);

        // Clean uninstall
        UnityUninstallResult uninstallResult = installer.Uninstall(_gameDir);
        Assert.True(uninstallResult.Success, uninstallResult.Message);
        Assert.Equal(6, uninstallResult.RemovedFileCount);
        Assert.False(File.Exists(Path.Combine(_gameDir, "winhttp.dll")));
        Assert.False(File.Exists(Path.Combine(_gameDir, "doorstop_config.ini")));
        Assert.False(Directory.Exists(Path.Combine(_gameDir, "BepInEx")));
        Assert.False(File.Exists(manifestPath));

        // Original IL2CPP game files remain intact
        Assert.True(File.Exists(Path.Combine(_gameDir, "GameAssembly.dll")));
        Assert.True(File.Exists(Path.Combine(_gameDir, "UnityPlayer.dll")));
        Assert.True(Directory.Exists(Path.Combine(_gameDir, "Game_Data", "il2cpp_data")));
    }

    [Fact]
    public async Task InstallAsync_WithDefaultTurkishFallbackFont_WritesBehaviourOverrideFontAndForceUIResizing()
    {
        SetupMonoX64UnityGame(_gameDir);

        byte[] bepInExZip = CreateZipBytes(
            ("winhttp.dll", "winhttp-stub"),
            ("doorstop_config.ini", "[General]\nenabled=true"),
            ("BepInEx/core/BepInEx.dll", "bepinex-core"));
        byte[] xUnityZip = CreateZipBytes(
            ("BepInEx/plugins/XUnity.AutoTranslator/XUnity.AutoTranslator.Plugin.Core.dll", "xunity-core"));

        var handler = CreateStandardHandler(bepInExZip, xUnityZip);
        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _cacheDir);
        var installer = new UnityBepInExInstaller(downloader);

        UnityInstallResult result = await installer.InstallAsync(_gameDir, targetLang: "tr", sourceLang: "en");

        Assert.True(result.Success, result.Message);

        string iniPath = Path.Combine(_gameDir, "BepInEx", "config", "AutoTranslatorConfig.ini");
        string iniContent = File.ReadAllText(iniPath, Encoding.UTF8);
        Assert.Contains("[Behaviour]", iniContent, StringComparison.Ordinal);
        Assert.Contains("OverrideFont=Segoe UI", iniContent, StringComparison.Ordinal);
        Assert.Contains("ForceUIResizing=True", iniContent, StringComparison.Ordinal);
        Assert.DoesNotContain("FallbackFontTextMeshPro=", iniContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InstallAsync_WithTurkishFallbackFontDisabled_OmitsOverrideFont()
    {
        SetupMonoX64UnityGame(_gameDir);

        byte[] bepInExZip = CreateZipBytes(
            ("winhttp.dll", "winhttp-stub"),
            ("doorstop_config.ini", "[General]\nenabled=true"),
            ("BepInEx/core/BepInEx.dll", "bepinex-core"));
        byte[] xUnityZip = CreateZipBytes(
            ("BepInEx/plugins/XUnity.AutoTranslator/XUnity.AutoTranslator.Plugin.Core.dll", "xunity-core"));

        var handler = CreateStandardHandler(bepInExZip, xUnityZip);
        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _cacheDir);
        var installer = new UnityBepInExInstaller(downloader);

        UnityInstallResult result = await installer.InstallAsync(
            _gameDir,
            targetLang: "tr",
            sourceLang: "en",
            enableTurkishFallbackFont: false);

        Assert.True(result.Success, result.Message);

        string iniPath = Path.Combine(_gameDir, "BepInEx", "config", "AutoTranslatorConfig.ini");
        string iniContent = File.ReadAllText(iniPath, Encoding.UTF8);
        Assert.DoesNotContain("OverrideFont=", iniContent, StringComparison.Ordinal);
        Assert.DoesNotContain("ForceUIResizing=", iniContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InstallAsync_WithTmpFallbackFontBundleInBepInExFonts_WritesFallbackFontTextMeshPro()
    {
        SetupMonoX64UnityGame(_gameDir);

        string fontsDir = Path.Combine(_gameDir, "BepInEx", "Fonts");
        Directory.CreateDirectory(fontsDir);
        File.WriteAllText(Path.Combine(fontsDir, "00_readme.txt"), "ignore me");
        File.WriteAllText(Path.Combine(fontsDir, "01_notes.md"), "ignore me");
        File.WriteAllText(Path.Combine(fontsDir, "02_meta.json"), "{}");
        File.WriteAllBytes(Path.Combine(fontsDir, "velco_tr_tmp"), new byte[] { 1, 2, 3, 4 });

        byte[] bepInExZip = CreateZipBytes(
            ("winhttp.dll", "winhttp-stub"),
            ("doorstop_config.ini", "[General]\nenabled=true"),
            ("BepInEx/core/BepInEx.dll", "bepinex-core"));
        byte[] xUnityZip = CreateZipBytes(
            ("BepInEx/plugins/XUnity.AutoTranslator/XUnity.AutoTranslator.Plugin.Core.dll", "xunity-core"));

        var handler = CreateStandardHandler(bepInExZip, xUnityZip);
        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _cacheDir);
        var installer = new UnityBepInExInstaller(downloader);

        UnityInstallResult result = await installer.InstallAsync(_gameDir, targetLang: "tr", sourceLang: "en");

        Assert.True(result.Success, result.Message);

        string iniPath = Path.Combine(_gameDir, "BepInEx", "config", "AutoTranslatorConfig.ini");
        string iniContent = File.ReadAllText(iniPath, Encoding.UTF8);
        Assert.Contains("[Behaviour]", iniContent, StringComparison.Ordinal);
        Assert.Contains("OverrideFont=Segoe UI", iniContent, StringComparison.Ordinal);
        Assert.Contains("ForceUIResizing=True", iniContent, StringComparison.Ordinal);
        Assert.Contains("FallbackFontTextMeshPro=BepInEx/Fonts/velco_tr_tmp", iniContent, StringComparison.Ordinal);
    }
}
