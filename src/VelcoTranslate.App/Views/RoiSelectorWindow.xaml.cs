using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using VelcoTranslate.Core.Models;

namespace VelcoTranslate.App.Views;

public partial class RoiSelectorWindow : Window
{
    private Point _startPoint;
    private bool _isSelecting;

    public event Action<SubtitleRegion>? RegionSelected;

    public RoiSelectorWindow()
    {
        InitializeComponent();
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            _startPoint = e.GetPosition(OverlayCanvas);
            _isSelecting = true;

            Canvas.SetLeft(SelectionBox, _startPoint.X);
            Canvas.SetTop(SelectionBox, _startPoint.Y);
            SelectionBox.Width = 0;
            SelectionBox.Height = 0;
            SelectionBox.Visibility = Visibility.Visible;
            CaptureMouse();
        }
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_isSelecting)
        {
            Point current = e.GetPosition(OverlayCanvas);

            double x = Math.Min(_startPoint.X, current.X);
            double y = Math.Min(_startPoint.Y, current.Y);
            double width = Math.Abs(current.X - _startPoint.X);
            double height = Math.Abs(current.Y - _startPoint.Y);

            Canvas.SetLeft(SelectionBox, x);
            Canvas.SetTop(SelectionBox, y);
            SelectionBox.Width = width;
            SelectionBox.Height = height;
        }
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_isSelecting)
        {
            _isSelecting = false;
            ReleaseMouseCapture();

            Point current = e.GetPosition(OverlayCanvas);
            double w = Math.Abs(current.X - _startPoint.X);
            double h = Math.Abs(current.Y - _startPoint.Y);

            if (w > 20 && h > 10)
            {
                double left = Math.Min(_startPoint.X, current.X);
                double top = Math.Min(_startPoint.Y, current.Y);

                // Convert WPF logical pixels to physical screen pixels using current DPI
                var source = PresentationSource.FromVisual(this);
                double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
                double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

                int physX = (int)Math.Round(left * dpiX);
                int physY = (int)Math.Round(top * dpiY);
                int physW = (int)Math.Round(w * dpiX);
                int physH = (int)Math.Round(h * dpiY);

                var region = new SubtitleRegion(physX, physY, physW, physH, dpiX);
                RegionSelected?.Invoke(region);
            }

            Close();
        }
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            _isSelecting = false;
            ReleaseMouseCapture();
            Close();
        }
    }
}
