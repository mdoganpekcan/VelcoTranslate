using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using VelcoTranslate.Core.Caching;
using VelcoTranslate.Core.Diagnostics;
using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Text;

namespace VelcoTranslate.Core.Translation;

/// <summary>
/// Gemini Model Descriptor for dynamic UI selection and prioritization.
/// </summary>
public record GeminiModelItem(string ModelId, string DisplayName, bool IsRecommended, string Description);

public sealed record GeminiQuotaSnapshot(
    string ActiveModel,
    int DailyRequestCount,
    int AvailableModelCount,
    int TotalPoolModels,
    IReadOnlyList<string> CooldownModels);

/// <summary>
/// Official Google AI Studio (Gemini Flash) Translation Provider.
/// Delivers human-grade colloquial game localization (< 250-350 ms).
/// </summary>
public partial class GeminiTranslationProvider : IContextAwareTranslationProvider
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

    private static readonly HttpClient _visionHttpClient = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectTimeout = TimeSpan.FromSeconds(5)
    })
    { Timeout = TimeSpan.FromSeconds(10) };

    public const string DefaultModelName = "gemini-2.5-flash";

    public string Name => "Google Gemini (En İyi Çeviri Kalitesi)";
    public string ApiKey { get; set; } = string.Empty;
    public string ModelName { get; set; } = DefaultModelName;
    public int ThinkingBudget { get; set; } = 400;

    public static string NormalizeModelName(string? modelName)
    {
        if (string.IsNullOrWhiteSpace(modelName))
            return DefaultModelName;
        string trimmed = modelName.Trim();
        if (string.Equals(trimmed, "gemini-3.5-flash-lite", StringComparison.OrdinalIgnoreCase))
            return DefaultModelName;
        return trimmed;
    }

    private readonly HttpClient? _injectedHttpClient;
    private readonly Queue<string> _recentLines = new();
    private readonly HashSet<string> _modelsWithoutThinkingConfig = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _contextLock = new();

    // --- Gemini hardening (v5.5 Task 4b) ---
    private AppSettings _settings;
    public AppSettings Settings
    {
        get => _settings;
        set => _settings = value ?? new AppSettings();
    }
    private readonly object _visionLock = new();
    private DateTime _visionUsageDate = DateTime.UtcNow.Date;
    private string? _cachedVisionFallbackModel;
    private string? _cachedVisionFallbackForModel;
    private static readonly string[] ThinkingBudgetRetryModels = { "gemini-2.5-flash", "gemini-2.5-flash-lite" };
    private static readonly string[] VisionFallbackModels =
    {
        "gemini-2.5-flash",
        "gemini-flash-lite-latest",
        "gemini-flash-latest"
    };

    public static readonly string[] TextRotationModels =
    {
        "gemini-2.5-flash",
        "gemini-2.5-flash-lite",
        "gemini-2.0-flash",
        "gemini-2.0-flash-lite",
        "gemini-flash-lite-latest",
        "gemini-flash-latest"
    };

    private readonly object _quotaLock = new();
    private readonly Dictionary<string, DateTime> _modelCooldownUntilUtc = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _textUsageDateUtc = DateTime.UtcNow.Date;
    private int _dailyTextRequestCount;
    private string _activeModelName = DefaultModelName;

    public event Action<GeminiQuotaSnapshot>? QuotaUpdated;

    public GeminiTranslationProvider(HttpClient? httpClient = null, AppSettings? settings = null)
    {
        _injectedHttpClient = httpClient;
        _settings = settings ?? new AppSettings();
    }

    public void ClearContext()
    {
        lock (_contextLock)
        {
            _recentLines.Clear();
        }
    }

    public void AddRecentLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        lock (_contextLock)
        {
            _recentLines.Enqueue(line.Trim());
            while (_recentLines.Count > 5)
            {
                _recentLines.Dequeue();
            }
        }
    }

    public int RecentLineCount
    {
        get
        {
            lock (_contextLock) { return _recentLines.Count; }
        }
    }

    public GeminiQuotaSnapshot GetQuotaSnapshot()
    {
        lock (_quotaLock)
        {
            DateTime now = DateTime.UtcNow;
            PruneExpiredCooldownsLocked(now);
            RollTextUsageDateLocked(now);

            var cooled = _modelCooldownUntilUtc.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
            int available = Math.Max(0, TextRotationModels.Length - cooled.Count);
            return new GeminiQuotaSnapshot(_activeModelName, _dailyTextRequestCount, available, TextRotationModels.Length, cooled);
        }
    }

    private void PruneExpiredCooldownsLocked(DateTime nowUtc)
    {
        if (_modelCooldownUntilUtc.Count == 0) return;

        var expired = _modelCooldownUntilUtc
            .Where(kv => kv.Value <= nowUtc)
            .Select(kv => kv.Key)
            .ToList();

        foreach (string key in expired)
        {
            _modelCooldownUntilUtc.Remove(key);
        }
    }

    private void RollTextUsageDateLocked(DateTime nowUtc)
    {
        if (_textUsageDateUtc != nowUtc.Date)
        {
            _textUsageDateUtc = nowUtc.Date;
            _dailyTextRequestCount = 0;
        }
    }

    private List<string> BuildRotationCandidates()
    {
        string primary = NormalizeModelName(ModelName);
        var ordered = new List<string>(TextRotationModels.Length + 1) { primary };
        foreach (string poolModel in TextRotationModels)
        {
            if (!ordered.Contains(poolModel, StringComparer.OrdinalIgnoreCase))
            {
                ordered.Add(poolModel);
            }
        }

        lock (_quotaLock)
        {
            DateTime now = DateTime.UtcNow;
            PruneExpiredCooldownsLocked(now);
            var available = ordered.Where(m => !_modelCooldownUntilUtc.ContainsKey(m)).ToList();
            return available.Count > 0 ? available : new List<string> { primary };
        }
    }

    private void MarkModelCooldown(string model, TimeSpan duration)
    {
        GeminiQuotaSnapshot snapshot;
        lock (_quotaLock)
        {
            DateTime now = DateTime.UtcNow;
            _modelCooldownUntilUtc[model] = now + duration;
            PruneExpiredCooldownsLocked(now);
            RollTextUsageDateLocked(now);
            var cooled = _modelCooldownUntilUtc.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
            int available = Math.Max(0, TextRotationModels.Length - cooled.Count);
            snapshot = new GeminiQuotaSnapshot(_activeModelName, _dailyTextRequestCount, available, TextRotationModels.Length, cooled);
        }

        QuotaUpdated?.Invoke(snapshot);
    }

    private void RecordSuccessfulRequest(string model)
    {
        GeminiQuotaSnapshot snapshot;
        lock (_quotaLock)
        {
            DateTime now = DateTime.UtcNow;
            PruneExpiredCooldownsLocked(now);
            RollTextUsageDateLocked(now);
            _activeModelName = model;
            _dailyTextRequestCount++;
            var cooled = _modelCooldownUntilUtc.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
            int available = Math.Max(0, TextRotationModels.Length - cooled.Count);
            snapshot = new GeminiQuotaSnapshot(_activeModelName, _dailyTextRequestCount, available, TextRotationModels.Length, cooled);
        }

        QuotaUpdated?.Invoke(snapshot);
    }

    public Task<TranslationResult> TranslateAsync(string text, string sourceLanguage, string targetLanguage, CancellationToken ct = default)
        => TranslateCoreAsync(text, null, sourceLanguage, targetLanguage, ct);

    public Task<TranslationResult> TranslateWithContextAsync(
        string text,
        IReadOnlyList<DialogueContextEntry> context,
        string sourceLanguage,
        string targetLanguage,
        CancellationToken ct = default)
        => TranslateCoreAsync(text, context, sourceLanguage, targetLanguage, ct);

    private async Task<TranslationResult> TranslateCoreAsync(
        string text,
        IReadOnlyList<DialogueContextEntry>? context,
        string sourceLanguage,
        string targetLanguage,
        CancellationToken ct)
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
        List<string> candidates = BuildRotationCandidates();
        string currentAttemptModel = candidates[0];
        bool hasContext = context is { Count: > 0 };
        string systemPrompt = hasContext
            ? "You translate English video game subtitles into natural, spoken Turkish, the way people really talk. Characters address each other informally (use 'sen', not 'siz') unless the line is clearly formal. Keep character names, place names and speaker labels such as 'ATREUS:' or 'Jason:' exactly as they are. Keep line breaks. Keep the meaning and tone; do not add or leave out anything. Use the recent dialogue context strictly to keep pronouns, speaker tone, and formality ('sen'/'siz') consistent. Translate ONLY the current subtitle line; reply with only the translation, no explanations, notes or quotes."
            : "You translate English video game subtitles into natural, spoken Turkish, the way people really talk. Characters address each other informally (use 'sen', not 'siz') unless the line is clearly formal. Keep character names, place names and speaker labels such as 'ATREUS:' or 'Jason:' exactly as they are. Keep line breaks. Keep the meaning and tone; do not add or leave out anything. Reply with only the translation, no explanations, notes or quotes. CONSERVATIVE CONTEXT: translate each subtitle line as a standalone unit; do not carry over unresolved pronouns, names or context from previous lines, and do not invent context that is not present in the current line.";
        string userPrompt = hasContext
            ? OpenAiCompatibleTranslationProvider.BuildContextPrompt(text.Trim(), context!)
            : text.Trim();

        try
        {
            bool isBatchPayload = text.Length > 250 || text.Contains("[0] ", StringComparison.Ordinal);
            int maxTokens = isBatchPayload ? 2048 : 250;
            HttpClient activeClient = _injectedHttpClient ?? (isBatchPayload ? _visionHttpClient : _httpClient);

            HttpResponseMessage? finalResponse = null;

            for (int i = 0; i < candidates.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                string candidateModel = candidates[i];
                currentAttemptModel = candidateModel;

                string url = $"https://generativelanguage.googleapis.com/v1beta/models/{candidateModel}:generateContent";
                bool supportsThinking = (Array.IndexOf(ThinkingBudgetRetryModels, candidateModel) >= 0
                    || candidateModel.Contains("flash", StringComparison.OrdinalIgnoreCase))
                    && !_modelsWithoutThinkingConfig.Contains(candidateModel);

                var requestBody = new
                {
                    system_instruction = new
                    {
                        parts = new[]
                        {
                            new { text = systemPrompt }
                        }
                    },
                    contents = new[]
                    {
                        new
                        {
                            parts = new[]
                            {
                                new { text = userPrompt }
                            }
                        }
                    },
                    generationConfig = new
                    {
                        temperature = 0.2,
                        maxOutputTokens = maxTokens,
                        thinkingConfig = supportsThinking ? new { thinkingBudget = 0 } : null
                    }
                };

                string jsonPayload = JsonSerializer.Serialize(requestBody);
                using var request = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json")
                };
                request.Headers.Add("x-goog-api-key", ApiKey.Trim());

                HttpResponseMessage response;
                try
                {
                    response = await activeClient.SendAsync(request, ct);

                    // thinkingBudget 400 ile desteklenmeyen model: HTTP 400 -> alan cikarilmis olarak yeniden dene.
                    if (response.StatusCode == HttpStatusCode.BadRequest && supportsThinking)
                    {
                        response.Dispose();
                        var retryBody = new
                        {
                            system_instruction = requestBody.system_instruction,
                            contents = requestBody.contents,
                            generationConfig = new { temperature = 0.2, maxOutputTokens = maxTokens }
                        };
                        string retryPayload = JsonSerializer.Serialize(retryBody);
                        using var retryRequest = new HttpRequestMessage(HttpMethod.Post, url)
                        {
                            Content = new StringContent(retryPayload, Encoding.UTF8, "application/json")
                        };
                        retryRequest.Headers.Add("x-goog-api-key", ApiKey.Trim());
                        response = await activeClient.SendAsync(retryRequest, ct);
                        _modelsWithoutThinkingConfig.Add(candidateModel);
                    }
                }
                catch (TaskCanceledException) when (!ct.IsCancellationRequested)
                {
                    MarkModelCooldown(candidateModel, TimeSpan.FromSeconds(30));
                    Log.Warn("GEMINI", $"Model '{candidateModel}' timed out; rotating to next candidate.");
                    if (i + 1 < candidates.Count)
                    {
                        continue;
                    }
                    throw;
                }

                if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable or HttpStatusCode.NotFound)
                {
                    TimeSpan cooldown = response.StatusCode switch
                    {
                        HttpStatusCode.TooManyRequests => TimeSpan.FromSeconds(60),
                        HttpStatusCode.ServiceUnavailable => TimeSpan.FromSeconds(30),
                        _ => TimeSpan.FromMinutes(60)
                    };

                    MarkModelCooldown(candidateModel, cooldown);
                    Log.Warn("GEMINI", $"Model '{candidateModel}' returned HTTP {(int)response.StatusCode}; rotating to next candidate.");

                    if (i + 1 < candidates.Count)
                    {
                        response.Dispose();
                        continue;
                    }
                }

                finalResponse = response;
                break;
            }

            if (finalResponse is null)
            {
                return TranslationResult.Failed(text, Name, $"Gemini API hatası (model={currentAttemptModel}): Yanıt alınamadı.", sw.ElapsedMilliseconds);
            }

            using (finalResponse)
            {
                finalResponse.EnsureSuccessStatusCode();
                string json = await finalResponse.Content.ReadAsStringAsync(ct);
                sw.Stop();

                string translated = ParseGeminiResponse(json);
                if (string.IsNullOrWhiteSpace(translated))
                {
                    return TranslationResult.Failed(text, Name, "Could not extract text from Gemini response", sw.ElapsedMilliseconds);
                }

                RecordSuccessfulRequest(currentAttemptModel);

                lock (_contextLock)
                {
                    _recentLines.Enqueue(text.Trim());
                    while (_recentLines.Count > 5)
                    {
                        _recentLines.Dequeue();
                    }
                }

                return new TranslationResult(text, translated, Name, sw.ElapsedMilliseconds, false, true);
            }
        }
        catch (Exception ex)
        {
            sw.Stop();
            string safeMessage = SanitizeApiKey(ex.Message, ApiKey);
            return TranslationResult.Failed(text, Name, $"Gemini API hatası (model={currentAttemptModel}): {safeMessage}", sw.ElapsedMilliseconds);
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
                        return raw.Trim('"', '\\', '`').Trim();
                    }
                }
            }
        }
        catch (Exception ex)
        {
            // Fall through
        }

        return string.Empty;
    }

    public static IReadOnlyList<GeminiModelItem> GetDefaultFallbackModels()
    {
        return new List<GeminiModelItem>
        {
            new("gemini-2.5-flash", "gemini-2.5-flash (En Hızlı / Önerilen - Oyun İçin İdeal)", true, "En düşük gecikmeli ve yüksek kaliteli oyun altyazı/Vision modeli (Önerilen)"),
            new("gemini-2.5-flash-lite", "gemini-2.5-flash-lite (Hızlı / Ekonomik)", false, "Düşük gecikmeli hafif flash çeviri modeli"),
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
                // Priority 0: Real Google AI Studio recommended models (fast + Vision capable)
                if (lower.Equals("gemini-2.5-flash") || lower.Equals("gemini-2.5-flash-lite") || lower.Equals("gemini-flash-lite-latest"))
                    return 0;
                // Priority 1: Other flash models
                if (lower.Contains("flash"))
                    return 1;
                // Priority 3: Pro models
                if (lower.Contains("pro"))
                    return 3;
                // Priority 4: Other text models
                return 4;
            }

            var sorted = result
                .OrderBy(m => GetPriority(m.ModelId))
                .ThenBy(m => m.ModelId, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (!sorted.Any(m => m.IsRecommended))
            {
                sorted.Insert(0, new GeminiModelItem(
                    DefaultModelName,
                    $"{DefaultModelName} (En Hızlı / Önerilen - Oyun İçin İdeal)",
                    true,
                    "En düşük gecikmeli ve yüksek kaliteli oyun altyazı/Vision modeli (Önerilen)"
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
            using var response = await (_injectedHttpClient ?? _modelHttpClient).SendAsync(request, cts.Token);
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

    public async Task<TranslationResult> TranslateImageAsync(string base64Image, string sourceLanguage, string targetLanguage, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(base64Image))
            return TranslationResult.Failed(string.Empty, Name, "Görüntü verisi boş.");

        if (string.IsNullOrWhiteSpace(ApiKey))
            return TranslationResult.Failed(string.Empty, Name, "Gemini API anahtarı girilmemiş.");

        // Gizlilik onayı kontrolü
        if (!_settings.VisionPrivacyConsentAccepted)
            return TranslationResult.Failed(string.Empty, Name, "Görsel dil modeli (Vision-LLM) kullanımı için gizlilik onayı alınmamış.");

        // Günlük kota ve tarih sıfırlama kontrolü
        string todayStr = DateTime.UtcNow.Date.ToString("yyyy-MM-dd");
        lock (_visionLock)
        {
            if (_settings.VisionUsageDate != todayStr)
            {
                _settings.VisionUsageDate = todayStr;
                _settings.VisionUsageCount = 0;
            }

            if (_settings.DailyVisionRequestLimit > 0 && _settings.VisionUsageCount >= _settings.DailyVisionRequestLimit)
            {
                return TranslationResult.Failed(string.Empty, Name, "Günlük Vision-LLM istek kotası dolu.");
            }
        }

        var sw = Stopwatch.StartNew();
        string configuredModel = string.IsNullOrWhiteSpace(ModelName) ? DefaultModelName : ModelName.Trim();
        string activeModel = configuredModel;
        lock (_visionLock)
        {
            if (!string.IsNullOrEmpty(_cachedVisionFallbackModel) &&
                string.Equals(_cachedVisionFallbackForModel, configuredModel, StringComparison.OrdinalIgnoreCase))
            {
                activeModel = _cachedVisionFallbackModel;
            }
        }

        try
        {
            var requestBody = new
            {
                system_instruction = new
                {
                    parts = new[]
                    {
                        new { text = "You are a professional video game subtitle localizer. Translate any visible dialogue, mission objective, or in-game subtitle text from this image into natural, spoken Turkish (using informal 'sen' address). Keep speaker labels and character names intact. Return ONLY the translated Turkish text without explanation or markdown fences. If no meaningful text is present or only HUD stats/numbers are visible, reply with an empty string." }
                    }
                },
                contents = new[]
                {
                    new
                    {
                        parts = new object[]
                        {
                            new
                            {
                                inline_data = new
                                {
                                    mime_type = "image/jpeg",
                                    data = base64Image.Trim()
                                }
                            },
                            new
                            {
                                text = "Translate the visible subtitle/mission dialogue in this image to Turkish."
                            }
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
            HttpClient client = _injectedHttpClient ?? _visionHttpClient;

            async Task<HttpResponseMessage> SendVisionAsync(string modelId)
            {
                string url = $"https://generativelanguage.googleapis.com/v1beta/models/{modelId}:generateContent";
                using var req = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json")
                };
                req.Headers.Add("x-goog-api-key", ApiKey.Trim());
                return await client.SendAsync(req, ct);
            }

            var triedModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { activeModel };
            HttpResponseMessage response = await SendVisionAsync(activeModel);
            try
            {
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    foreach (string candidate in VisionFallbackModels)
                    {
                        if (!triedModels.Add(candidate))
                            continue;

                        Log.Warn("VISION", $"[TRACE][VISION] Model '{activeModel}' returned 404, falling back to '{candidate}'");
                        response.Dispose();
                        activeModel = candidate;
                        response = await SendVisionAsync(activeModel);
                        if (response.StatusCode != HttpStatusCode.NotFound)
                            break;
                    }
                }

                // If all static fallback candidates returned 404, query available models once and pick first untried flash model
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    var available = await FetchAvailableModelsAsync(ApiKey, ct);
                    string? dynamicCandidate = available
                        .Select(m => m.ModelId)
                        .FirstOrDefault(id =>
                            !string.IsNullOrWhiteSpace(id) &&
                            id.Contains("flash", StringComparison.OrdinalIgnoreCase) &&
                            !triedModels.Contains(id));

                    if (!string.IsNullOrWhiteSpace(dynamicCandidate))
                    {
                        triedModels.Add(dynamicCandidate);
                        Log.Warn("VISION", $"[TRACE][VISION] Static fallbacks returned 404, trying discovered model '{dynamicCandidate}'");
                        response.Dispose();
                        activeModel = dynamicCandidate;
                        response = await SendVisionAsync(activeModel);
                    }
                }

                response.EnsureSuccessStatusCode();

                // Cache working fallback model so subsequent Vision calls skip repeating 404s
                if (!string.Equals(activeModel, configuredModel, StringComparison.OrdinalIgnoreCase))
                {
                    lock (_visionLock)
                    {
                        _cachedVisionFallbackModel = activeModel;
                        _cachedVisionFallbackForModel = configuredModel;
                    }
                }

                string json = await response.Content.ReadAsStringAsync(ct);
                sw.Stop();

                string translated = ParseGeminiResponse(json);
                if (string.IsNullOrWhiteSpace(translated))
                {
                    return TranslationResult.Failed(string.Empty, Name, $"Görüntüden çeviri metni çıkarılamadı (model={activeModel}).", sw.ElapsedMilliseconds);
                }

                lock (_visionLock)
                {
                    _settings.VisionUsageCount++;
                }

                return new TranslationResult(string.Empty, translated, Name, sw.ElapsedMilliseconds, false, true);
            }
            finally
            {
                response.Dispose();
            }
        }
        catch (Exception ex)
        {
            sw.Stop();
            string safeMessage = SanitizeApiKey(ex.Message, ApiKey);
            return TranslationResult.Failed(string.Empty, Name, $"Gemini Vision API hatası (model={activeModel}): {safeMessage}", sw.ElapsedMilliseconds);
        }
    }
}
