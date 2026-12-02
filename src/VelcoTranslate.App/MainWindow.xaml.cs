using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using VelcoTranslate.App.Views;
using VelcoTranslate.Core.Caching;
using VelcoTranslate.Core.Diagnostics;
using VelcoTranslate.Core.Engine;
using VelcoTranslate.Core.Interop;
using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Patching;
using VelcoTranslate.Core.Text;
using VelcoTranslate.Core.Translation;
using VelcoTranslate.Core.Vision;

namespace VelcoTranslate.App;

public partial class MainWindow : Window
{
    private readonly TranslationEngine _engine = new();
    private readonly ProfileStorageService _profileStorage = new();
    private readonly AppSettingsService _appSettingsService = new();
    private readonly ScreenCaptureService _previewCaptureService = new();
    private readonly DispatcherTimer _previewTimer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private readonly DispatcherTimer _hotkeyPollTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly DispatcherTimer _autoSwitchTimer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private readonly ProfileAutoSwitchTracker _autoSwitchTracker = new();
    private readonly RecentGamesService _recentGamesService = new();
    private bool _sidebarCollapsed;
    private GlobalHotkeyService? _hotkeyService;
    private SubtitleOverlayWindow? _overlay;
    private SubtitleOverlayWindow? _secondaryOverlay;
    private readonly SubtitleHistoryBuffer _subtitleHistory = new(50);
    private SubtitleHistoryWindow? _historyWindow;
    private SnipResultWindow? _snipResultWindow;
    private HwndSource? _hwndSource;
    private readonly ObservableCollection<TranslationItemViewModel> _logItems = new();
    private readonly ObservableCollection<TranslationItemViewModel> _filteredLogItems = new();
    private readonly List<GameProfile> _profiles = new();
    private readonly List<MonitorInfo> _monitors = new();
    private readonly List<WindowInfo> _windows = new();
    private bool _isInteractiveOverlayMode;
    private bool _isUpdatingUi;
    private bool _isAutoSwitchingProfile;
    private AppSettings? _appSettings;
    private IReadOnlyList<string> _availableLocalModels = Array.Empty<string>();
    private string _lastValidLocalLlmModel = "translategemma:4b";
    private string? _latestUpdateReleaseUrl;

    public record TranslationItemViewModel(string OriginalText, string TranslatedText);
    public record GlossaryItem(string Key, string Value);

    public MainWindow()
    {
        _isUpdatingUi = true;
        try
        {
            InitializeComponent();
        }
        finally
        {
            _isUpdatingUi = false;
        }
        LstTranslationLog.ItemsSource = _filteredLogItems;

        Loaded += OnWindowLoaded;
        Closing += OnWindowClosing;

        InitProfiles();
        PatcherViewControl.Initialize(_engine.TranslationManager);
        PatcherViewControl.SwitchToLiveOverlayRequested += () => MainTabControl.SelectedIndex = 0;
        PatcherViewControl.GameAnalyzed += OnPatcherGameAnalyzed;
        _engine.TranslationManager.GeminiProvider.QuotaUpdated += OnSidebarGeminiQuotaUpdated;
        RefreshRecentGamesUi();
        UpdateSidebarNavHighlight(MainTabControl.SelectedIndex);
        UpdateSidebarGeminiStatus(_engine.TranslationManager.GeminiProvider.GetQuotaSnapshot());
        RefreshGameWindows();
        WireEngineEvents();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyDarkTitleBar();
    }

    private void ApplyDarkTitleBar()
    {
        try
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            int useDark = 1;
            _ = DwmSetWindowAttribute(hwnd, 20, ref useDark, sizeof(int));

            // BGR for #101014 -> 0x00141010
            int captionColor = 0x00141010;
            _ = DwmSetWindowAttribute(hwnd, 35, ref captionColor, sizeof(int));
        }
        catch
        {
            // Older Windows builds ignore DWMWA_CAPTION_COLOR cleanly.
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private void OnToggleSidebarClicked(object sender, RoutedEventArgs e)
    {
        _sidebarCollapsed = !_sidebarCollapsed;
        SidebarColumn.Width = new GridLength(_sidebarCollapsed ? 60 : 236);

        Visibility labelVis = _sidebarCollapsed ? Visibility.Collapsed : Visibility.Visible;
        TxtGroupLive.Visibility = labelVis;
        TxtGroupPatcher.Visibility = labelVis;
        TxtGroupTools.Visibility = labelVis;
        TxtGroupRecent.Visibility = labelVis;
        RecentGamesItemsControl.Visibility = labelVis;
        if (TxtNoRecentGames.Visibility != Visibility.Collapsed || !_sidebarCollapsed)
        {
            RefreshRecentGamesUi();
        }
        TxtSidebarGeminiTitle.Visibility = labelVis;
        TxtSidebarGeminiStatus.Text = _sidebarCollapsed
            ? $"{_engine.TranslationManager.GeminiProvider.GetQuotaSnapshot().AvailableModelCount}/{_engine.TranslationManager.GeminiProvider.GetQuotaSnapshot().TotalPoolModels}"
            : FormatSidebarQuotaText(_engine.TranslationManager.GeminiProvider.GetQuotaSnapshot());

        Button[] navButtons = { NavBtn0, NavBtn1, NavBtn2, NavBtn3, NavBtn4, NavBtn5, NavBtn6, NavBtn7 };
        foreach (Button btn in navButtons)
        {
            btn.HorizontalContentAlignment = _sidebarCollapsed ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            btn.Padding = _sidebarCollapsed ? new Thickness(0, 8, 0, 8) : new Thickness(10, 8, 10, 8);
            if (btn.Content is StackPanel sp)
            {
                foreach (UIElement child in sp.Children)
                {
                    if (child is TextBlock tb && Equals(tb.Tag, "SidebarLabel"))
                    {
                        tb.Visibility = labelVis;
                    }
                }
            }
        }
    }

    private void OnSidebarNavClicked(object sender, RoutedEventArgs e)
    {
        Button[] navButtons = { NavBtn0, NavBtn1, NavBtn2, NavBtn3, NavBtn4, NavBtn5, NavBtn6, NavBtn7 };
        int index = Array.IndexOf(navButtons, sender);
        if (index >= 0)
        {
            MainTabControl.SelectedIndex = index;
        }
    }

    private void OnMainTabSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, MainTabControl))
        {
            return;
        }

        UpdateSidebarNavHighlight(MainTabControl.SelectedIndex);
    }

    private void UpdateSidebarNavHighlight(int selectedIndex)
    {
        Button[] navButtons = { NavBtn0, NavBtn1, NavBtn2, NavBtn3, NavBtn4, NavBtn5, NavBtn6, NavBtn7 };
        for (int i = 0; i < navButtons.Length; i++)
        {
            navButtons[i].Tag = i == selectedIndex ? "Active" : string.Empty;
        }
    }

    private void OnPatcherGameAnalyzed(string directory, string engineName, bool isUnityGame)
    {
        _recentGamesService.Record(directory, engineName, isUnityGame);
        RefreshRecentGamesUi();
    }

    private async void OnRecentGameClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string dir } && !string.IsNullOrWhiteSpace(dir))
        {
            MainTabControl.SelectedIndex = 7;
            await PatcherViewControl.LoadGameDirectoryAsync(dir);
        }
    }

    private void RefreshRecentGamesUi()
    {
        IReadOnlyList<RecentGameEntry> items = _recentGamesService.Load();
        RecentGamesItemsControl.ItemsSource = items;
        if (_sidebarCollapsed)
        {
            RecentGamesItemsControl.Visibility = Visibility.Collapsed;
            TxtNoRecentGames.Visibility = Visibility.Collapsed;
        }
        else
        {
            RecentGamesItemsControl.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            TxtNoRecentGames.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void OnSidebarGeminiQuotaUpdated(GeminiQuotaSnapshot snapshot)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        Dispatcher.BeginInvoke(() => UpdateSidebarGeminiStatus(snapshot));
    }

    private void UpdateSidebarGeminiStatus(GeminiQuotaSnapshot snapshot)
    {
        TxtSidebarGeminiStatus.Text = _sidebarCollapsed
            ? $"{snapshot.AvailableModelCount}/{snapshot.TotalPoolModels}"
            : FormatSidebarQuotaText(snapshot);
    }

    private static string FormatSidebarQuotaText(GeminiQuotaSnapshot snapshot) =>
        $"{snapshot.AvailableModelCount}/{snapshot.TotalPoolModels} model hazır • {snapshot.DailyRequestCount:N0} istek";

    private void InitProfiles()
    {
        // Task 5: Eski Profiles/*.json dosyalarındaki düz-metin API anahtarlarını tek şifreli appsettings.json'a topla
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string profilesDir = Path.Combine(appData, "VelcoTranslate", "Profiles");
        _appSettingsService.MigrateLegacyProfileKeys(profilesDir);

        // Diskten kayıtlı profilleri yükle
        var saved = _profileStorage.GetAllProfilesAsync().GetAwaiter().GetResult();

        if (saved != null && saved.Count > 0)
        {
            _profiles.Clear();
            _profiles.AddRange(saved);
        }
        else
        {
            // Diskte hiç profil yoksa varsayılan 4 profili oluştur ve kaydet
            _profiles.Add(new GameProfile
            {
                GameName = "Genel Oyun (Varsayılan)",
                Region = new SubtitleRegion(360, 850, 1200, 160),
                OverlayX = 360, OverlayY = 850, OverlayWidth = 1200, OverlayHeight = 160,
                LuminanceThreshold = 185
            });

            _profiles.Add(new GameProfile
            {
                GameName = "The Witcher 3: Wild Hunt",
                Region = new SubtitleRegion(400, 880, 1120, 140),
                OverlayX = 400, OverlayY = 880, OverlayWidth = 1120, OverlayHeight = 140,
                LuminanceThreshold = 200,
                DetectYellowSubtitles = true,
                GlossaryTerms = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["Geralt"] = "Geralt",
                    ["Ciri"] = "Ciri",
                    ["Yennefer"] = "Yennefer",
                    ["Novigrad"] = "Novigrad",
                    ["Witcher"] = "Efsunger"
                }
            });

            _profiles.Add(new GameProfile
            {
                GameName = "Cyberpunk 2077",
                Region = new SubtitleRegion(450, 860, 1020, 150),
                OverlayX = 450, OverlayY = 860, OverlayWidth = 1020, OverlayHeight = 150,
                LuminanceThreshold = 190,
                DetectYellowSubtitles = true,
                GlossaryTerms = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["Night City"] = "Night City",
                    ["Arasaka"] = "Arasaka",
                    ["Johnny"] = "Johnny",
                    ["Fixer"] = "Fixer"
                }
            });

            _profiles.Add(new GameProfile
            {
                GameName = "Baldur's Gate 3",
                Region = new SubtitleRegion(300, 820, 1320, 180),
                OverlayX = 300, OverlayY = 820, OverlayWidth = 1320, OverlayHeight = 180,
                LuminanceThreshold = 180
            });

            foreach (var p in _profiles)
            {
                _profileStorage.SaveAsync(p).GetAwaiter().GetResult();
            }
        }

        CmbProfiles.Items.Clear();
        foreach (var p in _profiles)
        {
            CmbProfiles.Items.Add(p.GameName);
        }
        CmbProfiles.SelectedIndex = 0;

        // Açılışta son seçili profili aktif yap (diskte kaydedilmişsa)
        var lastProfileName = LoadLastSelectedProfileName();
        if (!string.IsNullOrEmpty(lastProfileName))
        {
            var idx = _profiles.FindIndex(p => p.GameName.Equals(lastProfileName, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) CmbProfiles.SelectedIndex = idx;
        }

        // Global ayarları (API anahtarları, model, provider) diske kaydedilmişse yükle
        var appSettings = _appSettingsService.Load();
        if (appSettings != null)
        {
            _appSettings = appSettings;
            _engine.TranslationManager.GeminiProvider.Settings = appSettings;

            if (!string.IsNullOrWhiteSpace(appSettings.GeminiApiKey))
            {
                TxtGeminiApiKeyVisible.Text = appSettings.GeminiApiKey;
                PwdGeminiApiKey.Password = appSettings.GeminiApiKey;
                _engine.TranslationManager.GeminiProvider.ApiKey = appSettings.GeminiApiKey;
                _engine.CurrentProfile.GeminiApiKey = appSettings.GeminiApiKey;
            }
            if (!string.IsNullOrWhiteSpace(appSettings.DeepLApiKey))
            {
                TxtDeepLApiKeyVisible.Text = appSettings.DeepLApiKey;
                PwdDeepLApiKey.Password = appSettings.DeepLApiKey;
                _engine.TranslationManager.DeepLProvider.ApiKey = appSettings.DeepLApiKey;
                _engine.CurrentProfile.DeepLApiKey = appSettings.DeepLApiKey;
            }
            if (!string.IsNullOrWhiteSpace(appSettings.OpenAiBaseUrl)) TxtOpenAiUrl.Text = appSettings.OpenAiBaseUrl;
            if (!string.IsNullOrWhiteSpace(appSettings.OpenAiModel)) CmbOpenAiModel.Text = appSettings.OpenAiModel;
            if (!string.IsNullOrWhiteSpace(appSettings.PreferredProvider))
            {
                switch (appSettings.PreferredProvider)
                {
                    case "LocalDictionary": if (RbProviderLocal != null) RbProviderLocal.IsChecked = true; break;
                    case "DeepL": if (RbProviderDeepL != null) RbProviderDeepL.IsChecked = true; break;
                    case "GoogleWeb": if (RbProviderGoogleWeb != null) RbProviderGoogleWeb.IsChecked = true; break;
                    case "CustomAi": if (RbProviderCustomAi != null) RbProviderCustomAi.IsChecked = true; break;
                    default: if (RbProviderGemini != null) RbProviderGemini.IsChecked = true; break;
                }
            }

            // OCR motoru ve donanim tercihi ayarlarini yukle
            if (!string.IsNullOrWhiteSpace(appSettings.OcrEngine))
            {
                if (appSettings.OcrEngine.Equals("RapidOcr", StringComparison.OrdinalIgnoreCase) && RbOcrRapid != null)
                {
                    RbOcrRapid.IsChecked = true;
                    _engine.SetOcrEngine(new RapidOcrEngine());
                }
                else if (RbOcrWinRt != null)
                {
                    RbOcrWinRt.IsChecked = true;
                    _engine.SetOcrEngine(new WinRtOcrEngine());
                }
            }

            if (!string.IsNullOrWhiteSpace(appSettings.HardwareDevice))
            {
                // Eski DirectML_Gpu ayari guvenli sekilde CPU'ya eslenir; _isUpdatingUi korunur (direk atama yok).
                if (appSettings.HardwareDevice.Equals("DirectML_Gpu", StringComparison.OrdinalIgnoreCase) && RbHardwareCpu != null)
                {
                    RbHardwareCpu.IsChecked = true;
                }
                else if (appSettings.HardwareDevice.Equals("CpuHigh", StringComparison.OrdinalIgnoreCase) && RbHardwareGpu != null)
                {
                    RbHardwareGpu.IsChecked = true;
                }
                else if (RbHardwareCpu != null)
                {
                    RbHardwareCpu.IsChecked = true;
                }
            }

            if (!string.IsNullOrWhiteSpace(appSettings.LastSelectedProfileName))
            {
                var idx = _profiles.FindIndex(p => p.GameName.Equals(appSettings.LastSelectedProfileName, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0) CmbProfiles.SelectedIndex = idx;
            }

            // Ön işleme profili, stabilizasyon ve geri dönüş ayarlarını yükle (Task 5)
            _isUpdatingUi = true;
            try
            {
                if (Enum.TryParse<OcrPreprocessPreset>(appSettings.PreprocessPreset.ToString(), out var preset))
                {
                    CmbPreprocessPreset.SelectedIndex = (int)preset;
                    _engine.CurrentProfile.PreprocessPreset = preset;
                }
                ChkEnableStabilization.IsChecked = appSettings.EnableTextStabilization;
                ChkForceWinRtOcr.IsChecked = appSettings.ForceWinRtOcr;
                if (ChkAutoSwitchProfile != null) ChkAutoSwitchProfile.IsChecked = appSettings.AutoSwitchProfileEnabled;
                _autoSwitchTracker.IsEnabled = appSettings.AutoSwitchProfileEnabled;
                SyncVisionDailyLimitCombo(appSettings.DailyVisionRequestLimit);
                _engine.CurrentProfile.EnableTextStabilization = appSettings.EnableTextStabilization;
                _engine.CurrentProfile.ForceWinRtOcr = appSettings.ForceWinRtOcr;
            }
            finally
            {
                _isUpdatingUi = false;
            }

            // DPAPI yeniden giriş uyarısı (Task 5)
            if (appSettings.NeedsKeyReentry)
            {
                TxtKeyReentryBanner.Visibility = Visibility.Visible;
            }

            // Aktif OCR motoru rozeti (Task 5)
            UpdateActiveOcrBadge();
        }

        _engine.CurrentProfile = _profiles[CmbProfiles.SelectedIndex];
        if (_appSettings != null)
        {
            if (!string.IsNullOrWhiteSpace(_appSettings.GeminiApiKey))
            {
                _engine.CurrentProfile.GeminiApiKey = _appSettings.GeminiApiKey;
                _engine.TranslationManager.GeminiProvider.ApiKey = _appSettings.GeminiApiKey;
            }
            if (!string.IsNullOrWhiteSpace(_appSettings.DeepLApiKey))
            {
                _engine.CurrentProfile.DeepLApiKey = _appSettings.DeepLApiKey;
                _engine.TranslationManager.DeepLProvider.ApiKey = _appSettings.DeepLApiKey;
            }
        }
        SyncOpenAiProvider(_engine.CurrentProfile);
        SyncGlossaryFromProfile(_engine.CurrentProfile);
        UpdateProfileManagementUi();
    }

    private void SyncOpenAiProvider(GameProfile profile)
    {
        string baseUrl = !string.IsNullOrWhiteSpace(_appSettings?.OpenAiBaseUrl)
            ? _appSettings.OpenAiBaseUrl
            : profile.OpenAiBaseUrl;
        string model = !string.IsNullOrWhiteSpace(_appSettings?.OpenAiModel)
            ? _appSettings.OpenAiModel
            : profile.OpenAiModel;
        string apiKey = !string.IsNullOrWhiteSpace(_appSettings?.OpenAiApiKey)
            ? _appSettings.OpenAiApiKey
            : profile.OpenAiApiKey;

        if (!string.IsNullOrWhiteSpace(baseUrl))
        {
            _engine.TranslationManager.OpenAiProvider.BaseUrl = baseUrl;
        }

        if (!string.IsNullOrWhiteSpace(model))
        {
            _engine.TranslationManager.OpenAiProvider.Model = model;
        }

        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            _engine.TranslationManager.OpenAiProvider.ApiKey = apiKey;
        }
    }

    private void SyncGlossaryFromProfile(GameProfile profile)
    {
        _engine.TranslationManager.Glossary.Clear();
        if (profile.GlossaryTerms is null)
        {
            return;
        }

        foreach (var kvp in profile.GlossaryTerms)
        {
            _engine.TranslationManager.Glossary.AddOrUpdateTerm(kvp.Key, kvp.Value);
        }
    }

    private string? LoadLastSelectedProfileName()
    {
        try
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string stateFile = Path.Combine(appData, "VelcoTranslate", "last_profile.txt");
            if (File.Exists(stateFile))
            {
                return File.ReadAllText(stateFile).Trim();
            }
        }
        catch { return null; }
        return null;
    }

    private void SaveLastSelectedProfileName(string? gameName)
    {
        if (string.IsNullOrEmpty(gameName)) return;
        try
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string dir = Path.Combine(appData, "VelcoTranslate");
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "last_profile.txt"), gameName);
        }
        catch { }
    }

    private void RefreshGameWindows()
    {
        _monitors.Clear();
        _windows.Clear();
        CmbGameWindows.Items.Clear();

        try
        {
            _monitors.AddRange(WindowHelper.GetMonitors());
            foreach (var mon in _monitors)
            {
                CmbGameWindows.Items.Add(mon.DisplayLabel);
            }
        }
        catch
        {
            _monitors.Add(new MonitorInfo(0, "DISPLAY1", true, 0, 0, 1920, 1080));
            CmbGameWindows.Items.Add(_monitors[0].DisplayLabel);
        }

        try
        {
            var running = WindowHelper.GetRunningWindows();
            _windows.AddRange(running);

            foreach (var win in running)
            {
                CmbGameWindows.Items.Add($"🎮 {win.Title} [{win.ProcessName}]");
            }
        }
        catch
        {
            // Ignore enumeration errors
        }

        CmbGameWindows.SelectedIndex = 0;
    }

    private void WireEngineEvents()
    {
        _engine.SubtitleTranslatedRich += (orig, trans, fromCache, ocrBounds, lineBounds, ambientArgb) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    _overlay?.UpdateText(trans, fromCache, orig, ocrBounds, lineBounds, ambientArgb);
                    _subtitleHistory.Add(orig, trans, isFromCache: fromCache);

                    if (TxtLastOriginal != null) TxtLastOriginal.Text = orig;
                    if (TxtLastTranslated != null) TxtLastTranslated.Text = trans;
                    UpdateVisionQuotaBadge();

                    var item = new TranslationItemViewModel(orig, trans);
                    if (_logItems.Count > 200) _logItems.RemoveAt(0);
                    _logItems.Add(item);

                    if (string.IsNullOrWhiteSpace(TxtLogSearch.Text) ||
                        orig.Contains(TxtLogSearch.Text, StringComparison.OrdinalIgnoreCase) ||
                        trans.Contains(TxtLogSearch.Text, StringComparison.OrdinalIgnoreCase))
                    {
                        _filteredLogItems.Add(item);
                        if (WindowState != WindowState.Minimized)
                        {
                            LstTranslationLog.ScrollIntoView(item);
                        }
                    }
                }
                catch { }
            });
        };

        _engine.LatencyUpdated += (ocrMs, transMs, fromCache) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    TxtOcrLatency.Text = $"{ocrMs} ms";
                    var primaryHealth = _engine.TranslationManager.HealthTracker.GetSnapshot(_engine.TranslationManager.PrimaryProvider.Name);
                    string healthBadge = primaryHealth.SampleCount > 0
                        ? $" ({primaryHealth.Status switch { ProviderHealthStatus.Healthy => "Sağlıklı", ProviderHealthStatus.Degraded => "Yavaş", ProviderHealthStatus.Cooldown => "Yedekte", _ => "Kapalı" }})"
                        : string.Empty;
                    TxtTransLatency.Text = $"{transMs} ms{healthBadge}";
                    TxtCacheHit.Text = fromCache ? "⚡ 0 ms (Önbellek)" : "Miss";
                    TxtCacheHit.Foreground = fromCache ? new SolidColorBrush(Color.FromRgb(0, 230, 118)) : new SolidColorBrush(Color.FromRgb(143, 155, 179));
                }
                catch { }
            });
        };

        _engine.SubtitleTimedOut += () =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    _overlay?.FadeOut();
                }
                catch { }
            });
        };

        _engine.SecondarySubtitleTranslated += (orig, trans, fromCache, region) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    if (_secondaryOverlay == null)
                    {
                        _secondaryOverlay = new SubtitleOverlayWindow();
                        _secondaryOverlay.ApplyProfile(_engine.CurrentProfile);
                    }
                    _secondaryOverlay.UpdateMaskPosition(region);
                    _secondaryOverlay.UpdateText(trans, fromCache, orig);
                    _subtitleHistory.Add(orig, trans, isFromCache: fromCache);
                }
                catch { }
            });
        };

        _engine.SecondarySubtitleTimedOut += () =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    _secondaryOverlay?.FadeOut();
                }
                catch { }
            });
        };

        _engine.EffectiveRegionChanged += region =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    _overlay?.UpdateMaskPosition(region);
                }
                catch { }
            });
        };

        _engine.CaptureDiagnosticWarning += notice =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    _overlay?.ShowTemporaryNotice($"⚠️ {notice.Title}: {notice.Message}", 5000);
                    if (StatusPill != null)
                    {
                        StatusPill.Text = $"⚠️ {notice.Title}";
                        StatusPill.Foreground = new SolidColorBrush(Color.FromRgb(251, 191, 36));
                    }
                }
                catch { }
            });
        };

        _engine.StateChanged += running =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    if (running)
                    {
                        StatusPill.Text = "● ÇALIŞIYOR";
                        StatusPill.Foreground = new SolidColorBrush(Color.FromRgb(0, 230, 118));
                        BtnToggleEngine.Content = "⏸ ÇEVİRİYİ DURDUR (F8)";
                        BtnToggleEngine.Background = new SolidColorBrush(Color.FromRgb(213, 0, 0));
                        _overlay?.Show();
                    }
                    else
                    {
                        StatusPill.Text = "● DURDURULDU";
                        StatusPill.Foreground = new SolidColorBrush(Color.FromRgb(255, 82, 82));
                        BtnToggleEngine.Content = "▶ ÇEVİRİYİ BAŞLAT (F8)";
                        BtnToggleEngine.Background = new SolidColorBrush(Color.FromRgb(0, 200, 83));
                    }
                }
                catch { }
            });
        };
    }

    private async void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        _overlay = new SubtitleOverlayWindow();
        ApplyProfileToOverlay();

        nint hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(HwndHook);

        _hotkeyService = new GlobalHotkeyService();
        _hotkeyService.HotkeyTriggered += OnGlobalHotkeyTriggered;
        _hotkeyService.ProfileHotkeyTriggered += OnProfileHotkeyTriggered;
        _hotkeyService.Start(hwnd);
        SyncProfileHotkeysToService();

        _hotkeyPollTimer.Tick += (_, _) => _hotkeyService?.PollKeyStates();
        _hotkeyPollTimer.Start();

        ScanPatches();
        UpdatePatchStats();
        _ = CheckForUpdatesOnStartupAsync();
        _ = ScanLocalLlmModelsAsync(silent: true);

        // Gemini Dynamic Models init:
        var fallbackModels = GeminiTranslationProvider.GetDefaultFallbackModels();
        CmbGeminiModel.ItemsSource = fallbackModels;
        SetSelectedGeminiModel(_engine.CurrentProfile.GeminiModel);

        string savedGeminiKey = _engine.CurrentProfile.GeminiApiKey;
        if (!string.IsNullOrWhiteSpace(savedGeminiKey))
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var models = await _engine.TranslationManager.GeminiProvider.FetchAvailableModelsAsync(savedGeminiKey);
                    if (models != null && models.Count > 0)
                    {
                        await Dispatcher.InvokeAsync(() =>
                        {
                            string currentSelection = GetSelectedGeminiModelId();
                            CmbGeminiModel.ItemsSource = models;
                            SetSelectedGeminiModel(currentSelection);
                        });
                    }
                }
                catch { }
            });
        }

        _previewTimer.Tick += (_, _) =>
        {
            if (IsVisible && WindowState != WindowState.Minimized && MainTabControl?.SelectedIndex == 0)
            {
                CaptureLivePreview();
            }
        };
        _previewTimer.Start();
        CaptureLivePreview();
        UpdatePreviewRoiBox();

        _autoSwitchTimer.Tick += OnAutoSwitchTimerTick;
        _autoSwitchTimer.Start();

        // v5.5 Task 5: Arayüz ayarlarını uygulama ayarlarından yükle
        try
        {
            var appSettings = await _appSettingsService.LoadAsync();
            _appSettings = appSettings;
            _engine.TranslationManager.GeminiProvider.Settings = appSettings;
            ChkEnableStabilization.IsChecked = appSettings.EnableTextStabilization;
            ChkForceWinRtOcr.IsChecked = appSettings.ForceWinRtOcr;
            TxtKeyReentryBanner.Visibility = appSettings.NeedsKeyReentry ? Visibility.Visible : Visibility.Collapsed;

            if (_engine.CurrentProfile != null)
            {
                _engine.CurrentProfile.EnableTextStabilization = appSettings.EnableTextStabilization;
                _engine.CurrentProfile.ForceWinRtOcr = appSettings.ForceWinRtOcr;
                if (!appSettings.PreprocessPreset.Equals(default(OcrPreprocessPreset)))
                {
                    _engine.CurrentProfile.PreprocessPreset = appSettings.PreprocessPreset;
                }

                if (_engine.CurrentProfile.VisionMode == VisionExecutionMode.Off && appSettings.VisionAiEnabled)
                {
                    _engine.CurrentProfile.VisionMode = VisionExecutionMode.SmartHybrid;
                }

                if (CmbVisionMode != null && !_isUpdatingUi)
                {
                    _isUpdatingUi = true;
                    CmbVisionMode.SelectedIndex = (int)_engine.CurrentProfile.VisionMode;
                    SyncVisionDailyLimitCombo(appSettings.DailyVisionRequestLimit);
                    if (ChkAutoSwitchProfile != null) ChkAutoSwitchProfile.IsChecked = appSettings.AutoSwitchProfileEnabled;
                    _autoSwitchTracker.IsEnabled = appSettings.AutoSwitchProfileEnabled;
                    _isUpdatingUi = false;
                }
                UpdateVisionQuotaBadge();
                UpdateProfileManagementUi();
            }

            if (CmbPreprocessPreset != null && !_isUpdatingUi && _engine.CurrentProfile != null)
            {
                _isUpdatingUi = true;
                CmbPreprocessPreset.SelectedIndex = (int)_engine.CurrentProfile.PreprocessPreset;
                _isUpdatingUi = false;
            }

            UpdateActiveOcrBadge();
        }
        catch { }
    }

    private nint HwndHook(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY && _hotkeyService != null)
        {
            if (_hotkeyService.TryHandleWmHotkey(wParam.ToInt32()))
            {
                handled = true;
            }
        }

        return 0;
    }

    private void OnGlobalHotkeyTriggered(GlobalHotkeyAction action)
    {
        // Always post asynchronously to the UI Dispatcher so WH_KEYBOARD_LL callbacks
        // return CallNextHookEx immediately and never risk LowLevelHooksTimeout (e.g. modal F9 ROI dialog).
        Dispatcher.BeginInvoke(() =>
        {
            if (_hotkeyService == null) return;
            ExecuteHotkeyAction(action);
        });
    }

    private void SyncProfileHotkeysToService()
    {
        if (_hotkeyService == null) return;
        _hotkeyService.SetProfileHotkeys(
            _profiles
                .Where(p => p.HotkeyVk != 0)
                .Select(p => (p.Id, p.HotkeyModifiers, p.HotkeyVk)));
    }

    private void OnProfileHotkeyTriggered(string profileId)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_hotkeyService == null) return;
            int idx = _profiles.FindIndex(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return;

            var target = _profiles[idx];
            Log.Info("PROFILE", $"[TRACE][PROFILE] Profile hotkey triggered -> switching to '{target.GameName}' (id={target.Id})");
            _autoSwitchTracker.NotifyManualProfileSelection();

            if (CmbProfiles.SelectedIndex != idx)
            {
                CmbProfiles.SelectedIndex = idx;
            }
            else
            {
                _engine.CurrentProfile = target;
                ApplyProfileToOverlay();
            }

            _overlay?.ShowTemporaryNotice($"📌 Profil: {target.GameName}");
        });
    }

    private void ExecuteHotkeyAction(GlobalHotkeyAction action)
    {
        switch (action)
        {
            case GlobalHotkeyAction.ToggleEngine:
                Log.Info("UI", "F8 hotkey pressed — toggling engine");
                SyncProfileFromUi();
                _engine.Toggle();
                break;

            case GlobalHotkeyAction.SelectRoi:
                OnSelectRoiClicked(this, new RoutedEventArgs());
                break;

            case GlobalHotkeyAction.ToggleOverlay:
                if (_overlay != null)
                {
                    if (_overlay.IsVisible) _overlay.Hide();
                    else _overlay.Show();
                }
                break;

            case GlobalHotkeyAction.ToggleHistory:
                ToggleSubtitleHistoryWindow();
                break;

            case GlobalHotkeyAction.SnipTranslate:
                _ = RunSnipToTranslateAsync();
                break;
        }
    }

    private async Task RunSnipToTranslateAsync()
    {
        try
        {
            SubtitleRegion? selected = RoiSelectorWindow.ShowMultiMonitorSelector();
            if (selected is not { IsValid: true } region)
                return;

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var (sourceText, translatedText, isSuccess, error) = await _engine.TranslateRegionOnceAsync(region, cts.Token);

            _snipResultWindow ??= new SnipResultWindow();
            if (isSuccess)
            {
                _subtitleHistory.Add(sourceText, translatedText);
                _snipResultWindow.ShowResult(sourceText, translatedText, region);
            }
            else
            {
                _snipResultWindow.ShowResult(sourceText, error ?? "Metin algılanamadı.", region);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("SNIP", $"Snip-to-Translate failed: {ex.Message}");
        }
    }

    private void ToggleSubtitleHistoryWindow()
    {
        if (_historyWindow == null)
        {
            _historyWindow = new SubtitleHistoryWindow(_subtitleHistory);
            var workArea = SystemParameters.WorkArea;
            _historyWindow.Left = Math.Max(workArea.Left + 16, workArea.Right - _historyWindow.Width - 24);
            _historyWindow.Top = Math.Max(workArea.Top + 16, workArea.Top + (workArea.Height - _historyWindow.Height) / 2);
        }

        if (_historyWindow.IsVisible)
        {
            _historyWindow.Hide();
        }
        else
        {
            _historyWindow.RefreshList();
            _historyWindow.Show();
            _historyWindow.Activate();
        }
    }

    private void OnToggleEngineClicked(object sender, RoutedEventArgs e)
    {
        Log.Info("UI", "Engine toggle clicked — SyncProfileFromUi + Toggle()");
        SyncProfileFromUi();
        _engine.Toggle();
    }

    private void OnRefreshWindowsClicked(object sender, RoutedEventArgs e)
    {
        RefreshGameWindows();
    }

    private SubtitleRegion GetTargetScreenBounds()
    {
        if (_engine.TargetWindowHwnd != 0)
        {
            var rect = WindowHelper.GetActualWindowRect(_engine.TargetWindowHwnd);
            if (rect.Width > 100 && rect.Height > 100)
            {
                return new SubtitleRegion(rect.Left, rect.Top, rect.Width, rect.Height);
            }
        }

        int monIdx = _engine.CurrentProfile.SelectedMonitorIndex;
        if (monIdx >= 0 && monIdx < _monitors.Count)
        {
            var m = _monitors[monIdx];
            return new SubtitleRegion(m.Left, m.Top, m.Width, m.Height);
        }

        return new SubtitleRegion(0, 0, 1920, 1080);
    }

    private void ApplyProfileToOverlay()
    {
        if (_overlay == null || _engine?.CurrentProfile == null) return;
        _overlay.ApplyProfile(_engine.CurrentProfile, ComputeEffectiveRegion(), GetTargetScreenBounds());
        UpdateLiveSubtitlePreview();
    }

    private SubtitleRegion ComputeEffectiveRegion()
    {
        var region = _engine.CurrentProfile.Region;
        if (_engine.TargetWindowHwnd != 0 && _engine.CurrentProfile.TrackWindowPosition)
        {
            var rect = WindowHelper.GetActualWindowRect(_engine.TargetWindowHwnd);
            return VirtualScreenMapper.ToEffectiveAbsoluteRegion(
                region,
                isWindowTracked: true,
                rect.Left,
                rect.Top,
                rect.Width,
                rect.Height
            );
        }
        return region;
    }

    private void CaptureLivePreview()
    {
        try
        {
            var bounds = GetTargetScreenBounds();
            if (!bounds.IsValid) return;

            if (TxtPreviewResolution != null)
            {
                TxtPreviewResolution.Text = $"  ({bounds.Width}x{bounds.Height})";
            }

            byte[]? bgra = null;
            int w = 0, h = 0;
            if (_engine.TargetWindowHwnd != 0)
            {
                bgra = _previewCaptureService.CaptureWindowBgra(_engine.TargetWindowHwnd, out w, out h);
            }
            if (bgra == null || w <= 0 || h <= 0)
            {
                bgra = _previewCaptureService.CaptureRegionBgra(bounds, out w, out h);
            }
            if (bgra == null || w <= 0 || h <= 0) return;

            var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, bgra, w * 4);
            bmp.Freeze();

            if (PreviewFrameGrid != null && PreviewOverlayCanvas != null)
            {
                if (Math.Abs(PreviewFrameGrid.Width - w) > 0.5 || Math.Abs(PreviewFrameGrid.Height - h) > 0.5)
                {
                    PreviewFrameGrid.Width = w;
                    PreviewFrameGrid.Height = h;
                    PreviewOverlayCanvas.Width = w;
                    PreviewOverlayCanvas.Height = h;
                }
            }

            if (ImgLivePreview != null)
            {
                ImgLivePreview.Source = bmp;
            }

            UpdatePreviewRoiBox();
        }
        catch
        {
            // Ignore transient capture errors
        }
    }

    private void UpdatePreviewRoiBox()
    {
        if (PreviewOverlayCanvas == null || PreviewRoiBox == null || _engine?.CurrentProfile == null) return;

        double cw = PreviewOverlayCanvas.Width > 1 ? PreviewOverlayCanvas.Width : PreviewOverlayCanvas.ActualWidth;
        double ch = PreviewOverlayCanvas.Height > 1 ? PreviewOverlayCanvas.Height : PreviewOverlayCanvas.ActualHeight;
        if (cw <= 1 || ch <= 1) return;

        var p = _engine.CurrentProfile;
        double left = Math.Clamp(p.RoiLeftPercent / 100.0, 0.0, 0.98) * cw;
        double right = Math.Clamp(p.RoiRightPercent / 100.0, 0.02, 1.0) * cw;
        double top = Math.Clamp(p.RoiTopPercent / 100.0, 0.0, 0.98) * ch;
        double bottom = Math.Clamp(p.RoiBottomPercent / 100.0, 0.02, 1.0) * ch;

        Canvas.SetLeft(PreviewRoiBox, left);
        Canvas.SetTop(PreviewRoiBox, top);
        PreviewRoiBox.Width = Math.Max(20.0, right - left);
        PreviewRoiBox.Height = Math.Max(14.0, bottom - top);

        if (PreviewSecondaryRoiBox != null)
        {
            if (p.EnableSecondaryRoi)
            {
                double sLeft = Math.Clamp(p.SecondaryRoiLeftPercent / 100.0, 0.0, 0.98) * cw;
                double sRight = Math.Clamp(p.SecondaryRoiRightPercent / 100.0, 0.02, 1.0) * cw;
                double sTop = Math.Clamp(p.SecondaryRoiTopPercent / 100.0, 0.0, 0.98) * ch;
                double sBottom = Math.Clamp(p.SecondaryRoiBottomPercent / 100.0, 0.02, 1.0) * ch;

                Canvas.SetLeft(PreviewSecondaryRoiBox, sLeft);
                Canvas.SetTop(PreviewSecondaryRoiBox, sTop);
                PreviewSecondaryRoiBox.Width = Math.Max(20.0, sRight - sLeft);
                PreviewSecondaryRoiBox.Height = Math.Max(14.0, sBottom - sTop);
                PreviewSecondaryRoiBox.Visibility = Visibility.Visible;
            }
            else
            {
                PreviewSecondaryRoiBox.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void ApplyNormalizedPercentToPixelRegion()
    {
        if (_engine?.CurrentProfile == null) return;

        var p = _engine.CurrentProfile;
        var bounds = GetTargetScreenBounds();
        bool isWindowTracked = _engine.TargetWindowHwnd != 0 && p.TrackWindowPosition;

        p.Region = VirtualScreenMapper.ComputeNormalizedToStoredRegion(
            p.RoiLeftPercent,
            p.RoiTopPercent,
            p.RoiRightPercent,
            p.RoiBottomPercent,
            bounds,
            isWindowTracked
        );

        if (TxtRoiX != null) TxtRoiX.Text = p.Region.X.ToString();
        if (TxtRoiY != null) TxtRoiY.Text = p.Region.Y.ToString();
        if (TxtRoiW != null) TxtRoiW.Text = p.Region.Width.ToString();
        if (TxtRoiH != null) TxtRoiH.Text = p.Region.Height.ToString();

        UpdatePreviewRoiBox();
        ApplyProfileToOverlay();
    }

    private void HighlightPresetButton(RoiPreset activePreset)
    {
        var buttons = new (Button? Btn, RoiPreset Preset)[]
        {
            (BtnPresetAuto, RoiPreset.Auto),
            (BtnPresetBottomCenter, RoiPreset.BottomCenter),
            (BtnPresetWideBottom, RoiPreset.WideBottom),
            (BtnPresetBottomHalf, RoiPreset.BottomHalf),
            (BtnPresetTopObjectives, RoiPreset.TopObjectives),
            (BtnPresetCustom, RoiPreset.Custom)
        };

        var activeBg = new SolidColorBrush(Color.FromRgb(0, 229, 255));
        var activeFg = new SolidColorBrush(Color.FromRgb(10, 14, 23));
        var normalBg = new SolidColorBrush(Color.FromRgb(28, 39, 56));
        var normalFg = new SolidColorBrush(Color.FromRgb(236, 239, 244));

        foreach (var (btn, preset) in buttons)
        {
            if (btn == null) continue;
            bool isSelected = preset == activePreset;
            btn.Background = isSelected ? activeBg : normalBg;
            btn.Foreground = isSelected ? activeFg : normalFg;
            btn.FontWeight = isSelected ? FontWeights.Bold : FontWeights.SemiBold;
        }
    }

    private void OnPresetClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag || _engine?.CurrentProfile == null) return;
        if (!Enum.TryParse<RoiPreset>(tag, out var preset)) return;

        _engine.CurrentProfile.ActivePreset = preset;
        HighlightPresetButton(preset);

        if (preset != RoiPreset.Custom)
        {
            var (top, bottom, left, right) = RoiPresetBounds.GetNormalizedBounds(preset);
            _isUpdatingUi = true;
            try
            {
                _engine.CurrentProfile.RoiTopPercent = Math.Round(top * 100.0);
                _engine.CurrentProfile.RoiBottomPercent = Math.Round(bottom * 100.0);
                _engine.CurrentProfile.RoiLeftPercent = Math.Round(left * 100.0);
                _engine.CurrentProfile.RoiRightPercent = Math.Round(right * 100.0);

                if (SliderRoiTop != null) SliderRoiTop.Value = _engine.CurrentProfile.RoiTopPercent;
                if (SliderRoiBottom != null) SliderRoiBottom.Value = _engine.CurrentProfile.RoiBottomPercent;
                if (SliderRoiLeft != null) SliderRoiLeft.Value = _engine.CurrentProfile.RoiLeftPercent;
                if (SliderRoiRight != null) SliderRoiRight.Value = _engine.CurrentProfile.RoiRightPercent;

                UpdateRoiPercentLabels();
            }
            finally
            {
                _isUpdatingUi = false;
            }
        }

        ApplyNormalizedPercentToPixelRegion();
    }

    private void UpdateRoiPercentLabels()
    {
        if (_engine?.CurrentProfile == null) return;
        if (TxtRoiTopVal != null) TxtRoiTopVal.Text = $"%{(int)_engine.CurrentProfile.RoiTopPercent}";
        if (TxtRoiBottomVal != null) TxtRoiBottomVal.Text = $"%{(int)_engine.CurrentProfile.RoiBottomPercent}";
        if (TxtRoiLeftVal != null) TxtRoiLeftVal.Text = $"%{(int)_engine.CurrentProfile.RoiLeftPercent}";
        if (TxtRoiRightVal != null) TxtRoiRightVal.Text = $"%{(int)_engine.CurrentProfile.RoiRightPercent}";
    }

    private void OnRoiPercentSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isUpdatingUi || _engine?.CurrentProfile == null) return;
        if (SliderRoiTop == null || SliderRoiBottom == null || SliderRoiLeft == null || SliderRoiRight == null) return;

        double top = SliderRoiTop.Value;
        double bottom = SliderRoiBottom.Value;
        double left = SliderRoiLeft.Value;
        double right = SliderRoiRight.Value;

        if (top >= bottom - 3.0) bottom = Math.Min(100.0, top + 3.0);
        if (left >= right - 5.0) right = Math.Min(100.0, left + 5.0);

        _engine.CurrentProfile.RoiTopPercent = top;
        _engine.CurrentProfile.RoiBottomPercent = bottom;
        _engine.CurrentProfile.RoiLeftPercent = left;
        _engine.CurrentProfile.RoiRightPercent = right;
        _engine.CurrentProfile.ActivePreset = RoiPreset.Custom;

        UpdateRoiPercentLabels();
        HighlightPresetButton(RoiPreset.Custom);
        ApplyNormalizedPercentToPixelRegion();
    }

    private void OnRefreshPreviewClicked(object sender, RoutedEventArgs e)
    {
        CaptureLivePreview();
        UpdatePreviewRoiBox();
    }

    private void OnPreviewCanvasSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdatePreviewRoiBox();
    }

    private void OnMaskModeChanged(object sender, RoutedEventArgs e)
    {
        if (_engine?.CurrentProfile == null || ChkMaskMode == null) return;

        _engine.CurrentProfile.MaskModeEnabled = ChkMaskMode.IsChecked ?? false;

        if (TxtRoiX != null && TxtRoiY != null && TxtRoiW != null && TxtRoiH != null &&
            int.TryParse(TxtRoiX.Text, out int rx) &&
            int.TryParse(TxtRoiY.Text, out int ry) &&
            int.TryParse(TxtRoiW.Text, out int rw) &&
            int.TryParse(TxtRoiH.Text, out int rh))
        {
            _engine.CurrentProfile.Region = new SubtitleRegion(rx, ry, rw, rh);
        }

        ApplyProfileToOverlay();
    }

    private async void OnGameWindowSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingUi) return;

        int idx = CmbGameWindows.SelectedIndex;
        if (idx < 0) return;

        if (idx < _monitors.Count)
        {
            _engine.TargetWindowHwnd = 0;
            _engine.CurrentProfile.SelectedMonitorIndex = idx;
            _engine.CurrentProfile.TargetWindowTitle = _monitors[idx].DisplayLabel;
        }
        else
        {
            int winIdx = idx - _monitors.Count;
            if (winIdx >= 0 && winIdx < _windows.Count)
            {
                var win = _windows[winIdx];

                // If a profile is bound to this game process, switch to it cleanly before binding HWND
                if (_autoSwitchTracker.IsEnabled)
                {
                    var matched = GameProfileManager.FindMatchingProfileForProcess(win.ProcessName, _profiles);
                    if (matched != null && !string.Equals(matched.Id, _engine.CurrentProfile.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        int matchIdx = _profiles.IndexOf(matched);
                        if (matchIdx >= 0)
                        {
                            Log.Info("PROFILE", $"[TRACE][PROFILE] Auto-switched profile to '{matched.GameName}' via window selection '{win.ProcessName}'");
                            _isAutoSwitchingProfile = true;
                            try
                            {
                                CmbProfiles.SelectedIndex = matchIdx;
                            }
                            finally
                            {
                                _isAutoSwitchingProfile = false;
                            }
                        }
                    }
                }

                _engine.TargetWindowHwnd = win.Hwnd;
                _engine.CurrentProfile.TargetWindowTitle = win.Title;
                WindowHelper.BringWindowToFront(win.Hwnd);
                await Task.Delay(200);
            }
        }

        CaptureLivePreview();
        ApplyNormalizedPercentToPixelRegion();
    }

    private async void OnFocusWindowClicked(object sender, RoutedEventArgs e)
    {
        if (_engine.TargetWindowHwnd != 0)
        {
            WindowHelper.BringWindowToFront(_engine.TargetWindowHwnd);
            await Task.Delay(200);
            CaptureLivePreview();
        }
    }

    private void OnSelectRoiClicked(object sender, RoutedEventArgs e)
    {
        var absoluteRegion = RoiSelectorWindow.ShowMultiMonitorSelector();
        if (absoluteRegion == null) return;

        bool isWindowTracked = _engine.TargetWindowHwnd != 0 && _engine.CurrentProfile.TrackWindowPosition;

        // When targeting monitors directly, auto-detect which monitor contains the drawn ROI center
        if (_engine.TargetWindowHwnd == 0 && _monitors.Count > 0)
        {
            int centerX = absoluteRegion.X + (absoluteRegion.Width / 2);
            int centerY = absoluteRegion.Y + (absoluteRegion.Height / 2);

            for (int i = 0; i < _monitors.Count; i++)
            {
                var m = _monitors[i];
                if (centerX >= m.Left && centerX < m.Left + m.Width &&
                    centerY >= m.Top && centerY < m.Top + m.Height)
                {
                    if (_engine.CurrentProfile.SelectedMonitorIndex != i)
                    {
                        _isUpdatingUi = true;
                        try
                        {
                            _engine.CurrentProfile.SelectedMonitorIndex = i;
                            _engine.CurrentProfile.TargetWindowTitle = m.DisplayLabel;
                            if (CmbGameWindows != null && i < CmbGameWindows.Items.Count)
                            {
                                CmbGameWindows.SelectedIndex = i;
                            }
                        }
                        finally
                        {
                            _isUpdatingUi = false;
                        }
                        CaptureLivePreview();
                    }
                    break;
                }
            }
        }

        var bounds = GetTargetScreenBounds();

        // Convert absolute virtual-screen physical ROI to window-relative when tracking a window (zero double-offset!)
        var storedRegion = VirtualScreenMapper.ToStoredRegion(
            absoluteRegion,
            isWindowTracked,
            bounds.X,
            bounds.Y,
            bounds.Width,
            bounds.Height
        );

        TxtRoiX.Text = storedRegion.X.ToString();
        TxtRoiY.Text = storedRegion.Y.ToString();
        TxtRoiW.Text = storedRegion.Width.ToString();
        TxtRoiH.Text = storedRegion.Height.ToString();

        _engine.CurrentProfile.Region = storedRegion;
        _engine.CurrentProfile.ActivePreset = RoiPreset.Custom;

        // Sync normalized percentages from drawn absolute region relative to active target bounds
        if (bounds.Width > 0 && bounds.Height > 0)
        {
            _isUpdatingUi = true;
            try
            {
                double relLeft = Math.Clamp((double)(absoluteRegion.X - bounds.X) / bounds.Width * 100.0, 0.0, 95.0);
                double relTop = Math.Clamp((double)(absoluteRegion.Y - bounds.Y) / bounds.Height * 100.0, 0.0, 95.0);
                double relRight = Math.Clamp(relLeft + ((double)absoluteRegion.Width / bounds.Width * 100.0), relLeft + 5.0, 100.0);
                double relBottom = Math.Clamp(relTop + ((double)absoluteRegion.Height / bounds.Height * 100.0), relTop + 3.0, 100.0);

                _engine.CurrentProfile.RoiLeftPercent = relLeft;
                _engine.CurrentProfile.RoiTopPercent = relTop;
                _engine.CurrentProfile.RoiRightPercent = relRight;
                _engine.CurrentProfile.RoiBottomPercent = relBottom;

                if (SliderRoiLeft != null) SliderRoiLeft.Value = relLeft;
                if (SliderRoiTop != null) SliderRoiTop.Value = relTop;
                if (SliderRoiRight != null) SliderRoiRight.Value = relRight;
                if (SliderRoiBottom != null) SliderRoiBottom.Value = relBottom;
                UpdateRoiPercentLabels();
            }
            finally
            {
                _isUpdatingUi = false;
            }
        }

        HighlightPresetButton(RoiPreset.Custom);
        UpdatePreviewRoiBox();
        ApplyProfileToOverlay();
    }

    private void OnToggleInteractiveOverlayClicked(object sender, RoutedEventArgs e)
    {
        _isInteractiveOverlayMode = !_isInteractiveOverlayMode;
        if (_isInteractiveOverlayMode)
        {
            _overlay?.Show();
            _overlay?.SetInteractiveMode(true);
            BtnInteractiveOverlay.Content = "🔒 Katmanı Sabitle (Kilitle)";
            BtnInteractiveOverlay.Background = new SolidColorBrush(Color.FromRgb(255, 82, 82));
            BtnInteractiveOverlay.Foreground = Brushes.White;
        }
        else
        {
            if (_overlay != null)
            {
                TxtOverlayX.Text = ((int)_overlay.Left).ToString();
                TxtOverlayY.Text = ((int)_overlay.Top).ToString();
                TxtOverlayW.Text = ((int)_overlay.Width).ToString();
                TxtOverlayH.Text = ((int)_overlay.Height).ToString();

                _engine.CurrentProfile.OverlayX = (int)_overlay.Left;
                _engine.CurrentProfile.OverlayY = (int)_overlay.Top;
                _engine.CurrentProfile.OverlayWidth = (int)_overlay.Width;
                _engine.CurrentProfile.OverlayHeight = (int)_overlay.Height;
                _overlay.SetInteractiveMode(false);
            }

            BtnInteractiveOverlay.Content = "🖐️ Canlı Sürükle / Boyutlandır";
            BtnInteractiveOverlay.Background = new SolidColorBrush(Color.FromRgb(28, 39, 56));
            BtnInteractiveOverlay.Foreground = new SolidColorBrush(Color.FromRgb(0, 229, 255));
        }
    }

    private void ScanPatches()
    {
        try
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string patchesDir = Path.Combine(baseDir, "patches");
            if (Directory.Exists(patchesDir))
            {
                _engine.TranslationManager.PatchDatabase.LoadDirectory(patchesDir);
            }

            string curDir = Directory.GetCurrentDirectory();
            string curPatchesDir = Path.Combine(curDir, "patches");
            if (Directory.Exists(curPatchesDir) && curPatchesDir != patchesDir)
            {
                _engine.TranslationManager.PatchDatabase.LoadDirectory(curPatchesDir);
            }
        }
        catch
        {
            // Ignore scan errors
        }
    }

    private void UpdatePatchStats()
    {
        if (TxtPatchStats != null)
        {
            int patchFileCount = 0;
            try
            {
                string baseDir = AppContext.BaseDirectory;
                string patchesDir = Path.Combine(baseDir, "patches");
                if (Directory.Exists(patchesDir))
                {
                    patchFileCount += Directory.GetFiles(patchesDir, "*.json").Length;
                    patchFileCount += Directory.GetFiles(patchesDir, "*.srt").Length;
                }
                string curPatchesDir = Path.Combine(Directory.GetCurrentDirectory(), "patches");
                if (Directory.Exists(curPatchesDir) && !string.Equals(curPatchesDir, patchesDir, StringComparison.OrdinalIgnoreCase))
                {
                    patchFileCount += Directory.GetFiles(curPatchesDir, "*.json").Length;
                    patchFileCount += Directory.GetFiles(curPatchesDir, "*.srt").Length;
                }
            }
            catch { }

            TxtPatchStats.Text = $"({patchFileCount} yerel dosya • {_engine.TranslationManager.PatchDatabase.TotalReplicas:N0} hazır replik — 0 ms)";
        }
    }

    private void OnScanPatchesClicked(object sender, RoutedEventArgs e)
    {
        ScanPatches();
        UpdatePatchStats();
        MessageBox.Show($"Oyun yama paketleri tarandı!\nToplam {_engine.TranslationManager.PatchDatabase.TotalReplicas:N0} replik hazır ve 0 milisaniye tepki süresiyle aktif.", "VelcoTranslate Yamaları", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OnLoadPatchFileClicked(object sender, RoutedEventArgs e)
    {
        var ofd = new OpenFileDialog
        {
            Title = "Çeviri Paketi veya Altyazı Dosyası Seç (.json, .srt, .velcopack)",
            Filter = "Çeviri Paketleri (*.json;*.srt;*.velcopack)|*.json;*.srt;*.velcopack|Tüm Dosyalar (*.*)|*.*"
        };

        if (ofd.ShowDialog() == true)
        {
            string ext = Path.GetExtension(ofd.FileName).ToLowerInvariant();
            int count = 0;
            if (ext == ".json")
            {
                count = _engine.TranslationManager.PatchDatabase.LoadJsonPatchFile(ofd.FileName);
            }
            else if (ext == ".srt")
            {
                count = _engine.TranslationManager.PatchDatabase.LoadSrtFile(ofd.FileName);
            }
            else if (ext == ".velcopack")
            {
                var doc = VelcoPackService.ImportFromFile(ofd.FileName);
                _engine.TranslationManager.DiskCache.ImportRange(doc.Entries, overwriteExisting: false);
                foreach (var kvp in doc.Entries)
                {
                    _engine.TranslationManager.PatchDatabase.AddDialogue(kvp.Key, kvp.Value);
                }
                count = doc.Entries.Count;
            }

            UpdatePatchStats();
            MessageBox.Show($"'{Path.GetFileName(ofd.FileName)}' dosyasından {count:N0} replik başarıyla yüklendi!\nToplam Hazır Replik: {_engine.TranslationManager.PatchDatabase.TotalReplicas:N0}", "Paket Yüklendi", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void OnProviderRadioChecked(object sender, RoutedEventArgs e)
    {
        if (_engine == null) return;

        if (RbProviderLocal?.IsChecked == true)
        {
            Log.Info("UI", "Provider radio: LocalDictionary selected");
            _engine.TranslationManager.PrimaryProvider = _engine.TranslationManager.LocalDictionary;
            _engine.CurrentProfile.PreferredProvider = "LocalDictionary";
        }
        else if (RbProviderGemini?.IsChecked == true)
        {
            Log.Info("UI", "Provider radio: Gemini selected");
            _engine.TranslationManager.PrimaryProvider = _engine.TranslationManager.GeminiProvider;
            _engine.CurrentProfile.PreferredProvider = "Gemini";
        }
        else if (RbProviderDeepL?.IsChecked == true)
        {
            Log.Info("UI", "Provider radio: DeepL selected");
            _engine.TranslationManager.PrimaryProvider = _engine.TranslationManager.DeepLProvider;
            _engine.CurrentProfile.PreferredProvider = "DeepL";
        }
        else if (RbProviderGoogleWeb?.IsChecked == true)
        {
            Log.Info("UI", "Provider radio: GoogleWeb selected");
            _engine.TranslationManager.SetPrimaryProviderByName("Google");
            _engine.CurrentProfile.PreferredProvider = "GoogleWeb";
        }
        else if (RbProviderCustomAi?.IsChecked == true)
        {
            Log.Info("UI", "Provider radio: CustomAi selected");
            _engine.TranslationManager.PrimaryProvider = _engine.TranslationManager.OpenAiProvider;
            _engine.CurrentProfile.PreferredProvider = "CustomAi";
        }
    }

    private void OnHardwareRadioChecked(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi) return;
        if (RbHardwareGpu?.IsChecked == true)
        {
            Log.Info("UI", "Hardware radio: CpuHigh selected");
            _engine.CurrentProfile.HardwareDevice = "CpuHigh";
        }
        else if (RbHardwareCpu?.IsChecked == true)
        {
            Log.Info("UI", "Hardware radio: CpuLow selected");
            _engine.CurrentProfile.HardwareDevice = "CpuLow";
        }
        SaveAppSettingsAsync();
    }

    private void OnOcrRadioChecked(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi) return;
        if (RbOcrRapid?.IsChecked == true)
        {
            Log.Info("UI", "OCR radio: RapidOcr selected");
            _engine.CurrentProfile.OcrEngine = "RapidOcr";
            _engine.SetOcrEngine(new RapidOcrEngine());
        }
        else if (RbOcrWinRt?.IsChecked == true)
        {
            Log.Info("UI", "OCR radio: WinRt selected");
            _engine.CurrentProfile.OcrEngine = "WinRt";
            _engine.SetOcrEngine(new WinRtOcrEngine());
        }
        UpdateActiveOcrBadge();
        SaveAppSettingsAsync();
    }

    private void OnPreprocessPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingUi || CmbPreprocessPreset.SelectedItem is not ComboBoxItem cbi) return;
        var tag = cbi.Tag?.ToString() ?? "Auto";
        if (!Enum.TryParse<OcrPreprocessPreset>(tag, out var preset)) preset = OcrPreprocessPreset.Auto;
        _engine.SetPreprocessPreset(preset);
        Log.Info("UI", $"PreprocessPreset changed: {preset}");
        SaveAppSettingsAsync();
    }

    private void OnStabilizationChanged(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi) return;
        bool val = ChkEnableStabilization.IsChecked == true;
        _engine.CurrentProfile.EnableTextStabilization = val;
        SaveAppSettingsAsync();
    }

    private void OnForceWinRtOcrChanged(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi) return;
        bool val = ChkForceWinRtOcr.IsChecked == true;
        _engine.CurrentProfile.ForceWinRtOcr = val;
        SaveAppSettingsAsync();
    }

    private async void OnBtnDownloadRapidOcrClicked(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi) return;
        PbRapidOcrDownload.Visibility = Visibility.Visible;
        PbRapidOcrDownload.Value = 0;
        TxtDownloadStatus.Text = "İndirme başlatıldı...";

        try
        {
            var downloader = new ModelDownloaderService();
            var cts = new CancellationTokenSource();
            var result = await downloader.DownloadModelsAsync(
                ModelDownloaderService.DefaultRapidOcrSpecs,
                new Progress<double>(p =>
                {
                    Dispatcher.Invoke(() =>
                    {
                        PbRapidOcrDownload.Value = p;
                        TxtDownloadStatus.Text = $"İndiriliyor... %{p:F0}";
                    });
                }),
                cts.Token);

            if (result.Success)
            {
                TxtDownloadStatus.Text = "RapidOCR modelleri başarıyla indirildi ve doğrulandı.";
                Log.Info("UI", "RapidOCR models downloaded successfully");
            }
            else
            {
                TxtDownloadStatus.Text = $"İndirme başarısız: {result.Message}";
                Log.Warn("UI", $"RapidOCR download failed: {result.Message}");
            }
        }
        catch (Exception ex)
        {
            TxtDownloadStatus.Text = $"İndirme hatası: {ex.Message}";
            Log.Error("UI", $"RapidOCR download failed: {ex.Message}");
        }
        finally
        {
            Dispatcher.Invoke(() => PbRapidOcrDownload.Visibility = Visibility.Collapsed);
        }

        UpdateActiveOcrBadge();
    }

    private void UpdateActiveOcrBadge()
    {
        if (TxtActiveOcrBadge == null) return;

        bool modelsPresent = new ModelDownloaderService().AreAllModelsPresent();
        bool isRapidSelected = _engine.CurrentProfile.OcrEngine.Equals("RapidOcr", StringComparison.OrdinalIgnoreCase);

        if (isRapidSelected && modelsPresent)
        {
            TxtActiveOcrBadge.Text = "RapidOCR (PP-OCRv4, modeller yüklü)";
            TxtActiveOcrBadge.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#34D399"));
        }
        else if (!isRapidSelected && modelsPresent)
        {
            TxtActiveOcrBadge.Text = "WinRT OCR (Aktif — RapidOCR modelleri hazır)";
            TxtActiveOcrBadge.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#38BDF8"));
        }
        else
        {
            TxtActiveOcrBadge.Text = "WinRT OCR (Fallback — RapidOCR modelleri indirilmedi)";
            TxtActiveOcrBadge.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F59E0B"));
        }
    }

    private string GetActiveGeminiKeyFromUi()
    {
        string key = TxtGeminiApiKeyVisible.Visibility == Visibility.Visible
            ? TxtGeminiApiKeyVisible.Text.Trim()
            : PwdGeminiApiKey.Password.Trim();
        if (TxtGeminiApiKeyVisible.Text != key) TxtGeminiApiKeyVisible.Text = key;
        if (PwdGeminiApiKey.Password != key) PwdGeminiApiKey.Password = key;
        return key;
    }

    private string GetActiveDeepLKeyFromUi()
    {
        string key = TxtDeepLApiKeyVisible.Visibility == Visibility.Visible
            ? TxtDeepLApiKeyVisible.Text.Trim()
            : PwdDeepLApiKey.Password.Trim();
        if (TxtDeepLApiKeyVisible.Text != key) TxtDeepLApiKeyVisible.Text = key;
        if (PwdDeepLApiKey.Password != key) PwdDeepLApiKey.Password = key;
        return key;
    }

    private AppSettings BuildUpdatedAppSettings(string? explicitGeminiKey = null, string? explicitDeepLKey = null)
    {
        _appSettings ??= _appSettingsService.Load() ?? new AppSettings();
        var profile = _engine.CurrentProfile;

        if (explicitGeminiKey != null)
        {
            _appSettings.GeminiApiKey = explicitGeminiKey;
        }
        else
        {
            string uiGeminiKey = GetActiveGeminiKeyFromUi();
            if (!string.IsNullOrWhiteSpace(uiGeminiKey))
            {
                _appSettings.GeminiApiKey = uiGeminiKey;
            }
        }

        if (explicitDeepLKey != null)
        {
            _appSettings.DeepLApiKey = explicitDeepLKey;
        }
        else
        {
            string uiDeepLKey = GetActiveDeepLKeyFromUi();
            if (!string.IsNullOrWhiteSpace(uiDeepLKey))
            {
                _appSettings.DeepLApiKey = uiDeepLKey;
            }
        }

        if (profile != null)
        {
            if (!string.IsNullOrWhiteSpace(profile.GeminiModel))
                _appSettings.GeminiModel = profile.GeminiModel;
            _appSettings.OpenAiBaseUrl = profile.OpenAiBaseUrl ?? _appSettings.OpenAiBaseUrl;
            _appSettings.OpenAiModel = profile.OpenAiModel ?? _appSettings.OpenAiModel;
            if (!string.IsNullOrWhiteSpace(profile.PreferredProvider))
                _appSettings.PreferredProvider = profile.PreferredProvider;
            if (!string.IsNullOrWhiteSpace(profile.OcrEngine))
                _appSettings.OcrEngine = profile.OcrEngine;
            if (!string.IsNullOrWhiteSpace(profile.HardwareDevice))
                _appSettings.HardwareDevice = profile.HardwareDevice;
            _appSettings.PreprocessPreset = profile.PreprocessPreset;
            if (!string.IsNullOrWhiteSpace(profile.GameName))
                _appSettings.LastSelectedProfileName = profile.GameName;
            _appSettings.EnableTextStabilization = profile.EnableTextStabilization;
            _appSettings.ForceWinRtOcr = profile.ForceWinRtOcr;
            _appSettings.VisionAiEnabled = profile.VisionAiEnabled;
        }

        _appSettings.AutoSwitchProfileEnabled = ChkAutoSwitchProfile?.IsChecked ?? _autoSwitchTracker.IsEnabled;

        _engine.TranslationManager.GeminiProvider.Settings = _appSettings;
        return _appSettings;
    }

    private void SaveAppSettingsSync(string? explicitGeminiKey = null, string? explicitDeepLKey = null)
    {
        try
        {
            var settings = BuildUpdatedAppSettings(explicitGeminiKey, explicitDeepLKey);
            _appSettingsService.Save(settings);
        }
        catch { }
    }

    private async void SaveAppSettingsAsync(string? explicitGeminiKey = null, string? explicitDeepLKey = null)
    {
        try
        {
            var settings = BuildUpdatedAppSettings(explicitGeminiKey, explicitDeepLKey);
            await _appSettingsService.SaveAsync(settings);
        }
        catch { }
    }

    private void OnVisionModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingUi || CmbVisionMode == null) return;

        var selectedMode = (VisionExecutionMode)Math.Clamp(CmbVisionMode.SelectedIndex, 0, 2);
        bool enablesVision = selectedMode != VisionExecutionMode.Off;

        _appSettings ??= _appSettingsService.Load() ?? new AppSettings();

        if (enablesVision && !_appSettings.VisionPrivacyConsentAccepted)
        {
            var res = MessageBox.Show(
                "Bağlamsal Vision AI Modu Hakkında:\n\nBu mod açıkken, ekrandaki seçili altyazı bölgesi metin tanıma ve Türkçe çeviri amacıyla doğrudan Google Gemini Vision API'sine iletilir.\n\nKişisel veri veya şifre alanlarını kapsama almayınız. Bu özelliği etkinleştirmeyi onaylıyor musunuz?",
                "Vision AI Gizlilik Onayı",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (res != MessageBoxResult.Yes)
            {
                _isUpdatingUi = true;
                CmbVisionMode.SelectedIndex = (int)_engine.CurrentProfile.VisionMode;
                _isUpdatingUi = false;
                return;
            }

            _appSettings.VisionPrivacyConsentAccepted = true;
        }

        _engine.CurrentProfile.VisionMode = selectedMode;
        Log.Info("UI", $"[TRACE][UI] VisionMode changed via UI: {selectedMode}");
        _appSettings.VisionAiEnabled = enablesVision;
        _engine.TranslationManager.GeminiProvider.Settings = _appSettings;

        if (string.IsNullOrWhiteSpace(_engine.TranslationManager.GeminiProvider.ApiKey))
        {
            string key = GetActiveGeminiKeyFromUi();
            if (!string.IsNullOrWhiteSpace(key))
            {
                _engine.TranslationManager.GeminiProvider.ApiKey = key;
                _engine.CurrentProfile.GeminiApiKey = key;
            }
        }
        UpdateVisionQuotaBadge();
        SaveAppSettingsAsync();
        _ = _profileStorage.SaveAsync(_engine.CurrentProfile);
    }

    private void UpdateVisionQuotaBadge()
    {
        if (TxtVisionQuotaBadge == null || _appSettings == null) return;
        TxtVisionQuotaBadge.Text = _appSettings.DailyVisionRequestLimit <= 0
            ? $"Kota: {_appSettings.VisionUsageCount}/∞"
            : $"Kota: {_appSettings.VisionUsageCount}/{_appSettings.DailyVisionRequestLimit}";
    }

    private void SyncVisionDailyLimitCombo(int dailyLimit)
    {
        if (CmbVisionDailyLimit == null) return;

        string targetTag = dailyLimit <= 0 ? "0" : dailyLimit.ToString();
        int matchIdx = -1;
        for (int i = 0; i < CmbVisionDailyLimit.Items.Count; i++)
        {
            if (CmbVisionDailyLimit.Items[i] is ComboBoxItem cbi &&
                string.Equals(cbi.Tag?.ToString(), targetTag, StringComparison.Ordinal))
            {
                matchIdx = i;
                break;
            }
        }

        if (matchIdx < 0)
        {
            // Fallback to 500 (index 1) for legacy non-preset positive values
            matchIdx = 1;
        }

        CmbVisionDailyLimit.SelectedIndex = matchIdx;
    }

    private void OnVisionDailyLimitChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingUi || CmbVisionDailyLimit?.SelectedItem is not ComboBoxItem cbi) return;
        if (!int.TryParse(cbi.Tag?.ToString(), out int limit)) limit = 500;

        _appSettings ??= _appSettingsService.Load() ?? new AppSettings();
        _appSettings.DailyVisionRequestLimit = limit;
        _engine.TranslationManager.GeminiProvider.Settings = _appSettings;

        Log.Info("UI", $"[TRACE][UI] DailyVisionRequestLimit changed via UI: {(limit <= 0 ? "Unlimited" : limit.ToString())}");
        UpdateVisionQuotaBadge();
        SaveAppSettingsAsync();
    }

    private string GetSelectedGeminiModelId()
    {
        if (CmbGeminiModel.SelectedValue is string val && !string.IsNullOrWhiteSpace(val))
        {
            return GeminiTranslationProvider.NormalizeModelName(val);
        }
        if (CmbGeminiModel.SelectedItem is GeminiModelItem item)
        {
            return GeminiTranslationProvider.NormalizeModelName(item.ModelId);
        }
        if (CmbGeminiModel.SelectedItem is ComboBoxItem cbi && cbi.Content is string s && !string.IsNullOrWhiteSpace(s))
        {
            return GeminiTranslationProvider.NormalizeModelName(s);
        }
        return GeminiTranslationProvider.DefaultModelName;
    }

    private void SetSelectedGeminiModel(string modelId)
    {
        modelId = GeminiTranslationProvider.NormalizeModelName(modelId);

        if (CmbGeminiModel.ItemsSource is IEnumerable<GeminiModelItem> items)
        {
            var match = items.FirstOrDefault(m => string.Equals(m.ModelId, modelId, StringComparison.OrdinalIgnoreCase));
            if (match != null)
            {
                CmbGeminiModel.SelectedItem = match;
                return;
            }
        }

        CmbGeminiModel.SelectedValue = modelId;
        if (CmbGeminiModel.SelectedIndex < 0 && CmbGeminiModel.Items.Count > 0)
        {
            CmbGeminiModel.SelectedIndex = 0;
        }
    }

    private async void OnSaveGeminiKeyClicked(object sender, RoutedEventArgs e)
    {
        string key = GetActiveGeminiKeyFromUi();
        string model = GetSelectedGeminiModelId();

        _engine.CurrentProfile.GeminiApiKey = key;
        _engine.CurrentProfile.GeminiModel = model;
        _engine.TranslationManager.GeminiProvider.ApiKey = key;
        _engine.TranslationManager.GeminiProvider.ModelName = model;
        _engine.TranslationManager.GeminiProvider.Settings = _appSettings;

        if (RbProviderGemini != null) RbProviderGemini.IsChecked = true;
        _engine.TranslationManager.PrimaryProvider = _engine.TranslationManager.GeminiProvider;

        if (!string.IsNullOrWhiteSpace(key))
        {
            try
            {
                BtnSaveGeminiKey.IsEnabled = false;
                BtnSaveGeminiKey.Content = "⏳ Modeller Alınıyor...";

                var models = await _engine.TranslationManager.GeminiProvider.FetchAvailableModelsAsync(key);
                if (models != null && models.Count > 0)
                {
                    CmbGeminiModel.ItemsSource = models;
                    SetSelectedGeminiModel(model);
                }
            }
            catch { }
            finally
            {
                BtnSaveGeminiKey.IsEnabled = true;
                BtnSaveGeminiKey.Content = "💾 Kaydet ve Aktif Et";
            }
        }

        _engine.CurrentProfile.PreferredProvider = "Gemini";
        SaveLastSelectedProfileName(_engine.CurrentProfile.GameName);

        // Global ayarları diske kalıcı yaz (tüm alanları koruyarak)
        SaveAppSettingsAsync(explicitGeminiKey: key);

        MessageBox.Show("Google AI Studio Gemini API anahtarı ve modeli başarıyla kaydedildi ve aktif çeviri motoru yapıldı!", "Google Gemini", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OnOpenAiStudioLinkClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://aistudio.google.com/app/apikey") { UseShellExecute = true });
        }
        catch { }
    }

    private void OnSaveDeepLKeyClicked(object sender, RoutedEventArgs e)
    {
        string key = GetActiveDeepLKeyFromUi();
        _engine.CurrentProfile.DeepLApiKey = key;
        _engine.TranslationManager.DeepLProvider.ApiKey = key;

        if (RbProviderDeepL != null) RbProviderDeepL.IsChecked = true;
        _engine.TranslationManager.PrimaryProvider = _engine.TranslationManager.DeepLProvider;
        _engine.CurrentProfile.PreferredProvider = "DeepL";

        // Global ayarları diske kalıcı yaz (tüm alanları koruyarak)
        SaveAppSettingsAsync(explicitDeepLKey: key);

        MessageBox.Show("DeepL API anahtarı başarıyla kaydedildi ve aktif çeviri motoru yapıldı!", "DeepL", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OnToggleGeminiVisibilityClicked(object sender, RoutedEventArgs e)
    {
        bool hidden = PwdGeminiApiKey.Visibility == Visibility.Visible;
        if (hidden)
        {
            TxtGeminiApiKeyVisible.Text = PwdGeminiApiKey.Password;
            TxtGeminiApiKeyVisible.Visibility = Visibility.Visible;
            PwdGeminiApiKey.Visibility = Visibility.Collapsed;
            (sender as Button)!.Content = "🙈";
        }
        else
        {
            PwdGeminiApiKey.Password = TxtGeminiApiKeyVisible.Text;
            PwdGeminiApiKey.Visibility = Visibility.Visible;
            TxtGeminiApiKeyVisible.Visibility = Visibility.Collapsed;
            (sender as Button)!.Content = "👁️";
        }
    }

    private void OnToggleDeepLVisibilityClicked(object sender, RoutedEventArgs e)
    {
        bool hidden = PwdDeepLApiKey.Visibility == Visibility.Visible;
        if (hidden)
        {
            TxtDeepLApiKeyVisible.Text = PwdDeepLApiKey.Password;
            TxtDeepLApiKeyVisible.Visibility = Visibility.Visible;
            PwdDeepLApiKey.Visibility = Visibility.Collapsed;
            (sender as Button)!.Content = "🙈";
        }
        else
        {
            PwdDeepLApiKey.Password = TxtDeepLApiKeyVisible.Text;
            PwdDeepLApiKey.Visibility = Visibility.Visible;
            TxtDeepLApiKeyVisible.Visibility = Visibility.Collapsed;
            (sender as Button)!.Content = "👁️";
        }
    }

    private void OnOpenDeepLLinkClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://www.deepl.com/pro-api") { UseShellExecute = true });
        }
        catch { }
    }

    private void OnClearCacheClicked(object sender, RoutedEventArgs e)
    {
        _engine.ClearCache();
        TxtCacheHit.Text = "Temizlendi (0 ms)";
        MessageBox.Show("Çeviri önbelleği (bellek ve disk) başarıyla temizlendi.", "VelcoTranslate", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OnMinBaseMsChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtMinBaseMsVal != null) TxtMinBaseMsVal.Text = $"{(int)e.NewValue} ms";
        if (_engine?.CurrentProfile != null)
        {
            _engine.CurrentProfile.MinDisplayTimeBaseMs = (int)e.NewValue;
        }
    }

    private void OnPerWordMsChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtPerWordMsVal != null) TxtPerWordMsVal.Text = $"{(int)e.NewValue} ms";
        if (_engine?.CurrentProfile != null)
        {
            _engine.CurrentProfile.MinDisplayTimePerWordMs = (int)e.NewValue;
        }
    }

    private void SyncProfileFromUi()
    {
        if (int.TryParse(TxtRoiX.Text, out int rx) &&
            int.TryParse(TxtRoiY.Text, out int ry) &&
            int.TryParse(TxtRoiW.Text, out int rw) &&
            int.TryParse(TxtRoiH.Text, out int rh))
        {
            _engine.CurrentProfile.Region = new SubtitleRegion(rx, ry, rw, rh);
        }

        if (int.TryParse(TxtOverlayX.Text, out int ox) &&
            int.TryParse(TxtOverlayY.Text, out int oy) &&
            int.TryParse(TxtOverlayW.Text, out int ow) &&
            int.TryParse(TxtOverlayH.Text, out int oh))
        {
            _engine.CurrentProfile.OverlayX = ox;
            _engine.CurrentProfile.OverlayY = oy;
            _engine.CurrentProfile.OverlayWidth = ow;
            _engine.CurrentProfile.OverlayHeight = oh;
        }

        _engine.CurrentProfile.LuminanceThreshold = (byte)SliderThreshold.Value;
        _engine.CurrentProfile.DetectYellowSubtitles = ChkYellowSubtitles.IsChecked ?? true;
        _engine.CurrentProfile.MaskModeEnabled = ChkMaskMode.IsChecked ?? false;
        _engine.CurrentProfile.StabilityDebounceMs = (int)SliderDebounce.Value;
        _engine.CurrentProfile.TrackWindowPosition = ChkTrackWindowPosition.IsChecked ?? true;

        _engine.CurrentProfile.AutoSyncWithGameSubtitles = ChkAutoSync.IsChecked ?? true;
        _engine.CurrentProfile.MinDisplayTimeBaseMs = (int)SliderMinBaseMs.Value;
        _engine.CurrentProfile.MinDisplayTimePerWordMs = (int)SliderPerWordMs.Value;

        string geminiKey = GetActiveGeminiKeyFromUi();
        _engine.CurrentProfile.GeminiApiKey = geminiKey;
        _engine.CurrentProfile.GeminiModel = GetSelectedGeminiModelId();
        _engine.TranslationManager.GeminiProvider.ApiKey = _engine.CurrentProfile.GeminiApiKey;
        _engine.TranslationManager.GeminiProvider.ModelName = _engine.CurrentProfile.GeminiModel;

        string deepLKey = GetActiveDeepLKeyFromUi();
        _engine.CurrentProfile.DeepLApiKey = deepLKey;
        _engine.TranslationManager.DeepLProvider.ApiKey = _engine.CurrentProfile.DeepLApiKey;

        _engine.CurrentProfile.OpenAiBaseUrl = TxtOpenAiUrl.Text.Trim();
        CommitValidatedLocalLlmModel(showWarning: false);
        _engine.TranslationManager.OpenAiProvider.BaseUrl = _engine.CurrentProfile.OpenAiBaseUrl;
        _engine.CurrentProfile.EnableSecondaryRoi = ChkEnableSecondaryRoi?.IsChecked ?? false;
        _engine.CurrentProfile.EnableDialogueContext = ChkEnableDialogueContext?.IsChecked ?? true;
        _engine.TranslationManager.EnableDialogueContext = _engine.CurrentProfile.EnableDialogueContext;
        _engine.TranslationManager.SmartAutoRoutingEnabled = ChkSmartAutoRouting?.IsChecked ?? true;

        _engine.CurrentProfile.FontSize = SliderFontSize.Value;
        _engine.CurrentProfile.TextColor = TxtTextColor.Text.Trim();
        _engine.CurrentProfile.TextStrokeColor = TxtStrokeColor.Text.Trim();
        _engine.CurrentProfile.TextStrokeThickness = SliderStroke.Value;
        _engine.CurrentProfile.OverlayOpacity = SliderOpacity.Value;
        _engine.CurrentProfile.OverlayCornerRadius = SliderCornerRadius.Value;
        _engine.CurrentProfile.PlacementMode = (SubtitlePlacement)Math.Clamp(CmbPlacementMode?.SelectedIndex ?? 0, 0, 3);
        _engine.CurrentProfile.FixedBottomOffsetPercent = SliderFixedBottomOffset?.Value ?? 7.0;
        _engine.CurrentProfile.OverlayVisible = ChkOverlayVisible?.IsChecked ?? true;
        _engine.CurrentProfile.ShowInScreenCapture = ChkShowInCapture?.IsChecked ?? true;
        _engine.CurrentProfile.IsBold = ChkIsBold?.IsChecked ?? true;
        _engine.CurrentProfile.ColorizeSpeakerName = ChkColorizeSpeaker?.IsChecked ?? true;
        _engine.CurrentProfile.ShowBorderFrame = ChkShowBorderFrame?.IsChecked ?? true;
        _engine.CurrentProfile.BarWidthPercent = (int)(SliderBarWidth?.Value ?? 0);
        _engine.CurrentProfile.BarPaddingPx = (int)(SliderBarPadding?.Value ?? 12);
        _engine.CurrentProfile.AutoMatchGameFontSize = ChkAutoMatchFontSize?.IsChecked ?? true;
        _engine.CurrentProfile.MaskMicroFitEnabled = ChkMaskMicroFit?.IsChecked ?? true;
        _engine.CurrentProfile.AdaptiveMaskColorEnabled = ChkAdaptiveMaskColor?.IsChecked ?? true;
        _engine.CurrentProfile.SmoothTransitionsEnabled = ChkSmoothTransitions?.IsChecked ?? true;
        _engine.CurrentProfile.ShowCacheIndicator = ChkShowCacheBadge?.IsChecked ?? false;

        _engine.CurrentProfile.TtsEnabled = ChkTtsEnabled.IsChecked ?? false;
        _engine.CurrentProfile.TtsVolume = SliderTtsVolume.Value / 100.0;
        _engine.TtsService.IsEnabled = _engine.CurrentProfile.TtsEnabled;
        _engine.TtsService.Volume = _engine.CurrentProfile.TtsVolume;

        if (CmbPreprocessPreset?.SelectedItem is ComboBoxItem cbi &&
            Enum.TryParse<OcrPreprocessPreset>(cbi.Tag?.ToString(), out var preset))
        {
            _engine.CurrentProfile.PreprocessPreset = preset;
            _engine.SetPreprocessPreset(preset);
        }

        if (CmbVisionMode != null)
        {
            _engine.CurrentProfile.VisionMode = (VisionExecutionMode)Math.Clamp(CmbVisionMode.SelectedIndex, 0, 2);
        }

        ApplyProfileToOverlay();
    }

    private void OnProfileChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CmbProfiles.SelectedIndex >= 0 && CmbProfiles.SelectedIndex < _profiles.Count)
        {
            var p = _profiles[CmbProfiles.SelectedIndex];
            _engine.CurrentProfile = p;
            Log.Info("UI", $"[TRACE][UI] Profile changed to '{p.GameName}', VisionMode={p.VisionMode}");

            TxtRoiX.Text = p.Region.X.ToString();
            TxtRoiY.Text = p.Region.Y.ToString();
            TxtRoiW.Text = p.Region.Width.ToString();
            TxtRoiH.Text = p.Region.Height.ToString();

            TxtOverlayX.Text = p.OverlayX.ToString();
            TxtOverlayY.Text = p.OverlayY.ToString();
            TxtOverlayW.Text = p.OverlayWidth.ToString();
            TxtOverlayH.Text = p.OverlayHeight.ToString();

            SliderThreshold.Value = p.LuminanceThreshold;
            ChkYellowSubtitles.IsChecked = p.DetectYellowSubtitles;
            ChkMaskMode.IsChecked = p.MaskModeEnabled;
            SliderDebounce.Value = p.StabilityDebounceMs;
            ChkTrackWindowPosition.IsChecked = p.TrackWindowPosition;

            ChkAutoSync.IsChecked = p.AutoSyncWithGameSubtitles;
            SliderMinBaseMs.Value = p.MinDisplayTimeBaseMs;
            SliderPerWordMs.Value = p.MinDisplayTimePerWordMs;

            string activeGeminiKey = !string.IsNullOrWhiteSpace(_appSettings?.GeminiApiKey)
                ? _appSettings.GeminiApiKey
                : !string.IsNullOrWhiteSpace(GetActiveGeminiKeyFromUi())
                    ? GetActiveGeminiKeyFromUi()
                    : !string.IsNullOrWhiteSpace(_engine.TranslationManager.GeminiProvider.ApiKey)
                        ? _engine.TranslationManager.GeminiProvider.ApiKey
                        : p.GeminiApiKey;

            if (!string.IsNullOrWhiteSpace(activeGeminiKey))
            {
                p.GeminiApiKey = activeGeminiKey;
                PwdGeminiApiKey.Password = activeGeminiKey;
                TxtGeminiApiKeyVisible.Text = activeGeminiKey;
                _engine.TranslationManager.GeminiProvider.ApiKey = activeGeminiKey;
            }

            string activeGeminiModel = !string.IsNullOrWhiteSpace(p.GeminiModel)
                ? p.GeminiModel
                : (_appSettings?.GeminiModel ?? "gemini-2.5-flash");
            SetSelectedGeminiModel(activeGeminiModel);
            _engine.TranslationManager.GeminiProvider.ModelName = activeGeminiModel;

            string activeDeepLKey = !string.IsNullOrWhiteSpace(_appSettings?.DeepLApiKey)
                ? _appSettings.DeepLApiKey
                : !string.IsNullOrWhiteSpace(GetActiveDeepLKeyFromUi())
                    ? GetActiveDeepLKeyFromUi()
                    : !string.IsNullOrWhiteSpace(_engine.TranslationManager.DeepLProvider.ApiKey)
                        ? _engine.TranslationManager.DeepLProvider.ApiKey
                        : p.DeepLApiKey;

            if (!string.IsNullOrWhiteSpace(activeDeepLKey))
            {
                p.DeepLApiKey = activeDeepLKey;
                PwdDeepLApiKey.Password = activeDeepLKey;
                TxtDeepLApiKeyVisible.Text = activeDeepLKey;
                _engine.TranslationManager.DeepLProvider.ApiKey = activeDeepLKey;
            }

            TxtOpenAiUrl.Text = !string.IsNullOrWhiteSpace(_appSettings?.OpenAiBaseUrl) ? _appSettings.OpenAiBaseUrl : p.OpenAiBaseUrl;
            CmbOpenAiModel.Text = !string.IsNullOrWhiteSpace(_appSettings?.OpenAiModel) ? _appSettings.OpenAiModel : p.OpenAiModel;
            SyncOpenAiProvider(p);
            SyncGlossaryFromProfile(p);

            if (p.PreferredProvider.Contains("Local") || p.PreferredProvider.Contains("Yerel"))
            {
                if (RbProviderLocal != null) RbProviderLocal.IsChecked = true;
            }
            else if (p.PreferredProvider.Contains("DeepL"))
            {
                if (RbProviderDeepL != null) RbProviderDeepL.IsChecked = true;
            }
            else if (p.PreferredProvider.Contains("Google") || p.PreferredProvider.Contains("Web"))
            {
                if (RbProviderGoogleWeb != null) RbProviderGoogleWeb.IsChecked = true;
            }
            else if (p.PreferredProvider.Contains("Custom") || p.PreferredProvider.Contains("OpenAI"))
            {
                if (RbProviderCustomAi != null) RbProviderCustomAi.IsChecked = true;
            }
            else
            {
                if (RbProviderGemini != null) RbProviderGemini.IsChecked = true;
            }

            _isUpdatingUi = true;
            try
            {
                SliderFontSize.Value = p.FontSize;
                TxtTextColor.Text = p.TextColor;
                TxtStrokeColor.Text = p.TextStrokeColor;
                SliderStroke.Value = p.TextStrokeThickness;
                SliderOpacity.Value = p.OverlayOpacity;
                SliderCornerRadius.Value = p.OverlayCornerRadius;

                if (CmbPlacementMode != null) CmbPlacementMode.SelectedIndex = (int)p.PlacementMode;
                if (SliderFixedBottomOffset != null) SliderFixedBottomOffset.Value = p.FixedBottomOffsetPercent;
                if (ChkOverlayVisible != null) ChkOverlayVisible.IsChecked = p.OverlayVisible;
                if (ChkShowInCapture != null) ChkShowInCapture.IsChecked = p.ShowInScreenCapture;
                if (ChkIsBold != null) ChkIsBold.IsChecked = p.IsBold;
                if (ChkColorizeSpeaker != null) ChkColorizeSpeaker.IsChecked = p.ColorizeSpeakerName;
                if (ChkShowBorderFrame != null) ChkShowBorderFrame.IsChecked = p.ShowBorderFrame;
                if (SliderBarWidth != null) SliderBarWidth.Value = p.BarWidthPercent;
                if (SliderBarPadding != null) SliderBarPadding.Value = p.BarPaddingPx;
                if (ChkQuickTts != null) ChkQuickTts.IsChecked = p.TtsEnabled;
                if (ChkAutoMatchFontSize != null) ChkAutoMatchFontSize.IsChecked = p.AutoMatchGameFontSize;
                if (ChkMaskMicroFit != null) ChkMaskMicroFit.IsChecked = p.MaskMicroFitEnabled;
                if (ChkAdaptiveMaskColor != null) ChkAdaptiveMaskColor.IsChecked = p.AdaptiveMaskColorEnabled;
                if (ChkSmoothTransitions != null) ChkSmoothTransitions.IsChecked = p.SmoothTransitionsEnabled;
                if (ChkShowCacheBadge != null) ChkShowCacheBadge.IsChecked = p.ShowCacheIndicator;
                HighlightStylePresetButton(p.StylePreset);
                _overlay?.ResetFontSmoothing();

                if (SliderRoiTop != null) SliderRoiTop.Value = p.RoiTopPercent;
                if (SliderRoiBottom != null) SliderRoiBottom.Value = p.RoiBottomPercent;
                if (SliderRoiLeft != null) SliderRoiLeft.Value = p.RoiLeftPercent;
                if (SliderRoiRight != null) SliderRoiRight.Value = p.RoiRightPercent;
                if (ChkEnableSecondaryRoi != null) ChkEnableSecondaryRoi.IsChecked = p.EnableSecondaryRoi;
                if (ChkEnableDialogueContext != null) ChkEnableDialogueContext.IsChecked = p.EnableDialogueContext;
                if (ChkSmartAutoRouting != null) ChkSmartAutoRouting.IsChecked = _engine.TranslationManager.SmartAutoRoutingEnabled;
                if (TxtSecondaryRoiCoords != null) TxtSecondaryRoiCoords.Text = $"{p.SecondaryRegion.X},{p.SecondaryRegion.Y} ({p.SecondaryRegion.Width}×{p.SecondaryRegion.Height})";
                UpdateRoiPercentLabels();
                HighlightPresetButton(p.ActivePreset);

                ChkTtsEnabled.IsChecked = p.TtsEnabled;
                SliderTtsVolume.Value = p.TtsVolume * 100.0;
                if (CmbVisionMode != null) CmbVisionMode.SelectedIndex = (int)p.VisionMode;
                if (CmbPreprocessPreset != null) CmbPreprocessPreset.SelectedIndex = (int)p.PreprocessPreset;

                bool isRapidOcr = string.Equals(p.OcrEngine, "RapidOcr", StringComparison.OrdinalIgnoreCase);
                if (RbOcrRapid != null) RbOcrRapid.IsChecked = isRapidOcr;
                if (RbOcrWinRt != null) RbOcrWinRt.IsChecked = !isRapidOcr;
            }
            finally
            {
                _isUpdatingUi = false;
            }

            if (!_isAutoSwitchingProfile)
            {
                _autoSwitchTracker.NotifyManualProfileSelection();
            }

            UpdateActiveOcrBadge();
            UpdateProfileManagementUi();
            RefreshGlossaryUi();
            UpdatePreviewRoiBox();
            ApplyProfileToOverlay();

            SaveLastSelectedProfileName(p.GameName);
        }
    }

    private void RefreshGlossaryUi()
    {
        LstGlossaryTerms.Items.Clear();
        foreach (var kvp in _engine.CurrentProfile.GlossaryTerms)
        {
            LstGlossaryTerms.Items.Add(new GlossaryItem(kvp.Key, kvp.Value));
        }
    }

    private void OnAddGlossaryTermClicked(object sender, RoutedEventArgs e)
    {
        string orig = TxtGlossaryOrig.Text.Trim();
        string trans = TxtGlossaryTrans.Text.Trim();

        if (!string.IsNullOrWhiteSpace(orig))
        {
            _engine.CurrentProfile.GlossaryTerms[orig] = string.IsNullOrWhiteSpace(trans) ? orig : trans;
            _engine.TranslationManager.Glossary.AddOrUpdateTerm(orig, trans);
            TxtGlossaryOrig.Clear();
            TxtGlossaryTrans.Clear();
            RefreshGlossaryUi();
        }
    }

    private void OnDeleteGlossaryTermClicked(object sender, RoutedEventArgs e)
    {
        if (LstGlossaryTerms.SelectedItem is GlossaryItem item)
        {
            _engine.CurrentProfile.GlossaryTerms.Remove(item.Key);
            _engine.TranslationManager.Glossary.RemoveTerm(item.Key);
            RefreshGlossaryUi();
        }
    }

    private async void OnTestTtsClicked(object sender, RoutedEventArgs e)
    {
        _engine.TtsService.IsEnabled = true;
        _engine.TtsService.Volume = SliderTtsVolume.Value / 100.0;
        await _engine.TtsService.SpeakAsync("VelcoTranslate oyun altyazı seslendirmesi başarıyla çalışıyor.");
    }

    private IEnumerable<string> GetRunningProcessNamesForDialog()
    {
        try
        {
            var fresh = WindowHelper.GetRunningWindows();
            if (fresh.Count > 0)
            {
                return fresh.Select(w => w.ProcessName);
            }
        }
        catch { }

        return _windows.Select(w => w.ProcessName);
    }

    private void UpdateProfileManagementUi()
    {
        if (TxtBoundProcessBadge != null && _engine?.CurrentProfile != null)
        {
            string norm = GameProfileManager.NormalizeProcessName(_engine.CurrentProfile.TargetProcessName);
            string procText = norm.Equals("All", StringComparison.OrdinalIgnoreCase)
                ? "Bağlı Süreç: Yok (Genel)"
                : $"Bağlı Süreç: {norm}.exe";

            if (_engine.CurrentProfile.HotkeyVk != 0)
            {
                string hotkeyLabel = GameProfileManager.FormatHotkeyDisplay(
                    _engine.CurrentProfile.HotkeyModifiers,
                    _engine.CurrentProfile.HotkeyVk);
                TxtBoundProcessBadge.Text = $"{procText}  •  Kısayol: {hotkeyLabel}";
            }
            else
            {
                TxtBoundProcessBadge.Text = procText;
            }

            bool hasHighlight = !norm.Equals("All", StringComparison.OrdinalIgnoreCase) || _engine.CurrentProfile.HotkeyVk != 0;
            TxtBoundProcessBadge.Foreground = hasHighlight
                ? new SolidColorBrush(Color.FromRgb(0, 229, 255))
                : new SolidColorBrush(Color.FromRgb(143, 155, 179));
        }

        if (BtnDeleteProfile != null)
        {
            BtnDeleteProfile.IsEnabled = GameProfileManager.CanDeleteProfile(_profiles);
            BtnDeleteProfile.Opacity = BtnDeleteProfile.IsEnabled ? 1.0 : 0.45;
        }
    }

    private void RebuildProfilesComboAndSelect(int targetIndex, bool isManual)
    {
        if (_profiles.Count == 0) return;
        int safeIdx = Math.Clamp(targetIndex, 0, _profiles.Count - 1);

        _isAutoSwitchingProfile = !isManual;
        try
        {
            CmbProfiles.Items.Clear();
            foreach (var p in _profiles)
            {
                CmbProfiles.Items.Add(p.GameName);
            }
            CmbProfiles.SelectedIndex = safeIdx;
        }
        finally
        {
            _isAutoSwitchingProfile = false;
        }

        SyncProfileHotkeysToService();
        UpdateProfileManagementUi();
    }

    private void OnAutoSwitchProfileChanged(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi) return;
        bool enabled = ChkAutoSwitchProfile?.IsChecked ?? true;
        _autoSwitchTracker.IsEnabled = enabled;
        _appSettings ??= _appSettingsService.Load() ?? new AppSettings();
        _appSettings.AutoSwitchProfileEnabled = enabled;
        Log.Info("PROFILE", $"[TRACE][PROFILE] Auto-switch enabled={enabled}");
        SaveAppSettingsAsync();
    }

    private void OnAutoSwitchTimerTick(object? sender, EventArgs e)
    {
        if (!_autoSwitchTracker.IsEnabled || _isUpdatingUi || _profiles.Count <= 1)
            return;

        var fg = WindowHelper.GetForegroundProcessInfo();
        if (fg == null) return;

        var matched = _autoSwitchTracker.EvaluateForegroundProcess(
            fg.Value.ProcessName,
            _engine.CurrentProfile,
            _profiles);

        if (matched == null) return;

        int idx = _profiles.IndexOf(matched);
        if (idx < 0) return;

        Log.Info("PROFILE", $"[TRACE][PROFILE] Auto-switched profile to '{matched.GameName}' (process='{fg.Value.ProcessName}', hwnd=0x{fg.Value.Hwnd:X})");

        _isAutoSwitchingProfile = true;
        try
        {
            CmbProfiles.SelectedIndex = idx;
        }
        finally
        {
            _isAutoSwitchingProfile = false;
        }

        _engine.TargetWindowHwnd = fg.Value.Hwnd;
        ApplyProfileToOverlay();
    }

    private void OnNewProfileClicked(object sender, RoutedEventArgs e)
    {
        SyncProfileFromUi();

        string defaultName = $"Özel Oyun {_profiles.Count + 1}";
        var dialog = new ProfileEditorDialog(
            ProfileEditorMode.Create,
            _profiles,
            GetRunningProcessNamesForDialog(),
            initialName: defaultName,
            initialProcessName: "All")
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true)
        {
            var newProfile = GameProfileManager.CreateProfile(
                dialog.ProfileName,
                dialog.SelectedTemplate,
                _engine.CurrentProfile,
                dialog.TargetProcessName);
            newProfile.HotkeyModifiers = dialog.HotkeyModifiers;
            newProfile.HotkeyVk = dialog.HotkeyVk;

            _profiles.Add(newProfile);
            _profileStorage.SaveAsync(newProfile).GetAwaiter().GetResult();
            RebuildProfilesComboAndSelect(_profiles.Count - 1, isManual: true);
            Log.Info("PROFILE", $"[TRACE][PROFILE] Created profile '{newProfile.GameName}' (template={dialog.SelectedTemplate}, process='{newProfile.TargetProcessName}', hotkey='{GameProfileManager.FormatHotkeyDisplay(newProfile.HotkeyModifiers, newProfile.HotkeyVk)}')");
        }
    }

    private void OnRenameProfileClicked(object sender, RoutedEventArgs e)
    {
        var current = _engine.CurrentProfile;
        if (current == null) return;

        SyncProfileFromUi();

        var dialog = new ProfileEditorDialog(
            ProfileEditorMode.RenameOrBind,
            _profiles,
            GetRunningProcessNamesForDialog(),
            initialName: current.GameName,
            initialProcessName: current.TargetProcessName,
            excludeProfileId: current.Id,
            initialHotkeyModifiers: current.HotkeyModifiers,
            initialHotkeyVk: current.HotkeyVk)
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true)
        {
            var validation = GameProfileManager.RenameProfile(current, dialog.ProfileName, _profiles);
            if (!validation.IsValid)
            {
                MessageBox.Show(validation.ErrorMessage, "Geçersiz Profil Adı", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            current.TargetProcessName = dialog.TargetProcessName;
            current.HotkeyModifiers = dialog.HotkeyModifiers;
            current.HotkeyVk = dialog.HotkeyVk;
            _profileStorage.SaveAsync(current).GetAwaiter().GetResult();

            int idx = _profiles.IndexOf(current);
            RebuildProfilesComboAndSelect(idx, isManual: false);
            SaveLastSelectedProfileName(current.GameName);
            SaveAppSettingsAsync();
            Log.Info("PROFILE", $"[TRACE][PROFILE] Renamed/rebound profile '{current.GameName}' (process='{current.TargetProcessName}', hotkey='{GameProfileManager.FormatHotkeyDisplay(current.HotkeyModifiers, current.HotkeyVk)}')");
        }
    }

    private void OnDuplicateProfileClicked(object sender, RoutedEventArgs e)
    {
        var current = _engine.CurrentProfile;
        if (current == null) return;

        SyncProfileFromUi();

        string suggested = $"{current.GameName} (Kopya)";
        int suffix = 2;
        while (!GameProfileManager.ValidateProfileName(suggested, _profiles).IsValid)
        {
            suggested = $"{current.GameName} (Kopya {suffix++})";
        }

        var dialog = new ProfileEditorDialog(
            ProfileEditorMode.Duplicate,
            _profiles,
            GetRunningProcessNamesForDialog(),
            initialName: suggested,
            initialProcessName: "All")
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true)
        {
            var duplicated = GameProfileManager.DuplicateProfile(current, dialog.ProfileName, _profiles);
            duplicated.TargetProcessName = dialog.TargetProcessName;
            duplicated.HotkeyModifiers = dialog.HotkeyModifiers;
            duplicated.HotkeyVk = dialog.HotkeyVk;

            _profiles.Add(duplicated);
            _profileStorage.SaveAsync(duplicated).GetAwaiter().GetResult();
            RebuildProfilesComboAndSelect(_profiles.Count - 1, isManual: true);
            Log.Info("PROFILE", $"[TRACE][PROFILE] Duplicated profile '{current.GameName}' -> '{duplicated.GameName}' (process='{duplicated.TargetProcessName}', hotkey='{GameProfileManager.FormatHotkeyDisplay(duplicated.HotkeyModifiers, duplicated.HotkeyVk)}')");
        }
    }

    private void OnDeleteProfileClicked(object sender, RoutedEventArgs e)
    {
        var current = _engine.CurrentProfile;
        if (current == null) return;

        if (!GameProfileManager.CanDeleteProfile(_profiles))
        {
            MessageBox.Show("En az bir oyun profili bulunmalıdır. Son kalan profil silinemez.", "VelcoTranslate", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var confirm = MessageBox.Show(
            $"'{current.GameName}' profilini kalıcı olarak silmek istediğinize emin misiniz?",
            "Profili Sil",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes)
            return;

        int idx = _profiles.IndexOf(current);
        _profileStorage.DeleteAsync(current.Id).GetAwaiter().GetResult();
        _profiles.Remove(current);

        int nextIdx = Math.Clamp(idx, 0, _profiles.Count - 1);
        RebuildProfilesComboAndSelect(nextIdx, isManual: true);
        Log.Info("PROFILE", $"[TRACE][PROFILE] Deleted profile '{current.GameName}' (id={current.Id})");
    }

    private void OnSaveProfileClicked(object sender, RoutedEventArgs e)
    {
        SyncProfileFromUi();
        _profileStorage.SaveAsync(_engine.CurrentProfile).GetAwaiter().GetResult();
        SaveLastSelectedProfileName(_engine.CurrentProfile.GameName);
        MessageBox.Show("Oyun profili başarıyla güncellendi ve diske kaydedildi!", "VelcoTranslate", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OnExportProfileClicked(object sender, RoutedEventArgs e)
    {
        SyncProfileFromUi();
        var sfd = new SaveFileDialog
        {
            Filter = "VelcoTranslate Profil (*.json)|*.json",
            FileName = $"{_engine.CurrentProfile.GameName}.json"
        };

        if (sfd.ShowDialog() == true)
        {
            var sanitized = GameProfileManager.CreateSanitizedExportCopy(_engine.CurrentProfile);
            string json = JsonSerializer.Serialize(sanitized, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(sfd.FileName, json);
            MessageBox.Show("Profil (API anahtarları temizlenmiş olarak) başarıyla dışa aktarıldı!", "VelcoTranslate", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void OnImportProfileClicked(object sender, RoutedEventArgs e)
    {
        var ofd = new OpenFileDialog
        {
            Filter = "VelcoTranslate Profil (*.json)|*.json"
        };

        if (ofd.ShowDialog() == true)
        {
            try
            {
                string json = File.ReadAllText(ofd.FileName);
                var rawProfile = JsonSerializer.Deserialize<GameProfile>(json);
                if (rawProfile != null)
                {
                    var prepared = GameProfileManager.PrepareImportedProfile(rawProfile, _profiles);
                    _profiles.Add(prepared);
                    _profileStorage.SaveAsync(prepared).GetAwaiter().GetResult();
                    RebuildProfilesComboAndSelect(_profiles.Count - 1, isManual: true);
                    Log.Info("PROFILE", $"[TRACE][PROFILE] Imported profile '{prepared.GameName}' (id={prepared.Id}, process='{prepared.TargetProcessName}')");
                    MessageBox.Show($"'{prepared.GameName}' profili başarıyla içe aktarıldı ve diske kaydedildi!", "VelcoTranslate", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Profil okunamadı: {ex.Message}", "Hata", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private void OnThresholdChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtThresholdVal != null) TxtThresholdVal.Text = ((int)e.NewValue).ToString();
    }

    private void OnDebounceChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtDebounceVal != null) TxtDebounceVal.Text = $"{(int)e.NewValue} ms";
    }

    private void OnFontFamilyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CmbFontFamily.SelectedItem is ComboBoxItem item && _engine?.CurrentProfile != null)
        {
            _engine.CurrentProfile.FontFamilyName = item.Content.ToString() ?? "Segoe UI";
            ApplyProfileToOverlay();
        }
    }

    private void OnFontWeightChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CmbFontWeight.SelectedItem is ComboBoxItem item && _engine?.CurrentProfile != null)
        {
            _engine.CurrentProfile.FontWeightName = item.Content.ToString() ?? "SemiBold";
            ApplyProfileToOverlay();
        }
    }

    private void OnFontSizeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtFontSizeVal != null) TxtFontSizeVal.Text = $"{(int)e.NewValue} pt";
        if (_engine?.CurrentProfile != null)
        {
            _engine.CurrentProfile.FontSize = e.NewValue;
            ApplyProfileToOverlay();
        }
    }

    private void OnStrokeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtStrokeVal != null) TxtStrokeVal.Text = $"{(int)e.NewValue} px";
        if (_engine?.CurrentProfile != null)
        {
            _engine.CurrentProfile.TextStrokeThickness = e.NewValue;
            ApplyProfileToOverlay();
        }
    }

    private void OnOpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtOpacityVal != null) TxtOpacityVal.Text = $"%{(int)(e.NewValue * 100)}";
        if (_engine?.CurrentProfile != null)
        {
            _engine.CurrentProfile.OverlayOpacity = e.NewValue;
            ApplyProfileToOverlay();
        }
    }

    private void OnCornerRadiusChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtCornerRadiusVal != null) TxtCornerRadiusVal.Text = $"{(int)e.NewValue} px";
        if (_engine?.CurrentProfile != null)
        {
            _engine.CurrentProfile.OverlayCornerRadius = e.NewValue;
            ApplyProfileToOverlay();
        }
    }

    private void OnTtsVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtTtsVolVal != null) TxtTtsVolVal.Text = $"%{(int)e.NewValue}";
        if (_engine?.TtsService != null)
        {
            _engine.TtsService.Volume = e.NewValue / 100.0;
        }
    }

    private void OnColorsLostFocus(object sender, RoutedEventArgs e)
    {
        if (_engine?.CurrentProfile != null)
        {
            _engine.CurrentProfile.TextColor = TxtTextColor.Text.Trim();
            _engine.CurrentProfile.TextStrokeColor = TxtStrokeColor.Text.Trim();
            ApplyProfileToOverlay();
        }
    }

    private void OnLogSearchChanged(object sender, TextChangedEventArgs e)
    {
        string query = TxtLogSearch.Text.Trim();
        _filteredLogItems.Clear();

        foreach (var item in _logItems)
        {
            if (string.IsNullOrWhiteSpace(query) ||
                item.OriginalText.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.TranslatedText.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                _filteredLogItems.Add(item);
            }
        }
    }

    private void OnPlacementModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingUi || _engine?.CurrentProfile == null || CmbPlacementMode == null) return;
        _engine.CurrentProfile.PlacementMode = (SubtitlePlacement)Math.Clamp(CmbPlacementMode.SelectedIndex, 0, 3);
        ApplyProfileToOverlay();
    }

    private void OnFixedBottomOffsetChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtFixedBottomVal != null) TxtFixedBottomVal.Text = $"%{(int)e.NewValue}";
        if (_isUpdatingUi || _engine?.CurrentProfile == null) return;
        _engine.CurrentProfile.FixedBottomOffsetPercent = e.NewValue;
        ApplyProfileToOverlay();
    }

    private void OnQuickStyleToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi || _engine?.CurrentProfile == null) return;
        if (ChkOverlayVisible != null) _engine.CurrentProfile.OverlayVisible = ChkOverlayVisible.IsChecked ?? true;
        if (ChkShowInCapture != null) _engine.CurrentProfile.ShowInScreenCapture = ChkShowInCapture.IsChecked ?? true;
        if (ChkIsBold != null) _engine.CurrentProfile.IsBold = ChkIsBold.IsChecked ?? true;
        if (ChkColorizeSpeaker != null) _engine.CurrentProfile.ColorizeSpeakerName = ChkColorizeSpeaker.IsChecked ?? true;
        if (ChkShowBorderFrame != null) _engine.CurrentProfile.ShowBorderFrame = ChkShowBorderFrame.IsChecked ?? true;

        if (_engine.CurrentProfile.OverlayVisible)
        {
            ApplyProfileToOverlay();
            if (_engine.IsRunning) _overlay?.Show();
        }
        else
        {
            _overlay?.Hide();
        }
    }

    private void OnQuickTtsChanged(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi || _engine?.CurrentProfile == null || ChkQuickTts == null) return;
        bool enabled = ChkQuickTts.IsChecked ?? false;
        _engine.CurrentProfile.TtsEnabled = enabled;
        _engine.TtsService.IsEnabled = enabled;
        if (ChkTtsEnabled != null) ChkTtsEnabled.IsChecked = enabled;
    }

    private void OnColorSwatchClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string hex || _engine?.CurrentProfile == null) return;
        _engine.CurrentProfile.TextColor = hex;
        if (TxtTextColor != null) TxtTextColor.Text = hex;
        ApplyProfileToOverlay();
    }

    private void OnBarWidthChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        int val = (int)e.NewValue;
        if (val > 0 && val < 20) val = 0;
        if (TxtBarWidthVal != null) TxtBarWidthVal.Text = val == 0 ? "Otomatik" : $"%{val}";
        if (_isUpdatingUi || _engine?.CurrentProfile == null) return;
        _engine.CurrentProfile.BarWidthPercent = val;
        ApplyProfileToOverlay();
    }

    private void OnBarPaddingChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        int val = (int)e.NewValue;
        if (TxtBarPaddingVal != null) TxtBarPaddingVal.Text = $"{val} px";
        if (_isUpdatingUi || _engine?.CurrentProfile == null) return;
        _engine.CurrentProfile.BarPaddingPx = val;
        ApplyProfileToOverlay();
    }

    private void OnSubtitleStylePresetClicked(object sender, RoutedEventArgs e)
    {
        if (_engine?.CurrentProfile == null || sender is not Button btn || btn.Tag is not string tag) return;
        if (!Enum.TryParse<SubtitleStylePreset>(tag, out var preset)) return;

        var p = _engine.CurrentProfile;
        p.StylePreset = preset;

        _isUpdatingUi = true;
        try
        {
            switch (preset)
            {
                case SubtitleStylePreset.ObsidianCinema:
                    p.ShowBorderFrame = true;
                    p.OverlayOpacity = 0.92;
                    p.OverlayCornerRadius = 10.0;
                    p.TextStrokeThickness = 1.5;
                    p.BackgroundColor = "#D9101218";
                    break;

                case SubtitleStylePreset.NetflixClean:
                    p.ShowBorderFrame = false;
                    p.OverlayOpacity = 0.0;
                    p.OverlayCornerRadius = 0.0;
                    p.TextStrokeThickness = 2.5;
                    break;

                case SubtitleStylePreset.SoftMask:
                    p.ShowBorderFrame = false;
                    p.OverlayOpacity = 0.95;
                    p.OverlayCornerRadius = 8.0;
                    p.TextStrokeThickness = 1.5;
                    p.BackgroundColor = "#EB0A0C12";
                    break;

                case SubtitleStylePreset.Custom:
                default:
                    break;
            }

            if (ChkShowBorderFrame != null) ChkShowBorderFrame.IsChecked = p.ShowBorderFrame;
            if (SliderOpacity != null) SliderOpacity.Value = p.OverlayOpacity;
            if (SliderCornerRadius != null) SliderCornerRadius.Value = p.OverlayCornerRadius;
            if (SliderStroke != null) SliderStroke.Value = p.TextStrokeThickness;
        }
        finally
        {
            _isUpdatingUi = false;
        }

        HighlightStylePresetButton(preset);
        ApplyProfileToOverlay();
    }

    private void OnSmartSubtitleOptionChanged(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi || _engine?.CurrentProfile == null) return;
        var p = _engine.CurrentProfile;
        if (ChkAutoMatchFontSize != null) p.AutoMatchGameFontSize = ChkAutoMatchFontSize.IsChecked ?? true;
        if (ChkMaskMicroFit != null) p.MaskMicroFitEnabled = ChkMaskMicroFit.IsChecked ?? true;
        if (ChkAdaptiveMaskColor != null) p.AdaptiveMaskColorEnabled = ChkAdaptiveMaskColor.IsChecked ?? true;
        if (ChkSmoothTransitions != null) p.SmoothTransitionsEnabled = ChkSmoothTransitions.IsChecked ?? true;
        if (ChkShowCacheBadge != null) p.ShowCacheIndicator = ChkShowCacheBadge.IsChecked ?? false;

        ApplyProfileToOverlay();
    }

    private void HighlightStylePresetButton(SubtitleStylePreset preset)
    {
        var activeBg = new SolidColorBrush(Color.FromRgb(0x25, 0x22, 0x38));
        var activeBorder = new SolidColorBrush(Color.FromRgb(0x7C, 0x6C, 0xFF));
        var activeFg = new SolidColorBrush(Color.FromRgb(0xF4, 0xF4, 0xF6));
        var idleBg = new SolidColorBrush(Color.FromRgb(0x18, 0x18, 0x1E));
        var idleBorder = new SolidColorBrush(Color.FromRgb(0x26, 0x26, 0x30));
        var idleFg = new SolidColorBrush(Color.FromRgb(0xCB, 0xD5, 0xE1));

        void StyleBtn(Button? b, bool active)
        {
            if (b == null) return;
            b.Background = active ? activeBg : idleBg;
            b.BorderBrush = active ? activeBorder : idleBorder;
            b.Foreground = active ? activeFg : idleFg;
        }

        StyleBtn(BtnStyleObsidian, preset == SubtitleStylePreset.ObsidianCinema);
        StyleBtn(BtnStyleNetflix, preset == SubtitleStylePreset.NetflixClean);
        StyleBtn(BtnStyleSoftMask, preset == SubtitleStylePreset.SoftMask);
        StyleBtn(BtnStyleCustom, preset == SubtitleStylePreset.Custom);

        if (TxtActiveStyleBadge != null)
        {
            TxtActiveStyleBadge.Text = preset switch
            {
                SubtitleStylePreset.ObsidianCinema => "Obsidian Sinema",
                SubtitleStylePreset.NetflixClean => "Sinema / Netflix",
                SubtitleStylePreset.SoftMask => "Yumuşak Maske",
                _ => "Özel Stil"
            };
        }
    }

    private void UpdateLiveSubtitlePreview()
    {
        if (PreviewSubtitleBorder == null || PreviewSubtitleText == null || PreviewSubtitleOutline == null || _engine?.CurrentProfile == null)
            return;

        var p = _engine.CurrentProfile;
        Brush textBrush = Brushes.White;
        Brush strokeBrush = Brushes.Black;
        try
        {
            if (new BrushConverter().ConvertFromString(p.TextColor) is Brush tb) textBrush = tb;
            if (new BrushConverter().ConvertFromString(p.TextStrokeColor) is Brush sb) strokeBrush = sb;
        }
        catch { }

        double previewSize = Math.Clamp(p.FontSize * 0.75, 13.0, 26.0);
        var weight = p.IsBold || p.FontWeightName == "Bold"
            ? FontWeights.Bold
            : (p.FontWeightName == "Normal" ? FontWeights.Normal : FontWeights.SemiBold);

        PreviewSubtitleText.FontSize = previewSize;
        PreviewSubtitleOutline.FontSize = previewSize;
        PreviewSubtitleText.FontWeight = weight;
        PreviewSubtitleOutline.FontWeight = weight;
        try
        {
            var ff = new FontFamily(p.FontFamilyName ?? "Segoe UI");
            PreviewSubtitleText.FontFamily = ff;
            PreviewSubtitleOutline.FontFamily = ff;
        }
        catch { }

        PreviewSubtitleOutline.Foreground = strokeBrush;
        if (strokeBrush is SolidColorBrush scb && PreviewStrokeGlow != null)
        {
            PreviewStrokeGlow.Color = scb.Color;
        }
        if (PreviewStrokeGlow != null) PreviewStrokeGlow.BlurRadius = p.TextStrokeThickness * 2.4;
        PreviewSubtitleOutline.Visibility = p.TextStrokeThickness > 0 ? Visibility.Visible : Visibility.Collapsed;

        PreviewSubtitleText.Inlines.Clear();
        PreviewSubtitleOutline.Inlines.Clear();
        const string speaker = "Commander";
        const string body = "Sistemler çevrimiçi, sektöre iniş başlıyor.";
        if (p.ColorizeSpeakerName)
        {
            var spBrush = new SolidColorBrush(Color.FromRgb(56, 189, 248));
            PreviewSubtitleText.Inlines.Add(new System.Windows.Documents.Run($"{speaker}: ") { Foreground = spBrush, FontWeight = FontWeights.Bold });
            PreviewSubtitleText.Inlines.Add(new System.Windows.Documents.Run(body) { Foreground = textBrush });
            PreviewSubtitleOutline.Inlines.Add(new System.Windows.Documents.Run($"{speaker}: ") { FontWeight = FontWeights.Bold });
            PreviewSubtitleOutline.Inlines.Add(new System.Windows.Documents.Run(body));
        }
        else
        {
            PreviewSubtitleText.Foreground = textBrush;
            PreviewSubtitleText.Text = $"{speaker}: {body}";
            PreviewSubtitleOutline.Text = $"{speaker}: {body}";
        }

        double padH = Math.Clamp(p.BarPaddingPx * 0.85, 6, 20);
        double padV = Math.Clamp(padH * 0.45, 3, 10);
        PreviewSubtitleBorder.Padding = new Thickness(padH, padV, padH, padV);
        PreviewSubtitleBorder.CornerRadius = p.StylePreset switch
        {
            SubtitleStylePreset.ObsidianCinema => new CornerRadius(10),
            SubtitleStylePreset.SoftMask => new CornerRadius(8),
            _ => new CornerRadius(p.OverlayCornerRadius)
        };

        if (p.MaskModeEnabled)
        {
            PreviewSubtitleBorder.Background = p.AdaptiveMaskColorEnabled
                ? new SolidColorBrush(Color.FromArgb(0xF2, 0x10, 0x16, 0x22)) // Simulated Chameleon tint from dark blue scene
                : new SolidColorBrush(Color.FromArgb(0xEE, 0x0C, 0x0E, 0x14));
            PreviewSubtitleBorder.Opacity = 1.0;
            PreviewSubtitleBorder.BorderThickness = new Thickness(0);
        }
        else if (p.StylePreset == SubtitleStylePreset.NetflixClean)
        {
            PreviewSubtitleBorder.Background = Brushes.Transparent;
            PreviewSubtitleBorder.Opacity = 1.0;
            PreviewSubtitleBorder.BorderThickness = new Thickness(0);
        }
        else if (p.StylePreset == SubtitleStylePreset.SoftMask)
        {
            PreviewSubtitleBorder.Background = new SolidColorBrush(Color.FromArgb(0xEB, 0x0A, 0x0C, 0x12));
            PreviewSubtitleBorder.Opacity = p.OverlayOpacity;
            PreviewSubtitleBorder.BorderThickness = new Thickness(0);
        }
        else if (p.StylePreset == SubtitleStylePreset.ObsidianCinema)
        {
            PreviewSubtitleBorder.Background = new SolidColorBrush(Color.FromArgb(0xD9, 0x10, 0x12, 0x18));
            PreviewSubtitleBorder.Opacity = p.OverlayOpacity;
            PreviewSubtitleBorder.BorderThickness = new Thickness(p.ShowBorderFrame ? 1.0 : 0.0);
            PreviewSubtitleBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(0x38, 0x7C, 0x6C, 0xFF));
        }
        else
        {
            try
            {
                PreviewSubtitleBorder.Background = new BrushConverter().ConvertFromString(p.BackgroundColor) as Brush
                    ?? new SolidColorBrush(Color.FromArgb(204, 11, 14, 20));
            }
            catch
            {
                PreviewSubtitleBorder.Background = new SolidColorBrush(Color.FromArgb(204, 11, 14, 20));
            }
            PreviewSubtitleBorder.Opacity = p.OverlayOpacity;
            PreviewSubtitleBorder.BorderThickness = new Thickness(p.ShowBorderFrame ? 1.5 : 0.0);
            PreviewSubtitleBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(112, 56, 117, 232));
        }
    }

    private void OnResetBarSettingsClicked(object sender, RoutedEventArgs e)
    {
        if (_engine?.CurrentProfile == null) return;
        var p = _engine.CurrentProfile;
        _isUpdatingUi = true;
        try
        {
            p.PlacementMode = SubtitlePlacement.Cover;
            p.StylePreset = SubtitleStylePreset.ObsidianCinema;
            p.AutoMatchGameFontSize = true;
            p.MaskMicroFitEnabled = true;
            p.AdaptiveMaskColorEnabled = true;
            p.SmoothTransitionsEnabled = true;
            p.ShowCacheIndicator = false;
            p.FixedBottomOffsetPercent = 7.0;
            p.OverlayVisible = true;
            p.ShowInScreenCapture = true;
            p.IsBold = true;
            p.ColorizeSpeakerName = true;
            p.ShowBorderFrame = true;
            p.OverlayOpacity = 0.95;
            p.BarWidthPercent = 0;
            p.BarPaddingPx = 12;
            p.OverlayCornerRadius = 8.0;
            p.FontSize = 23.0;
            p.TextColor = "#FFFFFF";
            p.TextStrokeColor = "#000000";
            p.TextStrokeThickness = 2.0;

            if (CmbPlacementMode != null) CmbPlacementMode.SelectedIndex = 0;
            if (SliderFixedBottomOffset != null) SliderFixedBottomOffset.Value = 7.0;
            if (ChkOverlayVisible != null) ChkOverlayVisible.IsChecked = true;
            if (ChkShowInCapture != null) ChkShowInCapture.IsChecked = true;
            if (ChkIsBold != null) ChkIsBold.IsChecked = true;
            if (ChkColorizeSpeaker != null) ChkColorizeSpeaker.IsChecked = true;
            if (ChkShowBorderFrame != null) ChkShowBorderFrame.IsChecked = true;
            if (SliderOpacity != null) SliderOpacity.Value = 0.95;
            if (SliderBarWidth != null) SliderBarWidth.Value = 0;
            if (SliderBarPadding != null) SliderBarPadding.Value = 12;
            if (SliderCornerRadius != null) SliderCornerRadius.Value = 8.0;
            if (SliderFontSize != null) SliderFontSize.Value = 23.0;
            if (TxtTextColor != null) TxtTextColor.Text = "#FFFFFF";
            if (TxtStrokeColor != null) TxtStrokeColor.Text = "#000000";
            if (SliderStroke != null) SliderStroke.Value = 2.0;
            if (TxtBarWidthVal != null) TxtBarWidthVal.Text = "Otomatik";
            if (TxtBarPaddingVal != null) TxtBarPaddingVal.Text = "12 px";
            if (TxtOpacityVal != null) TxtOpacityVal.Text = "%95";
            if (TxtCornerRadiusVal != null) TxtCornerRadiusVal.Text = "8 px";
            if (TxtFontSizeVal != null) TxtFontSizeVal.Text = "23 pt";
            if (TxtFixedBottomVal != null) TxtFixedBottomVal.Text = "%7";
            if (ChkAutoMatchFontSize != null) ChkAutoMatchFontSize.IsChecked = true;
            if (ChkMaskMicroFit != null) ChkMaskMicroFit.IsChecked = true;
            if (ChkAdaptiveMaskColor != null) ChkAdaptiveMaskColor.IsChecked = true;
            if (ChkSmoothTransitions != null) ChkSmoothTransitions.IsChecked = true;
            if (ChkShowCacheBadge != null) ChkShowCacheBadge.IsChecked = false;
            HighlightStylePresetButton(SubtitleStylePreset.ObsidianCinema);
        }
        finally
        {
            _isUpdatingUi = false;
        }

        ApplyProfileToOverlay();
    }

    private void OnSendTestSubtitleClicked(object sender, RoutedEventArgs e)
    {
        if (_overlay == null || _engine?.CurrentProfile == null) return;
        _engine.CurrentProfile.OverlayVisible = true;
        if (ChkOverlayVisible != null) ChkOverlayVisible.IsChecked = true;

        ApplyProfileToOverlay();
        _overlay.Show();
        const string orig = "Jason: Hello, this is a test subtitle — the bar will look like this.";
        const string trans = "Jason: Merhaba, bu bir test altyazısı — çerçeve böyle görünecek.";
        _overlay.UpdateText(trans, isFromCache: false, originalText: orig, ocrBounds: null, autoHideMs: 4500);

        if (TxtLastOriginal != null) TxtLastOriginal.Text = orig;
        if (TxtLastTranslated != null) TxtLastTranslated.Text = trans;
    }

    private void OnExportTxtLogClicked(object sender, RoutedEventArgs e)
    {
        var sfd = new SaveFileDialog
        {
            Title = "Çeviri Günlüğünü TXT Olarak Kaydet",
            Filter = "Metin Dosyası (*.txt)|*.txt",
            FileName = $"VelcoTranslate-Gecmis-{DateTime.Now:yyyyMMdd-HHmm}.txt"
        };

        if (sfd.ShowDialog() == true)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var item in _filteredLogItems)
            {
                sb.AppendLine($"EN: {item.OriginalText}");
                sb.AppendLine($"TR: {item.TranslatedText}");
                sb.AppendLine();
            }
            File.WriteAllText(sfd.FileName, sb.ToString());
            MessageBox.Show("Çeviri günlüğü TXT olarak kaydedildi!", "VelcoTranslate", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void OnExportJsonLogClicked(object sender, RoutedEventArgs e)
    {
        var sfd = new SaveFileDialog
        {
            Title = "Çeviri Günlüğünü JSON Olarak Kaydet",
            Filter = "JSON Dosyası (*.json)|*.json",
            FileName = $"VelcoTranslate-Gecmis-{DateTime.Now:yyyyMMdd-HHmm}.json"
        };

        if (sfd.ShowDialog() == true)
        {
            string json = JsonSerializer.Serialize(_filteredLogItems, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(sfd.FileName, json);
            MessageBox.Show("Çeviri günlüğü JSON olarak kaydedildi!", "VelcoTranslate", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void OnCopyLogClicked(object sender, RoutedEventArgs e)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var item in _filteredLogItems)
        {
            sb.AppendLine($"{item.OriginalText} -> {item.TranslatedText}");
        }

        if (sb.Length > 0)
        {
            Clipboard.SetText(sb.ToString());
            MessageBox.Show("Çeviri günlüğü panoya kopyalandı!", "VelcoTranslate", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void OnClearLogClicked(object sender, RoutedEventArgs e)
    {
        _logItems.Clear();
        _filteredLogItems.Clear();
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        PatcherViewControl.CancelActivePatch();
        _previewTimer.Stop();
        _hotkeyPollTimer.Stop();
        _autoSwitchTimer.Stop();
        _hotkeyService?.Dispose();
        _hotkeyService = null;

        // Son seçili profil ve ayarları diske kaydet
        SyncProfileFromUi();
        _profileStorage.SaveAsync(_engine.CurrentProfile).GetAwaiter().GetResult();

        // Global ayarları (API anahtarları, model, provider, son profil, vision ayarları) diske senkron ve kalıcı yaz
        SaveAppSettingsSync();

        SaveLastSelectedProfileName(_engine.CurrentProfile.GameName);

        _hwndSource?.RemoveHook(HwndHook);

        _engine.Dispose();
        _previewCaptureService.Dispose();
        _historyWindow?.Close();
        _snipResultWindow?.Close();
        _secondaryOverlay?.Close();
        _overlay?.Close();
    }

    private void OnOllamaPresetClicked(object sender, RoutedEventArgs e)
    {
        TxtOpenAiUrl.Text = OpenAiCompatibleTranslationProvider.GetPresetBaseUrl(LocalLlmPreset.Ollama);
        if (string.IsNullOrWhiteSpace(CmbOpenAiModel.Text) || CmbOpenAiModel.Text == "gemini-3.8-flash")
        {
            CmbOpenAiModel.Text = "translategemma:4b";
        }
        _engine.TranslationManager.OpenAiProvider.BaseUrl = TxtOpenAiUrl.Text;
        _engine.TranslationManager.OpenAiProvider.Model = CmbOpenAiModel.Text.Trim();
        _ = ScanLocalLlmModelsAsync(silent: false);
    }

    private void OnLmStudioPresetClicked(object sender, RoutedEventArgs e)
    {
        TxtOpenAiUrl.Text = OpenAiCompatibleTranslationProvider.GetPresetBaseUrl(LocalLlmPreset.LmStudio);
        _engine.TranslationManager.OpenAiProvider.BaseUrl = TxtOpenAiUrl.Text;
        _ = ScanLocalLlmModelsAsync(silent: false);
    }

    private void OnOpenAiModelSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingUi || CmbOpenAiModel?.SelectedItem is not string selectedModel || string.IsNullOrWhiteSpace(selectedModel))
            return;

        _lastValidLocalLlmModel = selectedModel.Trim();
        _engine.CurrentProfile.OpenAiModel = _lastValidLocalLlmModel;
        _engine.TranslationManager.OpenAiProvider.Model = _lastValidLocalLlmModel;
    }

    private void OnOpenAiModelLostFocus(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi) return;
        CommitValidatedLocalLlmModel(showWarning: true);
    }

    private void OnOpenAiModelPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter)
        {
            CommitValidatedLocalLlmModel(showWarning: true);
            CmbOpenAiModel.IsDropDownOpen = false;
            e.Handled = true;
        }
        else if (e.Key == System.Windows.Input.Key.Escape)
        {
            _isUpdatingUi = true;
            try
            {
                CmbOpenAiModel.Text = _lastValidLocalLlmModel;
            }
            finally
            {
                _isUpdatingUi = false;
            }
            CmbOpenAiModel.IsDropDownOpen = false;
            e.Handled = true;
        }
    }

    private void CommitValidatedLocalLlmModel(bool showWarning)
    {
        if (CmbOpenAiModel == null) return;
        var (isValid, resolved, warning) = LocalLlmCatalog.ResolveValidatedModel(
            CmbOpenAiModel.Text,
            _availableLocalModels,
            _lastValidLocalLlmModel);

        _isUpdatingUi = true;
        try
        {
            CmbOpenAiModel.Text = resolved;
        }
        finally
        {
            _isUpdatingUi = false;
        }

        _lastValidLocalLlmModel = resolved;
        _engine.CurrentProfile.OpenAiModel = resolved;
        _engine.TranslationManager.OpenAiProvider.Model = resolved;

        if (!isValid && showWarning && !string.IsNullOrWhiteSpace(warning) && TxtLocalLlmStatus != null)
        {
            TxtLocalLlmStatus.Text = warning;
        }
    }

    private void OnScanLocalModelsClicked(object sender, RoutedEventArgs e)
    {
        _ = ScanLocalLlmModelsAsync(silent: false);
    }

    private async Task ScanLocalLlmModelsAsync(bool silent)
    {
        try
        {
            _engine.TranslationManager.OpenAiProvider.BaseUrl = TxtOpenAiUrl.Text.Trim();
            if (!silent && TxtLocalLlmStatus != null)
                TxtLocalLlmStatus.Text = "Modeller taranıyor...";

            var models = await _engine.TranslationManager.OpenAiProvider.FetchAvailableModelsAsync();
            if (models.Count > 0)
            {
                _availableLocalModels = models;
                var (_, resolved, _) = LocalLlmCatalog.ResolveValidatedModel(
                    CmbOpenAiModel.Text,
                    _availableLocalModels,
                    _lastValidLocalLlmModel);

                _isUpdatingUi = true;
                try
                {
                    CmbOpenAiModel.ItemsSource = models;
                    CmbOpenAiModel.SelectedItem = resolved;
                    CmbOpenAiModel.Text = resolved;
                }
                finally
                {
                    _isUpdatingUi = false;
                }

                _lastValidLocalLlmModel = resolved;
                _engine.CurrentProfile.OpenAiModel = resolved;
                _engine.TranslationManager.OpenAiProvider.Model = resolved;
                if (TxtLocalLlmStatus != null)
                    TxtLocalLlmStatus.Text = $"✓ {models.Count} model listelendi";
            }
            else if (!silent && TxtLocalLlmStatus != null)
            {
                TxtLocalLlmStatus.Text = "⚠ Model bulunamadı veya sunucu kapalı.";
            }
        }
        catch
        {
            if (!silent && TxtLocalLlmStatus != null)
                TxtLocalLlmStatus.Text = "⚠ Sunucuya ulaşılamadı.";
        }
    }

    private async void OnTestLocalLlmClicked(object sender, RoutedEventArgs e)
    {
        _engine.TranslationManager.OpenAiProvider.BaseUrl = TxtOpenAiUrl.Text.Trim();
        if (TxtLocalLlmStatus != null) TxtLocalLlmStatus.Text = "Test ediliyor...";
        var (success, _, message) = await _engine.TranslationManager.OpenAiProvider.TestConnectionAsync();
        if (TxtLocalLlmStatus != null)
        {
            TxtLocalLlmStatus.Text = success ? $"✓ {message}" : $"✕ {message}";
        }
    }

    private void OnCopyPullCommandClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string modelId } && !string.IsNullOrWhiteSpace(modelId))
        {
            string cmd = LocalLlmCatalog.GetOllamaPullCommand(modelId);
            try { Clipboard.SetText(cmd); } catch { }
            if (TxtLocalLlmStatus != null)
                TxtLocalLlmStatus.Text = $"✓ Komut kopyalandı: {cmd}";
        }
    }

    private async void OnPullLocalModelClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string modelId } || string.IsNullOrWhiteSpace(modelId))
            return;

        string? ollamaExe = FindOllamaExecutable();
        if (ollamaExe == null)
        {
            string cmd = LocalLlmCatalog.GetOllamaPullCommand(modelId);
            try { Clipboard.SetText(cmd); } catch { }
            if (TxtLocalLlmStatus != null)
                TxtLocalLlmStatus.Text = $"⚠ Ollama kurulu değil — komut kopyalandı ({cmd}).";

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
            if (TxtLocalLlmStatus != null)
                TxtLocalLlmStatus.Text = $"⬇ '{modelId}' indiriliyor... (arka planda)";

            var psi = new ProcessStartInfo(ollamaExe, $"pull {modelId}")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var proc = Process.Start(psi);
            if (proc != null)
            {
                await proc.WaitForExitAsync();
                if (proc.ExitCode == 0)
                {
                    TxtOpenAiUrl.Text = OpenAiCompatibleTranslationProvider.GetPresetBaseUrl(LocalLlmPreset.Ollama);
                    CmbOpenAiModel.Text = modelId;
                    _engine.CurrentProfile.OpenAiBaseUrl = TxtOpenAiUrl.Text;
                    _engine.CurrentProfile.OpenAiModel = modelId;
                    _engine.TranslationManager.OpenAiProvider.BaseUrl = TxtOpenAiUrl.Text;
                    _engine.TranslationManager.OpenAiProvider.Model = modelId;
                    await ScanLocalLlmModelsAsync(silent: false);
                    if (TxtLocalLlmStatus != null)
                        TxtLocalLlmStatus.Text = $"✓ '{modelId}' kuruldu ve seçildi!";
                }
                else if (TxtLocalLlmStatus != null)
                {
                    TxtLocalLlmStatus.Text = $"✕ Kurulum başarısız (kod {proc.ExitCode}).";
                }
            }
        }
        catch (Exception ex)
        {
            if (TxtLocalLlmStatus != null)
                TxtLocalLlmStatus.Text = $"✕ Kurulum hatası: {ex.Message}";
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

    private void OnSecondaryRoiToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi || _engine?.CurrentProfile == null) return;
        _engine.CurrentProfile.EnableSecondaryRoi = ChkEnableSecondaryRoi?.IsChecked ?? false;
        _engine.CurrentProfile.EnableDialogueContext = ChkEnableDialogueContext?.IsChecked ?? true;
        _engine.TranslationManager.EnableDialogueContext = _engine.CurrentProfile.EnableDialogueContext;
        _engine.TranslationManager.SmartAutoRoutingEnabled = ChkSmartAutoRouting?.IsChecked ?? true;
        UpdatePreviewRoiBox();
    }

    private void OnSelectSecondaryRoiClicked(object sender, RoutedEventArgs e)
    {
        var absoluteRegion = RoiSelectorWindow.ShowMultiMonitorSelector();
        if (absoluteRegion == null) return;

        bool isWindowTracked = _engine.TargetWindowHwnd != 0 && _engine.CurrentProfile.TrackWindowPosition;
        var bounds = GetTargetScreenBounds();

        var storedRegion = VirtualScreenMapper.ToStoredRegion(
            absoluteRegion,
            isWindowTracked,
            bounds.X,
            bounds.Y,
            bounds.Width,
            bounds.Height);

        _engine.CurrentProfile.SecondaryRegion = storedRegion;
        _engine.CurrentProfile.EnableSecondaryRoi = true;

        if (bounds.Width > 0 && bounds.Height > 0)
        {
            _engine.CurrentProfile.SecondaryRoiLeftPercent = Math.Clamp((double)(absoluteRegion.X - bounds.X) / bounds.Width * 100.0, 0.0, 95.0);
            _engine.CurrentProfile.SecondaryRoiTopPercent = Math.Clamp((double)(absoluteRegion.Y - bounds.Y) / bounds.Height * 100.0, 0.0, 95.0);
            _engine.CurrentProfile.SecondaryRoiRightPercent = Math.Clamp((double)(absoluteRegion.X + absoluteRegion.Width - bounds.X) / bounds.Width * 100.0, 5.0, 100.0);
            _engine.CurrentProfile.SecondaryRoiBottomPercent = Math.Clamp((double)(absoluteRegion.Y + absoluteRegion.Height - bounds.Y) / bounds.Height * 100.0, 5.0, 100.0);
        }

        _isUpdatingUi = true;
        try
        {
            if (ChkEnableSecondaryRoi != null) ChkEnableSecondaryRoi.IsChecked = true;
            if (TxtSecondaryRoiCoords != null) TxtSecondaryRoiCoords.Text = $"{storedRegion.X},{storedRegion.Y} ({storedRegion.Width}×{storedRegion.Height})";
        }
        finally
        {
            _isUpdatingUi = false;
        }

        UpdatePreviewRoiBox();
    }

    private void OnToggleHistoryClicked(object sender, RoutedEventArgs e) => ToggleSubtitleHistoryWindow();

    private void OnSnipTranslateClicked(object sender, RoutedEventArgs e) => _ = RunSnipToTranslateAsync();

    private void OnExportVelcoPackClicked(object sender, RoutedEventArgs e) => ExportVelcoPack();

    private void OnImportVelcoPackClicked(object sender, RoutedEventArgs e) => ImportVelcoPack();

    private void OpenGlossaryEditorDialog()
    {
        var dialog = new GlossaryEditorDialog(_engine.CurrentProfile, _engine.TranslationManager.Glossary)
        {
            Owner = this
        };
        dialog.ShowDialog();
        RefreshGlossaryUi();
    }

    private void ExportVelcoPack()
    {
        var dlg = new SaveFileDialog
        {
            Filter = "VelcoTranslate Pack (*.velcopack)|*.velcopack",
            FileName = $"{_engine.CurrentProfile.GameName}.velcopack"
        };
        if (dlg.ShowDialog() == true)
        {
            var meta = VelcoPackService.ExportFromDiskCache(
                dlg.FileName,
                _engine.TranslationManager.DiskCache,
                _engine.CurrentProfile.GameName,
                _engine.CurrentProfile.SourceLanguage,
                _engine.CurrentProfile.TargetLanguage);
            _overlay?.ShowTemporaryNotice($"📦 {meta.EntryCount} çeviri .velcopack olarak dışa aktarıldı.", 3000);
        }
    }

    private void ImportVelcoPack()
    {
        var dlg = new OpenFileDialog
        {
            Filter = "VelcoTranslate Pack (*.velcopack)|*.velcopack"
        };
        if (dlg.ShowDialog() == true)
        {
            var (meta, imported) = VelcoPackService.ImportIntoDiskCache(
                dlg.FileName,
                _engine.TranslationManager.DiskCache,
                overwriteExisting: false);
            _overlay?.ShowTemporaryNotice($"📦 '{meta.GameName}' paketinden {imported} çeviri içe aktarıldı.", 3500);
        }
    }

    private void OnOpenGlossaryDialogClicked(object sender, RoutedEventArgs e) => OpenGlossaryEditorDialog();

    private void OnDialogueContextToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi || _engine?.CurrentProfile == null) return;
        bool enabled = ChkEnableDialogueContext?.IsChecked ?? true;
        _engine.CurrentProfile.EnableDialogueContext = enabled;
        _engine.TranslationManager.EnableDialogueContext = enabled;
        if (!enabled) _engine.TranslationManager.DialogueContext.Clear();
    }

    private void OnSmartAutoRoutingToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi) return;
        _engine.TranslationManager.SmartAutoRoutingEnabled = ChkSmartAutoRouting?.IsChecked ?? true;
    }

    private void OnResetProviderHealthClicked(object sender, RoutedEventArgs e)
    {
        _engine.TranslationManager.HealthTracker.Reset();
        if (TxtProviderHealthSummary != null)
        {
            TxtProviderHealthSummary.Text = "✓ Tüm sağlayıcı sağlık sayaçları sıfırlandı.";
        }
    }

    private Task CheckForUpdatesOnStartupAsync() => CheckForUpdatesAsync(isManual: false);

    private void OnCheckUpdatesClicked(object sender, RoutedEventArgs e) => _ = CheckForUpdatesAsync(isManual: true);

    private void OnUpdateAvailableClicked(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_latestUpdateReleaseUrl))
        {
            try { Process.Start(new ProcessStartInfo(_latestUpdateReleaseUrl) { UseShellExecute = true }); } catch { }
        }
    }

    private async Task CheckForUpdatesAsync(bool isManual)
    {
        try
        {
            var service = new UpdateCheckService();
            var result = await service.CheckForUpdatesAsync();
            if (result.IsUpdateAvailable)
            {
                _latestUpdateReleaseUrl = result.ReleaseUrl;
                await Dispatcher.InvokeAsync(() =>
                {
                    if (BtnUpdateAvailable != null)
                    {
                        BtnUpdateAvailable.Content = $"⬆ {result.LatestVersion}";
                        BtnUpdateAvailable.ToolTip = $"Yeni sürüm mevcut ({result.LatestVersion}) — açmak için tıklayın";
                        BtnUpdateAvailable.Visibility = Visibility.Visible;
                    }
                    if (isManual)
                    {
                        var choice = MessageBox.Show(
                            $"Yeni sürüm mevcut: {result.LatestVersion} (Mevcut: {result.CurrentVersion})\n\nİndirme sayfasını açmak ister misiniz?",
                            "VelcoTranslate Güncelleme",
                            MessageBoxButton.YesNo,
                            MessageBoxImage.Information);
                        if (choice == MessageBoxResult.Yes && !string.IsNullOrWhiteSpace(_latestUpdateReleaseUrl))
                        {
                            try { Process.Start(new ProcessStartInfo(_latestUpdateReleaseUrl) { UseShellExecute = true }); } catch { }
                        }
                    }
                });
            }
            else if (isManual)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    string msg = string.IsNullOrWhiteSpace(result.ErrorMessage)
                        ? $"En güncel sürümü kullanıyorsunuz ({result.CurrentVersion})."
                        : $"Güncelleme kontrol edilemedi: {result.ErrorMessage}";
                    MessageBox.Show(msg, "VelcoTranslate Güncelleme", MessageBoxButton.OK, MessageBoxImage.Information);
                });
            }
        }
        catch
        {
            // Non-blocking background check; fail silently
        }
    }

    // ==================== v5.5 Task 5 — Yeni UI Kontrol Handlerları ====================

    private void CmbPreprocessPreset_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingUi || _engine?.CurrentProfile == null) return;

        var selected = CmbPreprocessPreset?.SelectedItem as ComboBoxItem;
        var tag = selected?.Tag?.ToString();
        OcrPreprocessPreset preset = tag switch
        {
            "RetroWideColored" => OcrPreprocessPreset.RetroWideColored,
            "WhiteTextHsv" => OcrPreprocessPreset.WhiteTextHsv,
            "DarkTextOnLight" => OcrPreprocessPreset.DarkTextOnLight,
            "Raw" => OcrPreprocessPreset.Raw,
            _ => OcrPreprocessPreset.Auto
        };

        _engine.CurrentProfile.PreprocessPreset = preset;
        _engine.SetPreprocessPreset(preset);
        // SetPreprocessPreset zaten aktif OCR motoruna preset'i uygular (v5.5 RetroWideColored kontrol noktasi).
        Log.Info("UI", $"Preprocess preset: {preset} (applied to active OCR engine)");
        SaveAppSettingsAsync();
    }

    private void ChkEnableStabilization_Checked(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi || _engine?.CurrentProfile == null) return;
        _engine.CurrentProfile.EnableTextStabilization = true;
        Log.Info("UI", "Metin stabilizasyonu etkinlestirildi");
        SaveAppSettingsAsync();
    }

    private void ChkEnableStabilization_Unchecked(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi || _engine?.CurrentProfile == null) return;
        _engine.CurrentProfile.EnableTextStabilization = false;
        Log.Info("UI", "Metin stabilizasyonu devre disi birakildi");
        SaveAppSettingsAsync();
    }

    private void ChkForceWinRtOcr_Checked(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi || _engine?.CurrentProfile == null) return;
        _engine.CurrentProfile.ForceWinRtOcr = true;
        Log.Info("UI", "WinRT OCR zorlama etkinlestirildi");
        SaveAppSettingsAsync();
    }

    private void ChkForceWinRtOcr_Unchecked(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi) return;
        bool val = ChkForceWinRtOcr.IsChecked == true;
        _engine.CurrentProfile.ForceWinRtOcr = val;
        SaveAppSettingsAsync();
    }
}
