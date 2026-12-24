using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.UI;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using Windows.UI.Xaml.Shapes;
using PocketTavern.UWP.Models;
using PocketTavern.UWP.Services;
using PocketTavern.UWP.ViewModels;

namespace PocketTavern.UWP.Views
{
    public sealed partial class GroupsPage : Page
    {
        private readonly GroupsViewModel _vm = new GroupsViewModel();
        private bool _dialogOpen;

        public GroupsPage() { InitializeComponent(); }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            try { await ReloadAsync(); }
            catch (Exception ex) { DebugLogger.LogError("GroupsPage", "Load failed", ex); }
        }

        private async Task ReloadAsync()
        {
            LoadingRing.IsActive = _vm.Groups.Count == 0;
            await _vm.LoadAsync();
            LoadingRing.IsActive = false;
            RebuildList();
            await ShowErrorIfAnyAsync();
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack) Frame.GoBack();
        }

        private async void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            try { await ReloadAsync(); }
            catch (Exception ex) { DebugLogger.LogError("GroupsPage", "Refresh failed", ex); }
        }

        // ── Create group dialog ──────────────────────────────────────────────

        private async void NewGroupButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_dialogOpen) return;

                var textSec = Res("TextSecondaryBrush");
                var nameBox = new TextBox
                {
                    Header = "Group Name",
                    Margin = new Thickness(0, 0, 0, 12)
                };

                var checkPanel = new StackPanel();
                var checkBoxes = new List<CheckBox>();
                foreach (var ch in _vm.AllCharacters)
                {
                    var row = new StackPanel { Orientation = Orientation.Horizontal };
                    row.Children.Add(BuildAvatar(ch, 28, new Thickness(0, 0, 8, 0)));
                    row.Children.Add(new TextBlock
                    {
                        Text = ch.Name ?? "",
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxWidth = 180
                    });
                    var cb = new CheckBox { Content = row, Tag = ch, Margin = new Thickness(0, 0, 0, 2) };
                    checkBoxes.Add(cb);
                    checkPanel.Children.Add(cb);
                }

                var content = new StackPanel();
                content.Children.Add(nameBox);
                content.Children.Add(new TextBlock
                {
                    Text = "Select Members (at least 2)",
                    FontSize = 13,
                    Foreground = textSec,
                    Margin = new Thickness(0, 0, 0, 6)
                });
                if (checkBoxes.Count == 0)
                {
                    content.Children.Add(new TextBlock
                    {
                        Text = "No characters yet. Create or import some first.",
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = textSec
                    });
                }
                content.Children.Add(new ScrollViewer
                {
                    MaxHeight = 240,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Content = checkPanel
                });

                var dialog = new ContentDialog
                {
                    Title = "Create Group",
                    Content = content,
                    PrimaryButtonText = "Create",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary,
                    IsPrimaryButtonEnabled = false,
                    RequestedTheme = ElementTheme.Dark
                };

                // Create is available once there is a name and two members, as on Android
                Action refresh = () =>
                {
                    dialog.IsPrimaryButtonEnabled =
                        !string.IsNullOrWhiteSpace(nameBox.Text)
                        && checkBoxes.Count(cb => cb.IsChecked == true) >= 2;
                };
                nameBox.TextChanged += (s, a) => refresh();
                foreach (var cb in checkBoxes)
                {
                    cb.Checked += (s, a) => refresh();
                    cb.Unchecked += (s, a) => refresh();
                }

                ContentDialogResult result;
                _dialogOpen = true;
                try { result = await dialog.ShowAsync(); }
                finally { _dialogOpen = false; }
                if (result != ContentDialogResult.Primary) return;

                var selected = checkBoxes
                    .Where(cb => cb.IsChecked == true)
                    .Select(cb => ((Character)cb.Tag).Avatar)
                    .Where(a => !string.IsNullOrEmpty(a))
                    .ToList();

                _vm.CreateGroup(nameBox.Text, selected);
                RebuildList();
                await ShowErrorIfAnyAsync();
            }
            catch (Exception ex)
            {
                await ShowMessageAsync("Error", ex.Message);
            }
        }

        // ── List ─────────────────────────────────────────────────────────────

        private void RebuildList()
        {
            GroupListPanel.Children.Clear();
            EmptyState.Visibility = _vm.Groups.Count == 0 && !_vm.IsLoading
                ? Visibility.Visible : Visibility.Collapsed;

            var cardBg  = Res("BackgroundCardBrush");
            var textPri = Res("TextPrimaryBrush");
            var textSec = Res("TextSecondaryBrush");
            var accent  = Res("AccentPrimaryBrush");

            foreach (var group in _vm.Groups)
            {
                var card = new Border
                {
                    Background = cardBg,
                    BorderBrush = accent,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(16, 14, 8, 14),
                    Tag = group
                };

                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                // Up to three member pictures, overlapping
                var members = (group.Members ?? new List<string>()).Take(3).ToList();
                var stack = new Grid
                {
                    Width = members.Count == 0 ? 0 : 32 + (members.Count - 1) * 20,
                    Height = 32,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, members.Count == 0 ? 0 : 16, 0)
                };
                for (int i = 0; i < members.Count; i++)
                {
                    var avatar = BuildAvatar(_vm.FindMember(members[i]), 32, new Thickness(i * 20, 0, 0, 0));
                    avatar.HorizontalAlignment = HorizontalAlignment.Left;
                    stack.Children.Add(avatar);
                }
                row.Children.Add(stack);

                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                info.Children.Add(new TextBlock
                {
                    Text = group.Name ?? "",
                    FontSize = 16,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = textPri,
                    MaxLines = 1,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                info.Children.Add(new TextBlock
                {
                    Text = _vm.MemberSummary(group),
                    FontSize = 12,
                    Foreground = textSec
                });
                Grid.SetColumn(info, 1);
                row.Children.Add(info);

                if (group.Favorite)
                {
                    var fav = new TextBlock
                    {
                        Text = "\uE902",
                        FontFamily = new FontFamily("Segoe MDL2 Assets"),
                        FontSize = 18,
                        Foreground = accent,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(8, 0, 4, 0)
                    };
                    Grid.SetColumn(fav, 2);
                    row.Children.Add(fav);
                }

                var delBtn = new Button
                {
                    Background = new SolidColorBrush(Colors.Transparent),
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(10, 6, 10, 6),
                    VerticalAlignment = VerticalAlignment.Center,
                    Tag = group,
                    Content = new TextBlock
                    {
                        Text = "\uE74D",
                        FontFamily = new FontFamily("Segoe MDL2 Assets"),
                        FontSize = 16,
                        Foreground = new SolidColorBrush(Color.FromArgb(255, 207, 102, 121))
                    }
                };
                delBtn.Click += DeleteButton_Click;
                Grid.SetColumn(delBtn, 3);
                row.Children.Add(delBtn);

                card.Child = row;
                card.Tapped += GroupCard_Tapped;
                card.Holding += GroupCard_Holding;
                GroupListPanel.Children.Add(card);
            }
        }

        private void GroupCard_Tapped(object sender, TappedRoutedEventArgs e)
        {
            // The delete button sits inside the card
            if (e.OriginalSource is DependencyObject source && IsInsideButton(source, sender as DependencyObject)) return;
            if ((sender as FrameworkElement)?.Tag is Group group)
                App.Navigation.NavigateToGroupChat(group.Id);
        }

        private static bool IsInsideButton(DependencyObject source, DependencyObject stopAt)
        {
            var current = source;
            while (current != null && current != stopAt)
            {
                if (current is Button) return true;
                current = VisualTreeHelper.GetParent(current);
            }
            return false;
        }

        private async void GroupCard_Holding(object sender, HoldingRoutedEventArgs e)
        {
            try
            {
                if (e.HoldingState != Windows.UI.Input.HoldingState.Started) return;
                e.Handled = true;
                if ((sender as FrameworkElement)?.Tag is Group group)
                    await ConfirmDeleteAsync(group);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("GroupsPage", "Delete failed", ex);
            }
        }

        private async void DeleteButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if ((sender as FrameworkElement)?.Tag is Group group)
                    await ConfirmDeleteAsync(group);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("GroupsPage", "Delete failed", ex);
            }
        }

        private async Task ConfirmDeleteAsync(Group group)
        {
            if (_dialogOpen) return;
            var confirm = new ContentDialog
            {
                Title = "Delete Group",
                Content = "Delete \"" + group.Name + "\"? This cannot be undone.",
                PrimaryButtonText = "Delete",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
                RequestedTheme = ElementTheme.Dark
            };
            ContentDialogResult result;
            _dialogOpen = true;
            try { result = await confirm.ShowAsync(); }
            finally { _dialogOpen = false; }
            if (result != ContentDialogResult.Primary) return;

            _vm.DeleteGroup(group);
            RebuildList();
        }

        // ── Helpers ──────────────────────────────────────────────────────────

        private static SolidColorBrush Res(string key)
            => (SolidColorBrush)Application.Current.Resources[key];

        /// <summary>Round picture of a character, or its initial when it has none.</summary>
        private static Grid BuildAvatar(Character character, double size, Thickness margin)
        {
            var holder = new Grid { Width = size, Height = size, Margin = margin };
            holder.Children.Add(new Ellipse
            {
                Width = size,
                Height = size,
                Fill = Res("BackgroundSurfaceBrush"),
                Stroke = Res("BackgroundDeepBrush"),
                StrokeThickness = 2
            });

            var key = character?.Avatar;
            bool shown = false;
            if (!string.IsNullOrEmpty(key) && App.Characters.AvatarExists(key))
            {
                try
                {
                    var image = new BitmapImage
                    {
                        CreateOptions = BitmapCreateOptions.IgnoreImageCache,
                        DecodePixelWidth = 64,
                        UriSource = new Uri(App.Characters.GetAvatarPath(key))
                    };
                    holder.Children.Add(new Ellipse
                    {
                        Width = size - 4,
                        Height = size - 4,
                        Fill = new ImageBrush { ImageSource = image, Stretch = Stretch.UniformToFill }
                    });
                    shown = true;
                }
                catch { }
            }
            if (!shown)
            {
                var name = character?.Name;
                holder.Children.Add(new TextBlock
                {
                    Text = !string.IsNullOrEmpty(name) ? name.Substring(0, 1).ToUpper() : "?",
                    FontSize = size * 0.45,
                    FontWeight = FontWeights.Bold,
                    Foreground = Res("AccentSecondaryBrush"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            return holder;
        }

        private async Task ShowErrorIfAnyAsync()
        {
            var error = _vm.Error;
            if (string.IsNullOrEmpty(error)) return;
            _vm.ClearError();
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
