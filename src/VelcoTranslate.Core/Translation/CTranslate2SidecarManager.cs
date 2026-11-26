using System.Diagnostics;
using System.IO.Compression;
using VelcoTranslate.Core.Patching;

namespace VelcoTranslate.Core.Translation;

public sealed record SidecarEngineStatus(
    bool IsRuntimeInstalled,
    bool IsModelInstalled,
    bool IsRunning,
    string ModelId,
    string Summary);

/// <summary>
/// Manages isolated embeddable Python + CTranslate2 runtime, NLLB-200 INT8 model downloads,
/// and loopback sidecar process lifecycle inside %LocalAppData%\VelcoTranslate\OfflineEngine.
/// </summary>
public sealed class CTranslate2SidecarManager
{
    private const string EmbeddablePythonUrl = "https://www.python.org/ftp/python/3.11.9/python-3.11.9-embed-amd64.zip";
    private const string GetPipUrl = "https://bootstrap.pypa.io/get-pip.py";

    private static readonly HttpClient SharedHttpClient = new() { Timeout = TimeSpan.FromMinutes(15) };

    private readonly string _baseDirectory;
    private readonly HttpClient _httpClient;
    private readonly object _processLock = new();
    private Process? _process;
    private bool _exitHookRegistered;

    public CTranslate2SidecarManager(string? baseDirectory = null, HttpClient? httpClient = null)
    {
        _baseDirectory = string.IsNullOrWhiteSpace(baseDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "VelcoTranslate",
                "OfflineEngine")
            : Path.GetFullPath(baseDirectory);

        _httpClient = httpClient ?? SharedHttpClient;
    }

    public string BaseDirectory => _baseDirectory;
    public string RuntimeDirectory => Path.Combine(_baseDirectory, "runtime");
    public string PythonExePath => Path.Combine(RuntimeDirectory, "python.exe");
    public string ModelsRootDirectory => Path.Combine(_baseDirectory, "models");

    public string GetModelDirectory(OfflineModelSpec? model = null)
    {
        OfflineModelSpec spec = model ?? OfflineModelCatalog.DefaultModel;
        return Path.Combine(ModelsRootDirectory, spec.Id);
    }

    public SidecarEngineStatus GetStatus(OfflineModelSpec? model = null)
    {
        OfflineModelSpec spec = model ?? OfflineModelCatalog.DefaultModel;
        bool runtimeOk = File.Exists(PythonExePath) &&
                         Directory.Exists(Path.Combine(RuntimeDirectory, "Lib", "site-packages", "ctranslate2"));

        string modelDir = GetModelDirectory(spec);
        bool modelOk = Directory.Exists(modelDir) &&
                       spec.Files.All(f =>
                       {
                           string p = Path.Combine(modelDir, f.FileName);
                           return File.Exists(p) && new FileInfo(p).Length > 0;
                       });

        bool running;
        lock (_processLock)
        {
            running = _process is { HasExited: false };
        }

        string summary = (runtimeOk, modelOk, running) switch
        {
            (_, _, true) => $"🟢 Çalışıyor ({spec.DisplayName})",
            (true, true, false) => $"⏸ Kurulu — Yama sırasında otomatik başlar ({spec.DisplayName})",
            _ => $"📦 Kurulu Değil ({spec.EstimatedSizeLabel})"
        };

        return new SidecarEngineStatus(runtimeOk, modelOk, running, spec.Id, summary);
    }

    public async Task<(bool Success, string Message)> InstallAsync(
        OfflineModelSpec? model = null,
        IProgress<string>? status = null,
        CancellationToken ct = default)
    {
        OfflineModelSpec spec = model ?? OfflineModelCatalog.DefaultModel;

        try
        {
            ct.ThrowIfCancellationRequested();
            Directory.CreateDirectory(_baseDirectory);

            if (!File.Exists(PythonExePath) ||
                !Directory.Exists(Path.Combine(RuntimeDirectory, "Lib", "site-packages", "ctranslate2")))
            {
                await InstallRuntimeAsync(status, ct).ConfigureAwait(false);
            }
            else
            {
                status?.Report("✅ Python + CTranslate2 çalışma zamanı zaten kurulu.");
            }

            string modelDir = GetModelDirectory(spec);
            Directory.CreateDirectory(modelDir);

            for (int i = 0; i < spec.Files.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                OfflineModelFile file = spec.Files[i];
                string destPath = PatchFileSystem.ResolveSafePath(modelDir, file.FileName);
                if (File.Exists(destPath) && new FileInfo(destPath).Length > 0)
                {
                    status?.Report($"📦 Model dosyası önbellekte mevcut ({i + 1}/{spec.Files.Count}): {file.FileName}");
                    continue;
                }

                status?.Report($"⬇️ İndiriliyor ({i + 1}/{spec.Files.Count}): {file.FileName}...");
                await DownloadFileAtomicallyAsync(file.DownloadUrl, destPath, status, file.FileName, ct).ConfigureAwait(false);
            }

            status?.Report($"✅ Çevrimdışı motor hazır: {spec.DisplayName}");
            return (true, "Çevrimdışı motor kurulumu tamamlandı.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (false, $"Çevrimdışı motor kurulumu başarısız: {ex.Message}");
        }
    }

    public async Task<(bool Success, string Message)> StartAsync(
        OfflineModelSpec? model = null,
        LocalSidecarTranslationProvider? provider = null,
        int port = 5000,
        IProgress<string>? status = null,
        CancellationToken ct = default)
    {
        OfflineModelSpec spec = model ?? OfflineModelCatalog.DefaultModel;
        LocalSidecarTranslationProvider targetProvider = provider ?? new LocalSidecarTranslationProvider();
        targetProvider.EndpointUrl = $"http://127.0.0.1:{port}/translate";

        SidecarEngineStatus current = GetStatus(spec);
        if (!current.IsRuntimeInstalled || !current.IsModelInstalled)
        {
            return (false, "Çevrimdışı motor veya model dosyaları kurulu değil.");
        }

        if (current.IsRunning)
        {
            SidecarHealthStatus existingHealth = await targetProvider.CheckHealthAsync(ct).ConfigureAwait(false);
            if (existingHealth.IsHealthy)
            {
                return (true, $"Motor zaten çalışıyor ({existingHealth.Device.ToUpperInvariant()}).");
            }

            Stop();
        }

        string? scriptPath = LocateServerScript();
        if (scriptPath is null)
        {
            return (false, "tools/ctranslate2-sidecar/server.py betiği bulunamadı.");
        }

        string modelDir = GetModelDirectory(spec);
        int threads = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
        string args =
            $"\"{scriptPath}\" --host 127.0.0.1 --port {port} --model-dir \"{modelDir}\" " +
            $"--model-type {spec.ModelType} --device auto --compute-type int8 --intra-threads {threads}";

        var psi = new ProcessStartInfo
        {
            FileName = PythonExePath,
            Arguments = args,
            WorkingDirectory = RuntimeDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };

        var process = new Process { StartInfo = psi };
        if (!process.Start())
        {
            process.Dispose();
            return (false, "CTranslate2 sidecar süreci başlatılamadı.");
        }

        lock (_processLock)
        {
            _process = process;
            if (!_exitHookRegistered)
            {
                AppDomain.CurrentDomain.ProcessExit += (_, _) => Stop();
                _exitHookRegistered = true;
            }
        }

        status?.Report($"⚙️ Çevrimdışı motor başlatılıyor ({spec.DisplayName})...");

        DateTime deadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();

            if (process.HasExited)
            {
                string stderr = await process.StandardError.ReadToEndAsync(ct).ConfigureAwait(false);
                Stop();
                return (false, $"Motor erken sonlandı (kod {process.ExitCode}): {stderr}".Trim());
            }

            SidecarHealthStatus health = await targetProvider.CheckHealthAsync(ct).ConfigureAwait(false);
            if (health.IsHealthy)
            {
                status?.Report($"🟢 Çevrimdışı motor hazır ({health.Device.ToUpperInvariant()} • {health.ComputeType.ToUpperInvariant()}).");
                return (true, $"Hazır ({health.Device.ToUpperInvariant()})");
            }

            await Task.Delay(500, ct).ConfigureAwait(false);
        }

        Stop();
        return (false, "Çevrimdışı motor sağlık kontrolüne zamanında yanıt vermedi.");
    }

    public void Stop()
    {
        Process? toStop;
        lock (_processLock)
        {
            toStop = _process;
            _process = null;
        }

        if (toStop is null)
        {
            return;
        }

        try
        {
            if (!toStop.HasExited)
            {
                toStop.Kill(entireProcessTree: true);
                toStop.WaitForExit(3000);
            }
        }
        catch
        {
            // Best-effort process cleanup.
        }
        finally
        {
            toStop.Dispose();
        }
    }

    public (bool Success, string Message) Uninstall(OfflineModelSpec? model = null)
    {
        OfflineModelSpec spec = model ?? OfflineModelCatalog.DefaultModel;
        Stop();

        string modelDir = GetModelDirectory(spec);
        try
        {
            if (Directory.Exists(modelDir))
            {
                Directory.Delete(modelDir, recursive: true);
            }

            if (Directory.Exists(ModelsRootDirectory) &&
                !Directory.EnumerateFileSystemEntries(ModelsRootDirectory).Any())
            {
                Directory.Delete(ModelsRootDirectory, recursive: true);
                if (Directory.Exists(RuntimeDirectory))
                {
                    Directory.Delete(RuntimeDirectory, recursive: true);
                }
            }

            return (true, "Çevrimdışı motor ve model dosyaları kaldırıldı.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (false, $"Kaldırma sırasında hata oluştu: {ex.Message}");
        }
    }

    private async Task InstallRuntimeAsync(IProgress<string>? status, CancellationToken ct)
    {
        Directory.CreateDirectory(RuntimeDirectory);
        string zipPath = Path.Combine(_baseDirectory, "python-embed.zip");
        string getPipPath = Path.Combine(RuntimeDirectory, "get-pip.py");

        status?.Report("⬇️ İzole Python 3.11 çalışma zamanı indiriliyor (~10 MB)...");
        await DownloadFileAtomicallyAsync(EmbeddablePythonUrl, zipPath, null, "python-embed.zip", ct).ConfigureAwait(false);

        try
        {
            status?.Report("📦 Python çalışma zamanı açılıyor...");
            using (var archive = ZipFile.OpenRead(zipPath))
            {
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name) &&
                        (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\')))
                    {
                        continue;
                    }

                    string dest = PatchFileSystem.ResolveSafePath(RuntimeDirectory, entry.FullName);
                    string? parent = Path.GetDirectoryName(dest);
                    if (!string.IsNullOrEmpty(parent))
                    {
                        Directory.CreateDirectory(parent);
                    }

                    entry.ExtractToFile(dest, overwrite: true);
                }
            }
        }
        finally
        {
            if (File.Exists(zipPath))
            {
                try { File.Delete(zipPath); } catch { }
            }
        }

        string pthPath = Path.Combine(RuntimeDirectory, "python311._pth");
        if (File.Exists(pthPath))
        {
            string pth = await File.ReadAllTextAsync(pthPath, ct).ConfigureAwait(false);
            if (pth.Contains("#import site", StringComparison.Ordinal))
            {
                pth = pth.Replace("#import site", "import site", StringComparison.Ordinal);
                await File.WriteAllTextAsync(pthPath, pth, ct).ConfigureAwait(false);
            }
        }

        status?.Report("⬇️ pip paket yöneticisi kuruluyor...");
        await DownloadFileAtomicallyAsync(GetPipUrl, getPipPath, null, "get-pip.py", ct).ConfigureAwait(false);
        await RunPythonAsync("get-pip.py --no-warn-script-location", ct).ConfigureAwait(false);
        if (File.Exists(getPipPath))
        {
            try { File.Delete(getPipPath); } catch { }
        }

        status?.Report("⬇️ CTranslate2 + SentencePiece kuruluyor (ilk seferde ~1-2 dk sürebilir)...");
        await RunPythonAsync("-m pip install --no-warn-script-location ctranslate2 sentencepiece", ct).ConfigureAwait(false);
    }

    private async Task RunPythonAsync(string arguments, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = PythonExePath,
            Arguments = arguments,
            WorkingDirectory = RuntimeDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };

        using var proc = new Process { StartInfo = psi };
        if (!proc.Start())
        {
            throw new InvalidOperationException("Python kurulum süreci başlatılamadı.");
        }

        Task<string> stdErrTask = proc.StandardError.ReadToEndAsync(ct);
        Task<string> stdOutTask = proc.StandardOutput.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        string stderr = await stdErrTask.ConfigureAwait(false);
        _ = await stdOutTask.ConfigureAwait(false);

        if (proc.ExitCode != 0)
        {
            throw new InvalidOperationException($"Python komutu hata verdi (kod {proc.ExitCode}): {stderr}".Trim());
        }
    }

    private async Task DownloadFileAtomicallyAsync(
        string url,
        string destinationPath,
        IProgress<string>? status,
        string displayName,
        CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"Only HTTPS download URLs are permitted: '{url}'.", nameof(url));
        }

        string tempPath = destinationPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using var response = await _httpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            long? totalBytes = response.Content.Headers.ContentLength;
            await using (Stream netStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                byte[] buffer = new byte[81920];
                long downloaded = 0;
                int lastReportedPercent = -10;
                int read;
                while ((read = await netStream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    downloaded += read;

                    if (status is not null && totalBytes is > 0)
                    {
                        int pct = (int)(downloaded * 100L / totalBytes.Value);
                        if (pct >= lastReportedPercent + 10)
                        {
                            lastReportedPercent = pct;
                            double mbDone = downloaded / (1024.0 * 1024.0);
                            double mbTotal = totalBytes.Value / (1024.0 * 1024.0);
                            status.Report($"⬇️ {displayName}: %{pct} ({mbDone:F1} / {mbTotal:F1} MB)");
                        }
                    }
                }
            }

            File.Move(tempPath, destinationPath, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }

            throw;
        }
    }

    private static string? LocateServerScript()
    {
        string direct = Path.Combine(AppContext.BaseDirectory, "tools", "ctranslate2-sidecar", "server.py");
        if (File.Exists(direct))
        {
            return direct;
        }

        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 6 && !string.IsNullOrEmpty(dir); i++)
        {
            string candidate = Path.Combine(dir, "tools", "ctranslate2-sidecar", "server.py");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = Path.GetDirectoryName(dir);
        }

        return null;
    }
}
