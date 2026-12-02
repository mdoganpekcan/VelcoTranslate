using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using VelcoTranslate.Core.Patching;
using VelcoTranslate.Core.Patching.Fonts;
using VelcoTranslate.Core.Patching.Models;
using VelcoTranslate.Core.Patching.Unity;
using VelcoTranslate.Core.Translation;

namespace VelcoTranslate.App.Views;

public partial class PatcherView : UserControl
{
    private const int MaxLogLength = 60_000;
    private static readonly SolidColorBrush SelectedPathBrush = CreateFrozenBrush("#ECEFF4");
    private static readonly SolidColorBrush FontReadyBrush = CreateFrozenBrush("#00E676");
    private static readonly SolidColorBrush FontWarningBrush = CreateFrozenBrush("#FFD600");
    private static readonly SolidColorBrush FontInfoBrush = CreateFrozenBrush("#00E5FF");

    private readonly GamePatchOrchestrator _orchestrator = new();
    private readonly UnityBepInExInstaller _unityInstaller = new();
    private readonly CTranslate2SidecarManager _sidecarManager = new();
    private TranslationManager? _translationManager;

    private string? _selectedGameDirectory;
    private readonly List<string> _manualRelativeFiles = new();
    private GameAnalysisResult? _lastAnalysis;
    private CancellationTokenSource? _patchCts;
    private bool _isBusy;
    private bool _isAnalyzing;
    private bool _isUpdatingProviderUi;
    private int _analysisVersion;
    private int _activePatchRunId;
    private IReadOnlyList<string> _availablePatchLocalModels = Array.Empty<string>();
    private string _lastValidPatchLocalModel = "translategemma:4b";

    public event Action? SwitchToLiveOverlayRequested;
    public event Action<string, string, bool>? GameAnalyzed;

    public async Task LoadGameDirectoryAsync(string directory)
    {
        if (_isBusy || string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return;
        }

        _manualRelativeFiles.Clear();
        UpdateManualFilesUi();
        await AnalyzeSelectedDirectoryAsync(directory);
    }

    public PatcherView()
    {
        InitializeComponent();
        UpdateActionButtonsState();
    }

    public void Initialize(TranslationManager translationManager)
    {
        ArgumentNullException.ThrowIfNull(translationManager);
        if (_translationManager is not null)
        {
            _translationManager.GeminiProvider.QuotaUpdated -= OnGeminiQuotaUpdated;
        }

        _translationManager = translationManager;
        _translationManager.GeminiProvider.QuotaUpdated += OnGeminiQuotaUpdated;

        _isUpdatingProviderUi = true;
        try
        {
            CmbPatchGeminiModel.ItemsSource = GeminiTranslationProvider.GetDefaultFallbackModels();
            var geminiModels = CmbPatchGeminiModel.ItemsSource as IEnumerable<GeminiModelItem>;
            CmbPatchGeminiModel.SelectedItem = geminiModels?.FirstOrDefault(m =>
                string.Equals(m.ModelId, _translationManager.GeminiProvider.ModelName, StringComparison.OrdinalIgnoreCase))
                ?? geminiModels?.FirstOrDefault();

            PwdPatchGeminiKey.Password = _translationManager.GeminiProvider.ApiKey ?? string.Empty;
            PwdPatchDeepLKey.Password = _translationManager.DeepLProvider.ApiKey ?? string.Empty;
            TxtPatchLlmUrl.Text = string.IsNullOrWhiteSpace(_translationManager.OpenAiProvider.BaseUrl)
                ? OpenAiCompatibleTranslationProvider.GetPresetBaseUrl(LocalLlmPreset.Ollama)
                : _translationManager.OpenAiProvider.BaseUrl;
            CmbPatchLlmModel.Text = string.IsNullOrWhiteSpace(_translationManager.OpenAiProvider.Model)
                ? "translategemma:4b"
                : _translationManager.OpenAiProvider.Model;

            SelectProviderInUi(_translationManager.PrimaryProvider);
        }
        finally
        {
            _isUpdatingProviderUi = false;
        }

        CmbOfflineModel.ItemsSource = OfflineModelCatalog.All;
        CmbOfflineModel.SelectedItem = OfflineModelCatalog.DefaultModel;
        RefreshProviderPanelsVisibility();
        RefreshOfflineEngineUi();
        RefreshGeminiQuotaUi();

        UpdateActionButtonsState();
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (_isBusy)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } droppedPaths &&
            (Directory.Exists(droppedPaths[0]) || File.Exists(droppedPaths[0])))
        {
            e.Effects = DragDropEffects.Copy;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }

        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (_isBusy)
        {
            return;
        }

        try
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop) ||
                e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } droppedPaths)
            {
                return;
            }

            string firstPath = droppedPaths[0];
            if (Directory.Exists(firstPath))
            {
                _manualRelativeFiles.Clear();
                UpdateManualFilesUi();
                await AnalyzeSelectedDirectoryAsync(firstPath);
                return;
            }

            if (File.Exists(firstPath))
            {
                string? parentDir = Path.GetDirectoryName(firstPath);
                if (string.IsNullOrWhiteSpace(parentDir) || !Directory.Exists(parentDir))
                {
                    return;
                }

                string targetDirectory = string.IsNullOrWhiteSpace(_selectedGameDirectory) || !Directory.Exists(_selectedGameDirectory)
                    ? parentDir
                    : _selectedGameDirectory;

                if (!IsPathInsideDirectory(targetDirectory, firstPath))
                {
                    targetDirectory = parentDir;
                }

                SetManualFilesForDirectory(targetDirectory, droppedPaths.Where(File.Exists));
                await AnalyzeSelectedDirectoryAsync(targetDirectory);
            }
        }
        catch (Exception ex)
        {
            AppendLog($"❌ Sürükle-bırak işlenirken hata oluştu: {ex.Message}");
        }
    }

    private async void OnSelectFolderClicked(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        try
        {
            var dialog = new OpenFolderDialog
            {
                Title = "Oyun Klasörünü Seçin"
            };

            if (!string.IsNullOrWhiteSpace(_selectedGameDirectory) && Directory.Exists(_selectedGameDirectory))
            {
                dialog.InitialDirectory = _selectedGameDirectory;
            }

            if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
            {
                _manualRelativeFiles.Clear();
                UpdateManualFilesUi();
                await AnalyzeSelectedDirectoryAsync(dialog.FolderName);
            }
        }
        catch (Exception ex)
        {
            AppendLog($"❌ Klasör seçilirken hata oluştu: {ex.Message}");
        }
    }

    private async void OnSelectManualFilesClicked(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        try
        {
            var dialog = new OpenFileDialog
            {
                Title = "Çevrilecek Dil Dosyalarını Seçin",
                Multiselect = true,
                Filter = "Desteklenen Dil Dosyaları (*.json;*.txt;*.csv;*.po;*.xml;*.fbz;*.pak;*.int;*.locres)|*.json;*.txt;*.csv;*.po;*.xml;*.fbz;*.pak;*.int;*.locres|Tüm Dosyalar (*.*)|*.*"
            };

            if (!string.IsNullOrWhiteSpace(_selectedGameDirectory) && Directory.Exists(_selectedGameDirectory))
            {
                dialog.InitialDirectory = _selectedGameDirectory;
            }

            if (dialog.ShowDialog() != true || dialog.FileNames.Length == 0)
            {
                return;
            }

            string? firstParentDir = Path.GetDirectoryName(dialog.FileNames[0]);
            if (string.IsNullOrWhiteSpace(firstParentDir))
            {
                return;
            }

            string targetDirectory = !string.IsNullOrWhiteSpace(_selectedGameDirectory) && Directory.Exists(_selectedGameDirectory)
                ? _selectedGameDirectory
                : firstParentDir;

            // If none of the picked files live inside the currently selected game folder, switch to the picked file's folder.
            bool anyInsideCurrent = dialog.FileNames.Any(f => IsPathInsideDirectory(targetDirectory, f));
            if (!anyInsideCurrent)
            {
                targetDirectory = firstParentDir;
            }

            bool directoryChanged = !string.Equals(_selectedGameDirectory, targetDirectory, StringComparison.OrdinalIgnoreCase);
            SetManualFilesForDirectory(targetDirectory, dialog.FileNames);

            if (directoryChanged || _lastAnalysis is null)
            {
                await AnalyzeSelectedDirectoryAsync(targetDirectory);
            }
            else
            {
                ApplyAnalysisToUi(_lastAnalysis);
                UpdateActionButtonsState();
            }
        }
        catch (Exception ex)
        {
            AppendLog($"❌ Manuel dosya seçilirken hata oluştu: {ex.Message}");
        }
    }

    private void OnClearManualFilesClicked(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        _manualRelativeFiles.Clear();
        UpdateManualFilesUi();

        if (_lastAnalysis is not null)
        {
            ApplyAnalysisToUi(_lastAnalysis);
        }

        UpdateActionButtonsState();
    }

    private void OnSwitchToLiveOverlayClicked(object sender, RoutedEventArgs e)
    {
        SwitchToLiveOverlayRequested?.Invoke();
    }

    private async void OnInstallUnityModClicked(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _isAnalyzing || string.IsNullOrWhiteSpace(_selectedGameDirectory))
        {
            return;
        }

        if (_lastAnalysis?.AntiCheat.IsDetected == true)
        {
            AppendLog("🛡️ Anti-Cheat tespit edildiği için BepInEx + XUnity kurulumu engellendi.");
            return;
        }

        if (_lastAnalysis?.UnityInfo is not { IsUnityGame: true } unityInfo ||
            unityInfo.Backend == UnityScriptingBackend.Unknown ||
            unityInfo.Architecture == UnityArchitecture.Unknown)
        {
            return;
        }

        string gameDir = _selectedGameDirectory;
        _isBusy = true;
        _patchCts = new CancellationTokenSource();
        CancellationToken ct = _patchCts.Token;
        bool installFinished = false;
        UpdateActionButtonsState();
        TxtProgressPhase.Text = "BepInEx + XUnity kuruluyor...";
        AppendLog($"⚙️ Unity BepInEx + XUnity.AutoTranslator kurulumu başlatıldı: {gameDir}");

        var progress = new Progress<string>(message =>
        {
            if (installFinished || ct.IsCancellationRequested || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(message))
            {
                AppendLog($"⚙️ {message}");
            }
        });

        try
        {
            bool enableTurkishFallbackFont = ChkUnityFallbackFont.IsChecked == true;
            UnityInstallResult result = await Task.Run(
                () => _unityInstaller.InstallAsync(
                    gameDir,
                    targetLang: "tr",
                    sourceLang: "en",
                    status: progress,
                    ct: ct,
                    enableTurkishFallbackFont: enableTurkishFallbackFont),
                ct);

            installFinished = true;

            if (result.BlockedByAntiCheat)
            {
                TxtProgressPhase.Text = "Anti-Cheat Engeli";
                AppendLog($"🛡️ Kurulum güvenlik nedeniyle engellendi: {result.Message}");
            }
            else if (result.Success)
            {
                TxtProgressPhase.Text = "Kurulum Tamamlandı";
                AppendLog($"✅ BepInEx + XUnity.AutoTranslator başarıyla kuruldu! ({result.ExtractedFileCount:N0} dosya çıkarıldı). Oyunu başlattığınızda metinler otomatik olarak Türkçeye çevrilecektir.");
            }
            else
            {
                TxtProgressPhase.Text = "Kurulum Hatası";
                AppendLog($"❌ BepInEx + XUnity kurulumu başarısız: {result.Message}");
            }
        }
        catch (OperationCanceledException)
        {
            installFinished = true;
            TxtProgressPhase.Text = "İptal Edildi";
            AppendLog("⏹ BepInEx + XUnity kurulumu iptal edildi. Değişiklikler geri alındı.");
        }
        catch (Exception ex)
        {
            installFinished = true;
            TxtProgressPhase.Text = "Kurulum Hatası";
            AppendLog($"❌ BepInEx + XUnity kurulumu sırasında beklenmeyen hata: {ex.Message}");
        }
        finally
        {
            installFinished = true;

            CancellationTokenSource? cts = _patchCts;
            _patchCts = null;
            cts?.Dispose();

            _isBusy = false;
            UpdateActionButtonsState();

            if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished &&
                !string.IsNullOrWhiteSpace(_selectedGameDirectory) && Directory.Exists(_selectedGameDirectory))
            {
                await AnalyzeSelectedDirectoryAsync(_selectedGameDirectory, logSummary: false);
            }
        }
    }

    private async void OnUninstallUnityModClicked(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _isAnalyzing || string.IsNullOrWhiteSpace(_selectedGameDirectory))
        {
            return;
        }

        if (_lastAnalysis?.UnityInfo?.HasVelcoInstallManifest != true)
        {
            return;
        }

        MessageBoxResult confirm = MessageBox.Show(
            "VelcoTranslate tarafından kurulan BepInEx ve XUnity.AutoTranslator dosyaları kaldırılacak. Devam etmek istiyor musunuz?",
            "BepInEx + XUnity Kaldır",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        string gameDir = _selectedGameDirectory;
        _isBusy = true;
        UpdateActionButtonsState();
        TxtProgressPhase.Text = "BepInEx + XUnity kaldırılıyor...";
        AppendLog($"🗑️ BepInEx + XUnity kaldırılıyor: {gameDir}");

        try
        {
            UnityUninstallResult result = await Task.Run(() => _unityInstaller.Uninstall(gameDir));
            if (result.Success)
            {
                TxtProgressPhase.Text = "Kaldırma Tamamlandı";
                AppendLog($"✅ BepInEx + XUnity kaldırıldı! ({result.RemovedFileCount:N0} dosya silindi).");
            }
            else
            {
                TxtProgressPhase.Text = "Kaldırma Hatası";
                AppendLog($"❌ BepInEx + XUnity kaldırılamadı: {result.Message}");
            }
        }
        catch (Exception ex)
        {
            TxtProgressPhase.Text = "Kaldırma Hatası";
            AppendLog($"❌ BepInEx + XUnity kaldırılırken hata oluştu: {ex.Message}");
        }
        finally
        {
            _isBusy = false;
            UpdateActionButtonsState();

            if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished &&
                !string.IsNullOrWhiteSpace(_selectedGameDirectory) && Directory.Exists(_selectedGameDirectory))
            {
                await AnalyzeSelectedDirectoryAsync(_selectedGameDirectory, logSummary: false);
            }
        }
    }

    private async void OnApplyPatchClicked(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _isAnalyzing || string.IsNullOrWhiteSpace(_selectedGameDirectory))
        {
            return;
        }

        if (_lastAnalysis?.AntiCheat.IsDetected == true)
        {
            AppendLog("🛡️ Anti-Cheat tespit edildiği için statik yama engellendi.");
            return;
        }

        SyncProviderSubPanelInputs();
        ITranslationProvider? provider = GetSelectedProvider()
            ?? _translationManager?.PrimaryProvider;
        if (provider is null)
        {
            AppendLog("❌ Çeviri sağlayıcısı seçilmedi. Lütfen bir sağlayıcı seçin.");
            return;
        }

        var options = new PatchOptions(
            SourceLanguage: "en",
            TargetLanguage: "tr",
            ApplyTurkishPostEdit: ChkTurkishPostEdit.IsChecked == true,
            ApplyAsciiFallback: ChkAsciiFallback.IsChecked == true,
            PatchMissingTurkishFonts: ChkPatchMissingFonts.IsChecked == true);

        IReadOnlyList<string>? manualFilesSnapshot = _manualRelativeFiles.Count > 0
            ? _manualRelativeFiles.ToArray()
            : null;

        bool autoStartedSidecar = false;
        OfflineModelSpec? offlineModel = CmbOfflineModel.SelectedItem as OfflineModelSpec ?? OfflineModelCatalog.DefaultModel;

        if (provider is LocalSidecarTranslationProvider sidecarProvider)
        {
            SidecarEngineStatus sidecarStatus = _sidecarManager.GetStatus(offlineModel);
            if (!sidecarStatus.IsRuntimeInstalled || !sidecarStatus.IsModelInstalled)
            {
                AppendLog("⚠️ Çevrimdışı CTranslate2 motoru henüz kurulu değil. Lütfen önce '⬇️ Çevrimdışı Motoru Kur' butonuna basın.");
                return;
            }

            if (!sidecarStatus.IsRunning)
            {
                _isBusy = true;
                _patchCts = new CancellationTokenSource();
                UpdateActionButtonsState();
                ResetProgressUi("Çevrimdışı motor başlatılıyor...");

                var startupProgress = new Progress<string>(msg =>
                {
                    if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
                    {
                        AppendLog(msg);
                    }
                });

                try
                {
                    (bool started, string startMsg) = await _sidecarManager.StartAsync(
                        offlineModel,
                        sidecarProvider,
                        port: 5000,
                        status: startupProgress,
                        ct: _patchCts.Token);

                    if (!started)
                    {
                        AppendLog($"❌ Çevrimdışı motor başlatılamadı: {startMsg}");
                        return;
                    }

                    autoStartedSidecar = true;
                }
                catch (OperationCanceledException)
                {
                    AppendLog("⏹ Çevrimdışı motor başlatma işlemi iptal edildi.");
                    return;
                }
                finally
                {
                    if (!autoStartedSidecar)
                    {
                        CancellationTokenSource? startCts = _patchCts;
                        _patchCts = null;
                        startCts?.Dispose();
                        _isBusy = false;
                        UpdateActionButtonsState();
                        RefreshOfflineEngineUi();
                    }
                }
            }
        }

        _isBusy = true;
        _patchCts ??= new CancellationTokenSource();
        int runId = ++_activePatchRunId;
        ResetProgressUi("Başlatılıyor...");
        UpdateActionButtonsState();
        RefreshOfflineEngineUi();

        AppendLog($"🚀 Yama başlatıldı: {_selectedGameDirectory}");
        AppendLog($"🌐 Sağlayıcı: {provider.Name} | Türkçe Düzeltme: {(options.ApplyTurkishPostEdit ? "Açık" : "Kapalı")} | Eski Font: {(options.ApplyAsciiFallback ? "Açık" : "Kapalı")}");

        var progress = new Progress<PatchProgress>(p => OnPatchProgressReported(runId, p));

        try
        {
            PatchRunResult result = await _orchestrator.ApplyPatchAsync(
                _selectedGameDirectory,
                provider,
                options,
                glossary: _translationManager?.Glossary,
                manualFiles: manualFilesSnapshot,
                customCacheDbPath: null,
                progress: progress,
                ct: _patchCts.Token);

            // Invalidate runId so late queued Dispatcher progress callbacks cannot overwrite final UI state.
            _activePatchRunId++;

            int totalHandled = Math.Max(
                result.InjectedCount,
                result.TranslatedCount + result.CachedCount + result.FallbackCount);

            TxtStatTotal.Text = totalHandled.ToString("N0");
            TxtStatCached.Text = result.CachedCount.ToString("N0");
            TxtStatTranslated.Text = result.TranslatedCount.ToString("N0");
            TxtStatFallback.Text = result.FallbackCount.ToString("N0");

            if (result.BlockedByAntiCheat)
            {
                TxtProgressPhase.Text = "Anti-Cheat Engeli";
                AppendLog($"🛡️ {result.Message}");
            }
            else if (result.Success)
            {
                PrgPatch.Value = 100;
                TxtProgressPercent.Text = "%100";
                TxtProgressPhase.Text = "Tamamlandı";
                AppendLog($"✅ Yama başarıyla uygulandı! {result.InjectedCount:N0} metin işlendi (Çevrilen: {result.TranslatedCount:N0}, Önbellek: {result.CachedCount:N0}, Korunan: {result.FallbackCount:N0}).");
                if (result.PatchedFontCount > 0)
                {
                    AppendLog($"🔤 {result.PatchedFontCount} eksik Türkçe font yedeklenerek güncellendi.");
                }
            }
            else
            {
                TxtProgressPhase.Text = "Tamamlanamadı";
                AppendLog($"❌ Yama uygulanamadı: {result.Message}");
            }
        }
        catch (OperationCanceledException)
        {
            _activePatchRunId++;
            TxtProgressPhase.Text = "İptal Edildi";
            AppendLog("⏹ İşlem kullanıcı tarafından iptal edildi. Oyun dosyaları değiştirilmedi.");
        }
        catch (Exception ex)
        {
            _activePatchRunId++;
            TxtProgressPhase.Text = "Hata";
            AppendLog($"❌ Beklenmeyen hata: {ex.Message}");
        }
        finally
        {
            CancellationTokenSource? cts = _patchCts;
            _patchCts = null;
            cts?.Dispose();

            _isBusy = false;
            if (autoStartedSidecar)
            {
                _sidecarManager.Stop();
                if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
                {
                    AppendLog("🧹 Çevrimdışı motor durduruldu (RAM serbest bırakıldı).");
                }
            }

            UpdateActionButtonsState();
            RefreshOfflineEngineUi();

            if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished &&
                !string.IsNullOrWhiteSpace(_selectedGameDirectory) && Directory.Exists(_selectedGameDirectory))
            {
                await AnalyzeSelectedDirectoryAsync(_selectedGameDirectory, logSummary: false);
            }
        }
    }

    private void OnCancelPatchClicked(object sender, RoutedEventArgs e)
    {
        CancellationTokenSource? cts = _patchCts;
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
            BtnCancelPatch.IsEnabled = false;
            TxtProgressPhase.Text = "İptal ediliyor...";
            AppendLog("⏹ İptal isteği gönderildi...");
        }
        catch (ObjectDisposedException)
        {
            // Already completed and disposed.
        }
    }

    private async void OnRestoreBackupClicked(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _isAnalyzing || string.IsNullOrWhiteSpace(_selectedGameDirectory))
        {
            return;
        }

        MessageBoxResult confirm = MessageBox.Show(
            "Yedeklenen orijinal oyun dosyaları geri yüklenecek ve uygulanan Türkçe yama kaldırılacak. Devam etmek istiyor musunuz?",
            "Orijinale Dön / Yamayı Kaldır",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        string gameDir = _selectedGameDirectory;
        _isBusy = true;
        UpdateActionButtonsState();
        TxtProgressPhase.Text = "Geri yükleniyor...";
        AppendLog($"↩️ Orijinal dosyalar geri yükleniyor: {gameDir}");

        try
        {
            RestoreResult result = await Task.Run(() => _orchestrator.RestoreGame(gameDir));
            if (result.Success)
            {
                TxtProgressPhase.Text = "Geri Yükleme Tamamlandı";
                AppendLog($"✅ Geri yükleme tamamlandı! {result.RestoredCount} dosya orijinal haline döndürüldü.");
            }
            else
            {
                TxtProgressPhase.Text = "Geri Yükleme Hatası";
                AppendLog($"❌ Geri yükleme başarısız: {result.ErrorMessage ?? "Bilinmeyen hata."}");
            }
        }
        catch (Exception ex)
        {
            TxtProgressPhase.Text = "Geri Yükleme Hatası";
            AppendLog($"❌ Geri yükleme sırasında hata oluştu: {ex.Message}");
        }
        finally
        {
            _isBusy = false;
            UpdateActionButtonsState();

            if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished &&
                !string.IsNullOrWhiteSpace(_selectedGameDirectory) && Directory.Exists(_selectedGameDirectory))
            {
                await AnalyzeSelectedDirectoryAsync(_selectedGameDirectory, logSummary: false);
            }
        }
    }

    private void OnClearCacheClicked(object sender, RoutedEventArgs e)
    {
        if (_isBusy || string.IsNullOrWhiteSpace(_selectedGameDirectory))
        {
            return;
        }

        try
        {
            string dbPath = SqlitePatchCache.GetDefaultDatabasePath(_selectedGameDirectory);
            DeleteFileIfExists(dbPath);
            DeleteFileIfExists(dbPath + "-wal");
            DeleteFileIfExists(dbPath + "-shm");
            AppendLog("🧹 Bu oyun için yama önbelleği temizlendi.");
        }
        catch (Exception ex)
        {
            AppendLog($"❌ Önbellek temizlenirken hata oluştu: {ex.Message}");
        }
    }

    private static void DeleteFileIfExists(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    public void CancelActivePatch()
    {
        CancellationTokenSource? cts = _patchCts;
        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed in finally block.
            }
        }

        _sidecarManager.Stop();
    }

    private async Task AnalyzeSelectedDirectoryAsync(string directory, bool logSummary = true)
    {
        int version = ++_analysisVersion;
        _selectedGameDirectory = directory;
        _lastAnalysis = null;
        _isAnalyzing = true;

        TxtGameDirectory.Text = directory;
        TxtGameDirectory.Foreground = SelectedPathBrush;
        DetectionInfoPanel.Visibility = Visibility.Visible;
        AntiCheatAlertPanel.Visibility = Visibility.Collapsed;
        UnityModPanel.Visibility = Visibility.Collapsed;
        BackupStatusBadge.Visibility = Visibility.Collapsed;
        TxtFontStatus.Visibility = Visibility.Collapsed;
        TxtDetectionStatus.Text = "🔍 Oyun klasörü analiz ediliyor...";
        TxtDetectionDetails.Text = "Anti-Cheat taraması ve dil dosyası algılama çalışıyor, lütfen bekleyin.";
        UpdateActionButtonsState();

        try
        {
            GameAnalysisResult analysis = await Task.Run(() => _orchestrator.AnalyzeGame(directory));
            if (version != _analysisVersion)
            {
                return;
            }

            _lastAnalysis = analysis;
            if (logSummary && analysis.FontAnalysis?.RecommendedMode == FontCompatibilityMode.BitmapLegacyAsciiRecommended)
            {
                ChkAsciiFallback.IsChecked = true;
            }

            ApplyAnalysisToUi(analysis);
            if (!analysis.AntiCheat.IsDetected &&
                (analysis.Detection.IsDetected || analysis.UnityInfo?.IsUnityGame == true))
            {
                GameAnalyzed?.Invoke(directory, analysis.Detection.EngineName, analysis.UnityInfo?.IsUnityGame == true);
            }

            if (logSummary)
            {
                if (analysis.AntiCheat.IsDetected)
                {
                    AppendLog($"🛡️ Anti-Cheat tespit edildi ({analysis.AntiCheat.MatchedSignature}). Statik yama devre dışı bırakıldı.");
                }
                else if (_manualRelativeFiles.Count > 0)
                {
                    AppendLog($"📄 Manuel dosya modu: {_manualRelativeFiles.Count} dosya seçildi.");
                }
                else if (analysis.Detection.IsDetected)
                {
                    AppendLog($"🔎 Motor algılandı: {analysis.Detection.EngineName} (~{analysis.Detection.EstimatedEntries:N0} satır, {analysis.Detection.TargetFiles.Count} dosya).");
                }
                else if (analysis.UnityInfo?.IsUnityGame == true)
                {
                    AppendLog("🎮 Unity oyunu algılandı. Otomatik çeviri için yukarıdaki 'BepInEx + XUnity Kur (Türkçe)' butonunu kullanabilirsiniz.");
                }
                else
                {
                    AppendLog("ℹ️ Desteklenen oyun dosyası otomatik bulunamadı. 'Manuel Dosya Seç' ile dosya gösterebilirsiniz.");
                }
            }
        }
        catch (Exception ex)
        {
            if (version != _analysisVersion)
            {
                return;
            }

            _lastAnalysis = null;
            UnityModPanel.Visibility = Visibility.Collapsed;
            TxtDetectionStatus.Text = "❌ Klasör analizi başarısız oldu.";
            TxtDetectionDetails.Text = ex.Message;
            AppendLog($"❌ Klasör analizi hatası: {ex.Message}");
        }
        finally
        {
            if (version == _analysisVersion)
            {
                _isAnalyzing = false;
                UpdateActionButtonsState();
            }
        }
    }

    private void ApplyAnalysisToUi(GameAnalysisResult analysis)
    {
        BackupStatusBadge.Visibility = analysis.HasActiveBackup ? Visibility.Visible : Visibility.Collapsed;

        if (analysis.AntiCheat.IsDetected)
        {
            DetectionInfoPanel.Visibility = Visibility.Collapsed;
            AntiCheatAlertPanel.Visibility = Visibility.Visible;
            UnityModPanel.Visibility = Visibility.Collapsed;
            TxtFontStatus.Visibility = Visibility.Collapsed;
            ChkPatchMissingFonts.IsChecked = false;
            string signature = string.IsNullOrWhiteSpace(analysis.AntiCheat.MatchedSignature)
                ? "Bilinmeyen imza"
                : analysis.AntiCheat.MatchedSignature;
            TxtAntiCheatDetails.Text =
                $"Tespit edilen koruma: {signature}. Hesap güvenliğiniz için statik dosya yaması devre dışı bırakıldı. Oyun dosyalarına dokunmadan çeviri yapmak için Canlı Altyazı Moduna geçebilirsiniz.";
            return;
        }

        AntiCheatAlertPanel.Visibility = Visibility.Collapsed;
        DetectionInfoPanel.Visibility = Visibility.Visible;
        UpdateDetectedFilesPreview(analysis);
        UpdateFontStatusUi(analysis);
        UpdateUnityModPanel(analysis);

        if (_manualRelativeFiles.Count > 0)
        {
            TxtDetectionStatus.Text = $"📄 Manuel Dosya Modu ({_manualRelativeFiles.Count} dosya seçili)";
            TxtDetectionDetails.Text = analysis.Detection.IsDetected
                ? $"Ayrıca otomatik algılanan motor: {analysis.Detection.EngineName}. Yama yalnızca seçtiğiniz manuel dosyalara uygulanacaktır."
                : "Yama, seçtiğiniz dil dosyalarına doğrudan uygulanacaktır.";
            return;
        }

        if (analysis.Detection.IsDetected)
        {
            TxtDetectionStatus.Text = $"✅ Algılanan Motor: {analysis.Detection.EngineName}";
            TxtDetectionDetails.Text =
                $"Tahmini satır sayısı: ~{analysis.Detection.EstimatedEntries:N0} | Hedef dosya: {analysis.Detection.TargetFiles.Count} | {analysis.Detection.Summary}";
        }
        else
        {
            TxtDetectionStatus.Text = "⚠️ Otomatik Desteklenen Dil Dosyası Bulunamadı";
            TxtDetectionDetails.Text = analysis.Detection.Summary.StartsWith("Unity", StringComparison.Ordinal)
                ? analysis.Detection.Summary
                : "Bu klasörde bilinen oyun motoru dil paketi bulunamadı. '📄 Manuel Dosya Seç' düğmesiyle .json, .txt, .csv, .po veya .xml dosyalarını manuel olarak seçebilirsiniz.";
        }
    }

    private void UpdateUnityModPanel(GameAnalysisResult analysis)
    {
        UnityGameInfo? unityInfo = analysis.UnityInfo;
        if (unityInfo is null || !unityInfo.IsUnityGame || analysis.AntiCheat.IsDetected)
        {
            UnityModPanel.Visibility = Visibility.Collapsed;
            return;
        }

        string backendLabel = unityInfo.Backend switch
        {
            UnityScriptingBackend.Mono => "Mono",
            UnityScriptingBackend.Il2Cpp => "IL2CPP",
            _ => "Bilinmeyen"
        };

        string archLabel = unityInfo.Architecture switch
        {
            UnityArchitecture.X64 => "x64",
            UnityArchitecture.X86 => "x86",
            _ => "Bilinmeyen"
        };

        TxtUnityRuntimeBadge.Text = $"🎮 Unity Oyunu ({backendLabel} • {archLabel})";

        if (unityInfo.IsBepInExInstalled && unityInfo.IsXUnityInstalled)
        {
            TxtUnityModStatus.Text = "✅ BepInEx + XUnity Kurulu (Türkçe Hazır)";
        }
        else if (unityInfo.IsBepInExInstalled)
        {
            TxtUnityModStatus.Text = "⚙️ BepInEx Kurulu — XUnity.AutoTranslator Eksik";
        }
        else
        {
            TxtUnityModStatus.Text = "📦 BepInEx + XUnity Kurulu Değil";
        }

        UnityModPanel.Visibility = Visibility.Visible;
    }

    private void UpdateDetectedFilesPreview(GameAnalysisResult analysis)
    {
        var files = analysis.Detection.IsDetected && _manualRelativeFiles.Count == 0
            ? analysis.Detection.TargetFiles
            : Array.Empty<string>();
        if (files.Count == 0)
        {
            TxtDetectedFiles.Text = string.Empty;
            TxtDetectedFiles.Visibility = Visibility.Collapsed;
            return;
        }

        string text = "Hedef dosyalar: " + string.Join(", ", files.Take(8));
        if (files.Count > 8)
        {
            text += $" (+{files.Count - 8} dosya daha)";
        }

        TxtDetectedFiles.Text = text;
        TxtDetectedFiles.Visibility = Visibility.Visible;
    }

    private void UpdateFontStatusUi(GameAnalysisResult analysis)
    {
        GameFontAnalysis? fontAnalysis = analysis.FontAnalysis;
        if (fontAnalysis is null)
        {
            TxtFontStatus.Visibility = Visibility.Collapsed;
            ChkPatchMissingFonts.IsChecked = false;
            return;
        }

        if (fontAnalysis.RecommendedMode != FontCompatibilityMode.VectorMissingTurkish)
        {
            ChkPatchMissingFonts.IsChecked = false;
        }

        switch (fontAnalysis.RecommendedMode)
        {
            case FontCompatibilityMode.VectorTurkishReady:
                TxtFontStatus.Text = "🔤 Fontlar Türkçe uyumlu (TTF/OTF tam destek)";
                TxtFontStatus.Foreground = FontReadyBrush;
                TxtFontStatus.Visibility = Visibility.Visible;
                break;
            case FontCompatibilityMode.VectorMissingTurkish:
                TxtFontStatus.Text = $"⚠️ {fontAnalysis.MissingTurkishFontCount} fontta Türkçe karakter eksik — 'Eksik Türkçe Fontları Düzelt' ile yedekli yamalanabilir";
                TxtFontStatus.Foreground = FontWarningBrush;
                TxtFontStatus.Visibility = Visibility.Visible;
                break;
            case FontCompatibilityMode.BitmapLegacyAsciiRecommended:
                TxtFontStatus.Text = "ℹ️ Eski tip bitmap font algılandı — Bozuk karakter olmaması için ASCII Modu otomatik açıldı";
                TxtFontStatus.Foreground = FontInfoBrush;
                TxtFontStatus.Visibility = Visibility.Visible;
                break;
            default:
                TxtFontStatus.Text = string.Empty;
                TxtFontStatus.Visibility = Visibility.Collapsed;
                break;
        }
    }

    private void SetManualFilesForDirectory(string baseDirectory, IEnumerable<string> filePaths)
    {
        _manualRelativeFiles.Clear();
        int skippedCount = 0;

        foreach (string file in filePaths)
        {
            if (IsPathInsideDirectory(baseDirectory, file))
            {
                string relativePath = Path.GetRelativePath(baseDirectory, file);
                if (!_manualRelativeFiles.Contains(relativePath, StringComparer.OrdinalIgnoreCase))
                {
                    _manualRelativeFiles.Add(relativePath);
                }
            }
            else
            {
                skippedCount++;
            }
        }

        if (skippedCount > 0)
        {
            AppendLog($"⚠️ Seçilen oyun klasörü dışındaki {skippedCount} dosya güvenlik nedeniyle atlandı.");
        }

        UpdateManualFilesUi();
    }

    private void UpdateManualFilesUi()
    {
        if (_manualRelativeFiles.Count > 0)
        {
            ManualFilesBar.Visibility = Visibility.Visible;
            TxtManualFilesSummary.Text = $"📄 {_manualRelativeFiles.Count} manuel dosya seçildi";
        }
        else
        {
            ManualFilesBar.Visibility = Visibility.Collapsed;
            TxtManualFilesSummary.Text = string.Empty;
        }
    }

    private void OnPatchProgressReported(int runId, PatchProgress progress)
    {
        if (runId != _activePatchRunId)
        {
            return;
        }

        TxtProgressPhase.Text = LocalizePhase(progress.CurrentPhase);

        if (progress.Total > 0)
        {
            double percent = Math.Clamp((double)progress.Completed / progress.Total * 100.0, 0.0, 100.0);
            PrgPatch.Value = percent;
            TxtProgressPercent.Text = $"%{percent:F0}";
        }

        TxtStatTotal.Text = progress.Total.ToString("N0");
        TxtStatCached.Text = progress.CachedHits.ToString("N0");
        TxtStatFallback.Text = progress.FallbackCount.ToString("N0");

        if (progress.CurrentPhase is "Cache" or "Translating" or "Completed")
        {
            int newlyTranslated = Math.Max(0, progress.Completed - progress.CachedHits - progress.FallbackCount);
            TxtStatTranslated.Text = newlyTranslated.ToString("N0");
        }

        if (!string.IsNullOrWhiteSpace(progress.LogMessage))
        {
            AppendLog(progress.LogMessage);
        }
    }

    private void ResetProgressUi(string phaseText)
    {
        PrgPatch.Value = 0;
        TxtProgressPercent.Text = "%0";
        TxtProgressPhase.Text = phaseText;
        TxtStatTotal.Text = "0";
        TxtStatCached.Text = "0";
        TxtStatTranslated.Text = "0";
        TxtStatFallback.Text = "0";
    }

    private void UpdateActionButtonsState()
    {
        bool hasDirectory = !string.IsNullOrWhiteSpace(_selectedGameDirectory) && Directory.Exists(_selectedGameDirectory);
        bool blockedByAntiCheat = _lastAnalysis?.AntiCheat.IsDetected == true;
        bool hasTargets = _lastAnalysis?.Detection.IsDetected == true || _manualRelativeFiles.Count > 0;
        bool hasActiveBackup = _lastAnalysis?.HasActiveBackup == true;
        bool isUnityAllowed = _lastAnalysis?.UnityInfo?.IsUnityGame == true && !blockedByAntiCheat;
        bool isUnityInstallSupported = isUnityAllowed
            && _lastAnalysis?.UnityInfo?.Backend != UnityScriptingBackend.Unknown
            && _lastAnalysis?.UnityInfo?.Architecture != UnityArchitecture.Unknown;
        bool hasUnityManifest = _lastAnalysis?.UnityInfo?.HasVelcoInstallManifest == true;
        bool canPatchMissingFonts = !blockedByAntiCheat
            && _lastAnalysis?.FontAnalysis?.RecommendedMode == FontCompatibilityMode.VectorMissingTurkish;

        BtnSelectFolder.IsEnabled = !_isBusy;
        BtnSelectManualFiles.IsEnabled = !_isBusy;
        BtnClearManualFiles.IsEnabled = !_isBusy;
        if (RbPatchGemini is not null) RbPatchGemini.IsEnabled = !_isBusy;
        if (RbPatchLocalLlm is not null) RbPatchLocalLlm.IsEnabled = !_isBusy;
        if (RbPatchOfflineSidecar is not null) RbPatchOfflineSidecar.IsEnabled = !_isBusy;
        if (RbPatchDeepL is not null) RbPatchDeepL.IsEnabled = !_isBusy;
        if (RbPatchGoogleWeb is not null) RbPatchGoogleWeb.IsEnabled = !_isBusy;
        ChkTurkishPostEdit.IsEnabled = !_isBusy;
        ChkAsciiFallback.IsEnabled = !_isBusy;
        ChkPatchMissingFonts.IsEnabled = !_isBusy && !_isAnalyzing && canPatchMissingFonts;
        ChkPatchMissingFonts.Content = _lastAnalysis?.FontAnalysis?.RecommendedMode switch
        {
            FontCompatibilityMode.VectorMissingTurkish =>
                $"🔤 Eksik Türkçe Fontları Düzelt ({_lastAnalysis.FontAnalysis.MissingTurkishFontCount} font — Yedekli)",
            FontCompatibilityMode.VectorTurkishReady =>
                "🔤 Eksik Türkçe Fontları Düzelt (Fontlar zaten Türkçe uyumlu)",
            _ => "🔤 Eksik Türkçe Fontları Düzelt (Bu oyunda açık TTF/OTF font yok)"
        };
        ChkUnityFallbackFont.IsEnabled = !_isBusy;

        BtnApplyPatch.IsEnabled = !_isBusy && !_isAnalyzing && hasDirectory && !blockedByAntiCheat && hasTargets;
        BtnCancelPatch.IsEnabled = _isBusy && _patchCts is not null;
        BtnRestoreBackup.IsEnabled = !_isBusy && !_isAnalyzing && hasDirectory && hasActiveBackup;
        BtnClearCache.IsEnabled = !_isBusy && hasDirectory;
        BtnInstallUnityMod.IsEnabled = !_isBusy && !_isAnalyzing && hasDirectory && isUnityInstallSupported;
        BtnUninstallUnityMod.IsEnabled = !_isBusy && !_isAnalyzing && hasDirectory && isUnityAllowed && hasUnityManifest;

        OfflineModelSpec? selectedModel = CmbOfflineModel?.SelectedItem as OfflineModelSpec ?? OfflineModelCatalog.DefaultModel;
        SidecarEngineStatus offlineStatus = _sidecarManager.GetStatus(selectedModel);
        if (CmbOfflineModel is not null)
        {
            CmbOfflineModel.IsEnabled = !_isBusy;
        }
        if (BtnInstallOfflineEngine is not null)
        {
            BtnInstallOfflineEngine.IsEnabled = !_isBusy;
        }
        if (BtnUninstallOfflineEngine is not null)
        {
            BtnUninstallOfflineEngine.IsEnabled = !_isBusy && (offlineStatus.IsRuntimeInstalled || offlineStatus.IsModelInstalled);
        }
    }

    private ITranslationProvider? GetSelectedProvider()
    {
        if (_translationManager is null) return null;

        if (RbPatchLocalLlm?.IsChecked == true) return _translationManager.OpenAiProvider;
        if (RbPatchOfflineSidecar?.IsChecked == true) return _translationManager.SidecarProvider;
        if (RbPatchDeepL?.IsChecked == true) return _translationManager.DeepLProvider;
        if (RbPatchGoogleWeb?.IsChecked == true)
        {
            return _translationManager.AvailableProviders
                .FirstOrDefault(p => p is GoogleWebTranslationProvider)
                ?? _translationManager.FallbackProvider;
        }

        return _translationManager.GeminiProvider;
    }

    private void SelectProviderInUi(ITranslationProvider? provider)
    {
        if (provider is OpenAiCompatibleTranslationProvider)
        {
            if (RbPatchLocalLlm is not null) RbPatchLocalLlm.IsChecked = true;
        }
        else if (provider is LocalSidecarTranslationProvider)
        {
            if (RbPatchOfflineSidecar is not null) RbPatchOfflineSidecar.IsChecked = true;
        }
        else if (provider is DeepLTranslationProvider)
        {
            if (RbPatchDeepL is not null) RbPatchDeepL.IsChecked = true;
        }
        else if (provider is GoogleWebTranslationProvider)
        {
            if (RbPatchGoogleWeb is not null) RbPatchGoogleWeb.IsChecked = true;
        }
        else
        {
            if (RbPatchGemini is not null) RbPatchGemini.IsChecked = true;
        }
    }

    private void RefreshProviderPanelsVisibility()
    {
        if (GeminiQuotaPanel is not null)
            GeminiQuotaPanel.Visibility = RbPatchGemini?.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (PatchLocalLlmPanel is not null)
            PatchLocalLlmPanel.Visibility = RbPatchLocalLlm?.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (OfflineEnginePanel is not null)
            OfflineEnginePanel.Visibility = RbPatchOfflineSidecar?.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (PatchDeepLPanel is not null)
            PatchDeepLPanel.Visibility = RbPatchDeepL?.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SyncProviderSubPanelInputs()
    {
        if (_translationManager is null) return;

        if (PwdPatchGeminiKey is not null && !string.IsNullOrWhiteSpace(PwdPatchGeminiKey.Password))
        {
            _translationManager.GeminiProvider.ApiKey = PwdPatchGeminiKey.Password.Trim();
        }
        if (CmbPatchGeminiModel?.SelectedItem is GeminiModelItem geminiItem)
        {
            _translationManager.GeminiProvider.ModelName = geminiItem.ModelId;
        }
        if (PwdPatchDeepLKey is not null && !string.IsNullOrWhiteSpace(PwdPatchDeepLKey.Password))
        {
            _translationManager.DeepLProvider.ApiKey = PwdPatchDeepLKey.Password.Trim();
        }
        if (TxtPatchLlmUrl is not null && !string.IsNullOrWhiteSpace(TxtPatchLlmUrl.Text))
        {
            _translationManager.OpenAiProvider.BaseUrl = TxtPatchLlmUrl.Text.Trim();
        }
        CommitValidatedPatchLocalModel(showWarning: true);
    }

    private void OnPatchProviderRadioChecked(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingProviderUi) return;

        RefreshProviderPanelsVisibility();
        RefreshOfflineEngineUi();
        RefreshGeminiQuotaUi();

        if (RbPatchLocalLlm?.IsChecked == true)
        {
            _ = ScanPatchLocalLlmModelsAsync(silent: true);
        }
    }

    private void OnPatchGeminiKeyChanged(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingProviderUi || _translationManager is null) return;
        _translationManager.GeminiProvider.ApiKey = PwdPatchGeminiKey.Password.Trim();
    }

    private void OnPatchGeminiModelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingProviderUi || _translationManager is null) return;
        if (CmbPatchGeminiModel.SelectedItem is GeminiModelItem item)
        {
            _translationManager.GeminiProvider.ModelName = item.ModelId;
            RefreshGeminiQuotaUi();
        }
    }

    private void OnPatchDeepLKeyChanged(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingProviderUi || _translationManager is null) return;
        _translationManager.DeepLProvider.ApiKey = PwdPatchDeepLKey.Password.Trim();
    }

    private void OnPatchLlmModelSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingProviderUi || _translationManager is null) return;
        if (CmbPatchLlmModel?.SelectedItem is string model && !string.IsNullOrWhiteSpace(model))
        {
            _lastValidPatchLocalModel = model.Trim();
            _translationManager.OpenAiProvider.Model = _lastValidPatchLocalModel;
        }
    }

    private void OnPatchLlmModelLostFocus(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingProviderUi) return;
        CommitValidatedPatchLocalModel(showWarning: true);
    }

    private void OnPatchLlmModelPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter)
        {
            CommitValidatedPatchLocalModel(showWarning: true);
            CmbPatchLlmModel.IsDropDownOpen = false;
            e.Handled = true;
        }
        else if (e.Key == System.Windows.Input.Key.Escape)
        {
            _isUpdatingProviderUi = true;
            try
            {
                CmbPatchLlmModel.Text = _lastValidPatchLocalModel;
            }
            finally
            {
                _isUpdatingProviderUi = false;
            }
            CmbPatchLlmModel.IsDropDownOpen = false;
            e.Handled = true;
        }
    }

    private void CommitValidatedPatchLocalModel(bool showWarning)
    {
        if (CmbPatchLlmModel is null || _translationManager is null) return;
        var (isValid, resolved, warning) = LocalLlmCatalog.ResolveValidatedModel(
            CmbPatchLlmModel.Text,
            _availablePatchLocalModels,
            _lastValidPatchLocalModel);

        _isUpdatingProviderUi = true;
        try
        {
            CmbPatchLlmModel.Text = resolved;
        }
        finally
        {
            _isUpdatingProviderUi = false;
        }

        _lastValidPatchLocalModel = resolved;
        _translationManager.OpenAiProvider.Model = resolved;

        if (!isValid && showWarning && !string.IsNullOrWhiteSpace(warning) && TxtPatchLlmStatus is not null)
        {
            TxtPatchLlmStatus.Text = warning;
        }
    }

    private void OnPatchOllamaPresetClicked(object sender, RoutedEventArgs e)
    {
        if (_translationManager is null) return;
        TxtPatchLlmUrl.Text = OpenAiCompatibleTranslationProvider.GetPresetBaseUrl(LocalLlmPreset.Ollama);
        if (string.IsNullOrWhiteSpace(CmbPatchLlmModel.Text) || CmbPatchLlmModel.Text == "gemini-3.8-flash")
        {
            CmbPatchLlmModel.Text = "translategemma:4b";
        }
        _translationManager.OpenAiProvider.BaseUrl = TxtPatchLlmUrl.Text.Trim();
        _translationManager.OpenAiProvider.Model = CmbPatchLlmModel.Text.Trim();
        _ = ScanPatchLocalLlmModelsAsync(silent: false);
    }

    private void OnPatchLmStudioPresetClicked(object sender, RoutedEventArgs e)
    {
        if (_translationManager is null) return;
        TxtPatchLlmUrl.Text = OpenAiCompatibleTranslationProvider.GetPresetBaseUrl(LocalLlmPreset.LmStudio);
        _translationManager.OpenAiProvider.BaseUrl = TxtPatchLlmUrl.Text.Trim();
        _ = ScanPatchLocalLlmModelsAsync(silent: false);
    }

    private void OnPatchScanLocalModelsClicked(object sender, RoutedEventArgs e)
    {
        _ = ScanPatchLocalLlmModelsAsync(silent: false);
    }

    private async Task ScanPatchLocalLlmModelsAsync(bool silent)
    {
        if (_translationManager is null) return;
        try
        {
            _translationManager.OpenAiProvider.BaseUrl = TxtPatchLlmUrl.Text.Trim();
            if (!silent && TxtPatchLlmStatus is not null)
                TxtPatchLlmStatus.Text = "Modeller taranıyor...";

            var models = await _translationManager.OpenAiProvider.FetchAvailableModelsAsync();
            if (models.Count > 0)
            {
                _availablePatchLocalModels = models;
                var (_, resolved, _) = LocalLlmCatalog.ResolveValidatedModel(
                    CmbPatchLlmModel.Text,
                    _availablePatchLocalModels,
                    _lastValidPatchLocalModel);

                _isUpdatingProviderUi = true;
                try
                {
                    CmbPatchLlmModel.ItemsSource = models;
                    CmbPatchLlmModel.SelectedItem = resolved;
                    CmbPatchLlmModel.Text = resolved;
                }
                finally
                {
                    _isUpdatingProviderUi = false;
                }

                _lastValidPatchLocalModel = resolved;
                _translationManager.OpenAiProvider.Model = resolved;
                if (TxtPatchLlmStatus is not null)
                    TxtPatchLlmStatus.Text = $"✓ {models.Count} model listelendi";
            }
            else if (!silent && TxtPatchLlmStatus is not null)
            {
                TxtPatchLlmStatus.Text = "⚠ Model bulunamadı veya sunucu kapalı.";
            }
        }
        catch
        {
            if (!silent && TxtPatchLlmStatus is not null)
                TxtPatchLlmStatus.Text = "⚠ Sunucuya ulaşılamadı.";
        }
    }

    private async void OnPatchTestLocalLlmClicked(object sender, RoutedEventArgs e)
    {
        if (_translationManager is null) return;
        _translationManager.OpenAiProvider.BaseUrl = TxtPatchLlmUrl.Text.Trim();
        if (TxtPatchLlmStatus is not null) TxtPatchLlmStatus.Text = "Test ediliyor...";
        var (success, _, message) = await _translationManager.OpenAiProvider.TestConnectionAsync();
        if (TxtPatchLlmStatus is not null)
        {
            TxtPatchLlmStatus.Text = success ? $"✓ {message}" : $"✕ {message}";
        }
    }

    private void OnPatchCopyPullCommandClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string modelId } && !string.IsNullOrWhiteSpace(modelId))
        {
            string cmd = LocalLlmCatalog.GetOllamaPullCommand(modelId);
            try { Clipboard.SetText(cmd); } catch { }
            if (TxtPatchLlmStatus is not null)
                TxtPatchLlmStatus.Text = $"✓ Komut kopyalandı: {cmd}";
        }
    }

    private async void OnPatchPullLocalModelClicked(object sender, RoutedEventArgs e)
    {
        if (_translationManager is null || sender is not Button { Tag: string modelId } || string.IsNullOrWhiteSpace(modelId))
            return;

        string? ollamaExe = FindOllamaExecutable();
        if (ollamaExe is null)
        {
            string cmd = LocalLlmCatalog.GetOllamaPullCommand(modelId);
            try { Clipboard.SetText(cmd); } catch { }
            if (TxtPatchLlmStatus is not null)
                TxtPatchLlmStatus.Text = $"⚠ Ollama kurulu değil — komut kopyalandı ({cmd}).";

            var res = MessageBox.Show(
                $"Sistemde Ollama bulunamadı.\n\n1. ollama.com/download üzerinden Ollama'yı kurun.\n2. Ardından şu komutu çalıştırın (panoya kopyalandı):\n\n{cmd}\n\nİndirme sayfasını açmak ister misiniz?",
                "Ollama Kurulumu",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (res == MessageBoxResult.Yes)
            {
                try { Process.Start(new ProcessStartInfo("https://ollama.com/download") { UseShellExecute = true }); } catch { }
            }
            return;
        }

        try
        {
            if (TxtPatchLlmStatus is not null)
                TxtPatchLlmStatus.Text = $"⬇ '{modelId}' indiriliyor... (arka planda)";

            var psi = new ProcessStartInfo(ollamaExe, $"pull {modelId}")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var proc = Process.Start(psi);
            if (proc is not null)
            {
                await proc.WaitForExitAsync();
                if (proc.ExitCode == 0)
                {
                    TxtPatchLlmUrl.Text = OpenAiCompatibleTranslationProvider.GetPresetBaseUrl(LocalLlmPreset.Ollama);
                    CmbPatchLlmModel.Text = modelId;
                    _translationManager.OpenAiProvider.BaseUrl = TxtPatchLlmUrl.Text.Trim();
                    _translationManager.OpenAiProvider.Model = modelId;
                    await ScanPatchLocalLlmModelsAsync(silent: false);
                    if (TxtPatchLlmStatus is not null)
                        TxtPatchLlmStatus.Text = $"✓ '{modelId}' kuruldu ve seçildi!";
                }
                else if (TxtPatchLlmStatus is not null)
                {
                    TxtPatchLlmStatus.Text = $"✕ Kurulum başarısız (kod {proc.ExitCode}).";
                }
            }
        }
        catch (Exception ex)
        {
            if (TxtPatchLlmStatus is not null)
                TxtPatchLlmStatus.Text = $"✕ Kurulum hatası: {ex.Message}";
        }
    }

    private static string? FindOllamaExecutable()
    {
        string localPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "Ollama", "ollama.exe");
        if (File.Exists(localPath)) return localPath;

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string candidate = Path.Combine(dir.Trim(), "ollama.exe");
                if (File.Exists(candidate)) return candidate;
            }
        }

        return null;
    }

    private void OnGeminiQuotaUpdated(GeminiQuotaSnapshot snapshot)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }

        Dispatcher.BeginInvoke(() => RefreshGeminiQuotaUi(snapshot));
    }

    private void RefreshGeminiQuotaUi(GeminiQuotaSnapshot? snapshot = null)
    {
        if (GeminiQuotaPanel is null || TxtGeminiQuotaInfo is null)
        {
            return;
        }

        if (GetSelectedProvider() is not GeminiTranslationProvider geminiProvider)
        {
            GeminiQuotaPanel.Visibility = Visibility.Collapsed;
            return;
        }

        GeminiQuotaPanel.Visibility = Visibility.Visible;
        GeminiQuotaSnapshot info = snapshot ?? geminiProvider.GetQuotaSnapshot();
        string cooldownNote = info.CooldownModels.Count > 0
            ? $" • Beklemede: {string.Join(", ", info.CooldownModels)}"
            : string.Empty;

        TxtGeminiQuotaInfo.Text =
            $"✨ Gemini Havuzu: {info.ActiveModel} • Bugün: {info.DailyRequestCount:N0} istek • {info.AvailableModelCount}/{info.TotalPoolModels} model hazır{cooldownNote}";
        TxtGeminiQuotaInfo.Foreground = info.CooldownModels.Count > 0 ? FontWarningBrush : FontInfoBrush;
    }

    private void OnOfflineModelSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        RefreshOfflineEngineUi();
        UpdateActionButtonsState();
    }

    private void RefreshOfflineEngineUi()
    {
        if (OfflineEnginePanel is null || TxtOfflineEngineStatus is null)
        {
            return;
        }

        if (GetSelectedProvider() is not LocalSidecarTranslationProvider)
        {
            OfflineEnginePanel.Visibility = Visibility.Collapsed;
            return;
        }

        OfflineEnginePanel.Visibility = Visibility.Visible;
        OfflineModelSpec model = CmbOfflineModel?.SelectedItem as OfflineModelSpec ?? OfflineModelCatalog.DefaultModel;
        SidecarEngineStatus status = _sidecarManager.GetStatus(model);
        TxtOfflineEngineStatus.Text = status.Summary;
        TxtOfflineEngineStatus.Foreground = status.IsRunning
            ? FontReadyBrush
            : (status.IsRuntimeInstalled && status.IsModelInstalled ? FontInfoBrush : FontWarningBrush);
    }

    private async void OnInstallOfflineEngineClicked(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        OfflineModelSpec model = CmbOfflineModel.SelectedItem as OfflineModelSpec ?? OfflineModelCatalog.DefaultModel;
        _isBusy = true;
        _patchCts = new CancellationTokenSource();
        ResetProgressUi("Çevrimdışı motor kuruluyor...");
        UpdateActionButtonsState();

        AppendLog($"⬇️ Çevrimdışı motor kurulumu başlatıldı: {model.DisplayName} ({model.EstimatedSizeLabel})");
        bool installFinished = false;
        CancellationToken ct = _patchCts.Token;

        var progress = new Progress<string>(msg =>
        {
            if (installFinished || ct.IsCancellationRequested || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            {
                return;
            }

            AppendLog(msg);
        });

        try
        {
            (bool success, string message) = await Task.Run(
                () => _sidecarManager.InstallAsync(model, progress, ct),
                ct);

            installFinished = true;
            if (success)
            {
                PrgPatch.Value = 100;
                TxtProgressPercent.Text = "%100";
                TxtProgressPhase.Text = "Motor Kuruldu";
                AppendLog($"✅ {message}");
            }
            else
            {
                TxtProgressPhase.Text = "Kurulum Hatası";
                AppendLog($"❌ {message}");
            }
        }
        catch (OperationCanceledException)
        {
            installFinished = true;
            TxtProgressPhase.Text = "İptal Edildi";
            AppendLog("⏹ Çevrimdışı motor kurulumu iptal edildi.");
        }
        catch (Exception ex)
        {
            installFinished = true;
            TxtProgressPhase.Text = "Kurulum Hatası";
            AppendLog($"❌ Çevrimdışı motor kurulumunda hata: {ex.Message}");
        }
        finally
        {
            installFinished = true;
            CancellationTokenSource? cts = _patchCts;
            _patchCts = null;
            cts?.Dispose();

            _isBusy = false;
            UpdateActionButtonsState();
            RefreshOfflineEngineUi();
        }
    }

    private async void OnUninstallOfflineEngineClicked(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        OfflineModelSpec model = CmbOfflineModel.SelectedItem as OfflineModelSpec ?? OfflineModelCatalog.DefaultModel;
        MessageBoxResult confirm = MessageBox.Show(
            $"İndirilen çevrimdışı motor ve model dosyaları ({model.DisplayName}) silinecek. Devam etmek istiyor musunuz?",
            "Çevrimdışı Motoru Kaldır",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        _isBusy = true;
        UpdateActionButtonsState();
        try
        {
            (bool success, string message) = await Task.Run(() => _sidecarManager.Uninstall(model));
            AppendLog(success ? $"✅ {message}" : $"❌ {message}");
        }
        finally
        {
            _isBusy = false;
            UpdateActionButtonsState();
            RefreshOfflineEngineUi();
        }
    }

    private void AppendLog(string message)
    {
        VelcoTranslate.Core.Diagnostics.Log.Info("PATCHER_UI", message);
        string line = $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}";
        if (TxtLiveLog.Text.Length + line.Length > MaxLogLength)
        {
            int cutIndex = TxtLiveLog.Text.Length / 2;
            int newlineIndex = TxtLiveLog.Text.IndexOf('\n', cutIndex);
            TxtLiveLog.Text = newlineIndex >= 0
                ? TxtLiveLog.Text[(newlineIndex + 1)..]
                : TxtLiveLog.Text[cutIndex..];
        }

        TxtLiveLog.AppendText(line);
        TxtLiveLog.ScrollToEnd();
    }

    private static string LocalizePhase(string phase) => phase switch
    {
        "Extracting" => "Metinler çıkarılıyor...",
        "Cache" => "Önbellek kontrol ediliyor...",
        "Translating" => "Metinler çevriliyor...",
        "Completed" => "Çeviri tamamlandı",
        "Backup" => "Orijinal dosyalar yedekleniyor...",
        "Injecting" => "Çeviriler oyuna uygulanıyor...",
        "FontPatch" => "Eksik Türkçe fontlar yamalanıyor...",
        "Done" => "Tamamlandı",
        _ => string.IsNullOrWhiteSpace(phase) ? "İşleniyor..." : phase
    };

    private static bool IsPathInsideDirectory(string baseDirectory, string candidatePath)
    {
        string normalizedBase = Path.GetFullPath(baseDirectory);
        if (!normalizedBase.EndsWith(Path.DirectorySeparatorChar) &&
            !normalizedBase.EndsWith(Path.AltDirectorySeparatorChar))
        {
            normalizedBase += Path.DirectorySeparatorChar;
        }

        string normalizedCandidate = Path.GetFullPath(candidatePath);
        return normalizedCandidate.StartsWith(normalizedBase, StringComparison.OrdinalIgnoreCase);
    }

    private static SolidColorBrush CreateFrozenBrush(string hexColor)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hexColor));
        brush.Freeze();
        return brush;
    }
}

