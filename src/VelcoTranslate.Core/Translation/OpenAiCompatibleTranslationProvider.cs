using System.Diagnostics;
using System.Text;
using System.Text.Json;
using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Text;

namespace VelcoTranslate.Core.Translation;

public enum LocalLlmPreset
{
    Custom = 0,
    Ollama = 1,
    LmStudio = 2
}

public class OpenAiCompatibleTranslationProvider : IContextAwareTranslationProvider
{
    private static readonly HttpClient _httpClient = new() { Timeout = TimeSpan.FromSeconds(5) };
    private static readonly HttpClient _batchHttpClient = new() { Timeout = TimeSpan.FromSeconds(60) };
    private readonly HttpClient? _injectedHttpClient;

    public string Name => "OpenAI / OmniRoute AI";
    public string BaseUrl { get; set; } = "http://127.0.0.1:20128/v1";
    public string Model { get; set; } = "gemini-3.8-flash";
    public string ApiKey { get; set; } = "none";

    public OpenAiCompatibleTranslationProvider(HttpClient? httpClient = null)
    {
        _injectedHttpClient = httpClient;
    }

    public static string GetPresetBaseUrl(LocalLlmPreset preset) => preset switch
    {
        LocalLlmPreset.Ollama => "http://127.0.0.1:11434/v1",
        LocalLlmPreset.LmStudio => "http://127.0.0.1:1234/v1",
        _ => "http://127.0.0.1:20128/v1"
    };

    public void ApplyPreset(LocalLlmPreset preset)
    {
        BaseUrl = GetPresetBaseUrl(preset);
        if (preset == LocalLlmPreset.Ollama && string.IsNullOrWhiteSpace(Model))
        {
            Model = "translategemma:4b";
        }
    }

    public async Task<IReadOnlyList<string>> FetchAvailableModelsAsync(CancellationToken ct = default)
    {
        try
        {
            string url = $"{BaseUrl.TrimEnd('/')}/models";
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (!string.IsNullOrEmpty(ApiKey) && ApiKey != "none")
            {
                request.Headers.Add("Authorization", $"Bearer {ApiKey}");
            }

            HttpClient activeClient = _injectedHttpClient ?? _httpClient;
            using var response = await activeClient.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                return Array.Empty<string>();

            string json = await response.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                return Array.Empty<string>();

            var models = new List<string>();
            foreach (var item in data.EnumerateArray())
            {
                if (item.TryGetProperty("id", out var idProp))
                {
                    string? id = idProp.GetString();
                    if (!string.IsNullOrWhiteSpace(id) && !models.Contains(id, StringComparer.OrdinalIgnoreCase))
                    {
                        models.Add(id.Trim());
                    }
                }
            }

            models.Sort(StringComparer.OrdinalIgnoreCase);
            return models;
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    public async Task<(bool Success, long LatencyMs, string Message)> TestConnectionAsync(CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            string url = $"{BaseUrl.TrimEnd('/')}/models";
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (!string.IsNullOrEmpty(ApiKey) && ApiKey != "none")
            {
                request.Headers.Add("Authorization", $"Bearer {ApiKey}");
            }

            HttpClient activeClient = _injectedHttpClient ?? _httpClient;
            using var response = await activeClient.SendAsync(request, ct);
            sw.Stop();

            if (!response.IsSuccessStatusCode)
            {
                return (false, sw.ElapsedMilliseconds, $"HTTP {(int)response.StatusCode}");
            }

            string json = await response.Content.ReadAsStringAsync(ct);
            int modelCount = 0;
            using (var doc = JsonDocument.Parse(json))
            {
                if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                {
                    modelCount = data.GetArrayLength();
                }
            }

            return (true, sw.ElapsedMilliseconds, $"Bağlantı başarılı ({modelCount} model, {sw.ElapsedMilliseconds} ms)");
        }
        catch (Exception ex)
        {
            sw.Stop();
            return (false, sw.ElapsedMilliseconds, ex.Message);
        }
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

        if (string.IsNullOrWhiteSpace(Model))
        {
            return TranslationResult.Failed(text, Name, "Yerel LLM modeli seçilmedi. Lütfen listeden kurulu bir model seçin.");
        }

        var sw = Stopwatch.StartNew();

        try
        {
            string url = $"{BaseUrl.TrimEnd('/')}/chat/completions";
            bool hasContext = context is { Count: > 0 };
            bool isBatchPayload = text.Length > 250 || text.Contains("[0] ", StringComparison.Ordinal);
            int maxTokens = isBatchPayload ? 2048 : 150;

            string systemPrompt = isBatchPayload
                ? $"You are a professional game localization translator. Translate every numbered line ([0], [1], ...) into natural Turkish ({targetLanguage}). Preserve every [n] prefix, line break, and token placeholder ([[VT_n]], {{0}}, %s, \\N[n]) exactly. Output ONLY the translated numbered lines without explanations or notes."
                : hasContext
                    ? $"You are a professional game subtitle translator. Translate English game dialogue into natural Turkish ({targetLanguage}). Use the recent dialogue context strictly to keep pronouns, speaker tone, and formality ('sen'/'siz') consistent. Output ONLY the translated current line without explanations, quotes, or notes."
                    : $"You are a professional game subtitle translator. Translate English game dialogue into natural Turkish ({targetLanguage}). Output ONLY the translated text without explanations, quotes, or notes.";

            string userPrompt = !isBatchPayload && hasContext
                ? BuildContextPrompt(text.Trim(), context!)
                : text.Trim();

            var payload = new
            {
                model = Model,
                messages = new[]
                {
                    new { role = "system", content = systemPrompt },
                    new { role = "user", content = userPrompt }
                },
                temperature = 0.2,
                max_tokens = maxTokens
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

            HttpClient activeClient = _injectedHttpClient ?? (isBatchPayload ? _batchHttpClient : _httpClient);
            using var response = await activeClient.SendAsync(request, ct);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                sw.Stop();
                return TranslationResult.Failed(
                    text,
                    Name,
                    $"Seçili model ('{Model}') yerel sunucuda bulunamadı. 'Modelleri Tara' ile kurulu bir model seçin.",
                    sw.ElapsedMilliseconds);
            }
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

    internal static string BuildContextPrompt(string currentLine, IReadOnlyList<DialogueContextEntry> context)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Recent dialogue context (reference only, do NOT translate):");
        for (int i = 0; i < context.Count; i++)
        {
            sb.Append("- ").Append(context[i].SourceText).Append(" => ").AppendLine(context[i].TranslatedText);
        }
        sb.AppendLine();
        sb.AppendLine("Current subtitle to translate:");
        sb.Append(currentLine);
        return sb.ToString();
    }
}
