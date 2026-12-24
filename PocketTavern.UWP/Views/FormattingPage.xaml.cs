using System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using PocketTavern.UWP.Services;
using PocketTavern.UWP.ViewModels;

namespace PocketTavern.UWP.Views
{
    public sealed partial class FormattingPage : Page
    {
        private readonly FormattingViewModel _vm = new FormattingViewModel();

        // True while the code sets combo selections, so SelectionChanged does not reload content.
        private bool _updatingUi;

        public FormattingPage() { this.InitializeComponent(); }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            try
            {
                await _vm.LoadAsync();
                _updatingUi = true;
                InstructCombo.ItemsSource   = _vm.InstructPresets;
                ContextCombo.ItemsSource    = _vm.ContextPresets;
                SyspromptCombo.ItemsSource  = _vm.SyspromptPresets;
                if (!string.IsNullOrEmpty(_vm.SelectedInstruct))  InstructCombo.SelectedItem  = _vm.SelectedInstruct;
                if (!string.IsNullOrEmpty(_vm.SelectedContext))   ContextCombo.SelectedItem   = _vm.SelectedContext;
                if (!string.IsNullOrEmpty(_vm.SelectedSysprompt)) SyspromptCombo.SelectedItem = _vm.SelectedSysprompt;
                InstructEmptyText.Visibility = _vm.InstructPresets.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                ContextEmptyText.Visibility  = _vm.ContextPresets.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                RefreshSyspromptUi();
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("FormattingPage", "Failed to load formatting settings", ex);
                ShowStatus("Could not load presets: " + ex.Message);
            }
            finally
            {
                _updatingUi = false;
            }
        }

        /// <summary>Push the view model's system prompt state into the controls.</summary>
        private void RefreshSyspromptUi()
        {
            SyspromptContentBox.Text = _vm.SyspromptContent ?? "";
            var hasSelection = !string.IsNullOrEmpty(_vm.SelectedSysprompt);
            SyspromptSaveButton.IsEnabled = hasSelection;
            SyspromptDeleteButton.IsEnabled = hasSelection && _vm.SyspromptIsUserPreset;
            BundledHintText.Visibility = hasSelection && !_vm.SyspromptIsUserPreset
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ShowStatus(string text)
        {
            SyspromptStatusText.Text = text ?? "";
            SyspromptStatusText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        private async void OnSyspromptSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingUi) return;
            try
            {
                ShowStatus(null);
                await _vm.SelectSyspromptAsync(SyspromptCombo.SelectedItem as string ?? "");
                RefreshSyspromptUi();
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("FormattingPage", "Failed to load system prompt", ex);
                ShowStatus("Could not load the preset: " + ex.Message);
            }
        }

        private async void OnSyspromptSaveClick(object sender, RoutedEventArgs e)
        {
            try
            {
                _vm.SyspromptContent = SyspromptContentBox.Text;
                var error = await _vm.SaveSyspromptPresetAsync();
                RefreshSyspromptUi();
                ShowStatus(error ?? "Preset saved.");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("FormattingPage", "Failed to save system prompt", ex);
                ShowStatus("Could not save the preset: " + ex.Message);
            }
        }

        private async void OnSyspromptNewClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var nameBox = new TextBox { PlaceholderText = "Preset name", MaxLength = 80 };
                var dialog = new ContentDialog
                {
                    Title = "New System Prompt",
                    Content = nameBox,
                    PrimaryButtonText = "Create",
                    SecondaryButtonText = "Cancel"
                };
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

                // Keep unsaved editor text if creating fails
                _vm.SyspromptContent = SyspromptContentBox.Text;

                // The view model rebuilds the preset list; keep SelectionChanged quiet meanwhile.
                string error;
                _updatingUi = true;
                try
                {
                    error = await _vm.CreateSyspromptPresetAsync(nameBox.Text);
                    if (!string.IsNullOrEmpty(_vm.SelectedSysprompt))
                        SyspromptCombo.SelectedItem = _vm.SelectedSysprompt;
                }
                finally { _updatingUi = false; }
                RefreshSyspromptUi();
                ShowStatus(error);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("FormattingPage", "Failed to create system prompt", ex);
                ShowStatus("Could not create the preset: " + ex.Message);
            }
        }

        private async void OnSyspromptDeleteClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!_vm.SyspromptIsUserPreset || string.IsNullOrEmpty(_vm.SelectedSysprompt)) return;
                var confirm = new ContentDialog
                {
                    Title = "Delete preset?",
                    Content = $"Delete \"{_vm.SelectedSysprompt}\"? A bundled preset goes back to its original text.",
                    PrimaryButtonText = "Delete",
                    SecondaryButtonText = "Cancel"
                };
                if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;

                string error;
                _updatingUi = true;
                try
                {
                    error = await _vm.DeleteSyspromptPresetAsync();
                    if (!string.IsNullOrEmpty(_vm.SelectedSysprompt))
                        SyspromptCombo.SelectedItem = _vm.SelectedSysprompt;
                    else
                        SyspromptCombo.SelectedIndex = -1;
                }
                finally { _updatingUi = false; }
                RefreshSyspromptUi();
                ShowStatus(error);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("FormattingPage", "Failed to delete system prompt", ex);
                ShowStatus("Could not delete the preset: " + ex.Message);
            }
        }

        private void OnBackClick(object sender, RoutedEventArgs e) => App.Navigation.GoBack();

        private void OnSaveClick(object sender, RoutedEventArgs e)
        {
            _vm.SelectedInstruct   = InstructCombo.SelectedItem as string ?? "";
            _vm.SelectedContext    = ContextCombo.SelectedItem as string ?? "";
            _vm.SelectedSysprompt  = SyspromptCombo.SelectedItem as string ?? "";
            _vm.Save();
        }
    }
}
