using System;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Media;

namespace PocketTavern.UWP.Controls
{
    /// <summary>
    /// A small transient message near the bottom of the window (the UWP stand-in for an Android
    /// Toast). Used for PT.showToast() from extensions. Call on the UI thread.
    /// </summary>
    public static class ToastOverlay
    {
        /// <summary>Tag on the toast's Popup, so the global Back handler does not treat it as an overlay to close.</summary>
        public const string PopupTag = "PtToast";

        private static Popup _popup;
        private static Border _border;
        private static TextBlock _text;
        private static DispatcherTimer _timer;

        /// <summary>
        /// Show <paramref name="message"/> for a few seconds. <paramref name="type"/> is the
        /// extension's toast type: "error", "warning", "success", anything else = plain info.
        /// A new toast replaces the one on screen.
        /// </summary>
        public static void Show(string message, string type = null)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            try
            {
                EnsureCreated();

                _text.Text = message.Length > 300 ? message.Substring(0, 300) + "…" : message;
                _border.BorderBrush = new SolidColorBrush(AccentFor(type));

                var bounds = Window.Current.Bounds;
                var width = Math.Max(160, Math.Min(bounds.Width - 32, 420));
                _border.Width = width;
                _border.MaxHeight = Math.Max(60, bounds.Height * 0.4);
                _popup.HorizontalOffset = Math.Max(0, (bounds.Width - width) / 2);

                // Above the input bar; measured so longer text grows upward
                _border.Measure(new Windows.Foundation.Size(width, _border.MaxHeight));
                var height = _border.DesiredSize.Height;
                _popup.VerticalOffset = Math.Max(8, bounds.Height - height - 96);

                _popup.IsOpen = true;

                // Long messages stay a little longer (Android: LENGTH_SHORT vs LENGTH_LONG)
                _timer.Stop();
                _timer.Interval = TimeSpan.FromMilliseconds(message.Length > 60 ? 3500 : 2000);
                _timer.Start();
            }
            catch
            {
                Hide();
            }
        }

        public static void Hide()
        {
            try { _timer?.Stop(); } catch { }
            try { if (_popup != null) _popup.IsOpen = false; } catch { }
        }

        private static void EnsureCreated()
        {
            if (_popup != null) return;

            _text = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
                Foreground = ResourceBrush("TextPrimaryBrush", Colors.White),
                TextAlignment = TextAlignment.Center
            };
            _border = new Border
            {
                Background = ResourceBrush("BackgroundCardBrush", Color.FromArgb(255, 0x1A, 0x1A, 0x25)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 10, 14, 10),
                Child = _text
            };
            _border.Tapped += (s, e) => Hide();

            _popup = new Popup
            {
                Child = _border,
                IsLightDismissEnabled = false,
                Tag = PopupTag
            };

            _timer = new DispatcherTimer();
            _timer.Tick += (s, e) => Hide();
        }

        private static Brush ResourceBrush(string key, Color fallback)
        {
            try
            {
                var res = Application.Current.Resources;
                if (res.ContainsKey(key) && res[key] is Brush brush) return brush;
            }
            catch { }
            return new SolidColorBrush(fallback);
        }

        private static Color AccentFor(string type)
        {
            switch ((type ?? "").Trim().ToLowerInvariant())
            {
                case "error":   return Color.FromArgb(255, 0xE7, 0x4C, 0x3C);
                case "warning": return Color.FromArgb(255, 0xF3, 0x9C, 0x12);
                case "success": return Color.FromArgb(255, 0x2E, 0xCC, 0x71);
                default:
                    try
                    {
                        if (Application.Current.Resources["AccentPrimaryBrush"] is SolidColorBrush accent)
                            return accent.Color;
                    }
                    catch { }
                    return Color.FromArgb(255, 0xFF, 0x6B, 0x00);
            }
        }
    }
}
