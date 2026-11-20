namespace VelcoTranslate.Core.Caching;

public class LruMemoryCache<TKey, TValue> where TKey : notnull
{
    private readonly int _capacity;
    private readonly Dictionary<TKey, LinkedListNode<CacheItem>> _cache;
    private readonly LinkedList<CacheItem> _lruList = new();
    private readonly object _lock = new();

    private class CacheItem
    {
        public TKey Key { get; }
        public TValue Value { get; set; }

        public CacheItem(TKey key, TValue value)
        {
            Key = key;
            Value = value;
        }
    }

    public int Count
    {
        get
        {
            lock (_lock) return _cache.Count;
        }
    }

    public LruMemoryCache(int capacity = 1000)
    {
        _capacity = Math.Max(2, capacity);
        _cache = new Dictionary<TKey, LinkedListNode<CacheItem>>(_capacity);
    }

    public bool TryGet(TKey key, out TValue? value)
    {
        lock (_lock)
        {
            if (_cache.TryGetValue(key, out var node))
            {
                _lruList.Remove(node);
                _lruList.AddFirst(node);
                value = node.Value.Value;
                return true;
            }

            value = default;
            return false;
        }
    }

    public void Set(TKey key, TValue value)
    {
        lock (_lock)
        {
            if (_cache.TryGetValue(key, out var existingNode))
            {
                existingNode.Value.Value = value;
                _lruList.Remove(existingNode);
                _lruList.AddFirst(existingNode);
                return;
            }

            if (_cache.Count >= _capacity)
            {
                var oldest = _lruList.Last;
                if (oldest != null)
                {
                    _cache.Remove(oldest.Value.Key);
                    _lruList.RemoveLast();
                }
            }

            var item = new CacheItem(key, value);
            var node = new LinkedListNode<CacheItem>(item);
            _lruList.AddFirst(node);
            _cache[key] = node;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _cache.Clear();
            _lruList.Clear();
        }
    }
}
