using System;
using System.Collections.Generic;

namespace VelcoTranslate.Core.Text;

public readonly record struct DialogueContextEntry(
    string SourceText,
    string TranslatedText,
    DateTimeOffset Timestamp);

/// <summary>
/// Thread-safe bounded ring buffer storing recent dialogue pairs within a TTL window
/// so context-aware translation providers can maintain pronoun, speaker tone, and formality consistency.
/// </summary>
public sealed class DialogueContextBuffer
{
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromSeconds(45);

    private readonly int _capacity;
    private readonly TimeSpan _ttl;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _lock = new();
    private readonly List<DialogueContextEntry> _entries = new();

    public DialogueContextBuffer(
        int capacity = 4,
        TimeSpan? ttl = null,
        Func<DateTimeOffset>? clock = null)
    {
        if (capacity < 1)
            throw new ArgumentOutOfRangeException(nameof(capacity), "Capacity must be at least 1.");

        _capacity = capacity;
        _ttl = ttl ?? DefaultTtl;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public int Capacity => _capacity;

    public TimeSpan Ttl => _ttl;

    public int Count
    {
        get
        {
            lock (_lock)
            {
                PruneExpiredLocked(_clock());
                return _entries.Count;
            }
        }
    }

    public void Record(string sourceText, string translatedText)
    {
        if (string.IsNullOrWhiteSpace(sourceText) || string.IsNullOrWhiteSpace(translatedText))
            return;

        string trimmedSource = sourceText.Trim();
        string trimmedTarget = translatedText.Trim();
        DateTimeOffset now = _clock();

        lock (_lock)
        {
            PruneExpiredLocked(now);

            // Avoid duplicate consecutive entries when the same subtitle is re-emitted
            if (_entries.Count > 0 &&
                string.Equals(_entries[^1].SourceText, trimmedSource, StringComparison.OrdinalIgnoreCase))
            {
                _entries[^1] = new DialogueContextEntry(trimmedSource, trimmedTarget, now);
                return;
            }

            _entries.Add(new DialogueContextEntry(trimmedSource, trimmedTarget, now));
            while (_entries.Count > _capacity)
            {
                _entries.RemoveAt(0);
            }
        }
    }

    public IReadOnlyList<DialogueContextEntry> GetRecentContext(DateTimeOffset? now = null)
    {
        DateTimeOffset effectiveNow = now ?? _clock();
        lock (_lock)
        {
            PruneExpiredLocked(effectiveNow);
            return _entries.Count == 0
                ? Array.Empty<DialogueContextEntry>()
                : _entries.ToArray();
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
        }
    }

    private void PruneExpiredLocked(DateTimeOffset now)
    {
        if (_entries.Count == 0 || _ttl <= TimeSpan.Zero)
            return;

        DateTimeOffset cutoff = now - _ttl;
        int removeCount = 0;
        while (removeCount < _entries.Count && _entries[removeCount].Timestamp < cutoff)
        {
            removeCount++;
        }

        if (removeCount > 0)
        {
            _entries.RemoveRange(0, removeCount);
        }
    }
}
