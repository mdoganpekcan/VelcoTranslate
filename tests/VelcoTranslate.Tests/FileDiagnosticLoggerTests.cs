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
    public void Shutdown_DoesNotThrow()
    {
        Log.Info("TEST", "Kapanış öncesi son mesaj");
        Log.Shutdown();
    }
}
