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
    private static readonly int[] RetryDelaysMs = [500, 1500, 3500];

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

                // Always allow at least 1 item per batch even if that single item exceeds MaxBatchCharacters.
                if (batch.Count > 0 && batchChars + lineChars > MaxBatchCharacters)
                {
                    pendingItem = item;
                    break;
                }

                batch.Add(item);
                batchChars += lineChars;
            }

            string?[] rawTranslations = await TranslateBatchAsync(batch, provider, options, ct).ConfigureAwait(false);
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
            totalUnique,
            totalUnique,
            cachedHits,
            fallbackCount,
            "Completed",
            $"Completed {totalUnique} unique strings ({cachedHits} cached, {newlyTranslated} translated, {fallbackCount} fallback)."));

        return new BatchTranslationSummary(
            translationsByKey,
            entries.Count,
            cachedHits,
            newlyTranslated,
            fallbackCount);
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

    private async Task<string?[]> TranslateBatchAsync(
        IReadOnlyList<PreparedItem> batch,
        ITranslationProvider provider,
        PatchOptions options,
        CancellationToken ct)
    {
        var results = new string?[batch.Count];

        if (batch.Count == 1)
        {
            var singleResult = await TranslateWithRetryAsync(provider, batch[0].ProtectedText, options, ct)
                .ConfigureAwait(false);
            if (singleResult.IsSuccess)
            {
                results[0] = singleResult.TranslatedText;
            }

            return results;
        }

        string payload = BuildBatchPayload(batch);
        var batchResult = await TranslateWithRetryAsync(provider, payload, options, ct).ConfigureAwait(false);

        if (batchResult.IsSuccess && TryParseBatchResponse(batchResult.TranslatedText, batch.Count, out var parsed))
        {
            for (int i = 0; i < batch.Count; i++)
            {
                results[i] = parsed[i];
            }

            return results;
        }

        if (!batchResult.IsSuccess && IsRateLimitOrQuotaError(batchResult.ErrorMessage))
        {
            return results;
        }

        // Fall back to per-item translation when indexed markers are missing/corrupted
        // or when a batch request fails for non-rate-limit reasons (e.g. payload too large / HTTP 400).
        return await TranslateIndividuallyAsync(batch, provider, options, ct).ConfigureAwait(false);
    }

    private async Task<string?[]> TranslateIndividuallyAsync(
        IReadOnlyList<PreparedItem> batch,
        ITranslationProvider provider,
        PatchOptions options,
        CancellationToken ct)
    {
        var results = new string?[batch.Count];

        for (int i = 0; i < batch.Count; i++)
        {
            ct.ThrowIfCancellationRequested();

            var itemResult = await TranslateWithRetryAsync(provider, batch[i].ProtectedText, options, ct)
                .ConfigureAwait(false);
            if (itemResult.IsSuccess)
            {
                results[i] = itemResult.TranslatedText;
            }
        }

        return results;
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

    private async Task<TranslationResult> TranslateWithRetryAsync(
        ITranslationProvider provider,
        string text,
        PatchOptions options,
        CancellationToken ct)
    {
        TranslationResult lastResult = TranslationResult.Failed(text, provider.Name, "Translation failed.");

        for (int attempt = 0; attempt <= RetryDelaysMs.Length; attempt++)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                var result = await provider.TranslateAsync(text, options.SourceLanguage, options.TargetLanguage, ct)
                    .ConfigureAwait(false);
                if (result.IsSuccess)
                {
                    return result;
                }

                lastResult = result;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastResult = TranslationResult.Failed(text, provider.Name, ex.Message);
            }

            if (attempt < RetryDelaysMs.Length)
            {
                await _delayAsync(TimeSpan.FromMilliseconds(RetryDelaysMs[attempt]), ct).ConfigureAwait(false);
            }
        }

        return lastResult;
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
