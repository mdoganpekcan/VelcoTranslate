using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using VelcoTranslate.Core.Models;

namespace VelcoTranslate.Tests.Benchmarks;

/// <summary>
/// Deterministic synthetic OCR benchmark corpus generator.
/// Generates pure C# pixel/bitmap subtitle crops without any font/system dependency,
/// plus optional loading of local game crops from %APPDATA%\VelcoTranslate\BenchmarkCorpus\manifest.json.
/// </summary>
public static class SyntheticCorpusGenerator
{
    private const int CanvasWidth = 1280;
    private const int CanvasHeight = 720;

    /// <summary>
    /// A single synthetic benchmark sample (one frame crop).
    /// </summary>
    public record BenchmarkSample(string Id, string Category, SubtitleRegion Region, byte[] PixelsBgra, string GroundTruthText);

    /// <summary>
    /// A multi-frame flicker / typewriter sequence.
    /// </summary>
    public record BenchmarkSequence(string Id, string Category, List<BenchmarkSample> Frames, string FinalText);

    private static readonly Random _rng = new(20261122);

    /// <summary>
    /// Generates at least 30 static crop schemes across 6 categories plus 5 multi-frame sequences.
    /// Fully deterministic (seeded RNG), no Windows API or font dependency.
    /// </summary>
    public static (List<BenchmarkSample> Samples, List<BenchmarkSequence> Sequences) GenerateCorpus()
    {
        var samples = new List<BenchmarkSample>();
        var sequences = new List<BenchmarkSequence>();

        string[] categories = { "Dialogue", "System", "Objective", "Notification", "Inventory", "Quest" };

        // 30 static crop schemes: 5 per category
        for (int catIdx = 0; catIdx < categories.Length; catIdx++)
        {
            string category = categories[catIdx];
            for (int i = 0; i < 5; i++)
            {
                int seed = catIdx * 100 + i;
                string id = $"static-{category}-{i:D2}";
                SubtitleRegion region = new(50 + i * 200, 500 + i * 30, 400 + i * 10, 80 + i * 5);
                string text = category switch
                {
                    "Dialogue" => $"Dialogue line {i:D2}: You must find the artifact.",
                    "System" => $"System message {i:D2}: Game saved successfully.",
                    "Objective" => $"Objective {i:D2}: Reach the extraction point.",
                    "Notification" => $"Notification {i:D2}: New item acquired.",
                    "Inventory" => $"Inventory {i:D2}: Iron sword x1.",
                    "Quest" => $"Quest {i:D2}: Speak to the village elder.",
                    _ => $"Generic {i:D2}"
                };
                samples.Add(new BenchmarkSample(id, category, region, RenderTextToPixels(text, region.Width, region.Height, seed), text));
            }
        }

        // 5 multi-frame flicker / typewriter sequences
        string[] sequenceTexts = {
            "Press E to interact.",
            "Quest updated: Find the lost relic.",
            "Warning: Hostile entity detected nearby.",
            "You gained experience: +150 XP.",
            "Dialogue: I have been waiting for you, traveler."
        };

        for (int s = 0; s < sequenceTexts.Length; s++)
        {
            string fullText = sequenceTexts[s];
            var frames = new List<BenchmarkSample>();
            for (int f = 0; f <= fullText.Length; f++)
            {
                string prefix = fullText[..f];
                SubtitleRegion region = new(100 + s * 250, 600 + s * 20, 500, 60);
                frames.Add(new BenchmarkSample($"seq-{s:D2}-frame-{f:D2}", "Typewriter", region, RenderTextToPixels(prefix, region.Width, region.Height, s * 1000 + f), prefix));
            }
            sequences.Add(new BenchmarkSequence($"seq-{s:D2}", "Typewriter", frames, fullText));
        }

        // Optional: load local game crops from manifest (CI-safe: zero error if missing)
        string? manifestPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "VelcoTranslate", "BenchmarkCorpus", "manifest.json");
        if (File.Exists(manifestPath))
        {
            try
            {
                string json = File.ReadAllText(manifestPath);
                var manifest = JsonSerializer.Deserialize<LocalManifest>(json);
                if (manifest?.Entries != null)
                {
                    foreach (var entry in manifest.Entries)
                    {
                        if (File.Exists(entry.Path) && File.Exists(entry.Path + ".meta"))
                        {
                            byte[] pixels = File.ReadAllBytes(entry.Path);
                            string metaJson = File.ReadAllText(entry.Path + ".meta");
                            var meta = JsonSerializer.Deserialize<LocalMeta>(metaJson);
                            if (meta != null)
                            {
                                samples.Add(new BenchmarkSample(
                                    $"local-{Path.GetFileNameWithoutExtension(entry.Path)}",
                                    entry.Category,
                                    new SubtitleRegion(meta.X, meta.Y, meta.Width, meta.Height, meta.ScaleFactor),
                                    pixels,
                                    entry.GroundTruth ?? string.Empty));
                            }
                        }
                    }
                }
            }
            catch
            {
                // CI-safe: never fail the benchmark harness because of a local manifest.
            }
        }

        return (samples, sequences);
    }

    private static byte[] RenderTextToPixels(string text, int width, int height, int seed)
    {
        // Pure C# synthetic bitmap: deterministic noise + a simple glyph-like pattern
        // so crops are distinguishable per text length without real font rendering.
        byte[] pixels = new byte[width * height * 4];
        var local = new Random(seed);
        int textLen = Math.Max(1, text.Length);
        for (int y = 0; y < height; y++)
        {
            int rowOff = y * width * 4;
            for (int x = 0; x < width; x++)
            {
                int pxOff = rowOff + x * 4;
                // Subtitle bar background (dark translucent)
                if (y > height * 0.6 && y < height * 0.9)
                {
                    pixels[pxOff] = 30;     // B
                    pixels[pxOff + 1] = 30; // G
                    pixels[pxOff + 2] = 40; // R
                    pixels[pxOff + 3] = 220;// A
                }
                else
                {
                    pixels[pxOff] = (byte)local.Next(0, 40);
                    pixels[pxOff + 1] = (byte)local.Next(0, 40);
                    pixels[pxOff + 2] = (byte)local.Next(0, 40);
                    pixels[pxOff + 3] = 255;
                }
                // Glyph-like vertical strokes scaled by text length (deterministic)
                int glyphX = (x * textLen) % width;
                if (glyphX < textLen * 4 && y % 8 == 0)
                {
                    pixels[pxOff] = 235; pixels[pxOff + 1] = 235; pixels[pxOff + 2] = 235;
                }
            }
        }
        return pixels;
    }

    private sealed class LocalManifest
    {
        public List<LocalEntry>? Entries { get; set; }
    }

    private sealed class LocalEntry
    {
        public string? Path { get; set; }
        public string? Category { get; set; }
        public string? GroundTruth { get; set; }
    }

    private sealed class LocalMeta
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public double ScaleFactor { get; set; } = 1.0;
    }
}
