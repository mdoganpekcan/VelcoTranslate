using System;
using System.Collections.Generic;
using System.IO;
using VelcoTranslate.Core.Patching.Handlers;
using Xunit;

namespace VelcoTranslate.Tests;

public class RpgMakerAndRenPyHandlerTests
{
    [Fact]
    public void RpgMakerJsonHandler_DetectsExtractsAndInjectsMvAndMz()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"vt_rpgm_{Guid.NewGuid():N}");
        try
        {
            string dataDir = Path.Combine(tempDir, "www", "data");
            Directory.CreateDirectory(dataDir);
            File.WriteAllText(Path.Combine(dataDir, "System.json"), """{"gameTitle":"Crystal Quest"}""");
            File.WriteAllText(Path.Combine(dataDir, "Actors.json"), """[null,{"id":1,"name":"Hero","profile":"\\N[1] from the north."}]""");
            File.WriteAllText(Path.Combine(dataDir, "Map001.json"), """{"events":[null,{"pages":[{"list":[{"code":401,"parameters":["\\C[2]Watch out!"]},{"code":102,"parameters":[["Enter","Leave"],0]}]}]}]}""");

            var handler = new RpgMakerJsonHandler();
            var detection = handler.Detect(tempDir);
            Assert.True(detection.IsDetected);
            Assert.Equal("RPG Maker (MV/MZ)", detection.EngineName);

            var entries = handler.Extract(tempDir);
            Assert.Contains(entries, e => e.SourceText == @"\C[2]Watch out!");
            Assert.Contains(entries, e => e.SourceText == "Enter");

            var map = new Dictionary<string, string>();
            foreach (var entry in entries)
            {
                if (entry.SourceText == @"\C[2]Watch out!")
                    map[entry.Key] = @"\C[2]Dikkat et!";
                else if (entry.SourceText == "Enter")
                    map[entry.Key] = "Gir";
            }

            int injected = handler.Inject(tempDir, map);
            Assert.Equal(2, injected);

            string updatedMap = File.ReadAllText(Path.Combine(dataDir, "Map001.json"));
            Assert.Contains("Dikkat et!", updatedMap);
            Assert.Contains("Gir", updatedMap);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void RenPyScriptHandler_DetectsExtractsAndInjectsPreservingIndentAndTags()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"vt_renpy_{Guid.NewGuid():N}");
        try
        {
            string gameDir = Path.Combine(tempDir, "game");
            Directory.CreateDirectory(gameDir);
            string scriptPath = Path.Combine(gameDir, "script.rpy");
            File.WriteAllText(scriptPath, """
                # Scene 1
                define e = Character("Eileen")
                label start:
                    e "Hello [player], {i}welcome{/i}!"
                    "Where should we go?"
                """);

            var handler = new RenPyScriptHandler();
            var detection = handler.Detect(tempDir);
            Assert.True(detection.IsDetected);
            Assert.Equal("Ren'Py (.rpy)", detection.EngineName);

            var entries = handler.Extract(tempDir);
            Assert.Equal(2, entries.Count);
            Assert.Equal("Hello [player], {i}welcome{/i}!", entries[0].SourceText);

            var translations = new Dictionary<string, string>
            {
                [entries[0].Key] = "Merhaba [player], {i}hoş geldin{/i}!",
                [entries[1].Key] = "Nereye gitmeliyiz?"
            };

            int injected = handler.Inject(tempDir, translations);
            Assert.Equal(2, injected);

            string updated = File.ReadAllText(scriptPath);
            Assert.Contains("    e \"Merhaba [player], {i}hoş geldin{/i}!\"", updated);
            Assert.Contains("    \"Nereye gitmeliyiz?\"", updated);
            Assert.Contains("define e = Character(\"Eileen\")", updated);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
