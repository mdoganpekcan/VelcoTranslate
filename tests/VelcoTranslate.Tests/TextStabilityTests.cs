using System;
using System.Collections.Generic;
using VelcoTranslate.Core.Text;
using Xunit;

namespace VelcoTranslate.Tests;

public sealed class TestTimeProvider : TimeProvider
{
    private DateTimeOffset _now;
    public TestTimeProvider(DateTimeOffset start) => _now = start;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan span) => _now = _now.Add(span);
}

public class TextStabilityTests
{
    [Fact]
    public void PixelQuiet45ms_EmitsWithoutSecondOcr()
    {
        var tp = new TestTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var debouncer = new TextStabilityDebouncer(tp);

        // Piksel değişimi var.
        debouncer.OnPixelChanged(tp.GetUtcNow());

        // İlk OCR sonucu: anchor başlatılır, emit yok.
        var r1 = debouncer.OnOcrResult("Hello world");
        Assert.Null(r1);

        // 45 ms piksel sessizliği geçmeden → emit yok.
        tp.Advance(TimeSpan.FromMilliseconds(40));
        Assert.Null(debouncer.TryEmitIfQuietOrMaxWait());

        // 45 ms dolunca → emit olur (ikinci OCR gerekmez).
        tp.Advance(TimeSpan.FromMilliseconds(10));
        var emitted = debouncer.TryEmitIfQuietOrMaxWait();
        Assert.Equal("Hello world", emitted);
    }

    [Fact]
    public void EmptyFrame_ResetsLastEmitted_AllowsRepeatYes()
    {
        var tp = new TestTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var debouncer = new TextStabilityDebouncer(tp);

        debouncer.OnPixelChanged(tp.GetUtcNow());
        var first = debouncer.OnOcrResult("Yes.");
        Assert.Null(first);

        tp.Advance(TimeSpan.FromMilliseconds(50));
        var emitted = debouncer.TryEmitIfQuietOrMaxWait();
        Assert.Equal("Yes.", emitted);

        // Boş kare sıfırlar (last emitted dahil).
        debouncer.OnEmptyFrame();

        // Aynı metin tekrar gelirse tekrar emit edilebilir.
        debouncer.OnPixelChanged(tp.GetUtcNow());
        var again = debouncer.OnOcrResult("Yes.");
        Assert.Null(again);

        tp.Advance(TimeSpan.FromMilliseconds(50));
        var againEmitted = debouncer.TryEmitIfQuietOrMaxWait();
        Assert.Equal("Yes.", againEmitted);
    }

    [Fact]
    public void AnimatedBackground_EmitsAt300msMaxCeiling()
    {
        var tp = new TestTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var debouncer = new TextStabilityDebouncer(tp);

        debouncer.OnPixelChanged(tp.GetUtcNow());
        var r1 = debouncer.OnOcrResult("Loading");
        Assert.Null(r1);

        // Piksel sürekli değişiyor (45 ms sessizliği olmaz), 300 ms mutlak tavan → emit.
        for (int i = 0; i < 15; i++)
        {
            tp.Advance(TimeSpan.FromMilliseconds(20));
            debouncer.OnPixelChanged(tp.GetUtcNow());
        }

        var emitted = debouncer.TryEmitIfQuietOrMaxWait();
        Assert.Equal("Loading", emitted);
    }

    [Fact]
    public void FadeInLowScore_WaitsForQuietInsteadOfEarlyEmit()
    {
        var tp = new TestTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var debouncer = new TextStabilityDebouncer(tp);

        debouncer.OnPixelChanged(tp.GetUtcNow());

        // "watcr" bilinmeyen kelime → okunabilirlik 0 → erken emit (fade-in) olmamalı,
        // karşılığı anchor ile birebir eşleşse bile.
        debouncer.OnOcrResult("watcr");
        var r = debouncer.OnOcrResult("watcr"); // count = 2, ama readability 0 < 0.75
        Assert.Null(r);

        // Henüz 45 ms piksel sessizliği olmamalı (pixel change'ı t=50 ms'a alıp 40 ms bekle).
        tp.Advance(TimeSpan.FromMilliseconds(50));
        debouncer.OnPixelChanged(tp.GetUtcNow()); // son piksel değişimi t=50 ms
        tp.Advance(TimeSpan.FromMilliseconds(40)); // t=90 ms, sessizlik 40 ms < 45 ms
        Assert.Null(debouncer.TryEmitIfQuietOrMaxWait());

        // 45 ms piksel sessizliği dolunca emit olur (fade-in geçildi).
        tp.Advance(TimeSpan.FromMilliseconds(10)); // t=100 ms, sessizlik 50 ms >= 45 ms
        var emitted = debouncer.TryEmitIfQuietOrMaxWait();
        Assert.Equal("watcr", emitted);
    }

    [Fact]
    public void ChangedLine_ResetsAnchorCleanly()
    {
        var tp = new TestTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var debouncer = new TextStabilityDebouncer(tp);

        debouncer.OnPixelChanged(tp.GetUtcNow());
        debouncer.OnOcrResult("First line here.");

        tp.Advance(TimeSpan.FromMilliseconds(50));
        debouncer.OnPixelChanged(tp.GetUtcNow());

        // Yeni/kısalmış satır geldi: eski anchor atılır.
        var r = debouncer.OnOcrResult("Second line.");
        Assert.Null(r);

        // Eski metin ile dedup yapılmamalı (farklı anchor).
        Assert.NotEqual("First line here.", r);
    }

    [Fact]
    public void OcrConfusionMatcher_WatcrMatchesWater_CatRejectsEat_NotRejectsNow_Level1RejectsLevelL()
    {
        // "watcr" ↔ "water": r→e tek karışıklık, "watcr" OOV (bilinmeyen) → true.
        Assert.True(OcrConfusionMatcher.IsSafeOcrMatch("water", "watcr", "en"));

        // "cat" ↔ "eat": ikisi de bilinen kelime → OOV kapısı engeller → false.
        Assert.False(OcrConfusionMatcher.IsSafeOcrMatch("cat", "eat", "en"));

        // "not" ↔ "now": ikisi de bilinen kelime → false.
        Assert.False(OcrConfusionMatcher.IsSafeOcrMatch("not", "now", "en"));

        // "clay" ↔ "day": cl→d (digraph), ikisi de bilinen → false.
        Assert.False(OcrConfusionMatcher.IsSafeOcrMatch("clay", "day", "en"));

        // "Level 1" ↔ "Level l": rakam dizisi farklı → false.
        Assert.False(OcrConfusionMatcher.IsSafeOcrMatch("Level 1", "Level l", "en"));

        // sourceLang "en" değilse yalnızca exact match.
        Assert.False(OcrConfusionMatcher.IsSafeOcrMatch("water", "watcr", "tr"));
        Assert.True(OcrConfusionMatcher.IsSafeOcrMatch("water", "water", "tr"));

        // Boş eşleşmeler.
        Assert.True(OcrConfusionMatcher.IsSafeOcrMatch("", "", "en"));
        Assert.False(OcrConfusionMatcher.IsSafeOcrMatch("water", "", "en"));
    }

    [Fact]
    public void CleanOcrText_RetroFontGibberish_WiresHeuristicNormalizers()
    {
        string raw = "tt-ie t--iell 14 or-i t-ier'e?!";
        string cleaned = TextStabilityDebouncer.CleanOcrText(raw);
        Assert.Equal("the hell is going on here?!", cleaned);
        Assert.Contains("the hell", cleaned);
        Assert.Contains("here", cleaned);
    }

    [Fact]
    public void CleanOcrText_DotlessI_TurkishOcr_NormalizedBeforeRegex()
    {
        string raw = "tt-ıe t--ıell 14 or-i t-ıer'e?!";
        string cleaned = TextStabilityDebouncer.CleanOcrText(raw);
        Assert.Equal("the hell is going on here?!", cleaned);
        Assert.Contains("the hell", cleaned);
        Assert.Contains("here", cleaned);
        Assert.DoesNotContain("ı", cleaned);
        Assert.DoesNotContain("İ", cleaned);
    }

    [Fact]
    public void CleanOcrText_ShadowgroundsMissionObjective_Normalized()
    {
        string raw = "ir-i tt-ıe YY at er— Tr- —at r-rier-it yCJI-J?";
        string cleaned = TextStabilityDebouncer.CleanOcrText(raw);
        Assert.Equal("in the Water Treatment you?", cleaned);
    }
}
