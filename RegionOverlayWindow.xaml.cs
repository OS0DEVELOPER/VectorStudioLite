using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace VectorStudioLite
{
    public partial class RegionOverlayWindow : Window
    {
        private bool _isDragging;
        private Point _startDip;

        public Int32Rect SelectedPhysicalRegion { get; private set; }
        public bool HasSelection { get; private set; }

        public RegionOverlayWindow()
        {
            InitializeComponent();
            Left = SystemParameters.VirtualScreenLeft;
            Top = SystemParameters.VirtualScreenTop;
            Width = SystemParameters.VirtualScreenWidth;
            Height = SystemParameters.VirtualScreenHeight;
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                HasSelection = false;
                DialogResult = false;
                Close();
            }
        }

        private void Canvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _isDragging = true;
            _startDip = e.GetPosition(OverlayCanvas);
            OverlayCanvas.CaptureMouse();

            SelectionRect.Visibility = Visibility.Visible;
            HandleTL.Visibility = HandleTR.Visibility = HandleBL.Visibility = HandleBR.Visibility = Visibility.Visible;
            UpdateSelectionVisual(_startDip, _startDip);
        }

        private void Canvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_isDragging) return;
            UpdateSelectionVisual(_startDip, e.GetPosition(OverlayCanvas));
        }

        private void Canvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_isDragging) return;
            _isDragging = false;
            OverlayCanvas.ReleaseMouseCapture();

            var physRect = ConvertDipRectToPhysicalPixels(_startDip, e.GetPosition(OverlayCanvas));
            if (physRect.Width < 64 || physRect.Height < 64)
            {
                MessageBox.Show(
                    "Selected region is too small (minimum 64×64 pixels). Drag a larger area or press ESC to cancel.",
                    "Region Too Small",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                SelectionRect.Visibility = Visibility.Collapsed;
                HandleTL.Visibility = HandleTR.Visibility = HandleBL.Visibility = HandleBR.Visibility = Visibility.Collapsed;
                return;
            }

            SelectedPhysicalRegion = physRect;
            HasSelection = true;
            DialogResult = true;
            Close();
        }

        private void UpdateSelectionVisual(Point p1, Point p2)
        {
            double x = Math.Min(p1.X, p2.X);
            double y = Math.Min(p1.Y, p2.Y);
            double w = Math.Abs(p2.X - p1.X);
            double h = Math.Abs(p2.Y - p1.Y);

            Canvas.SetLeft(SelectionRect, x);
            Canvas.SetTop(SelectionRect, y);
            SelectionRect.Width = w;
            SelectionRect.Height = h;

            Canvas.SetLeft(HandleTL, x - 5); Canvas.SetTop(HandleTL, y - 5);
            Canvas.SetLeft(HandleTR, x + w - 5); Canvas.SetTop(HandleTR, y - 5);
            Canvas.SetLeft(HandleBL, x - 5); Canvas.SetTop(HandleBL, y + h - 5);
            Canvas.SetLeft(HandleBR, x + w - 5); Canvas.SetTop(HandleBR, y + h - 5);

            var phys = ConvertDipRectToPhysicalPixels(p1, p2);
            TxtDimensions.Text = $"X: {phys.X}  Y: {phys.Y}   |   {phys.Width} × {phys.Height} px   (Release to confirm, ESC to cancel)";

            double pillX = Math.Clamp(x, 12, Math.Max(12, OverlayCanvas.ActualWidth - 480));
            double pillY = y > 44 ? y - 38 : y + h + 10;
            Canvas.SetLeft(InfoPill, pillX);
            Canvas.SetTop(InfoPill, pillY);
        }

        private Int32Rect ConvertDipRectToPhysicalPixels(Point p1, Point p2)
        {
            Point tl = OverlayCanvas.PointToScreen(new Point(Math.Min(p1.X, p2.X), Math.Min(p1.Y, p2.Y)));
            Point br = OverlayCanvas.PointToScreen(new Point(Math.Max(p1.X, p2.X), Math.Max(p1.Y, p2.Y)));

            int physX = (int)Math.Round(tl.X);
            int physY = (int)Math.Round(tl.Y);
            int physW = (int)Math.Round(br.X - tl.X);
            int physH = (int)Math.Round(br.Y - tl.Y);

            physW -= physW % 2;
            physH -= physH % 2;

            return new Int32Rect(physX, physY, Math.Max(0, physW), Math.Max(0, physH));
        }
    }
}
