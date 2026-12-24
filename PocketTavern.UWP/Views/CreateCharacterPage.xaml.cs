using System;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using PocketTavern.UWP.Data;
using PocketTavern.UWP.Services;
using PocketTavern.UWP.ViewModels;

namespace PocketTavern.UWP.Views
{
    public sealed partial class CreateCharacterPage : Page
    {
        private readonly CreateCharacterViewModel _vm = new CreateCharacterViewModel();
        private bool _busy;
        private bool _dialogOpen;
        private byte[] _shownAvatar;      // the bytes currently displayed (pending picture)
        private byte[] _storedAvatar;     // edit mode: the picture already saved for the character

        public CreateCharacterPage() { this.InitializeComponent(); }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            try
            {
                _vm.GenerationChanged += OnGenerationChanged;
                UpdateGenerationUi();

                if (e.Parameter is string fileName && !string.IsNullOrEmpty(fileName))
                {
                    PageTitle.Text = "Edit Character";
                    ImportCardBtn.Visibility = Visibility.Collapsed;
                    var loaded = await _vm.LoadForEditAsync(fileName);
                    Populate();
                    if (loaded && App.Characters.AvatarExists(fileName))
                    {
                        _storedAvatar = await App.Characters.GetAvatarBytesAsync(fileName);
                        await ShowAvatarAsync(_storedAvatar);
                    }
                    if (!loaded) await ShowPendingErrorAsync();
                }
                else
                {
                    Populate();
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[CreateCharacterPage] load failed: " + ex.Message);
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            _vm.GenerationChanged -= OnGenerationChanged;
            _vm.Shutdown();
        }

        // ── View model <-> controls ─────────────────────────────────────────────

        /// <summary>Copy the view model into the controls (after a load or a card import).</summary>
        private void Populate()
        {
            NameBox.Text = _vm.Name ?? "";
            DescBox.Text = _vm.Description ?? "";
            PersonalityBox.Text = _vm.Personality ?? "";
            ScenarioBox.Text = _vm.Scenario ?? "";
            FirstMsgBox.Text = _vm.FirstMessage ?? "";
            MsgExampleBox.Text = _vm.MessageExample ?? "";
            SysPromptBox.Text = _vm.SystemPrompt ?? "";
            PostHistoryBox.Text = _vm.PostHistoryInstructions ?? "";
            CreatorNotesBox.Text = _vm.CreatorNotes ?? "";
            LoreHintsBox.Text = _vm.LoreHints ?? "";
            CreatorBox.Text = _vm.Creator ?? "";
            RebuildAltGreetings();
            RebuildTags();
            UpdateBookAndCardInfo();
            UpdateNameDependentUi();
        }

        /// <summary>Copy the controls into the view model (before a save or a generation).</summary>
        private void Collect()
        {
            _vm.Name = NameBox.Text ?? "";
            _vm.Description = DescBox.Text ?? "";
            _vm.Personality = PersonalityBox.Text ?? "";
            _vm.Scenario = ScenarioBox.Text ?? "";
            _vm.FirstMessage = FirstMsgBox.Text ?? "";
            _vm.MessageExample = MsgExampleBox.Text ?? "";
            _vm.SystemPrompt = SysPromptBox.Text ?? "";
            _vm.PostHistoryInstructions = PostHistoryBox.Text ?? "";
            _vm.CreatorNotes = CreatorNotesBox.Text ?? "";
            _vm.LoreHints = LoreHintsBox.Text ?? "";
            _vm.Creator = CreatorBox.Text ?? "";
            _vm.AvatarPrompt = AvatarPromptBox.Text ?? "";
        }

        private void UpdateBookAndCardInfo()
        {
            if (_vm.HasCharacterBook)
            {
                LorebookInfoBorder.Visibility = Visibility.Visible;
                LorebookEntryCount.Text = _vm.IsEditing
                    ? _vm.CharacterBookEntryCount + " entries"
                    : _vm.CharacterBookEntryCount + " entries will be imported";
            }
            else
            {
                LorebookInfoBorder.Visibility = Visibility.Collapsed;
            }

            if (_vm.IsCardImport)
            {
                CardNoticeBorder.Visibility = Visibility.Visible;
                CardNoticeText.Text = "All data will be imported including " +
                    (_vm.HasCharacterBook ? _vm.CharacterBookEntryCount + " lorebook entries" : "metadata");
            }
            else
            {
                CardNoticeBorder.Visibility = Visibility.Collapsed;
            }
        }

        private void UpdateNameDependentUi()
        {
            var name = (NameBox.Text ?? "").Trim();
            AvatarInitial.Text = name.Length > 0 ? name.Substring(0, 1).ToUpper() : "?";
            SaveBtn.IsEnabled = name.Length > 0 && !_vm.IsSaving && !_busy;
        }

        private void OnBackClick(object sender, RoutedEventArgs e) => App.Navigation.GoBack();

        private void OnNameChanged(object sender, TextChangedEventArgs e) => UpdateNameDependentUi();

        // ── Avatar ──────────────────────────────────────────────────────────────

        private async Task ShowAvatarAsync(byte[] bytes)
        {
            _shownAvatar = bytes;
            if (bytes == null || bytes.Length == 0)
            {
                AvatarBrush.ImageSource = null;
                AvatarEllipse.Visibility = Visibility.Collapsed;
                AvatarInitial.Visibility = Visibility.Visible;
                AvatarHint.Visibility = Visibility.Visible;
                return;
            }
            try
            {
                var bmp = new BitmapImage();
                using (var stream = new InMemoryRandomAccessStream())
                {
                    await stream.WriteAsync(bytes.AsBuffer());
                    stream.Seek(0);
                    await bmp.SetSourceAsync(stream);
                }
                AvatarBrush.ImageSource = bmp;
                AvatarEllipse.Visibility = Visibility.Visible;
                AvatarInitial.Visibility = Visibility.Collapsed;
                AvatarHint.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[CreateCharacterPage] avatar preview failed: " + ex.Message);
                AvatarBrush.ImageSource = null;
                AvatarEllipse.Visibility = Visibility.Collapsed;
                AvatarInitial.Visibility = Visibility.Visible;
            }
        }

        /// <summary>The picture to show: the pending one, else the stored one in edit mode.</summary>
        private Task RefreshAvatarAsync() => ShowAvatarAsync(_vm.AvatarBytes ?? _storedAvatar);

        private void OnAvatarClick(object sender, RoutedEventArgs e)
        {
            if (_vm.IsGenerating) return;

            // Android AvatarOptionsDialog: gallery / generate / remove
            var flyout = new MenuFlyout();

            var pick = new MenuFlyoutItem { Text = "Choose image" };
            pick.Click += OnPickAvatarClick;
            flyout.Items.Add(pick);

            if (_vm.ImageGenAvailable)
            {
                var generate = new MenuFlyoutItem { Text = "Generate with AI" };
                generate.Click += OnGenerateAvatarClick;
                flyout.Items.Add(generate);
            }

            if (_vm.AvatarBytes != null)
            {
                var remove = new MenuFlyoutItem { Text = "Remove avatar" };
                remove.Click += OnRemoveAvatarClick;
                flyout.Items.Add(remove);
            }

            flyout.ShowAt(AvatarButton);
        }

        private async void OnPickAvatarClick(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            try
            {
                var picker = new FileOpenPicker
                {
                    ViewMode = PickerViewMode.Thumbnail,
                    SuggestedStartLocation = PickerLocationId.PicturesLibrary
                };
                picker.FileTypeFilter.Add(".png");
                picker.FileTypeFilter.Add(".jpg");
                picker.FileTypeFilter.Add(".jpeg");
                picker.FileTypeFilter.Add(".webp");
                picker.FileTypeFilter.Add(".gif");
                picker.FileTypeFilter.Add(".bmp");
                var file = await picker.PickSingleFileAsync();
                if (file == null) return;

                _busy = true;
                var bytes = await CharacterStorage.ReadStorageFileAsync(file);
                Collect();
                var isCard = await _vm.SetAvatarFromBytesAsync(bytes);
                if (isCard) Populate();
                await RefreshAvatarAsync();
            }
            catch (Exception ex)
            {
                _vm.Error = ex.Message;
            }
            finally
            {
                _busy = false;
                UpdateNameDependentUi();
            }
            await ShowPendingErrorAsync();
        }

        private async void OnRemoveAvatarClick(object sender, RoutedEventArgs e)
        {
            try
            {
                _vm.ClearAvatar();
                await RefreshAvatarAsync();
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[CreateCharacterPage] remove avatar failed: " + ex.Message);
            }
        }

        // ── AI avatar generation ────────────────────────────────────────────────

        private async void OnGenerateAvatarClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_vm.IsGenerating)
                {
                    await _vm.CancelGenerationAsync();
                    return;
                }
                Collect();
                await _vm.GenerateAvatarAsync();
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[CreateCharacterPage] generate avatar failed: " + ex.Message);
            }
        }

        private void UpdateGenerationUi()
        {
            var available = _vm.ImageGenAvailable;
            AvatarGenPanel.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
            AvatarGenUnavailable.Visibility = available ? Visibility.Collapsed : Visibility.Visible;

            var generating = _vm.IsGenerating;
            AvatarGenOverlay.Visibility = generating ? Visibility.Visible : Visibility.Collapsed;
            AvatarGenRing.IsActive = generating;
            AvatarGenPercent.Text = generating && _vm.GenerationProgress >= 0f
                ? ((int)(_vm.GenerationProgress * 100)) + "%"
                : "";
            GenerateAvatarText.Text = generating ? "Cancel" : "Generate";
            GenerateAvatarIcon.Text = generating ? "\uE711" : "\uE706";
        }

        private async void OnGenerationChanged()
        {
            try
            {
                UpdateGenerationUi();
                var wanted = _vm.AvatarBytes ?? _storedAvatar;
                if (!ReferenceEquals(wanted, _shownAvatar))
                    await ShowAvatarAsync(wanted);
                await ShowPendingErrorAsync();
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[CreateCharacterPage] generation update failed: " + ex.Message);
            }
        }

        // ── Import a card file as a new character ───────────────────────────────

        private async void OnImportPngClick(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            try
            {
                var picker = new FileOpenPicker
                {
                    ViewMode = PickerViewMode.List,
                    SuggestedStartLocation = PickerLocationId.Downloads
                };
                picker.FileTypeFilter.Add(".png");
                picker.FileTypeFilter.Add(".charx");
                picker.FileTypeFilter.Add(".json");
                var file = await picker.PickSingleFileAsync();
                if (file == null) return;

                _busy = true;
                UpdateNameDependentUi();
                await App.Characters.ImportCharacterCardAsync(file);
                _busy = false;
                App.Navigation.GoBack();
                return;
            }
            catch (Exception ex)
            {
                _vm.Error = "Import failed: " + ex.Message;
            }
            finally
            {
                _busy = false;
            }
            UpdateNameDependentUi();
            await ShowPendingErrorAsync();
        }

        // ── Save ────────────────────────────────────────────────────────────────

        private async void OnSaveClick(object sender, RoutedEventArgs e)
        {
            if (_busy || _vm.IsSaving) return;
            var saved = false;
            try
            {
                _busy = true;
                SaveBtn.IsEnabled = false;
                AddTagsFromInput();     // a tag typed but not added yet still counts
                Collect();
                saved = await _vm.SaveAsync();
            }
            catch (Exception ex)
            {
                _vm.Error = ex.Message;
            }
            finally
            {
                _busy = false;
            }

            if (saved)
            {
                App.Navigation.GoBack();
                return;
            }
            UpdateNameDependentUi();
            await ShowPendingErrorAsync();
        }

        // ── Alternate greetings ─────────────────────────────────────────────────

        private void RebuildAltGreetings()
        {
            AltGreetingsPanel.Children.Clear();
            var boxStyle = Application.Current.Resources["DarkTextBoxStyle"] as Style;
            var secondary = Application.Current.Resources["TextSecondaryBrush"] as Brush;

            for (int i = 0; i < _vm.AlternateGreetings.Count; i++)
            {
                var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
                row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                var label = new TextBlock
                {
                    Text = "Greeting " + (i + 2),
                    FontSize = 12,
                    Margin = new Thickness(0, 0, 0, 2)
                };
                if (secondary != null) label.Foreground = secondary;
                Grid.SetColumnSpan(label, 2);
                row.Children.Add(label);

                var box = new TextBox
                {
                    Text = _vm.AlternateGreetings[i] ?? "",
                    PlaceholderText = "Alternative opening...",
                    AcceptsReturn = true,
                    TextWrapping = TextWrapping.Wrap,
                    MinHeight = 64,
                    MaxHeight = 200,
                    Tag = i
                };
                if (boxStyle != null) box.Style = boxStyle;
                box.TextChanged += OnAltGreetingChanged;
                Grid.SetRow(box, 1);
                row.Children.Add(box);

                var remove = new Button
                {
                    Background = new SolidColorBrush(Colors.Transparent),
                    BorderThickness = new Thickness(0),
                    Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xE0, 0x55, 0x55)),
                    VerticalAlignment = VerticalAlignment.Top,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Tag = i,
                    Content = new TextBlock
                    {
                        Text = "\uE74D",
                        FontFamily = new FontFamily("Segoe MDL2 Assets"),
                        FontSize = 14
                    }
                };
                remove.Click += OnRemoveAltGreetingClick;
                Grid.SetRow(remove, 1);
                Grid.SetColumn(remove, 1);
                row.Children.Add(remove);

                AltGreetingsPanel.Children.Add(row);
            }
        }

        private void OnAddAltGreetingClick(object sender, RoutedEventArgs e)
        {
            _vm.AddAlternateGreeting();
            RebuildAltGreetings();
        }

        private void OnRemoveAltGreetingClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is int index)
            {
                _vm.RemoveAlternateGreeting(index);
                RebuildAltGreetings();
            }
        }

        private void OnAltGreetingChanged(object sender, TextChangedEventArgs e)
        {
            if (sender is TextBox tb && tb.Tag is int index)
                _vm.UpdateAlternateGreeting(index, tb.Text);
        }

        // ── Tags ────────────────────────────────────────────────────────────────

        private void RebuildTags()
        {
            TagsPanel.Children.Clear();
            var primary = Application.Current.Resources["TextPrimaryBrush"] as Brush;
            var surface = Application.Current.Resources["BackgroundSurfaceBrush"] as Brush;

            foreach (var tag in _vm.Tags)
            {
                var content = new StackPanel { Orientation = Orientation.Horizontal };
                var text = new TextBlock
                {
                    Text = tag,
                    FontSize = 13,
                    VerticalAlignment = VerticalAlignment.Center,
                    MaxWidth = 200,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                if (primary != null) text.Foreground = primary;
                content.Children.Add(text);
                content.Children.Add(new TextBlock
                {
                    Text = "\uE711",
                    FontFamily = new FontFamily("Segoe MDL2 Assets"),
                    FontSize = 10,
                    Margin = new Thickness(8, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0x88, 0x88, 0x88))
                });

                // Tapping a chip removes the tag (Android InputChip).
                var chip = new Button
                {
                    Content = content,
                    Tag = tag,
                    Padding = new Thickness(10, 4, 10, 4),
                    BorderThickness = new Thickness(1),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0x44, 0x44, 0x55)),
                    MinHeight = 0,
                    MinWidth = 0
                };
                if (surface != null) chip.Background = surface;
                chip.Click += OnRemoveTagClick;
                TagsPanel.Children.Add(chip);
            }
        }

        /// <summary>Adds what is in the tag box; commas separate several tags.</summary>
        private bool AddTagsFromInput()
        {
            var input = TagInputBox.Text ?? "";
            if (string.IsNullOrWhiteSpace(input)) return false;
            var added = false;
            foreach (var part in input.Split(','))
                if (_vm.AddTag(part)) added = true;
            TagInputBox.Text = "";
            return added;
        }

        private void OnAddTagClick(object sender, RoutedEventArgs e)
        {
            if (AddTagsFromInput()) RebuildTags();
        }

        private void OnTagInputKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            if (AddTagsFromInput()) RebuildTags();
        }

        private void OnRemoveTagClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string tag)
            {
                _vm.RemoveTag(tag);
                RebuildTags();
            }
        }

        // ── Errors ──────────────────────────────────────────────────────────────

        /// <summary>Shows the view model's error, if any, and clears it (Android ErrorDialog).</summary>
        private async Task ShowPendingErrorAsync()
        {
            var message = _vm.Error;
            if (string.IsNullOrEmpty(message) || _dialogOpen) return;
            _vm.Error = null;
            _dialogOpen = true;
            try
            {
                var dialog = new ContentDialog
                {
                    Title = "Error",
                    Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                    CloseButtonText = "OK",
                    RequestedTheme = ElementTheme.Dark
                };
                await dialog.ShowAsync();
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[CreateCharacterPage] error dialog failed: " + ex.Message);
            }
            finally
            {
                _dialogOpen = false;
            }
        }
    }
}
