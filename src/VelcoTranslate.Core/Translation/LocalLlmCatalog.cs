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
            ModelId: "translategemma:4b",
            TierLabel: "Önerilen (Oyun İçi)",
            HardwareRequirement: "4–8 GB VRAM (~3.3 GB)",
            Description: "Çeviriye özel eğitimli, oyun açıkken FPS düşürmeden akıcı Türkçe",
            IsDefaultRecommended: true),
        new LocalLlmRecommendation(
            ModelId: "gemma3:4b",
            TierLabel: "Dengeli (Genel)",
            HardwareRequirement: "6–8 GB VRAM (~3.3 GB)",
            Description: "VRAM taşırmadan bağlam ve argo uyumu yüksek genel model",
            IsDefaultRecommended: false),
        new LocalLlmRecommendation(
            ModelId: "translategemma:12b",
            TierLabel: "Yüksek Kalite (Toplu Yama)",
            HardwareRequirement: "12+ GB VRAM (~8.1 GB)",
            Description: "Oyun kapalıyken toplu yama ve güçlü GPU'lar için en temiz çeviri",
            IsDefaultRecommended: false)
    ];

    public static string GetOllamaPullCommand(string modelId)
        => string.IsNullOrWhiteSpace(modelId) ? string.Empty : $"ollama pull {modelId.Trim()}";
}
