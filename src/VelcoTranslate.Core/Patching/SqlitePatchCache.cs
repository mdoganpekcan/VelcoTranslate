using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace VelcoTranslate.Core.Patching;

public sealed class SqlitePatchCache : IDisposable
{
    private const string UpsertSql = """
        INSERT INTO translations (source_hash, source_text, translated_text, target_lang, provider_id, created_utc)
        VALUES ($source_hash, $source_text, $translated_text, $target_lang, $provider_id, $created_utc)
        ON CONFLICT(source_hash, target_lang) DO UPDATE SET
            translated_text = excluded.translated_text,
            provider_id = excluded.provider_id,
            created_utc = excluded.created_utc;
        """;

    private readonly object _syncRoot = new();
    private readonly SqliteConnection _connection;
    private bool _disposed;

    public SqlitePatchCache(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        var fullPath = Path.GetFullPath(databasePath);
        var parentDir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        _connection = new SqliteConnection(connectionString);
        try
        {
            _connection.Open();
            InitializeSchema();
        }
        catch
        {
            _connection.Dispose();
            throw;
        }
    }

    public static string GetDefaultDatabasePath(string gameDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);

        var normalized = Path.GetFullPath(gameDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .ToLowerInvariant();

        var hash16 = ComputeSha256Hex(normalized)[..16];

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "VelcoTranslate",
            "PatchCache",
            $"{hash16}.db");
    }

    public bool TryGet(string sourceText, string targetLang, out string translatedText)
    {
        ArgumentNullException.ThrowIfNull(sourceText);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetLang);

        lock (_syncRoot)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT translated_text
                FROM translations
                WHERE source_hash = $source_hash AND target_lang = $target_lang
                LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("$source_hash", ComputeSha256Hex(sourceText));
            cmd.Parameters.AddWithValue("$target_lang", targetLang);

            var result = cmd.ExecuteScalar();
            if (result is string value)
            {
                translatedText = value;
                return true;
            }

            translatedText = string.Empty;
            return false;
        }
    }

    public void Set(string sourceText, string translatedText, string targetLang, string providerId)
    {
        ArgumentNullException.ThrowIfNull(sourceText);
        ArgumentNullException.ThrowIfNull(translatedText);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetLang);
        ArgumentNullException.ThrowIfNull(providerId);

        lock (_syncRoot)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            using var cmd = _connection.CreateCommand();
            cmd.CommandText = UpsertSql;
            cmd.Parameters.AddWithValue("$source_hash", ComputeSha256Hex(sourceText));
            cmd.Parameters.AddWithValue("$source_text", sourceText);
            cmd.Parameters.AddWithValue("$translated_text", translatedText);
            cmd.Parameters.AddWithValue("$target_lang", targetLang);
            cmd.Parameters.AddWithValue("$provider_id", providerId);
            cmd.Parameters.AddWithValue("$created_utc", DateTime.UtcNow.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public void SetBatch(IEnumerable<(string SourceText, string TranslatedText)> items, string targetLang, string providerId)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetLang);
        ArgumentNullException.ThrowIfNull(providerId);

        lock (_syncRoot)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            using var transaction = _connection.BeginTransaction();
            using var cmd = _connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = UpsertSql;

            var hashParam = cmd.Parameters.Add("$source_hash", SqliteType.Text);
            var sourceParam = cmd.Parameters.Add("$source_text", SqliteType.Text);
            var translatedParam = cmd.Parameters.Add("$translated_text", SqliteType.Text);
            cmd.Parameters.AddWithValue("$target_lang", targetLang);
            cmd.Parameters.AddWithValue("$provider_id", providerId);
            var createdParam = cmd.Parameters.Add("$created_utc", SqliteType.Text);

            var nowUtc = DateTime.UtcNow.ToString("O");
            createdParam.Value = nowUtc;

            foreach (var (sourceText, translatedText) in items)
            {
                ArgumentNullException.ThrowIfNull(sourceText);
                ArgumentNullException.ThrowIfNull(translatedText);

                hashParam.Value = ComputeSha256Hex(sourceText);
                sourceParam.Value = sourceText;
                translatedParam.Value = translatedText;
                cmd.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    public int GetCachedCount(string targetLang)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetLang);

        lock (_syncRoot)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM translations WHERE target_lang = $target_lang;";
            cmd.Parameters.AddWithValue("$target_lang", targetLang);

            var result = cmd.ExecuteScalar();
            return result is null or DBNull ? 0 : Convert.ToInt32(result);
        }
    }

    public void Dispose()
    {
        lock (_syncRoot)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _connection.Dispose();
        }
    }

    private void InitializeSchema()
    {
        using var pragmaCmd = _connection.CreateCommand();
        pragmaCmd.CommandText = "PRAGMA journal_mode=WAL;";
        pragmaCmd.ExecuteNonQuery();

        using var schemaCmd = _connection.CreateCommand();
        schemaCmd.CommandText = """
            CREATE TABLE IF NOT EXISTS translations (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                source_hash TEXT NOT NULL,
                source_text TEXT NOT NULL,
                translated_text TEXT NOT NULL,
                target_lang TEXT NOT NULL,
                provider_id TEXT NOT NULL,
                created_utc TEXT NOT NULL,
                UNIQUE(source_hash, target_lang)
            );
            CREATE INDEX IF NOT EXISTS idx_translations_target_lang ON translations (target_lang);
            """;
        schemaCmd.ExecuteNonQuery();
    }

    private static string ComputeSha256Hex(string input)
    {
        var bytes = Encoding.UTF8.GetBytes(input);
        var hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
