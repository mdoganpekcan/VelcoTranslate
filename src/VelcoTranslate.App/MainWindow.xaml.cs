using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using VelcoTranslate.App.Views;
using VelcoTranslate.Core.Engine;
using VelcoTranslate.Core.Interop;
using VelcoTranslate.Core.Models;

namespace VelcoTranslate.App;

public partial class MainWindow : Window
{
    private const int HOTKEY_ID_F8 = 9001;
    private const int HOTKEY_ID_F9 = 9002;
    private const int HOTKEY_ID_F10 = 9003;

    private const uint VK_F8 = 0x77;
    private const uint VK_F9 = 0x78;
    private const uint VK_F10 = 0x79;

    private readonly TranslationEngine _engine = new();
    private SubtitleOverlayWindow? _overlay;
    private HwndSource? _hwndSource;
    private readonly ObservableCollection<TranslationItemViewModel> _logItems = new();
    private readonly ObservableCollection<TranslationItemViewModel> _filteredLogItems = new();
    private readonly List<GameProfile> _profiles = new();
    private readonly List<WindowInfo> _windows = new();
    private bool _isInteractiveOverlayMode;

    public record TranslationItemViewModel(string OriginalText, string TranslatedText);
    public record GlossaryItem(string Key, string Value);

    public MainWindow()
    {
        InitializeComponent();
        LstTranslationLog.ItemsSource = _filteredLogItems;

        Loaded += OnWindowLoaded;
        Closing += OnWindowClosing;

        InitProfiles();
        RefreshGameWindows();
        WireEngineEvents();
    }

    private void InitProfiles()
    {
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

        CmbProfiles.Items.Clear();
        foreach (var p in _profiles)
        {
            CmbProfiles.Items.Add(p.GameName);
        }
        CmbProfiles.SelectedIndex = 0;
    }

    private void RefreshGameWindows()
    {
        _windows.Clear();
        CmbGameWindows.Items.Clear();
        CmbGameWindows.Items.Add("🖥️ Tüm Ekran (Desktop / Tam Ekran)");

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
        _engine.SubtitleTranslatedWithBounds += (orig, trans, fromCache, ocrBounds) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    _overlay?.UpdateText(trans, fromCache, orig, ocrBounds);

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
                    TxtTransLatency.Text = $"{transMs} ms";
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

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        _overlay = new SubtitleOverlayWindow();
        _overlay.ApplyProfile(_engine.CurrentProfile);

        nint hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(HwndHook);

        NativeMethods.RegisterHotKey(hwnd, HOTKEY_ID_F8, NativeMethods.MOD_NONE, VK_F8);
        NativeMethods.RegisterHotKey(hwnd, HOTKEY_ID_F9, NativeMethods.MOD_NONE, VK_F9);
        NativeMethods.RegisterHotKey(hwnd, HOTKEY_ID_F10, NativeMethods.MOD_NONE, VK_F10);

        ScanPatches();
        UpdatePatchStats();
    }

    private nint HwndHook(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            if (id == HOTKEY_ID_F8)
            {
                _engine.Toggle();
                handled = true;
            }
            else if (id == HOTKEY_ID_F9)
            {
                OnSelectRoiClicked(this, new RoutedEventArgs());
                handled = true;
            }
            else if (id == HOTKEY_ID_F10)
            {
                if (_overlay != null)
                {
                    if (_overlay.IsVisible) _overlay.Hide();
                    else _overlay.Show();
                }
                handled = true;
            }
        }

        return 0;
    }

    private void OnToggleEngineClicked(object sender, RoutedEventArgs e)
    {
        SyncProfileFromUi();
        _engine.Toggle();
    }

    private void OnRefreshWindowsClicked(object sender, RoutedEventArgs e)
    {
        RefreshGameWindows();
    }

    private SubtitleRegion ComputeEffectiveRegion()
    {
        var region = _engine.CurrentProfile.Region;
        if (_engine.TargetWindowHwnd != 0 && _engine.CurrentProfile.TrackWindowPosition)
        {
            var rect = WindowHelper.GetActualWindowRect(_engine.TargetWindowHwnd);
            if (rect.Width > 100 && rect.Height > 100)
            {
                return new SubtitleRegion(
                    rect.Left + region.X,
                    rect.Top + region.Y,
                    region.Width,
                    region.Height,
                    region.ScaleFactor
                );
            }
        }
        return region;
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

        _overlay?.ApplyProfile(_engine.CurrentProfile, ComputeEffectiveRegion());
    }

    private void OnGameWindowSelected(object sender, SelectionChangedEventArgs e)
    {
        int idx = CmbGameWindows.SelectedIndex;
        if (idx <= 0)
        {
            _engine.TargetWindowHwnd = 0;
        }
        else if (idx - 1 < _windows.Count)
        {
            var win = _windows[idx - 1];
            _engine.TargetWindowHwnd = win.Hwnd;
            _engine.CurrentProfile.TargetWindowTitle = win.Title;
            _engine.CurrentProfile.TargetProcessName = win.ProcessName;
        }

        if (_engine.CurrentProfile.MaskModeEnabled)
        {
            _overlay?.ApplyProfile(_engine.CurrentProfile, ComputeEffectiveRegion());
        }
    }

    private void OnSelectRoiClicked(object sender, RoutedEventArgs e)
    {
        var selector = new RoiSelectorWindow();
        selector.RegionSelected += region =>
        {
            Dispatcher.Invoke(() =>
            {
                TxtRoiX.Text = region.X.ToString();
                TxtRoiY.Text = region.Y.ToString();
                TxtRoiW.Text = region.Width.ToString();
                TxtRoiH.Text = region.Height.ToString();

                _engine.CurrentProfile.Region = region;
                _overlay?.ApplyProfile(_engine.CurrentProfile, ComputeEffectiveRegion());
            });
        };
        selector.ShowDialog();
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
            TxtPatchStats.Text = $"(Toplam {_engine.TranslationManager.PatchDatabase.TotalReplicas:N0} replik hazır - 0ms)";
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
            Title = "Oyun Yaması veya Altyazı Dosyası Seç (.json, .srt)",
            Filter = "Oyun Yamaları (*.json;*.srt)|*.json;*.srt|Tüm Dosyalar (*.*)|*.*"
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

            UpdatePatchStats();
            MessageBox.Show($"'{Path.GetFileName(ofd.FileName)}' dosyasından {count:N0} replik başarıyla yüklendi!\nToplam Hazır Replik: {_engine.TranslationManager.PatchDatabase.TotalReplicas:N0}", "Yama Yüklendi", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void OnProviderRadioChecked(object sender, RoutedEventArgs e)
    {
        if (_engine == null) return;

        if (RbProviderLocal?.IsChecked == true)
        {
            _engine.TranslationManager.PrimaryProvider = _engine.TranslationManager.LocalDictionary;
            _engine.CurrentProfile.PreferredProvider = "LocalDictionary";
        }
        else if (RbProviderGemini?.IsChecked == true)
        {
            _engine.TranslationManager.PrimaryProvider = _engine.TranslationManager.GeminiProvider;
            _engine.CurrentProfile.PreferredProvider = "Gemini";
        }
        else if (RbProviderDeepL?.IsChecked == true)
        {
            _engine.TranslationManager.PrimaryProvider = _engine.TranslationManager.DeepLProvider;
            _engine.CurrentProfile.PreferredProvider = "DeepL";
        }
        else if (RbProviderGoogleWeb?.IsChecked == true)
        {
            _engine.TranslationManager.SetPrimaryProviderByName("Google");
            _engine.CurrentProfile.PreferredProvider = "GoogleWeb";
        }
        else if (RbProviderCustomAi?.IsChecked == true)
        {
            _engine.TranslationManager.PrimaryProvider = _engine.TranslationManager.OpenAiProvider;
            _engine.CurrentProfile.PreferredProvider = "CustomAi";
        }
    }

    private void OnSaveGeminiKeyClicked(object sender, RoutedEventArgs e)
    {
        string key = TxtGeminiApiKey.Text.Trim();
        string model = (CmbGeminiModel.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "gemini-2.5-flash";

        _engine.CurrentProfile.GeminiApiKey = key;
        _engine.CurrentProfile.GeminiModel = model;
        _engine.TranslationManager.GeminiProvider.ApiKey = key;
        _engine.TranslationManager.GeminiProvider.ModelName = model;

        if (RbProviderGemini != null) RbProviderGemini.IsChecked = true;
        _engine.TranslationManager.PrimaryProvider = _engine.TranslationManager.GeminiProvider;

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
        string key = TxtDeepLApiKey.Text.Trim();
        _engine.CurrentProfile.DeepLApiKey = key;
        _engine.TranslationManager.DeepLProvider.ApiKey = key;

        if (RbProviderDeepL != null) RbProviderDeepL.IsChecked = true;
        _engine.TranslationManager.PrimaryProvider = _engine.TranslationManager.DeepLProvider;

        MessageBox.Show("DeepL API anahtarı başarıyla kaydedildi ve aktif çeviri motoru yapıldı!", "DeepL", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OnOpenDeepLLinkClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://www.deepl.com/pro-api") { UseShellExecute = true });
        }
        catch { }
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

        _engine.CurrentProfile.GeminiApiKey = TxtGeminiApiKey.Text.Trim();
        _engine.CurrentProfile.GeminiModel = (CmbGeminiModel.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "gemini-2.5-flash";
        _engine.TranslationManager.GeminiProvider.ApiKey = _engine.CurrentProfile.GeminiApiKey;
        _engine.TranslationManager.GeminiProvider.ModelName = _engine.CurrentProfile.GeminiModel;

        _engine.CurrentProfile.DeepLApiKey = TxtDeepLApiKey.Text.Trim();
        _engine.TranslationManager.DeepLProvider.ApiKey = _engine.CurrentProfile.DeepLApiKey;

        _engine.CurrentProfile.OpenAiBaseUrl = TxtOpenAiUrl.Text.Trim();
        _engine.CurrentProfile.OpenAiModel = TxtOpenAiModel.Text.Trim();
        _engine.TranslationManager.OpenAiProvider.BaseUrl = _engine.CurrentProfile.OpenAiBaseUrl;
        _engine.TranslationManager.OpenAiProvider.Model = _engine.CurrentProfile.OpenAiModel;

        _engine.CurrentProfile.FontSize = SliderFontSize.Value;
        _engine.CurrentProfile.TextColor = TxtTextColor.Text.Trim();
        _engine.CurrentProfile.TextStrokeColor = TxtStrokeColor.Text.Trim();
        _engine.CurrentProfile.TextStrokeThickness = SliderStroke.Value;
        _engine.CurrentProfile.OverlayOpacity = SliderOpacity.Value;
        _engine.CurrentProfile.OverlayCornerRadius = SliderCornerRadius.Value;

        _engine.CurrentProfile.TtsEnabled = ChkTtsEnabled.IsChecked ?? false;
        _engine.CurrentProfile.TtsVolume = SliderTtsVolume.Value / 100.0;
        _engine.TtsService.IsEnabled = _engine.CurrentProfile.TtsEnabled;
        _engine.TtsService.Volume = _engine.CurrentProfile.TtsVolume;

        _overlay?.ApplyProfile(_engine.CurrentProfile, ComputeEffectiveRegion());
    }

    private void OnProfileChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CmbProfiles.SelectedIndex >= 0 && CmbProfiles.SelectedIndex < _profiles.Count)
        {
            var p = _profiles[CmbProfiles.SelectedIndex];
            _engine.CurrentProfile = p;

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

            TxtGeminiApiKey.Text = p.GeminiApiKey;
            TxtDeepLApiKey.Text = p.DeepLApiKey;
            TxtOpenAiUrl.Text = p.OpenAiBaseUrl;
            TxtOpenAiModel.Text = p.OpenAiModel;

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

            SliderFontSize.Value = p.FontSize;
            TxtTextColor.Text = p.TextColor;
            TxtStrokeColor.Text = p.TextStrokeColor;
            SliderStroke.Value = p.TextStrokeThickness;
            SliderOpacity.Value = p.OverlayOpacity;
            SliderCornerRadius.Value = p.OverlayCornerRadius;

            ChkTtsEnabled.IsChecked = p.TtsEnabled;
            SliderTtsVolume.Value = p.TtsVolume * 100.0;

            RefreshGlossaryUi();
            _overlay?.ApplyProfile(p, ComputeEffectiveRegion());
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

    private void OnNewProfileClicked(object sender, RoutedEventArgs e)
    {
        string newName = $"Özel Oyun {_profiles.Count + 1}";
        var newProfile = new GameProfile { GameName = newName };
        _profiles.Add(newProfile);
        CmbProfiles.Items.Add(newName);
        CmbProfiles.SelectedIndex = _profiles.Count - 1;
    }

    private void OnSaveProfileClicked(object sender, RoutedEventArgs e)
    {
        SyncProfileFromUi();
        MessageBox.Show("Oyun profili başarıyla güncellendi ve kaydedildi!", "VelcoTranslate", MessageBoxButton.OK, MessageBoxImage.Information);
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
            string json = JsonSerializer.Serialize(_engine.CurrentProfile, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(sfd.FileName, json);
            MessageBox.Show("Profil başarıyla dışa aktarıldı!", "VelcoTranslate", MessageBoxButton.OK, MessageBoxImage.Information);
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
                var profile = JsonSerializer.Deserialize<GameProfile>(json);
                if (profile != null)
                {
                    _profiles.Add(profile);
                    CmbProfiles.Items.Add(profile.GameName);
                    CmbProfiles.SelectedIndex = _profiles.Count - 1;
                    MessageBox.Show("Profil başarıyla içe aktarıldı!", "VelcoTranslate", MessageBoxButton.OK, MessageBoxImage.Information);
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
            _overlay?.ApplyProfile(_engine.CurrentProfile, ComputeEffectiveRegion());
        }
    }

    private void OnFontWeightChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CmbFontWeight.SelectedItem is ComboBoxItem item && _engine?.CurrentProfile != null)
        {
            _engine.CurrentProfile.FontWeightName = item.Content.ToString() ?? "SemiBold";
            _overlay?.ApplyProfile(_engine.CurrentProfile, ComputeEffectiveRegion());
        }
    }

    private void OnFontSizeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtFontSizeVal != null) TxtFontSizeVal.Text = $"{(int)e.NewValue} pt";
        if (_engine?.CurrentProfile != null)
        {
            _engine.CurrentProfile.FontSize = e.NewValue;
            _overlay?.ApplyProfile(_engine.CurrentProfile, ComputeEffectiveRegion());
        }
    }

    private void OnStrokeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtStrokeVal != null) TxtStrokeVal.Text = $"{(int)e.NewValue} px";
        if (_engine?.CurrentProfile != null)
        {
            _engine.CurrentProfile.TextStrokeThickness = e.NewValue;
            _overlay?.ApplyProfile(_engine.CurrentProfile, ComputeEffectiveRegion());
        }
    }

    private void OnOpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtOpacityVal != null) TxtOpacityVal.Text = $"%{(int)(e.NewValue * 100)}";
        if (_engine?.CurrentProfile != null)
        {
            _engine.CurrentProfile.OverlayOpacity = e.NewValue;
            _overlay?.ApplyProfile(_engine.CurrentProfile, ComputeEffectiveRegion());
        }
    }

    private void OnCornerRadiusChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtCornerRadiusVal != null) TxtCornerRadiusVal.Text = $"{(int)e.NewValue} px";
        if (_engine?.CurrentProfile != null)
        {
            _engine.CurrentProfile.OverlayCornerRadius = e.NewValue;
            _overlay?.ApplyProfile(_engine.CurrentProfile, ComputeEffectiveRegion());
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
            _overlay?.ApplyProfile(_engine.CurrentProfile, ComputeEffectiveRegion());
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
        nint hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.UnregisterHotKey(hwnd, HOTKEY_ID_F8);
        NativeMethods.UnregisterHotKey(hwnd, HOTKEY_ID_F9);
        NativeMethods.UnregisterHotKey(hwnd, HOTKEY_ID_F10);

        _engine.Dispose();
        _overlay?.Close();
    }
}
