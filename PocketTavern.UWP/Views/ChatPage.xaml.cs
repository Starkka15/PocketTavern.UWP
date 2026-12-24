using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI;
using Windows.UI.Text;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using Newtonsoft.Json.Linq;
using PocketTavern.UWP.Controls;
using PocketTavern.UWP.Models;
using PocketTavern.UWP.Services;
using PocketTavern.UWP.ViewModels;

namespace PocketTavern.UWP.Views
{
    public sealed partial class ChatPage : Page
    {
        private readonly ChatViewModel _vm = new ChatViewModel();
        private readonly DispatcherTimer _typingTimer = new DispatcherTimer();
        private int _typingStep = 0;
        private bool _dialogOpen;
        private bool _promptsRunning;
        private bool _showingError;
        private bool _isActive;
        private string _avatarPath;

        public ChatPage()
        {
            this.InitializeComponent();
            _typingTimer.Interval = TimeSpan.FromMilliseconds(400);
            _typingTimer.Tick += OnTypingTick;
        }

        private void OnTypingTick(object sender, object e)
        {
            _typingStep = (_typingStep + 1) % 3;
            TypingDot1.Opacity = _typingStep == 0 ? 1.0 : 0.3;
            TypingDot2.Opacity = _typingStep == 1 ? 1.0 : 0.3;
            TypingDot3.Opacity = _typingStep == 2 ? 1.0 : 0.3;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _isActive = true;
            try
            {
                var avatarUrl = e.Parameter as string ?? "";
                await _vm.InitializeAsync(avatarUrl);
                if (!_isActive) return;

                if (_vm.Character != null)
                {
                    var name = _vm.Character.Name ?? "";
                    CharacterNameLabel.Text = name;
                    TypingLabel.Text = name + " is typing...";
                    AvatarInitial.Text = name.Length > 0 ? name[0].ToString().ToUpper() : "?";

                    // Show avatar image if it exists
                    var avatarFile = _vm.Character.Avatar ?? name;
                    var avatarPath = App.Characters.GetAvatarPath(avatarFile);
                    if (System.IO.File.Exists(avatarPath))
                    {
                        try
                        {
                            AvatarBrush.ImageSource = new BitmapImage(
                                new Uri("file:///" + avatarPath.Replace('\\', '/'))) { DecodePixelWidth = 96 };
                            AvatarEllipse.Visibility = Visibility.Visible;
                            AvatarInitial.Visibility = Visibility.Collapsed;
                            _avatarPath = avatarPath;
                        }
                        catch { }
                    }
                }

                MessagesList.ItemsSource = _vm.Messages;
                _vm.PropertyChanged += OnVmPropertyChanged;
                _vm.ScanloreRequested += OnScanloreRequested;
                App.Extensions.ToastRequested += OnToastRequested;
                App.Theme.ThemeChanged += OnThemeChanged;
                ApplyAvatarShape();
                _vm.Messages.CollectionChanged += OnMessagesChanged;
                InputPane.GetForCurrentView().Showing += OnKeyboardShowing;
                MessageInput.AcceptsReturn = !App.Settings.GetEnterSends();
                RefreshApiIndicator();
                RefreshContextLabels();
                RefreshExtensionStatus();
                RefreshGroupLabel();
                RebuildQuickReplyBar();
                RefreshBackground();
                RefreshImageGenButton();
                RefreshSpriteOverlay();
                RefreshRegenPanel();
                RefreshEmptyState();
                ScrollToBottom();

                // Anything the view model raised while loading (error, greeting picker, first-message prompt)
                await ShowPendingErrorAsync();
                await HandleNewChatPromptsAsync();
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("ChatPage", "Failed to open chat", ex);
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            _isActive = false;
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm.ScanloreRequested -= OnScanloreRequested;
            App.Extensions.ToastRequested -= OnToastRequested;
            App.Theme.ThemeChanged -= OnThemeChanged;
            ToastOverlay.Hide();
            _vm.Messages.CollectionChanged -= OnMessagesChanged;
            InputPane.GetForCurrentView().Showing -= OnKeyboardShowing;
            ImageViewer.Close();
            _vm.Cleanup();
            _typingTimer.Stop();
        }

        private void OnMessagesChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            RefreshEmptyState();
            if (e.Action == NotifyCollectionChangedAction.Add || e.Action == NotifyCollectionChangedAction.Reset)
                ScrollToBottom();
        }

        private async void OnVmPropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            try
            {
                switch (e.PropertyName)
                {
                    case nameof(ChatViewModel.IsGenerating):
                        SendButton.Visibility    = _vm.IsGenerating ? Visibility.Collapsed : Visibility.Visible;
                        StopButton.Visibility    = _vm.IsGenerating ? Visibility.Visible   : Visibility.Collapsed;
                        ImageGenButton.IsEnabled = !_vm.IsGenerating && !_vm.IsImageGenRunning;
                        QuickReplyBar.Visibility = _vm.IsGenerating || _vm.QuickReplyButtons.Count == 0
                            ? Visibility.Collapsed : Visibility.Visible;
                        RefreshTypingIndicator();
                        RefreshEmptyState();
                        break;
                    case nameof(ChatViewModel.CurrentStreamingText):
                        RefreshTypingIndicator();
                        ScrollToBottom();
                        break;
                    case nameof(ChatViewModel.Messages):
                        ScrollToBottom();
                        break;
                    case nameof(ChatViewModel.CanRegenerate):
                        RefreshRegenPanel();
                        break;
                    case nameof(ChatViewModel.CurrentApiName):
                    case nameof(ChatViewModel.CurrentModelName):
                        RefreshApiIndicator();
                        break;
                    case nameof(ChatViewModel.TokenCount):
                    case nameof(ChatViewModel.ShowTokenCount):
                    case nameof(ChatViewModel.ContextUsedTokens):
                        RefreshContextLabels();
                        break;
                    case nameof(ChatViewModel.QuickReplyButtons):
                        RebuildQuickReplyBar();
                        break;
                    case nameof(ChatViewModel.BackgroundPath):
                        RefreshBackground();
                        break;
                    case nameof(ChatViewModel.CurrentSpriteName):
                        RefreshSpriteOverlay();
                        break;
                    case nameof(ChatViewModel.LinkedGroupName):
                        RefreshGroupLabel();
                        break;
                    case nameof(ChatViewModel.IsImageGenRunning):
                    case nameof(ChatViewModel.ImageGenProgress):
                    case nameof(ChatViewModel.ImageGenStatusText):
                        RefreshImageGenStatus();
                        break;
                    case nameof(ChatViewModel.ExtensionStatusText):
                        RefreshExtensionStatus();
                        break;
                    case nameof(ChatViewModel.ErrorMessage):
                        await ShowPendingErrorAsync();
                        break;
                    case nameof(ChatViewModel.ShowGreetingPicker):
                    case nameof(ChatViewModel.NeedsFirstMessagePrompt):
                        await HandleNewChatPromptsAsync();
                        break;
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("ChatPage", "UI refresh failed", ex);
            }
        }

        // ── Dialog plumbing ───────────────────────────────────────────────────

        /// <summary>
        /// UWP allows one ContentDialog at a time. Waits for the open one to close, then shows this one.
        /// </summary>
        private async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog)
        {
            var waited = 0;
            while (_dialogOpen && waited < 600)
            {
                await Task.Delay(100);
                waited++;
            }
            if (_dialogOpen || !_isActive) return ContentDialogResult.None;

            _dialogOpen = true;
            try
            {
                return await dialog.ShowAsync();
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("ChatPage", "Dialog failed", ex);
                return ContentDialogResult.None;
            }
            finally
            {
                _dialogOpen = false;
            }
        }

        private Task<ContentDialogResult> ShowMessageAsync(string title, string message)
        {
            return ShowDialogAsync(new ContentDialog
            {
                Title = title,
                Content = new ScrollViewer
                {
                    MaxHeight = 320,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Content = new TextBlock
                    {
                        Text = message ?? "",
                        TextWrapping = TextWrapping.Wrap,
                        Style = (Style)Application.Current.Resources["BodyTextStyle"]
                    }
                },
                CloseButtonText = "OK",
                RequestedTheme = ElementTheme.Dark
            });
        }

        private async Task ShowPendingErrorAsync()
        {
            if (_showingError) return;
            _showingError = true;
            try
            {
                while (_isActive && !string.IsNullOrEmpty(_vm.ErrorMessage))
                {
                    var message = _vm.ErrorMessage;
                    _vm.ClearError();
                    await ShowMessageAsync("Error", message);
                }
            }
            finally
            {
                _showingError = false;
            }
        }

        private static Brush Res(string key) => (Brush)Application.Current.Resources[key];

        // ── Refresh helpers ───────────────────────────────────────────────────

        private void RefreshSpriteOverlay()
        {
            var spriteName = _vm.CurrentSpriteName;
            if (string.IsNullOrWhiteSpace(spriteName))
            {
                SpriteOverlayBorder.Visibility = Visibility.Collapsed;
                SpriteImage.Source = null;
                return;
            }

            var charAvatar = _vm.Character?.Avatar ?? _vm.Character?.Name ?? "";
            var spritePath = App.Sprites.GetPath(charAvatar, spriteName);
            if (string.IsNullOrEmpty(spritePath))
            {
                SpriteOverlayBorder.Visibility = Visibility.Collapsed;
                return;
            }

            try
            {
                SpriteImage.Source = new BitmapImage(new Uri("file:///" + spritePath.Replace('\\', '/')));
                SpriteOverlayBorder.Visibility = Visibility.Visible;
            }
            catch
            {
                SpriteOverlayBorder.Visibility = Visibility.Collapsed;
            }
        }

        private void OnSpriteOverlayTapped(object sender, TappedRoutedEventArgs e)
        {
            _vm.CurrentSpriteName = null;
        }

        private void RefreshTypingIndicator()
        {
            // Show dots only while generating and before first token arrives
            var showDots = _vm.IsGenerating && string.IsNullOrEmpty(_vm.CurrentStreamingText);
            TypingIndicator.Visibility = showDots ? Visibility.Visible : Visibility.Collapsed;
            if (showDots) _typingTimer.Start();
            else          _typingTimer.Stop();
        }

        private void RefreshImageGenButton()
        {
            ImageGenButton.Visibility = _vm.IsImageGenEnabled ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RefreshImageGenStatus()
        {
            if (_vm.IsImageGenRunning)
            {
                ImageGenProgressBar.Value = _vm.ImageGenProgress;
                // No real progress yet: show the bar as busy instead of empty
                ImageGenProgressBar.IsIndeterminate = _vm.ImageGenProgress <= 0;
                ImageGenStatusLabel.Text = _vm.ImageGenStatusText ?? "";
                if (ImageGenStatusRow.Visibility != Visibility.Visible)
                {
                    ImageGenStatusRow.Visibility = Visibility.Visible;
                    ScrollToBottom();
                }
            }
            else
            {
                ImageGenProgressBar.IsIndeterminate = false;
                ImageGenStatusRow.Visibility = Visibility.Collapsed;
            }
            ImageGenButton.IsEnabled = !_vm.IsGenerating && !_vm.IsImageGenRunning;
        }

        private void RefreshExtensionStatus()
        {
            var status = _vm.ExtensionStatusText;
            if (string.IsNullOrWhiteSpace(status))
            {
                ExtensionStatusLabel.Visibility = Visibility.Collapsed;
                return;
            }
            ExtensionStatusLabel.Text = status;
            if (ExtensionStatusLabel.Visibility != Visibility.Visible)
            {
                ExtensionStatusLabel.Visibility = Visibility.Visible;
                ScrollToBottom();
            }
        }

        private void RefreshRegenPanel()
        {
            RegenPanel.Visibility = _vm.CanRegenerate ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RefreshEmptyState()
        {
            EmptyStateLabel.Visibility = _vm.Messages.Count == 0 && !_vm.IsGenerating
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RefreshGroupLabel()
        {
            if (string.IsNullOrWhiteSpace(_vm.LinkedGroupName))
            {
                GroupLabel.Visibility = Visibility.Collapsed;
            }
            else
            {
                GroupLabel.Text = "Group: " + _vm.LinkedGroupName;
                GroupLabel.Visibility = Visibility.Visible;
            }
        }

        private void RefreshApiIndicator()
        {
            var api   = _vm.CurrentApiName ?? "";
            var model = _vm.CurrentModelName ?? "";
            if (string.IsNullOrWhiteSpace(api) && string.IsNullOrWhiteSpace(model))
            {
                ApiIndicatorBar.Visibility = Visibility.Collapsed;
                return;
            }
            ApiNameLabel.Text   = api;
            ModelNameLabel.Text = model;
            ApiIndicatorBar.Visibility = Visibility.Visible;
        }

        private void RefreshContextLabels()
        {
            if (_vm.ContextUsedTokens > 0)
            {
                ContextLabel.Text = "Context: ~" + _vm.ContextUsedTokens + " tokens";
                ContextLabel.Visibility = Visibility.Visible;
            }
            else
            {
                ContextLabel.Visibility = Visibility.Collapsed;
            }

            if (_vm.ShowTokenCount && _vm.TokenCount > 0)
            {
                TokenCountLabel.Text = (_vm.ContextUsedTokens > 0 ? "  ·  " : "") + "~" + _vm.TokenCount + " tokens";
                TokenCountLabel.Visibility = Visibility.Visible;
            }
            else
            {
                TokenCountLabel.Visibility = Visibility.Collapsed;
            }
        }

        // ── Input bar ─────────────────────────────────────────────────────────

        private async Task SendCurrentInputAsync()
        {
            var text = MessageInput.Text;
            if (string.IsNullOrWhiteSpace(text) || _vm.IsGenerating) return;
            MessageInput.Text = "";
            _vm.InputText = text;
            await _vm.SendMessageAsync();
            ScrollToBottom();
        }

        private async void OnSendClick(object sender, RoutedEventArgs e)
        {
            try { await SendCurrentInputAsync(); }
            catch (Exception ex) { DebugLogger.LogError("ChatPage", "Send failed", ex); }
        }

        private async void OnInputKeyDown(object sender, KeyRoutedEventArgs e)
        {
            try
            {
                // With "Enter sends" off the box takes Enter as a new line and this never fires for it
                if (e.Key == VirtualKey.Enter && App.Settings.GetEnterSends())
                {
                    e.Handled = true;
                    await SendCurrentInputAsync();
                }
            }
            catch (Exception ex) { DebugLogger.LogError("ChatPage", "Send failed", ex); }
        }

        private void OnInputTextChanged(object sender, TextChangedEventArgs e)
        {
            // Feeds the "~N tokens" counter when the token counter extension is on
            _vm.UpdateInput(MessageInput.Text);
        }

        /// <summary>Voice input: recognized speech is appended to whatever is already typed.</summary>
        private async void OnMicClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (VoiceInputService.IsBusy) return;
                MicButton.IsEnabled = false;
                var result = await VoiceInputService.RecognizeAsync();
                if (!string.IsNullOrEmpty(result.Error))
                {
                    await ShowMessageAsync("Voice Input", result.Error);
                }
                else if (!string.IsNullOrWhiteSpace(result.Text))
                {
                    MessageInput.Text = VoiceInputService.AppendToInput(MessageInput.Text, result.Text);
                    MessageInput.SelectionStart = MessageInput.Text.Length;
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("ChatPage", "Voice input failed", ex);
            }
            finally
            {
                MicButton.IsEnabled = true;
            }
        }

        private async void OnRegenerateClick(object sender, RoutedEventArgs e)
        {
            try
            {
                await _vm.RegenerateWithSwipeAsync();
                ScrollToBottom();
            }
            catch (Exception ex) { DebugLogger.LogError("ChatPage", "Regenerate failed", ex); }
        }

        private async void OnContinueClick(object sender, RoutedEventArgs e)
        {
            try
            {
                await _vm.ContinueAsync();
                ScrollToBottom();
            }
            catch (Exception ex) { DebugLogger.LogError("ChatPage", "Continue failed", ex); }
        }

        private void OnStopClick(object sender, RoutedEventArgs e)
        {
            try { _vm.StopGeneration(); }
            catch (Exception ex) { DebugLogger.LogError("ChatPage", "Stop failed", ex); }
        }

        private async void OnImageGenClick(object sender, RoutedEventArgs e)
        {
            try
            {
                await _vm.GenerateImageDirectAsync();
                ScrollToBottom();
            }
            catch (Exception ex) { DebugLogger.LogError("ChatPage", "Image generation failed", ex); }
        }

        // ── Header ────────────────────────────────────────────────────────────

        private void OnBackClick(object sender, RoutedEventArgs e)
            => App.Navigation.GoBack();

        private void OnAvatarTapped(object sender, TappedRoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(_avatarPath))
                ImageViewer.ShowFile(_avatarPath);
        }

        private void OnOverflowMenuOpening(object sender, object e)
        {
            // Offered only when Show Reasoning Tokens is on for the active API
            ReasoningToggleItem.Visibility = _vm.IsShowThoughtsEnabled ? Visibility.Visible : Visibility.Collapsed;
            ReasoningToggleItem.Text = _vm.ShowReasoningBubbles ? "Hide Reasoning" : "Show Reasoning";
        }

        private void OnToggleReasoningClick(object sender, RoutedEventArgs e)
            => _vm.ToggleReasoningBubbles();

        private void OnCharacterSettingsClick(object sender, RoutedEventArgs e)
        {
            if (_vm.Character != null)
                App.Navigation.NavigateToCharacterSettings(_vm.Character.Avatar ?? _vm.Character.Name);
        }

        private void OnEditCharacterClick(object sender, RoutedEventArgs e)
        {
            if (_vm.Character != null)
                App.Navigation.NavigateToEditCharacter(_vm.Character.Avatar ?? _vm.Character.Name);
        }

        private void OnDebugLogClick(object sender, RoutedEventArgs e)
            => App.Navigation.NavigateToDebugLog();

        // ── New chat: greeting picker / generate first message ───────────────

        private async void OnNewChatClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_vm.Character == null) return;
                await _vm.NewChatAsync();   // raises ShowGreetingPicker / NeedsFirstMessagePrompt when needed
                await HandleNewChatPromptsAsync();
                ScrollToBottom();
            }
            catch (Exception ex) { DebugLogger.LogError("ChatPage", "New chat failed", ex); }
        }

        private async Task HandleNewChatPromptsAsync()
        {
            if (_promptsRunning || !_isActive) return;
            _promptsRunning = true;
            try
            {
                if (_vm.ShowGreetingPicker)
                    await ShowGreetingPickerAsync();
                if (_vm.NeedsFirstMessagePrompt)
                    await ShowGenerateFirstMessageAsync();
            }
            finally
            {
                _promptsRunning = false;
            }
            ScrollToBottom();
        }

        private async Task ShowGreetingPickerAsync()
        {
            var greetings = new List<string>(_vm.AvailableGreetings);
            if (greetings.Count == 0)
            {
                _vm.DismissGreetingPicker();
                return;
            }

            var list = new ListView
            {
                SelectionMode = ListViewSelectionMode.Single,
                MaxHeight = 340
            };
            foreach (var g in greetings)
            {
                list.Items.Add(new TextBlock
                {
                    Text = g.Length > 160 ? g.Substring(0, 160) + "…" : g,
                    TextWrapping = TextWrapping.Wrap,
                    MaxLines = 4,
                    Margin = new Thickness(0, 6, 0, 6),
                    Style = (Style)Application.Current.Resources["BodyTextStyle"],
                    FontSize = 13
                });
            }
            list.SelectedIndex = 0;

            var dialog = new ContentDialog
            {
                Title = "Choose Opening Message",
                Content = list,
                PrimaryButtonText = "Start",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                RequestedTheme = ElementTheme.Dark
            };

            var result = await ShowDialogAsync(dialog);
            if (result == ContentDialogResult.Primary && list.SelectedIndex >= 0 && list.SelectedIndex < greetings.Count)
                await _vm.SelectGreetingAsync(greetings[list.SelectedIndex]);
            else
                _vm.DismissGreetingPicker();
        }

        /// <summary>
        /// Card with no greeting at all: offer to write one from the card info.
        /// Generate → (streams in) → Use This, or Skip to start with an empty chat.
        /// </summary>
        private async Task ShowGenerateFirstMessageAsync()
        {
            var name = _vm.Character?.Name ?? "This character";
            var generated = "";
            var generating = false;

            var intro = new TextBlock
            {
                Text = name + " has no opening message. Generate one using the card info?",
                TextWrapping = TextWrapping.Wrap,
                Style = (Style)Application.Current.Resources["BodyTextStyle"]
            };
            var preview = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
                Foreground = Res("TextPrimaryBrush")
            };
            var previewBox = new Border
            {
                Background = Res("BackgroundCardBrush"),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 10, 0, 0),
                Visibility = Visibility.Collapsed,
                Child = new ScrollViewer
                {
                    MaxHeight = 220,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Content = preview
                }
            };
            var errorText = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Margin = new Thickness(0, 8, 0, 0),
                Foreground = new SolidColorBrush(Color.FromArgb(255, 0xE7, 0x4C, 0x3C)),
                Visibility = Visibility.Collapsed
            };
            var panel = new StackPanel();
            panel.Children.Add(intro);
            panel.Children.Add(previewBox);
            panel.Children.Add(errorText);

            var dialog = new ContentDialog
            {
                Title = "No Opening Message",
                Content = panel,
                PrimaryButtonText = "Generate",
                CloseButtonText = "Skip",
                DefaultButton = ContentDialogButton.Primary,
                RequestedTheme = ElementTheme.Dark
            };

            dialog.PrimaryButtonClick += async (s, args) =>
            {
                // "Use This": let the dialog close with the generated text
                if (!generating && !string.IsNullOrWhiteSpace(generated)) return;

                // "Generate": keep the dialog open and stream the text in
                args.Cancel = true;
                if (generating) return;
                generating = true;
                dialog.PrimaryButtonText = "Generating…";
                dialog.IsPrimaryButtonEnabled = false;
                errorText.Visibility = Visibility.Collapsed;
                preview.Text = "";
                try
                {
                    var text = await _vm.GenerateFirstMessageAsync(partial =>
                    {
                        preview.Text = partial;
                        previewBox.Visibility = Visibility.Visible;
                    });
                    generated = text ?? "";
                    preview.Text = generated;
                    previewBox.Visibility = string.IsNullOrWhiteSpace(generated)
                        ? Visibility.Collapsed : Visibility.Visible;
                    if (string.IsNullOrWhiteSpace(generated))
                    {
                        errorText.Text = "The model returned no text. Try again.";
                        errorText.Visibility = Visibility.Visible;
                    }
                }
                catch (Exception ex)
                {
                    generated = "";
                    errorText.Text = string.IsNullOrEmpty(ex.Message) ? "Generation failed" : ex.Message;
                    errorText.Visibility = Visibility.Visible;
                }
                finally
                {
                    generating = false;
                    dialog.IsPrimaryButtonEnabled = true;
                    dialog.PrimaryButtonText = string.IsNullOrWhiteSpace(generated) ? "Generate" : "Use This";
                }
            };

            var result = await ShowDialogAsync(dialog);
            if (result == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(generated))
                await _vm.ConfirmGeneratedGreetingAsync(generated);
            else
                await _vm.SkipGeneratedGreetingAsync();
        }

        // ── Chat history: open, rename, new chat ─────────────────────────────

        private async void OnChatHistoryClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_vm.Character == null) return;

                while (_isActive)
                {
                    var chats = await _vm.GetChatInfosAsync();
                    string openFile = null;
                    string renameFile = null;

                    var list = new StackPanel();
                    ContentDialog dialog = null;

                    if (chats.Count == 0)
                    {
                        list.Children.Add(new TextBlock
                        {
                            Text = "No saved chats yet.",
                            Style = (Style)Application.Current.Resources["SubtitleTextStyle"]
                        });
                    }

                    foreach (var c in chats)
                    {
                        var info = c;
                        var isCurrent = info.FileName == _vm.CurrentChatFileName;

                        string dateText = "";
                        try
                        {
                            if (info.LastModified > 0)
                                dateText = DateTimeOffset.FromFileTime(info.LastModified).LocalDateTime
                                    .ToString("MMM d, yyyy  h:mm tt");
                        }
                        catch { }
                        var preview = string.IsNullOrEmpty(info.LastMessage) ? "(no messages)"
                            : (info.LastMessage.Length > 60 ? info.LastMessage.Substring(0, 60) + "…" : info.LastMessage);

                        var text = new StackPanel { Margin = new Thickness(0, 2, 0, 2) };
                        text.Children.Add(new TextBlock
                        {
                            Text = info.FileName,
                            Foreground = isCurrent ? Res("AccentPrimaryBrush") : Res("TextPrimaryBrush"),
                            FontSize = 13,
                            FontWeight = FontWeights.SemiBold,
                            TextWrapping = TextWrapping.NoWrap,
                            TextTrimming = TextTrimming.CharacterEllipsis
                        });
                        text.Children.Add(new TextBlock
                        {
                            Text = (isCurrent ? "Current  ·  " : "") + info.MessageCount + " messages" +
                                   (dateText.Length > 0 ? "  ·  " + dateText : ""),
                            Style = (Style)Application.Current.Resources["SubtitleTextStyle"],
                            FontSize = 11,
                            TextWrapping = TextWrapping.NoWrap,
                            TextTrimming = TextTrimming.CharacterEllipsis
                        });
                        text.Children.Add(new TextBlock
                        {
                            Text = preview,
                            Style = (Style)Application.Current.Resources["SubtitleTextStyle"],
                            FontSize = 12,
                            TextWrapping = TextWrapping.NoWrap,
                            TextTrimming = TextTrimming.CharacterEllipsis
                        });

                        var openButton = new Button
                        {
                            Content = text,
                            HorizontalAlignment = HorizontalAlignment.Stretch,
                            HorizontalContentAlignment = HorizontalAlignment.Left,
                            Background = isCurrent ? Res("BackgroundCardBrush") : new SolidColorBrush(Colors.Transparent),
                            BorderThickness = new Thickness(0),
                            Padding = new Thickness(8, 6, 8, 6)
                        };
                        openButton.Click += (s, a) => { openFile = info.FileName; dialog?.Hide(); };

                        var renameButton = new Button
                        {
                            Content = new TextBlock
                            {
                                Text = "\uE8AC",
                                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                                FontSize = 14
                            },
                            Background = new SolidColorBrush(Colors.Transparent),
                            Foreground = Res("TextSecondaryBrush"),
                            BorderThickness = new Thickness(0),
                            Padding = new Thickness(10, 8, 10, 8),
                            VerticalAlignment = VerticalAlignment.Center
                        };
                        ToolTipService.SetToolTip(renameButton, "Rename");
                        renameButton.Click += (s, a) => { renameFile = info.FileName; dialog?.Hide(); };

                        var row = new Grid { Margin = new Thickness(0, 0, 0, 4) };
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        Grid.SetColumn(renameButton, 1);
                        row.Children.Add(openButton);
                        row.Children.Add(renameButton);
                        list.Children.Add(row);
                    }

                    dialog = new ContentDialog
                    {
                        Title = "Chat History",
                        Content = new ScrollViewer
                        {
                            Content = list,
                            MaxHeight = 380,
                            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                            HorizontalScrollMode = ScrollMode.Disabled
                        },
                        PrimaryButtonText = "New Chat",
                        CloseButtonText = "Close",
                        RequestedTheme = ElementTheme.Dark
                    };

                    var result = await ShowDialogAsync(dialog);

                    if (renameFile != null)
                    {
                        await RenameChatFlowAsync(renameFile);
                        continue; // back to the list
                    }
                    if (openFile != null)
                    {
                        if (openFile != _vm.CurrentChatFileName)
                        {
                            await _vm.SelectChatAsync(openFile);
                            ScrollToBottom();
                        }
                        break;
                    }
                    if (result == ContentDialogResult.Primary)
                    {
                        await _vm.NewChatAsync();
                        await HandleNewChatPromptsAsync();
                        ScrollToBottom();
                    }
                    break;
                }
            }
            catch (Exception ex) { DebugLogger.LogError("ChatPage", "Chat history failed", ex); }
        }

        private async Task RenameChatFlowAsync(string fileName)
        {
            var box = new TextBox
            {
                Text = fileName,
                Header = "New name",
                Style = (Style)Application.Current.Resources["DarkTextBoxStyle"]
            };
            box.SelectAll();
            var dialog = new ContentDialog
            {
                Title = "Rename Chat",
                Content = box,
                PrimaryButtonText = "Rename",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                RequestedTheme = ElementTheme.Dark
            };
            if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary) return;

            var newName = (box.Text ?? "").Trim();
            if (newName.Length == 0 || newName == fileName) return;
            var renamed = await _vm.RenameChatAsync(fileName, newName);
            if (!renamed && string.IsNullOrEmpty(_vm.ErrorMessage))
                await ShowMessageAsync("Rename Chat", "Could not rename the chat. A chat with that name may already exist.");
        }

        private async void OnExportChatClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_vm.Character == null) return;
                var picker = new Windows.Storage.Pickers.FileSavePicker
                {
                    SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary,
                    SuggestedFileName = _vm.GetExportFileName()
                };
                picker.FileTypeChoices.Add("Chat (JSONL)", new List<string> { ".jsonl" });
                var file = await picker.PickSaveFileAsync();
                if (file == null) return;
                if (await _vm.ExportCurrentChatAsync(file))
                    await ShowMessageAsync("Export Chat", "Chat exported to " + file.Name + ".");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("ChatPage", "Export failed", ex);
                await ShowMessageAsync("Export Chat", "Export failed: " + ex.Message);
            }
        }

        private async void OnDeleteChatClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var dialog = new ContentDialog
                {
                    Title = "Delete Chat",
                    Content = "Delete this conversation? This cannot be undone.",
                    PrimaryButtonText = "Delete",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close,
                    RequestedTheme = ElementTheme.Dark
                };

                if (await ShowDialogAsync(dialog) == ContentDialogResult.Primary)
                {
                    await _vm.DeleteCurrentChatAsync();
                    await HandleNewChatPromptsAsync();
                    ScrollToBottom();
                }
            }
            catch (Exception ex) { DebugLogger.LogError("ChatPage", "Delete chat failed", ex); }
        }

        private async void OnClearChatClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var dialog = new ContentDialog
                {
                    Title = "Clear Chat",
                    Content = "Delete all messages in this chat? This cannot be undone.",
                    PrimaryButtonText = "Clear",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close,
                    RequestedTheme = ElementTheme.Dark
                };

                if (await ShowDialogAsync(dialog) == ContentDialogResult.Primary)
                {
                    await _vm.ClearChatAsync();
                    ScrollToBottom();
                }
            }
            catch (Exception ex) { DebugLogger.LogError("ChatPage", "Clear chat failed", ex); }
        }

        // ── Change Model ──────────────────────────────────────────────────────

        private async void OnChangeModelClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var host = new StackPanel();
                var loadingRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 8) };
                loadingRow.Children.Add(new ProgressRing
                {
                    IsActive = true, Width = 20, Height = 20, Margin = new Thickness(0, 0, 10, 0),
                    Foreground = Res("AccentPrimaryBrush")
                });
                loadingRow.Children.Add(new TextBlock
                {
                    Text = "Loading models...",
                    Style = (Style)Application.Current.Resources["BodyTextStyle"],
                    VerticalAlignment = VerticalAlignment.Center
                });
                host.Children.Add(loadingRow);

                string chosen = null;
                var dialog = new ContentDialog
                {
                    Title = "Change Model",
                    Content = host,
                    CloseButtonText = "Cancel",
                    RequestedTheme = ElementTheme.Dark
                };

                dialog.Opened += async (s, a) =>
                {
                    try
                    {
                        var models = await _vm.GetAvailableModelIdsAsync();
                        host.Children.Clear();
                        if (models.Count == 0)
                        {
                            host.Children.Add(new TextBlock
                            {
                                Text = "No models available. Check API URL, API key, and Debug Log.",
                                TextWrapping = TextWrapping.Wrap,
                                Style = (Style)Application.Current.Resources["BodyTextStyle"]
                            });
                            return;
                        }

                        var current = _vm.CurrentModelName ?? "";
                        var list = new StackPanel();
                        foreach (var model in models)
                        {
                            var id = model;
                            var radio = new RadioButton
                            {
                                Content = new TextBlock
                                {
                                    Text = id,
                                    TextWrapping = TextWrapping.Wrap,
                                    FontSize = 13,
                                    Foreground = Res("TextPrimaryBrush")
                                },
                                GroupName = "ChatModelPicker",
                                IsChecked = id == current,
                                MinWidth = 0,
                                HorizontalAlignment = HorizontalAlignment.Stretch
                            };
                            radio.Click += (rs, ra) => { chosen = id; dialog.Hide(); };
                            list.Children.Add(radio);
                        }
                        host.Children.Add(new ScrollViewer
                        {
                            Content = list,
                            MaxHeight = 360,
                            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                            HorizontalScrollMode = ScrollMode.Disabled
                        });
                    }
                    catch (Exception ex)
                    {
                        DebugLogger.LogError("ChatPage", "Model list failed", ex);
                    }
                };

                await ShowDialogAsync(dialog);
                if (!string.IsNullOrEmpty(chosen))
                    _vm.ApplyModelChange(chosen);
            }
            catch (Exception ex) { DebugLogger.LogError("ChatPage", "Change model failed", ex); }
        }

        // ── Long-term memory editor ───────────────────────────────────────────

        private async void OnMemoryClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var box = new TextBox
                {
                    Text = _vm.GetMemoryBlock(),
                    PlaceholderText = "No memory yet. It fills in automatically as the chat grows.",
                    AcceptsReturn = true,
                    TextWrapping = TextWrapping.Wrap,
                    Height = 200,
                    FontSize = 13,
                    Style = (Style)Application.Current.Resources["DarkTextBoxStyle"]
                };
                ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);

                var count = new TextBlock
                {
                    Style = (Style)Application.Current.Resources["SubtitleTextStyle"],
                    FontSize = 11,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(0, 4, 0, 0)
                };

                var panel = new StackPanel();
                panel.Children.Add(new TextBlock
                {
                    Text = "This is the running summary the AI is given as context. Edit it to correct anything the summarizer got wrong, or clear it to start fresh.",
                    Style = (Style)Application.Current.Resources["SubtitleTextStyle"],
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 8)
                });
                panel.Children.Add(box);
                panel.Children.Add(count);

                var dialog = new ContentDialog
                {
                    Title = "Long-Term Memory",
                    Content = panel,
                    PrimaryButtonText = "Save",
                    SecondaryButtonText = "Clear",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary,
                    RequestedTheme = ElementTheme.Dark
                };

                void Update()
                {
                    var text = box.Text ?? "";
                    count.Text = text.Length + " characters";
                    dialog.IsSecondaryButtonEnabled = !string.IsNullOrWhiteSpace(text);
                }
                box.TextChanged += (s, a) => Update();
                Update();

                var result = await ShowDialogAsync(dialog);
                if (result == ContentDialogResult.Primary)
                    await _vm.SaveMemoryBlockAsync((box.Text ?? "").Replace("\r\n", "\n").Replace('\r', '\n'));
                else if (result == ContentDialogResult.Secondary)
                    await _vm.ClearMemoryBlockAsync();
            }
            catch (Exception ex) { DebugLogger.LogError("ChatPage", "Memory editor failed", ex); }
        }

        // ── Lore tracking (/scanlore) ────────────────────────────────────────

        private async void OnScanloreRequested(object sender, int messageCount)
        {
            try
            {
                var dialog = new ScanloreConfirmDialog(() => _vm.RunScanloreAsync(messageCount));
                if (await ShowDialogAsync(dialog) == ContentDialogResult.Primary)
                {
                    var entries = dialog.GetSelectedEntries();
                    if (entries.Count > 0)
                    {
                        await _vm.ConfirmScanloreAsync(entries);
                        ScrollToBottom();
                    }
                }
            }
            catch (Exception ex) { DebugLogger.LogError("ChatPage", "Scanlore failed", ex); }
        }

        // ── Message template handlers ────────────────────────────────────────

        private static ChatMessage MessageFrom(object source)
        {
            var el = source as FrameworkElement;
            while (el != null)
            {
                if (el.DataContext is ChatMessage m) return m;
                el = VisualTreeHelper.GetParent(el) as FrameworkElement;
            }
            return null;
        }

        /// <summary>Tap on an extension header: show or hide its collapsible text.</summary>
        private void OnHeaderTapped(object sender, TappedRoutedEventArgs e)
        {
            var msg = MessageFrom(sender);
            if (msg == null || !msg.HasCollapsibleHeaders) return;
            e.Handled = true;
            msg.HeadersExpanded = !msg.HeadersExpanded;
        }

        /// <summary>
        /// Long press on an extension header. Per extension: its header buttons and header menu
        /// items if it registered any, otherwise the HEADER_LONG_PRESSED event.
        /// </summary>
        private void OnHeaderRightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            try
            {
                var msg = MessageFrom(sender);
                if (msg == null) return;
                e.Handled = true; // not the message menu
                var msgIdx = _vm.GetMessageIndex(msg);
                if (msgIdx < 0 || msg.ExtensionHeaders == null) return;

                var flyout = new MenuFlyout();
                var seen = new List<string>();
                foreach (var header in msg.ExtensionHeaders)
                {
                    var extId = header.ExtensionId ?? "";
                    if (extId.Length == 0 || seen.Contains(extId)) continue;
                    seen.Add(extId);

                    var actions = _vm.GetHeaderButtons(extId);
                    actions.AddRange(_vm.GetHeaderMenuItems(extId));
                    if (actions.Count == 0)
                    {
                        _vm.NotifyHeaderLongPressed(msgIdx, extId);
                        continue;
                    }
                    if (flyout.Items.Count > 0) flyout.Items.Add(new MenuFlyoutSeparator());
                    foreach (var a in actions)
                    {
                        var action = a;
                        AddItem(flyout, action.Label, () => _vm.OnHeaderActionClickedAsync(action.Action, action.Label));
                    }
                }

                var anchor = sender as UIElement;
                if (flyout.Items.Count > 0 && anchor != null)
                    flyout.ShowAt(anchor, e.GetPosition(anchor));
            }
            catch (Exception ex) { DebugLogger.LogError("ChatPage", "Header menu failed", ex); }
        }

        private void OnReasoningToggleClick(object sender, RoutedEventArgs e)
        {
            var msg = MessageFrom(sender);
            if (msg != null) msg.ReasoningExpanded = !msg.ReasoningExpanded;
        }

        private void OnMessageImageTapped(object sender, TappedRoutedEventArgs e)
        {
            var msg = MessageFrom(sender);
            if (msg == null || !msg.HasImage) return;
            e.Handled = true;
            ImageViewer.ShowFile(msg.ImageFullPath);
        }

        private async void OnSwipePrevClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var msg = MessageFrom(sender);
                if (msg != null && !_vm.IsGenerating) await _vm.SwipeLeftAsync(msg);
            }
            catch (Exception ex) { DebugLogger.LogError("ChatPage", "Swipe failed", ex); }
        }

        private async void OnSwipeNextClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var msg = MessageFrom(sender);
                if (msg != null && !_vm.IsGenerating) await _vm.SwipeRightAsync(msg);
            }
            catch (Exception ex) { DebugLogger.LogError("ChatPage", "Swipe failed", ex); }
        }

        private void OnMessageRightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            try
            {
                var msg = MessageFrom(e.OriginalSource) ?? MessageFrom(sender);
                if (msg == null) return;
                e.Handled = true;

                // Notify extensions of long-press (fires MESSAGE_LONG_PRESSED event in JS)
                var msgIdx = _vm.GetMessageIndex(msg);
                if (msgIdx < 0) return;
                _vm.ShowMessageActions(msgIdx);

                ShowMessageMenu(msg, msgIdx, sender as UIElement, e.GetPosition(sender as UIElement));
            }
            catch (Exception ex) { DebugLogger.LogError("ChatPage", "Message menu failed", ex); }
        }

        /// <summary>Adds a menu item whose async action is guarded (V28).</summary>
        private static MenuFlyoutItem AddItem(MenuFlyout flyout, string text, Func<Task> action, Brush foreground = null)
        {
            var item = new MenuFlyoutItem { Text = text };
            if (foreground != null) item.Foreground = foreground;
            item.Click += async (s, e) =>
            {
                try { await action(); }
                catch (Exception ex) { DebugLogger.LogError("ChatPage", "Message action failed: " + text, ex); }
            };
            flyout.Items.Add(item);
            return item;
        }

        private void ShowMessageMenu(ChatMessage msg, int msgIdx, UIElement anchor, Windows.Foundation.Point pos)
        {
            var flyout = new MenuFlyout();
            var danger = new SolidColorBrush(Color.FromArgb(255, 0xE7, 0x4C, 0x3C));

            if (msg.HasImage)
            {
                // Image Actions
                AddItem(flyout, "Save Image", async () =>
                {
                    var idx = _vm.GetMessageIndex(msg);
                    var saved = await _vm.SaveImageToGalleryAsync(idx);
                    await ShowMessageAsync("Save Image", saved
                        ? "Image saved to Pictures\\PocketTavern."
                        : "Could not save the image.");
                });
                AddItem(flyout, "Delete Image", () => _vm.DeleteMessageAsync(msg), danger);
            }
            else
            {
                // Message Actions
                AddItem(flyout, "Edit Message", async () =>
                {
                    var box = new TextBox
                    {
                        Text = msg.Content ?? "",
                        AcceptsReturn = true,
                        TextWrapping = TextWrapping.Wrap,
                        Height = 180,
                        Style = (Style)Application.Current.Resources["DarkTextBoxStyle"]
                    };
                    ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
                    var dialog = new ContentDialog
                    {
                        Title = "Edit Message",
                        Content = box,
                        PrimaryButtonText = "Save",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Primary,
                        RequestedTheme = ElementTheme.Dark
                    };
                    if (await ShowDialogAsync(dialog) == ContentDialogResult.Primary)
                        await _vm.EditMessageAsync(msg, (box.Text ?? "").Replace("\r\n", "\n").Replace('\r', '\n'));
                });

                AddItem(flyout, "Copy", () =>
                {
                    var dp = new DataPackage();
                    dp.SetText(msg.Content ?? "");
                    Clipboard.SetContent(dp);
                    return Task.CompletedTask;
                });

                flyout.Items.Add(new MenuFlyoutSeparator());
                AddItem(flyout, "Delete Message", () => _vm.DeleteMessageAsync(msg), danger);
                AddItem(flyout, "Delete From Here", () => _vm.DeleteFromHereAsync(msg), danger);

                flyout.Items.Add(new MenuFlyoutSeparator());
                AddItem(flyout, "Fork From Here", async () =>
                {
                    await _vm.ForkChatAtMessageAsync(msg);
                    ScrollToBottom();
                });

                if (!msg.IsUser && _vm.IsLastAssistantMessage(msg) && !_vm.IsGenerating)
                {
                    AddItem(flyout, "Regenerate", async () =>
                    {
                        await _vm.RegenerateWithSwipeAsync();
                        ScrollToBottom();
                    });
                }

                var ttsConfig = App.Settings.GetTtsConfig();
                if (ttsConfig.Enabled)
                {
                    flyout.Items.Add(new MenuFlyoutSeparator());
                    if (_vm.IsTtsSpeaking)
                    {
                        AddItem(flyout, "Stop TTS", () => { _vm.StopTts(); return Task.CompletedTask; },
                            new SolidColorBrush(Color.FromArgb(255, 0xFF, 0x74, 0x3C)));
                    }
                    else
                    {
                        AddItem(flyout, "Play TTS", () => _vm.SpeakMessageAsync(msg));
                    }
                }
            }

            // Extension message actions
            // (read when the menu opens, so it always has what the extensions registered last)
            var extSeparatorAdded = false;
            foreach (var extAction in _vm.GetMessageActions())
            {
                if (extAction == null || string.IsNullOrEmpty(extAction.Label)) continue;
                if (!extSeparatorAdded)
                {
                    flyout.Items.Add(new MenuFlyoutSeparator());
                    extSeparatorAdded = true;
                }
                var captured = extAction;
                AddItem(flyout, captured.Label, () =>
                {
                    var payload = new JObject
                    {
                        ["action"] = captured.Action ?? "",
                        ["label"] = captured.Label,
                        ["messageIndex"] = _vm.GetMessageIndex(msg)
                    };
                    return App.ExtensionManager.EmitJsonAsync(ExtensionEvents.ButtonClicked,
                        payload.ToString(Newtonsoft.Json.Formatting.None));
                });
            }

            if (anchor != null)
                flyout.ShowAt(anchor, pos);
        }

        // ── Extension toasts, theme ──────────────────────────────────────────

        /// <summary>PT.showToast() from an extension: a short message over the chat.</summary>
        private void OnToastRequested(object sender, ToastRequest e)
        {
            try
            {
                if (e == null) return;
                if (Dispatcher.HasThreadAccess) ToastOverlay.Show(e.Message, e.Type);
                else
                {
                    var ignored = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal,
                        () => ToastOverlay.Show(e.Message, e.Type));
                }
            }
            catch (Exception ex) { DebugLogger.LogError("ChatPage", "Toast failed", ex); }
        }

        private void OnThemeChanged(object sender, EventArgs e)
        {
            try
            {
                if (Dispatcher.HasThreadAccess) ApplyAvatarShape();
                else
                {
                    var ignored = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, ApplyAvatarShape);
                }
            }
            catch (Exception ex) { DebugLogger.LogError("ChatPage", "Theme refresh failed", ex); }
        }

        /// <summary>Header avatar outline from the theme: circle, rounded square or square.</summary>
        private void ApplyAvatarShape()
        {
            const double size = 36;
            var shape = ThemeAvatarShape.Circle;
            try
            {
                var theme = App.Theme?.Current;
                if (theme != null) shape = theme.AvatarShape;
            }
            catch { }

            double radius;
            switch (shape)
            {
                case ThemeAvatarShape.Square: radius = 0; break;
                case ThemeAvatarShape.RoundedSquare: radius = Math.Round(size * 0.22); break;
                default: radius = size / 2; break;
            }
            AvatarFrame.CornerRadius = new CornerRadius(radius);
            AvatarEllipse.RadiusX = radius;
            AvatarEllipse.RadiusY = radius;
        }

        // ── Background / Gallery / Delete Character handlers ─────────────────

        private void RefreshBackground()
        {
            if (!string.IsNullOrEmpty(_vm.BackgroundPath))
            {
                try
                {
                    // CreateOptions: a replaced background keeps its path, so skip the image cache
                    ChatBackground.Source = new BitmapImage(
                        new Uri("file:///" + _vm.BackgroundPath.Replace('\\', '/')))
                    {
                        CreateOptions = BitmapCreateOptions.IgnoreImageCache
                    };
                    ChatBackground.Visibility = Visibility.Visible;
                    ClearBackgroundItem.Visibility = Visibility.Visible;
                }
                catch
                {
                    ChatBackground.Visibility = Visibility.Collapsed;
                    ClearBackgroundItem.Visibility = Visibility.Collapsed;
                }
            }
            else
            {
                ChatBackground.Source = null;
                ChatBackground.Visibility = Visibility.Collapsed;
                ClearBackgroundItem.Visibility = Visibility.Collapsed;
            }
        }

        private async void OnUploadBackgroundClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var picker = new Windows.Storage.Pickers.FileOpenPicker();
                picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.PicturesLibrary;
                picker.FileTypeFilter.Add(".jpg");
                picker.FileTypeFilter.Add(".jpeg");
                picker.FileTypeFilter.Add(".png");
                picker.FileTypeFilter.Add(".bmp");
                picker.FileTypeFilter.Add(".webp");
                var file = await picker.PickSingleFileAsync();
                if (file != null)
                    await _vm.UploadBackgroundAsync(file);
            }
            catch (Exception ex) { DebugLogger.LogError("ChatPage", "Background upload failed", ex); }
        }

        private void OnClearBackgroundClick(object sender, RoutedEventArgs e)
        {
            try { _vm.ClearBackground(); }
            catch (Exception ex) { DebugLogger.LogError("ChatPage", "Clear background failed", ex); }
        }

        private async void OnImageGalleryClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var images = await _vm.GetGalleryImagesAsync();

                var panel = new StackPanel();
                ContentDialog dialog = null;
                string openPath = null;

                if (images.Count == 0)
                {
                    panel.Children.Add(new TextBlock
                    {
                        Text = "No images found in this character's chats.",
                        Style = (Style)Application.Current.Resources["SubtitleTextStyle"]
                    });
                }
                else
                {
                    panel.Children.Add(new TextBlock
                    {
                        Text = "Tap an image to view it full screen.",
                        Style = (Style)Application.Current.Resources["SubtitleTextStyle"],
                        Margin = new Thickness(0, 0, 0, 6)
                    });
                    var grid = new GridView
                    {
                        ItemsPanel = (ItemsPanelTemplate)Windows.UI.Xaml.Markup.XamlReader.Load(
                            @"<ItemsPanelTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>
                                <ItemsWrapPanel Orientation='Horizontal'/>
                            </ItemsPanelTemplate>"),
                        SelectionMode = ListViewSelectionMode.None,
                        MaxHeight = 400
                    };
                    foreach (var img in images)
                    {
                        try
                        {
                            var path = img.ImagePath;
                            var bmp = new BitmapImage(new Uri("file:///" + path.Replace('\\', '/')))
                            {
                                DecodePixelWidth = 240
                            };
                            var imgCtrl = new Image
                            {
                                Source = bmp, Width = 120, Height = 120,
                                Stretch = Stretch.UniformToFill, Margin = new Thickness(4)
                            };
                            imgCtrl.Tapped += (s, a) => { openPath = path; dialog?.Hide(); };
                            grid.Items.Add(imgCtrl);
                        }
                        catch { }
                    }
                    panel.Children.Add(grid);
                }

                dialog = new ContentDialog
                {
                    Title = "Image Gallery",
                    Content = panel,
                    CloseButtonText = "Close",
                    RequestedTheme = ElementTheme.Dark
                };
                await ShowDialogAsync(dialog);

                if (openPath != null)
                    ImageViewer.ShowFile(openPath);
            }
            catch (Exception ex) { DebugLogger.LogError("ChatPage", "Gallery failed", ex); }
        }

        private async void OnDeleteCharacterClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var name = _vm.Character?.Name ?? "this character";
                var dialog = new ContentDialog
                {
                    Title = "Delete Character",
                    Content = $"Delete \"{name}\" and all their chats? This cannot be undone.",
                    PrimaryButtonText = "Delete",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close,
                    RequestedTheme = ElementTheme.Dark
                };

                if (await ShowDialogAsync(dialog) == ContentDialogResult.Primary)
                {
                    await _vm.DeleteCharacterAsync();
                    App.Navigation.GoBack();
                }
            }
            catch (Exception ex) { DebugLogger.LogError("ChatPage", "Delete character failed", ex); }
        }

        // ── Message search ────────────────────────────────────────────────────

        private void OnSearchToggleClick(object sender, RoutedEventArgs e)
        {
            var visible = SearchBarRow.Visibility == Visibility.Visible;
            SearchBarRow.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
            if (!visible)
                SearchBox.Focus(FocusState.Programmatic);
            else
            {
                SearchBox.Text = "";
                SearchCountLabel.Text = "";
            }
        }

        private void OnSearchQueryChanged(object sender, TextChangedEventArgs e)
        {
            _vm.SearchMessages(SearchBox.Text);
            SearchCountLabel.Text = _vm.SearchResultText;
            ScrollToSearchMatch();
        }

        private void OnSearchNextClick(object sender, RoutedEventArgs e)
        {
            var idx = _vm.SearchNext();
            SearchCountLabel.Text = _vm.SearchResultText;
            ScrollToIndex(idx);
        }

        private void OnSearchPrevClick(object sender, RoutedEventArgs e)
        {
            var idx = _vm.SearchPrev();
            SearchCountLabel.Text = _vm.SearchResultText;
            ScrollToIndex(idx);
        }

        private void OnSearchCloseClick(object sender, RoutedEventArgs e)
        {
            SearchBarRow.Visibility = Visibility.Collapsed;
            SearchBox.Text = "";
            SearchCountLabel.Text = "";
        }

        private void ScrollToSearchMatch()
        {
            ScrollToIndex(_vm.CurrentSearchMessageIndex());
        }

        private void ScrollToIndex(int idx)
        {
            if (idx < 0 || idx >= _vm.Messages.Count) return;
            var target = _vm.Messages[idx];
            var _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () =>
            {
                try { MessagesList.ScrollIntoView(target); } catch { }
            });
        }

        // ── Quick Reply bar ───────────────────────────────────────────────────

        private void RebuildQuickReplyBar()
        {
            QuickReplyPanel.Children.Clear();

            var buttons = _vm.QuickReplyButtons;
            if (buttons.Count == 0 || _vm.IsGenerating)
            {
                QuickReplyBar.Visibility = Visibility.Collapsed;
                return;
            }

            var surface = (SolidColorBrush)Application.Current.Resources["BackgroundCardBrush"];
            var textPri = (SolidColorBrush)Application.Current.Resources["TextPrimaryBrush"];
            var accent  = (SolidColorBrush)Application.Current.Resources["AccentPrimaryBrush"];

            foreach (var btn in buttons)
            {
                var button = new Button
                {
                    Content         = btn.Label,
                    Padding         = new Thickness(12, 5, 12, 5),
                    Background      = surface,
                    Foreground      = textPri,
                    BorderBrush     = accent,
                    BorderThickness = new Thickness(1),
                    FontSize        = 13,
                    Margin          = new Thickness(0)
                };

                var captured = btn;
                button.Click += async (s, e) =>
                {
                    try
                    {
                        await _vm.SendQuickReplyAsync(captured);
                        ScrollToBottom();
                    }
                    catch (Exception ex) { DebugLogger.LogError("ChatPage", "Quick reply failed", ex); }
                };

                QuickReplyPanel.Children.Add(button);
            }

            // Show bar; respect user's collapsed preference
            QuickReplyBar.Visibility = Visibility.Visible;
            var expanded = App.Settings.GetQuickReplyBarVisible();
            QuickReplyScroll.Visibility  = expanded ? Visibility.Visible : Visibility.Collapsed;
            QuickReplyChevron.Text = expanded ? "\uE70E" : "\uE70D"; // chevron up / chevron down
        }

        private void OnQuickReplyToggleClick(object sender, RoutedEventArgs e)
        {
            var nowExpanded = QuickReplyScroll.Visibility == Visibility.Collapsed;
            App.Settings.SetQuickReplyBarVisible(nowExpanded);
            QuickReplyScroll.Visibility  = nowExpanded ? Visibility.Visible : Visibility.Collapsed;
            QuickReplyChevron.Text = nowExpanded ? "\uE70E" : "\uE70D";
        }

        // ── Scroll ────────────────────────────────────────────────────────────

        private void OnKeyboardShowing(InputPane sender, InputPaneVisibilityEventArgs args)
            => ScrollToBottom();

        private void OnInputGotFocus(object sender, RoutedEventArgs e)
            => ScrollToBottom();

        private void ScrollToBottom()
        {
            // Defer to Low priority so the ListView has finished its layout pass first
            var _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () =>
            {
                try
                {
                    if (MessagesList.Items.Count > 0)
                        MessagesList.ScrollIntoView(MessagesList.Items[MessagesList.Items.Count - 1]);
                }
                catch { }
            });
        }
    }
}
