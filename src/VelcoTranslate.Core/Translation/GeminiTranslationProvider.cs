using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using VelcoTranslate.Core.Models;

namespace VelcoTranslate.Core.Translation;

/// <summary>
/// Official Google AI Studio (Gemini Flash) Translation Provider.
/// Delivers human-grade colloquial game localization (< 250-350 ms).
/// </summary>
public partial class GeminiTranslationProvider : ITranslationProvider
{
    [GeneratedRegex(@"<think>[\s\S]*?</think>", RegexOptions.IgnoreCase)]
    private static partial Regex ThinkTagRegex();

    [GeneratedRegex(@"^```[a-zA-Z]*\s*|\s*```$", RegexOptions.Singleline)]
    private static partial Regex MarkdownFenceRegex();

    private static readonly HttpClient _httpClient = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectTimeout = TimeSpan.FromSeconds(3)
    })
    { Timeout = TimeSpan.FromSeconds(2.5) };

    public string Name => "Google Gemini (En İyi Çeviri Kalitesi)";
    public string ApiKey { get; set; } = string.Empty;
    public string ModelName { get; set; } = "gemini-2.5-flash";

    public async Task<TranslationResult> TranslateAsync(string text, string sourceLanguage, string targetLanguage, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return TranslationResult.Failed(text, Name, "Empty text");
        }

        if (string.IsNullOrWhiteSpace(ApiKey))
        {
            return TranslationResult.Failed(text, Name, "Google AI Studio Gemini API anahtarı girilmedi. Ayarlardan API anahtarınızı girin.");
        }

        var sw = Stopwatch.StartNew();

        try
        {
            string url = $"https://generativelanguage.googleapis.com/v1beta/models/{ModelName}:generateContent?key={ApiKey.Trim()}";

            var requestBody = new
            {
                system_instruction = new
                {
                    parts = new[]
                    {
                        new { text = "You translate English video game subtitles into natural, spoken Turkish, the way people really talk. Characters address each other informally (use 'sen', not 'siz') unless the line is clearly formal. Keep character names, place names and speaker labels such as 'ATREUS:' or 'Jason:' exactly as they are. Keep line breaks. Keep the meaning and tone; do not add or leave out anything. Reply with only the translation, no explanations, notes or quotes." }
                    }
                },
                contents = new[]
                {
                    new
                    {
                        parts = new[]
                        {
                            new { text = text.Trim() }
                        }
                    }
                },
                generationConfig = new
                {
                    temperature = 0.2,
                    maxOutputTokens = 250
                }
            };

            string jsonPayload = JsonSerializer.Serialize(requestBody);
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json")
            };

            using var response = await _httpClient.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();

            string json = await response.Content.ReadAsStringAsync(ct);
            sw.Stop();

            string translated = ParseGeminiResponse(json);
            if (string.IsNullOrWhiteSpace(translated))
            {
                return TranslationResult.Failed(text, Name, "Could not extract text from Gemini response", sw.ElapsedMilliseconds);
            }

            return new TranslationResult(text, translated, Name, sw.ElapsedMilliseconds, false, true);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return TranslationResult.Failed(text, Name, $"Gemini API hatası: {ex.Message}", sw.ElapsedMilliseconds);
        }
    }

    public static string ParseGeminiResponse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("candidates", out var candidates) && candidates.GetArrayLength() > 0)
            {
                var candidate = candidates[0];
                if (candidate.TryGetProperty("content", out var content) &&
                    content.TryGetProperty("parts", out var parts) &&
                    parts.GetArrayLength() > 0)
                {
                    var part = parts[0];
                    if (part.TryGetProperty("text", out var textElem))
                    {
                        string raw = textElem.GetString() ?? string.Empty;
                        raw = ThinkTagRegex().Replace(raw, string.Empty).Trim();
                        raw = MarkdownFenceRegex().Replace(raw, string.Empty).Trim();
                        return raw.Trim('"', '\'', '`').Trim();
                    }
                }
            }
        }
        catch
        {
            // Fall through
        }

        return string.Empty;
    }
}
