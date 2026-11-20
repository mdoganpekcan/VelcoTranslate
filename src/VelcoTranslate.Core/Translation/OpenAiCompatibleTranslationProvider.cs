using System.Diagnostics;
using System.Text;
using System.Text.Json;
using VelcoTranslate.Core.Models;

namespace VelcoTranslate.Core.Translation;

public class OpenAiCompatibleTranslationProvider : ITranslationProvider
{
    private static readonly HttpClient _httpClient = new() { Timeout = TimeSpan.FromSeconds(5) };

    public string Name => "OpenAI / OmniRoute AI";
    public string BaseUrl { get; set; } = "http://127.0.0.1:20128/v1";
    public string Model { get; set; } = "gemini-3.8-flash";
    public string ApiKey { get; set; } = "none";

    public async Task<TranslationResult> TranslateAsync(string text, string sourceLanguage, string targetLanguage, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return TranslationResult.Failed(text, Name, "Empty text");
        }

        var sw = Stopwatch.StartNew();

        try
        {
            string url = $"{BaseUrl.TrimEnd('/')}/chat/completions";

            var payload = new
            {
                model = Model,
                messages = new[]
                {
                    new { role = "system", content = $"You are a professional game subtitle translator. Translate English game dialogue into natural Turkish ({targetLanguage}). Output ONLY the translated text without explanations, quotes, or notes." },
                    new { role = "user", content = text.Trim() }
                },
                temperature = 0.2,
                max_tokens = 150
            };

            string jsonPayload = JsonSerializer.Serialize(payload);
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json")
            };

            if (!string.IsNullOrEmpty(ApiKey) && ApiKey != "none")
            {
                request.Headers.Add("Authorization", $"Bearer {ApiKey}");
            }

            using var response = await _httpClient.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();

            string json = await response.Content.ReadAsStringAsync(ct);
            sw.Stop();

            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0)
            {
                var firstChoice = choices[0];
                if (firstChoice.TryGetProperty("message", out var msg) && msg.TryGetProperty("content", out var content))
                {
                    string translated = content.GetString()?.Trim() ?? string.Empty;
                    return new TranslationResult(text, translated, Name, sw.ElapsedMilliseconds, false, true);
                }
            }

            return TranslationResult.Failed(text, Name, "Invalid AI response structure", sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return TranslationResult.Failed(text, Name, ex.Message, sw.ElapsedMilliseconds);
        }
    }
}
