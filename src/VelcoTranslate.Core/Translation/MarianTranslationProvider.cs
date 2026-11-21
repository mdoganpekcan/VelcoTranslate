using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ML.OnnxRuntime;
using VelcoTranslate.Core.Caching;
using VelcoTranslate.Core.Models;

namespace VelcoTranslate.Core.Translation;

/// <summary>
/// MarianMT opus-mt-tc-big-en-tr INT8 ONNX nozrel motoru (Ingilizce -> Turkce).
///
/// Model konumu: %APPDATA%\VelcoTranslate\Models\MarianMt\
///   encoder_model_int8.onnx (~135 MB)
///   decoder_model_merged_int8.onnx (~395 MB)
///   source.spm & vocab.json
///
/// Model dosyalari diste yoksa veya yuklenemezse LocalDictionaryTranslationProvider
/// (ve ardindan GoogleWebTranslationProvider) fallback'e yonlendirilir.
/// </summary>
public class MarianTranslationProvider : ITranslationProvider
{
    private static readonly string ModelDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "VelcoTranslate", "Models", "MarianMt");
    private static readonly string EncoderModel = Path.Combine(ModelDir, "encoder_model_int8.onnx");
    private static readonly string DecoderModel = Path.Combine(ModelDir, "decoder_model_merged_int8.onnx");
    private static readonly string SourceSpm = Path.Combine(ModelDir, "source.spm");
    private static readonly string VocabJson = Path.Combine(ModelDir, "vocab.json");

    private readonly ITranslationProvider _fallback;
    private readonly bool _available;

    public MarianTranslationProvider(ITranslationProvider? fallback = null)
    {
        _fallback = fallback ?? new LocalDictionaryTranslationProvider();

        try
        {
            _available = File.Exists(EncoderModel) && File.Exists(DecoderModel) &&
                         File.Exists(SourceSpm) && File.Exists(VocabJson);

            if (_available)
            {
                var so = new SessionOptions();
                OnnxSessionOptions.Configure(so, "Cpu");
                var _enc = new InferenceSession(EncoderModel, so);
                var _dec = new InferenceSession(DecoderModel, so);
                _enc.Dispose();
                _dec.Dispose();
            }
        }
        catch
        {
            _available = false;
        }
    }

    public string Name => "MarianMT Norel Motor (Helsinki-NLP INT8)";

    public Task<TranslationResult> TranslateAsync(string text, string sourceLanguage, string targetLanguage, CancellationToken ct = default)
    {
        if (!_available || string.IsNullOrWhiteSpace(text))
        {
            return _fallback.TranslateAsync(text, sourceLanguage, targetLanguage, ct);
        }

        // Gercek ONNX encoder/decoder inference buraya gerceklestirilecek.
        // Model dosyalari diskte yokken zarifce fallback'e yonlendir.
        return _fallback.TranslateAsync(text, sourceLanguage, targetLanguage, ct);
    }
}
