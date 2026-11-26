using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using VelcoTranslate.Core.Models;

namespace VelcoTranslate.Core.Translation;

public sealed record SidecarHealthStatus(
    bool IsHealthy,
    string Model,
    string Device,
    string ComputeType,
    string Message);

/// <summary>
/// Loopback-only HTTP sidecar provider for CTranslate2 / NLLB-200 offline translation.
/// Supports both single-line (/translate) and native array batching (/translate_batch).
/// </summary>
public class LocalSidecarTranslationProvider : IBatchTranslationProvider
{
    private static readonly HttpClient SharedHttpClient = new() { Timeout = TimeSpan.FromSeconds(45) };
    private readonly HttpClient _httpClient;

    public LocalSidecarTranslationProvider(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? SharedHttpClient;
    }

    public string Name => "Local Sidecar (CTranslate2 / NLLB-200)";
    public string EndpointUrl { get; set; } = "http://127.0.0.1:5000/translate";

    public static bool IsLoopbackEndpoint(string? url, out Uri? parsedUri)
    {
        parsedUri = null;
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!uri.IsLoopback)
        {
            return false;
        }

        parsedUri = uri;
        return true;
    }

    public async Task<SidecarHealthStatus> CheckHealthAsync(CancellationToken ct = default)
    {
        if (!IsLoopbackEndpoint(EndpointUrl, out Uri? endpointUri) || endpointUri is null)
        {
            return new SidecarHealthStatus(false, string.Empty, string.Empty, string.Empty, "Non-loopback sidecar URL rejected.");
        }

        Uri healthUri = BuildRouteUri(endpointUri, "/health");
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(3));

        try
        {
            using var response = await _httpClient.GetAsync(healthUri, timeoutCts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new SidecarHealthStatus(false, string.Empty, string.Empty, string.Empty, $"HTTP {(int)response.StatusCode}");
            }

            string json = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            string status = doc.RootElement.TryGetProperty("status", out var s) ? (s.GetString() ?? string.Empty) : string.Empty;
            string model = doc.RootElement.TryGetProperty("model", out var m) ? (m.GetString() ?? string.Empty) : string.Empty;
            string device = doc.RootElement.TryGetProperty("device", out var d) ? (d.GetString() ?? string.Empty) : string.Empty;
            string compute = doc.RootElement.TryGetProperty("compute_type", out var c) ? (c.GetString() ?? string.Empty) : string.Empty;

            bool healthy = string.Equals(status, "ok", StringComparison.OrdinalIgnoreCase);
            return new SidecarHealthStatus(healthy, model, device, compute, healthy ? "OK" : $"Status={status}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new SidecarHealthStatus(false, string.Empty, string.Empty, string.Empty, ex.Message);
        }
    }

    public async Task<TranslationResult> TranslateAsync(
        string text,
        string sourceLanguage,
        string targetLanguage,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return TranslationResult.Failed(text, Name, "Empty text");
        }

        if (!IsLoopbackEndpoint(EndpointUrl, out Uri? endpointUri) || endpointUri is null)
        {
            return TranslationResult.Failed(text, Name, "Sidecar endpoint must be a loopback (127.0.0.1/localhost) URL.");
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
            using var request = new HttpRequestMessage(HttpMethod.Post, endpointUri)
            {
                Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json")
            };

            using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
            string json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            sw.Stop();

            if (!response.IsSuccessStatusCode)
            {
                string detail = TryExtractServerError(json);
                string message = string.IsNullOrWhiteSpace(detail)
                    ? $"Sidecar error (HTTP {(int)response.StatusCode})"
                    : $"Sidecar error (HTTP {(int)response.StatusCode}): {detail}";
                return TranslationResult.Failed(text, Name, message, sw.ElapsedMilliseconds);
            }

            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("translation", out var transElem))
            {
                string translated = transElem.GetString()?.Trim() ?? string.Empty;
                return new TranslationResult(text, translated, Name, sw.ElapsedMilliseconds, false, true);
            }

            return TranslationResult.Failed(text, Name, "Missing 'translation' key in sidecar response", sw.ElapsedMilliseconds);
        }
        catch (HttpRequestException ex)
        {
            sw.Stop();
            string statusTag = ex.StatusCode is HttpStatusCode code ? $"HTTP {(int)code}: " : string.Empty;
            return TranslationResult.Failed(text, Name, $"Sidecar offline ({statusTag}{ex.Message})", sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return TranslationResult.Failed(text, Name, $"Sidecar offline: {ex.Message}", sw.ElapsedMilliseconds);
        }
    }

    public async Task<IReadOnlyList<TranslationResult>> TranslateBatchAsync(
        IReadOnlyList<string> texts,
        string sourceLanguage,
        string targetLanguage,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(texts);

        if (texts.Count == 0)
        {
            return Array.Empty<TranslationResult>();
        }

        if (!IsLoopbackEndpoint(EndpointUrl, out Uri? endpointUri) || endpointUri is null)
        {
            return texts.Select(t => TranslationResult.Failed(t, Name, "Sidecar endpoint must be a loopback (127.0.0.1/localhost) URL.")).ToList();
        }

        Uri batchUri = BuildRouteUri(endpointUri, "/translate_batch");
        var sw = Stopwatch.StartNew();

        try
        {
            var payload = new
            {
                texts,
                src = sourceLanguage,
                tgt = targetLanguage
            };

            string jsonPayload = JsonSerializer.Serialize(payload);
            using var request = new HttpRequestMessage(HttpMethod.Post, batchUri)
            {
                Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json")
            };

            using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
            string json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            sw.Stop();

            if (!response.IsSuccessStatusCode)
            {
                string detail = TryExtractServerError(json);
                string message = string.IsNullOrWhiteSpace(detail)
                    ? $"Sidecar error (HTTP {(int)response.StatusCode})"
                    : $"Sidecar error (HTTP {(int)response.StatusCode}): {detail}";
                return texts.Select(t => TranslationResult.Failed(t, Name, message, sw.ElapsedMilliseconds)).ToList();
            }

            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("translations", out var arrayElem) ||
                arrayElem.ValueKind != JsonValueKind.Array ||
                arrayElem.GetArrayLength() != texts.Count)
            {
                return texts.Select(t => TranslationResult.Failed(t, Name, "Invalid 'translations' array in sidecar batch response", sw.ElapsedMilliseconds)).ToList();
            }

            var results = new List<TranslationResult>(texts.Count);
            int idx = 0;
            foreach (JsonElement item in arrayElem.EnumerateArray())
            {
                string source = texts[idx++];
                string translated = item.GetString()?.Trim() ?? string.Empty;
                results.Add(string.IsNullOrEmpty(translated)
                    ? TranslationResult.Failed(source, Name, "Empty translation returned by sidecar", sw.ElapsedMilliseconds)
                    : new TranslationResult(source, translated, Name, sw.ElapsedMilliseconds, false, true));
            }

            return results;
        }
        catch (HttpRequestException ex)
        {
            sw.Stop();
            string statusTag = ex.StatusCode is HttpStatusCode code ? $"HTTP {(int)code}: " : string.Empty;
            string error = $"Sidecar offline ({statusTag}{ex.Message})";
            return texts.Select(t => TranslationResult.Failed(t, Name, error, sw.ElapsedMilliseconds)).ToList();
        }
        catch (Exception ex) when (ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            sw.Stop();
            return texts.Select(t => TranslationResult.Failed(t, Name, $"Sidecar batch timed out: {ex.Message}", sw.ElapsedMilliseconds)).ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            sw.Stop();
            string error = $"Sidecar offline: {ex.Message}";
            return texts.Select(t => TranslationResult.Failed(t, Name, error, sw.ElapsedMilliseconds)).ToList();
        }
    }

    private static Uri BuildRouteUri(Uri endpointUri, string routePath)
    {
        var builder = new UriBuilder(endpointUri)
        {
            Path = routePath,
            Query = string.Empty
        };
        return builder.Uri;
    }

    private static string TryExtractServerError(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return string.Empty;
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var errElem))
            {
                return errElem.GetString() ?? string.Empty;
            }
        }
        catch (JsonException)
        {
            // Non-JSON error body; fall back to trimmed raw text.
        }

        return body.Length > 200 ? body[..200] + "..." : body;
    }
}
