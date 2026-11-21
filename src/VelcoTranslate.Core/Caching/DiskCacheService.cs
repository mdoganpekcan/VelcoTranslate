using System.Text.Json;

namespace VelcoTranslate.Core.Caching;

public class DiskCacheService
{
    private readonly string _cacheFilePath;
    private readonly Dictionary<string, string> _diskCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();
    private bool _isDirty;

    public DiskCacheService(string? customPath = null)
    {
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

    public void Flush()
    {
        lock (_lock)
        {
            if (!_isDirty) return;

            try
            {
                string? dir = Path.GetDirectoryName(_cacheFilePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string json = JsonSerializer.Serialize(_diskCache, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(_cacheFilePath, json);
                _isDirty = false;
            }
            catch
            {
                // Non-critical persistence failure
            }
        }
    }

    /// <summary>
    /// Tüm önbelleği temizler: RAM'deki dictionary ve diskteki translations_cache.json dosyası.
    /// </summary>
    public void Clear()
    {
        lock (_lock)
        {
            _diskCache.Clear();
            _isDirty = true;
            try
            {
                if (File.Exists(_cacheFilePath))
                {
                    File.Delete(_cacheFilePath);
                }
            }
            catch
            {
                // Non-critical; memory already cleared
            }
        }
    }
}
