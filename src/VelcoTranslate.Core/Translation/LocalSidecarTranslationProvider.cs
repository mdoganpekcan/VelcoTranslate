using System.Diagnostics;
using System.Text;
using System.Text.Json;
using VelcoTranslate.Core.Models;

namespace VelcoTranslate.Core.Translation;

/// <summary>
/// v1.5 Local HTTP Sidecar Provider (for CTranslate2, MarianMT, or NLLB localhost servers).
/// Keeps C# lightweight without embedding heavy ONNX/PyTorch models or native tokenizers.
/// </summary>
public class LocalSidecarTranslationProvider : ITranslationProvider
{
    private static readonly HttpClient _httpClient = new() { Timeout = TimeSpan.FromSeconds(3) };

    public string Name => "Local Sidecar (CTranslate2 / MarianMT)";
    public string EndpointUrl { get; set; } = "http://127.0.0.1:5000/translate";

    public async Task<TranslationResult> TranslateAsync(string text, string sourceLanguage, string targetLanguage, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return TranslationResult.Failed(text, Name, "Empty text");
        }

        var sw = Stopwatch.StartNew();

        try
        {
            var payload = new
            {
                text = text.Trim(),
                src = sourceLanguage,
                tgt = targetLanguage
            };

            string jsonPayload = JsonSerializer.Serialize(payload);
            using var request = new HttpRequestMessage(HttpMethod.Post, EndpointUrl)
            {
                Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json")
            };

            using var response = await _httpClient.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();

            string json = await response.Content.ReadAsStringAsync(ct);
            sw.Stop();

            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("translation", out var transElem))
            {
                string translated = transElem.GetString()?.Trim() ?? string.Empty;
                return new TranslationResult(text, translated, Name, sw.ElapsedMilliseconds, false, true);
            }

            return TranslationResult.Failed(text, Name, "Missing 'translation' key in sidecar response", sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return TranslationResult.Failed(text, Name, $"Sidecar offline: {ex.Message}", sw.ElapsedMilliseconds);
        }
    }
}
