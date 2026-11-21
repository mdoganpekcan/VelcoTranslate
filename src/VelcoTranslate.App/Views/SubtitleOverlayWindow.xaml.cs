using System.Windows;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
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

    public SubtitleOverlayWindow()
    {
        InitializeComponent();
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

        // Always exclude from capture so OCR doesn't read the Turkish overlay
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

    private (double DpiX, double DpiY) GetDpiScales()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        return (dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0, dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0);
    }

    private void ApplyBorderFrameStyle()
    {
        if (!_isClickThrough) return; // Interactive mode keeps highlight border

        if (_profile.ShowBorderFrame)
        {
            OverlayBorder.BorderThickness = new Thickness(1.5);
            OverlayBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(112, 56, 117, 232));
        }
        else
        {
            OverlayBorder.BorderThickness = new Thickness(0);
            OverlayBorder.BorderBrush = Brushes.Transparent;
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

            var (dpiX, dpiY) = GetDpiScales();

            // Font & Typography
            var fontFamily = new FontFamily(profile.FontFamilyName ?? "Segoe UI");
            SubtitleText.FontFamily = fontFamily;
            SubtitleOutline.FontFamily = fontFamily;

            bool useAdaptiveMaskSizing = profile.MaskModeEnabled || profile.PlacementMode == SubtitlePlacement.Cover;
            double targetFontSize = SubtitleFontScaler.CalculateAdaptiveFontSize(
                profile.FontSize,
                _lastTranslatedText.Length,
                useAdaptiveMaskSizing
            );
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
            OverlayBorder.CornerRadius = new CornerRadius(profile.OverlayCornerRadius);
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
        double roiLeftDip = _effectiveRoi.X / dpiX;
        double roiTopDip = _effectiveRoi.Y / dpiY;
        double roiWidthDip = Math.Max(_effectiveRoi.Width / dpiX, 40.0);
        double roiHeightDip = Math.Max(_effectiveRoi.Height / dpiY, 32.0);

        double screenLeftDip = _targetScreenBounds.X / dpiX;
        double screenTopDip = _targetScreenBounds.Y / dpiY;
        double screenWidthDip = Math.Max(_targetScreenBounds.Width / dpiX, 320.0);
        double screenHeightDip = Math.Max(_targetScreenBounds.Height / dpiY, 240.0);

        // Background & Opacity
        if (_profile.MaskModeEnabled)
        {
            OverlayBorder.Background = new SolidColorBrush(Color.FromArgb(0xFA, 0x04, 0x06, 0x08));
            OverlayBorder.Opacity = 1.0;
        }
        else
        {
            OverlayBorder.Background = ResolveBrush(_profile.BackgroundColor, new SolidColorBrush(Color.FromArgb(204, 11, 14, 20)));
            OverlayBorder.Opacity = _profile.OverlayOpacity;
        }

        // Manual bar width percentage (0 = Auto)
        double manualBarWidthDip = _profile.BarWidthPercent >= 20
            ? Math.Clamp(screenWidthDip * (_profile.BarWidthPercent / 100.0), 120.0, screenWidthDip)
            : 0.0;

        if (isCoverMask)
        {
            Left = roiLeftDip;
            Top = roiTopDip;
            Width = roiWidthDip;
            Height = roiHeightDip;

            if (_hasReceivedSubtitle)
            {
                ApplyTightMaskLayout(fontSize, dpiX, dpiY, manualBarWidthDip);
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
        OverlayBorder.HorizontalAlignment = HorizontalAlignment.Center;
        OverlayBorder.VerticalAlignment = VerticalAlignment.Center;
        OverlayBorder.Margin = new Thickness(0);
        OverlayBorder.MinWidth = manualBarWidthDip;
        OverlayBorder.MinHeight = 0;
        OverlayBorder.MaxWidth = manualBarWidthDip > 0 ? manualBarWidthDip : double.PositiveInfinity;
        OverlayBorder.MaxHeight = double.PositiveInfinity;
        OverlayBorder.Width = double.NaN;
        OverlayBorder.Height = double.NaN;

        if (_profile.PlacementMode == SubtitlePlacement.Above || _profile.PlacementMode == SubtitlePlacement.Below)
        {
            var tight = SubtitleMaskSizer.ComputeTightMaskBounds(
                _lastOcrBounds,
                _lastOriginalText,
                _lastTranslatedText,
                roiWidthDip,
                roiHeightDip,
                fontSize,
                dpiX,
                dpiY
            );

            double boxW = Math.Max(manualBarWidthDip > 0 ? manualBarWidthDip : roiWidthDip, tight.Width);
            double boxH = Math.Max(tight.Height + 24.0, 64.0);
            double ocrTopScreenDip = roiTopDip + (_lastOcrBounds != null && _lastOcrBounds.IsValid ? _lastOcrBounds.Y / dpiY : 0.0);
            double ocrBottomScreenDip = roiTopDip + (_lastOcrBounds != null && _lastOcrBounds.IsValid ? (_lastOcrBounds.Y + _lastOcrBounds.Height) / dpiY : roiHeightDip);

            Left = Math.Clamp(roiLeftDip + (roiWidthDip - boxW) / 2.0, screenLeftDip, screenLeftDip + Math.Max(0, screenWidthDip - boxW));
            Width = boxW;
            Height = boxH;
            Top = _profile.PlacementMode == SubtitlePlacement.Above
                ? Math.Max(screenTopDip, ocrTopScreenDip - boxH - 6.0)
                : Math.Min(screenTopDip + Math.Max(0, screenHeightDip - boxH), ocrBottomScreenDip + 6.0);
        }
        else if (_profile.PlacementMode == SubtitlePlacement.Fixed)
        {
            double boxW = manualBarWidthDip > 0
                ? manualBarWidthDip
                : (_profile.OverlayWidth > 0 ? _profile.OverlayWidth : Math.Min(screenWidthDip * 0.8, 1200.0));
            double boxH = Math.Max(_profile.OverlayHeight > 0 ? _profile.OverlayHeight : 140.0, 80.0);
            double bottomMarginDip = screenHeightDip * (Math.Clamp(_profile.FixedBottomOffsetPercent, 0.0, 80.0) / 100.0);

            Width = boxW;
            Height = boxH;
            Left = screenLeftDip + Math.Max(0, (screenWidthDip - boxW) / 2.0);
            Top = Math.Clamp(screenTopDip + screenHeightDip - bottomMarginDip - boxH, screenTopDip, screenTopDip + Math.Max(0, screenHeightDip - boxH));
        }
        else
        {
            // Cover placement with MaskMode disabled -> standard overlay position/size
            Left = _profile.OverlayX > 0 ? _profile.OverlayX : roiLeftDip;
            Top = _profile.OverlayY > 0 ? _profile.OverlayY : roiTopDip;
            Width = manualBarWidthDip > 0
                ? manualBarWidthDip
                : (_profile.OverlayWidth > 0 ? _profile.OverlayWidth : roiWidthDip);
            Height = Math.Max(_profile.OverlayHeight > 0 ? _profile.OverlayHeight : roiHeightDip, 80.0);
        }

        if (!_hasReceivedSubtitle && Opacity < 1.0 && _profile.OverlayVisible)
        {
            BeginAnimation(OpacityProperty, null);
            Opacity = 1.0;
        }
    }

    private void ApplyTightMaskLayout(double fontSize, double dpiX, double dpiY, double manualBarWidthDip)
    {
        double roiWidthDip = Math.Max(40.0, Width);
        double roiHeightDip = Math.Max(32.0, Height);

        var maskBounds = SubtitleMaskSizer.ComputeTightMaskBounds(
            _lastOcrBounds,
            _lastOriginalText,
            _lastTranslatedText,
            roiWidthDip,
            roiHeightDip,
            fontSize,
            dpiX,
            dpiY
        );

        double targetMinW = manualBarWidthDip > 0
            ? Math.Min(roiWidthDip, Math.Max(maskBounds.Width, manualBarWidthDip))
            : maskBounds.Width;

        double clampedX = Math.Clamp(maskBounds.X - ((targetMinW - maskBounds.Width) / 2.0), 0.0, Math.Max(0.0, roiWidthDip - targetMinW));

        OverlayBorder.HorizontalAlignment = HorizontalAlignment.Left;
        OverlayBorder.VerticalAlignment = VerticalAlignment.Top;
        OverlayBorder.Margin = new Thickness(clampedX, maskBounds.Y, 0, 0);
        OverlayBorder.MinWidth = targetMinW;
        OverlayBorder.MinHeight = maskBounds.Height;
        OverlayBorder.MaxWidth = roiWidthDip;
        OverlayBorder.MaxHeight = roiHeightDip;
        OverlayBorder.Width = double.NaN;
        OverlayBorder.Height = double.NaN;
        OverlayBorder.Background = new SolidColorBrush(Color.FromArgb(0xFA, 0x04, 0x06, 0x08));
        OverlayBorder.Opacity = 1.0;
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

    public void UpdateText(string text, bool isFromCache, string? originalText = null, OcrBounds? ocrBounds = null)
    {
        Dispatcher.Invoke(() =>
        {
            if (!_profile.OverlayVisible) return;

            _hasReceivedSubtitle = true;
            _lastTranslatedText = text ?? string.Empty;
            _lastOriginalText = originalText ?? _lastTranslatedText;
            _lastOcrBounds = ocrBounds;

            bool useAdaptiveMaskSizing = _profile.MaskModeEnabled || _profile.PlacementMode == SubtitlePlacement.Cover;
            double targetFontSize = SubtitleFontScaler.CalculateAdaptiveFontSize(
                _profile.FontSize,
                _lastTranslatedText.Length,
                useAdaptiveMaskSizing
            );
            SubtitleText.FontSize = targetFontSize;
            SubtitleOutline.FontSize = targetFontSize;

            var textBrush = ResolveBrush(_profile.TextColor, Brushes.White);
            RenderFormattedText(_lastTranslatedText, textBrush);

            var (dpiX, dpiY) = GetDpiScales();
            ApplyPlacementLayout(targetFontSize, dpiX, dpiY);

            // Always cancel any active FadeOut animation clock so new subtitle stays 100% visible
            BeginAnimation(OpacityProperty, null);
            Opacity = 1.0;

            if (_profile.OverlayVisible && !IsVisible)
            {
                Show();
            }

            if (isFromCache)
            {
                CacheIndicator.Text = "⚡ 0 ms (Önbellek)";
                CacheIndicator.Visibility = Visibility.Visible;
            }
            else
            {
                CacheIndicator.Visibility = Visibility.Collapsed;
            }
        });
    }

    public void FadeOut()
    {
        Dispatcher.Invoke(() =>
        {
            var anim = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(400));
            BeginAnimation(OpacityProperty, anim);
        });
    }
}
