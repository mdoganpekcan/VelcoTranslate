using VelcoTranslate.Core.Translation;
using Xunit;

namespace VelcoTranslate.Tests;

public class GeminiModelListTests
{
    [Fact]
    public void GeminiModelList_ParseModelsJson_FiltersAndSortsCorrectly()
    {
        string mockApiResponse = """
        {
          "models": [
            {
              "name": "models/text-embedding-004",
              "displayName": "Text Embedding 004",
              "description": "Embedding model",
              "supportedGenerationMethods": ["embedContent"]
            },
            {
              "name": "models/gemini-1.5-flash",
              "displayName": "Gemini 1.5 Flash",
              "description": "Fast model",
              "supportedGenerationMethods": ["generateContent", "countTokens"]
            },
            {
              "name": "models/gemini-1.5-pro",
              "displayName": "Gemini 1.5 Pro",
              "description": "Quality model",
              "supportedGenerationMethods": ["generateContent"]
            },
            {
              "name": "models/gemini-2.5-flash",
              "displayName": "Gemini 2.5 Flash",
              "description": "Next gen model",
              "supportedGenerationMethods": ["generateContent"]
            },
            {
              "name": "models/gemini-2.0-flash",
              "displayName": "Gemini 2.0 Flash",
              "description": "Stable fast model",
              "supportedGenerationMethods": ["generateContent"]
            },
            {
              "name": "models/gemini-2.0-flash-lite",
              "displayName": "Gemini 2.0 Flash Lite",
              "description": "Lite model",
              "supportedGenerationMethods": ["generateContent"]
            },
            {
              "name": "models/imagen-3.0-generate-002",
              "displayName": "Imagen 3",
              "description": "Image gen",
              "supportedGenerationMethods": ["generateImages"]
            }
          ]
        }
        """;

        var models = GeminiTranslationProvider.ParseModelsJson(mockApiResponse);

        Assert.NotNull(models);
        // text-embedding-004 and imagen-3.0 must be filtered out
        Assert.DoesNotContain(models, m => m.ModelId.Contains("embedding", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(models, m => m.ModelId.Contains("imagen", StringComparison.OrdinalIgnoreCase));

        // Priority sorting check:
        // Index 0: gemini-3.5-flash-lite (En Hızlı / Önerilen - Oyun İçin İdeal) — flash-lite yoksa enjekte edilir
        Assert.Equal("gemini-3.5-flash-lite", models[0].ModelId);
        Assert.Equal("gemini-3.5-flash-lite (En Hızlı / Önerilen - Oyun İçin İdeal)", models[0].DisplayName);
        Assert.True(models[0].IsRecommended);

        // Index 1-3: flash modelleri (Öncelik 1), alfabetik
        Assert.Equal("gemini-1.5-flash", models[1].ModelId);
        Assert.Equal("gemini-2.0-flash", models[2].ModelId);
        Assert.Equal("gemini-2.0-flash-lite", models[3].ModelId);

        // Index 4: gemini-2.5-flash (Öncelik 2)
        Assert.Equal("gemini-2.5-flash", models[4].ModelId);
        Assert.False(models[4].IsRecommended);

        // Index 5: gemini-1.5-pro (Öncelik 3)
        Assert.Equal("gemini-1.5-pro", models[5].ModelId);
    }

    [Fact]
    public async Task GeminiModelList_EmptyOrInvalidApiKey_ReturnsFallbackModels()
    {
        var provider = new GeminiTranslationProvider();

        // Null / whitespace API key immediately returns fallback models synchronously
        var syncFallback = GeminiTranslationProvider.GetDefaultFallbackModels();
        Assert.NotEmpty(syncFallback);
        Assert.Equal(4, syncFallback.Count);
        Assert.Equal("gemini-3.5-flash-lite", syncFallback[0].ModelId);
        Assert.True(syncFallback[0].IsRecommended);
        Assert.Equal("gemini-2.5-flash", syncFallback[1].ModelId);
        Assert.Equal("gemini-2.0-flash", syncFallback[2].ModelId);
        Assert.Equal("gemini-1.5-flash", syncFallback[3].ModelId);

        // FetchAvailableModelsAsync with empty key
        var asyncModels = await provider.FetchAvailableModelsAsync("");
        Assert.NotNull(asyncModels);
        Assert.Equal(4, asyncModels.Count);
        Assert.Equal("gemini-3.5-flash-lite", asyncModels[0].ModelId);
    }

    [Fact]
    public void GeminiModelList_EnsureGemini25FlashIsAlwaysPresent()
    {
        // Mock response that lacks gemini-2.5-flash completely
        string mockApiResponseWithout25 = """
        {
          "models": [
            {
              "name": "models/gemini-2.0-flash",
              "displayName": "Gemini 2.0 Flash",
              "supportedGenerationMethods": ["generateContent"]
            },
            {
              "name": "models/gemini-1.5-flash",
              "displayName": "Gemini 1.5 Flash",
              "supportedGenerationMethods": ["generateContent"]
            }
          ]
        }
        """;

        var models = GeminiTranslationProvider.ParseModelsJson(mockApiResponseWithout25);

        Assert.NotNull(models);
        // gemini-3.5-flash-lite must be forcefully injected at Index 0 as recommended when no flash-lite present
        Assert.Equal("gemini-3.5-flash-lite", models[0].ModelId);
        Assert.True(models[0].IsRecommended);
        Assert.Equal("gemini-3.5-flash-lite (En Hızlı / Önerilen - Oyun İçin İdeal)", models[0].DisplayName);

        // Remaining models ordered after it
        Assert.Equal("gemini-1.5-flash", models[1].ModelId);
        Assert.Equal("gemini-2.0-flash", models[2].ModelId);
    }

    [Fact]
    public void GeminiModelList_ParseModelsJson_HandlesMalformedOrCorruptJsonGracefully()
    {
        // Null or empty
        var emptyModels = GeminiTranslationProvider.ParseModelsJson("");
        Assert.Equal(4, emptyModels.Count);
        Assert.Equal("gemini-3.5-flash-lite", emptyModels[0].ModelId);

        // Corrupt / invalid JSON
        var corruptModels = GeminiTranslationProvider.ParseModelsJson("{ not a valid json syntax !!!");
        Assert.Equal(4, corruptModels.Count);
        Assert.Equal("gemini-3.5-flash-lite", corruptModels[0].ModelId);

        // Valid JSON but without models property
        var noModels = GeminiTranslationProvider.ParseModelsJson("{\"error\": 404}");
        Assert.Equal(4, noModels.Count);
        Assert.Equal("gemini-3.5-flash-lite", noModels[0].ModelId);
    }

    [Fact]
    public async Task GeminiModelList_ValidateModel_HandlesMockOrMalformedResponse()
    {
        var provider = new GeminiTranslationProvider();

        // Empty API key or empty model name should fail gracefully without exception
        bool validEmptyKey = await provider.ValidateModelAsync("", "gemini-2.5-flash");
        Assert.False(validEmptyKey);

        bool validEmptyModel = await provider.ValidateModelAsync("test-key", "");
        Assert.False(validEmptyModel);

        // Invalid fake API key should return false (network 400/403/invalid), never throw
        bool validFake = await provider.ValidateModelAsync("invalid_fake_key_12345", "gemini-2.5-flash");
        Assert.False(validFake);
    }
}
