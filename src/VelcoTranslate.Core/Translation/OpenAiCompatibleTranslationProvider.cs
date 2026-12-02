using System.Diagnostics;
using System.Text;
using System.Text.Json;
using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Text;

namespace VelcoTranslate.Core.Translation;

public class OpenAiCompatibleTranslationProvider : IContextAwareTranslationProvider
{
    private static readonly HttpClient _httpClient = new() { Timeout = TimeSpan.FromSeconds(5) };
    private readonly HttpClient? _injectedHttpClient;

    public string Name => "OpenAI / OmniRoute AI";
    public string BaseUrl { get; set; } = "http://127.0.0.1:20128/v1";
    public string Model { get; set; } = "gemini-3.8-flash";
    public string ApiKey { get; set; } = "none";

    public OpenAiCompatibleTranslationProvider(HttpClient? httpClient = null)
    {
        _injectedHttpClient = httpClient;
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

        var sw = Stopwatch.StartNew();

        try
        {
            string url = $"{BaseUrl.TrimEnd('/')}/chat/completions";
            bool hasContext = context is { Count: > 0 };

            string systemPrompt = hasContext
                ? $"You are a professional game subtitle translator. Translate English game dialogue into natural Turkish ({targetLanguage}). Use the recent dialogue context strictly to keep pronouns, speaker tone, and formality ('sen'/'siz') consistent. Output ONLY the translated current line without explanations, quotes, or notes."
                : $"You are a professional game subtitle translator. Translate English game dialogue into natural Turkish ({targetLanguage}). Output ONLY the translated text without explanations, quotes, or notes.";

            string userPrompt = hasContext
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

            HttpClient activeClient = _injectedHttpClient ?? _httpClient;
            using var response = await activeClient.SendAsync(request, ct);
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
