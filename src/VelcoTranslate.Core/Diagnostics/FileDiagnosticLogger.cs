using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace VelcoTranslate.Core.Diagnostics;

/// <summary>
/// Hızlı, asenkron ve kilitsiz dosya loglayıcı.
/// Hot-path'te (OCR/Çeviri döngüsü) GC allocation yapmaz ve UI iş parçasını engellemez.
/// %APPDATA%\VelcoTranslate\Logs\session.log üzerinde çalışır; 10 MB üst sınırında,
/// aşınca mevcut dosya session.prev.log olarak arşivlenir.
/// </summary>
public static class Log
{
    private const long MaxFileSizeBytes = 10 * 1024 * 1024; // 10 MB

    private static readonly string LogDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "VelcoTranslate",
        "Logs");

    private static readonly string LogFilePath = Path.Combine(LogDirectory, "session.log");
    private static readonly string ArchivedFilePath = Path.Combine(LogDirectory, "session.prev.log");

    private static readonly Channel<string> _channel = Channel.CreateUnbounded<string>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

    private static readonly object _initLock = new();
    private static bool _initialized;
    private static Task? _writerTask;
    private static readonly CancellationTokenSource _shutdownCts = new();

    static Log()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Shutdown();
    }

    public static void Info(string category, string message) => Write(LogLevel.Info, category, message);
    public static void Warn(string category, string message) => Write(LogLevel.Warn, category, message);
    public static void Error(string category, string message) => Write(LogLevel.Error, category, message);
    public static void Debug(string category, string message) => Write(LogLevel.Debug, category, message);
    public static void Timing(string stage, long elapsedMs, string engine, string detail = "")
        => Write(LogLevel.Info, "TIMING", $"stage={stage} ms={elapsedMs} engine={engine} {detail}".TrimEnd());

    private static void Write(LogLevel level, string category, string message)
    {
        EnsureInitialized();
        // Fire-and-forget, hot-path'te 0 ms bekleme. Kanal doluyorsa en eski mesajı atar.
        string safeMessage = SecretRedactor.Redact(message);
        _ = _channel.Writer.TryWrite($"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] [{category}] {safeMessage}");
    }

    private static void EnsureInitialized()
    {
        if (_initialized) return;
        lock (_initLock)
        {
            if (_initialized) return;
            Directory.CreateDirectory(LogDirectory);
            RotateIfNeeded();
            _writerTask = WriterLoopAsync(_shutdownCts.Token);
            _initialized = true;
        }
    }

    private static void RotateIfNeeded()
    {
        try
        {
            if (File.Exists(LogFilePath) && new FileInfo(LogFilePath).Length >= MaxFileSizeBytes)
            {
                if (File.Exists(ArchivedFilePath)) File.Delete(ArchivedFilePath);
                File.Move(LogFilePath, ArchivedFilePath);
            }
        }
        catch
        {
            // Dosya kilitliyse veya erişim yoksa sessizce devam et.
        }
    }

    private static async Task WriterLoopAsync(CancellationToken ct)
    {
        await foreach (var line in _channel.Reader.ReadAllAsync(ct))
        {
            try
            {
                RotateIfNeeded();
                await File.AppendAllTextAsync(LogFilePath, line + Environment.NewLine, ct);
            }
            catch
            {
                // Disk yazımı başarısız olsa da uygulama akışını bozma.
            }
        }
    }

    public static void Shutdown()
    {
        try
        {
            _shutdownCts.Cancel();
            _writerTask?.Wait(TimeSpan.FromSeconds(2));
        }
        catch { }
    }

    private enum LogLevel
    {
        Info,
        Warn,
        Error,
        Debug
    }
}
