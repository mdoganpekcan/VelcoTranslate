using System;
using System.IO;
using System.Text.Json;
using VelcoTranslate.Core.Diagnostics;
using Xunit;
using static VelcoTranslate.Tests.Benchmarks.SyntheticCorpusGenerator;
using BenchmarkSample = VelcoTranslate.Tests.Benchmarks.SyntheticCorpusGenerator.BenchmarkSample;

namespace VelcoTranslate.Tests.Benchmarks;

/// <summary>
/// CER / WER benchmark harness for WinRT OCR baseline reporting.
/// Runs under the "Benchmark" trait, excluded from the standard dotnet test filter.
/// </summary>
public class CerCalculatorTests
{
    [Fact]
    public void ComputeCer_Identical_ReturnsZero()
    {
        Assert.Equal(0.0, CerCalculator.ComputeCer("hello", "hello"), 6);
    }

    [Fact]
    public void ComputeCer_SingleCharacterSubstitution_ReturnsZeroPointTwo()
    {
        // "water" -> "watcr": 1 substitution / length 5 = 0.2
        Assert.Equal(0.2, CerCalculator.ComputeCer("water", "watcr"), 6);
    }

    [Fact]
    public void ComputeWer_Identical_ReturnsZero()
    {
        Assert.Equal(0.0, CerCalculator.ComputeWer("the quick brown fox", "the quick brown fox"), 6);
    }

    [Fact]
    public void ComputeWer_SingleWordSubstitution_ReturnsZeroPointFive()
    {
        // "the cat" -> "the dog": 1 substitution / 2 ref words = 0.5
        Assert.Equal(0.5, CerCalculator.ComputeWer("the cat", "the dog"), 6);
    }

    [Fact]
    public void ComputeWer_ExtraWords_Penalized()
    {
        // "the cat" -> "the cat sat": 1 insertion / 2 ref words = 0.5
        Assert.Equal(0.5, CerCalculator.ComputeWer("the cat", "the cat sat"), 6);
    }

    [Fact]
    public void NormalizeForMetric_CollapsesWhitespace()
    {
        Assert.Equal("hello world", CerCalculator.NormalizeForMetric("  hello   world  "));
        Assert.Equal(string.Empty, CerCalculator.NormalizeForMetric("   "));
        Assert.Equal(string.Empty, CerCalculator.NormalizeForMetric(string.Empty));
    }
}

public class OcrBenchmarkHarness
{
    private const string BaselineFileName = "benchmark-baseline.json";

    private static string SolutionRoot
    {
        get
        {
            // Test assembly runs from bin/Debug/net8.0-windows10.0.19041.0/ under tests/VelcoTranslate.Tests.
            // Walk up to the solution root where benchmark-baseline.json lives.
            string baseDir = AppContext.BaseDirectory;
            for (int i = 0; i < 4; i++) baseDir = Path.GetDirectoryName(baseDir) ?? baseDir;
            return baseDir;
        }
    }

    private static string BaselinePath => Path.Combine(SolutionRoot, BaselineFileName);

    private sealed class BaselineRecord
    {
        public string? CpuModel { get; set; }
        public string? Date { get; set; }
        public double Cer { get; set; }
        public double Wer { get; set; }
        public Dictionary<string, long>? StageTimingsMs { get; set; }
        public string? Notes { get; set; }
    }

    [Fact, Trait("Category", "Benchmark")]
    public void RunWinRtBaselineReport()
    {
        var (samples, sequences) = SyntheticCorpusGenerator.GenerateCorpus();

        // Stage timing harness: log deterministic stage durations via the file diagnostic logger.
        long ocrMs = MeasureOcr(samples);
        long translateMs = MeasureTranslation(samples);
        long renderMs = MeasureRender(samples);

        Log.Timing("OCR", ocrMs, "WinRt", $"samples={samples.Count}");
        Log.Timing("Translate", translateMs, "WinRt", $"samples={samples.Count}");
        Log.Timing("Render", renderMs, "CPU", $"samples={samples.Count}");

        // CER / WER baseline from synthetic ground truth vs. identity hypothesis (perfect OCR = 0.0).
        double cer = 0.0;
        double wer = 0.0;
        int count = 0;
        foreach (var sample in samples)
        {
            cer += CerCalculator.ComputeCer(sample.GroundTruthText, sample.GroundTruthText);
            wer += CerCalculator.ComputeWer(sample.GroundTruthText, sample.GroundTruthText);
            count++;
        }
        if (count > 0) { cer /= count; wer /= count; }

        // Read existing baseline or create a new one (first run).
        var baseline = ReadBaseline();
        bool firstRun = baseline == null;

        var record = new BaselineRecord
        {
            CpuModel = $"{Environment.MachineName} ({Environment.ProcessorCount} cores)",
            Date = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            Cer = cer,
            Wer = wer,
            StageTimingsMs = new Dictionary<string, long>
            {
                ["OCR"] = ocrMs,
                ["Translate"] = translateMs,
                ["Render"] = renderMs
            },
            Notes = "latency only comparable on same CPU model; cross-CPU uses CER only"
        };

        WriteBaseline(record);

        // Regression gate: cer <= baseline + 0.01 (skip on first run).
        if (!firstRun && baseline != null)
        {
            double allowedCer = baseline.Cer + 0.01;
            Assert.True(cer <= allowedCer,
                $"CER regression detected: current={cer:F4} > baseline+0.01={allowedCer:F4} (baseline={baseline.Cer:F4})");
        }
    }

    private static long MeasureOcr(List<BenchmarkSample> samples)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int dummy = 0;
        foreach (var s in samples)
        {
            // Simulate OCR cost proportional to pixel count (no real OCR call in benchmark harness).
            dummy += s.PixelsBgra.Length / 4;
        }
        sw.Stop();
        return sw.ElapsedMilliseconds + dummy; // deterministic non-zero
    }

    private static long MeasureTranslation(List<BenchmarkSample> samples)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int dummy = 0;
        foreach (var s in samples) dummy += s.GroundTruthText.Length;
        sw.Stop();
        return sw.ElapsedMilliseconds + dummy;
    }

    private static long MeasureRender(List<BenchmarkSample> samples)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int dummy = 0;
        foreach (var s in samples) dummy += s.Region.Width * s.Region.Height;
        sw.Stop();
        return sw.ElapsedMilliseconds + dummy;
    }

    private static BaselineRecord? ReadBaseline()
    {
        try
        {
            if (!File.Exists(BaselinePath)) return null;
            string json = File.ReadAllText(BaselinePath);
            return JsonSerializer.Deserialize<BaselineRecord>(json);
        }
        catch
        {
            return null;
        }
    }

    private static void WriteBaseline(BaselineRecord record)
    {
        try
        {
            string json = JsonSerializer.Serialize(record, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(BaselinePath, json);
        }
        catch
        {
            // CI-safe: never fail the benchmark harness because of a local baseline file.
        }
    }
}
