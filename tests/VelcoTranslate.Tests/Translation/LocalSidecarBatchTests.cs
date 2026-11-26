using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VelcoTranslate.Core.Caching;
using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Patching;
using VelcoTranslate.Core.Patching.Models;
using VelcoTranslate.Core.Translation;
using Xunit;

namespace VelcoTranslate.Tests.Translation;

public class LocalSidecarBatchTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "vt_ct2_" + Guid.NewGuid().ToString("N"));

    public LocalSidecarBatchTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task LocalSidecarTranslationProvider_TranslateBatchAsync_MapsTranslationsOneToOne()
    {
        string? capturedBody = null;
        string? capturedPath = null;
        var handler = new StubHttpHandler(async req =>
        {
            capturedPath = req.RequestUri?.AbsolutePath;
            capturedBody = await req.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"translations":["Oyunu Başlat","Ayarlar"]}""",
                    Encoding.UTF8,
                    "application/json")
            };
        });

        using var httpClient = new HttpClient(handler);
        var provider = new LocalSidecarTranslationProvider(httpClient)
        {
            EndpointUrl = "http://127.0.0.1:5000/translate"
        };

        IReadOnlyList<TranslationResult> results = await provider.TranslateBatchAsync(
            new[] { "Start Game", "Settings" },
            "en",
            "tr");

        Assert.Equal("/translate_batch", capturedPath);
        Assert.Contains("Start Game", capturedBody);
        Assert.Equal(2, results.Count);
        Assert.True(results[0].IsSuccess);
        Assert.Equal("Oyunu Başlat", results[0].TranslatedText);
        Assert.True(results[1].IsSuccess);
        Assert.Equal("Ayarlar", results[1].TranslatedText);
    }

    [Fact]
    public async Task LocalSidecarTranslationProvider_TranslateBatchAsync_SurfacesHttp500ErrorJson()
    {
        var handler = new StubHttpHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
        {
            Content = new StringContent(
                """{"error":"Library cublas64_12.dll is not found"}""",
                Encoding.UTF8,
                "application/json")
        }));

        using var httpClient = new HttpClient(handler);
        var provider = new LocalSidecarTranslationProvider(httpClient);

        IReadOnlyList<TranslationResult> results = await provider.TranslateBatchAsync(new[] { "Hello" }, "en", "tr");

        Assert.Single(results);
        Assert.False(results[0].IsSuccess);
        Assert.Contains("HTTP 500", results[0].ErrorMessage);
        Assert.Contains("cublas64_12.dll", results[0].ErrorMessage);
    }

    [Fact]
    public async Task LocalSidecarTranslationProvider_CheckHealthAsync_ParsesDeviceAndModel_AndHandlesOffline()
    {
        var okHandler = new StubHttpHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """{"status":"ok","model":"nllb-200-distilled-600m-int8","device":"cuda","compute_type":"int8"}""",
                Encoding.UTF8,
                "application/json")
        }));

        using var okClient = new HttpClient(okHandler);
        var okProvider = new LocalSidecarTranslationProvider(okClient);
        SidecarHealthStatus health = await okProvider.CheckHealthAsync();
        Assert.True(health.IsHealthy);
        Assert.Equal("cuda", health.Device);
        Assert.Equal("int8", health.ComputeType);
        Assert.Equal("nllb-200-distilled-600m-int8", health.Model);

        var offlineHandler = new StubHttpHandler(_ => throw new HttpRequestException("Connection refused"));
        using var offlineClient = new HttpClient(offlineHandler);
        var offlineProvider = new LocalSidecarTranslationProvider(offlineClient);
        SidecarHealthStatus offline = await offlineProvider.CheckHealthAsync();
        Assert.False(offline.IsHealthy);
    }

    [Fact]
    public async Task LocalSidecarTranslationProvider_RejectsNonLoopbackEndpoint()
    {
        int calls = 0;
        var handler = new StubHttpHandler(_ =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });

        using var httpClient = new HttpClient(handler);
        var provider = new LocalSidecarTranslationProvider(httpClient)
        {
            EndpointUrl = "https://evil.example.com/translate"
        };

        TranslationResult single = await provider.TranslateAsync("Hello", "en", "tr");
        IReadOnlyList<TranslationResult> batch = await provider.TranslateBatchAsync(new[] { "Hello" }, "en", "tr");
        SidecarHealthStatus health = await provider.CheckHealthAsync();

        Assert.False(single.IsSuccess);
        Assert.False(batch[0].IsSuccess);
        Assert.False(health.IsHealthy);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task BatchTranslationService_UsesNativeBatchProvider_WithoutMarkerWrapping_AndPreservesPlaceholdersAndCache()
    {
        var receivedInputs = new List<string>();
        var batchProvider = new FakeBatchProvider(texts =>
        {
            receivedInputs.AddRange(texts);
            return texts.Select(t =>
                new TranslationResult(t, t.Replace("Press", "Bas").Replace("Hello", "Merhaba"), "FakeBatch", 0, false, true))
                .ToList();
        });

        string cachePath = Path.Combine(_tempDir, "cache.db");
        using var cache = new SqlitePatchCache(cachePath);
        var service = new BatchTranslationService();
        var entries = new[]
        {
            new PatchEntry("k1", "Press {0} to jump", "ui.txt"),
            new PatchEntry("k2", "Hello Marine", "dialog.txt")
        };

        BatchTranslationSummary summary = await service.TranslateEntriesAsync(
            entries,
            batchProvider,
            cache,
            glossary: null,
            new PatchOptions(ApplyTurkishPostEdit: false));

        Assert.Null(summary.FatalError);
        Assert.Equal(2, summary.NewlyTranslated);
        // Native batch provider must receive masked placeholders WITHOUT "[0] " marker prefixes.
        Assert.Equal(2, receivedInputs.Count);
        Assert.DoesNotContain("[0]", receivedInputs[0]);
        Assert.Contains("<v0/>", receivedInputs[0]);

        Assert.Equal("Bas {0} to jump", summary.TranslationsByKey["k1"]);
        Assert.Equal("Merhaba Marine", summary.TranslationsByKey["k2"]);
        Assert.True(cache.TryGet("Press {0} to jump", "tr", out string cached));
        Assert.Equal("Bas {0} to jump", cached);
    }

    [Fact]
    public void OfflineModelCatalog_DefaultNllbModel_HasHttpsUrlsAndRequiredFiles()
    {
        OfflineModelSpec model = OfflineModelCatalog.DefaultModel;
        Assert.Equal("nllb-200-distilled-600m-int8", model.Id);
        Assert.Equal("nllb", model.ModelType);
        Assert.Contains(model.Files, f => f.FileName == "model.bin");
        Assert.Contains(model.Files, f => f.FileName == "shared_vocabulary.txt");
        Assert.Contains(model.Files, f => f.FileName == "sentencepiece.bpe.model");
        Assert.All(model.Files, f => Assert.StartsWith("https://", f.DownloadUrl, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void CTranslate2SidecarManager_ReportsStatusAndUninstallsCleanly()
    {
        string baseDir = Path.Combine(_tempDir, "OfflineEngine");
        var manager = new CTranslate2SidecarManager(baseDir);

        SidecarEngineStatus initial = manager.GetStatus();
        Assert.False(initial.IsRuntimeInstalled);
        Assert.False(initial.IsModelInstalled);
        Assert.False(initial.IsRunning);

        // Populate synthetic runtime + model files
        Directory.CreateDirectory(Path.Combine(manager.RuntimeDirectory, "Lib", "site-packages", "ctranslate2"));
        File.WriteAllBytes(manager.PythonExePath, new byte[] { 1, 2, 3 });

        string modelDir = manager.GetModelDirectory();
        Directory.CreateDirectory(modelDir);
        foreach (OfflineModelFile f in OfflineModelCatalog.DefaultModel.Files)
        {
            File.WriteAllBytes(Path.Combine(modelDir, f.FileName), new byte[] { 1, 2, 3, 4 });
        }

        SidecarEngineStatus ready = manager.GetStatus();
        Assert.True(ready.IsRuntimeInstalled);
        Assert.True(ready.IsModelInstalled);
        Assert.False(ready.IsRunning);

        (bool uninstalled, _) = manager.Uninstall();
        Assert.True(uninstalled);
        Assert.False(Directory.Exists(modelDir));
        Assert.False(Directory.Exists(manager.RuntimeDirectory));
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _handler;

        public StubHttpHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) => _handler = handler;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            _handler(request);
    }

    private sealed class FakeBatchProvider : IBatchTranslationProvider
    {
        private readonly Func<IReadOnlyList<string>, IReadOnlyList<TranslationResult>> _fn;

        public FakeBatchProvider(Func<IReadOnlyList<string>, IReadOnlyList<TranslationResult>> fn) => _fn = fn;

        public string Name => "FakeBatch";

        public Task<TranslationResult> TranslateAsync(string text, string sourceLanguage, string targetLanguage, CancellationToken ct = default)
            => Task.FromResult(_fn(new[] { text })[0]);

        public Task<IReadOnlyList<TranslationResult>> TranslateBatchAsync(
            IReadOnlyList<string> texts,
            string sourceLanguage,
            string targetLanguage,
            CancellationToken ct = default)
            => Task.FromResult(_fn(texts));
    }
}
