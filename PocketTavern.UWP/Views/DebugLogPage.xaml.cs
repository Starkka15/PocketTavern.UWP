using System;
using System.IO;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;
using PocketTavern.UWP.Controls;
using PocketTavern.UWP.Services;

namespace PocketTavern.UWP.Views
{
    public sealed partial class DebugLogPage : Page
    {
        private bool _suppressToggle;
        private bool _rebuildPending;
        private bool _active;
        private DataTransferManager _shareManager;

        public DebugLogPage() { this.InitializeComponent(); }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _active = true;

            _suppressToggle = true;
            LoggingToggle.IsOn = DebugLogger.IsEnabled;
            _suppressToggle = false;

            DebugLogger.EntryAdded += OnEntryAdded;
            try
            {
                _shareManager = DataTransferManager.GetForCurrentView();
                _shareManager.DataRequested += OnShareDataRequested;
            }
            catch { _shareManager = null; }

            RebuildLog();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            _active = false;
            DebugLogger.EntryAdded -= OnEntryAdded;
            if (_shareManager != null)
            {
                _shareManager.DataRequested -= OnShareDataRequested;
                _shareManager = null;
            }
        }

        // EntryAdded can fire from any thread, and a single generation logs hundreds of lines.
        // Marshal to the UI thread (V25) and coalesce bursts into one rebuild.
        private async void OnEntryAdded(object sender, EventArgs e)
        {
            try
            {
                if (_rebuildPending) return;
                _rebuildPending = true;
                await Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
                {
                    _rebuildPending = false;
                    if (_active) RebuildLog();
                });
            }
            catch
            {
                _rebuildPending = false;
            }
        }

        private void RebuildLog()
        {
            var enabled = DebugLogger.IsEnabled;
            var entries = DebugLogger.GetEntries();
            LogPanel.Children.Clear();
            UpdateStatus(enabled, entries.Count);

            if (!enabled || entries.Count == 0)
            {
                EmptyTitle.Text = enabled ? "No log entries yet" : "Debug logging is off";
                EmptySubtitle.Text = enabled
                    ? "Send a message to see API traffic here"
                    : "Turn it on above to start collecting a log.";
                EmptyState.Visibility = Visibility.Visible;
                LogScroll.Visibility  = Visibility.Collapsed;
                return;
            }

            EmptyState.Visibility = Visibility.Collapsed;
            LogScroll.Visibility  = Visibility.Visible;

            var cardBrush = (SolidColorBrush)Application.Current.Resources["BackgroundCardBrush"];
            var textBrush = (SolidColorBrush)Application.Current.Resources["TextPrimaryBrush"];
            var mono = new FontFamily("Consolas");

            foreach (var entry in entries)
            {
                Color color;
                if (entry.Level == LogLevel.Request)       color = Color.FromArgb(255, 86, 186, 233);
                else if (entry.Level == LogLevel.Response)  color = Color.FromArgb(255, 86, 233, 164);
                else if (entry.Level == LogLevel.Error)     color = Color.FromArgb(255, 207, 102, 121);
                else                                        color = Color.FromArgb(255, 180, 180, 180);

                var border = new Border
                {
                    Padding       = new Thickness(8, 6, 8, 6),
                    CornerRadius  = new CornerRadius(4),
                    Background    = cardBrush,
                    Margin        = new Thickness(0, 0, 0, 2)
                };

                var panel = new SpacedPanel { Spacing = 2 };

                // Timestamp + level
                panel.Children.Add(new TextBlock
                {
                    Text       = $"{entry.Timestamp:HH:mm:ss.fff}  {entry.Level}",
                    FontSize   = 10,
                    FontFamily = mono,
                    Foreground = new SolidColorBrush(color)
                });

                // Message body (selectable, so a single entry can be copied)
                panel.Children.Add(new TextBlock
                {
                    Text         = entry.Message ?? "",
                    FontSize     = 11,
                    FontFamily   = mono,
                    Foreground   = textBrush,
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true
                });

                border.Child = panel;
                LogPanel.Children.Add(border);
            }

            if (AutoScrollToggle.IsOn)
            {
                LogScroll.UpdateLayout();
                LogScroll.ChangeView(null, LogScroll.ScrollableHeight, null, true);
            }
        }

        private void UpdateStatus(bool enabled, int entryCount)
        {
            if (!enabled)
            {
                StatusLabel.Text = "";
                return;
            }

            var text = entryCount == 1 ? "1 entry" : entryCount + " entries";
            try
            {
                var path = DebugLogger.LogFilePath;
                if (path != null && File.Exists(path))
                    text += "  ·  file " + FormatBytes(new FileInfo(path).Length) + " / 2 MB";
            }
            catch { }
            StatusLabel.Text = text;
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F0} KB";
            return $"{bytes / (1024.0 * 1024):F1} MB";
        }

        private void OnBackClick(object sender, RoutedEventArgs e) => App.Navigation.GoBack();

        private void OnLoggingToggled(object sender, RoutedEventArgs e)
        {
            if (_suppressToggle) return;
            try
            {
                DebugLogger.SetEnabled(LoggingToggle.IsOn);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[DebugLogPage] toggle failed: {ex.Message}");
            }
            RebuildLog();
        }

        private void OnRefreshClick(object sender, RoutedEventArgs e) => RebuildLog();

        private void OnClearClick(object sender, RoutedEventArgs e)
        {
            DebugLogger.ClearLog();
            RebuildLog();
        }

        private async void OnCopyClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var text = await Task.Run(() =>
                {
                    try { return DebugLogger.GetLogContents(); }
                    catch { return ""; }
                });
                var dp = new DataPackage();
                dp.SetText(string.IsNullOrEmpty(text) ? "(log is empty)" : text);
                Clipboard.SetContent(dp);
                StatusLabel.Text = "Copied to clipboard";
            }
            catch (Exception ex)
            {
                StatusLabel.Text = "Copy failed: " + ex.Message;
            }
        }

        private void OnShareClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_shareManager == null || !DataTransferManager.IsSupported())
                {
                    StatusLabel.Text = "Sharing is not available on this device";
                    return;
                }
                DataTransferManager.ShowShareUI();
            }
            catch (Exception ex)
            {
                StatusLabel.Text = "Share failed: " + ex.Message;
            }
        }

        private void OnShareDataRequested(DataTransferManager sender, DataRequestedEventArgs args)
        {
            try
            {
                var text = DebugLogger.GetLogContents();
                args.Request.Data.Properties.Title = "PocketTavern debug log";
                args.Request.Data.Properties.Description = "Debug log from PocketTavern";
                args.Request.Data.SetText(string.IsNullOrEmpty(text) ? "(log is empty)" : text);
            }
            catch (Exception ex)
            {
                args.Request.FailWithDisplayText("Could not read the log: " + ex.Message);
            }
        }
    }
}
