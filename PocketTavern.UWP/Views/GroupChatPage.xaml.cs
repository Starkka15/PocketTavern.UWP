using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.UI;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;
using PocketTavern.UWP.Controls;
using PocketTavern.UWP.Models;
using PocketTavern.UWP.ViewModels;

namespace PocketTavern.UWP.Views
{
    public sealed partial class GroupChatPage : Page
    {
        private readonly GroupChatViewModel _vm = new GroupChatViewModel();

        private ScrollViewer _listScroll;
        private bool _autoFollow = true;
        private double _prevScrollOffset;
        private bool _dialogOpen;
        private bool _syncingInput;

        public GroupChatPage() { InitializeComponent(); }

        // ── Navigation ───────────────────────────────────────────────────────

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            try
            {
                base.OnNavigatedTo(e);

                MessagesList.ItemsSource = _vm.Messages;
                _vm.Messages.CollectionChanged += OnMessagesChanged;
                _vm.PropertyChanged += OnVmPropertyChanged;
                _vm.StreamingUpdated += OnStreamingUpdated;
                _vm.ScanloreRequested += OnScanloreRequested;
                App.Extensions.ToastRequested += OnToastRequested;
                MessagesList.Loaded += OnMessagesListLoaded;

                UpdateContentState();
                if (e.Parameter is string groupId)
                    await _vm.LoadGroupAsync(groupId);

                RefreshGroupHeader();
                RebuildMemberChips();
                UpdateSubtitle();
                UpdateError();
                UpdateInputState();
                UpdateContentState();
                ScrollToBottom();
            }
            catch (Exception ex)
            {
                LogError("OnNavigatedTo", ex);
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            _vm.Messages.CollectionChanged -= OnMessagesChanged;
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm.StreamingUpdated -= OnStreamingUpdated;
            _vm.ScanloreRequested -= OnScanloreRequested;
            App.Extensions.ToastRequested -= OnToastRequested;
            ToastOverlay.Hide();
            MessagesList.Loaded -= OnMessagesListLoaded;
            if (_listScroll != null)
            {
                _listScroll.ViewChanged -= OnListViewChanged;
                _listScroll = null;
            }
            _vm.Cleanup();
            try { ImageViewer.Close(); } catch (Exception) { }
        }

        private static void LogError(string where, Exception ex)
            => System.Diagnostics.Debug.WriteLine("GroupChatPage." + where + ": " + ex);

        // ── View model → UI ──────────────────────────────────────────────────

        private void OnMessagesChanged(object sender,
            System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            UpdateContentState();
            // When a message is committed (or the chat loads): scroll to the bottom
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add ||
                e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
                ScrollToBottom();
        }

        private void OnVmPropertyChanged(object sender,
            System.ComponentModel.PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(GroupChatViewModel.IsGenerating):
                    // A new generation re-enables auto-follow
                    if (_vm.IsGenerating) _autoFollow = true;
                    UpdateInputState();
                    UpdateSubtitle();
                    UpdateContentState();
                    break;
                case nameof(GroupChatViewModel.CurrentSpeaker):
                case nameof(GroupChatViewModel.CurrentModelName):
                case nameof(GroupChatViewModel.IsGeneratingImage):
                    UpdateSubtitle();
                    break;
                case nameof(GroupChatViewModel.IsLoading):
                    UpdateContentState();
                    break;
                case nameof(GroupChatViewModel.Error):
                    UpdateError();
                    break;
                case nameof(GroupChatViewModel.Group):
                case nameof(GroupChatViewModel.Members):
                    RefreshGroupHeader();
                    RebuildMemberChips();
                    break;
                case nameof(GroupChatViewModel.InputText):
                    if (InputBox.Text != _vm.InputText)
                    {
                        _syncingInput = true;
                        InputBox.Text = _vm.InputText ?? "";
                        _syncingInput = false;
                    }
                    UpdateInputState();
                    break;
            }
        }

        private void RefreshGroupHeader()
        {
            var group = _vm.Group;
            GroupNameLabel.Text = string.IsNullOrWhiteSpace(group?.Name) ? "Group Chat" : group.Name;
            MemberCountLabel.Text = (group?.Members?.Count ?? 0).ToString();
        }

        private void UpdateSubtitle()
        {
            string text;
            var accent = false;
            if (_vm.IsGenerating && !string.IsNullOrWhiteSpace(_vm.CurrentSpeaker))
            {
                text = _vm.CurrentSpeaker + " is typing...";
                accent = true;
            }
            else if (_vm.IsGeneratingImage)
            {
                // Android shows a spinner inside its (still open) menu; here the menu has closed
                text = "Generating scene image...";
                accent = true;
            }
            else
            {
                text = _vm.CurrentModelName ?? "";
            }

            SubtitleLabel.Text = text;
            SubtitleLabel.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
            SubtitleLabel.Foreground = (Brush)Application.Current.Resources[
                accent ? "AccentPrimaryBrush" : "TextSecondaryBrush"];
        }

        private void UpdateContentState()
        {
            var loading = _vm.IsLoading;
            var empty = !loading && _vm.Messages.Count == 0 && !_vm.IsGenerating;
            LoadingRing.IsActive = loading;
            LoadingRing.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
            EmptyStatePanel.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            MessagesList.Visibility = (loading || empty) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void UpdateInputState()
        {
            var generating = _vm.IsGenerating;
            InputBox.IsEnabled = !generating;
            StopButton.Visibility = generating ? Visibility.Visible : Visibility.Collapsed;
            SendButton.Visibility = generating ? Visibility.Collapsed : Visibility.Visible;
            SendButton.IsEnabled = !generating && !string.IsNullOrWhiteSpace(InputBox.Text);
            GenerateFirstMsgButton.IsEnabled = !generating;
        }

        private void UpdateError()
        {
            var error = _vm.Error;
            ErrorLabel.Text = error ?? "";
            ErrorBar.Visibility = string.IsNullOrWhiteSpace(error) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void ErrorBar_Tapped(object sender, TappedRoutedEventArgs e) => _vm.ClearError();

        // ── Scrolling ────────────────────────────────────────────────────────

        private void OnMessagesListLoaded(object sender, RoutedEventArgs e) => EnsureListScroll();

        private void EnsureListScroll()
        {
            if (_listScroll != null) return;
            _listScroll = FindDescendant<ScrollViewer>(MessagesList);
            if (_listScroll == null) return;
            _prevScrollOffset = _listScroll.VerticalOffset;
            _listScroll.ViewChanged += OnListViewChanged;
        }

        private static T FindDescendant<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null) return null;
            var count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match) return match;
                var nested = FindDescendant<T>(child);
                if (nested != null) return nested;
            }
            return null;
        }

        // Track whether the user has scrolled away from the bottom. Scrolling up during
        // streaming turns auto-follow off; coming back to the bottom turns it on again.
        private void OnListViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
        {
            var sv = _listScroll;
            if (sv == null) return;
            var offset = sv.VerticalOffset;
            if (offset >= sv.ScrollableHeight - 4)
                _autoFollow = true;
            else if (offset < _prevScrollOffset - 1)
                _autoFollow = false;
            _prevScrollOffset = offset;
        }

        private void OnStreamingUpdated(object sender, EventArgs e)
        {
            // Auto-follow during streaming unless the user has scrolled away
            if (!_autoFollow) return;
            try
            {
                EnsureListScroll();
                if (_listScroll == null) return;
                MessagesList.UpdateLayout();
                _listScroll.ChangeView(null, _listScroll.ScrollableHeight, null, true);
            }
            catch (Exception ex)
            {
                LogError("OnStreamingUpdated", ex);
            }
        }

        private void ScrollToBottom()
        {
            try
            {
                var count = _vm.Messages.Count;
                if (count == 0 || MessagesList.Visibility != Visibility.Visible) return;
                MessagesList.ScrollIntoView(_vm.Messages[count - 1]);
            }
            catch (Exception ex)
            {
                LogError("ScrollToBottom", ex);
            }
        }

        // ── Extension toasts ─────────────────────────────────────────────────

        /// <summary>PT.showToast() from an extension: a short message over the chat.</summary>
        private void OnToastRequested(object sender, PocketTavern.UWP.Services.ToastRequest e)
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
            catch (Exception) { }
        }

        // ── Avatars and images ───────────────────────────────────────────────

        private static double AvatarCornerRadius(double size)
        {
            var shape = ThemeAvatarShape.Circle;
            try
            {
                var theme = App.Theme?.Current;
                if (theme != null) shape = theme.AvatarShape;
            }
            catch (Exception) { }
            switch (shape)
            {
                case ThemeAvatarShape.Square: return 0;
                case ThemeAvatarShape.RoundedSquare: return Math.Round(size * 0.22);
                default: return size / 2;
            }
        }

        private void OnAvatarLoaded(object sender, RoutedEventArgs e)
        {
            if (sender is Border border && !double.IsNaN(border.Width))
                border.CornerRadius = new CornerRadius(AvatarCornerRadius(border.Width));
        }

        private void OnMessageAvatarTapped(object sender, TappedRoutedEventArgs e)
        {
            try
            {
                var msg = (sender as FrameworkElement)?.DataContext as ChatMessage;
                var uri = GroupChatImages.AvatarUri(msg?.SenderAvatar);
                if (uri == null) return;
                e.Handled = true;
                ImageViewer.Show(uri);
            }
            catch (Exception ex)
            {
                LogError("OnMessageAvatarTapped", ex);
            }
        }

        private void OnMessageImageTapped(object sender, TappedRoutedEventArgs e)
        {
            try
            {
                var msg = (sender as FrameworkElement)?.DataContext as ChatMessage;
                var uri = GroupChatImages.LocalFileUri(msg?.ImagePath);
                if (uri == null) return;
                e.Handled = true;
                ImageViewer.Show(uri);
            }
            catch (Exception ex)
            {
                LogError("OnMessageImageTapped", ex);
            }
        }

        // ── Member chips ─────────────────────────────────────────────────────

        private void RebuildMemberChips()
        {
            MemberChipsPanel.Children.Clear();
            var group = _vm.Group;
            if (group?.Members == null) return;

            var accent = (Brush)Application.Current.Resources["AccentPrimaryBrush"];
            var secondary = (Brush)Application.Current.Resources["TextSecondaryBrush"];
            var cardBg = (Brush)Application.Current.Resources["BackgroundCardBrush"];

            foreach (var avatarKey in group.Members)
            {
                var member = _vm.GetMemberByAvatar(avatarKey);
                if (member == null) continue;
                var enabled = group.DisabledMembers == null || !group.DisabledMembers.Contains(avatarKey);

                var avatar = new Border
                {
                    Width = 22,
                    Height = 22,
                    CornerRadius = new CornerRadius(AvatarCornerRadius(22)),
                    Margin = new Thickness(0, 0, 5, 0),
                    Background = new ImageBrush
                    {
                        ImageSource = GroupChatImages.AvatarSource(avatarKey, 48),
                        Stretch = Stretch.UniformToFill
                    }
                };

                var nameBlock = new TextBlock
                {
                    Text = member.Name ?? "",
                    FontSize = 11,
                    Foreground = enabled ? accent : secondary,
                    VerticalAlignment = VerticalAlignment.Center
                };

                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(avatar);
                row.Children.Add(nameBlock);

                var chip = new Border
                {
                    Background = cardBg,
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(6, 3, 10, 3),
                    Margin = new Thickness(0, 0, 6, 0),
                    Opacity = enabled ? 1.0 : 0.5,
                    Child = row
                };
                MemberChipsPanel.Children.Add(chip);
            }
        }

        // ── Dialog helpers ───────────────────────────────────────────────────

        /// <summary>Only one ContentDialog can be open at a time; a second request is dropped.</summary>
        private async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog)
        {
            if (_dialogOpen) return ContentDialogResult.None;
            _dialogOpen = true;
            try { return await dialog.ShowAsync(); }
            finally { _dialogOpen = false; }
        }

        private static Brush ResourceBrush(string key) => (Brush)Application.Current.Resources[key];

        private static Style ResourceStyle(string key) => (Style)Application.Current.Resources[key];

        private static TextBox CreateEditorBox(string text, string placeholder, double minHeight, double maxHeight)
        {
            var box = new TextBox
            {
                Text = text ?? "",
                PlaceholderText = placeholder ?? "",
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MinHeight = minHeight,
                MaxHeight = maxHeight,
                Style = ResourceStyle("DarkTextBoxStyle")
            };
            ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
            return box;
        }

        private static TextBlock CreateHint(string text) => new TextBlock
        {
            Text = text,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = ResourceBrush("TextSecondaryBrush"),
            Margin = new Thickness(0, 0, 0, 8)
        };

        // ── Overflow menu ────────────────────────────────────────────────────

        private void MoreButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var group = _vm.Group;
                if (group == null) return;
                var flyout = new MenuFlyout();

                var editGroup = new MenuFlyoutItem { Text = "Edit Group" };
                editGroup.Click += async (s, a) =>
                {
                    try { await ShowEditGroupAsync(); }
                    catch (Exception ex) { LogError("EditGroup", ex); }
                };
                flyout.Items.Add(editGroup);

                var sceneImage = new MenuFlyoutItem
                {
                    Text = _vm.IsGeneratingImage ? "Generating Scene Image..." : "Generate Scene Image",
                    IsEnabled = !_vm.IsGeneratingImage && !_vm.IsGenerating
                };
                sceneImage.Click += async (s, a) =>
                {
                    try { await _vm.GenerateGroupSceneImageAsync(); }
                    catch (Exception ex) { LogError("GenerateSceneImage", ex); }
                };
                flyout.Items.Add(sceneImage);

                var editPrompt = new MenuFlyoutItem { Text = "Edit Prompt" };
                editPrompt.Click += async (s, a) =>
                {
                    try { await ShowPromptEditorAsync(); }
                    catch (Exception ex) { LogError("EditPrompt", ex); }
                };
                flyout.Items.Add(editPrompt);

                var worldBook = new MenuFlyoutItem { Text = "World Book" };
                worldBook.Click += async (s, a) =>
                {
                    try { await ShowWorldBookEditorAsync(); }
                    catch (Exception ex) { LogError("WorldBook", ex); }
                };
                flyout.Items.Add(worldBook);

                var history = new MenuFlyoutItem { Text = "Chat History" };
                history.Click += async (s, a) =>
                {
                    try { await ShowChatHistoryAsync(); }
                    catch (Exception ex) { LogError("ChatHistory", ex); }
                };
                flyout.Items.Add(history);

                var newChat = new MenuFlyoutItem { Text = "New Chat" };
                newChat.Click += async (s, a) =>
                {
                    try { await _vm.CreateNewChatAsync(); }
                    catch (Exception ex) { LogError("NewChat", ex); }
                };
                flyout.Items.Add(newChat);

                flyout.Items.Add(new MenuFlyoutSeparator());
                flyout.Items.Add(new MenuFlyoutItem { Text = "Chat Style", IsEnabled = false });
                AddStyleItem(flyout, "Dialogue", ChatStyle.Dialogue, group.ChatStyleValue);
                AddStyleItem(flyout, "RP (actions + dialogue)", ChatStyle.RP, group.ChatStyleValue);

                flyout.Items.Add(new MenuFlyoutSeparator());
                flyout.Items.Add(new MenuFlyoutItem { Text = "Activation Strategy", IsEnabled = false });
                AddStrategyItem(flyout, "Natural", ActivationStrategy.Natural, group.ActivationStrategyValue);
                AddStrategyItem(flyout, "List (All respond)", ActivationStrategy.List, group.ActivationStrategyValue);
                AddStrategyItem(flyout, "Pooled", ActivationStrategy.Pooled, group.ActivationStrategyValue);
                AddStrategyItem(flyout, "Manual", ActivationStrategy.Manual, group.ActivationStrategyValue);

                flyout.ShowAt(MoreButton);
            }
            catch (Exception ex)
            {
                LogError("MoreButton_Click", ex);
            }
        }

        private void AddStyleItem(MenuFlyout flyout, string label, int value, int current)
        {
            var item = new ToggleMenuFlyoutItem { Text = label, IsChecked = current == value };
            item.Click += async (s, a) =>
            {
                try { await _vm.SetChatStyleAsync(value); }
                catch (Exception ex) { LogError("SetChatStyle", ex); }
            };
            flyout.Items.Add(item);
        }

        private void AddStrategyItem(MenuFlyout flyout, string label, int value, int current)
        {
            var item = new ToggleMenuFlyoutItem { Text = label, IsChecked = current == value };
            item.Click += async (s, a) =>
            {
                try { await _vm.SetActivationStrategyAsync(value); }
                catch (Exception ex) { LogError("SetActivationStrategy", ex); }
            };
            flyout.Items.Add(item);
        }

        // ── Group prompt / world book editors ────────────────────────────────

        private async Task ShowPromptEditorAsync()
        {
            var group = _vm.Group;
            if (group == null) return;
            var box = CreateEditorBox(group.SystemPrompt,
                "e.g. This is a fantasy tavern setting. Characters should stay in a medieval tone...",
                160, 280);
            var content = new StackPanel();
            content.Children.Add(CreateHint("Injected into every generation for this group. Describe the scenario, rules, or tone."));
            content.Children.Add(box);

            var dialog = new ContentDialog
            {
                Title = "Group Prompt",
                Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                PrimaryButtonText = "Save",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                RequestedTheme = ElementTheme.Dark
            };
            if (await ShowDialogAsync(dialog) == ContentDialogResult.Primary)
                await _vm.SaveGroupPromptAsync(box.Text);
        }

        private async Task ShowWorldBookEditorAsync()
        {
            var group = _vm.Group;
            if (group == null) return;
            var box = CreateEditorBox(group.WorldBook,
                "e.g. [2026-05-25] Gulara processed the Vashenko brothers. +30 lbs.",
                200, 320);
            var content = new StackPanel();
            content.Children.Add(CreateHint("Shared lore injected into every generation — group and solo chats. Use /addlore to append entries from any chat."));
            content.Children.Add(box);

            var dialog = new ContentDialog
            {
                Title = "World Book",
                Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                PrimaryButtonText = "Save",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                RequestedTheme = ElementTheme.Dark
            };
            if (await ShowDialogAsync(dialog) == ContentDialogResult.Primary)
                await _vm.SaveWorldBookAsync(box.Text);
        }

        // ── Chat history ─────────────────────────────────────────────────────

        private async Task ShowChatHistoryAsync()
        {
            while (true)
            {
                var chats = await _vm.GetChatsAsync();
                string selected = null;
                ChatInfo pendingDelete = null;
                ContentDialog dialog = null;

                var list = new StackPanel();
                if (chats.Count == 0)
                {
                    list.Children.Add(new TextBlock
                    {
                        Text = "No chat history",
                        FontSize = 14,
                        Foreground = ResourceBrush("TextSecondaryBrush")
                    });
                }

                foreach (var chat in chats)
                {
                    var info = chat;
                    var isCurrent = info.FileName == _vm.CurrentChatFileName;

                    var text = new StackPanel();
                    text.Children.Add(new TextBlock
                    {
                        Text = FormatChatFileName(info.FileName),
                        FontSize = 14,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Foreground = ResourceBrush(isCurrent ? "AccentPrimaryBrush" : "TextPrimaryBrush")
                    });
                    if (!string.IsNullOrEmpty(info.LastMessage))
                    {
                        var last = info.LastMessage.Replace('\r', ' ').Replace('\n', ' ');
                        text.Children.Add(new TextBlock
                        {
                            Text = last.Length > 50 ? last.Substring(0, 50) + "\u2026" : last,
                            FontSize = 12,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            Foreground = ResourceBrush("TextSecondaryBrush")
                        });
                    }
                    text.Children.Add(new TextBlock
                    {
                        Text = info.MessageCount + " messages",
                        FontSize = 11,
                        Foreground = ResourceBrush("TextSecondaryBrush")
                    });

                    var open = new Button
                    {
                        Content = text,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                        Background = new SolidColorBrush(Colors.Transparent),
                        BorderThickness = new Thickness(0),
                        Padding = new Thickness(12, 8, 4, 8)
                    };
                    open.Click += (s, a) =>
                    {
                        selected = info.FileName;
                        dialog?.Hide();
                    };

                    var delete = new Button
                    {
                        Content = new TextBlock
                        {
                            Text = "\uE74D",
                            FontFamily = new FontFamily("Segoe MDL2 Assets"),
                            FontSize = 16,
                            Foreground = new SolidColorBrush(Color.FromArgb(255, 207, 102, 121))
                        },
                        Background = new SolidColorBrush(Colors.Transparent),
                        BorderThickness = new Thickness(0),
                        Padding = new Thickness(10, 8, 10, 8),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    ToolTipService.SetToolTip(delete, "Delete chat");
                    delete.Click += (s, a) =>
                    {
                        pendingDelete = info;
                        dialog?.Hide();
                    };

                    var row = new Grid();
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    Grid.SetColumn(open, 0);
                    Grid.SetColumn(delete, 1);
                    row.Children.Add(open);
                    row.Children.Add(delete);

                    list.Children.Add(new Border
                    {
                        Background = ResourceBrush(isCurrent ? "BackgroundCardBrush" : "BackgroundSurfaceBrush"),
                        BorderBrush = ResourceBrush(isCurrent ? "AccentPrimaryBrush" : "BackgroundCardBrush"),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(4),
                        Margin = new Thickness(0, 0, 0, 4),
                        Child = row
                    });
                }

                dialog = new ContentDialog
                {
                    Title = "Chat History",
                    Content = new ScrollViewer
                    {
                        Content = list,
                        MaxHeight = 400,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                    },
                    PrimaryButtonText = "New Chat",
                    CloseButtonText = "Close",
                    RequestedTheme = ElementTheme.Dark
                };

                var result = await ShowDialogAsync(dialog);
                if (result == ContentDialogResult.Primary)
                {
                    await _vm.CreateNewChatAsync();
                    return;
                }
                if (selected != null)
                {
                    await _vm.SelectChatAsync(selected);
                    return;
                }
                if (pendingDelete == null) return;

                var confirm = new ContentDialog
                {
                    Title = "Delete chat?",
                    Content = new TextBlock
                    {
                        Text = "This will permanently delete \"" + FormatChatFileName(pendingDelete.FileName) +
                               "\". This cannot be undone.",
                        TextWrapping = TextWrapping.Wrap
                    },
                    PrimaryButtonText = "Delete",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close,
                    RequestedTheme = ElementTheme.Dark
                };
                if (await ShowDialogAsync(confirm) == ContentDialogResult.Primary)
                    await _vm.DeleteChatAsync(pendingDelete.FileName);
                // Back to the list either way
            }
        }

        /// <summary>
        /// Chat files are named "{folder} - yyyy-MM-ddTHH.mm.ss" (UTC). Show the date the way
        /// Android does ("MMM d, yyyy  h:mm a"); anything else is shown as it is.
        /// </summary>
        private static string FormatChatFileName(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return "";
            if (fileName == "chat_imported") return "Imported Chat";
            try
            {
                var sep = fileName.LastIndexOf(" - ", StringComparison.Ordinal);
                if (sep < 0) return fileName;
                var stamp = fileName.Substring(sep + 3);
                var suffix = "";
                // "… (2)" marks a second chat created within the same second
                var paren = stamp.IndexOf(" (", StringComparison.Ordinal);
                if (paren > 0)
                {
                    suffix = stamp.Substring(paren);
                    stamp = stamp.Substring(0, paren);
                }
                if (DateTime.TryParseExact(stamp, "yyyy-MM-ddTHH.mm.ss", CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc))
                {
                    return utc.ToLocalTime().ToString("MMM d, yyyy  h:mm tt", CultureInfo.CurrentCulture) + suffix;
                }
                return fileName;
            }
            catch (Exception)
            {
                return fileName;
            }
        }

        // ── Edit group ───────────────────────────────────────────────────────

        private async Task ShowEditGroupAsync()
        {
            var group = _vm.Group;
            if (group == null) return;

            var characters = await _vm.GetAllCharactersAsync();
            var selected = new List<string>(group.Members ?? new List<string>());

            var nameBox = new TextBox
            {
                Header = "Group Name",
                Text = group.Name ?? "",
                Style = ResourceStyle("DarkTextBoxStyle")
            };

            var needMore = new TextBlock
            {
                FontSize = 12,
                Foreground = ResourceBrush("AccentPrimaryBrush"),
                Margin = new Thickness(0, 8, 0, 0),
                Visibility = Visibility.Collapsed
            };

            ContentDialog dialog = null;
            void Validate()
            {
                var missing = 2 - selected.Count;
                needMore.Text = "Select at least " + missing + " more";
                needMore.Visibility = missing > 0 ? Visibility.Visible : Visibility.Collapsed;
                if (dialog != null)
                    dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(nameBox.Text) && selected.Count >= 2;
            }

            var memberList = new StackPanel();
            foreach (var character in characters)
            {
                var avatarKey = !string.IsNullOrEmpty(character.Avatar) ? character.Avatar : character.Name;
                if (string.IsNullOrEmpty(avatarKey)) continue;

                var avatar = new Border
                {
                    Width = 40,
                    Height = 40,
                    CornerRadius = new CornerRadius(AvatarCornerRadius(40)),
                    Margin = new Thickness(0, 0, 12, 0),
                    Background = new ImageBrush
                    {
                        ImageSource = GroupChatImages.AvatarSource(avatarKey, 80),
                        Stretch = Stretch.UniformToFill
                    }
                };
                var rowContent = new StackPanel { Orientation = Orientation.Horizontal };
                rowContent.Children.Add(avatar);
                rowContent.Children.Add(new TextBlock
                {
                    Text = character.Name ?? avatarKey,
                    FontSize = 14,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 180
                });

                var check = new CheckBox
                {
                    Content = rowContent,
                    IsChecked = selected.Contains(avatarKey),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(0, 0, 0, 4)
                };
                check.Checked += (s, a) =>
                {
                    if (!selected.Contains(avatarKey)) selected.Add(avatarKey);
                    Validate();
                };
                check.Unchecked += (s, a) =>
                {
                    selected.Remove(avatarKey);
                    Validate();
                };
                memberList.Children.Add(check);
            }

            var content = new StackPanel();
            content.Children.Add(nameBox);
            content.Children.Add(new TextBlock
            {
                Text = "Members (at least 2)",
                FontSize = 12,
                Foreground = ResourceBrush("TextSecondaryBrush"),
                Margin = new Thickness(0, 16, 0, 8)
            });
            content.Children.Add(new ScrollViewer
            {
                Content = memberList,
                MaxHeight = 300,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            });
            content.Children.Add(needMore);

            dialog = new ContentDialog
            {
                Title = "Edit Group",
                Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                PrimaryButtonText = "Save",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                RequestedTheme = ElementTheme.Dark
            };
            nameBox.TextChanged += (s, a) => Validate();
            Validate();

            if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary) return;
            await _vm.SaveEditGroupAsync(nameBox.Text, selected);
        }

        // ── Scanlore ─────────────────────────────────────────────────────────

        private async void OnScanloreRequested(object sender, int messageCount)
        {
            try { await ShowScanloreAsync(messageCount); }
            catch (Exception ex) { LogError("OnScanloreRequested", ex); }
        }

        private async Task ShowScanloreAsync(int messageCount)
        {
            var host = new StackPanel();
            var loadingRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 16) };
            loadingRow.Children.Add(new ProgressRing
            {
                IsActive = true,
                Width = 20,
                Height = 20,
                Foreground = ResourceBrush("AccentPrimaryBrush")
            });
            loadingRow.Children.Add(new TextBlock
            {
                Text = "Scanning conversation...",
                FontSize = 14,
                Margin = new Thickness(12, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            host.Children.Add(loadingRow);

            var dialog = new ContentDialog
            {
                Title = "Scanlore Results",
                Content = new ScrollViewer
                {
                    Content = host,
                    MaxHeight = 420,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                },
                PrimaryButtonText = "Add to Book",
                IsPrimaryButtonEnabled = false,
                CloseButtonText = "Cancel",
                RequestedTheme = ElementTheme.Dark
            };

            var checks = new List<CheckBox>();
            var edits = new List<TextBox>();
            var cts = new CancellationTokenSource();

            async Task FillAsync()
            {
                try
                {
                    var scan = await _vm.RunScanloreAsync(messageCount, cts.Token);
                    if (cts.IsCancellationRequested) return;
                    host.Children.Clear();

                    if (!string.IsNullOrEmpty(scan.Error))
                    {
                        host.Children.Add(new TextBlock
                        {
                            Text = scan.Error,
                            FontSize = 14,
                            TextWrapping = TextWrapping.Wrap,
                            Foreground = new SolidColorBrush(Color.FromArgb(255, 207, 102, 121)),
                            Margin = new Thickness(0, 8, 0, 8)
                        });
                        return;
                    }
                    if (scan.Entries == null || scan.Entries.Count == 0)
                    {
                        host.Children.Add(new TextBlock
                        {
                            Text = "Nothing notable found in recent messages.",
                            FontSize = 14,
                            TextWrapping = TextWrapping.Wrap,
                            Margin = new Thickness(0, 8, 0, 8)
                        });
                        return;
                    }

                    host.Children.Add(CreateHint("Uncheck or edit entries before adding to World Book."));
                    foreach (var entry in scan.Entries)
                    {
                        var check = new CheckBox
                        {
                            IsChecked = true,
                            MinWidth = 32,
                            VerticalAlignment = VerticalAlignment.Top
                        };
                        var edit = new TextBox
                        {
                            Text = entry,
                            FontSize = 13,
                            AcceptsReturn = true,
                            TextWrapping = TextWrapping.Wrap,
                            MaxHeight = 96,
                            Style = ResourceStyle("DarkTextBoxStyle")
                        };
                        var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        Grid.SetColumn(check, 0);
                        Grid.SetColumn(edit, 1);
                        row.Children.Add(check);
                        row.Children.Add(edit);
                        host.Children.Add(row);
                        checks.Add(check);
                        edits.Add(edit);
                    }
                    dialog.IsPrimaryButtonEnabled = true;
                }
                catch (Exception ex)
                {
                    LogError("Scanlore", ex);
                    try
                    {
                        host.Children.Clear();
                        host.Children.Add(new TextBlock
                        {
                            Text = "Scan failed: " + ex.Message,
                            TextWrapping = TextWrapping.Wrap
                        });
                    }
                    catch (Exception) { }
                }
            }

            var fillTask = FillAsync();
            var result = await ShowDialogAsync(dialog);
            cts.Cancel();
            await fillTask;
            cts.Dispose();

            if (result != ContentDialogResult.Primary) return;
            var chosen = new List<string>();
            for (int i = 0; i < edits.Count; i++)
            {
                if (checks[i].IsChecked != true) continue;
                var text = (edits[i].Text ?? "").Trim();
                if (text.Length > 0) chosen.Add(text);
            }
            await _vm.ConfirmScanloreAsync(chosen);
        }

        // ── Message actions ──────────────────────────────────────────────────

        private void OnMessageRightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            try
            {
                var anchor = sender as FrameworkElement;
                var msg = anchor?.DataContext as ChatMessage;
                if (msg == null || _vm.IsStreamingMessage(msg)) return;
                e.Handled = true;

                var errorBrush = new SolidColorBrush(Color.FromArgb(255, 207, 102, 121));
                var flyout = new MenuFlyout();

                var edit = new MenuFlyoutItem { Text = "Edit Message" };
                edit.Click += async (s, a) =>
                {
                    try { await ShowEditMessageAsync(msg); }
                    catch (Exception ex) { LogError("EditMessage", ex); }
                };
                flyout.Items.Add(edit);

                var delete = new MenuFlyoutItem { Text = "Delete Message", Foreground = errorBrush };
                delete.Click += async (s, a) =>
                {
                    try { await _vm.DeleteMessageAsync(msg); }
                    catch (Exception ex) { LogError("DeleteMessage", ex); }
                };
                flyout.Items.Add(delete);

                var deleteFromHere = new MenuFlyoutItem { Text = "Delete From Here", Foreground = errorBrush };
                deleteFromHere.Click += async (s, a) =>
                {
                    try { await _vm.DeleteMessagesFromAsync(msg); }
                    catch (Exception ex) { LogError("DeleteFromHere", ex); }
                };
                flyout.Items.Add(deleteFromHere);

                if (_vm.IsLastAiMessage(msg))
                {
                    var regenerate = new MenuFlyoutItem
                    {
                        Text = "Regenerate",
                        Foreground = ResourceBrush("AccentPrimaryBrush"),
                        IsEnabled = !_vm.IsGenerating
                    };
                    regenerate.Click += async (s, a) =>
                    {
                        try { await _vm.RegenerateLastResponseAsync(); }
                        catch (Exception ex) { LogError("Regenerate", ex); }
                    };
                    flyout.Items.Add(regenerate);
                }

                flyout.ShowAt(anchor, e.GetPosition(anchor));
            }
            catch (Exception ex)
            {
                LogError("OnMessageRightTapped", ex);
            }
        }

        private async Task ShowEditMessageAsync(ChatMessage msg)
        {
            var box = CreateEditorBox(msg.Content, "", 100, 260);
            var dialog = new ContentDialog
            {
                Title = "Edit Message",
                Content = new ScrollViewer { Content = box, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                PrimaryButtonText = "Save",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                RequestedTheme = ElementTheme.Dark
            };
            if (await ShowDialogAsync(dialog) == ContentDialogResult.Primary)
                await _vm.SaveEditedMessageAsync(msg, box.Text);
        }

        // ── Group settings (members on/off, generation mode) ─────────────────

        private async void SettingsButton_Click(object sender, RoutedEventArgs e)
        {
            try { await ShowGroupSettingsAsync(); }
            catch (Exception ex) { LogError("SettingsButton_Click", ex); }
        }

        private async Task ShowGroupSettingsAsync()
        {
            if (_vm.Group == null) return;
            var g = _vm.Group;
            var sec = ResourceBrush("TextSecondaryBrush");
            var errorBrush = new SolidColorBrush(Color.FromArgb(255, 207, 102, 121));

            TextBlock SectionLabel(string text) => new TextBlock
            {
                Text = text, FontWeight = FontWeights.SemiBold, FontSize = 12,
                Foreground = sec, Margin = new Thickness(0, 10, 0, 4)
            };

            // System prompt
            var promptBox = new TextBox
            {
                Text = g.SystemPrompt ?? "",
                PlaceholderText = "Group system prompt (optional)...",
                TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
                Height = 90, Margin = new Thickness(0, 0, 0, 2)
            };

            // Chat style
            var dialogueRb = new RadioButton { Content = "Dialogue", GroupName = "GS_Style",
                IsChecked = g.ChatStyleValue == ChatStyle.Dialogue };
            var rpRb = new RadioButton { Content = "Roleplay (RP)", GroupName = "GS_Style",
                IsChecked = g.ChatStyleValue == ChatStyle.RP, Margin = new Thickness(0, 2, 0, 0) };

            // Activation strategy (the stored values are not in list order: Manual = 2, Pooled = 3)
            var stratCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            stratCombo.Items.Add(new ComboBoxItem { Content = "Natural",  Tag = ActivationStrategy.Natural });
            stratCombo.Items.Add(new ComboBoxItem { Content = "List (all respond)", Tag = ActivationStrategy.List });
            stratCombo.Items.Add(new ComboBoxItem { Content = "Pooled (random)", Tag = ActivationStrategy.Pooled });
            stratCombo.Items.Add(new ComboBoxItem { Content = "Manual", Tag = ActivationStrategy.Manual });
            stratCombo.SelectedIndex = 0;
            for (int i = 0; i < stratCombo.Items.Count; i++)
            {
                if (stratCombo.Items[i] is ComboBoxItem item && item.Tag is int tag && tag == g.ActivationStrategyValue)
                {
                    stratCombo.SelectedIndex = i;
                    break;
                }
            }

            // Generation mode
            var genCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            genCombo.Items.Add(new ComboBoxItem { Content = "Swap (replace last AI msg)", Tag = GenerationMode.Swap });
            genCombo.Items.Add(new ComboBoxItem { Content = "Append (add new msg)", Tag = GenerationMode.Append });
            genCombo.SelectedIndex = g.GenerationModeValue == GenerationMode.Append ? 1 : 0;

            // Self-responses
            var selfCb = new CheckBox { Content = "Allow characters to respond to themselves",
                IsChecked = g.AllowSelfResponses };

            // Member enable/disable
            var memberPanel = new StackPanel();
            var memberChecks = new Dictionary<string, CheckBox>();
            foreach (var avatar in g.Members)
            {
                if (avatar == null || memberChecks.ContainsKey(avatar)) continue;
                var memberChar = _vm.GetMemberByAvatar(avatar);
                var name = memberChar?.Name ?? avatar;
                var cb = new CheckBox
                {
                    Content = name, Tag = avatar,
                    IsChecked = !g.DisabledMembers.Contains(avatar),
                    Margin = new Thickness(0, 2, 0, 0)
                };
                memberChecks[avatar] = cb;
                memberPanel.Children.Add(cb);
            }

            // Delete chat
            var deleteBtn = new Button
            {
                Content = "Delete current chat",
                Background = errorBrush,
                Foreground = new SolidColorBrush(Colors.White),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 8, 0, 0)
            };
            bool deleteRequested = false;

            var scroll = new ScrollViewer { MaxHeight = 500, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var content = new StackPanel();
            content.Children.Add(SectionLabel("System Prompt"));
            content.Children.Add(promptBox);
            content.Children.Add(SectionLabel("Chat Style"));
            content.Children.Add(dialogueRb);
            content.Children.Add(rpRb);
            content.Children.Add(SectionLabel("Activation Strategy"));
            content.Children.Add(stratCombo);
            content.Children.Add(SectionLabel("Generation Mode"));
            content.Children.Add(genCombo);
            content.Children.Add(SectionLabel("Members"));
            content.Children.Add(memberPanel);
            content.Children.Add(selfCb);
            content.Children.Add(deleteBtn);
            scroll.Content = content;

            var dialog = new ContentDialog
            {
                Title = "Group Settings", Content = scroll,
                PrimaryButtonText = "Save", CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary, RequestedTheme = ElementTheme.Dark
            };
            deleteBtn.Click += (s, _) => { deleteRequested = true; dialog.Hide(); };

            var result = await ShowDialogAsync(dialog);

            if (deleteRequested)
            {
                var confirm = new ContentDialog
                {
                    Title = "Delete chat?",
                    Content = "This will delete the current chat history. This cannot be undone.",
                    PrimaryButtonText = "Delete", CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close, RequestedTheme = ElementTheme.Dark
                };
                if (await ShowDialogAsync(confirm) == ContentDialogResult.Primary)
                    await _vm.DeleteCurrentChatAsync();
                return;
            }

            if (result != ContentDialogResult.Primary) return;

            var chatStyle = rpRb.IsChecked == true ? ChatStyle.RP : ChatStyle.Dialogue;
            var strategy = (stratCombo.SelectedItem as ComboBoxItem)?.Tag is int selectedStrategy
                ? selectedStrategy : ActivationStrategy.Natural;
            var genMode = genCombo.SelectedIndex == 1 ? GenerationMode.Append : GenerationMode.Swap;
            var allowSelf = selfCb.IsChecked == true;
            var disabled = memberChecks.Where(kv => kv.Value.IsChecked != true)
                                       .Select(kv => kv.Key).ToList();
            await _vm.SaveGroupSettingsAsync(promptBox.Text, chatStyle, strategy, genMode, allowSelf, disabled);
        }

        // ── Input ────────────────────────────────────────────────────────────

        private void InputBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_syncingInput) _vm.InputText = InputBox.Text;
            UpdateInputState();
        }

        private async void InputBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            try
            {
                if (e.Key != Windows.System.VirtualKey.Enter) return;
                e.Handled = true;
                await SendAsync();
            }
            catch (Exception ex)
            {
                LogError("InputBox_KeyDown", ex);
            }
        }

        private async void SendButton_Click(object sender, RoutedEventArgs e)
        {
            try { await SendAsync(); }
            catch (Exception ex) { LogError("SendButton_Click", ex); }
        }

        private async Task SendAsync()
        {
            if (_vm.IsGenerating) return;
            _vm.InputText = InputBox.Text;
            // The view model clears InputText when it accepts the message; the box follows it.
            await _vm.SendMessageAsync();
        }

        private async void GenerateFirstMsgButton_Click(object sender, RoutedEventArgs e)
        {
            try { await _vm.GenerateFirstMessageAsync(); }
            catch (Exception ex) { LogError("GenerateFirstMsgButton_Click", ex); }
        }

        private void StopButton_Click(object sender, RoutedEventArgs e)
        {
            try { _vm.StopGeneration(); }
            catch (Exception ex) { LogError("StopButton_Click", ex); }
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack) Frame.GoBack();
        }
    }
}
