using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Threading.Tasks;
using PocketTavern.UWP.ViewModels;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;

namespace PocketTavern.UWP.Views
{
    public sealed partial class StImportPage : Page
    {
        private readonly StImportViewModel _vm = new StImportViewModel();
        private bool _serverTab = false;

        public StImportPage()
        {
            InitializeComponent();
            FolderHintText.Text =
                "Expected folder structure:\n  data/\n  \u251C\u2500\u2500 characters/*.png\n  \u251C\u2500\u2500 worlds/*.json\n  \u2514\u2500\u2500 chats/{character}/*.jsonl";
            _vm.Log.CollectionChanged += OnLogChanged;
            _vm.PropertyChanged += OnVmPropertyChanged;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            try
            {
                _vm.ResetState();
                _vm.CheckForCheckpoint();
                UpdateUi();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("StImportPage: " + ex.Message);
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            // Leaving the page stops the import after the item in flight
            _vm.Cancel();
        }

        // ── Tabs ─────────────────────────────────────────────────────────────

        private void FolderTabButton_Click(object sender, RoutedEventArgs e) => SelectTab(false);

        private void ServerTabButton_Click(object sender, RoutedEventArgs e) => SelectTab(true);

        private void SelectTab(bool server)
        {
            _serverTab = server;
            var accent = (Brush)Application.Current.Resources["AccentPrimaryBrush"];
            var secondary = (Brush)Application.Current.Resources["TextSecondaryBrush"];
            FolderTabText.Foreground = server ? secondary : accent;
            ServerTabText.Foreground = server ? accent : secondary;
            FolderTabLine.Opacity = server ? 0 : 1;
            ServerTabLine.Opacity = server ? 1 : 0;
            FolderTabPanel.Visibility = server ? Visibility.Collapsed : Visibility.Visible;
            ServerTabPanel.Visibility = server ? Visibility.Visible : Visibility.Collapsed;
        }

        // ── Actions ──────────────────────────────────────────────────────────

        private async void FolderImportButton_Click(object sender, RoutedEventArgs e)
        {
            await RunAsync(() => _vm.ImportFromFolderAsync());
        }

        private async void ServerImportButton_Click(object sender, RoutedEventArgs e)
        {
            await RunAsync(() => _vm.ImportFromServerAsync());
        }

        private async void ResumeImportButton_Click(object sender, RoutedEventArgs e)
        {
            await RunAsync(() => _vm.ResumeImportAsync());
        }

        private async Task RunAsync(Func<Task> import)
        {
            try
            {
                await import();
            }
            catch (Exception ex)
            {
                // The view model reports its own failures; this is the last line of defense
                _vm.IsImporting = false;
                AppendLogLine(new StImportLogLine { Text = "ERROR: " + ex.Message });
                LogPanel.Visibility = Visibility.Visible;
            }
            UpdateUi();
        }

        private void DiscardCheckpointButton_Click(object sender, RoutedEventArgs e)
        {
            try { _vm.ClearCheckpoint(); } catch { }
            UpdateUi();
        }

        private void ResetButton_Click(object sender, RoutedEventArgs e)
        {
            _vm.ResetState();
            UpdateUi();
        }

        private void ServerUrlBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            _vm.ServerUrl = ServerUrlBox.Text;
            UpdateUi();
        }

        private void UsernameBox_TextChanged(object sender, TextChangedEventArgs e)
            => _vm.Username = UsernameBox.Text;

        private void PasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
            => _vm.Password = PasswordBox.Password;

        private void ShowPasswordCheck_Click(object sender, RoutedEventArgs e)
        {
            PasswordBox.PasswordRevealMode = ShowPasswordCheck.IsChecked == true
                ? PasswordRevealMode.Visible
                : PasswordRevealMode.Hidden;
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack) Frame.GoBack();
        }

        // ── State → UI ───────────────────────────────────────────────────────

        private void OnVmPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(StImportViewModel.IsImporting):
                case nameof(StImportViewModel.IsComplete):
                case nameof(StImportViewModel.HasResumeCheckpoint):
                case nameof(StImportViewModel.CurrentProgress):
                case nameof(StImportViewModel.TotalProgress):
                case nameof(StImportViewModel.CurrentItem):
                case nameof(StImportViewModel.CharactersImported):
                case nameof(StImportViewModel.LorebooksImported):
                case nameof(StImportViewModel.ChatsImported):
                case nameof(StImportViewModel.Errors):
                    UpdateUi();
                    break;
                case nameof(StImportViewModel.ServerUrl):
                    if (ServerUrlBox.Text != (_vm.ServerUrl ?? "")) ServerUrlBox.Text = _vm.ServerUrl ?? "";
                    break;
                case nameof(StImportViewModel.Username):
                    if (UsernameBox.Text != (_vm.Username ?? "")) UsernameBox.Text = _vm.Username ?? "";
                    break;
            }
        }

        private void UpdateUi()
        {
            bool importing = _vm.IsImporting;
            bool complete = _vm.IsComplete;
            bool idle = !importing && !complete;

            // Start buttons are only there while nothing is running or finished
            FolderImportButton.Visibility = idle ? Visibility.Visible : Visibility.Collapsed;
            ServerImportButton.Visibility = idle ? Visibility.Visible : Visibility.Collapsed;
            ServerImportButton.IsEnabled = !string.IsNullOrWhiteSpace(_vm.ServerUrl);

            ServerUrlBox.IsEnabled = !importing;
            UsernameBox.IsEnabled = !importing;
            PasswordBox.IsEnabled = !importing;

            ResumeBanner.Visibility = _vm.HasResumeCheckpoint && !importing
                ? Visibility.Visible : Visibility.Collapsed;

            ProgressPanel.Visibility = importing ? Visibility.Visible : Visibility.Collapsed;
            if (importing)
            {
                if (_vm.TotalProgress > 0)
                {
                    var item = _vm.CurrentItem ?? "";
                    if (item.Length > 40) item = item.Substring(0, 40);
                    CurrentItemText.Text = item;
                    ProgressCountText.Text = _vm.CurrentProgress + "/" + _vm.TotalProgress;
                    ProgressLabels.Visibility = Visibility.Visible;
                    ImportProgress.IsIndeterminate = false;
                    ImportProgress.Maximum = _vm.TotalProgress;
                    ImportProgress.Value = Math.Min(_vm.CurrentProgress, _vm.TotalProgress);
                }
                else
                {
                    ProgressLabels.Visibility = Visibility.Collapsed;
                    ImportProgress.IsIndeterminate = true;
                }
            }

            ResultsPanel.Visibility = complete ? Visibility.Visible : Visibility.Collapsed;
            if (complete)
            {
                CharsCountText.Text = _vm.CharactersImported.ToString();
                LorebooksCountText.Text = _vm.LorebooksImported.ToString();
                ChatsCountText.Text = _vm.ChatsImported.ToString();
                ErrorsCountText.Text = _vm.Errors.ToString();
                ErrorsStat.Visibility = _vm.Errors > 0 ? Visibility.Visible : Visibility.Collapsed;
            }

            LogPanel.Visibility = _vm.Log.Count > 0 || LogLines.Children.Count > 0
                ? Visibility.Visible : Visibility.Collapsed;
        }

        // ── Log ──────────────────────────────────────────────────────────────

        private void OnLogChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            try
            {
                if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems != null)
                {
                    foreach (var item in e.NewItems)
                    {
                        var line = item as StImportLogLine;
                        if (line != null) AppendLogLine(line);
                    }
                }
                else
                {
                    LogLines.Children.Clear();
                    foreach (var line in _vm.Log) AppendLogLine(line);
                }
                LogPanel.Visibility = LogLines.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("StImportPage log: " + ex.Message);
            }
        }

        private void AppendLogLine(StImportLogLine line)
        {
            var accent = Application.Current.Resources["AccentPrimaryBrush"] as SolidColorBrush;
            Brush brush;
            if (line.IsError)
                brush = new SolidColorBrush(Color.FromArgb(0xFF, 0xCF, 0x66, 0x79));
            else if (line.IsDone && accent != null)
                brush = accent;
            else if (line.IsImported && accent != null)
                brush = new SolidColorBrush(accent.Color) { Opacity = 0.85 };
            else
                brush = (Brush)Application.Current.Resources["TextSecondaryBrush"];

            LogLines.Children.Add(new TextBlock
            {
                Text = line.Text ?? "",
                TextWrapping = TextWrapping.Wrap,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11,
                Foreground = brush,
                Margin = new Thickness(0, 1, 0, 1)
            });

            // Auto-scroll to bottom as new lines arrive
            LogScroll.UpdateLayout();
            LogScroll.ChangeView(null, LogScroll.ScrollableHeight, null, true);
        }
    }
}
