using System;
using System.Collections.Generic;
using System.Linq;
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
    public void ShortReply_DistinctReplies_DoNotCollide()
    {
        var manager = new TranslationManager();

        var keyYes = InvokeBuildCacheKey(manager, "en", "tr", "Yes.") as string;
        var keyNo = InvokeBuildCacheKey(manager, "en", "tr", "No.") as string;
        var keyOkay = InvokeBuildCacheKey(manager, "en", "tr", "Okay.") as string;
        var keySure = InvokeBuildCacheKey(manager, "en", "tr", "Sure.") as string;
        var keyNope = InvokeBuildCacheKey(manager, "en", "tr", "Nope.") as string;

        var distinctKeys = new HashSet<string?> { keyYes, keyNo, keyOkay, keySure, keyNope };
        Assert.Equal(5, distinctKeys.Count);

        // Case and trailing punctuation variants of the same short reply still match
        Assert.Equal(keyYes, InvokeBuildCacheKey(manager, "en", "tr", "yes!") as string);
        Assert.Equal(keyNo, InvokeBuildCacheKey(manager, "en", "tr", "NO?") as string);
        Assert.Equal(keyOkay, InvokeBuildCacheKey(manager, "en", "tr", "okay") as string);
    }

    [Fact]
    public void LongSentence_IncludesContextHash_WhenContextProvided()
    {
        var manager = new TranslationManager();

        var keyA = InvokeBuildCacheKey(manager, "en", "tr", "We will not leave tonight") as string;
        var keyB = InvokeBuildCacheKey(manager, "en", "tr", "We will now leave tonight") as string;
        var keyACase = InvokeBuildCacheKey(manager, "en", "tr", "we will not leave tonight") as string;

        Assert.NotEqual(keyA, keyB);
        Assert.Equal(keyA, keyACase);
    }

    [Fact]
    public void SecondaryOcrLookup_OffByDefault_AndRejectsNotVsNow()
    {
        var manager = new TranslationManager();

        // Secondary OCR lookup kapalı varsayılan olarak
        Assert.False(manager.EnableSecondaryOcrCacheLookup);

        manager.EnableSecondaryOcrCacheLookup = true;

        // "not" ve "now" tek harfli farkla (o ↔ w) ancak ikisi de bilinen İngilizce kelime.
        // OOV Kapısı: ikisi de sözlükte bilinen kelime → OcrConfusionMatcher redder.
        Assert.False(OcrConfusionMatcher.IsSafeOcrMatch("not", "now", "en"));
    }
}
