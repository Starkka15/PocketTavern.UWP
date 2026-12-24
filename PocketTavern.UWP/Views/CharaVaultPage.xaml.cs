using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Windows.System;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;
using PocketTavern.UWP.Services;
using PocketTavern.UWP.ViewModels;

namespace PocketTavern.UWP.Views
{
    /// <summary>One row of the tag selector.</summary>
    public sealed class CharaVaultTagChoice
    {
        public string Tag { get; set; }
        public string Label { get; set; }
        public bool IsSelected { get; set; }
    }

    /// <summary>
    /// CharaVault browser: character cards, lorebooks and the user's own uploads from
    /// charavault.net or a self-hosted server.
    /// </summary>
    public sealed partial class CharaVaultPage : Page
    {
        private readonly CharaVaultViewModel _vm = new CharaVaultViewModel();
        private bool _dialogOpen;
        private string _info;

        public CharaVaultPage()
        {
            this.InitializeComponent();
            CardsList.ItemsSource = _vm.Cards;
            LorebooksList.ItemsSource = _vm.Lorebooks;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            try
            {
                base.OnNavigatedTo(e);
                _vm.Changed += OnVmChanged;
                Refresh();
                await _vm.LoadAsync();
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("CharaVault", "Page load failed", ex);
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            _vm.Changed -= OnVmChanged;
        }

        private void OnVmChanged(object sender, EventArgs e) => Refresh();

        // ── Drawing ─────────────────────────────────────────────────────────────

        private static Brush Res(string key) => (Brush)Application.Current.Resources[key];

        private static Visibility Vis(bool show) => show ? Visibility.Visible : Visibility.Collapsed;

        private static string TypeName(CharaVaultContentType type)
        {
            switch (type)
            {
                case CharaVaultContentType.Lorebooks: return "Lorebooks";
                case CharaVaultContentType.MyUploads: return "My Uploads";
                default: return "Character Cards";
            }
        }

        private void Refresh()
        {
            var type = _vm.ContentType;
            var configured = _vm.IsServerConfigured;
            var empty = _vm.IsEmpty;

            ContentTypeText.Text = TypeName(type);
            string count = null;
            if (type == CharaVaultContentType.Characters && _vm.TotalCards.HasValue)
                count = _vm.TotalCards.Value + " cards";
            else if (type == CharaVaultContentType.Lorebooks && _vm.TotalLorebooks.HasValue)
                count = _vm.TotalLorebooks.Value + " lorebooks";
            else if (type == CharaVaultContentType.MyUploads && _vm.TotalCount > 0)
                count = _vm.TotalCount + " uploaded";
            CountText.Text = count ?? "";
            CountText.Visibility = Vis(count != null);

            LoginButton.Visibility = Vis(_vm.IsNetMode && !_vm.IsLoggedIn);
            AccountButton.Visibility = Vis(_vm.IsNetMode && _vm.IsLoggedIn);

            NotConfiguredPanel.Visibility = Vis(!configured);
            SearchRow.Visibility = Vis(configured && type != CharaVaultContentType.MyUploads);
            SearchBox.PlaceholderText = type == CharaVaultContentType.Lorebooks ? "Search lorebooks..." : "Search cards...";

            var tags = _vm.SelectedTags;
            TagCountText.Text = tags.Count.ToString();
            TagCountText.Visibility = Vis(tags.Count > 0);
            TagsRow.Visibility = Vis(configured && tags.Count > 0 && type != CharaVaultContentType.MyUploads);
            SelectedTagsText.Text = tags.Count > 0 ? "Tags: " + string.Join(", ", tags) : "";

            LoadingRing.IsActive = configured && _vm.IsLoading;
            EmptyText.Text = type == CharaVaultContentType.Lorebooks ? "No lorebooks found"
                : type == CharaVaultContentType.MyUploads ? "No uploads yet"
                : "No cards found";
            EmptyText.Visibility = Vis(configured && empty && !_vm.IsLoading);
            CardsList.Visibility = Vis(configured && !empty && type != CharaVaultContentType.Lorebooks);
            LorebooksList.Visibility = Vis(configured && !empty && type == CharaVaultContentType.Lorebooks);

            var status = _vm.Error ?? _info;
            if (string.IsNullOrEmpty(status) && configured && !empty && _vm.TotalPages <= 1)
                status = _vm.TotalCount + " results";
            StatusText.Text = status ?? "";
            StatusText.Visibility = Vis(!string.IsNullOrEmpty(status));

            var busy = _vm.IsLoading || _vm.IsLoadingMore;
            PagerRow.Visibility = Vis(configured && _vm.TotalPages > 1);
            PageButton.Content = "Page " + _vm.CurrentPage + " of " + _vm.TotalPages + "  ·  " + _vm.TotalCount + " results";
            PrevPageButton.IsEnabled = !busy && _vm.CurrentPage > 1;
            NextPageButton.IsEnabled = !busy && _vm.CurrentPage < _vm.TotalPages;
            LoadMoreButton.Visibility = Vis(_vm.HasMore && !empty);
            LoadMoreButton.IsEnabled = !busy;
            LoadMoreButton.Content = _vm.IsLoadingMore ? "Loading..." : "Load More";
        }

        private void SetInfo(string text)
        {
            _info = text;
            Refresh();
        }

        // Runs a handler body; nothing thrown in it escapes an async void handler.
        private async Task Guard(Func<Task> work)
        {
            try
            {
                await work();
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("CharaVault", "Action failed", ex);
                try { SetInfo(ex.Message); } catch { }
            }
        }

        private async Task<ContentDialogResult> ShowAsync(ContentDialog dialog)
        {
            if (_dialogOpen) return ContentDialogResult.None;
            _dialogOpen = true;
            try
            {
                dialog.RequestedTheme = ElementTheme.Dark;
                return await dialog.ShowAsync();
            }
            finally
            {
                _dialogOpen = false;
            }
        }

        private Task ShowMessageAsync(string title, string message)
        {
            return ShowAsync(new ContentDialog
            {
                Title = title,
                Content = new TextBlock { Text = message ?? "", TextWrapping = TextWrapping.Wrap },
                CloseButtonText = "OK"
            });
        }

        private static TextBlock Label(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 12,
                Foreground = Res("TextSecondaryBrush"),
                Margin = new Thickness(0, 10, 0, 4)
            };
        }

        private static TextBlock Body(string text)
        {
            return new TextBlock
            {
                Text = text ?? "",
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                Foreground = Res("TextPrimaryBrush")
            };
        }

        private static string Take(string text, int max)
        {
            if (string.IsNullOrEmpty(text)) return "";
            return text.Length > max ? text.Substring(0, max) + "..." : text;
        }

        // ── Header ──────────────────────────────────────────────────────────────

        private void OnBackClick(object sender, RoutedEventArgs e)
            => App.Navigation.GoBack();

        private void OnContentTypeClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var flyout = new MenuFlyout();
                AddTypeItem(flyout, CharaVaultContentType.Characters);
                AddTypeItem(flyout, CharaVaultContentType.Lorebooks);
                // My Uploads needs a charavault.net login.
                if (_vm.CanShowMyUploads) AddTypeItem(flyout, CharaVaultContentType.MyUploads);
                flyout.ShowAt(ContentTypeButton);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("CharaVault", "Content type menu failed", ex);
            }
        }

        private void AddTypeItem(MenuFlyout flyout, CharaVaultContentType type)
        {
            var item = new ToggleMenuFlyoutItem
            {
                Text = TypeName(type),
                IsChecked = _vm.ContentType == type,
                Tag = type
            };
            item.Click += OnContentTypeChosen;
            flyout.Items.Add(item);
        }

        private async void OnContentTypeChosen(object sender, RoutedEventArgs e)
        {
            await Guard(async () =>
            {
                if (!((sender as FrameworkElement)?.Tag is CharaVaultContentType type)) return;
                _info = null;
                SearchBox.Text = "";
                await _vm.SetContentTypeAsync(type);
            });
        }

        private void OnFilterClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var flyout = new MenuFlyout();
                flyout.Items.Add(new MenuFlyoutItem { Text = "Content Filter", IsEnabled = false });
                AddFilterItem(flyout, CharaVaultNsfwFilter.All, "All");
                AddFilterItem(flyout, CharaVaultNsfwFilter.SfwOnly, "SFW Only");
                AddFilterItem(flyout, CharaVaultNsfwFilter.NsfwOnly, "NSFW Only");
                flyout.ShowAt(FilterButton);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("CharaVault", "Filter menu failed", ex);
            }
        }

        private void AddFilterItem(MenuFlyout flyout, CharaVaultNsfwFilter filter, string text)
        {
            var item = new ToggleMenuFlyoutItem
            {
                Text = text,
                IsChecked = _vm.NsfwFilter == filter,
                Tag = filter
            };
            item.Click += OnFilterChosen;
            flyout.Items.Add(item);
        }

        private async void OnFilterChosen(object sender, RoutedEventArgs e)
        {
            await Guard(async () =>
            {
                if (!((sender as FrameworkElement)?.Tag is CharaVaultNsfwFilter filter)) return;
                _info = null;
                await _vm.SetNsfwFilterAsync(filter);
            });
        }

        // ── Search, tags, paging ────────────────────────────────────────────────

        private async void OnSearchClick(object sender, RoutedEventArgs e)
        {
            await Guard(() =>
            {
                _info = null;
                return _vm.SearchAsync(SearchBox.Text);
            });
        }

        private async void OnSearchKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            await Guard(() =>
            {
                _info = null;
                return _vm.SearchAsync(SearchBox.Text);
            });
        }

        private async void OnClearTagsClick(object sender, RoutedEventArgs e)
        {
            await Guard(() => _vm.SetTagsAsync(new string[0]));
        }

        private async void OnTagsClick(object sender, RoutedEventArgs e)
        {
            await Guard(async () =>
            {
                var selected = new List<string>(_vm.SelectedTags);
                var all = new List<CharaVaultTagChoice>();
                foreach (var t in _vm.AvailableTags)
                {
                    if (string.IsNullOrEmpty(t.Tag)) continue;
                    all.Add(new CharaVaultTagChoice
                    {
                        Tag = t.Tag,
                        Label = t.Tag + " (" + t.Count + ")",
                        IsSelected = selected.Contains(t.Tag)
                    });
                }
                // A selected tag the server no longer lists can still be cleared here.
                foreach (var s in selected)
                {
                    bool known = false;
                    foreach (var c in all) if (c.Tag == s) { known = true; break; }
                    if (!known) all.Insert(0, new CharaVaultTagChoice { Tag = s, Label = s, IsSelected = true });
                }

                var searchBox = new TextBox
                {
                    PlaceholderText = "Search tags",
                    Style = (Style)Application.Current.Resources["DarkTextBoxStyle"],
                    Margin = new Thickness(0, 0, 0, 8)
                };
                var list = new ListView
                {
                    SelectionMode = ListViewSelectionMode.None,
                    ItemTemplate = (DataTemplate)Resources["TagChoiceTemplate"],
                    Height = 300
                };
                var none = new TextBlock
                {
                    Text = "No tags found",
                    Foreground = Res("TextSecondaryBrush"),
                    Visibility = Visibility.Collapsed
                };

                Action fill = () =>
                {
                    var q = (searchBox.Text ?? "").Trim();
                    var shown = new List<CharaVaultTagChoice>();
                    foreach (var c in all)
                    {
                        if (q.Length == 0 || c.Tag.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                            shown.Add(c);
                    }
                    list.ItemsSource = shown;
                    none.Visibility = Vis(shown.Count == 0);
                };
                searchBox.TextChanged += (s, a) =>
                {
                    try { fill(); } catch { }
                };
                fill();

                var panel = new StackPanel { MinWidth = 260 };
                panel.Children.Add(searchBox);
                panel.Children.Add(none);
                panel.Children.Add(list);

                var dialog = new ContentDialog
                {
                    Title = "Select Tags",
                    Content = panel,
                    PrimaryButtonText = "Done",
                    SecondaryButtonText = "Clear All",
                    DefaultButton = ContentDialogButton.Primary
                };
                var result = await ShowAsync(dialog);

                var chosen = new List<string>();
                if (result != ContentDialogResult.Secondary)
                {
                    foreach (var c in all) if (c.IsSelected) chosen.Add(c.Tag);
                }

                bool same = chosen.Count == selected.Count;
                if (same)
                {
                    foreach (var c in chosen) if (!selected.Contains(c)) { same = false; break; }
                }
                if (!same)
                {
                    _info = null;
                    await _vm.SetTagsAsync(chosen);
                }
            });
        }

        private async void OnPrevPageClick(object sender, RoutedEventArgs e)
        {
            await Guard(() => _vm.GoToPageAsync(_vm.CurrentPage - 1));
        }

        private async void OnNextPageClick(object sender, RoutedEventArgs e)
        {
            await Guard(() => _vm.GoToPageAsync(_vm.CurrentPage + 1));
        }

        private async void OnLoadMoreClick(object sender, RoutedEventArgs e)
        {
            await Guard(() => _vm.LoadMoreAsync());
        }

        private async void OnPageJumpClick(object sender, RoutedEventArgs e)
        {
            await Guard(async () =>
            {
                var scope = new InputScope();
                scope.Names.Add(new InputScopeName(InputScopeNameValue.Number));
                var box = new TextBox
                {
                    Header = "Page number (1-" + _vm.TotalPages + ")",
                    Text = _vm.CurrentPage.ToString(),
                    InputScope = scope,
                    Style = (Style)Application.Current.Resources["DarkTextBoxStyle"]
                };
                var dialog = new ContentDialog
                {
                    Title = "Go to Page",
                    Content = box,
                    PrimaryButtonText = "Go",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary
                };
                if (await ShowAsync(dialog) != ContentDialogResult.Primary) return;
                if (int.TryParse((box.Text ?? "").Trim(), out var page) && page >= 1 && page <= _vm.TotalPages)
                    await _vm.GoToPageAsync(page);
            });
        }

        // ── Card preview and import ─────────────────────────────────────────────

        private async void OnCardClicked(object sender, ItemClickEventArgs e)
        {
            await Guard(async () =>
            {
                if (!(e.ClickedItem is CharaVaultCardItem item) || _dialogOpen) return;

                LoadingRing.IsActive = true;
                CharaVaultCardItem card;
                try { card = await _vm.GetCardDetailsAsync(item); }
                finally { LoadingRing.IsActive = _vm.IsLoading; }

                var panel = new StackPanel { MinWidth = 260 };
                if (card.AvatarImage != null)
                {
                    panel.Children.Add(new Image
                    {
                        Source = card.AvatarImage,
                        Width = 112,
                        Stretch = Stretch.Uniform,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(0, 0, 0, 8)
                    });
                }
                if (card.Nsfw)
                {
                    panel.Children.Add(new TextBlock
                    {
                        Text = "NSFW",
                        FontSize = 11,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = Res("AccentPrimaryBrush"),
                        HorizontalAlignment = HorizontalAlignment.Center
                    });
                }
                if (!string.IsNullOrEmpty(card.Creator))
                {
                    panel.Children.Add(new TextBlock
                    {
                        Text = "by " + card.Creator,
                        FontSize = 12,
                        Foreground = Res("TextSecondaryBrush"),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        TextWrapping = TextWrapping.Wrap
                    });
                }
                if (card.Tags != null && card.Tags.Count > 0)
                {
                    panel.Children.Add(Label("Tags"));
                    panel.Children.Add(Body(string.Join(", ", card.Tags)));
                }
                var description = card.FullDescription ?? card.DescriptionPreview;
                if (!string.IsNullOrWhiteSpace(description))
                {
                    panel.Children.Add(Label("Description"));
                    panel.Children.Add(Body(Take(description, 500)));
                }
                var firstMes = card.FullFirstMes ?? card.FirstMesPreview;
                if (!string.IsNullOrWhiteSpace(firstMes))
                {
                    panel.Children.Add(Label("First Message"));
                    panel.Children.Add(new Border
                    {
                        Background = Res("BackgroundCardBrush"),
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(10),
                        Child = Body(Take(firstMes, 500))
                    });
                }

                var dialog = new ContentDialog
                {
                    Title = string.IsNullOrEmpty(card.Name) ? "Character" : card.Name,
                    Content = new ScrollViewer
                    {
                        Content = panel,
                        MaxHeight = 380,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                    },
                    PrimaryButtonText = "Import to PocketTavern",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary
                };
                if (await ShowAsync(dialog) != ContentDialogResult.Primary) return;

                SetInfo("Importing...");
                var error = await _vm.ImportCharacterAsync(card);
                if (error != null)
                {
                    SetInfo(null);
                    await ShowMessageAsync("Import Failed", error);
                }
                else
                {
                    SetInfo("Imported " + card.Name);
                }
            });
        }

        // ── Lorebook preview and import ─────────────────────────────────────────

        private async void OnLorebookClicked(object sender, ItemClickEventArgs e)
        {
            await Guard(async () =>
            {
                if (!(e.ClickedItem is CharaVaultLorebookItem item) || _dialogOpen) return;

                LoadingRing.IsActive = true;
                CharaVaultLorebookItem book;
                try { book = await _vm.GetLorebookDetailsAsync(item); }
                finally { LoadingRing.IsActive = _vm.IsLoading; }

                var panel = new StackPanel { MinWidth = 260 };
                if (book.Nsfw)
                {
                    panel.Children.Add(new TextBlock
                    {
                        Text = "NSFW",
                        FontSize = 11,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = Res("AccentPrimaryBrush")
                    });
                }
                if (!string.IsNullOrEmpty(book.Creator))
                {
                    panel.Children.Add(new TextBlock
                    {
                        Text = "by " + book.Creator,
                        FontSize = 12,
                        Foreground = Res("TextSecondaryBrush"),
                        TextWrapping = TextWrapping.Wrap
                    });
                }

                var stats = book.EntryCount + " entries";
                if (book.TokenCount > 0) stats += "  ·  " + book.TokenCount + " tokens";
                if (book.StarCount > 0) stats += "  ·  ★ " + book.StarCount;
                panel.Children.Add(new TextBlock
                {
                    Text = stats,
                    FontSize = 12,
                    Margin = new Thickness(0, 4, 0, 0),
                    Foreground = Res("AccentPrimaryBrush")
                });

                if (!string.IsNullOrWhiteSpace(book.Description))
                {
                    panel.Children.Add(Label("Description"));
                    panel.Children.Add(Body(book.Description));
                }
                if (book.Topics != null && book.Topics.Count > 0)
                {
                    panel.Children.Add(Label("Topics"));
                    panel.Children.Add(Body(string.Join(", ", book.Topics)));
                }
                if (!string.IsNullOrWhiteSpace(book.Keywords))
                {
                    panel.Children.Add(Label("Keywords"));
                    panel.Children.Add(Body(Take(book.Keywords, 300)));
                }
                if (book.Entries != null && book.Entries.Count > 0)
                {
                    panel.Children.Add(Label("Entries"));
                    int shown = Math.Min(3, book.Entries.Count);
                    for (int i = 0; i < shown; i++)
                    {
                        var entry = book.Entries[i];
                        var entryPanel = new StackPanel();
                        if (!string.IsNullOrWhiteSpace(entry.Name))
                        {
                            entryPanel.Children.Add(new TextBlock
                            {
                                Text = entry.Name,
                                FontSize = 13,
                                FontWeight = FontWeights.SemiBold,
                                TextWrapping = TextWrapping.Wrap,
                                Foreground = Res("TextPrimaryBrush")
                            });
                        }
                        if (entry.Keys != null && entry.Keys.Count > 0)
                        {
                            var keys = new List<string>();
                            for (int k = 0; k < entry.Keys.Count && k < 5; k++) keys.Add(entry.Keys[k]);
                            entryPanel.Children.Add(new TextBlock
                            {
                                Text = "Keys: " + string.Join(", ", keys),
                                FontSize = 11,
                                TextWrapping = TextWrapping.Wrap,
                                Foreground = Res("AccentPrimaryBrush")
                            });
                        }
                        entryPanel.Children.Add(new TextBlock
                        {
                            Text = Take(entry.Content, 150),
                            FontSize = 12,
                            TextWrapping = TextWrapping.Wrap,
                            Foreground = Res("TextSecondaryBrush")
                        });
                        panel.Children.Add(new Border
                        {
                            Background = Res("BackgroundCardBrush"),
                            CornerRadius = new CornerRadius(8),
                            Padding = new Thickness(10),
                            Margin = new Thickness(0, 0, 0, 6),
                            Child = entryPanel
                        });
                    }
                    if (book.Entries.Count > 3)
                    {
                        panel.Children.Add(new TextBlock
                        {
                            Text = "+" + (book.Entries.Count - 3) + " more entries",
                            FontSize = 12,
                            Foreground = Res("TextSecondaryBrush")
                        });
                    }
                }

                var dialog = new ContentDialog
                {
                    Title = string.IsNullOrEmpty(book.Name) ? "Lorebook" : book.Name,
                    Content = new ScrollViewer
                    {
                        Content = panel,
                        MaxHeight = 380,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                    },
                    PrimaryButtonText = "Import to PocketTavern",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary
                };
                if (await ShowAsync(dialog) != ContentDialogResult.Primary) return;

                SetInfo("Importing...");
                var error = await _vm.ImportLorebookAsync(book);
                if (error != null)
                {
                    SetInfo(null);
                    await ShowMessageAsync("Import Failed", error);
                }
                else
                {
                    SetInfo("Imported " + book.Name);
                }
            });
        }

        // ── Server and account ──────────────────────────────────────────────────

        private async void OnSettingsClick(object sender, RoutedEventArgs e)
        {
            await Guard(ShowSettingsAsync);
        }

        private async void OnLoginClick(object sender, RoutedEventArgs e)
        {
            await Guard(ShowLoginAsync);
        }

        private async Task ShowSettingsAsync()
        {
            if (_dialogOpen) return;
            string action = null;
            ContentDialog dialog = null;

            var localRadio = new RadioButton
            {
                Content = "CharaVault (Local)",
                GroupName = "CharaVaultSource",
                IsChecked = !_vm.IsNetMode,
                Foreground = Res("TextPrimaryBrush")
            };
            var netRadio = new RadioButton
            {
                Content = "CharaVault.net",
                GroupName = "CharaVaultSource",
                IsChecked = _vm.IsNetMode,
                Foreground = Res("TextPrimaryBrush")
            };

            // Self-hosted server
            var localPanel = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            localPanel.Children.Add(new TextBlock
            {
                Text = "Enter your local CharaVault server URL",
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = Res("TextSecondaryBrush"),
                Margin = new Thickness(0, 0, 0, 6)
            });
            var urlScope = new InputScope();
            urlScope.Names.Add(new InputScopeName(InputScopeNameValue.Url));
            var urlBox = new TextBox
            {
                Header = "Server URL",
                Text = _vm.ServerUrl ?? "",
                PlaceholderText = "http://192.168.1.100:8787",
                InputScope = urlScope,
                IsSpellCheckEnabled = false,
                Style = (Style)Application.Current.Resources["DarkTextBoxStyle"]
            };
            localPanel.Children.Add(urlBox);

            // charavault.net account
            var netPanel = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            if (_vm.IsLoggedIn)
            {
                netPanel.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrEmpty(_vm.Email) ? "Logged in" : _vm.Email,
                    FontWeight = FontWeights.Bold,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = Res("TextPrimaryBrush")
                });
                netPanel.Children.Add(new TextBlock
                {
                    Text = _vm.NsfwVerified ? "NSFW Enabled" : "SFW Only",
                    FontSize = 12,
                    Foreground = Res(_vm.NsfwVerified ? "AccentPrimaryBrush" : "TextSecondaryBrush")
                });
                if (!_vm.NsfwVerified)
                {
                    var verify = new Button
                    {
                        Content = "Verify Age (18+) for NSFW",
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        Margin = new Thickness(0, 10, 0, 0)
                    };
                    verify.Click += (s, a) => { action = "verify"; dialog?.Hide(); };
                    netPanel.Children.Add(verify);
                }
                var logout = new Button
                {
                    Content = "Logout",
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(0, 10, 0, 0)
                };
                logout.Click += (s, a) => { action = "logout"; dialog?.Hide(); };
                netPanel.Children.Add(logout);
            }
            else
            {
                netPanel.Children.Add(new TextBlock
                {
                    Text = "Login to CharaVault.net to access the full card library including NSFW content.",
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = Res("TextSecondaryBrush")
                });
                var login = new Button
                {
                    Content = "Login to CharaVault.net",
                    Style = (Style)Application.Current.Resources["AccentButtonStyle"],
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(0, 10, 0, 0)
                };
                login.Click += (s, a) => { action = "login"; dialog?.Hide(); };
                netPanel.Children.Add(login);
                netPanel.Children.Add(new TextBlock
                {
                    Text = "Browsing without login shows SFW cards only.",
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = Res("TextSecondaryBrush"),
                    Margin = new Thickness(0, 8, 0, 0)
                });
            }

            localPanel.Visibility = Vis(!_vm.IsNetMode);
            netPanel.Visibility = Vis(_vm.IsNetMode);
            localRadio.Checked += (s, a) =>
            {
                localPanel.Visibility = Visibility.Visible;
                netPanel.Visibility = Visibility.Collapsed;
            };
            netRadio.Checked += (s, a) =>
            {
                localPanel.Visibility = Visibility.Collapsed;
                netPanel.Visibility = Visibility.Visible;
            };

            var panel = new StackPanel { MinWidth = 260 };
            panel.Children.Add(new TextBlock
            {
                Text = "Source",
                FontSize = 12,
                Foreground = Res("TextSecondaryBrush"),
                Margin = new Thickness(0, 0, 0, 4)
            });
            panel.Children.Add(localRadio);
            panel.Children.Add(netRadio);
            panel.Children.Add(localPanel);
            panel.Children.Add(netPanel);

            dialog = new ContentDialog
            {
                Title = "Card Server",
                Content = new ScrollViewer
                {
                    Content = panel,
                    MaxHeight = 380,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                },
                PrimaryButtonText = "Save",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary
            };

            var result = await ShowAsync(dialog);
            _info = null;

            if (action == "logout")
            {
                await _vm.LogoutAsync();
                return;
            }
            if (action == "verify")
            {
                await _vm.VerifyAgeAsync();
                return;
            }
            if (action == "login")
            {
                if (!_vm.IsNetMode) await _vm.SetModeAsync(CharaVaultClient.ModeNet);
                if (!_vm.IsLoggedIn) await ShowLoginAsync();
                return;
            }
            if (result != ContentDialogResult.Primary) return;

            if (localRadio.IsChecked == true)
            {
                var url = (urlBox.Text ?? "").Trim();
                if (url.Length == 0) return;
                if (_vm.IsNetMode)
                {
                    _vm.SaveServerUrl(url);
                    await _vm.SetModeAsync(CharaVaultClient.ModeLocal);
                }
                else
                {
                    await _vm.SetServerUrlAsync(url);
                }
            }
            else
            {
                await _vm.SetModeAsync(CharaVaultClient.ModeNet);
                if (!_vm.IsLoggedIn) await ShowLoginAsync();
            }
        }

        private async Task ShowLoginAsync()
        {
            if (_dialogOpen) return;
            string email = "";
            string error = null;

            while (true)
            {
                var emailScope = new InputScope();
                emailScope.Names.Add(new InputScopeName(InputScopeNameValue.EmailSmtpAddress));
                var emailBox = new TextBox
                {
                    Header = "Email",
                    Text = email,
                    InputScope = emailScope,
                    IsSpellCheckEnabled = false,
                    Style = (Style)Application.Current.Resources["DarkTextBoxStyle"],
                    Margin = new Thickness(0, 0, 0, 8)
                };
                var passwordBox = new PasswordBox { Header = "Password" };
                var panel = new StackPanel { MinWidth = 260 };
                panel.Children.Add(emailBox);
                panel.Children.Add(passwordBox);
                if (error != null)
                {
                    panel.Children.Add(new TextBlock
                    {
                        Text = error,
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = Res("AccentPrimaryBrush"),
                        Margin = new Thickness(0, 8, 0, 0)
                    });
                }

                var dialog = new ContentDialog
                {
                    Title = "Login to CharaVault.net",
                    Content = panel,
                    PrimaryButtonText = "Login",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary
                };
                if (await ShowAsync(dialog) != ContentDialogResult.Primary) return;

                email = (emailBox.Text ?? "").Trim();
                var password = passwordBox.Password ?? "";
                if (email.Length == 0 || password.Length == 0)
                {
                    error = "Enter your email and password.";
                    continue;
                }

                SetInfo("Logging in...");
                var outcome = await _vm.LoginAsync(email, password);
                SetInfo(null);
                if (outcome == null)
                {
                    SetInfo("Logged in as " + (_vm.Email ?? email));
                    return;
                }
                if (outcome == "2fa")
                {
                    if (await ShowTwoFactorAsync()) SetInfo("Logged in as " + (_vm.Email ?? email));
                    return;
                }
                error = outcome;
            }
        }

        // Second login step. True once the login is complete.
        private async Task<bool> ShowTwoFactorAsync()
        {
            string error = null;
            while (true)
            {
                var scope = new InputScope();
                scope.Names.Add(new InputScopeName(InputScopeNameValue.Number));
                var codeBox = new TextBox
                {
                    Header = "2FA Code",
                    MaxLength = 6,
                    InputScope = scope,
                    Style = (Style)Application.Current.Resources["DarkTextBoxStyle"]
                };
                var panel = new StackPanel { MinWidth = 260 };
                panel.Children.Add(new TextBlock
                {
                    Text = "Enter the 6-digit code from your authenticator app",
                    FontSize = 13,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = Res("TextPrimaryBrush"),
                    Margin = new Thickness(0, 0, 0, 8)
                });
                panel.Children.Add(codeBox);
                if (error != null)
                {
                    panel.Children.Add(new TextBlock
                    {
                        Text = error,
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = Res("AccentPrimaryBrush"),
                        Margin = new Thickness(0, 8, 0, 0)
                    });
                }

                var dialog = new ContentDialog
                {
                    Title = "Login to CharaVault.net",
                    Content = panel,
                    PrimaryButtonText = "Verify",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary
                };
                if (await ShowAsync(dialog) != ContentDialogResult.Primary) return false;

                var code = (codeBox.Text ?? "").Trim();
                if (code.Length != 6)
                {
                    error = "Enter the 6-digit code.";
                    continue;
                }

                SetInfo("Verifying...");
                var outcome = await _vm.Verify2faAsync(code);
                SetInfo(null);
                if (outcome == null) return true;
                error = outcome;
            }
        }
    }
}
