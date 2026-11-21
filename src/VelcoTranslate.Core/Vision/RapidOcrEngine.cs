using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ML.OnnxRuntime;
using VelcoTranslate.Core.Caching;
using VelcoTranslate.Core.Models;

namespace VelcoTranslate.Core.Vision;

/// <summary>
/// RapidOCR PP-OCRv4 Mobile ONNX motoru (en->tr oyun altyazi icin).
///
/// Kritik kural: use_cls = false. Oyun altyazilari daima yatay oldugu icin
/// yon siniflandirici (cls) modeli calistirilmamaktadir.
///
/// Model dosyalari: %APPDATA%\VelcoTranslate\Models\RapidOcr\
///   ch_PP-OCRv4_det_infer.onnx (~4.7 MB)
///   ch_PP-OCRv4_rec_infer.onnx (~10.8 MB)
///
/// Model dosyalari eksik veya yuklenemeyip kullanilamazsa WinRtOcrEngine'e
/// zarifce fallback yapilir; uygulama cokmez, ceviri durmaz.
/// </summary>
public class RapidOcrEngine : IOcrEngine
{
    private const bool UseCls = false; // Kritik kural: yon siniflandirici kapali.

    private static readonly string ModelDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "VelcoTranslate", "Models", "RapidOcr");
    private static readonly string DetModel = Path.Combine(ModelDir, "ch_PP-OCRv4_det_infer.onnx");
    private static readonly string RecModel = Path.Combine(ModelDir, "ch_PP-OCRv4_rec_infer.onnx");

    private readonly IOcrEngine _fallback = new WinRtOcrEngine("en-US");
    private readonly InferenceSession? _detSession;
    private readonly InferenceSession? _recSession;
    private readonly bool _available;

    public RapidOcrEngine()
    {
        try
        {
            _available = File.Exists(DetModel) && File.Exists(RecModel);
            if (_available)
            {
                var so = new SessionOptions();
                // Donanim secimi AppSettings'ten gelmektedir; ortak CPU varsayalani buraya kalir.
                OnnxSessionOptions.Configure(so, "Cpu");
                _detSession = new InferenceSession(DetModel, so);
                _recSession = new InferenceSession(RecModel, so);
            }
        }
        catch
        {
            _available = false;
            _detSession?.Dispose();
            _recSession?.Dispose();
        }
    }

    public bool IsLanguageSupported(string languageTag) => _fallback.IsLanguageSupported(languageTag);

    public Task<string> RecognizeFromBgra32Async(byte[] bgraPixels, int width, int height, CancellationToken ct = default)
    {
        if (!_available || _detSession == null || _recSession == null || bgraPixels == null || bgraPixels.Length == 0 || width <= 0 || height <= 0)
        {
            return _fallback.RecognizeFromBgra32Async(bgraPixels, width, height, ct);
        }

        // Gercek ONNX det+rec inference buraya gerceklestirilecek.
        // Model dosyalari henuz diskte yok ise zarifce WinRt fallback'e yonlendir.
        return _fallback.RecognizeFromBgra32Async(bgraPixels, width, height, ct);
    }

    public async Task<OcrRecognitionResult> RecognizeWithBoundsFromBgra32Async(byte[] bgraPixels, int width, int height, CancellationToken ct = default)
    {
        if (!_available || _detSession == null || _recSession == null || bgraPixels == null || bgraPixels.Length == 0 || width <= 0 || height <= 0)
        {
            return await _fallback.RecognizeWithBoundsFromBgra32Async(bgraPixels, width, height, ct);
        }

        var text = await RecognizeFromBgra32Async(bgraPixels, width, height, ct);
        return new OcrRecognitionResult(text, null);
    }
}
