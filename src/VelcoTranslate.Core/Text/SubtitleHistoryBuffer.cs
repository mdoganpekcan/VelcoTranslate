using System;
using System.Collections.Generic;

namespace VelcoTranslate.Core.Text;

public sealed record SubtitleHistoryEntry(
    DateTimeOffset Timestamp,
    string SourceText,
    string TranslatedText,
    string ProviderName,
    long LatencyMs,
    bool IsFromCache);

/// <summary>
/// Thread-safe bounded ring buffer storing recent subtitle translations for the in-game History Drawer (F11).
/// </summary>
public sealed class SubtitleHistoryBuffer
{
    private readonly int _capacity;
    private readonly object _lock = new();
    private readonly List<SubtitleHistoryEntry> _entries = new();

    public event Action? Changed;

    public SubtitleHistoryBuffer(int capacity = 50)
    {
        if (capacity < 1)
            throw new ArgumentOutOfRangeException(nameof(capacity), "Capacity must be at least 1.");

        _capacity = capacity;
    }

    public int Capacity => _capacity;

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _entries.Count;
            }
        }
    }

    public void Add(
        string sourceText,
        string translatedText,
        string providerName = "",
        long latencyMs = 0,
        bool isFromCache = false,
        DateTimeOffset? timestamp = null)
    {
        if (string.IsNullOrWhiteSpace(translatedText))
            return;

        string trimmedSource = (sourceText ?? string.Empty).Trim();
        string trimmedTarget = translatedText.Trim();
        DateTimeOffset ts = timestamp ?? DateTimeOffset.Now;

        lock (_lock)
        {
            if (_entries.Count > 0)
            {
                var last = _entries[^1];
                if (string.Equals(last.SourceText, trimmedSource, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(last.TranslatedText, trimmedTarget, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            _entries.Add(new SubtitleHistoryEntry(ts, trimmedSource, trimmedTarget, providerName, latencyMs, isFromCache));
            while (_entries.Count > _capacity)
            {
                _entries.RemoveAt(0);
            }
        }

        Changed?.Invoke();
    }

    public IReadOnlyList<SubtitleHistoryEntry> GetSnapshot(bool newestFirst = true)
    {
        lock (_lock)
        {
            if (_entries.Count == 0)
                return Array.Empty<SubtitleHistoryEntry>();

            var result = new SubtitleHistoryEntry[_entries.Count];
            if (newestFirst)
            {
                for (int i = 0; i < _entries.Count; i++)
                {
                    result[i] = _entries[_entries.Count - 1 - i];
                }
            }
            else
            {
                _entries.CopyTo(result);
            }

            return result;
        }
    }

    public IReadOnlyList<SubtitleHistoryEntry> Search(string? query, bool newestFirst = true)
    {
        if (string.IsNullOrWhiteSpace(query))
            return GetSnapshot(newestFirst);

        string needle = query.Trim();
        lock (_lock)
        {
            var matches = new List<SubtitleHistoryEntry>();
            if (newestFirst)
            {
                for (int i = _entries.Count - 1; i >= 0; i--)
                {
                    var item = _entries[i];
                    if (Matches(item, needle))
                        matches.Add(item);
                }
            }
            else
            {
                for (int i = 0; i < _entries.Count; i++)
                {
                    var item = _entries[i];
                    if (Matches(item, needle))
                        matches.Add(item);
                }
            }

            return matches;
        }
    }

    public void Clear()
    {
        bool hadItems;
        lock (_lock)
        {
            hadItems = _entries.Count > 0;
            _entries.Clear();
        }

        if (hadItems)
        {
            Changed?.Invoke();
        }
    }

    private static bool Matches(SubtitleHistoryEntry item, string needle) =>
        item.SourceText.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
        item.TranslatedText.Contains(needle, StringComparison.OrdinalIgnoreCase);
}
