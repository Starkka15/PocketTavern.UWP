using System;
using System.Collections.Generic;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using PocketTavern.UWP.Controls;
using PocketTavern.UWP.Data;
using PocketTavern.UWP.Services;
using PocketTavern.UWP.ViewModels;

namespace PocketTavern.UWP.Views
{
    public sealed partial class CharacterSettingsPage : Page
    {
        private readonly CharacterSettingsViewModel _vm = new CharacterSettingsViewModel();
        private string _avatarFileName = "";
        private bool _loading = true;       // suppresses change handlers while controls are filled
        private bool _busy;
        private bool _dialogOpen;
        private BitmapImage _avatarBitmap;

        public CharacterSettingsPage() { this.InitializeComponent(); }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            try
            {
                _loading = true;
                _avatarFileName = e.Parameter as string ?? "";
                var loaded = await _vm.InitializeAsync(_avatarFileName);
                if (!loaded)
                {
                    SaveBtn.IsEnabled = false;
                    ExportBtn.IsEnabled = false;
                    await ShowPendingErrorAsync();
                    return;
                }

                CharNameLabel.Text = _vm.CharacterName;
                var name = (_vm.CharacterName ?? "").Trim();
                AvatarInitial.Text = name.Length > 0 ? name.Substring(0, 1).ToUpper() : "?";

                NotesBox.Text = _vm.Notes;
                SysPromptBox.Text = _vm.SystemPrompt;
                DepthPromptBox.Text = _vm.DepthPrompt;
                DepthBox.Text = _vm.DepthPromptDepth.ToString();
                DepthRoleCombo.SelectedIndex = _vm.DepthPromptRole == "user" ? 1
                                             : _vm.DepthPromptRole == "assistant" ? 2 : 0;
                PostHistoryBox.Text = _vm.PostHistoryInstructions;
                TalkSlider.Value = _vm.Talkativeness;
                TalkLabel.Text = ((int)Math.Round(_vm.Talkativeness * 100)) + "%";
                LoreHintsBox.Text = _vm.LoreHints;
                UseAvatarSwitch.IsOn = _vm.UseAvatarForImageGen;
                UpdateFavoriteIcon();
                UpdateCharBookInfo();

                // Attached lorebook: "None" first; a name that no longer exists shows as None.
                LorebookCombo.Items.Clear();
                LorebookCombo.Items.Add(new ComboBoxItem { Content = "None", Tag = "" });
                foreach (var lb in _vm.AvailableWorldInfo)
                    LorebookCombo.Items.Add(new ComboBoxItem { Content = lb, Tag = lb });
                SelectByTag(LorebookCombo, _vm.AttachedWorldInfo);

                BuildExtensionToggles();

                SelectByTag(TtsProviderCombo, _vm.TtsProviderOverride);
                FillVoiceCombo();
                UpdateTtsStatus(null);

                await LoadAvatarAsync();
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[CharacterSettingsPage] load failed: " + ex.Message);
            }
            finally
            {
                _loading = false;
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            _vm.StopTts();
            _vm.Shutdown();
        }

        // ── Header ──────────────────────────────────────────────────────────────

        private async Task LoadAvatarAsync()
        {
            try
            {
                if (!App.Characters.AvatarExists(_avatarFileName)) return;
                var bytes = await App.Characters.GetAvatarBytesAsync(_avatarFileName);
                if (bytes == null || bytes.Length == 0) return;

                var bmp = new BitmapImage();
                using (var stream = new InMemoryRandomAccessStream())
                {
                    await stream.WriteAsync(bytes.AsBuffer());
                    stream.Seek(0);
                    await bmp.SetSourceAsync(stream);
                }
                _avatarBitmap = bmp;
                AvatarBrush.ImageSource = bmp;
                AvatarEllipse.Visibility = Visibility.Visible;
                AvatarInitial.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[CharacterSettingsPage] avatar load failed: " + ex.Message);
            }
        }

        private void OnAvatarClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_avatarBitmap != null) ImageViewer.Show(_avatarBitmap);
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[CharacterSettingsPage] avatar viewer failed: " + ex.Message);
            }
        }

        private void UpdateFavoriteIcon()
        {
            if (_vm.IsFavorite)
            {
                FavoriteIcon.Text = "\uE735";
                FavoriteIcon.Foreground = new SolidColorBrush(Color.FromArgb(255, 255, 200, 0));
            }
            else
            {
                FavoriteIcon.Text = "\uE734";
                var brush = Application.Current.Resources["TextSecondaryBrush"] as Brush;
                if (brush != null) FavoriteIcon.Foreground = brush;
            }
        }

        private void OnFavoriteClick(object sender, RoutedEventArgs e)
        {
            _vm.IsFavorite = !_vm.IsFavorite;
            UpdateFavoriteIcon();
        }

        private void UpdateCharBookInfo()
        {
            if (_vm.HasCharacterBook)
            {
                CharBookInfo.Text = _vm.CharacterBookEntryCount + " entries";
                HeaderBookInfo.Text = "Has embedded lorebook (" + _vm.CharacterBookEntryCount + " entries)";
                HeaderBookInfo.Visibility = Visibility.Visible;
            }
            else
            {
                CharBookInfo.Text = "None";
                HeaderBookInfo.Visibility = Visibility.Collapsed;
            }
            // The button stays: with no book yet it opens the editor to start one.
            CharBookBtn.Visibility = Visibility.Visible;
        }

        private static void SelectByTag(ComboBox combo, string tag)
        {
            tag = tag ?? "";
            foreach (var item in combo.Items)
            {
                if (item is ComboBoxItem cbi && (cbi.Tag as string ?? "") == tag)
                {
                    combo.SelectedItem = cbi;
                    return;
                }
            }
            if (combo.Items.Count > 0) combo.SelectedIndex = 0;
        }

        private static string SelectedTag(ComboBox combo)
            => (combo.SelectedItem as ComboBoxItem)?.Tag as string ?? "";

        // ── Simple handlers ─────────────────────────────────────────────────────

        private void OnBackClick(object sender, RoutedEventArgs e) => App.Navigation.GoBack();

        private void OnTalkSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            if (TalkLabel != null) TalkLabel.Text = ((int)Math.Round(e.NewValue * 100)) + "%";
        }

        private void OnDepthLostFocus(object sender, RoutedEventArgs e)
        {
            // Android coerces the depth into 0..999; anything unreadable goes back to the last value.
            if (int.TryParse((DepthBox.Text ?? "").Trim(), out int depth))
                _vm.DepthPromptDepth = depth;
            DepthBox.Text = _vm.DepthPromptDepth.ToString();
        }

        private void OnEditCharacterClick(object sender, RoutedEventArgs e)
            => App.Navigation.NavigateToEditCharacter(_avatarFileName);

        private void OnCharBookClick(object sender, RoutedEventArgs e)
            => App.Navigation.NavigateToCharacterBook(_avatarFileName);

        // ── Extensions ──────────────────────────────────────────────────────────

        private void BuildExtensionToggles()
        {
            ExtensionsPanel.Children.Clear();
            if (_vm.ExtensionToggles.Count == 0)
            {
                ExtensionsBorder.Visibility = Visibility.Collapsed;
                return;
            }
            ExtensionsBorder.Visibility = Visibility.Visible;
            var primary = Application.Current.Resources["TextPrimaryBrush"] as Brush;

            foreach (var toggle in _vm.ExtensionToggles)
            {
                var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var label = new TextBlock
                {
                    Text = string.IsNullOrEmpty(toggle.Name) ? toggle.Id : toggle.Name,
                    FontSize = 14,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                if (primary != null) label.Foreground = primary;
                row.Children.Add(label);

                var sw = new ToggleSwitch
                {
                    IsOn = toggle.Enabled,
                    OnContent = "",
                    OffContent = "",
                    MinWidth = 0,
                    Margin = new Thickness(8, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Tag = toggle.Id
                };
                sw.Toggled += OnExtensionToggled;
                Grid.SetColumn(sw, 1);
                row.Children.Add(sw);

                ExtensionsPanel.Children.Add(row);
            }
        }

        private async void OnExtensionToggled(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            try
            {
                if (sender is ToggleSwitch sw && sw.Tag is string id)
                {
                    await _vm.SetExtensionEnabledAsync(id, sw.IsOn);
                    await ShowPendingErrorAsync();
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[CharacterSettingsPage] extension toggle failed: " + ex.Message);
            }
        }

        // ── TTS ─────────────────────────────────────────────────────────────────

        private void FillVoiceCombo()
        {
            TtsVoiceCombo.Items.Clear();
            TtsVoiceCombo.Items.Add(new ComboBoxItem { Content = "Default (global)", Tag = "" });
            var found = string.IsNullOrEmpty(_vm.TtsVoiceId);
            foreach (var v in _vm.AvailableVoices)
            {
                if (v == null || string.IsNullOrEmpty(v.Id)) continue;
                var text = string.IsNullOrEmpty(v.Name) ? v.Id : v.Name;
                if (!string.IsNullOrWhiteSpace(v.Language)) text += " (" + v.Language + ")";
                TtsVoiceCombo.Items.Add(new ComboBoxItem { Content = text, Tag = v.Id });
                if (v.Id == _vm.TtsVoiceId) found = true;
            }
            // A saved voice the current provider does not list is still shown, as on Android.
            if (!found)
                TtsVoiceCombo.Items.Add(new ComboBoxItem { Content = _vm.TtsVoiceId, Tag = _vm.TtsVoiceId });
            SelectByTag(TtsVoiceCombo, _vm.TtsVoiceId);
        }

        private void UpdateTtsStatus(string message)
        {
            if (string.IsNullOrEmpty(message) && !_vm.TtsEnabled)
                message = "Text-to-speech is turned off. Turn it on in Settings to hear this voice.";
            TtsStatusText.Text = message ?? "";
            TtsStatusText.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        }

        private async void OnTtsProviderChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading) return;
            try
            {
                var provider = SelectedTag(TtsProviderCombo);
                _loading = true;
                try
                {
                    await _vm.UpdateTtsProviderOverrideAsync(provider);
                    FillVoiceCombo();
                }
                finally
                {
                    _loading = false;
                }
                await ShowPendingErrorAsync();
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[CharacterSettingsPage] provider change failed: " + ex.Message);
            }
        }

        private async void OnTtsVoiceChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading) return;
            try
            {
                if (TtsVoiceCombo.SelectedItem == null) return;
                _vm.UpdateTtsVoice(SelectedTag(TtsVoiceCombo));
                await ShowPendingErrorAsync();
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[CharacterSettingsPage] voice change failed: " + ex.Message);
            }
        }

        private async void OnTestVoiceClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!_vm.TtsEnabled)
                {
                    UpdateTtsStatus(null);
                    return;
                }
                _vm.StopTts();
                await _vm.TestTtsVoiceAsync();
            }
            catch (Exception ex)
            {
                UpdateTtsStatus("Voice test failed: " + ex.Message);
            }
        }

        private void OnStopVoiceClick(object sender, RoutedEventArgs e) => _vm.StopTts();

        // ── Save ────────────────────────────────────────────────────────────────

        private void Collect()
        {
            _vm.Notes = NotesBox.Text ?? "";
            _vm.SystemPrompt = SysPromptBox.Text ?? "";
            _vm.PostHistoryInstructions = PostHistoryBox.Text ?? "";
            _vm.DepthPrompt = DepthPromptBox.Text ?? "";
            if (int.TryParse((DepthBox.Text ?? "").Trim(), out int depth))
                _vm.DepthPromptDepth = depth;
            var role = SelectedTag(DepthRoleCombo);
            _vm.DepthPromptRole = string.IsNullOrEmpty(role) ? "system" : role;
            _vm.Talkativeness = (float)TalkSlider.Value;
            _vm.AttachedWorldInfo = SelectedTag(LorebookCombo);
            _vm.LoreHints = LoreHintsBox.Text ?? "";
            _vm.UseAvatarForImageGen = UseAvatarSwitch.IsOn;
        }

        private async void OnSaveClick(object sender, RoutedEventArgs e)
        {
            if (_busy || !_vm.IsLoaded) return;
            var saved = false;
            try
            {
                _busy = true;
                SaveBtn.IsEnabled = false;
                Collect();
                saved = await _vm.SaveAsync();
            }
            catch (Exception ex)
            {
                _vm.Error = "Failed to save: " + ex.Message;
            }
            finally
            {
                _busy = false;
                SaveBtn.IsEnabled = true;
            }

            if (saved)
            {
                App.Navigation.GoBack();
                return;
            }
            await ShowPendingErrorAsync();
        }

        // ── Export ──────────────────────────────────────────────────────────────

        private async void OnExportClick(object sender, RoutedEventArgs e)
        {
            if (_busy || !_vm.IsLoaded) return;
            string doneMessage = null;
            try
            {
                _busy = true;
                var picker = new FileSavePicker
                {
                    SuggestedStartLocation = PickerLocationId.Downloads,
                    SuggestedFileName = CharacterStorage.SanitizeFileName(_vm.CharacterName ?? "character")
                };
                if (string.IsNullOrEmpty(picker.SuggestedFileName)) picker.SuggestedFileName = "character";
                picker.FileTypeChoices.Add("Character card", new List<string> { ".png" });
                var file = await picker.PickSaveFileAsync();
                if (file == null) return;

                var bytes = await _vm.ExportCardAsync();
                if (bytes == null || bytes.Length == 0)
                {
                    _vm.Error = "This character could not be exported.";
                }
                else
                {
                    await FileIO.WriteBytesAsync(file, bytes);
                    doneMessage = "Saved " + file.Name;
                }
            }
            catch (Exception ex)
            {
                _vm.Error = "Export failed: " + ex.Message;
            }
            finally
            {
                _busy = false;
            }

            if (doneMessage != null) await ShowMessageAsync("Export", doneMessage);
            else await ShowPendingErrorAsync();
        }

        // ── Delete ──────────────────────────────────────────────────────────────

        private async void OnDeleteClick(object sender, RoutedEventArgs e)
        {
            if (_busy || _dialogOpen || !_vm.IsLoaded) return;
            var deleted = false;
            try
            {
                _dialogOpen = true;
                ContentDialogResult result;
                try
                {
                    var dialog = new ContentDialog
                    {
                        Title = "Delete Character",
                        Content = new TextBlock
                        {
                            Text = "Delete " + _vm.CharacterName + "? Its chats are deleted too. This cannot be undone.",
                            TextWrapping = TextWrapping.Wrap
                        },
                        PrimaryButtonText = "Delete",
                        CloseButtonText = "Cancel",
                        RequestedTheme = ElementTheme.Dark
                    };
                    result = await dialog.ShowAsync();
                }
                finally
                {
                    _dialogOpen = false;
                }
                if (result != ContentDialogResult.Primary) return;

                _busy = true;
                _vm.StopTts();
                deleted = await _vm.DeleteAsync();
            }
            catch (Exception ex)
            {
                _vm.Error = "Failed to delete: " + ex.Message;
            }
            finally
            {
                _busy = false;
            }

            if (!deleted)
            {
                await ShowPendingErrorAsync();
                return;
            }

            try
            {
                // Do not go back into the chat of the character that was just deleted.
                var frame = this.Frame;
                if (frame != null)
                {
                    for (int i = frame.BackStack.Count - 1; i >= 0; i--)
                    {
                        var entry = frame.BackStack[i];
                        if (entry.SourcePageType == typeof(ChatPage) &&
                            (entry.Parameter as string) == _avatarFileName)
                            frame.BackStack.RemoveAt(i);
                    }
                }
                if (App.Navigation.CanGoBack) App.Navigation.GoBack();
                else App.Navigation.NavigateToCharacters();
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[CharacterSettingsPage] leave after delete failed: " + ex.Message);
            }
        }

        // ── Dialogs ─────────────────────────────────────────────────────────────

        private async Task ShowPendingErrorAsync()
        {
            var message = _vm.Error;
            if (string.IsNullOrEmpty(message)) return;
            _vm.Error = null;
            await ShowMessageAsync("Error", message);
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
                    Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                    CloseButtonText = "OK",
                    RequestedTheme = ElementTheme.Dark
                };
                await dialog.ShowAsync();
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[CharacterSettingsPage] dialog failed: " + ex.Message);
            }
            finally
            {
                _dialogOpen = false;
            }
        }
    }
}
