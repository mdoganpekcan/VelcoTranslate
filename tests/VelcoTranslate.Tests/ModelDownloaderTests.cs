using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using VelcoTranslate.Core.Vision;
using Xunit;

namespace VelcoTranslate.Tests;

public class ModelDownloaderTests
{
    private static string ComputeSha256(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _send;
        public FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) => _send = send;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => _send(request, ct);
    }

    [Fact]
    public async Task DownloadModelsAsync_ValidSha256_SucceedsAndWritesFiles()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            byte[] content = new byte[] { 1, 2, 3, 4, 5 };
            string hash = ComputeSha256(content);

            var handler = new FakeHandler((req, ct) =>
            {
                var resp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(content)
                };
                return Task.FromResult(resp);
            });

            using var httpClient = new HttpClient(handler);
            var service = new ModelDownloaderService(httpClient, tmpDir);

            var existing = ModelDownloaderService.DefaultRapidOcrSpecs[0];
            var spec = existing with { FileName = "test_det.onnx", ExpectedSha256 = hash };
            var progressReports = new List<double>();
            var progress = new Progress<double>(p => progressReports.Add(p));

            var result = await service.DownloadModelsAsync(new[] { spec }, progress, CancellationToken.None);

            Assert.True(result.Success);
            Assert.Equal(tmpDir, result.TargetDirectory);
            Assert.True(File.Exists(Path.Combine(tmpDir, "test_det.onnx")));
            Assert.False(Directory.GetFiles(tmpDir, "*.tmp").Any());
            Assert.Equal(hash, ComputeSha256(File.ReadAllBytes(Path.Combine(tmpDir, "test_det.onnx"))));
            Assert.Single(progressReports);
            Assert.Equal(100.0, progressReports[0]);
        }
        finally
        {
            Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public async Task DownloadModelsAsync_Sha256Mismatch_DeletesTempFileAndReturnsFailure()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            byte[] content = new byte[] { 9, 9, 9 };

            var handler = new FakeHandler((req, ct) =>
            {
                var resp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(content)
                };
                return Task.FromResult(resp);
            });

            using var httpClient = new HttpClient(handler);
            var service = new ModelDownloaderService(httpClient, tmpDir);

            var spec = new ModelFileSpec("bad.onnx", "https://example.com/bad.onnx", "0000deadbeef");
            var result = await service.DownloadModelsAsync(new[] { spec }, null, CancellationToken.None);

            Assert.False(result.Success);
            Assert.Equal($"SHA256 mismatch for {spec.FileName}", result.Message);
            Assert.False(File.Exists(Path.Combine(tmpDir, "bad.onnx.tmp")));
            Assert.False(File.Exists(Path.Combine(tmpDir, "bad.onnx")));
        }
        finally
        {
            Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public async Task DownloadModelsAsync_HostUnreachable_ReturnsClearErrorWithoutThrowing()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            var handler = new FakeHandler((req, ct) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));

            using var httpClient = new HttpClient(handler);
            var service = new ModelDownloaderService(httpClient, tmpDir);

            var spec = new ModelFileSpec("x.onnx", "https://unreachable.example.com/x.onnx", "");
            var result = await service.DownloadModelsAsync(new[] { spec }, null, CancellationToken.None);

            Assert.False(result.Success);
            Assert.StartsWith("Download host unreachable:", result.Message);
        }
        finally
        {
            Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void VerifySha256_EmptyExpectedHash_ReturnsFalse()
    {
        var tmpFile = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        File.WriteAllBytes(tmpFile, new byte[] { 1, 2, 3 });
        try
        {
            Assert.False(ModelDownloaderService.VerifySha256(tmpFile, null));
            Assert.False(ModelDownloaderService.VerifySha256(tmpFile, string.Empty));
            Assert.False(ModelDownloaderService.VerifySha256(tmpFile, "   "));
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }
}
