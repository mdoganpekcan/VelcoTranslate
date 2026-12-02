using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VelcoTranslate.Core.Translation;
using Xunit;

namespace VelcoTranslate.Tests;

public class LocalLlmProviderTests
{
    private sealed class MockHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }

    [Fact]
    public void GetPresetBaseUrl_ReturnsExpectedLocalEndpoints()
    {
        Assert.Equal("http://127.0.0.1:11434/v1", OpenAiCompatibleTranslationProvider.GetPresetBaseUrl(LocalLlmPreset.Ollama));
        Assert.Equal("http://127.0.0.1:1234/v1", OpenAiCompatibleTranslationProvider.GetPresetBaseUrl(LocalLlmPreset.LmStudio));
        Assert.Equal("http://127.0.0.1:20128/v1", OpenAiCompatibleTranslationProvider.GetPresetBaseUrl(LocalLlmPreset.Custom));
    }

    [Fact]
    public async Task FetchAvailableModelsAsync_ParsesModelsAndHandlesOfflineGracefully()
    {
        var okHandler = new MockHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"data":[{"id":"qwen2.5:7b"},{"id":"gemma2:9b"},{"id":"qwen2.5:7b"}]}""", Encoding.UTF8, "application/json")
        });
        using var okClient = new HttpClient(okHandler);
        var provider = new OpenAiCompatibleTranslationProvider(okClient);
        provider.ApplyPreset(LocalLlmPreset.Ollama);

        var models = await provider.FetchAvailableModelsAsync();
        Assert.Equal(2, models.Count);
        Assert.Equal("gemma2:9b", models[0]);
        Assert.Equal("qwen2.5:7b", models[1]);

        var (ok, _, msg) = await provider.TestConnectionAsync();
        Assert.True(ok);
        Assert.Contains("3 model", msg);

        var failHandler = new MockHandler(_ => throw new HttpRequestException("Connection refused"));
        using var failClient = new HttpClient(failHandler);
        var offlineProvider = new OpenAiCompatibleTranslationProvider(failClient);
        Assert.Empty(await offlineProvider.FetchAvailableModelsAsync());
        var (failOk, _, failMsg) = await offlineProvider.TestConnectionAsync();
        Assert.False(failOk);
        Assert.Contains("Connection refused", failMsg);
    }

    [Fact]
    public void LocalLlmCatalog_ProvidesHardwareTieredRecommendationsAndPullCommands()
    {
        Assert.Equal(3, LocalLlmCatalog.RecommendedModels.Count);
        Assert.Contains(LocalLlmCatalog.RecommendedModels, m => m.ModelId == "translategemma:4b" && m.IsDefaultRecommended);
        Assert.Contains(LocalLlmCatalog.RecommendedModels, m => m.ModelId == "gemma3:4b");
        Assert.Contains(LocalLlmCatalog.RecommendedModels, m => m.ModelId == "translategemma:12b");
        Assert.Equal("ollama pull translategemma:4b", LocalLlmCatalog.GetOllamaPullCommand("translategemma:4b"));
    }

    [Fact]
    public async Task TranslateAsync_UsesBatchTokenLimitAndPrompt_ForNumberedBatchPayload()
    {
        string? capturedBody = null;
        var handler = new MockHandler(req =>
        {
            capturedBody = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"choices":[{"message":{"content":"[0] Merhaba\n[1] Hoşça kal"}}]}""", Encoding.UTF8, "application/json")
            };
        });

        using var client = new HttpClient(handler);
        var provider = new OpenAiCompatibleTranslationProvider(client) { Model = "translategemma:12b" };

        var res = await provider.TranslateAsync("[0] Hello\n[1] Goodbye", "en", "tr");

        Assert.True(res.IsSuccess);
        Assert.NotNull(capturedBody);
        Assert.Contains("\"max_tokens\":2048", capturedBody);
        Assert.Contains("numbered line", capturedBody);
    }

    [Fact]
    public void LocalLlmCatalog_FiltersAndValidatesSearchInput()
    {
        var installed = new[] { "gemma3:4b", "translategemma:4b", "llama3.2:latest" };

        var filtered = LocalLlmCatalog.FilterModels(installed, "gemma");
        Assert.Equal(2, filtered.Count);

        // Exact case-insensitive match resolves canonical name
        var (ok1, model1, warn1) = LocalLlmCatalog.ResolveValidatedModel("GEMMA3:4B", installed, "translategemma:4b");
        Assert.True(ok1);
        Assert.Equal("gemma3:4b", model1);
        Assert.Null(warn1);

        // Unlisted typo reverts to last valid installed model with warning
        var (ok2, model2, warn2) = LocalLlmCatalog.ResolveValidatedModel("nonexistent-model", installed, "translategemma:4b");
        Assert.False(ok2);
        Assert.Equal("translategemma:4b", model2);
        Assert.NotNull(warn2);

        // Whitespace / invalid input when server not scanned reverts safely
        var (ok3, model3, warn3) = LocalLlmCatalog.ResolveValidatedModel("bad model name", Array.Empty<string>(), "gemma3:4b");
        Assert.False(ok3);
        Assert.Equal("gemma3:4b", model3);
        Assert.NotNull(warn3);
    }

    [Fact]
    public async Task OpenAiProvider_HandlesEmptyModelAnd404Gracefully()
    {
        var notFoundHandler = new MockHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var client = new HttpClient(notFoundHandler);
        var provider = new OpenAiCompatibleTranslationProvider(client) { Model = "" };

        var emptyRes = await provider.TranslateAsync("Hello", "en", "tr");
        Assert.False(emptyRes.IsSuccess);
        Assert.Contains("seçilmedi", emptyRes.ErrorMessage);

        provider.Model = "missing-model:7b";
        var notFoundRes = await provider.TranslateAsync("Hello", "en", "tr");
        Assert.False(notFoundRes.IsSuccess);
        Assert.Contains("missing-model:7b", notFoundRes.ErrorMessage);
        Assert.Contains("bulunamadı", notFoundRes.ErrorMessage);
    }
}
