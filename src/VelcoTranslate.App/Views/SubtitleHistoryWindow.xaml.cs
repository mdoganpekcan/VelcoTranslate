using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using VelcoTranslate.Core.Interop;
using VelcoTranslate.Core.Text;

namespace VelcoTranslate.App.Views;

public partial class SubtitleHistoryWindow : Window
{
    private readonly SubtitleHistoryBuffer _buffer;

    public sealed record HistoryRowViewModel(
        string TimeLabel,
        string SourceText,
        string TranslatedText);

    public SubtitleHistoryWindow(SubtitleHistoryBuffer buffer)
    {
        _buffer = buffer ?? throw new ArgumentNullException(nameof(buffer));
        InitializeComponent();

        _buffer.Changed += OnBufferChanged;
        PreviewKeyDown += OnWindowPreviewKeyDown;
        Closed += (_, _) => _buffer.Changed -= OnBufferChanged;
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

    public void RefreshList()
    {
        IReadOnlyList<SubtitleHistoryEntry> entries = _buffer.Search(TxtSearch.Text, newestFirst: true);
        var rows = new List<HistoryRowViewModel>(entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            SubtitleHistoryEntry entry = entries[i];
            rows.Add(new HistoryRowViewModel(
                entry.Timestamp.ToLocalTime().ToString("HH:mm:ss"),
                entry.SourceText,
                entry.TranslatedText));
        }

        HistoryItemsControl.ItemsSource = rows;
        TxtEntryCount.Text = _buffer.Count.ToString();
    }

    private void OnBufferChanged()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (IsVisible)
            {
                RefreshList();
            }
        });
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        RefreshList();
    }

    private void OnClearClicked(object sender, RoutedEventArgs e)
    {
        _buffer.Clear();
        RefreshList();
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e)
    {
        Hide();
    }

    private void OnCopyEntryClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string text } && !string.IsNullOrEmpty(text))
        {
            try
            {
                Clipboard.SetText(text);
            }
            catch
            {
                // Ignore transient clipboard lock
            }
        }
    }

    private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Hide();
            e.Handled = true;
        }
    }
}
