using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Translation;
using Xunit;

namespace VelcoTranslate.Tests;

public class GeminiRotationTests
{
    [Fact]
    public async Task TranslateAsync_RotatesToNextModel_OnHttp429And503_AndUpdatesQuotaSnapshot()
    {
        var requestedModels = new List<string>();
        var handler = new RoutingHandler(req =>
        {
            string path = req.RequestUri!.AbsolutePath;
            string model = ExtractModelName(path);
            requestedModels.Add(model);

            if (model == "gemini-2.5-flash")
            {
                return new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                {
                    Content = new StringContent("""{"error":{"code":429,"message":"Rate limit"}}""", Encoding.UTF8, "application/json")
                };
            }

            if (model == "gemini-2.5-flash-lite")
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                {
                    Content = new StringContent("""{"error":{"code":503,"message":"Overloaded"}}""", Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"candidates":[{"content":{"parts":[{"text":"Merhaba asker!"}]}}]}""", Encoding.UTF8, "application/json")
            };
        });

        using var httpClient = new HttpClient(handler);
        var provider = new GeminiTranslationProvider(httpClient)
        {
            ApiKey = "test-gemini-key",
            ModelName = "gemini-2.5-flash"
        };

        GeminiQuotaSnapshot? lastEvent = null;
        provider.QuotaUpdated += s => lastEvent = s;

        TranslationResult result = await provider.TranslateAsync("Hello soldier!", "en", "tr");

        Assert.True(result.IsSuccess);
        Assert.Equal("Merhaba asker!", result.TranslatedText);
        Assert.Equal(new[] { "gemini-2.5-flash", "gemini-2.5-flash-lite", "gemini-2.0-flash" }, requestedModels);

        Assert.NotNull(lastEvent);
        Assert.Equal("gemini-2.0-flash", lastEvent!.ActiveModel);
        Assert.Equal(1, lastEvent.DailyRequestCount);
        Assert.Contains("gemini-2.5-flash", lastEvent.CooldownModels);
        Assert.Contains("gemini-2.5-flash-lite", lastEvent.CooldownModels);
        Assert.Equal(GeminiTranslationProvider.TextRotationModels.Length - 2, lastEvent.AvailableModelCount);

        // Second request skips cooled-down models immediately.
        requestedModels.Clear();
        TranslationResult second = await provider.TranslateAsync("Stay sharp!", "en", "tr");
        Assert.True(second.IsSuccess);
        Assert.Equal(new[] { "gemini-2.0-flash" }, requestedModels);
        Assert.Equal(2, provider.GetQuotaSnapshot().DailyRequestCount);
    }

    private static string ExtractModelName(string path)
    {
        const string marker = "/models/";
        int start = path.IndexOf(marker, StringComparison.Ordinal);
        int end = path.IndexOf(":generateContent", StringComparison.Ordinal);
        return start >= 0 && end > start
            ? path[(start + marker.Length)..end]
            : path;
    }

    private sealed class RoutingHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _fn;

        public RoutingHandler(Func<HttpRequestMessage, HttpResponseMessage> fn) => _fn = fn;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_fn(request));
    }
}
