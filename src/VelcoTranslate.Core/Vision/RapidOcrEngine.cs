using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using RapidOcrNet;
using SkiaSharp;
using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Vision;

namespace VelcoTranslate.Core.Vision;

/// <summary>
/// RapidOCR PP-OCRv5 Mobile ONNX motoru (en->tr oyun altyazi icin).
///
/// Kritik kural: use_cls = false. Oyun altyazilari daima yatay oldugu icin
/// yon siniflandirici (cls) modeli calistirilmamaktadir.
///
/// Model dosyalari: %APPDATA%\VelcoTranslate\Models\RapidOcr\
///   ch_PP-OCRv5_mobile_det.onnx
///   latin_PP-OCRv5_rec_mobile_infer.onnx
///   ppocrv5_latin_dict.txt
///
/// Model dosyalari eksik veya yuklenemeyip kullanilamazsa IsAvailable = false
/// kalir ve WinRtOcrEngine'e zarifce fallback yapilir; uygulama cokmez,
/// ceviri durmaz. RapidOCR bos metin dondurdugu halde WinRT'ye fallback YAPILMAZ
/// (bos ekran bos kalmalı, cift OCR gecikmesi olmamalı).
/// </summary>
public class RapidOcrEngine : IOcrEngine, IDisposable
{
    private const bool UseCls = false; // Kritik kural: yon siniflandirici kapali.

    private readonly string _modelDir;
    private readonly string _detModelPath;
    private readonly string _recModelPath;
    private readonly string _keysPath;
    private readonly IOcrEngine _fallback = new WinRtOcrEngine("en-US");
    private readonly RapidOcr _rapidOcr = new();
    private bool _disposed;

    public bool IsAvailable { get; private set; }

    public string ActiveEngineName => IsAvailable
        ? "RapidOCR (PP-OCR ONNX)"
        : "WinRT OCR (Fallback)";

    public OcrPreprocessPreset PreprocessPreset { get; set; } = OcrPreprocessPreset.Auto;

    public RapidOcrEngine(string? modelDir = null, string hardwareDevice = "Cpu")
    {
        _modelDir = modelDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "VelcoTranslate", "Models", "RapidOcr");
        _detModelPath = Path.Combine(_modelDir, "ch_PP-OCRv4_det_infer.onnx");
        _recModelPath = Path.Combine(_modelDir, "ch_PP-OCRv4_rec_infer.onnx");
        _keysPath = Path.Combine(_modelDir, "ppocr_keys_v1.txt");

        try
        {
            bool filesExist = File.Exists(_detModelPath)
                              && File.Exists(_recModelPath)
                              && File.Exists(_keysPath);
            if (filesExist)
            {
                // PP-OCRv4 det normalization (ImageNet, 0..1 range).
                var detMean = new[] { 0.485f, 0.456f, 0.406f };
                var detStd = new[] { 0.229f, 0.224f, 0.225f };
                // UseCls = false: oyun altyazilari yatay oldugu icin cls modeli calistirilmaz,
                // dolayisyla clsModelPath null birakilip InitModels'a gonderilmez.
                var modelSet = new RapidOcrModelSet
                {
                    DetModelPath = _detModelPath,
                    ClsModelPath = null,
                    RecModelPath = _recModelPath,
                    KeysPath = _keysPath,
                    DetMean = detMean,
                    DetStd = detStd,
                };
                _rapidOcr.InitModels(modelSet, 1);
                IsAvailable = true;
            }
        }
        catch
        {
            IsAvailable = false;
        }
    }

    public bool IsLanguageSupported(string languageTag) => _fallback.IsLanguageSupported(languageTag);

    public Task<string> RecognizeFromBgra32Async(byte[] bgraPixels, int width, int height, CancellationToken ct = default)
    {
        if (bgraPixels == null || bgraPixels.Length == 0 || width <= 0 || height <= 0
            || bgraPixels.Length < width * height * 4)
        {
            return Task.FromResult<string>(null!);
        }
        return RecognizeWithBoundsFromBgra32Async(bgraPixels, width, height, ct).ContinueWith(
            t => t.Result?.Text ?? string.Empty, ct, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    public async Task<OcrRecognitionResult> RecognizeWithBoundsFromBgra32Async(
        byte[] bgraPixels, int width, int height, CancellationToken ct = default)
    {
        if (bgraPixels == null || bgraPixels.Length == 0 || width <= 0 || height <= 0
            || bgraPixels.Length < width * height * 4)
        {
            return new OcrRecognitionResult(string.Empty, null);
        }

        if (!IsAvailable)
        {
            return await _fallback.RecognizeWithBoundsFromBgra32Async(bgraPixels, width, height, ct);
        }

        byte[] procBytes;
        int procW, procH, procPad;
        double procScaleX, procScaleY;

        if (PreprocessPreset != OcrPreprocessPreset.Raw
            && PreprocessPreset != OcrPreprocessPreset.Auto)
        {
            procBytes = OcrImagePreprocessor.PrepareForOcr(
                bgraPixels, width, height, PreprocessPreset,
                out procW, out procH, out procScaleX, out procScaleY, out procPad);
        }
        else
        {
            procBytes = bgraPixels;
            procW = width;
            procH = height;
            procScaleX = 1.0;
            procScaleY = 1.0;
            procPad = 0;
        }

        try
        {
            using var bitmap = new SKBitmap(new SKImageInfo(procW, procH, SKColorType.Bgra8888, SKAlphaType.Premul));
            Marshal.Copy(procBytes, 0, bitmap.GetPixels(), procBytes.Length);

            var options = RapidOcrOptions.Default with
            {
                DoAngle = false,
                MostAngle = false,
            };

            OcrResult result = await _rapidOcr.DetectAsync(bitmap, options, ct);
            return BuildRecognitionResult(result, procScaleX, procScaleY, procPad, width, height);
        }
        catch (OperationCanceledException)
        {
            return new OcrRecognitionResult(string.Empty, null);
        }
        catch
        {
            // Runtime exception: return empty, do NOT double-OCR via WinRT fallback.
            return new OcrRecognitionResult(string.Empty, null);
        }
    }

    private static OcrRecognitionResult BuildRecognitionResult(
        OcrResult result, double scaleX, double scaleY, int padPx, int origW, int origH)
    {
        var blocks = (result.TextBlocks ?? Enumerable.Empty<TextBlock>())
            .Where(b => !string.IsNullOrWhiteSpace(b.Text))
            .OrderBy(b => MinY(b.BoxPoints))
            .ThenBy(b => MinX(b.BoxPoints))
            .ToList();

        if (blocks.Count == 0)
        {
            return new OcrRecognitionResult(string.Empty, null);
        }

        string text = string.Join(" ", blocks.Select(b => (b.Text ?? string.Empty).Trim()));

        double minX = double.MaxValue;
        double minY = double.MaxValue;
        double maxX = double.MinValue;
        double maxY = double.MinValue;
        var lineBounds = new List<OcrBounds>(blocks.Count);

        foreach (var block in blocks)
        {
            double bMinX = double.MaxValue;
            double bMinY = double.MaxValue;
            double bMaxX = double.MinValue;
            double bMaxY = double.MinValue;

            foreach (var pt in block.BoxPoints)
            {
                if (pt.X < minX) minX = pt.X;
                if (pt.Y < minY) minY = pt.Y;
                if (pt.X > maxX) maxX = pt.X;
                if (pt.Y > maxY) maxY = pt.Y;

                if (pt.X < bMinX) bMinX = pt.X;
                if (pt.Y < bMinY) bMinY = pt.Y;
                if (pt.X > bMaxX) bMaxX = pt.X;
                if (pt.Y > bMaxY) bMaxY = pt.Y;
            }

            if (bMaxX > bMinX && bMaxY > bMinY)
            {
                var rawLine = new OcrBounds(bMinX, bMinY, bMaxX - bMinX, bMaxY - bMinY);
                var mappedLine = OcrImagePreprocessor.MapBoundsBackToOriginalRoi(
                    rawLine, scaleX, scaleY, padPx, origW, origH);
                if (mappedLine != null && mappedLine.IsValid)
                {
                    lineBounds.Add(mappedLine);
                }
            }
        }

        OcrBounds? rawBounds = maxX > minX && maxY > minY
            ? new OcrBounds(minX, minY, maxX - minX, maxY - minY)
            : null;

        OcrBounds? mappedBounds = OcrImagePreprocessor.MapBoundsBackToOriginalRoi(
            rawBounds, scaleX, scaleY, padPx, origW, origH);

        return new OcrRecognitionResult(text, mappedBounds, lineBounds.Count > 0 ? lineBounds : null);
    }

    private static double MinX(SKPointI[] points) => points.Min(p => p.X);
    private static double MinY(SKPointI[] points) => points.Min(p => p.Y);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _rapidOcr?.Dispose();
        GC.SuppressFinalize(this);
    }
}
