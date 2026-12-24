using System;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;

namespace PocketTavern.UWP.Controls
{
    /// <summary>
    /// Full-screen pinch-to-zoom / pan image viewer (Android: ImageViewerDialog).
    /// Zoom range 1x–6x, double-tap toggles between 1x and 3x, close button top-right,
    /// hardware/system back closes it. Call from the UI thread.
    /// </summary>
    public static class ImageViewer
    {
        private const float MinScale = 1f;
        private const float MaxScale = 6f;
        private const float DoubleTapScale = 3f;

        private static Popup _popup;
        private static Grid _root;
        private static Grid _imageHost;
        private static ScrollViewer _scroll;

        public static bool IsOpen => _popup != null && _popup.IsOpen;

        /// <summary>Show an image file from disk (full path).</summary>
        public static void ShowFile(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath)) return;
            try
            {
                if (!System.IO.File.Exists(fullPath)) return;
                Show(new BitmapImage(new Uri("file:///" + fullPath.Replace('\\', '/'))));
            }
            catch { }
        }

        public static void Show(Uri uri)
        {
            if (uri == null) return;
            try { Show(new BitmapImage(uri)); } catch { }
        }

        public static void Show(ImageSource source)
        {
            if (source == null) return;
            Close();

            try
            {
                var bounds = Window.Current.Bounds;

                var image = new Image
                {
                    Source = source,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };

                _imageHost = new Grid { Width = bounds.Width, Height = bounds.Height };
                _imageHost.Children.Add(image);

                _scroll = new ScrollViewer
                {
                    ZoomMode = ZoomMode.Enabled,
                    MinZoomFactor = MinScale,
                    MaxZoomFactor = MaxScale,
                    HorizontalScrollMode = ScrollMode.Enabled,
                    VerticalScrollMode = ScrollMode.Enabled,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                    Content = _imageHost
                };
                _scroll.DoubleTapped += OnDoubleTapped;

                var closeButton = new Button
                {
                    Width = 40,
                    Height = 40,
                    Padding = new Thickness(0),
                    Margin = new Thickness(12),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Background = new SolidColorBrush(Color.FromArgb(128, 0, 0, 0)),
                    BorderThickness = new Thickness(0),
                    Content = new TextBlock
                    {
                        Text = "\uE711",
                        FontFamily = new FontFamily("Segoe MDL2 Assets"),
                        FontSize = 16,
                        Foreground = new SolidColorBrush(Colors.White)
                    }
                };
                ToolTipService.SetToolTip(closeButton, "Close");
                closeButton.Click += (s, e) => Close();

                _root = new Grid
                {
                    Width = bounds.Width,
                    Height = bounds.Height,
                    Background = new SolidColorBrush(Colors.Black)
                };
                _root.Children.Add(_scroll);
                _root.Children.Add(closeButton);

                _popup = new Popup { Child = _root, IsLightDismissEnabled = false };
                _popup.IsOpen = true;

                Window.Current.SizeChanged += OnWindowSizeChanged;
                SystemNavigationManager.GetForCurrentView().BackRequested += OnBackRequested;
            }
            catch
            {
                Close();
            }
        }

        public static void Close()
        {
            try
            {
                Window.Current.SizeChanged -= OnWindowSizeChanged;
                SystemNavigationManager.GetForCurrentView().BackRequested -= OnBackRequested;
            }
            catch { }

            if (_scroll != null) _scroll.DoubleTapped -= OnDoubleTapped;
            if (_popup != null)
            {
                try { _popup.IsOpen = false; } catch { }
                _popup.Child = null;
            }
            _popup = null;
            _root = null;
            _imageHost = null;
            _scroll = null;
        }

        private static void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            if (_scroll == null) return;
            e.Handled = true;
            if (_scroll.ZoomFactor > MinScale + 0.01f)
            {
                _scroll.ChangeView(0, 0, MinScale);
            }
            else
            {
                // Zoom in around the tapped point
                Point p = e.GetPosition(_imageHost);
                double targetX = p.X * DoubleTapScale - _scroll.ViewportWidth / 2;
                double targetY = p.Y * DoubleTapScale - _scroll.ViewportHeight / 2;
                _scroll.ChangeView(Math.Max(0, targetX), Math.Max(0, targetY), DoubleTapScale);
            }
        }

        private static void OnWindowSizeChanged(object sender, WindowSizeChangedEventArgs e)
        {
            if (_root == null || _imageHost == null) return;
            _root.Width = e.Size.Width;
            _root.Height = e.Size.Height;
            _imageHost.Width = e.Size.Width;
            _imageHost.Height = e.Size.Height;
            if (_scroll != null) _scroll.ChangeView(0, 0, MinScale, true);
        }

        private static void OnBackRequested(object sender, BackRequestedEventArgs e)
        {
            if (!IsOpen) return;
            e.Handled = true;
            Close();
        }
    }
}
