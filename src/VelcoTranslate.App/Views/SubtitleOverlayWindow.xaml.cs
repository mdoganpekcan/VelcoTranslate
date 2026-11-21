using System.Windows;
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
    private double _baseFontSize = 23.0;
    private bool _maskModeEnabled;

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
                // Remove transparent flag so user can drag window
                nint exStyle = NativeMethods.GetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE);
                exStyle &= ~((nint)NativeMethods.WS_EX_TRANSPARENT);
                NativeMethods.SetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE, exStyle);
                OverlayBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(200, 0, 229, 255));
                OverlayBorder.Cursor = System.Windows.Input.Cursors.SizeAll;
            }
            else
            {
                NativeMethods.MakeWindowClickThrough(_hwnd);
                OverlayBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(50, 0, 229, 255));
                OverlayBorder.Cursor = null;
            }

            NativeMethods.ExcludeFromCapture(_hwnd);
        }
    }

    public void ApplyProfile(GameProfile profile, SubtitleRegion? effectiveRegionOverride = null)
    {
        Dispatcher.Invoke(() =>
        {
            _baseFontSize = profile.FontSize;
            _maskModeEnabled = profile.MaskModeEnabled;

            var dpi = VisualTreeHelper.GetDpi(this);
            double dpiX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            double dpiY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

            // Font & Typography
            var fontFamily = new FontFamily(profile.FontFamilyName ?? "Segoe UI");
            SubtitleText.FontFamily = fontFamily;
            SubtitleOutline.FontFamily = fontFamily;

            double targetFontSize = SubtitleFontScaler.CalculateAdaptiveFontSize(
                _baseFontSize,
                SubtitleText.Text?.Length ?? 0,
                _maskModeEnabled
            );
            SubtitleText.FontSize = targetFontSize;
            SubtitleOutline.FontSize = targetFontSize;

            var weight = profile.FontWeightName == "Bold" ? FontWeights.Bold : FontWeights.SemiBold;
            SubtitleText.FontWeight = weight;
            SubtitleOutline.FontWeight = weight;

            // Colors
            try
            {
                SubtitleText.Foreground = (Brush)new BrushConverter().ConvertFromString(profile.TextColor)!;
                SubtitleOutline.Foreground = (Brush)new BrushConverter().ConvertFromString(profile.TextStrokeColor)!;
                TextStrokeGlow.Color = ((SolidColorBrush)SubtitleOutline.Foreground).Color;
            }
            catch
            {
                SubtitleText.Foreground = Brushes.White;
                SubtitleOutline.Foreground = Brushes.Black;
            }

            // Stroke & Shadow
            TextStrokeGlow.BlurRadius = profile.TextStrokeThickness * 3.0;
            SubtitleOutline.Visibility = profile.TextStrokeThickness > 0 ? Visibility.Visible : Visibility.Collapsed;

            // Position, Dimensions, Background & True Opaque Masking
            if (_maskModeEnabled)
            {
                var roi = effectiveRegionOverride ?? profile.Region;
                Left = roi.X / dpiX;
                Top = roi.Y / dpiY;
                Width = Math.Max(roi.Width / dpiX, 40.0);
                Height = Math.Max(roi.Height / dpiY, 32.0);

                OverlayBorder.HorizontalAlignment = HorizontalAlignment.Stretch;
                OverlayBorder.VerticalAlignment = VerticalAlignment.Stretch;
                OverlayBorder.Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x04, 0x06, 0x08));
                OverlayBorder.Opacity = 1.0;
                OverlayBorder.CornerRadius = new CornerRadius(profile.OverlayCornerRadius);
            }
            else
            {
                Left = profile.OverlayX > 0 ? profile.OverlayX : profile.Region.X / dpiX;
                Top = profile.OverlayY > 0 ? profile.OverlayY : profile.Region.Y / dpiY;
                Width = profile.OverlayWidth > 0 ? profile.OverlayWidth : Math.Max(profile.Region.Width / dpiX, 40.0);
                Height = Math.Max(profile.OverlayHeight > 0 ? profile.OverlayHeight : profile.Region.Height / dpiY, 80.0);

                OverlayBorder.HorizontalAlignment = HorizontalAlignment.Center;
                OverlayBorder.VerticalAlignment = VerticalAlignment.Center;

                try
                {
                    OverlayBorder.Background = (Brush)new BrushConverter().ConvertFromString(profile.BackgroundColor)!;
                }
                catch
                {
                    OverlayBorder.Background = new SolidColorBrush(Color.FromArgb(204, 11, 14, 20));
                }
                OverlayBorder.Opacity = profile.OverlayOpacity;
                OverlayBorder.CornerRadius = new CornerRadius(profile.OverlayCornerRadius);
            }
        });
    }

    public void UpdateMaskPosition(SubtitleRegion effectiveRegion)
    {
        Dispatcher.Invoke(() =>
        {
            if (!_maskModeEnabled || !effectiveRegion.IsValid) return;

            var dpi = VisualTreeHelper.GetDpi(this);
            double dpiX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            double dpiY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

            Left = effectiveRegion.X / dpiX;
            Top = effectiveRegion.Y / dpiY;
            Width = Math.Max(effectiveRegion.Width / dpiX, 40.0);
            Height = Math.Max(effectiveRegion.Height / dpiY, 32.0);
        });
    }

    public void UpdateText(string text, bool isFromCache)
    {
        Dispatcher.Invoke(() =>
        {
            double targetFontSize = SubtitleFontScaler.CalculateAdaptiveFontSize(
                _baseFontSize,
                text?.Length ?? 0,
                _maskModeEnabled
            );
            SubtitleText.FontSize = targetFontSize;
            SubtitleOutline.FontSize = targetFontSize;

            SubtitleText.Text = text;
            SubtitleOutline.Text = text;

            // Fade in if was faded out
            if (Opacity < 1.0)
            {
                BeginAnimation(OpacityProperty, null);
                Opacity = 1.0;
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
