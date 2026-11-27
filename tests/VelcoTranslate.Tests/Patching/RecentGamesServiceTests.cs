using System;
using System.IO;
using VelcoTranslate.Core.Patching;
using Xunit;

namespace VelcoTranslate.Tests.Patching;

public class RecentGamesServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "vt_rg_" + Guid.NewGuid().ToString("N"));

    public RecentGamesServiceTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void RecordAndLoad_DeduplicatesCapsAt8_AndDerivesEngineTags()
    {
        string jsonPath = Path.Combine(_tempDir, "recent_games.json");
        var service = new RecentGamesService(jsonPath);

        Assert.Empty(service.Load());

        for (int i = 1; i <= 10; i++)
        {
            string engine = i == 10 ? "Frozenbyte (Shadowgrounds)" : "Generic Text";
            service.Record(Path.Combine(_tempDir, $"Game{i}"), engine, isUnityGame: i == 9);
        }

        var loaded = service.Load();
        Assert.Equal(RecentGamesService.MaxEntries, loaded.Count);
        Assert.Equal("Game10", loaded[0].Name);
        Assert.Equal("FBZ", loaded[0].EngineTag);
        Assert.Equal("Unity", loaded[1].EngineTag);

        // Re-recording an existing path moves it to the top without duplicating.
        service.Record(Path.Combine(_tempDir, "Game5"), "Unreal Engine 3 (.int)", isUnityGame: false);
        var afterRevisit = service.Load();
        Assert.Equal(RecentGamesService.MaxEntries, afterRevisit.Count);
        Assert.Equal("Game5", afterRevisit[0].Name);
        Assert.Equal("UE3", afterRevisit[0].EngineTag);
    }
}
