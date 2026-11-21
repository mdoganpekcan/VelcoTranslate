using System.IO;
using VelcoTranslate.Core.Translation;
using Xunit;
using Path = System.IO.Path;
using Directory = System.IO.Directory;

namespace VelcoTranslate.Tests;

public class GeminiAndPatchTests
{
    [Fact]
    public void GamePatchDatabase_FindsBuiltinDialogueInstantly()
    {
        var db = new GamePatchDatabase();

        // Exact match
        bool found1 = db.TryFindDialogue("Wind's howling.", out string tr1);
        Assert.True(found1);
        Assert.Equal("Rüzgar uluyor.", tr1);

        // Punctuation normalized match
        bool found2 = db.TryFindDialogue("Wake up, Samurai. We have a city to burn!", out string tr2);
        Assert.True(found2);
        Assert.Equal("Uyan Samuray. Yakacak bir şehrimiz var.", tr2);

        // Fuzzy match for minor OCR typo
        bool found3 = db.TryFindDialogue("Place of power, gotta be...", out string tr3);
        Assert.True(found3);
        Assert.Equal("Güç odağı olmalı, kesinlikle.", tr3);
    }

    [Fact]
    public void GeminiTranslationProvider_ParsesValidJsonCorrectly()
    {
        string sampleJson = """
        {
          "candidates": [
            {
              "content": {
                "parts": [
                  {
                    "text": "Geralt, nehir kenarındaki boğulanlara dikkat et!"
                  }
                ]
              }
            }
          ]
        }
        """;

        string result = GeminiTranslationProvider.ParseGeminiResponse(sampleJson);
        Assert.Equal("Geralt, nehir kenarındaki boğulanlara dikkat et!", result);
    }

    [Fact]
    public async Task TranslationManager_UsesPatchDatabaseBeforeQueryingApi()
    {
        var manager = new TranslationManager();

        // Dialogue present in patch database should return 0 ms cached result
        var result = await manager.TranslateAsync("Wake up, Samurai. We have a city to burn.");
        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.LatencyMs);
        Assert.Contains("Oyun Yaması", result.ProviderName);
        Assert.Equal("Uyan Samuray. Yakacak bir şehrimiz var.", result.TranslatedText);
    }

    [Fact]
    public void GamePatchDatabase_LoadDirectory_LoadsAllJsonPatches()
    {
        var db = new GamePatchDatabase();
        int initialCount = db.TotalReplicas;

        // Path to patches directory in solution root
        string patchesDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "patches"));
        if (Directory.Exists(patchesDir))
        {
            int loaded = db.LoadDirectory(patchesDir);
            Assert.True(loaded > 0);
            Assert.True(db.TotalReplicas > initialCount);

            // Test lines loaded from JSON files
            Assert.True(db.TryFindDialogue("You Died", out string eldenRing));
            Assert.Equal("ÖLDÜN", eldenRing);

            Assert.True(db.TryFindDialogue("Outlaws from the West.", out string rdr));
            Assert.Equal("Batı'nın Kanun Kaçakları.", rdr);
        }
    }
}
