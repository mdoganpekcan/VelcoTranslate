using System.Windows;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using VelcoTranslate.Core.Interop;
using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Text;

namespace VelcoTranslate.App.Views;

public partial class SubtitleOverlayWindow : Window
{
    private nint _hwnd;
    private bool _isClickThrough = true;
    private GameProfile _profile = new();
    private SubtitleRegion _effectiveRoi = SubtitleRegion.Default;
    private SubtitleRegion _targetScreenBounds = new(0, 0, 1920, 1080);
    private bool _hasReceivedSubtitle;
    private string _lastOriginalText = string.Empty;
    private string _lastTranslatedText = string.Empty;
    private OcrBounds? _lastOcrBounds;
    private IReadOnlyList<OcrBounds>? _lastLineBounds;
    private uint? _lastAmbientMaskColorArgb;
    private double? _smoothedGameFontSizeDip;
    private DispatcherTimer? _noticeTimer;
    private DispatcherTimer? _autoHideTimer;
    private bool _showingNoticeOnly;

    public void ResetFontSmoothing()
    {
        _smoothedGameFontSizeDip = null;
    }

    public SubtitleOverlayWindow()
    {
        InitializeComponent();
        Opacity = 0.0; // Stay invisible until a real subtitle, test subtitle, or interactive drag arrives
        Loaded += OnLoaded;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        ApplyWindowStyles();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_hwnd != 0)
        {
            ApplyWindowStyles();
        }
    }

    private void ApplyWindowStyles()
    {
        if (_hwnd == 0) return;

        if (_isClickThrough)
        {
            NativeMethods.MakeWindowClickThrough(_hwnd);
        }

        // Kural 4: Altyazı penceresini DAİMA ekran yakalamadan hariç tut (WDA_EXCLUDEFROMCAPTURE).
        // Bu sayede kendi Türkçe çevirimiz OCR tarafından tekrar yakalanmaz ve sonsuz döngü önlenir.
        NativeMethods.ExcludeFromCapture(_hwnd);
    }

    public void SetInteractiveMode(bool interactive)
    {
        _isClickThrough = !interactive;
        IsHitTestVisible = interactive;
        Focusable = interactive;

        if (_hwnd != 0)
        {
            if (interactive)
            {
                nint exStyle = NativeMethods.GetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE);
                exStyle &= ~((nint)NativeMethods.WS_EX_TRANSPARENT);
                NativeMethods.SetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE, exStyle);
                OverlayBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(220, 56, 189, 248));
                OverlayBorder.BorderThickness = new Thickness(2);
                OverlayBorder.Cursor = System.Windows.Input.Cursors.SizeAll;

                if (Opacity < 1.0)
                {
                    BeginAnimation(OpacityProperty, null);
                    Opacity = 1.0;
                }
            }
            else
            {
                NativeMethods.MakeWindowClickThrough(_hwnd);
                ApplyBorderFrameStyle();
                OverlayBorder.Cursor = null;
            }

            NativeMethods.ExcludeFromCapture(_hwnd);
        }
    }

    private nint EnsureWindowHandle()
    {
        if (_hwnd == 0)
        {
            _hwnd = new WindowInteropHelper(this).EnsureHandle();
            ApplyWindowStyles();
        }
        return _hwnd;
    }

    private void PositionWindowPhysical(int physX, int physY, int physW, int physH, bool showWindow)
    {
        nint hwnd = EnsureWindowHandle();
        if (hwnd == 0) return;

        int safeW = Math.Max(40, physW);
        int safeH = Math.Max(32, physH);

        uint flags = NativeMethods.SWP_NOACTIVATE | (showWindow ? NativeMethods.SWP_SHOWWINDOW : 0u);
        NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, physX, physY, safeW, safeH, flags);
    }

    private void AssertTopMost()
    {
        nint hwnd = EnsureWindowHandle();
        if (hwnd == 0) return;

        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HWND_TOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW
        );
    }

    private (double DpiX, double DpiY) GetDpiScales()
    {
        if (_hwnd != 0)
        {
            uint dpiVal = NativeMethods.GetDpiForWindow(_hwnd);
            if (dpiVal >= 72)
            {
                double scale = dpiVal / 96.0;
                return (scale, scale);
            }
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        return (dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0, dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0);
    }

    private void ApplyBorderFrameStyle()
    {
        if (!_isClickThrough) return; // Interactive mode keeps highlight border

        if (!_profile.ShowBorderFrame || _profile.StylePreset == SubtitleStylePreset.NetflixClean || _profile.StylePreset == SubtitleStylePreset.SoftMask)
        {
            OverlayBorder.BorderThickness = new Thickness(0);
            OverlayBorder.BorderBrush = Brushes.Transparent;
            return;
        }

        if (_profile.StylePreset == SubtitleStylePreset.ObsidianCinema)
        {
            OverlayBorder.BorderThickness = new Thickness(1.0);
            OverlayBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(0x38, 0x7C, 0x6C, 0xFF));
        }
        else
        {
            OverlayBorder.BorderThickness = new Thickness(1.5);
            OverlayBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(112, 56, 117, 232));
        }
    }

    private Brush ResolveBrush(string? hex, Brush fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        try
        {
            if (new BrushConverter().ConvertFromString(hex) is Brush b) return b;
        }
        catch { }
        return fallback;
    }

    public void ApplyProfile(
        GameProfile profile,
        SubtitleRegion? effectiveRegionOverride = null,
        SubtitleRegion? targetScreenBoundsOverride = null)
    {
        Dispatcher.Invoke(() =>
        {
            _profile = profile;
            _effectiveRoi = effectiveRegionOverride ?? profile.Region;
            if (targetScreenBoundsOverride != null && targetScreenBoundsOverride.IsValid)
            {
                _targetScreenBounds = targetScreenBoundsOverride;
            }

            if (!profile.OverlayVisible)
            {
                Hide();
                return;
            }

            if (_hwnd != 0)
            {
                NativeMethods.ExcludeFromCapture(_hwnd);
            }

            var (dpiX, dpiY) = GetDpiScales();

            // Font & Typography
            var fontFamily = new FontFamily(profile.FontFamilyName ?? "Segoe UI");
            SubtitleText.FontFamily = fontFamily;
            SubtitleOutline.FontFamily = fontFamily;

            double targetFontSize = ResolveTargetFontSize(profile, dpiY);
            SubtitleText.FontSize = targetFontSize;
            SubtitleOutline.FontSize = targetFontSize;

            var weight = profile.IsBold || profile.FontWeightName == "Bold"
                ? FontWeights.Bold
                : (profile.FontWeightName == "Normal" ? FontWeights.Normal : FontWeights.SemiBold);
            SubtitleText.FontWeight = weight;
            SubtitleOutline.FontWeight = weight;

            // Colors & Stroke
            var textBrush = ResolveBrush(profile.TextColor, Brushes.White);
            var strokeBrush = ResolveBrush(profile.TextStrokeColor, Brushes.Black);
            SubtitleText.Foreground = textBrush;
            SubtitleOutline.Foreground = strokeBrush;
            if (strokeBrush is SolidColorBrush scb)
            {
                TextStrokeGlow.Color = scb.Color;
            }

            TextStrokeGlow.BlurRadius = profile.TextStrokeThickness * 3.0;
            SubtitleOutline.Visibility = profile.TextStrokeThickness > 0 ? Visibility.Visible : Visibility.Collapsed;

            // Padding, Corner Radius & Border Frame
            double padH = Math.Clamp(profile.BarPaddingPx, 4, 60);
            double padV = Math.Clamp(padH * 0.5, 4, 30);
            OverlayBorder.Padding = new Thickness(padH, padV, padH, padV);
            OverlayBorder.CornerRadius = profile.StylePreset switch
            {
                SubtitleStylePreset.ObsidianCinema => new CornerRadius(10),
                SubtitleStylePreset.SoftMask => new CornerRadius(8),
                _ => new CornerRadius(profile.OverlayCornerRadius)
            };
            ApplyBorderFrameStyle();

            // Re-render current text in case speaker coloring or text color changed
            if (_hasReceivedSubtitle)
            {
                RenderFormattedText(_lastTranslatedText, textBrush);
            }

            ApplyPlacementLayout(targetFontSize, dpiX, dpiY);
        });
    }

    private void ApplyPlacementLayout(double fontSize, double dpiX, double dpiY)
    {
        bool isCoverMask = _profile.MaskModeEnabled && _profile.PlacementMode == SubtitlePlacement.Cover;
        // Never show the window before a real subtitle arrives unless interactive drag mode is active
        bool shouldShow = _profile.OverlayVisible && (_hasReceivedSubtitle || !_isClickThrough);

        // Background & Opacity
        if (_profile.MaskModeEnabled)
        {
            OverlayBorder.Background = ResolveMaskBackgroundBrush();
            OverlayBorder.Opacity = 1.0;
        }
        else
        {
            ApplyNonMaskPresetStyle();
        }

        if (isCoverMask)
        {
            // Place window at exact physical virtual-desktop ROI coordinates across all monitors
            PositionWindowPhysical(_effectiveRoi.X, _effectiveRoi.Y, _effectiveRoi.Width, _effectiveRoi.Height, shouldShow);

            // Re-read DPI of destination monitor after SetWindowPos
            var (destDpiX, destDpiY) = GetDpiScales();
            double roiWidthDip = Math.Max(_effectiveRoi.Width / destDpiX, 40.0);
            double roiHeightDip = Math.Max(_effectiveRoi.Height / destDpiY, 32.0);
            double screenWidthDip = Math.Max(_targetScreenBounds.Width / destDpiX, 320.0);
            double manualBarWidthDip = _profile.BarWidthPercent >= 20
                ? Math.Clamp(screenWidthDip * (_profile.BarWidthPercent / 100.0), 120.0, screenWidthDip)
                : 0.0;

            if (_hasReceivedSubtitle)
            {
                ApplyTightMaskLayout(fontSize, destDpiX, destDpiY, roiWidthDip, roiHeightDip, manualBarWidthDip);
            }
            else
            {
                OverlayBorder.HorizontalAlignment = HorizontalAlignment.Center;
                OverlayBorder.VerticalAlignment = VerticalAlignment.Center;
                OverlayBorder.Margin = new Thickness(0);
                OverlayBorder.MinWidth = manualBarWidthDip;
                OverlayBorder.MinHeight = 0;
                OverlayBorder.MaxWidth = roiWidthDip;
                OverlayBorder.MaxHeight = roiHeightDip;
                OverlayBorder.Width = double.NaN;
                OverlayBorder.Height = double.NaN;

                if (_isClickThrough)
                {
                    BeginAnimation(OpacityProperty, null);
                    Opacity = 0.0;
                }
            }
            return;
        }

        // Above / Below / Fixed / Normal Cover-without-Mask
        if (_profile.PlacementMode == SubtitlePlacement.Above || _profile.PlacementMode == SubtitlePlacement.Below)
        {
            int ocrTopPhys = _effectiveRoi.Y + (_lastOcrBounds != null && _lastOcrBounds.IsValid ? (int)Math.Round(_lastOcrBounds.Y) : 0);
            int ocrBottomPhys = _effectiveRoi.Y + (_lastOcrBounds != null && _lastOcrBounds.IsValid ? (int)Math.Round(_lastOcrBounds.Y + _lastOcrBounds.Height) : _effectiveRoi.Height);

            int boxW = _profile.BarWidthPercent >= 20
                ? Math.Clamp((int)Math.Round(_targetScreenBounds.Width * (_profile.BarWidthPercent / 100.0)), 160, _targetScreenBounds.Width)
                : Math.Max(_effectiveRoi.Width, 240);
            int boxH = Math.Max(_effectiveRoi.Height, 96);

            int x = Math.Clamp(
                _effectiveRoi.X + (_effectiveRoi.Width - boxW) / 2,
                _targetScreenBounds.X,
                _targetScreenBounds.X + Math.Max(0, _targetScreenBounds.Width - boxW)
            );
            int y = _profile.PlacementMode == SubtitlePlacement.Above
                ? Math.Max(_targetScreenBounds.Y, ocrTopPhys - boxH - 8)
                : Math.Min(_targetScreenBounds.Y + Math.Max(0, _targetScreenBounds.Height - boxH), ocrBottomPhys + 8);

            PositionWindowPhysical(x, y, boxW, boxH, shouldShow);
        }
        else if (_profile.PlacementMode == SubtitlePlacement.Fixed)
        {
            var fixedPhys = VirtualScreenMapper.ComputeFixedPlacementPhysicalBounds(
                _targetScreenBounds,
                _profile.FixedBottomOffsetPercent,
                _profile.BarWidthPercent,
                _profile.OverlayWidth,
                _profile.OverlayHeight
            );
            PositionWindowPhysical(fixedPhys.X, fixedPhys.Y, fixedPhys.Width, fixedPhys.Height, shouldShow);
        }
        else
        {
            // Cover placement with MaskMode disabled -> place directly over active ROI on any monitor
            int boxW = _profile.BarWidthPercent >= 20
                ? Math.Clamp((int)Math.Round(_targetScreenBounds.Width * (_profile.BarWidthPercent / 100.0)), 160, _targetScreenBounds.Width)
                : Math.Max(_effectiveRoi.Width, 240);
            int boxH = Math.Max(_effectiveRoi.Height, 96);
            int x = _effectiveRoi.X + (_effectiveRoi.Width - boxW) / 2;
            int y = _effectiveRoi.Y;

            PositionWindowPhysical(x, y, boxW, boxH, shouldShow);
        }

        var (finalDpiX, _) = GetDpiScales();
        double finalScreenWidthDip = Math.Max(_targetScreenBounds.Width / finalDpiX, 320.0);
        double finalManualWidthDip = _profile.BarWidthPercent >= 20
            ? Math.Clamp(finalScreenWidthDip * (_profile.BarWidthPercent / 100.0), 120.0, finalScreenWidthDip)
            : 0.0;

        OverlayBorder.HorizontalAlignment = HorizontalAlignment.Center;
        OverlayBorder.VerticalAlignment = VerticalAlignment.Center;
        OverlayBorder.Margin = new Thickness(0);
        OverlayBorder.MinWidth = finalManualWidthDip;
        OverlayBorder.MinHeight = 0;
        OverlayBorder.MaxWidth = finalManualWidthDip > 0 ? finalManualWidthDip : double.PositiveInfinity;
        OverlayBorder.MaxHeight = double.PositiveInfinity;
        OverlayBorder.Width = double.NaN;
        OverlayBorder.Height = double.NaN;

        if (!_hasReceivedSubtitle && _isClickThrough)
        {
            BeginAnimation(OpacityProperty, null);
            Opacity = 0.0;
        }
    }

    private double ResolveTargetFontSize(GameProfile profile, double dpiY)
    {
        double baseSize = profile.FontSize > 0 ? profile.FontSize : 23.0;

        if (profile.AutoMatchGameFontSize && ((_lastLineBounds != null && _lastLineBounds.Count > 0) || (_lastOcrBounds != null && _lastOcrBounds.IsValid)))
        {
            double estimated = SubtitleFontScaler.EstimateGameFontSizeDip(
                _lastLineBounds,
                _lastOcrBounds,
                dpiY,
                baseSize,
                _smoothedGameFontSizeDip);
            _smoothedGameFontSizeDip = estimated;
            baseSize = estimated;
        }

        bool isMaskOrCover = profile.MaskModeEnabled || profile.PlacementMode == SubtitlePlacement.Cover;
        if (isMaskOrCover && profile.MaskMicroFitEnabled && !string.IsNullOrWhiteSpace(_lastOriginalText))
        {
            return SubtitleFontScaler.CalculateMicroFitFontSize(
                baseSize,
                _lastOriginalText.Length,
                _lastTranslatedText.Length,
                true);
        }

        return SubtitleFontScaler.CalculateAdaptiveFontSize(
            baseSize,
            _lastTranslatedText.Length,
            isMaskOrCover);
    }

    private Brush ResolveMaskBackgroundBrush()
    {
        if (_profile.AdaptiveMaskColorEnabled && _lastAmbientMaskColorArgb.HasValue)
        {
            uint argb = _lastAmbientMaskColorArgb.Value;
            return new SolidColorBrush(Color.FromArgb(
                (byte)(argb >> 24),
                (byte)(argb >> 16),
                (byte)(argb >> 8),
                (byte)argb));
        }

        if (_profile.StylePreset == SubtitleStylePreset.SoftMask)
        {
            return new SolidColorBrush(Color.FromArgb(0xEB, 0x0A, 0x0C, 0x12));
        }

        return new SolidColorBrush(Color.FromArgb(0xEE, 0x0C, 0x0E, 0x14));
    }

    private void ApplyNonMaskPresetStyle()
    {
        switch (_profile.StylePreset)
        {
            case SubtitleStylePreset.NetflixClean:
                OverlayBorder.Background = Brushes.Transparent;
                OverlayBorder.Opacity = 1.0;
                BorderShadow.Opacity = 0.0;
                break;

            case SubtitleStylePreset.SoftMask:
                OverlayBorder.Background = new SolidColorBrush(Color.FromArgb(0xEB, 0x0A, 0x0C, 0x12));
                OverlayBorder.Opacity = _profile.OverlayOpacity;
                BorderShadow.BlurRadius = 18;
                BorderShadow.ShadowDepth = 0;
                BorderShadow.Opacity = 0.85;
                break;

            case SubtitleStylePreset.ObsidianCinema:
                OverlayBorder.Background = new SolidColorBrush(Color.FromArgb(0xD9, 0x10, 0x12, 0x18));
                OverlayBorder.Opacity = _profile.OverlayOpacity;
                BorderShadow.BlurRadius = 16;
                BorderShadow.ShadowDepth = 2;
                BorderShadow.Opacity = 0.82;
                break;

            case SubtitleStylePreset.Custom:
            default:
                OverlayBorder.Background = ResolveBrush(_profile.BackgroundColor, new SolidColorBrush(Color.FromArgb(204, 11, 14, 20)));
                OverlayBorder.Opacity = _profile.OverlayOpacity;
                BorderShadow.BlurRadius = 12;
                BorderShadow.ShadowDepth = 2;
                BorderShadow.Opacity = 0.8;
                break;
        }
    }

    private void ApplyTightMaskLayout(double fontSize, double dpiX, double dpiY, double roiWidthDip, double roiHeightDip, double manualBarWidthDip)
    {
        var maskBounds = SubtitleMaskSizer.ComputeLineAwareMaskBounds(
            _lastLineBounds,
            _lastOcrBounds,
            _lastOriginalText,
            _lastTranslatedText,
            roiWidthDip,
            roiHeightDip,
            fontSize,
            dpiX,
            dpiY
        );

        double targetW = manualBarWidthDip > 0
            ? Math.Min(roiWidthDip, Math.Max(maskBounds.Width, manualBarWidthDip))
            : maskBounds.Width;

        double clampedX = Math.Clamp(maskBounds.X - ((targetW - maskBounds.Width) / 2.0), 0.0, Math.Max(0.0, roiWidthDip - targetW));

        double compactPadH = Math.Clamp(_profile.BarPaddingPx, 6, 12);
        double compactPadV = Math.Clamp(compactPadH * 0.45, 3, 6);
        OverlayBorder.Padding = new Thickness(compactPadH, compactPadV, compactPadH, compactPadV);
        OverlayBorder.HorizontalAlignment = HorizontalAlignment.Left;
        OverlayBorder.VerticalAlignment = VerticalAlignment.Top;
        OverlayBorder.Margin = new Thickness(clampedX, maskBounds.Y, 0, 0);
        OverlayBorder.MinWidth = targetW;
        OverlayBorder.MinHeight = maskBounds.Height;
        // CRITICAL: Lock MaxWidth to targetW so WPF wraps text to the real original subtitle width instead of the full F9 ROI
        OverlayBorder.MaxWidth = Math.Min(roiWidthDip, targetW);
        OverlayBorder.MaxHeight = roiHeightDip;
        OverlayBorder.Width = double.NaN;
        OverlayBorder.Height = double.NaN;
        OverlayBorder.Background = ResolveMaskBackgroundBrush();
        OverlayBorder.Opacity = 1.0;

        BorderShadow.BlurRadius = 16;
        BorderShadow.ShadowDepth = 0;
        BorderShadow.Opacity = 0.85;
    }

    private void RenderFormattedText(string text, Brush textBrush)
    {
        SubtitleText.Inlines.Clear();
        SubtitleOutline.Inlines.Clear();

        if (_profile.ColorizeSpeakerName)
        {
            var (speaker, body) = SpeakerNameParser.SplitSpeaker(text);
            if (!string.IsNullOrEmpty(speaker))
            {
                var speakerBrush = ResolveBrush(_profile.SpeakerNameColor, new SolidColorBrush(Color.FromRgb(56, 189, 248)));

                SubtitleText.Inlines.Add(new Run($"{speaker}: ") { Foreground = speakerBrush, FontWeight = FontWeights.Bold });
                SubtitleText.Inlines.Add(new Run(body) { Foreground = textBrush });

                SubtitleOutline.Inlines.Add(new Run($"{speaker}: ") { FontWeight = FontWeights.Bold });
                SubtitleOutline.Inlines.Add(new Run(body));
                return;
            }
        }

        SubtitleText.Text = text;
        SubtitleOutline.Text = text;
    }

    public void UpdateMaskPosition(SubtitleRegion effectiveRegion)
    {
        Dispatcher.Invoke(() =>
        {
            if (!effectiveRegion.IsValid) return;
            _effectiveRoi = effectiveRegion;

            if (!_profile.MaskModeEnabled && _profile.PlacementMode == SubtitlePlacement.Fixed) return;

            var (dpiX, dpiY) = GetDpiScales();
            ApplyPlacementLayout(SubtitleText.FontSize, dpiX, dpiY);
        });
    }

    public void UpdateText(
        string text,
        bool isFromCache,
        string? originalText = null,
        OcrBounds? ocrBounds = null,
        IReadOnlyList<OcrBounds>? lineBounds = null,
        uint? ambientMaskColorArgb = null,
        int? autoHideMs = null)
    {
        Dispatcher.Invoke(() =>
        {
            if (!_profile.OverlayVisible) return;

            _autoHideTimer?.Stop();

            bool wasHiddenOrFaded = !IsVisible || Opacity < 0.85;
            _hasReceivedSubtitle = true;
            _showingNoticeOnly = false;
            OverlayBorder.Visibility = Visibility.Visible;
            _lastTranslatedText = text ?? string.Empty;
            _lastOriginalText = originalText ?? _lastTranslatedText;
            _lastOcrBounds = ocrBounds;
            _lastLineBounds = lineBounds;
            _lastAmbientMaskColorArgb = ambientMaskColorArgb;

            var (dpiX, dpiY) = GetDpiScales();
            double targetFontSize = ResolveTargetFontSize(_profile, dpiY);
            SubtitleText.FontSize = targetFontSize;
            SubtitleOutline.FontSize = targetFontSize;

            var textBrush = ResolveBrush(_profile.TextColor, Brushes.White);
            RenderFormattedText(_lastTranslatedText, textBrush);

            ApplyPlacementLayout(targetFontSize, dpiX, dpiY);

            if (_profile.OverlayVisible && !IsVisible)
            {
                Show();
            }

            if (_profile.SmoothTransitionsEnabled && wasHiddenOrFaded)
            {
                var fadeIn = new DoubleAnimation(Opacity, 1.0, TimeSpan.FromMilliseconds(120))
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                };
                BeginAnimation(OpacityProperty, fadeIn);
            }
            else
            {
                BeginAnimation(OpacityProperty, null);
                Opacity = 1.0;
            }

            if (_profile.OverlayVisible)
            {
                AssertTopMost();
            }

            if (isFromCache && _profile.ShowCacheIndicator)
            {
                CacheIndicator.Text = "⚡ 0 ms (Önbellek)";
                CacheIndicator.Visibility = Visibility.Visible;
            }
            else
            {
                CacheIndicator.Visibility = Visibility.Collapsed;
            }

            if (autoHideMs.HasValue && autoHideMs.Value > 0)
            {
                if (_autoHideTimer == null)
                {
                    _autoHideTimer = new DispatcherTimer();
                    _autoHideTimer.Tick += (_, _) =>
                    {
                        _autoHideTimer.Stop();
                        FadeOut();
                    };
                }
                _autoHideTimer.Interval = TimeSpan.FromMilliseconds(autoHideMs.Value);
                _autoHideTimer.Start();
            }
        });
    }

    public void FadeOut()
    {
        Dispatcher.Invoke(() =>
        {
            if (_showingNoticeOnly) return;
            _autoHideTimer?.Stop();
            var anim = new DoubleAnimation(Opacity, 0.0, TimeSpan.FromMilliseconds(260))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
            };
            BeginAnimation(OpacityProperty, anim);
        });
    }

    /// <summary>
    /// Displays a brief non-intrusive toast (e.g. profile switch confirmation) without disturbing
    /// active subtitles or stealing focus from the foreground game window.
    /// </summary>
    public void ShowTemporaryNotice(string message, int durationMs = 1500)
    {
        if (string.IsNullOrWhiteSpace(message)) return;

        Dispatcher.BeginInvoke(() =>
        {
            NoticeToastText.Text = message;
            NoticeToastBorder.Visibility = Visibility.Visible;

            bool noActiveSubtitle = !_hasReceivedSubtitle || Opacity < 0.05;
            if (noActiveSubtitle && _isClickThrough)
            {
                _showingNoticeOnly = true;
                OverlayBorder.Visibility = Visibility.Collapsed;
                BeginAnimation(OpacityProperty, null);
                Opacity = 1.0;

                if (!IsVisible)
                {
                    Show();
                }
                AssertTopMost();
            }
            else
            {
                _showingNoticeOnly = false;
                if (!IsVisible && _profile.OverlayVisible)
                {
                    Show();
                }
                AssertTopMost();
            }

            if (_noticeTimer == null)
            {
                _noticeTimer = new DispatcherTimer();
                _noticeTimer.Tick += (_, _) =>
                {
                    _noticeTimer.Stop();
                    NoticeToastBorder.Visibility = Visibility.Collapsed;
                    if (_showingNoticeOnly)
                    {
                        _showingNoticeOnly = false;
                        OverlayBorder.Visibility = Visibility.Visible;
                        if (!_hasReceivedSubtitle && _isClickThrough)
                        {
                            BeginAnimation(OpacityProperty, null);
                            Opacity = 0.0;
                        }
                    }
                };
            }

            _noticeTimer.Stop();
            _noticeTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(300, durationMs));
            _noticeTimer.Start();
        });
    }
}
