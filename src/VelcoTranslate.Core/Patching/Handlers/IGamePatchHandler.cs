using VelcoTranslate.Core.Patching.Models;

namespace VelcoTranslate.Core.Patching.Handlers;

public interface IGamePatchHandler
{
    string EngineName { get; }
    int Priority { get; }
    GameDetectionResult Detect(string gameDirectory);
    IReadOnlyList<PatchEntry> Extract(string gameDirectory, IReadOnlyList<string>? explicitFiles = null);
    int Inject(string gameDirectory, IReadOnlyDictionary<string, string> translations, IReadOnlyList<string>? explicitFiles = null);
}
