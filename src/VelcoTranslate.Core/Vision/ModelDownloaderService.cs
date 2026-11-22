using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using VelcoTranslate.Core.Diagnostics;

namespace VelcoTranslate.Core.Vision;

/// <summary>
/// RapidOCR model dosyalarini SHA256 dogrulama ile indiren servis.
/// Her dosya once .tmp olarak indirilir, dogrulanir ve sonrasinda atomik olarak hedefe tasinir.
/// </summary>
public sealed record ModelFileSpec(string FileName, string Url, string ExpectedSha256);

public sealed record ModelDownloadResult(bool Success, string Message, string TargetDirectory);

public class ModelDownloaderService
{
    private const string DefaultAppSubPath = @"VelcoTranslate\Models\RapidOcr\";
    private readonly HttpClient _httpClient;
    private readonly string _targetDir;

    public static IReadOnlyList<ModelFileSpec> DefaultRapidOcrSpecs { get; } = new List<ModelFileSpec>
    {
        new ModelFileSpec(
            "ch_PP-OCRv4_det_infer.onnx",
            "https://github.com/RapidAI/RapidOCRONNXRuntime/releases/download/models/ch_PP-OCRv4_det_infer.onnx",
            ""),
        new ModelFileSpec(
            "ch_PP-OCRv4_rec_infer.onnx",
            "https://github.com/RapidAI/RapidOCRONNXRuntime/releases/download/models/ch_PP-OCRv4_rec_infer.onnx",
            ""),
        new ModelFileSpec(
            "ch_ppocr_mobile_v2.0_cls_infer.onnx",
            "https://github.com/RapidAI/RapidOCRONNXRuntime/releases/download/models/ch_ppocr_mobile_v2.0_cls_infer.onnx",
            ""),
        new ModelFileSpec(
            "ppocr_keys_v1.txt",
            "https://github.com/RapidAI/RapidOCRONNXRuntime/releases/download/models/ppocr_keys_v1.txt",
            ""),
    };

    public ModelDownloaderService(HttpClient? httpClient = null, string? targetDir = null)
    {
        _httpClient = httpClient ?? new HttpClient();
        _targetDir = targetDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), DefaultAppSubPath);
    }

    public static string ComputeSha256Hex(string filePath)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 4096);
        return ComputeSha256Hex(ReadAllBytes(fs));
    }

    private static byte[] ReadAllBytes(Stream stream)
    {
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    public static string ComputeSha256Hex(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    public static bool VerifySha256(string filePath, string expectedSha256)
    {
        if (string.IsNullOrEmpty(expectedSha256)) return false;
        if (!File.Exists(filePath)) return false;
        var actual = ComputeSha256Hex(filePath);
        return string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase);
    }

    public async Task<ModelDownloadResult> DownloadModelsAsync(
        IReadOnlyList<ModelFileSpec> specs, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(_targetDir);
        int total = specs.Count;

        for (int i = 0; i < total; i++)
        {
            var spec = specs[i];
            string tmpPath = Path.Combine(_targetDir, spec.FileName + ".tmp");
            string finalPath = Path.Combine(_targetDir, spec.FileName);

            try
            {
                using var response = await _httpClient.GetAsync(
                    spec.Url, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();

                await using var stream = await response.Content.ReadAsStreamAsync(ct);
                await using var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.ReadWrite,
                    FileShare.ReadWrite | FileShare.Delete, 81920);
                await stream.CopyToAsync(fs, 81920, ct);
                await fs.FlushAsync(ct);

                if (!VerifySha256(tmpPath, spec.ExpectedSha256))
                {
                    File.Delete(tmpPath);
                    return new ModelDownloadResult(false, $"SHA256 mismatch for {spec.FileName}", _targetDir);
                }

                File.Move(tmpPath, finalPath, overwrite: true);
                Log.Info("MODELS", $"Model indirildi ve dogrulandi: {spec.FileName} -> {_targetDir}");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
                throw;
            }
            catch (Exception ex)
            {
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
                return new ModelDownloadResult(false,
                    $"Download host unreachable: {ex.Message}", _targetDir);
            }

            progress?.Report((double)(i + 1) / total * 100.0);
        }

        return new ModelDownloadResult(true,
            $"Tum modeller indirildi ({total} dosya).", _targetDir);
    }

    public bool AreAllModelsPresent(IReadOnlyList<ModelFileSpec>? specs = null)
    {
        var list = specs ?? DefaultRapidOcrSpecs;
        return list.All(s => File.Exists(Path.Combine(_targetDir, s.FileName)));
    }
}
