using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Patching.Models;
using VelcoTranslate.Core.Text;
using VelcoTranslate.Core.Translation;

namespace VelcoTranslate.Core.Patching;

public sealed partial class BatchTranslationService
{
    private const int MaxBatchCharacters = 3500;
    private const int MaxGetProviderBatchCharacters = 800;
    private static readonly int[] RetryDelaysMs = [500, 1500, 3500];

    private enum FailureKind
    {
        None,
        Fatal,
        DeterministicMiss,
        NonBatchablePayload,
        Transient,
        NonTransient
    }

    private readonly PlaceholderTokenizer _tokenizer = new();
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;

    public BatchTranslationService(Func<TimeSpan, CancellationToken, Task>? delayAsync = null)
    {
        _delayAsync = delayAsync ?? Task.Delay;
    }

    [GeneratedRegex(@"(?:^|\r?\n)[ \t]*\[(\d+)\][ \t]*", RegexOptions.CultureInvariant)]
    private static partial Regex BatchMarkerRegex();

    private sealed record PreparedItem(
        string SourceText,
        MaskedText Masked,
        string ProtectedText,
        List<string> GlossaryReplacements);

    public async Task<BatchTranslationSummary> TranslateEntriesAsync(
        IReadOnlyList<PatchEntry> entries,
        ITranslationProvider provider,
        SqlitePatchCache cache,
        GameGlossary? glossary,
        PatchOptions options,
        IProgress<PatchProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(options);

        int batchSize = Math.Max(1, options.BatchSize);
        int maxBatchChars = IsGetBasedProvider(provider)
            ? MaxGetProviderBatchCharacters
            : MaxBatchCharacters;

        var seenSources = new HashSet<string>(StringComparer.Ordinal);
        var uniqueSources = new List<string>();
        var translatedBySource = new Dictionary<string, string>(StringComparer.Ordinal);
        var fallbackSources = new HashSet<string>(StringComparer.Ordinal);

        foreach (var entry in entries)
        {
            if (!seenSources.Add(entry.SourceText))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(entry.SourceText))
            {
                translatedBySource[entry.SourceText] = entry.SourceText;
            }
            else
            {
                uniqueSources.Add(entry.SourceText);
            }
        }

        var uncachedSources = new List<string>();
        int cachedHits = 0;

        foreach (var source in uniqueSources)
        {
            ct.ThrowIfCancellationRequested();

            if (cache.TryGet(source, options.TargetLanguage, out var cachedTranslation))
            {
                translatedBySource[source] = cachedTranslation;
                cachedHits++;
            }
            else
            {
                uncachedSources.Add(source);
            }
        }

        int totalUnique = uniqueSources.Count;
        int completedUnique = cachedHits;
        int newlyTranslated = 0;
        int fallbackCount = 0;

        progress?.Report(new PatchProgress(
            completedUnique,
            totalUnique,
            cachedHits,
            fallbackCount,
            "Cache",
            $"Resolved {cachedHits}/{totalUnique} cached strings."));

        PreparedItem? pendingItem = null;
        int nextIndex = 0;
        string? fatalError = null;

        while (pendingItem is not null || nextIndex < uncachedSources.Count)
        {
            ct.ThrowIfCancellationRequested();

            var batch = new List<PreparedItem>(batchSize);
            int batchChars = 0;

            while (batch.Count < batchSize)
            {
                PreparedItem item;
                if (pendingItem is not null)
                {
                    item = pendingItem;
                    pendingItem = null;
                }
                else if (nextIndex < uncachedSources.Count)
                {
                    item = PrepareItem(uncachedSources[nextIndex++], glossary);
                }
                else
                {
                    break;
                }

                // Exact formatted batch line length: optional '\n' + "[i] " + ProtectedText
                int prefixLength = batch.Count.ToString(CultureInfo.InvariantCulture).Length + 3;
                int lineChars = (batch.Count > 0 ? 1 : 0) + prefixLength + item.ProtectedText.Length;

                // Always allow at least 1 item per batch even if that single item exceeds maxBatchChars.
                if (batch.Count > 0 && batchChars + lineChars > maxBatchChars)
                {
                    pendingItem = item;
                    break;
                }

                batch.Add(item);
                batchChars += lineChars;
            }

            (string?[] rawTranslations, string? batchFatalError) = await TranslateBatchAsync(batch, provider, options, ct).ConfigureAwait(false);
            var cacheBatch = new List<(string SourceText, string TranslatedText)>(batch.Count);

            for (int i = 0; i < batch.Count; i++)
            {
                var item = batch[i];
                string? raw = rawTranslations[i];

                if (raw is null)
                {
                    translatedBySource[item.SourceText] = item.SourceText;
                    fallbackSources.Add(item.SourceText);
                    fallbackCount++;
                    continue;
                }

                // LIFO unwrap: restore glossary terms first (protected second), then unmask placeholders (masked first).
                string glossaryRestored = glossary is not null
                    ? glossary.RestoreTerms(raw, item.GlossaryReplacements)
                    : raw;

                var unmasked = _tokenizer.Unmask(glossaryRestored, item.Masked.Tokens);
                if (!unmasked.IsValid)
                {
                    translatedBySource[item.SourceText] = item.SourceText;
                    fallbackSources.Add(item.SourceText);
                    fallbackCount++;
                    continue;
                }

                string processed = options.ApplyTurkishPostEdit
                    ? TurkishPostEdit.Apply(item.SourceText, unmasked.Text)
                    : unmasked.Text;

                if (string.IsNullOrWhiteSpace(processed))
                {
                    translatedBySource[item.SourceText] = item.SourceText;
                    fallbackSources.Add(item.SourceText);
                    fallbackCount++;
                    continue;
                }

                translatedBySource[item.SourceText] = processed;
                cacheBatch.Add((item.SourceText, processed));
                newlyTranslated++;
            }

            if (cacheBatch.Count > 0)
            {
                cache.SetBatch(cacheBatch, options.TargetLanguage, provider.Name);
            }

            if (!string.IsNullOrWhiteSpace(batchFatalError))
            {
                fatalError = batchFatalError;

                if (pendingItem is not null)
                {
                    translatedBySource[pendingItem.SourceText] = pendingItem.SourceText;
                    fallbackSources.Add(pendingItem.SourceText);
                    fallbackCount++;
                    pendingItem = null;
                }

                while (nextIndex < uncachedSources.Count)
                {
                    string remaining = uncachedSources[nextIndex++];
                    translatedBySource[remaining] = remaining;
                    fallbackSources.Add(remaining);
                    fallbackCount++;
                }

                break;
            }

            completedUnique += batch.Count;
            progress?.Report(new PatchProgress(
                completedUnique,
                totalUnique,
                cachedHits,
                fallbackCount,
                "Translating",
                $"Translated {completedUnique}/{totalUnique} strings (fallbacks: {fallbackCount})."));
        }

        var translationsByKey = new Dictionary<string, string>(entries.Count, StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            string value = translatedBySource.TryGetValue(entry.SourceText, out var translated)
                ? translated
                : entry.SourceText;

            if (options.ApplyAsciiFallback && !fallbackSources.Contains(entry.SourceText))
            {
                value = TurkishAsciiFallback.Apply(value);
            }

            translationsByKey[entry.Key] = value;
        }

        progress?.Report(new PatchProgress(
            fatalError is null ? totalUnique : completedUnique,
            totalUnique,
            cachedHits,
            fallbackCount,
            fatalError is null ? "Completed" : "Error",
            fatalError ?? $"Completed {totalUnique} unique strings ({cachedHits} cached, {newlyTranslated} translated, {fallbackCount} fallback)."));

        return new BatchTranslationSummary(
            translationsByKey,
            entries.Count,
            cachedHits,
            newlyTranslated,
            fallbackCount,
            fatalError);
    }

    private PreparedItem PrepareItem(string source, GameGlossary? glossary)
    {
        var masked = _tokenizer.Mask(source);
        List<string> glossaryReplacements = [];
        string protectedText = glossary is not null
            ? glossary.ProtectTerms(masked.Text, out glossaryReplacements)
            : masked.Text;

        return new PreparedItem(source, masked, protectedText, glossaryReplacements);
    }

    private async Task<(string?[] Results, string? FatalError)> TranslateBatchAsync(
        IReadOnlyList<PreparedItem> batch,
        ITranslationProvider provider,
        PatchOptions options,
        CancellationToken ct)
    {
        var results = new string?[batch.Count];

        if (provider is IBatchTranslationProvider batchProvider)
        {
            return await TranslateNativeBatchAsync(batch, batchProvider, options, ct).ConfigureAwait(false);
        }

        if (batch.Count == 1)
        {
            (TranslationResult singleResult, FailureKind singleFailure) = await TranslateWithRetryAsync(provider, batch[0].ProtectedText, options, ct)
                .ConfigureAwait(false);
            if (singleResult.IsSuccess)
            {
                results[0] = singleResult.TranslatedText;
                return (results, null);
            }

            if (singleFailure == FailureKind.Fatal)
            {
                return (results, singleResult.ErrorMessage ?? "Provider authentication or configuration error.");
            }

            return (results, null);
        }

        if (IsLocalDictionaryProvider(provider))
        {
            return await TranslateIndividuallyAsync(batch, provider, options, ct).ConfigureAwait(false);
        }

        string payload = BuildBatchPayload(batch);
        (TranslationResult batchResult, FailureKind batchFailure) = await TranslateWithRetryAsync(provider, payload, options, ct).ConfigureAwait(false);

        if (!batchResult.IsSuccess)
        {
            VelcoTranslate.Core.Diagnostics.Log.Warn("PATCHER", $"[TRACE][BATCH] Batch failed provider='{provider.Name}' count={batch.Count} chars={payload.Length} kind={batchFailure} err='{batchResult.ErrorMessage}'");
        }
        else if (!TryParseBatchResponse(batchResult.TranslatedText, batch.Count, out var parsedCheck))
        {
            string preview = batchResult.TranslatedText.Length > 140 ? batchResult.TranslatedText[..140] + "..." : batchResult.TranslatedText;
            VelcoTranslate.Core.Diagnostics.Log.Warn("PATCHER", $"[TRACE][BATCH] Batch parse mismatch provider='{provider.Name}' expected={batch.Count} raw='{preview.Replace("\r", "\\r").Replace("\n", "\\n")}'");
        }

        if (batchResult.IsSuccess && TryParseBatchResponse(batchResult.TranslatedText, batch.Count, out var parsed))
        {
            for (int i = 0; i < batch.Count; i++)
            {
                results[i] = parsed[i];
            }

            return (results, null);
        }

        if (!batchResult.IsSuccess && batchFailure == FailureKind.Fatal)
        {
            return (results, batchResult.ErrorMessage ?? "Provider authentication or configuration error.");
        }

        if (!batchResult.IsSuccess && IsRateLimitOrQuotaError(batchResult.ErrorMessage))
        {
            return (results, null);
        }

        // Fall back to per-item translation when indexed markers are missing/corrupted
        // or when a batch request fails for non-rate-limit, non-fatal reasons (e.g. payload too large / HTTP 400).
        return await TranslateIndividuallyAsync(batch, provider, options, ct).ConfigureAwait(false);
    }

    private async Task<(string?[] Results, string? FatalError)> TranslateNativeBatchAsync(
        IReadOnlyList<PreparedItem> batch,
        IBatchTranslationProvider provider,
        PatchOptions options,
        CancellationToken ct)
    {
        var results = new string?[batch.Count];
        IReadOnlyList<string> payloadTexts = batch.Select(item => item.ProtectedText).ToList();
        string? lastError = null;
        FailureKind lastFailureKind = FailureKind.NonTransient;

        for (int attempt = 0; attempt <= RetryDelaysMs.Length; attempt++)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                IReadOnlyList<TranslationResult> batchResults = await provider
                    .TranslateBatchAsync(payloadTexts, options.SourceLanguage, options.TargetLanguage, ct)
                    .ConfigureAwait(false);

                if (batchResults.Count == batch.Count)
                {
                    bool anySuccess = false;
                    string? firstError = null;
                    for (int i = 0; i < batchResults.Count; i++)
                    {
                        TranslationResult res = batchResults[i];
                        if (res.IsSuccess && !string.IsNullOrWhiteSpace(res.TranslatedText))
                        {
                            results[i] = res.TranslatedText;
                            anySuccess = true;
                        }
                        else
                        {
                            firstError ??= res.ErrorMessage;
                        }
                    }

                    if (anySuccess)
                    {
                        return (results, null);
                    }

                    lastError = firstError ?? "Batch translation failed.";
                    lastFailureKind = ClassifyFailure(provider, lastError, exception: null);
                }
                else
                {
                    lastError = $"Batch response count mismatch ({batchResults.Count} != {batch.Count}).";
                    lastFailureKind = FailureKind.NonTransient;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
                lastFailureKind = ClassifyFailure(provider, ex.Message, ex);
            }

            if (lastFailureKind == FailureKind.Fatal)
            {
                return (results, lastError ?? "Provider authentication or configuration error.");
            }

            if (lastFailureKind != FailureKind.Transient || attempt == RetryDelaysMs.Length)
            {
                break;
            }

            await _delayAsync(TimeSpan.FromMilliseconds(RetryDelaysMs[attempt]), ct).ConfigureAwait(false);
        }

        if (lastError is not null && lastError.Contains("Sidecar offline", StringComparison.OrdinalIgnoreCase))
        {
            return (results, lastError);
        }

        return (results, null);
    }

    private async Task<(string?[] Results, string? FatalError)> TranslateIndividuallyAsync(
        IReadOnlyList<PreparedItem> batch,
        ITranslationProvider provider,
        PatchOptions options,
        CancellationToken ct)
    {
        var results = new string?[batch.Count];

        for (int i = 0; i < batch.Count; i++)
        {
            ct.ThrowIfCancellationRequested();

            (TranslationResult itemResult, FailureKind itemFailure) = await TranslateWithRetryAsync(provider, batch[i].ProtectedText, options, ct)
                .ConfigureAwait(false);
            if (itemResult.IsSuccess)
            {
                results[i] = itemResult.TranslatedText;
            }
            else if (itemFailure == FailureKind.Fatal)
            {
                return (results, itemResult.ErrorMessage ?? "Provider authentication or configuration error.");
            }
        }

        return (results, null);
    }

    private static bool IsGetBasedProvider(ITranslationProvider provider) =>
        (provider.Name.Contains("Google", StringComparison.OrdinalIgnoreCase)
            && !provider.Name.Contains("Gemini", StringComparison.OrdinalIgnoreCase))
        || provider.Name.Contains("MyMemory", StringComparison.OrdinalIgnoreCase);

    private static bool IsLocalDictionaryProvider(ITranslationProvider provider) =>
        provider.Name.Contains("Sözlük", StringComparison.OrdinalIgnoreCase);

    private static FailureKind ClassifyFailure(ITranslationProvider provider, string? errorMessage, Exception? exception)
    {
        if (IsFatalConfigOrAuthError(errorMessage))
        {
            return FailureKind.Fatal;
        }

        if (IsDeterministicItemMiss(provider, errorMessage))
        {
            return FailureKind.DeterministicMiss;
        }

        if (IsNonBatchablePayloadError(errorMessage))
        {
            return FailureKind.NonBatchablePayload;
        }

        if (IsTransientError(errorMessage, exception))
        {
            return FailureKind.Transient;
        }

        return FailureKind.NonTransient;
    }

    private static bool IsFatalConfigOrAuthError(string? errorMessage)
    {
        if (string.IsNullOrWhiteSpace(errorMessage))
        {
            return false;
        }

        return errorMessage.Contains("API anahtarı", StringComparison.OrdinalIgnoreCase)
            || errorMessage.Contains("api key", StringComparison.OrdinalIgnoreCase)
            || errorMessage.Contains("401", StringComparison.OrdinalIgnoreCase)
            || errorMessage.Contains("403", StringComparison.OrdinalIgnoreCase)
            || errorMessage.Contains("404", StringComparison.OrdinalIgnoreCase)
            || errorMessage.Contains("unauthorized", StringComparison.OrdinalIgnoreCase)
            || errorMessage.Contains("forbidden", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsDeterministicItemMiss(ITranslationProvider provider, string? errorMessage)
    {
        if (IsLocalDictionaryProvider(provider))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(errorMessage))
        {
            return false;
        }

        return errorMessage.Contains("sözlükte bulunamadı", StringComparison.OrdinalIgnoreCase)
            || errorMessage.Contains("not found", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsNonBatchablePayloadError(string? errorMessage)
    {
        if (string.IsNullOrWhiteSpace(errorMessage))
        {
            return false;
        }

        return errorMessage.Contains("400", StringComparison.OrdinalIgnoreCase)
            || errorMessage.Contains("413", StringComparison.OrdinalIgnoreCase)
            || errorMessage.Contains("414", StringComparison.OrdinalIgnoreCase)
            || errorMessage.Contains("too long", StringComparison.OrdinalIgnoreCase)
            || errorMessage.Contains("payload", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsTransientError(string? errorMessage, Exception? exception)
    {
        if (exception is HttpRequestException or TaskCanceledException)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(errorMessage))
        {
            return false;
        }

        return IsRateLimitOrQuotaError(errorMessage)
            || errorMessage.Contains("502", StringComparison.OrdinalIgnoreCase)
            || errorMessage.Contains("503", StringComparison.OrdinalIgnoreCase)
            || errorMessage.Contains("504", StringComparison.OrdinalIgnoreCase)
            || errorMessage.Contains("timeout", StringComparison.OrdinalIgnoreCase)
            || errorMessage.Contains("timed out", StringComparison.OrdinalIgnoreCase)
            || errorMessage.Contains("temporarily", StringComparison.OrdinalIgnoreCase)
            || errorMessage.Contains("unavailable", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsRateLimitOrQuotaError(string? errorMessage)
    {
        if (string.IsNullOrWhiteSpace(errorMessage))
        {
            return false;
        }

        return errorMessage.Contains("429", StringComparison.OrdinalIgnoreCase)
            || errorMessage.Contains("rate limit", StringComparison.OrdinalIgnoreCase)
            || errorMessage.Contains("rate-limit", StringComparison.OrdinalIgnoreCase)
            || errorMessage.Contains("too many requests", StringComparison.OrdinalIgnoreCase)
            || errorMessage.Contains("quota", StringComparison.OrdinalIgnoreCase);
    }

    private async Task<(TranslationResult Result, FailureKind FailureKind)> TranslateWithRetryAsync(
        ITranslationProvider provider,
        string text,
        PatchOptions options,
        CancellationToken ct)
    {
        TranslationResult lastResult = TranslationResult.Failed(text, provider.Name, "Translation failed.");
        FailureKind lastFailureKind = FailureKind.NonTransient;

        for (int attempt = 0; attempt <= RetryDelaysMs.Length; attempt++)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                var result = await provider.TranslateAsync(text, options.SourceLanguage, options.TargetLanguage, ct)
                    .ConfigureAwait(false);
                if (result.IsSuccess)
                {
                    return (result, FailureKind.None);
                }

                lastResult = result;
                lastFailureKind = ClassifyFailure(provider, result.ErrorMessage, null);
                if (lastFailureKind != FailureKind.Transient)
                {
                    return (lastResult, lastFailureKind);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastResult = TranslationResult.Failed(text, provider.Name, ex.Message);
                lastFailureKind = ClassifyFailure(provider, ex.Message, ex);
                if (lastFailureKind != FailureKind.Transient)
                {
                    return (lastResult, lastFailureKind);
                }
            }

            if (attempt < RetryDelaysMs.Length)
            {
                await _delayAsync(TimeSpan.FromMilliseconds(RetryDelaysMs[attempt]), ct).ConfigureAwait(false);
            }
        }

        return (lastResult, lastFailureKind);
    }

    private static string BuildBatchPayload(IReadOnlyList<PreparedItem> batch)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < batch.Count; i++)
        {
            if (i > 0)
            {
                sb.Append('\n');
            }

            sb.Append('[').Append(i).Append("] ").Append(batch[i].ProtectedText);
        }

        return sb.ToString();
    }

    private static bool TryParseBatchResponse(string response, int expectedCount, out string[] items)
    {
        items = new string[expectedCount];
        if (string.IsNullOrEmpty(response))
        {
            return false;
        }

        var matches = BatchMarkerRegex().Matches(response);
        if (matches.Count != expectedCount)
        {
            return false;
        }

        var seen = new bool[expectedCount];
        for (int k = 0; k < matches.Count; k++)
        {
            var match = matches[k];
            if (!int.TryParse(match.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int index)
                || index < 0
                || index >= expectedCount
                || seen[index])
            {
                return false;
            }

            seen[index] = true;
            int contentStart = match.Index + match.Length;
            int contentEnd = (k + 1 < matches.Count) ? matches[k + 1].Index : response.Length;
            items[index] = response[contentStart..contentEnd].TrimEnd('\r', '\n');
        }

        return true;
    }
}
