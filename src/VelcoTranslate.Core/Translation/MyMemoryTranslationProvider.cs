using System.Diagnostics;
using System.Text.Json;
using VelcoTranslate.Core.Models;

namespace VelcoTranslate.Core.Translation;

public class MyMemoryTranslationProvider : ITranslationProvider
{
    private static readonly HttpClient _httpClient = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectTimeout = TimeSpan.FromSeconds(3)
    })
    { Timeout = TimeSpan.FromSeconds(4) };

    public string Name => "MyMemory (Fallback)";

    public async Task<TranslationResult> TranslateAsync(string text, string sourceLanguage, string targetLanguage, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return TranslationResult.Failed(text, Name, "Empty text");
        }

        var sw = Stopwatch.StartNew();

        try
        {
            string url = $"https://api.mymemory.translated.net/get?q={Uri.EscapeDataString(text.Trim())}&langpair={sourceLanguage}|{targetLanguage}";

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Add("User-Agent", "VelcoTranslate/1.0");

            using var response = await _httpClient.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();

            string json = await response.Content.ReadAsStringAsync(ct);
            sw.Stop();

            string translated = ParseMyMemoryResponse(json);
            if (string.IsNullOrEmpty(translated))
            {
                return TranslationResult.Failed(text, Name, "Could not parse response", sw.ElapsedMilliseconds);
            }

            return new TranslationResult(text, translated, Name, sw.ElapsedMilliseconds, false, true);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return TranslationResult.Failed(text, Name, ex.Message, sw.ElapsedMilliseconds);
        }
    }

    public static string ParseMyMemoryResponse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("responseData", out var respData) &&
                respData.TryGetProperty("translatedText", out var translatedElem))
            {
                return translatedElem.GetString()?.Trim() ?? string.Empty;
            }
        }
        catch
        {
            // Fall through
        }

        return string.Empty;
    }
}
