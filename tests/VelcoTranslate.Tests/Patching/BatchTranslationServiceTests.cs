using System.IO;
using System.Net.Http;
using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Patching;
using VelcoTranslate.Core.Patching.Models;
using VelcoTranslate.Core.Text;
using VelcoTranslate.Core.Translation;

namespace VelcoTranslate.Tests.Patching;

public class BatchTranslationServiceTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"vt_batch_{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (File.Exists(_dbPath)) File.Delete(_dbPath);
        if (File.Exists(_dbPath + "-wal")) File.Delete(_dbPath + "-wal");
        if (File.Exists(_dbPath + "-shm")) File.Delete(_dbPath + "-shm");
    }

    private sealed class FakeProvider : ITranslationProvider
    {
        public string Name { get; set; } = "FakeProvider";
        public int CallCount { get; private set; }
        public List<string> ReceivedInputs { get; } = new();

        public Func<string, TranslationResult> Handler { get; set; } =
            s => new TranslationResult(s, "TR:" + s, "FakeProvider", 1, false, true);

        public Task<TranslationResult> TranslateAsync(string text, string sourceLanguage, string targetLanguage, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            CallCount++;
            ReceivedInputs.Add(text);
            return Task.FromResult(Handler(text));
        }
    }

    [Fact]
    public async Task TranslateEntries_ResumesFromCacheAfterCancellation()
    {
        var entries = Enumerable.Range(0, 6)
            .Select(i => new PatchEntry($"k{i}", $"Line {i}", "sub.txt"))
            .ToList();

        var cts = new CancellationTokenSource();
        var provider = new FakeProvider();
        provider.Handler = text =>
        {
            if (provider.CallCount >= 2) cts.Cancel();
            return new TranslationResult(text, text.Replace("Line", "Satir"), "FakeProvider", 1, false, true);
        };

        var service = new BatchTranslationService((_, _) => Task.CompletedTask);
        using var cache = new SqlitePatchCache(_dbPath);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.TranslateEntriesAsync(entries, provider, cache, null, new PatchOptions(BatchSize: 2), null, cts.Token));

        int cachedAfterCancel = cache.GetCachedCount("tr");
        Assert.True(cachedAfterCancel >= 2);

        // Resume with fresh provider
        var provider2 = new FakeProvider
        {
            Handler = text => new TranslationResult(text, text.Replace("Line", "Satir"), "FakeProvider", 1, false, true)
        };
        var summary = await service.TranslateEntriesAsync(entries, provider2, cache, null, new PatchOptions(BatchSize: 2));

        Assert.Equal(6, summary.TranslationsByKey.Count);
        Assert.Equal(cachedAfterCancel, summary.CachedHits);
        Assert.True(provider2.CallCount < 3, $"Expected fewer than 3 provider calls on resume, got {provider2.CallCount}.");
        for (int i = 0; i < 6; i++)
        {
            Assert.Equal($"Satir {i}", summary.TranslationsByKey[$"k{i}"]);
        }
    }

    [Fact]
    public async Task TranslateEntries_FallsBackToOriginal_WhenPlaceholderCorrupted()
    {
        var entries = new[] { new PatchEntry("k1", "Ammo: %d", "ui.txt") };
        var provider = new FakeProvider
        {
            Handler = text => new TranslationResult(text, "Mermi: BOZUK", "FakeProvider", 1, false, true) // drops <v0/>
        };

        using var cache = new SqlitePatchCache(_dbPath);
        var summary = await new BatchTranslationService()
            .TranslateEntriesAsync(entries, provider, cache, null, new PatchOptions(BatchSize: 1));

        Assert.Equal(1, summary.FallbackCount);
        Assert.Equal("Ammo: %d", summary.TranslationsByKey["k1"]);
        Assert.Equal(0, cache.GetCachedCount("tr"));
    }

    [Fact]
    public async Task TranslateEntries_DeduplicatesIdenticalSourceTexts()
    {
        var entries = new[]
        {
            new PatchEntry("k1", "Press Start", "ui.txt"),
            new PatchEntry("k2", "Press Start", "menu.txt"),
            new PatchEntry("k3", "Quit Game", "menu.txt")
        };

        var provider = new FakeProvider
        {
            Handler = text => new TranslationResult(
                text,
                text.Replace("Press Start", "Baslat").Replace("Quit Game", "Cikis"),
                "FakeProvider",
                1,
                false,
                true)
        };

        using var cache = new SqlitePatchCache(_dbPath);
        var summary = await new BatchTranslationService((_, _) => Task.CompletedTask)
            .TranslateEntriesAsync(entries, provider, cache, null, new PatchOptions(BatchSize: 10));

        Assert.Equal(1, provider.CallCount);
        Assert.Equal(3, summary.TotalEntries);
        Assert.Equal(2, summary.NewlyTranslated);
        Assert.Equal("Baslat", summary.TranslationsByKey["k1"]);
        Assert.Equal("Baslat", summary.TranslationsByKey["k2"]);
        Assert.Equal("Cikis", summary.TranslationsByKey["k3"]);
    }

    [Fact]
    public async Task TranslateEntries_FallsBackToIndividualTranslation_WhenBatchMarkersMissing()
    {
        var entries = new[]
        {
            new PatchEntry("k1", "Hello", "sub.txt"),
            new PatchEntry("k2", "World", "sub.txt")
        };

        var provider = new FakeProvider();
        provider.Handler = text =>
        {
            if (text.Contains("[0]", StringComparison.Ordinal))
            {
                // Corrupt batch format by omitting [0] and [1] markers
                return new TranslationResult(text, "Merhaba Dunya", "FakeProvider", 1, false, true);
            }

            string translated = text switch
            {
                "Hello" => "Merhaba",
                "World" => "Dunya",
                _ => text
            };
            return new TranslationResult(text, translated, "FakeProvider", 1, false, true);
        };

        using var cache = new SqlitePatchCache(_dbPath);
        var summary = await new BatchTranslationService((_, _) => Task.CompletedTask)
            .TranslateEntriesAsync(entries, provider, cache, null, new PatchOptions(BatchSize: 2));

        Assert.Equal(3, provider.CallCount);
        Assert.Equal(0, summary.FallbackCount);
        Assert.Equal("Merhaba", summary.TranslationsByKey["k1"]);
        Assert.Equal("Dunya", summary.TranslationsByKey["k2"]);
    }

    [Fact]
    public async Task TranslateEntries_RetriesTransientFailureWithExponentialBackoff()
    {
        var entries = new[] { new PatchEntry("k1", "Save Game", "ui.txt") };
        var recordedDelays = new List<TimeSpan>();

        var provider = new FakeProvider();
        provider.Handler = text =>
        {
            if (provider.CallCount == 1)
            {
                return TranslationResult.Failed(text, "FakeProvider", "HTTP 429 Too Many Requests");
            }

            if (provider.CallCount == 2)
            {
                throw new HttpRequestException("Transient network error");
            }

            if (provider.CallCount == 3)
            {
                return TranslationResult.Failed(text, "FakeProvider", "HTTP 503 Service Unavailable");
            }

            return new TranslationResult(text, "Oyunu Kaydet", "FakeProvider", 1, false, true);
        };

        var service = new BatchTranslationService((delay, _) =>
        {
            recordedDelays.Add(delay);
            return Task.CompletedTask;
        });

        using var cache = new SqlitePatchCache(_dbPath);
        var summary = await service.TranslateEntriesAsync(entries, provider, cache, null, new PatchOptions(BatchSize: 1));

        Assert.Equal(4, provider.CallCount);
        Assert.Equal(
            new[] { TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(1500), TimeSpan.FromMilliseconds(3500) },
            recordedDelays);
        Assert.Equal(0, summary.FallbackCount);
        Assert.Equal("Oyunu Kaydet", summary.TranslationsByKey["k1"]);
    }

    [Fact]
    public async Task TranslateEntries_ProtectsGlossaryAndAppliesPostEditAndAsciiFallback()
    {
        var entries = new[] { new PatchEntry("k1", "Wait in Skyrim, %s!", "sub.txt") };
        var glossary = new GameGlossary();
        glossary.AddOrUpdateTerm("Skyrim", "Skyrim");

        var provider = new FakeProvider
        {
            Handler = text =>
            {
                // Verify placeholder and glossary token were both protected
                Assert.Contains("<v0/>", text);
                Assert.Contains("[[VT_0]]", text);
                return new TranslationResult(text, "Bekleyin [[VT_0]] şehrinde, <v0/>!", "FakeProvider", 1, false, true);
            }
        };

        using var cache = new SqlitePatchCache(_dbPath);
        var options = new PatchOptions(
            ApplyTurkishPostEdit: true,
            ApplyAsciiFallback: true,
            BatchSize: 1);

        var summary = await new BatchTranslationService((_, _) => Task.CompletedTask)
            .TranslateEntriesAsync(entries, provider, cache, glossary, options);

        Assert.Equal(0, summary.FallbackCount);
        Assert.Equal("Bekle Skyrim sehrinde, %s!", summary.TranslationsByKey["k1"]);
    }

    [Fact]
    public async Task TranslateEntries_UnwrapsGlossaryBeforePlaceholdersInLifoOrder()
    {
        // Masking runs PlaceholderTokenizer first (%s -> <v0/>), then GameGlossary second (v0 -> [[VT_0]]).
        // Unwrapping must run in LIFO order (glossary first, placeholder second) so <v0/> is restored before Unmask.
        var entries = new[] { new PatchEntry("k1", "Hero %s", "sub.txt") };
        var glossary = new GameGlossary();
        glossary.AddOrUpdateTerm("v0", "v0");

        var provider = new FakeProvider
        {
            Handler = text =>
            {
                Assert.Contains("<[[VT_0]]/>", text);
                return new TranslationResult(text, text.Replace("Hero", "Kahraman"), "FakeProvider", 1, false, true);
            }
        };

        using var cache = new SqlitePatchCache(_dbPath);
        var summary = await new BatchTranslationService((_, _) => Task.CompletedTask)
            .TranslateEntriesAsync(entries, provider, cache, glossary, new PatchOptions(BatchSize: 1));

        Assert.Equal(0, summary.FallbackCount);
        Assert.Equal("Kahraman %s", summary.TranslationsByKey["k1"]);
    }

    [Fact]
    public async Task TranslateEntries_SplitsLongEntriesByCharacterBudget()
    {
        string longA = "A:" + new string('a', 1500);
        string longB = "B:" + new string('b', 1500);
        string longC = "C:" + new string('c', 1500);
        string oversized = "D:" + new string('d', 4000);

        var entries = new[]
        {
            new PatchEntry("k1", longA, "lore.txt"),
            new PatchEntry("k2", longB, "lore.txt"),
            new PatchEntry("k3", longC, "lore.txt"),
            new PatchEntry("k4", oversized, "lore.txt")
        };

        var provider = new FakeProvider
        {
            Handler = text => new TranslationResult(text, text, "FakeProvider", 1, false, true)
        };

        using var cache = new SqlitePatchCache(_dbPath);
        var summary = await new BatchTranslationService((_, _) => Task.CompletedTask)
            .TranslateEntriesAsync(entries, provider, cache, null, new PatchOptions(ApplyTurkishPostEdit: false, BatchSize: 10));

        // 1500+1500 fits in batch 1 (~3015 chars <= 3500), 1500 goes to batch 2, 4000 oversized goes alone in batch 3.
        Assert.Equal(3, provider.CallCount);
        Assert.True(provider.ReceivedInputs[0].Length <= 3500);
        Assert.Equal(4, summary.NewlyTranslated);
        Assert.Equal(0, summary.FallbackCount);
        Assert.Equal(longA, summary.TranslationsByKey["k1"]);
        Assert.Equal(longB, summary.TranslationsByKey["k2"]);
        Assert.Equal(longC, summary.TranslationsByKey["k3"]);
        Assert.Equal(oversized, summary.TranslationsByKey["k4"]);
    }

    [Fact]
    public async Task TranslateEntries_FallsBackToIndividualTranslationImmediately_WhenBatchRequestFailsWithPayloadError()
    {
        var entries = new[]
        {
            new PatchEntry("k1", "Open Door", "sub.txt"),
            new PatchEntry("k2", "Close Door", "sub.txt")
        };
        var recordedDelays = new List<TimeSpan>();

        var provider = new FakeProvider
        {
            Handler = text =>
            {
                if (text.Contains("[0]", StringComparison.Ordinal))
                {
                    return TranslationResult.Failed(text, "FakeProvider", "HTTP 400 Payload too long");
                }

                string translated = text switch
                {
                    "Open Door" => "Kapiyi Ac",
                    "Close Door" => "Kapiyi Kapat",
                    _ => text
                };
                return new TranslationResult(text, translated, "FakeProvider", 1, false, true);
            }
        };

        using var cache = new SqlitePatchCache(_dbPath);
        var summary = await new BatchTranslationService((delay, _) =>
            {
                recordedDelays.Add(delay);
                return Task.CompletedTask;
            })
            .TranslateEntriesAsync(entries, provider, cache, null, new PatchOptions(BatchSize: 2));

        // 1 batch attempt (0 retry sleeps on HTTP 400) + 2 individual fallback calls = 3
        Assert.Equal(3, provider.CallCount);
        Assert.Empty(recordedDelays);
        Assert.Null(summary.FatalError);
        Assert.Equal(0, summary.FallbackCount);
        Assert.Equal(2, summary.NewlyTranslated);
        Assert.Equal("Kapiyi Ac", summary.TranslationsByKey["k1"]);
        Assert.Equal("Kapiyi Kapat", summary.TranslationsByKey["k2"]);
    }

    [Theory]
    [InlineData("Gemini API anahtarı eksik.")]
    [InlineData("HTTP 401 Unauthorized")]
    public async Task TranslateEntries_FailsFastWithZeroRetries_OnFatalAuthOrConfigError(string fatalMessage)
    {
        var entries = new[]
        {
            new PatchEntry("k1", "Line 1", "sub.txt"),
            new PatchEntry("k2", "Line 2", "sub.txt"),
            new PatchEntry("k3", "Line 3", "sub.txt"),
            new PatchEntry("k4", "Line 4", "sub.txt")
        };
        var recordedDelays = new List<TimeSpan>();

        var provider = new FakeProvider
        {
            Handler = text => TranslationResult.Failed(text, "FakeProvider", fatalMessage)
        };

        using var cache = new SqlitePatchCache(_dbPath);
        var summary = await new BatchTranslationService((delay, _) =>
            {
                recordedDelays.Add(delay);
                return Task.CompletedTask;
            })
            .TranslateEntriesAsync(entries, provider, cache, null, new PatchOptions(BatchSize: 2));

        // Must stop on the very first batch attempt with 0 retries, 0 per-item fallback, and 0 remaining batches.
        Assert.Equal(1, provider.CallCount);
        Assert.Empty(recordedDelays);
        Assert.Equal(fatalMessage, summary.FatalError);
        Assert.Equal(0, summary.NewlyTranslated);
        Assert.Equal(4, summary.FallbackCount);
    }

    [Fact]
    public async Task TranslateEntries_DoesNotSleepOnDeterministicDictionaryMiss()
    {
        var entries = new[]
        {
            new PatchEntry("k1", "Quest Complete", "ui.txt"),
            new PatchEntry("k2", "Unknown Exotic Line", "ui.txt")
        };
        var recordedDelays = new List<TimeSpan>();

        var provider = new FakeProvider
        {
            Name = "Yerel Çevrimdışı Sözlük (0.1 ms Offline)",
            Handler = text => text == "Quest Complete"
                ? new TranslationResult(text, "Görev Tamamlandı", "Yerel Çevrimdışı Sözlük (0.1 ms Offline)", 1, false, true)
                : TranslationResult.Failed(text, "Yerel Çevrimdışı Sözlük (0.1 ms Offline)", "Sözlükte bulunamadı")
        };

        using var cache = new SqlitePatchCache(_dbPath);
        var summary = await new BatchTranslationService((delay, _) =>
            {
                recordedDelays.Add(delay);
                return Task.CompletedTask;
            })
            .TranslateEntriesAsync(entries, provider, cache, null, new PatchOptions(ApplyTurkishPostEdit: false, BatchSize: 2));

        Assert.Equal(2, provider.CallCount);
        Assert.Empty(recordedDelays);
        Assert.Null(summary.FatalError);
        Assert.Equal(1, summary.NewlyTranslated);
        Assert.Equal(1, summary.FallbackCount);
        Assert.Equal("Görev Tamamlandı", summary.TranslationsByKey["k1"]);
        Assert.Equal("Unknown Exotic Line", summary.TranslationsByKey["k2"]);
    }

    [Fact]
    public async Task TranslateEntries_CapsBatchCharacterBudgetTo800ForGetProviders()
    {
        string lineA = "A:" + new string('a', 450);
        string lineB = "B:" + new string('b', 450);

        var entries = new[]
        {
            new PatchEntry("k1", lineA, "lore.txt"),
            new PatchEntry("k2", lineB, "lore.txt")
        };

        var provider = new FakeProvider
        {
            Name = "Google Translate Web (Ücretsiz)",
            Handler = text => new TranslationResult(text, text, "Google Translate Web (Ücretsiz)", 1, false, true)
        };

        using var cache = new SqlitePatchCache(_dbPath);
        var summary = await new BatchTranslationService((_, _) => Task.CompletedTask)
            .TranslateEntriesAsync(entries, provider, cache, null, new PatchOptions(ApplyTurkishPostEdit: false, BatchSize: 10));

        // 450 + 450 > 800, so Google Web must split into 2 separate requests.
        Assert.Equal(2, provider.CallCount);
        Assert.All(provider.ReceivedInputs, input => Assert.True(input.Length <= 800));
        Assert.Equal(2, summary.NewlyTranslated);
    }

    [Fact]
    public async Task TranslateEntries_DoesNotFanOutIndividualCalls_WhenBatchHitsRateLimit()
    {
        var entries = new[]
        {
            new PatchEntry("k1", "Open Door", "sub.txt"),
            new PatchEntry("k2", "Close Door", "sub.txt")
        };

        var provider = new FakeProvider
        {
            Handler = text => TranslationResult.Failed(text, "FakeProvider", "HTTP 429 Too Many Requests")
        };

        using var cache = new SqlitePatchCache(_dbPath);
        var summary = await new BatchTranslationService((_, _) => Task.CompletedTask)
            .TranslateEntriesAsync(entries, provider, cache, null, new PatchOptions(BatchSize: 2));

        // Only 4 batch attempts (1 initial + 3 retries); must NOT fan out to per-item calls on 429
        Assert.Equal(4, provider.CallCount);
        Assert.Equal(2, summary.FallbackCount);
        Assert.Equal("Open Door", summary.TranslationsByKey["k1"]);
        Assert.Equal("Close Door", summary.TranslationsByKey["k2"]);
    }

    [Fact]
    public async Task TranslateEntries_ReportsProgressPhases()
    {
        var entries = new[] { new PatchEntry("k1", "Start", "ui.txt") };
        var phases = new List<string>();
        var progress = new SyncProgress<PatchProgress>(p => phases.Add(p.CurrentPhase));

        var provider = new FakeProvider
        {
            Handler = text => new TranslationResult(text, "Basla", "FakeProvider", 1, false, true)
        };

        using var cache = new SqlitePatchCache(_dbPath);
        await new BatchTranslationService((_, _) => Task.CompletedTask)
            .TranslateEntriesAsync(entries, provider, cache, null, new PatchOptions(BatchSize: 1), progress);

        Assert.Contains("Cache", phases);
        Assert.Contains("Translating", phases);
        Assert.Contains("Completed", phases);
    }

    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
