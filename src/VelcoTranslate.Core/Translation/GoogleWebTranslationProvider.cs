using System.Diagnostics;
using System.Text.Json;
using VelcoTranslate.Core.Models;

namespace VelcoTranslate.Core.Translation;

public class GoogleWebTranslationProvider : ITranslationProvider
{
    private static readonly HttpClient _httpClient = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectTimeout = TimeSpan.FromSeconds(3)
    })
    { Timeout = TimeSpan.FromSeconds(4.0) };

    public string Name => "Google Translate (Web)";

    public async Task<TranslationResult> TranslateAsync(string text, string sourceLanguage, string targetLanguage, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return TranslationResult.Failed(text, Name, "Empty text");
        }

        var sw = Stopwatch.StartNew();

        try
        {
            string url = $"https://translate.googleapis.com/translate_a/single?client=gtx&sl={sourceLanguage}&tl={targetLanguage}&dt=t&q={Uri.EscapeDataString(text.Trim())}";

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");

            using var response = await _httpClient.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();

            string json = await response.Content.ReadAsStringAsync(ct);
            sw.Stop();

            string translated = ParseGoogleResponse(json);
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

    public static string ParseGoogleResponse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0)
            {
                var sentencesArray = root[0];
                if (sentencesArray.ValueKind == JsonValueKind.Array)
                {
                    var sb = new System.Text.StringBuilder();
                    foreach (var sentence in sentencesArray.EnumerateArray())
                    {
                        if (sentence.ValueKind == JsonValueKind.Array && sentence.GetArrayLength() > 0)
                        {
                            string? part = sentence[0].GetString();
                            if (!string.IsNullOrEmpty(part))
                            {
                                sb.Append(part);
                            }
                        }
                    }
                    return sb.ToString().Trim();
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
