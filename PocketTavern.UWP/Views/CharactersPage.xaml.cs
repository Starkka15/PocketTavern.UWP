using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Windows.Storage.Pickers;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Navigation;
using PocketTavern.UWP.Services;
using PocketTavern.UWP.ViewModels;

namespace PocketTavern.UWP.Views
{
    public sealed partial class CharactersPage : Page
    {
        private readonly CharactersViewModel _vm = new CharactersViewModel();
        private bool _dialogOpen;

        public CharactersPage()
        {
            this.InitializeComponent();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            try
            {
                CharactersList.ItemsSource = _vm.Characters;
                await ReloadAsync();
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("CharactersPage", "Load failed", ex);
            }
        }

        private async Task ReloadAsync()
        {
            LoadingRing.IsActive = _vm.Characters.Count == 0;
            EmptyState.Visibility = Visibility.Collapsed;
            await _vm.LoadAsync();
            LoadingRing.IsActive = false;
            UpdateEmptyState();
            await ShowErrorIfAnyAsync();
        }

        private void UpdateEmptyState()
        {
            bool empty = _vm.Characters.Count == 0;
            EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            CharactersList.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        }

        // ── Header ───────────────────────────────────────────────────────────────

        private void OnTabCharactersClick(object sender, RoutedEventArgs e) { }

        private void OnTabGroupsClick(object sender, RoutedEventArgs e)
            => App.Navigation.NavigateToGroups();

        private void OnBackClick(object sender, RoutedEventArgs e)
            => App.Navigation.GoBack();

        private void OnCreateClick(object sender, RoutedEventArgs e)
            => App.Navigation.NavigateToCreateCharacter();

        private async void OnRefreshClick(object sender, RoutedEventArgs e)
        {
            try { await ReloadAsync(); }
            catch (Exception ex) { DebugLogger.LogError("CharactersPage", "Refresh failed", ex); }
        }

        private void OnSearchChanged(object sender, TextChangedEventArgs e)
        {
            _vm.SearchQuery = SearchBox.Text;
            UpdateEmptyState();
        }

        // ── Import ───────────────────────────────────────────────────────────────

        private async void OnImportClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var picker = new FileOpenPicker
                {
                    ViewMode = PickerViewMode.List,
                    SuggestedStartLocation = PickerLocationId.Downloads
                };
                picker.FileTypeFilter.Add("*");

                var file = await picker.PickSingleFileAsync();
                if (file == null) return;

                ShowBusy("Importing...", "Please wait...");
                bool ok;
                try { ok = await _vm.ImportLocalCharacterAsync(file); }
                finally { HideBusy(); }
                UpdateEmptyState();

                if (!ok)
                {
                    await ShowErrorIfAnyAsync();
                    return;
                }
                if (_vm.HasPendingTranslation)
                    await ShowTranslateDialogAsync();
            }
            catch (Exception ex)
            {
                HideBusy();
                await ShowMessageAsync("Error", "Import failed: " + ex.Message);
            }
        }

        // ── Translation ──────────────────────────────────────────────────────────

        private async Task ShowTranslateDialogAsync()
        {
            if (_dialogOpen) return;
            var initial = _vm.PendingTranslateFields;
            ChkDescription.IsChecked        = initial.Contains(TranslateCardService.Field.Description);
            ChkPersonality.IsChecked        = initial.Contains(TranslateCardService.Field.Personality);
            ChkScenario.IsChecked           = initial.Contains(TranslateCardService.Field.Scenario);
            ChkFirstMessage.IsChecked       = initial.Contains(TranslateCardService.Field.FirstMes);
            ChkAlternateGreetings.IsChecked = initial.Contains(TranslateCardService.Field.AlternateGreetings);
            ChkMesExample.IsChecked         = initial.Contains(TranslateCardService.Field.MesExample);
            ChkCreatorNotes.IsChecked       = initial.Contains(TranslateCardService.Field.CreatorNotes);
            SetTranslateBusy(false);
            TranslateErrorText.Visibility = Visibility.Collapsed;
            TranslateDialog.IsPrimaryButtonEnabled = SelectedTranslateFields().Count > 0;

            _translated = false;
            _dialogOpen = true;
            try { await TranslateDialog.ShowAsync(); }
            finally { _dialogOpen = false; }

            _vm.ClearPendingTranslation();
            UpdateEmptyState();
            if (_translated)
                await ShowMessageAsync("Translated", "Card fields translated successfully.");
        }

        private bool _translated;

        private List<TranslateCardService.Field> SelectedTranslateFields()
        {
            var fields = new List<TranslateCardService.Field>();
            if (ChkDescription.IsChecked == true)        fields.Add(TranslateCardService.Field.Description);
            if (ChkPersonality.IsChecked == true)        fields.Add(TranslateCardService.Field.Personality);
            if (ChkScenario.IsChecked == true)           fields.Add(TranslateCardService.Field.Scenario);
            if (ChkFirstMessage.IsChecked == true)       fields.Add(TranslateCardService.Field.FirstMes);
            if (ChkAlternateGreetings.IsChecked == true) fields.Add(TranslateCardService.Field.AlternateGreetings);
            if (ChkMesExample.IsChecked == true)         fields.Add(TranslateCardService.Field.MesExample);
            if (ChkCreatorNotes.IsChecked == true)       fields.Add(TranslateCardService.Field.CreatorNotes);
            return fields;
        }

        private void OnTranslateFieldToggled(object sender, RoutedEventArgs e)
        {
            if (TranslateDialog == null || TranslateProgress == null) return;
            if (TranslateProgress.Visibility == Visibility.Visible) return;
            TranslateDialog.IsPrimaryButtonEnabled = SelectedTranslateFields().Count > 0;
        }

        private void SetTranslateBusy(bool busy)
        {
            TranslateProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            TranslateDialog.IsPrimaryButtonEnabled = !busy;
            TranslateDialog.IsSecondaryButtonEnabled = !busy;
            ChkDescription.IsEnabled = !busy;
            ChkPersonality.IsEnabled = !busy;
            ChkScenario.IsEnabled = !busy;
            ChkFirstMessage.IsEnabled = !busy;
            ChkAlternateGreetings.IsEnabled = !busy;
            ChkMesExample.IsEnabled = !busy;
            ChkCreatorNotes.IsEnabled = !busy;
        }

        // The dialog stays open while the model works; it closes only when everything translated.
        private async void OnTranslatePrimaryClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            var deferral = args.GetDeferral();
            try
            {
                var fields = SelectedTranslateFields();
                TranslateErrorText.Visibility = Visibility.Collapsed;
                SetTranslateBusy(true);
                var error = await _vm.TranslatePendingAsync(fields);
                SetTranslateBusy(false);
                if (error == null)
                {
                    _translated = true;
                }
                else
                {
                    args.Cancel = true;
                    TranslateErrorText.Text = error;
                    TranslateErrorText.Visibility = Visibility.Visible;
                }
            }
            catch (Exception ex)
            {
                args.Cancel = true;
                try
                {
                    SetTranslateBusy(false);
                    TranslateErrorText.Text = string.IsNullOrEmpty(ex.Message) ? "Translation failed" : ex.Message;
                    TranslateErrorText.Visibility = Visibility.Visible;
                }
                catch { }
            }
            finally
            {
                deferral.Complete();
            }
        }

        // ── List ─────────────────────────────────────────────────────────────────

        private void OnCharacterClicked(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is CharacterListItem item)
                App.Navigation.NavigateToChat(item.FileName);
        }

        private void OnCharacterMenuClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement element && element.DataContext is CharacterListItem item)
                ShowCharacterMenu(element, item);
        }

        private void OnCharacterHolding(object sender, HoldingRoutedEventArgs e)
        {
            if (e.HoldingState != Windows.UI.Input.HoldingState.Started) return;
            if (sender is FrameworkElement element && element.DataContext is CharacterListItem item)
            {
                e.Handled = true;
                ShowCharacterMenu(element, item);
            }
        }

        private void OnCharacterRightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            // Touch press-and-hold is handled by Holding; this is for mouse
            if (e.PointerDeviceType == Windows.Devices.Input.PointerDeviceType.Touch) return;
            if (sender is FrameworkElement element && element.DataContext is CharacterListItem item)
            {
                e.Handled = true;
                ShowCharacterMenu(element, item);
            }
        }

        private void ShowCharacterMenu(FrameworkElement target, CharacterListItem item)
        {
            var menu = new MenuFlyout();

            var edit = new MenuFlyoutItem { Text = "Edit Character" };
            edit.Click += (s, e) => App.Navigation.NavigateToEditCharacter(item.FileName);
            menu.Items.Add(edit);

            var settings = new MenuFlyoutItem { Text = "Character Settings" };
            settings.Click += (s, e) => App.Navigation.NavigateToCharacterSettings(item.FileName);
            menu.Items.Add(settings);

            var favorite = new MenuFlyoutItem { Text = item.IsFavorite ? "Remove from Favorites" : "Add to Favorites" };
            favorite.Click += OnFavoriteClick;
            favorite.Tag = item;
            menu.Items.Add(favorite);

            var translate = new MenuFlyoutItem { Text = "Translate to " + TranslateCardService.DisplayLanguageName(), Tag = item };
            translate.Click += OnTranslateClick;
            menu.Items.Add(translate);

            var upload = new MenuFlyoutItem { Text = "Upload to CharaVault", Tag = item };
            upload.Click += OnUploadClick;
            menu.Items.Add(upload);

            menu.Items.Add(new MenuFlyoutSeparator());

            var delete = new MenuFlyoutItem { Text = "Delete Character", Tag = item };
            delete.Click += OnDeleteClick;
            menu.Items.Add(delete);

            menu.ShowAt(target);
        }

        private async void OnFavoriteClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!((sender as FrameworkElement)?.Tag is CharacterListItem item)) return;
                await _vm.ToggleFavoriteAsync(item);
                UpdateEmptyState();
                await ShowErrorIfAnyAsync();
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("CharactersPage", "Favorite failed", ex);
            }
        }

        private async void OnTranslateClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!((sender as FrameworkElement)?.Tag is CharacterListItem item)) return;
                await _vm.RequestTranslateExistingAsync(item);
                await ShowTranslateDialogAsync();
            }
            catch (Exception ex)
            {
                await ShowMessageAsync("Error", ex.Message);
            }
        }

        private async void OnUploadClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!((sender as FrameworkElement)?.Tag is CharacterListItem item)) return;
                ShowBusy("Uploading to CharaVault", "Please wait...");
                string success;
                try { success = await _vm.UploadToCharaVaultAsync(item); }
                finally { HideBusy(); }

                if (success != null) await ShowMessageAsync("Success", success);
                else await ShowErrorIfAnyAsync();
            }
            catch (Exception ex)
            {
                HideBusy();
                await ShowMessageAsync("Error", "Upload error: " + ex.Message);
            }
        }

        private async void OnDeleteClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!((sender as FrameworkElement)?.Tag is CharacterListItem item)) return;
                if (_dialogOpen) return;

                var dialog = new ContentDialog
                {
                    Title = "Delete Character",
                    Content = "Delete \"" + item.Name + "\"? This cannot be undone.",
                    PrimaryButtonText = "Delete",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close,
                    RequestedTheme = ElementTheme.Dark
                };
                ContentDialogResult result;
                _dialogOpen = true;
                try { result = await dialog.ShowAsync(); }
                finally { _dialogOpen = false; }
                if (result != ContentDialogResult.Primary) return;

                await _vm.DeleteAsync(item);
                UpdateEmptyState();
                await ShowErrorIfAnyAsync();
            }
            catch (Exception ex)
            {
                await ShowMessageAsync("Error", ex.Message);
            }
        }

        // ── Dialog and overlay helpers ───────────────────────────────────────────

        private void ShowBusy(string title, string text)
        {
            BusyTitle.Text = title;
            BusyText.Text = text;
            BusyOverlay.Visibility = Visibility.Visible;
        }

        private void HideBusy() => BusyOverlay.Visibility = Visibility.Collapsed;

        private async Task ShowErrorIfAnyAsync()
        {
            var error = _vm.Error;
            if (string.IsNullOrEmpty(error)) return;
            _vm.Error = null;
            await ShowMessageAsync("Error", error);
        }

        private async Task ShowMessageAsync(string title, string message)
        {
            if (_dialogOpen) return;
            _dialogOpen = true;
            try
            {
                var dialog = new ContentDialog
                {
                    Title = title,
                    Content = new TextBlock { Text = message ?? "", TextWrapping = TextWrapping.Wrap },
                    CloseButtonText = "OK",
                    RequestedTheme = ElementTheme.Dark
                };
                await dialog.ShowAsync();
            }
            catch { }
            finally
            {
                _dialogOpen = false;
            }
        }
    }
}
