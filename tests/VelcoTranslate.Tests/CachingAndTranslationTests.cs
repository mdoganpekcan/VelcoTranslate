using VelcoTranslate.Core.Caching;
using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Translation;
using Xunit;

namespace VelcoTranslate.Tests;

public class CachingAndTranslationTests
{
    [Fact]
    public void LruMemoryCache_EvictsOldestWhenFull()
    {
        var cache = new LruMemoryCache<string, string>(capacity: 2);

        cache.Set("k1", "v1");
        cache.Set("k2", "v2");
        Assert.True(cache.TryGet("k1", out _));

        // Add 3rd item, k2 should be evicted because k1 was recently accessed
        cache.Set("k3", "v3");

        Assert.True(cache.TryGet("k1", out _));
        Assert.True(cache.TryGet("k3", out _));
        Assert.False(cache.TryGet("k2", out _));
    }

    [Fact]
    public async Task TranslationManager_ReturnsCachedItemInstantly()
    {
        var manager = new TranslationManager();

        // Prime the cache
        var r1 = await manager.TranslateAsync("Hello", "en", "tr");

        // Second lookup must come from cache with 0 ms latency
        var r2 = await manager.TranslateAsync("Hello", "en", "tr");

        Assert.True(r2.IsFromCache);
        Assert.Equal(0, r2.LatencyMs);
        Assert.Equal(r1.TranslatedText, r2.TranslatedText);
    }
}
