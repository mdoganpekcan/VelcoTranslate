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

    public static IReadOnlyList<string> FilterModels(IReadOnlyList<string>? availableModels, string? query)
    {
        if (availableModels == null || availableModels.Count == 0)
            return Array.Empty<string>();

        if (string.IsNullOrWhiteSpace(query))
            return availableModels;

        string needle = query.Trim();
        var filtered = new List<string>(availableModels.Count);
        for (int i = 0; i < availableModels.Count; i++)
        {
            string item = availableModels[i];
            if (item.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                filtered.Add(item);
            }
        }
        return filtered;
    }

    public static (bool IsValid, string ResolvedModel, string? WarningMessage) ResolveValidatedModel(
        string? inputText,
        IReadOnlyList<string>? availableModels,
        string? lastValidModel)
    {
        string trimmed = (inputText ?? string.Empty).Trim();

        if (availableModels is { Count: > 0 })
        {
            for (int i = 0; i < availableModels.Count; i++)
            {
                if (string.Equals(availableModels[i], trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return (true, availableModels[i], null);
                }
            }

            string fallback = availableModels[0];
            if (!string.IsNullOrWhiteSpace(lastValidModel))
            {
                for (int i = 0; i < availableModels.Count; i++)
                {
                    if (string.Equals(availableModels[i], lastValidModel.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        fallback = availableModels[i];
                        break;
                    }
                }
            }

            string warning = string.IsNullOrWhiteSpace(trimmed)
                ? $"⚠ Model boş bırakılamaz. '{fallback}' seçildi."
                : $"⚠ '{trimmed}' kurulu modeller arasında yok. '{fallback}' seçildi.";

            return (false, fallback, warning);
        }

        bool hasWhitespace = false;
        for (int i = 0; i < trimmed.Length; i++)
        {
            if (char.IsWhiteSpace(trimmed[i]))
            {
                hasWhitespace = true;
                break;
            }
        }

        if (string.IsNullOrWhiteSpace(trimmed) || hasWhitespace)
        {
            string fallback = !string.IsNullOrWhiteSpace(lastValidModel)
                ? lastValidModel.Trim()
                : "translategemma:4b";
            return (false, fallback, "⚠ Geçersiz model adı. Önceki geçerli model korundu.");
        }

        return (true, trimmed, null);
    }
}
