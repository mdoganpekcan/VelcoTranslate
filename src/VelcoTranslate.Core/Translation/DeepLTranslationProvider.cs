using System.Diagnostics;
using System.Text.Json;
using VelcoTranslate.Core.Models;

namespace VelcoTranslate.Core.Translation;

public class DeepLTranslationProvider : ITranslationProvider
{
    private static readonly HttpClient _httpClient = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectTimeout = TimeSpan.FromSeconds(3)
    })
    { Timeout = TimeSpan.FromSeconds(4) };

    public string Name => "DeepL API (Ücretsiz / Pro)";
    public string ApiKey { get; set; } = string.Empty;

    public async Task<TranslationResult> TranslateAsync(string text, string sourceLanguage, string targetLanguage, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return TranslationResult.Failed(text, Name, "Empty text");
        }

        if (string.IsNullOrWhiteSpace(ApiKey))
        {
            return TranslationResult.Failed(text, Name, "DeepL API Key girilmedi");
        }

        var sw = Stopwatch.StartNew();

        try
        {
            string host = ApiKey.EndsWith(":fx") ? "https://api-free.deepl.com" : "https://api.deepl.com";
            string url = $"{host}/v2/translate";

            var form = new Dictionary<string, string>
            {
                ["text"] = text.Trim(),
                ["source_lang"] = sourceLanguage.ToUpperInvariant(),
                ["target_lang"] = targetLanguage.ToUpperInvariant()
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new FormUrlEncodedContent(form)
            };
            request.Headers.Add("Authorization", $"DeepL-Auth-Key {ApiKey.Trim()}");

            using var response = await _httpClient.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();

            string json = await response.Content.ReadAsStringAsync(ct);
            sw.Stop();

            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("translations", out var transArr) && transArr.GetArrayLength() > 0)
            {
                var first = transArr[0];
                if (first.TryGetProperty("text", out var textElem))
                {
                    string translated = textElem.GetString()?.Trim() ?? string.Empty;
                    return new TranslationResult(text, translated, Name, sw.ElapsedMilliseconds, false, true);
                }
            }

            return TranslationResult.Failed(text, Name, "Invalid DeepL JSON response", sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return TranslationResult.Failed(text, Name, ex.Message, sw.ElapsedMilliseconds);
        }
    }
}
