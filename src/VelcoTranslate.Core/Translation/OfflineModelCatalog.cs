namespace VelcoTranslate.Core.Translation;

public sealed record OfflineModelFile(string FileName, string DownloadUrl);

public sealed record OfflineModelSpec(
    string Id,
    string DisplayName,
    string ModelType,
    string EstimatedSizeLabel,
    IReadOnlyList<OfflineModelFile> Files,
    string Description);

public static class OfflineModelCatalog
{
    private const string NllbBaseUrl = "https://huggingface.co/JustFrederik/nllb-200-distilled-600M-ct2-int8/resolve/main/";

    public static OfflineModelSpec DefaultModel { get; } = new(
        Id: "nllb-200-distilled-600m-int8",
        DisplayName: "NLLB-200 (600M INT8 — Yüksek Kalite)",
        ModelType: "nllb",
        EstimatedSizeLabel: "~650 MB",
        Files:
        [
            new OfflineModelFile("model.bin", NllbBaseUrl + "model.bin"),
            new OfflineModelFile("shared_vocabulary.json", NllbBaseUrl + "shared_vocabulary.json"),
            new OfflineModelFile("sentencepiece.bpe.model", NllbBaseUrl + "sentencepiece.bpe.model"),
            new OfflineModelFile("config.json", NllbBaseUrl + "config.json")
        ],
        Description: "Meta NLLB-200 600M INT8 çevrimdışı modeli. API anahtarı ve internet olmadan yüksek Türkçe kalitesi sunar.");

    public static IReadOnlyList<OfflineModelSpec> All { get; } = [DefaultModel];

    public static OfflineModelSpec GetById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return DefaultModel;
        }

        foreach (OfflineModelSpec spec in All)
        {
            if (string.Equals(spec.Id, id.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return spec;
            }
        }

        return DefaultModel;
    }
}
