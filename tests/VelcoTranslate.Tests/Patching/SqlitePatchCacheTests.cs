using System.IO;
using Microsoft.Data.Sqlite;
using VelcoTranslate.Core.Patching;

namespace VelcoTranslate.Tests.Patching;

public class SqlitePatchCacheTests : IDisposable
{
    private readonly string _dbPath;
    private readonly List<string> _tempDirs = new();

    public SqlitePatchCacheTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"vt_cache_{Guid.NewGuid():N}.db");
    }

    public void Dispose()
    {
        DeleteIfExists(_dbPath);
        DeleteIfExists(_dbPath + "-wal");
        DeleteIfExists(_dbPath + "-shm");

        foreach (var dir in _tempDirs)
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SetBatchAndReopen_PersistsEntriesForResume()
    {
        using (var cache = new SqlitePatchCache(_dbPath))
        {
            cache.SetBatch(new[]
            {
                ("Start Game", "Oyunu Başlat"),
                ("Quit", "Çıkış")
            }, "tr", "Gemini");

            Assert.Equal(2, cache.GetCachedCount("tr"));
        }

        // Reopen DB to verify persistence across restarts
        using (var reopened = new SqlitePatchCache(_dbPath))
        {
            Assert.True(reopened.TryGet("Start Game", "tr", out var tr1));
            Assert.Equal("Oyunu Başlat", tr1);
            Assert.False(reopened.TryGet("Start Game", "de", out _));
        }
    }

    [Fact]
    public void Set_SingleEntry_PersistsAndUpdatesOnConflict()
    {
        using var cache = new SqlitePatchCache(_dbPath);

        cache.Set("Options", "Seçenekler", "tr", "Gemini");
        Assert.True(cache.TryGet("Options", "tr", out var initial));
        Assert.Equal("Seçenekler", initial);
        Assert.Equal(1, cache.GetCachedCount("tr"));

        // Overwrite existing entry for same (sourceText, targetLang)
        cache.Set("Options", "Ayarlar", "tr", "DeepL");
        Assert.True(cache.TryGet("Options", "tr", out var updated));
        Assert.Equal("Ayarlar", updated);
        Assert.Equal(1, cache.GetCachedCount("tr"));
    }

    [Fact]
    public void SetBatch_UpdatesExistingEntriesWithoutDuplicatingCount()
    {
        using var cache = new SqlitePatchCache(_dbPath);

        cache.SetBatch(new[]
        {
            ("Play", "Oyna"),
            ("Exit", "Çık")
        }, "tr", "Gemini");

        cache.SetBatch(new[]
        {
            ("Play", "Başla"),
            ("Settings", "Ayarlar")
        }, "tr", "OpenAI");

        Assert.Equal(3, cache.GetCachedCount("tr"));
        Assert.True(cache.TryGet("Play", "tr", out var play));
        Assert.Equal("Başla", play);
        Assert.True(cache.TryGet("Settings", "tr", out var settings));
        Assert.Equal("Ayarlar", settings);
    }

    [Fact]
    public void TryGet_WhenMissing_ReturnsFalseAndEmptyString()
    {
        using var cache = new SqlitePatchCache(_dbPath);

        Assert.False(cache.TryGet("NonExistent", "tr", out var translated));
        Assert.Equal(string.Empty, translated);
        Assert.Equal(0, cache.GetCachedCount("tr"));
    }

    [Fact]
    public void Constructor_CreatesMissingParentDirectory()
    {
        var nestedDir = Path.Combine(Path.GetTempPath(), $"vt_cache_dir_{Guid.NewGuid():N}");
        _tempDirs.Add(nestedDir);
        var nestedDbPath = Path.Combine(nestedDir, "sub", "cache.db");

        using (var cache = new SqlitePatchCache(nestedDbPath))
        {
            cache.Set("Hello", "Merhaba", "tr", "Gemini");
        }

        Assert.True(File.Exists(nestedDbPath));
    }

    [Fact]
    public void GetDefaultDatabasePath_HashesNormalizedGameDirectoryIntoAppData()
    {
        var expectedDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "VelcoTranslate",
            "PatchCache");

        var path1 = SqlitePatchCache.GetDefaultDatabasePath(@"C:\Games\MyRPG");
        var path2 = SqlitePatchCache.GetDefaultDatabasePath(@"c:\games\myrpg\");
        var path3 = SqlitePatchCache.GetDefaultDatabasePath(@"C:\Games\OtherRPG");

        Assert.Equal(expectedDir, Path.GetDirectoryName(path1));
        Assert.Equal(path1, path2);
        Assert.NotEqual(path1, path3);

        var fileName = Path.GetFileNameWithoutExtension(path1);
        Assert.Equal(16, fileName.Length);
        Assert.Equal(".db", Path.GetExtension(path1));
        Assert.Matches("^[0-9a-f]{16}$", fileName);
    }

    [Fact]
    public void Constructor_EnablesWalJournalMode()
    {
        using (var cache = new SqlitePatchCache(_dbPath))
        {
            cache.Set("Ping", "Pong", "tr", "Gemini");
        }

        var connStr = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        using var conn = new SqliteConnection(connStr);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode;";
        var mode = cmd.ExecuteScalar() as string;

        Assert.Equal("wal", mode, ignoreCase: true);
    }

    [Fact]
    public void SetBatch_WhenItemFailsMidBatch_RollsBackEntireTransaction()
    {
        using var cache = new SqlitePatchCache(_dbPath);

        Assert.Throws<ArgumentNullException>(() =>
            cache.SetBatch(new (string, string)[]
            {
                ("First", "Birinci"),
                (null!, "İkinci")
            }, "tr", "Gemini"));

        Assert.Equal(0, cache.GetCachedCount("tr"));
        Assert.False(cache.TryGet("First", "tr", out _));
    }

    [Fact]
    public void Dispose_IsIdempotent_AndSubsequentCallsThrowObjectDisposedException()
    {
        var cache = new SqlitePatchCache(_dbPath);
        cache.Dispose();
        cache.Dispose(); // Calling Dispose twice must be safe

        Assert.Throws<ObjectDisposedException>(() => cache.TryGet("Hello", "tr", out _));
        Assert.Throws<ObjectDisposedException>(() => cache.Set("Hello", "Merhaba", "tr", "Gemini"));
        Assert.Throws<ObjectDisposedException>(() => cache.SetBatch(new[] { ("Hello", "Merhaba") }, "tr", "Gemini"));
        Assert.Throws<ObjectDisposedException>(() => cache.GetCachedCount("tr"));
    }
}
