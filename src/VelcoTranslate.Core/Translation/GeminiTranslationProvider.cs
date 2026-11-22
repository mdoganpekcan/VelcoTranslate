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

    private static HttpClient _httpClient = new(new SocketsHttpHandler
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
    public string ModelName { get; set; } = "gemini-3.5-flash-lite";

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
            string url = $"https://generativelanguage.googleapis.com/v1beta/models/{ModelName}:generateContent";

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
            // API anahtarı URL sorgusundan çıkarıldı, istek başlığına taşındı (log sızıntı koruması).
            request.Headers.Add("x-goog-api-key", ApiKey.Trim());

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
            // API anahtarı asla hata mesajına düşmesin (URL'den çıkarıldı, ancak defensive olarak filtrele).
            string safeMessage = SanitizeApiKey(ex.Message, ApiKey);
            return TranslationResult.Failed(text, Name, $"Gemini API hatası: {safeMessage}", sw.ElapsedMilliseconds);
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
            new("gemini-3.5-flash-lite", "gemini-3.5-flash-lite (En Hızlı / Önerilen - Oyun İçin İdeal)", true, "En düşük gecikmeli oyun altyazı çeviri modeli (Önerilen)"),
            new("gemini-2.5-flash", "gemini-2.5-flash", false, "Yüksek kalite flash modeli"),
            new("gemini-2.0-flash", "gemini-2.0-flash", false, "Ultra hızlı ve kararlı yeni nesil model"),
            new("gemini-1.5-flash", "gemini-1.5-flash", false, "Düşük kaynak tüketimli klasik model")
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
                    || lowerId.Contains("audio") || lowerId.Contains("tts")
                    || lowerId.Contains("transcribe") || lowerId.Contains("computer-use")
                    || lowerId.Contains("deep-research"))
                {
                    continue;
                }

                string desc = item.TryGetProperty("description", out var descElem)
                    ? descElem.GetString() ?? string.Empty
                    : string.Empty;

                int priority = GetPriority(modelId);
                bool isRecommended = priority == 0;
                string displayName = priority switch
                {
                    0 => $"{modelId} (En Hızlı / Önerilen - Oyun İçin İdeal)",
                    1 => $"{modelId} (Yüksek Kalite)",
                    3 => $"{modelId} (Yavaş / Ağır Çeviri)",
                    _ => modelId
                };
                if (string.IsNullOrWhiteSpace(desc))
                {
                    desc = priority switch
                    {
                        0 => "En düşük gecikmeli oyun altyazı çeviri modeli (Önerilen)",
                        1 => "Yüksek kalite flash çeviri modeli",
                        2 => "Diğer flash çeviri modeli",
                        3 => "Yavaş ama ağır kaliteli çeviri modeli",
                        _ => "Metin çeviri modeli"
                    };
                }

                result.Add(new GeminiModelItem(modelId, displayName, isRecommended, desc));
            }

            if (result.Count == 0)
            {
                return GetDefaultFallbackModels().ToList();
            }

            int GetPriority(string id)
            {
                string lower = id.ToLowerInvariant();
                // Öncelik 0: En hızlı / önerilen (oyun için ideal) — sadece belirtilen iki model
                if (lower.Equals("gemini-3.5-flash-lite") || lower.Equals("gemini-flash-lite-latest"))
                    return 0;
                // gemini-2.5-flash özel: diğer flash grubundan ayrı (Öncelik 2)
                if (lower.Equals("gemini-2.5-flash"))
                    return 2;
                // Yüksek kalite flash modelleri (Öncelik 1) — flash-lite de buraya düşer
                if (lower.Contains("flash"))
                    return 1;
                // Pro modelleri (Öncelik 3)
                if (lower.Contains("pro"))
                    return 3;
                // Diğer metin modelleri (Öncelik 4)
                return 4;
            }

            var sorted = result
                .OrderBy(m => GetPriority(m.ModelId))
                .ThenBy(m => m.ModelId, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (!sorted.Any(m => m.IsRecommended))
            {
                sorted.Insert(0, new GeminiModelItem(
                    "gemini-3.5-flash-lite",
                    "gemini-3.5-flash-lite (En Hızlı / Önerilen - Oyun İçin İdeal)",
                    true,
                    "En düşük gecikmeli oyun altyazı çeviri modeli (Önerilen)"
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

            string url = $"https://generativelanguage.googleapis.com/v1beta/models";
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            // API anahtarı URL sorgusundan çıkarıldı, istek başlığına taşındı (log sızıntı koruması).
            request.Headers.Add("x-goog-api-key", apiKey.Trim());
            using var response = await _modelHttpClient.SendAsync(request, cts.Token);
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

            string url = $"https://generativelanguage.googleapis.com/v1beta/models/{modelId.Trim()}:generateContent";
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
            // API anahtarı URL sorgusundan çıkarıldı, istek başlığına taşındı (log sızıntı koruması).
            request.Headers.Add("x-goog-api-key", apiKey.Trim());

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

    /// <summary>
    /// Kullanıcıya gösterilecek hata mesajından API anahtarını çıkarıp yerine "[REDACTED]" koyar.
    /// URL'den key'in çıkarıldıktan sonra defensive bir katman dahadır.
    /// </summary>
    private static string SanitizeApiKey(string message, string apiKey)
    {
        if (string.IsNullOrEmpty(message) || string.IsNullOrEmpty(apiKey))
            return message;
        return message.Replace(apiKey, "[REDACTED]", StringComparison.Ordinal)
                      .Replace(apiKey.Trim(), "[REDACTED]", StringComparison.Ordinal);
    }
}
