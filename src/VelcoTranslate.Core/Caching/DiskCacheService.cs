using System.Text.Json;

namespace VelcoTranslate.Core.Caching;

public class DiskCacheService : IDisposable
{
    private static readonly TimeSpan DefaultDebounceInterval = TimeSpan.FromSeconds(3);
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    private readonly string _cacheFilePath;
    private readonly Dictionary<string, string> _diskCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();
    private readonly object _writeLock = new();
    private readonly Timer _debounceTimer;
    private readonly TimeSpan _debounceInterval;
    private bool _isDirty;
    private bool _disposed;

    public DiskCacheService(string? customPath = null, TimeSpan? debounceInterval = null)
    {
        _debounceInterval = debounceInterval ?? DefaultDebounceInterval;

        if (!string.IsNullOrWhiteSpace(customPath))
        {
            _cacheFilePath = customPath;
        }
        else
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string dir = Path.Combine(appData, "VelcoTranslate");
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            _cacheFilePath = Path.Combine(dir, "translations_cache.json");
        }

        _debounceTimer = new Timer(OnDebounceTimerElapsed, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        LoadFromDisk();
    }

    private void LoadFromDisk()
    {
        lock (_lock)
        {
            if (File.Exists(_cacheFilePath))
            {
                try
                {
                    string json = File.ReadAllText(_cacheFilePath);
                    var data = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
                    if (data != null)
                    {
                        foreach (var kvp in data)
                        {
                            _diskCache[kvp.Key] = kvp.Value;
                        }
                    }
                }
                catch
                {
                    // Ignore corrupted cache file
                }
            }
        }
    }

    public bool TryGet(string originalText, out string? translatedText)
    {
        lock (_lock)
        {
            return _diskCache.TryGetValue(originalText.Trim(), out translatedText);
        }
    }

    public void Set(string originalText, string translatedText)
    {
        lock (_lock)
        {
            _diskCache[originalText.Trim()] = translatedText.Trim();
            _isDirty = true;
        }
    }

    public IReadOnlyDictionary<string, string> ExportAll()
    {
        lock (_lock)
        {
            return new Dictionary<string, string>(_diskCache, StringComparer.OrdinalIgnoreCase);
        }
    }

    public int ImportRange(IReadOnlyDictionary<string, string> entries, bool overwriteExisting = false)
    {
        if (entries == null || entries.Count == 0)
            return 0;

        int imported = 0;
        lock (_lock)
        {
            foreach (var kvp in entries)
            {
                if (string.IsNullOrWhiteSpace(kvp.Key) || string.IsNullOrWhiteSpace(kvp.Value))
                    continue;

                string key = kvp.Key.Trim();
                string val = kvp.Value.Trim();

                if (overwriteExisting || !_diskCache.ContainsKey(key))
                {
                    _diskCache[key] = val;
                    _isDirty = true;
                    imported++;
                }
            }
        }

        if (imported > 0)
        {
            FlushNow();
        }

        return imported;
    }

    /// <summary>
    /// Schedules an asynchronous debounced flush to disk (coalesced over a 3-second window by default).
    /// </summary>
    public void Flush()
    {
        lock (_lock)
        {
            if (_disposed || !_isDirty) return;
            _debounceTimer.Change(_debounceInterval, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>
    /// Cancels any pending debounce timer and synchronously writes pending cache changes to disk atomically.
    /// </summary>
    public void FlushNow()
    {
        lock (_lock)
        {
            if (!_disposed)
            {
                _debounceTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            }
        }

        WriteToDiskCore();
    }

    private void OnDebounceTimerElapsed(object? state)
    {
        WriteToDiskCore();
    }

    private void WriteToDiskCore()
    {
        lock (_writeLock)
        {
            Dictionary<string, string>? snapshot;
            lock (_lock)
            {
                if (!_isDirty) return;
                snapshot = new Dictionary<string, string>(_diskCache, StringComparer.OrdinalIgnoreCase);
                _isDirty = false;
            }

            string tempPath = _cacheFilePath + ".tmp";
            try
            {
                string? dir = Path.GetDirectoryName(_cacheFilePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string json = JsonSerializer.Serialize(snapshot, SerializerOptions);
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, _cacheFilePath, overwrite: true);
            }
            catch
            {
                // Non-critical persistence failure; re-mark dirty for a future retry
                lock (_lock)
                {
                    _isDirty = true;
                }

                try
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
                catch
                {
                    // Ignore temp cleanup failure
                }
            }
        }
    }

    /// <summary>
    /// Clears all cached entries in memory and removes the cache file on disk.
    /// </summary>
    public void Clear()
    {
        lock (_writeLock)
        {
            lock (_lock)
            {
                _diskCache.Clear();
                _isDirty = false;
                if (!_disposed)
                {
                    _debounceTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                }
            }

            try
            {
                if (File.Exists(_cacheFilePath))
                {
                    File.Delete(_cacheFilePath);
                }

                string tempPath = _cacheFilePath + ".tmp";
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Non-critical; memory already cleared
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _debounceTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        WriteToDiskCore();
        _debounceTimer.Dispose();
    }
}
