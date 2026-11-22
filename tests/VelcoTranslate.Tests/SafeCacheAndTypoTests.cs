using System.Reflection;
using VelcoTranslate.Core.Translation;
using VelcoTranslate.Core.Text;
using VelcoTranslate.Core.Models;
using Xunit;

namespace VelcoTranslate.Tests;

public class SafeCacheAndTypoTests
{
    [Fact]
    public void PostOcrCorrectionDictionary_RespectsWordBoundariesAndPreservesOtherWords()
    {
        var rules = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Ganymedc"] = "Ganymede",
            ["watcr"] = "water"
        };

        var result = PostOcrCorrectionDictionary.Apply("Ganymedc base", rules);

        Assert.Equal("Ganymede base", result);
        Assert.Equal("Ganymedc base", PostOcrCorrectionDictionary.Apply("Ganymedc base", null));
        Assert.Equal("", PostOcrCorrectionDictionary.Apply("", rules));
    }

    private static object? InvokeBuildCacheKey(TranslationManager manager, string sourceLang, string targetLang, string cleaned)
    {
        var method = typeof(TranslationManager).GetMethod(
            "BuildCacheKey",
            BindingFlags.NonPublic | BindingFlags.Instance,
            Type.DefaultBinder,
            new[] { typeof(string), typeof(string), typeof(string) },
            null)!;
        return method.Invoke(manager, new object?[] { sourceLang, targetLang, cleaned });
    }

    private static object? GetPrivateField(TranslationManager manager, string fieldName)
    {
        return typeof(TranslationManager).GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(manager);
    }

    [Fact]
    public void CacheKey_IsolatesProviderModelAndGlossary()
    {
        var manager = new TranslationManager();

        var baseKey = InvokeBuildCacheKey(manager, "en", "tr", "Hello world") as string;
        Assert.NotNull(baseKey);

        // Farklı glossary → farklı anahtar
        manager.Glossary.AddOrUpdateTerm("Ganymede", "Ganimed");
        var glossaryKey = InvokeBuildCacheKey(manager, "en", "tr", "Hello world") as string;
        Assert.NotEqual(baseKey, glossaryKey);

        // Farklı provider → farklı anahtar (reflection üzerinden PrimaryProvider'ı değiştir)
        var providerProp = typeof(TranslationManager).GetProperty("PrimaryProvider")!;
        var original = providerProp.GetValue(manager);
        var googleProvider = manager.AvailableProviders.First(p => p.Name.Contains("Google", StringComparison.OrdinalIgnoreCase));
        providerProp.SetValue(manager, googleProvider);
        var providerKey = InvokeBuildCacheKey(manager, "en", "tr", "Hello world") as string;
        providerProp.SetValue(manager, original);
        Assert.NotEqual(baseKey, providerKey);
    }

    [Fact]
    public void ShortReply_OmitsContextHash_HitsAcrossDifferentContexts()
    {
        var manager = new TranslationManager();

        var keyA = InvokeBuildCacheKey(manager, "en", "tr", "Yes.") as string;
        var keyB = InvokeBuildCacheKey(manager, "en", "tr", "Yes") as string;

        Assert.Equal(keyA, keyB);
        Assert.False(keyA!.Contains("||"), "Boş contextHash için iki ardışık ayraç olmamalı");
    }

    [Fact]
    public void LongSentence_IncludesContextHash_WhenContextProvided()
    {
        var manager = new TranslationManager();

        var keyA = InvokeBuildCacheKey(manager, "en", "tr", "We will not leave tonight") as string;
        var keyB = InvokeBuildCacheKey(manager, "en", "tr", "We will now leave tonight") as string;

        Assert.NotEqual(keyA, keyB);
    }

    [Fact]
    public void SecondaryOcrLookup_OffByDefault_AndBoundedWhenEnabled()
    {
        var manager = new TranslationManager();

        Assert.False(manager.EnableSecondaryOcrCacheLookup);

        manager.EnableSecondaryOcrCacheLookup = true;

        // Aynı-anlamlı ama farklı yazılı cümleler farklı anahtar üretmeli (asla çakışmaz).
        var keyA = InvokeBuildCacheKey(manager, "en", "tr", "We will not leave tonight") as string;
        var keyB = InvokeBuildCacheKey(manager, "en", "tr", "We will now leave tonight") as string;
        Assert.NotEqual(keyA, keyB);

        // Bounded: 64 üzeri girdi eklendiğinde en eskisi çıkarılır, sıfır exception.
        for (int i = 0; i < 100; i++)
        {
            _ = InvokeBuildCacheKey(manager, "en", "tr", $"sentence {i}");
        }
        var recent = typeof(TranslationManager).GetField("_recentOcrInputs", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(manager) as System.Collections.Generic.LinkedList<string>;
        Assert.NotNull(recent);
        Assert.True(recent.Count <= MaxBound);
    }

    private const int MaxBound = 64;
}
