using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using VelcoTranslate.Core.Interop;
using VelcoTranslate.Core.Models;

namespace VelcoTranslate.App.Views;

public partial class SnipResultWindow : Window
{
    private readonly DispatcherTimer _autoHideTimer = new() { Interval = TimeSpan.FromSeconds(8) };

    public SnipResultWindow()
    {
        InitializeComponent();
        _autoHideTimer.Tick += (_, _) =>
        {
            _autoHideTimer.Stop();
            Hide();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                _autoHideTimer.Stop();
                Hide();
                e.Handled = true;
            }
        };
        Deactivated += (_, _) =>
        {
            _autoHideTimer.Stop();
            Hide();
        };
        MouseEnter += (_, _) => _autoHideTimer.Stop();
        MouseLeave += (_, _) =>
        {
            if (IsVisible)
            {
                _autoHideTimer.Stop();
                _autoHideTimer.Start();
            }
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != 0)
        {
            NativeMethods.SetWindowDisplayAffinity(hwnd, NativeMethods.WDA_EXCLUDEFROMCAPTURE);
        }
    }

    public void ShowResult(string sourceText, string translatedText, SubtitleRegion anchorRegion)
    {
        TxtTranslated.Text = translatedText;
        TxtSource.Text = sourceText;
        TxtSource.Visibility = string.IsNullOrWhiteSpace(sourceText) ? Visibility.Collapsed : Visibility.Visible;

        Show();
        UpdateLayout();

        var workArea = SystemParameters.WorkArea;
        double targetLeft = anchorRegion.X;
        double targetTop = anchorRegion.Y + anchorRegion.Height + 10;

        if (targetTop + ActualHeight > workArea.Bottom - 12)
        {
            targetTop = Math.Max(workArea.Top + 12, anchorRegion.Y - ActualHeight - 10);
        }

        targetLeft = Math.Clamp(targetLeft, workArea.Left + 12, Math.Max(workArea.Left + 12, workArea.Right - ActualWidth - 12));
        targetTop = Math.Clamp(targetTop, workArea.Top + 12, Math.Max(workArea.Top + 12, workArea.Bottom - ActualHeight - 12));

        Left = targetLeft;
        Top = targetTop;
        Activate();

        _autoHideTimer.Stop();
        _autoHideTimer.Start();
    }

    private void OnCopyClicked(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(TxtTranslated.Text))
        {
            try { Clipboard.SetText(TxtTranslated.Text); } catch { }
        }
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e)
    {
        _autoHideTimer.Stop();
        Hide();
    }
}
