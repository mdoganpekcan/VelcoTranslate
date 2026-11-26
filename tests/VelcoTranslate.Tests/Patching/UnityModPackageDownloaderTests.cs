using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using VelcoTranslate.Core.Patching.Unity;

namespace VelcoTranslate.Tests.Patching;

public class UnityModPackageDownloaderTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "vt_umdl_" + Guid.NewGuid().ToString("N"));

    public UnityModPackageDownloaderTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, true);
    }

    private sealed class FakeHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public FakeHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
            => _responder = responder;

        public int RequestCount { get; private set; }
        public List<HttpRequestMessage> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            Requests.Add(request);
            return Task.FromResult(_responder(request));
        }
    }

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private static byte[] CreateValidZipBytes(string entryName = "readme.txt", string content = "ok")
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry(entryName);
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            writer.Write(content);
        }
        return ms.ToArray();
    }

    [Fact]
    public async Task ResolveBepInExAsync_MonoX64_PicksWinX64ZipFromLatestRelease()
    {
        const string json = """
        {
          "tag_name": "v5.4.23.5",
          "assets": [
            {
              "name": "BepInEx_win_x86_5.4.23.5.zip",
              "browser_download_url": "https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.5/BepInEx_win_x86_5.4.23.5.zip"
            },
            {
              "name": "BepInEx_win_x64_5.4.23.5.zip",
              "browser_download_url": "https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.5/BepInEx_win_x64_5.4.23.5.zip"
            },
            {
              "name": "BepInEx_linux_x64_5.4.23.5.zip",
              "browser_download_url": "https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.5/BepInEx_linux_x64_5.4.23.5.zip"
            }
          ]
        }
        """;

        var handler = new FakeHttpMessageHandler(req =>
        {
            Assert.Equal("https://api.github.com/repos/BepInEx/BepInEx/releases/latest", req.RequestUri?.AbsoluteUri);
            Assert.Contains(req.Headers.UserAgent, h => string.Equals(h.Product?.Name, "VelcoTranslate-Patcher", StringComparison.Ordinal));
            Assert.Contains(req.Headers.Accept, h => string.Equals(h.MediaType, "application/vnd.github+json", StringComparison.OrdinalIgnoreCase));
            return JsonResponse(json);
        });

        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _tempDir);

        var pkg = await downloader.ResolveBepInExAsync(UnityScriptingBackend.Mono, UnityArchitecture.X64);

        Assert.Equal("BepInEx", pkg.Name);
        Assert.Equal("v5.4.23.5", pkg.Version);
        Assert.Equal("BepInEx_win_x64_5.4.23.5.zip", pkg.FileName);
        Assert.Equal("https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.5/BepInEx_win_x64_5.4.23.5.zip", pkg.DownloadUrl);
    }

    [Fact]
    public async Task ResolveBepInExAsync_MonoX64_FallsBackToLegacyPrefix()
    {
        const string json = """
        {
          "tag_name": "v5.4.21",
          "assets": [
            {
              "name": "BepInEx_x64_5.4.21.0.zip",
              "browser_download_url": "https://github.com/BepInEx/BepInEx/releases/download/v5.4.21/BepInEx_x64_5.4.21.0.zip"
            }
          ]
        }
        """;

        var handler = new FakeHttpMessageHandler(_ => JsonResponse(json));
        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _tempDir);

        var pkg = await downloader.ResolveBepInExAsync(UnityScriptingBackend.Mono, UnityArchitecture.X64);

        Assert.Equal("BepInEx_x64_5.4.21.0.zip", pkg.FileName);
    }

    [Fact]
    public async Task ResolveBepInExAsync_MonoX86_PicksWinX86Zip()
    {
        const string json = """
        {
          "tag_name": "v5.4.23.5",
          "assets": [
            {
              "name": "BepInEx_win_x86_5.4.23.5.zip",
              "browser_download_url": "https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.5/BepInEx_win_x86_5.4.23.5.zip"
            },
            {
              "name": "BepInEx_win_x64_5.4.23.5.zip",
              "browser_download_url": "https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.5/BepInEx_win_x64_5.4.23.5.zip"
            }
          ]
        }
        """;

        var handler = new FakeHttpMessageHandler(_ => JsonResponse(json));
        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _tempDir);

        var pkg = await downloader.ResolveBepInExAsync(UnityScriptingBackend.Mono, UnityArchitecture.X86);

        Assert.Equal("BepInEx_win_x86_5.4.23.5.zip", pkg.FileName);
    }

    [Fact]
    public async Task ResolveBepInExAsync_Il2CppX64_PicksNewestPreReleaseFromReleases()
    {
        const string json = """
        [
          {
            "tag_name": "v6.0.0-draft",
            "draft": true,
            "prerelease": true,
            "assets": [
              {
                "name": "BepInEx-Unity.IL2CPP-win-x64-6.0.0-draft.zip",
                "browser_download_url": "https://example.test/draft.zip"
              }
            ]
          },
          {
            "tag_name": "v5.4.23.5",
            "draft": false,
            "prerelease": false,
            "assets": [
              {
                "name": "BepInEx_win_x64_5.4.23.5.zip",
                "browser_download_url": "https://example.test/mono.zip"
              }
            ]
          },
          {
            "tag_name": "v6.0.0-pre.2",
            "draft": false,
            "prerelease": true,
            "assets": [
              {
                "name": "BepInEx-Unity.IL2CPP-win-x86-6.0.0-pre.2.zip",
                "browser_download_url": "https://github.com/BepInEx/BepInEx/releases/download/v6.0.0-pre.2/BepInEx-Unity.IL2CPP-win-x86-6.0.0-pre.2.zip"
              },
              {
                "name": "BepInEx-Unity.IL2CPP-win-x64-6.0.0-pre.2.zip",
                "browser_download_url": "https://github.com/BepInEx/BepInEx/releases/download/v6.0.0-pre.2/BepInEx-Unity.IL2CPP-win-x64-6.0.0-pre.2.zip"
              }
            ]
          }
        ]
        """;

        var handler = new FakeHttpMessageHandler(req =>
        {
            Assert.Equal("https://api.github.com/repos/BepInEx/BepInEx/releases?per_page=50", req.RequestUri?.AbsoluteUri);
            return JsonResponse(json);
        });

        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _tempDir);

        var pkg = await downloader.ResolveBepInExAsync(UnityScriptingBackend.Il2Cpp, UnityArchitecture.X64);

        Assert.Equal("BepInEx", pkg.Name);
        Assert.Equal("v6.0.0-pre.2", pkg.Version);
        Assert.Equal("BepInEx-Unity.IL2CPP-win-x64-6.0.0-pre.2.zip", pkg.FileName);
        Assert.Equal("https://github.com/BepInEx/BepInEx/releases/download/v6.0.0-pre.2/BepInEx-Unity.IL2CPP-win-x64-6.0.0-pre.2.zip", pkg.DownloadUrl);
    }

    [Fact]
    public async Task ResolveBepInExAsync_Il2CppX86_PicksWinX86Zip()
    {
        const string json = """
        [
          {
            "tag_name": "v6.0.0-pre.2",
            "assets": [
              {
                "name": "BepInEx-Unity.IL2CPP-win-x86-6.0.0-pre.2.zip",
                "browser_download_url": "https://github.com/BepInEx/BepInEx/releases/download/v6.0.0-pre.2/BepInEx-Unity.IL2CPP-win-x86-6.0.0-pre.2.zip"
              }
            ]
          }
        ]
        """;

        var handler = new FakeHttpMessageHandler(_ => JsonResponse(json));
        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _tempDir);

        var pkg = await downloader.ResolveBepInExAsync(UnityScriptingBackend.Il2Cpp, UnityArchitecture.X86);

        Assert.Equal("BepInEx-Unity.IL2CPP-win-x86-6.0.0-pre.2.zip", pkg.FileName);
    }

    [Fact]
    public async Task ResolveXUnityAsync_Mono_PicksBepInExZipExcludingIl2Cpp()
    {
        const string json = """
        {
          "tag_name": "v5.6.3.1",
          "assets": [
            {
              "name": "XUnity.AutoTranslator-BepInEx-IL2CPP-5.6.3.1.zip",
              "browser_download_url": "https://github.com/bbepis/XUnity.AutoTranslator/releases/download/v5.6.3.1/XUnity.AutoTranslator-BepInEx-IL2CPP-5.6.3.1.zip"
            },
            {
              "name": "XUnity.AutoTranslator-BepInEx-5.6.3.1.zip",
              "browser_download_url": "https://github.com/bbepis/XUnity.AutoTranslator/releases/download/v5.6.3.1/XUnity.AutoTranslator-BepInEx-5.6.3.1.zip"
            }
          ]
        }
        """;

        var handler = new FakeHttpMessageHandler(req =>
        {
            Assert.Equal("https://api.github.com/repos/bbepis/XUnity.AutoTranslator/releases/latest", req.RequestUri?.AbsoluteUri);
            return JsonResponse(json);
        });

        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _tempDir);

        var pkg = await downloader.ResolveXUnityAsync(UnityScriptingBackend.Mono);

        Assert.Equal("XUnity.AutoTranslator", pkg.Name);
        Assert.Equal("v5.6.3.1", pkg.Version);
        Assert.Equal("XUnity.AutoTranslator-BepInEx-5.6.3.1.zip", pkg.FileName);
        Assert.Equal("https://github.com/bbepis/XUnity.AutoTranslator/releases/download/v5.6.3.1/XUnity.AutoTranslator-BepInEx-5.6.3.1.zip", pkg.DownloadUrl);
    }

    [Fact]
    public async Task ResolveXUnityAsync_Il2Cpp_PicksIl2CppZip()
    {
        const string json = """
        {
          "tag_name": "v5.6.3.1",
          "assets": [
            {
              "name": "XUnity.AutoTranslator-BepInEx-5.6.3.1.zip",
              "browser_download_url": "https://github.com/bbepis/XUnity.AutoTranslator/releases/download/v5.6.3.1/XUnity.AutoTranslator-BepInEx-5.6.3.1.zip"
            },
            {
              "name": "XUnity.AutoTranslator-BepInEx-IL2CPP-5.6.3.1.zip",
              "browser_download_url": "https://github.com/bbepis/XUnity.AutoTranslator/releases/download/v5.6.3.1/XUnity.AutoTranslator-BepInEx-IL2CPP-5.6.3.1.zip"
            }
          ]
        }
        """;

        var handler = new FakeHttpMessageHandler(_ => JsonResponse(json));
        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _tempDir);

        var pkg = await downloader.ResolveXUnityAsync(UnityScriptingBackend.Il2Cpp);

        Assert.Equal("XUnity.AutoTranslator", pkg.Name);
        Assert.Equal("v5.6.3.1", pkg.Version);
        Assert.Equal("XUnity.AutoTranslator-BepInEx-IL2CPP-5.6.3.1.zip", pkg.FileName);
    }

    [Fact]
    public async Task EnsureDownloadedAsync_DownloadsAtomically_AndSecondCallUsesCacheWithZeroHttpRequests()
    {
        byte[] zipBytes = CreateValidZipBytes("BepInEx/core/BepInEx.dll", "payload");
        var handler = new FakeHttpMessageHandler(req =>
        {
            Assert.Contains(req.Headers.UserAgent, h => string.Equals(h.Product?.Name, "VelcoTranslate-Patcher", StringComparison.Ordinal));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(zipBytes)
            };
        });

        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _tempDir);
        var pkg = new ResolvedModPackage(
            "BepInEx",
            "v5.4.23.5",
            "https://example.test/BepInEx_win_x64_5.4.23.5.zip",
            "BepInEx_win_x64_5.4.23.5.zip");

        string firstPath = await downloader.EnsureDownloadedAsync(pkg);
        Assert.Equal(1, handler.RequestCount);
        Assert.Equal(Path.Combine(_tempDir, pkg.FileName), firstPath);
        Assert.True(File.Exists(firstPath));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));

        using (var archive = ZipFile.OpenRead(firstPath))
        {
            Assert.Single(archive.Entries);
        }

        string secondPath = await downloader.EnsureDownloadedAsync(pkg);
        Assert.Equal(firstPath, secondPath);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task EnsureDownloadedAsync_RedownloadsWhenCachedZipIsCorrupted()
    {
        string fileName = "XUnity.AutoTranslator-BepInEx-5.6.3.1.zip";
        string targetPath = Path.Combine(_tempDir, fileName);
        File.WriteAllBytes(targetPath, Encoding.UTF8.GetBytes("not a valid zip"));

        byte[] validZip = CreateValidZipBytes();
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(validZip)
        });

        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _tempDir);
        var pkg = new ResolvedModPackage("XUnity.AutoTranslator", "v5.6.3.1", "https://example.test/xunity.zip", fileName);

        string path = await downloader.EnsureDownloadedAsync(pkg);

        Assert.Equal(1, handler.RequestCount);
        Assert.Equal(targetPath, path);
        using var archive = ZipFile.OpenRead(path);
        Assert.Single(archive.Entries);
    }

    [Fact]
    public async Task EnsureDownloadedAsync_ThrowsAndCleansTempFile_WhenDownloadIsCorrupted()
    {
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes("corrupted-zip-data"))
        });

        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _tempDir);
        var pkg = new ResolvedModPackage("BepInEx", "v5.4.23.5", "https://example.test/bad.zip", "bad.zip");

        await Assert.ThrowsAsync<InvalidDataException>(() => downloader.EnsureDownloadedAsync(pkg));
        Assert.False(File.Exists(Path.Combine(_tempDir, "bad.zip")));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
    }

    [Theory]
    [InlineData("../evil.zip")]
    [InlineData("..\\evil.zip")]
    [InlineData("sub/evil.zip")]
    [InlineData("sub\\evil.zip")]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("")]
    [InlineData("   ")]
    public async Task EnsureDownloadedAsync_RejectsInvalidOrTraversalFileName(string badFileName)
    {
        var handler = new FakeHttpMessageHandler(_ => throw new InvalidOperationException("Should not issue HTTP request"));
        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _tempDir);
        var pkg = new ResolvedModPackage("BepInEx", "v1.0", "https://example.test/file.zip", badFileName);

        await Assert.ThrowsAsync<ArgumentException>(() => downloader.EnsureDownloadedAsync(pkg));
        Assert.Equal(0, handler.RequestCount);
    }

    [Theory]
    [InlineData("http://example.test/file.zip")]
    [InlineData("ftp://example.test/file.zip")]
    [InlineData("file:///C:/evil.zip")]
    [InlineData("not-a-valid-url")]
    [InlineData("")]
    [InlineData("   ")]
    public async Task EnsureDownloadedAsync_RejectsNonHttpsDownloadUrl(string badUrl)
    {
        var handler = new FakeHttpMessageHandler(_ => throw new InvalidOperationException("Should not issue HTTP request"));
        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _tempDir);
        var pkg = new ResolvedModPackage("BepInEx", "v1.0", badUrl, "file.zip");

        await Assert.ThrowsAsync<ArgumentException>(() => downloader.EnsureDownloadedAsync(pkg));
        Assert.Equal(0, handler.RequestCount);
    }

    [Fact]
    public async Task ResolveMethods_ThrowOnUnknownBackendOrArchitecture()
    {
        var handler = new FakeHttpMessageHandler(_ => throw new InvalidOperationException("Should not issue HTTP request"));
        using var httpClient = new HttpClient(handler);
        var downloader = new UnityModPackageDownloader(httpClient, _tempDir);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            downloader.ResolveBepInExAsync(UnityScriptingBackend.Unknown, UnityArchitecture.X64));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            downloader.ResolveBepInExAsync(UnityScriptingBackend.Mono, UnityArchitecture.Unknown));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            downloader.ResolveXUnityAsync(UnityScriptingBackend.Unknown));
    }
}
