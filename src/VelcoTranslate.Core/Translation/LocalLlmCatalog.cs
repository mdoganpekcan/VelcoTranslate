using System;
using System.Collections.Generic;

namespace VelcoTranslate.Core.Translation;

public sealed record LocalLlmRecommendation(
    string ModelId,
    string TierLabel,
    string HardwareRequirement,
    string Description,
    bool IsDefaultRecommended);

public static class LocalLlmCatalog
{
    public static IReadOnlyList<LocalLlmRecommendation> RecommendedModels { get; } =
    [
        new LocalLlmRecommendation(
            ModelId: "qwen2.5:3b",
            TierLabel: "Hafif (Düşük / Orta PC)",
            HardwareRequirement: "~2.5 GB RAM / 4 GB VRAM",
            Description: "Çok hızlı, düşük sistem dostu, temiz Türkçe",
            IsDefaultRecommended: false),
        new LocalLlmRecommendation(
            ModelId: "qwen2.5:7b",
            TierLabel: "Dengeli (Önerilen)",
            HardwareRequirement: "6–8 GB VRAM",
            Description: "Oyun diyaloglarında yüksek Türkçe kalitesi ve akıcılık",
            IsDefaultRecommended: true),
        new LocalLlmRecommendation(
            ModelId: "gemma3:12b",
            TierLabel: "Yüksek Kalite (Güçlü PC)",
            HardwareRequirement: "10–12+ GB VRAM",
            Description: "En doğal ve edebi oyun çevirisi",
            IsDefaultRecommended: false)
    ];

    public static string GetOllamaPullCommand(string modelId)
        => string.IsNullOrWhiteSpace(modelId) ? string.Empty : $"ollama pull {modelId.Trim()}";
}
