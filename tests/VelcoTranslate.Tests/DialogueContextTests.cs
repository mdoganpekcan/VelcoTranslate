using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VelcoTranslate.Core.Caching;
using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Text;
using VelcoTranslate.Core.Translation;
using Xunit;

namespace VelcoTranslate.Tests;

public class DialogueContextTests
{
    private sealed class CapturingHttpMessageHandler(Func<HttpRequestMessage, string, HttpResponseMessage> responder)
        : HttpMessageHandler
    {
        public List<string> CapturedBodies { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content != null
                ? await request.Content.ReadAsStringAsync(cancellationToken)
                : string.Empty;
            CapturedBodies.Add(body);
            return responder(request, body);
        }
    }

    private sealed class SpyContextAwareProvider : IContextAwareTranslationProvider
    {
        public string Name => "SpyContextProvider";
        public int StandardCalls { get; private set; }
        public int ContextCalls { get; private set; }
        public IReadOnlyList<DialogueContextEntry>? LastContext { get; private set; }

        public Task<TranslationResult> TranslateAsync(string text, string sourceLanguage, string targetLanguage, CancellationToken ct = default)
        {
            StandardCalls++;
            return Task.FromResult(new TranslationResult(text, $"TR:{text}", Name, 5, false, true));
        }

        public Task<TranslationResult> TranslateWithContextAsync(
            string text,
            IReadOnlyList<DialogueContextEntry> context,
            string sourceLanguage,
            string targetLanguage,
            CancellationToken ct = default)
        {
            ContextCalls++;
            LastContext = context;
            return Task.FromResult(new TranslationResult(text, $"TR_CTX:{text}", Name, 6, false, true));
        }
    }

    [Fact]
    public void DialogueContextBuffer_EnforcesCapacityAndTtl()
    {
        DateTimeOffset now = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);
        var buffer = new DialogueContextBuffer(capacity: 4, ttl: TimeSpan.FromSeconds(45), clock: () => now);

        buffer.Record("Line 1", "Satır 1");
        now = now.AddSeconds(5);
        buffer.Record("Line 2", "Satır 2");
        now = now.AddSeconds(5);
        buffer.Record("Line 3", "Satır 3");
        now = now.AddSeconds(5);
        buffer.Record("Line 4", "Satır 4");
        now = now.AddSeconds(5);
        buffer.Record("Line 5", "Satır 5"); // Evicts Line 1

        var items = buffer.GetRecentContext();
        Assert.Equal(4, items.Count);
        Assert.Equal("Line 2", items[0].SourceText);
        Assert.Equal("Line 5", items[3].SourceText);

        // Advance past TTL of Line 2 (recorded at +5s, now is +20s -> at +51s Line 2 expires)
        now = new DateTimeOffset(2026, 12, 2, 10, 0, 51, TimeSpan.Zero);
        var remaining = buffer.GetRecentContext();
        Assert.Equal(3, remaining.Count);
        Assert.Equal("Line 3", remaining[0].SourceText);

        buffer.Clear();
        Assert.Empty(buffer.GetRecentContext());
    }

    [Fact]
    public async Task GeminiProvider_IncludesContextInPayload_OnlyWhenContextPresent()
    {
        var handler = new CapturingHttpMessageHandler((_, _) =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"candidates":[{"content":{"parts":[{"text":"Tamam."}]}}]}""", Encoding.UTF8, "application/json")
            });

        using var httpClient = new HttpClient(handler);
        var provider = new GeminiTranslationProvider(httpClient) { ApiKey = "test-key" };

        // Empty context -> standalone prompt preserved
        await provider.TranslateWithContextAsync("Hold on.", Array.Empty<DialogueContextEntry>(), "en", "tr");
        Assert.Single(handler.CapturedBodies);
        Assert.DoesNotContain("Recent dialogue context", handler.CapturedBodies[0]);
        Assert.Contains("CONSERVATIVE CONTEXT", handler.CapturedBodies[0]);

        // Non-empty context -> context block included
        var context = new[]
        {
            new DialogueContextEntry("Did you bring the key?", "Anahtarı getirdin mi?", DateTimeOffset.UtcNow)
        };
        await provider.TranslateWithContextAsync("Yes, I have it.", context, "en", "tr");
        Assert.Equal(2, handler.CapturedBodies.Count);
        Assert.Contains("Recent dialogue context", handler.CapturedBodies[1]);
        Assert.Contains("Did you bring the key?", handler.CapturedBodies[1]);
        Assert.Contains("Yes, I have it.", handler.CapturedBodies[1]);
    }

    [Fact]
    public async Task OpenAiProvider_IncludesContextInPayload_WhenContextPresent()
    {
        var handler = new CapturingHttpMessageHandler((_, _) =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"choices":[{"message":{"content":"Evet, bende."}}]}""", Encoding.UTF8, "application/json")
            });

        using var httpClient = new HttpClient(handler);
        var provider = new OpenAiCompatibleTranslationProvider(httpClient);

        var context = new[]
        {
            new DialogueContextEntry("Where is the radio?", "Telsiz nerede?", DateTimeOffset.UtcNow)
        };

        var result = await provider.TranslateWithContextAsync("Right here.", context, "en", "tr");

        Assert.True(result.IsSuccess);
        Assert.Equal("Evet, bende.", result.TranslatedText);
        Assert.Single(handler.CapturedBodies);
        using var doc = JsonDocument.Parse(handler.CapturedBodies[0]);
        string userContent = doc.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
        Assert.Contains("Recent dialogue context", userContent);
        Assert.Contains("Telsiz nerede?", userContent);
        Assert.Contains("Right here.", userContent);
    }

    [Fact]
    public async Task TranslationManager_UsesContextWhenEnabled_AndSkipsWhenDisabled()
    {
        string tempCachePath = Path.Combine(Path.GetTempPath(), $"vt_ctx_test_{Guid.NewGuid():N}.json");
        try
        {
            using var diskCache = new DiskCacheService(tempCachePath, TimeSpan.FromSeconds(10));
            var manager = new TranslationManager(diskCache);
            var spy = new SpyContextAwareProvider();
            manager.PrimaryProvider = spy;
            manager.FallbackProvider = spy;
            manager.EnableDialogueContext = true;

            // First line has no prior context -> standard call
            var r1 = await manager.TranslateAsync("Who goes there in the dark?", "en", "tr");
            Assert.True(r1.IsSuccess);
            Assert.Equal(1, spy.StandardCalls);
            Assert.Equal(0, spy.ContextCalls);

            // Second line receives first line as context -> context call
            var r2 = await manager.TranslateAsync("Lower your weapon right now!", "en", "tr");
            Assert.True(r2.IsSuccess);
            Assert.Equal(1, spy.ContextCalls);
            Assert.NotNull(spy.LastContext);
            Assert.Single(spy.LastContext!);
            Assert.Equal("Who goes there in the dark?", spy.LastContext![0].SourceText);

            // Disable context -> third line uses standard call
            manager.EnableDialogueContext = false;
            var r3 = await manager.TranslateAsync("Step into the light slowly.", "en", "tr");
            Assert.True(r3.IsSuccess);
            Assert.Equal(2, spy.StandardCalls);
            Assert.Equal(1, spy.ContextCalls);
        }
        finally
        {
            if (File.Exists(tempCachePath))
            {
                try { File.Delete(tempCachePath); } catch { }
            }
        }
    }
}
