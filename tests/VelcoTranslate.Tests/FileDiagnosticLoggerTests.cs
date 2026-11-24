using VelcoTranslate.Core.Diagnostics;
using Xunit;

namespace VelcoTranslate.Tests;

public class FileDiagnosticLoggerTests
{
    [Fact]
    public void Info_WritesWithoutThrowing()
    {
        Log.Info("TEST", "Info mesajı testi");
    }

    [Fact]
    public void Warn_WritesWithoutThrowing()
    {
        Log.Warn("TEST", "Uyarı mesajı testi");
    }

    [Fact]
    public void Error_WritesWithoutThrowing()
    {
        Log.Error("TEST", "Hata mesajı testi");
    }

    [Fact]
    public void Debug_WritesWithoutThrowing()
    {
        Log.Debug("TEST", "Debug mesajı testi");
    }

    [Fact]
    public async Task ConcurrentLogging_MultiThreaded_WritesWithoutThrowing()
    {
        const int workerCount = 8;
        const int messagesPerWorker = 200;

        var tasks = new Task[workerCount];
        for (int w = 0; w < workerCount; w++)
        {
            int workerId = w;
            tasks[w] = Task.Run(() =>
            {
                for (int i = 0; i < messagesPerWorker; i++)
                {
                    switch (i % 4)
                    {
                        case 0:
                            Log.Info("CONCURRENT_TEST", $"worker={workerId} seq={i}");
                            break;
                        case 1:
                            Log.Warn("CONCURRENT_TEST", $"worker={workerId} seq={i}");
                            break;
                        case 2:
                            Log.Debug("CONCURRENT_TEST", $"worker={workerId} seq={i}");
                            break;
                        default:
                            Log.Error("CONCURRENT_TEST", $"worker={workerId} seq={i}");
                            break;
                    }
                }
            });
        }

        await Task.WhenAll(tasks);
    }

    [Fact]
    public void Shutdown_DoesNotThrow()
    {
        Log.Info("TEST", "Kapanış öncesi son mesaj");
        Log.Shutdown();
    }
}
