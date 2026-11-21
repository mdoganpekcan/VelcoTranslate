using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using VelcoTranslate.Core.Models;

namespace VelcoTranslate.Core.Translation;

/// <summary>
/// Gemini Model Descriptor for dynamic UI selection and prioritization.
/// </summary>
public record GeminiModelItem(string ModelId, string DisplayName, bool IsRecommended, string Description);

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

    private static readonly HttpClient _modelHttpClient = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectTimeout = TimeSpan.FromSeconds(4)
    })
    { Timeout = TimeSpan.FromSeconds(8) };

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

    public static IReadOnlyList<GeminiModelItem> GetDefaultFallbackModels()
    {
        return new List<GeminiModelItem>
        {
            new("gemini-2.5-flash", "gemini-2.5-flash (En İyi / Önerilen)", true, "En yeni, en hızlı ve en yüksek kaliteli oyun çeviri modeli (Varsayılan)"),
            new("gemini-2.0-flash", "gemini-2.0-flash (Hızlı / Kararlı)", false, "Ultra hızlı ve kararlı yeni nesil model"),
            new("gemini-1.5-flash", "gemini-1.5-flash (Hafif / Klasik)", false, "Düşük kaynak tüketimli klasik model")
        };
    }

    public static List<GeminiModelItem> ParseModelsJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return GetDefaultFallbackModels().ToList();
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (!root.TryGetProperty("models", out var modelsElem) || modelsElem.ValueKind != JsonValueKind.Array)
            {
                return GetDefaultFallbackModels().ToList();
            }

            var result = new List<GeminiModelItem>();

            foreach (var item in modelsElem.EnumerateArray())
            {
                // Must have supportedGenerationMethods containing "generateContent"
                bool supportsGenerateContent = false;
                if (item.TryGetProperty("supportedGenerationMethods", out var methodsElem) && methodsElem.ValueKind == JsonValueKind.Array)
                {
                    foreach (var m in methodsElem.EnumerateArray())
                    {
                        if (string.Equals(m.GetString(), "generateContent", StringComparison.OrdinalIgnoreCase))
                        {
                            supportsGenerateContent = true;
                            break;
                        }
                    }
                }

                if (!supportsGenerateContent)
                {
                    continue;
                }

                if (!item.TryGetProperty("name", out var nameElem))
                {
                    continue;
                }

                string rawName = nameElem.GetString() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(rawName)) continue;

                string modelId = rawName.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
                    ? rawName["models/".Length..]
                    : rawName;

                // Kara liste filtresi: render/imaj/ses/muzik modellerini dışla
                string lowerId = modelId.ToLowerInvariant();
                if (lowerId.Contains("lyria") || lowerId.Contains("robotics") || lowerId.Contains("banana")
                    || lowerId.Contains("clip") || lowerId.Contains("embed") || lowerId.Contains("imagen")
                    || lowerId.Contains("audio") || lowerId.Contains("tts"))
                {
                    continue;
                }

                string desc = item.TryGetProperty("description", out var descElem)
                    ? descElem.GetString() ?? string.Empty
                    : string.Empty;

                bool isRecommended = false;
                string displayName;

                if (string.Equals(modelId, "gemini-2.5-flash", StringComparison.OrdinalIgnoreCase))
                {
                    displayName = "gemini-2.5-flash (En İyi / Önerilen)";
                    isRecommended = true;
                    if (string.IsNullOrWhiteSpace(desc))
                    {
                        desc = "En yeni, en hızlı ve en yüksek kaliteli oyun çeviri modeli (Varsayılan)";
                    }
                }
                else if (string.Equals(modelId, "gemini-2.0-flash", StringComparison.OrdinalIgnoreCase))
                {
                    displayName = "gemini-2.0-flash (Hızlı / Kararlı)";
                    if (string.IsNullOrWhiteSpace(desc))
                    {
                        desc = "Ultra hızlı ve kararlı yeni nesil model";
                    }
                }
                else if (string.Equals(modelId, "gemini-1.5-flash", StringComparison.OrdinalIgnoreCase))
                {
                    displayName = "gemini-1.5-flash (Hafif / Klasik)";
                    if (string.IsNullOrWhiteSpace(desc))
                    {
                        desc = "Düşük kaynak tüketimli klasik model";
                    }
                }
                else if (string.Equals(modelId, "gemini-1.5-pro", StringComparison.OrdinalIgnoreCase))
                {
                    displayName = "gemini-1.5-pro (Ağır / Yüksek Kalite)";
                }
                else
                {
                    displayName = modelId;
                }

                result.Add(new GeminiModelItem(modelId, displayName, isRecommended, desc));
            }

            if (result.Count == 0)
            {
                return GetDefaultFallbackModels().ToList();
            }

            int GetPriority(string id)
            {
                if (id.Equals("gemini-2.5-flash", StringComparison.OrdinalIgnoreCase)) return 0;
                if (id.Equals("gemini-2.0-flash", StringComparison.OrdinalIgnoreCase)) return 1;
                if (id.Equals("gemini-1.5-flash", StringComparison.OrdinalIgnoreCase)) return 2;
                if (id.Equals("gemini-1.5-pro", StringComparison.OrdinalIgnoreCase)) return 3;
                if (id.Contains("flash", StringComparison.OrdinalIgnoreCase)) return 4;
                return 5;
            }

            var sorted = result
                .OrderBy(m => GetPriority(m.ModelId))
                .ThenBy(m => m.ModelId, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (!sorted.Any(m => string.Equals(m.ModelId, "gemini-2.5-flash", StringComparison.OrdinalIgnoreCase)))
            {
                sorted.Insert(0, new GeminiModelItem(
                    "gemini-2.5-flash",
                    "gemini-2.5-flash (En İyi / Önerilen)",
                    true,
                    "En yeni, en hızlı ve en yüksek kaliteli oyun çeviri modeli (Varsayılan)"
                ));
            }

            return sorted;
        }
        catch
        {
            return GetDefaultFallbackModels().ToList();
        }
    }

    public async Task<IReadOnlyList<GeminiModelItem>> FetchAvailableModelsAsync(string apiKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return GetDefaultFallbackModels();
        }

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(8));

            string url = $"https://generativelanguage.googleapis.com/v1beta/models?key={apiKey.Trim()}";
            using var response = await _modelHttpClient.GetAsync(url, cts.Token);
            if (!response.IsSuccessStatusCode)
            {
                return GetDefaultFallbackModels();
            }

            string json = await response.Content.ReadAsStringAsync(cts.Token);
            var models = ParseModelsJson(json);
            return models.Count > 0 ? models : GetDefaultFallbackModels();
        }
        catch
        {
            return GetDefaultFallbackModels();
        }
    }

    public async Task<bool> ValidateModelAsync(string apiKey, string modelId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(modelId))
        {
            return false;
        }

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(8));

            string url = $"https://generativelanguage.googleapis.com/v1beta/models/{modelId.Trim()}:generateContent?key={apiKey.Trim()}";
            var requestBody = new
            {
                contents = new[]
                {
                    new
                    {
                        parts = new[] { new { text = "Hello" } }
                    }
                },
                generationConfig = new
                {
                    temperature = 0.1,
                    maxOutputTokens = 10
                }
            };

            string jsonPayload = JsonSerializer.Serialize(requestBody);
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json")
            };

            using var response = await _modelHttpClient.SendAsync(request, cts.Token);
            if (!response.IsSuccessStatusCode)
            {
                return false;
            }

            string json = await response.Content.ReadAsStringAsync(cts.Token);
            string text = ParseGeminiResponse(json);
            return !string.IsNullOrWhiteSpace(text);
        }
        catch
        {
            return false;
        }
    }
}
