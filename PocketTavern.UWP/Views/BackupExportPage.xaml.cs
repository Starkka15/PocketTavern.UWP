using System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using PocketTavern.UWP.ViewModels;

namespace PocketTavern.UWP.Views
{
    public sealed partial class BackupExportPage : Page
    {
        private readonly BackupExportViewModel _vm = new BackupExportViewModel();

        public BackupExportPage() { InitializeComponent(); }

        private async void ExportButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                SetBusy(true, true);
                await _vm.ExportAsync();
            }
            catch (Exception ex)
            {
                _vm.Error = "Export failed: " + ex.Message;
            }
            finally
            {
                SetBusy(false, true);
                ShowResult();
            }
        }

        private async void RestoreButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                SetBusy(true, false);
                await _vm.ImportAsync();
            }
            catch (Exception ex)
            {
                _vm.Error = "Import failed: " + ex.Message;
            }
            finally
            {
                SetBusy(false, false);
                ShowResult();
            }
        }

        private void DismissButton_Click(object sender, RoutedEventArgs e)
        {
            _vm.ClearMessage();
            ShowResult();
        }

        private void SetBusy(bool busy, bool exporting)
        {
            ExportButton.IsEnabled = !busy;
            RestoreButton.IsEnabled = !busy;
            BusyBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            ExportButton.Content = busy && exporting ? "Exporting..." : "Export";
            RestoreButton.Content = busy && !exporting ? "Restoring..." : "Restore from ZIP";
            if (busy)
            {
                MessagePanel.Visibility = Visibility.Collapsed;
                ErrorPanel.Visibility = Visibility.Collapsed;
            }
        }

        private void ShowResult()
        {
            bool hasMessage = !string.IsNullOrEmpty(_vm.Message);
            MessagePanel.Visibility = hasMessage ? Visibility.Visible : Visibility.Collapsed;
            MessageText.Text = _vm.Message ?? "";
            DetailsText.Text = _vm.Details ?? "";
            DetailsText.Visibility = string.IsNullOrEmpty(_vm.Details) ? Visibility.Collapsed : Visibility.Visible;

            bool hasError = !string.IsNullOrEmpty(_vm.Error);
            ErrorPanel.Visibility = hasError ? Visibility.Visible : Visibility.Collapsed;
            ErrorText.Text = _vm.Error ?? "";
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack) Frame.GoBack();
        }
    }
}
