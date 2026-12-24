using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using PocketTavern.UWP.Data;
using PocketTavern.UWP.Models;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;

namespace PocketTavern.UWP.Views
{
    /// <summary>One lorebook entry card: summary row plus the details shown when expanded.</summary>
    public class LorebookEntryViewModel : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        public WorldInfoEntry Entry { get; set; }

        private bool _isExpanded;
        public bool IsExpanded
        {
            get => _isExpanded;
            set
            {
                if (_isExpanded == value) return;
                _isExpanded = value;
                Raise(nameof(IsExpanded));
                Raise(nameof(DetailsVisibility));
                Raise(nameof(ExpandGlyph));
            }
        }

        private void Raise(string name)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        private List<string> Keys => Entry.Keys ?? new List<string>();
        private List<string> SecondaryKeys => Entry.SecondaryKeys ?? new List<string>();

        public string DisplayComment => string.IsNullOrWhiteSpace(Entry.Comment)
            ? "Entry " + Entry.Uid
            : Entry.Comment;

        public string DisplayKeys => Keys.Count > 0
            ? "Keys: " + string.Join(", ", Keys)
            : "No keys (constant)";

        public double CardOpacity => Entry.Enabled ? 1.0 : 0.5;

        /// <summary>C = constant, S = selective, D = disabled.</summary>
        public string Badges
        {
            get
            {
                var parts = new List<string>();
                if (Entry.Constant) parts.Add("C");
                if (Entry.Selective) parts.Add("S");
                if (!Entry.Enabled) parts.Add("D");
                return string.Join("\n", parts);
            }
        }

        public Visibility BadgesVisibility
            => (Entry.Constant || Entry.Selective || !Entry.Enabled) ? Visibility.Visible : Visibility.Collapsed;

        public string OrderLabel => "#" + Entry.Order.ToString(CultureInfo.InvariantCulture);

        public string ExpandGlyph => _isExpanded ? "\uE70E" : "\uE70D";
        public Visibility DetailsVisibility => _isExpanded ? Visibility.Visible : Visibility.Collapsed;

        public Visibility PrimaryKeysVisibility => Keys.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string PrimaryKeysText => string.Join(", ", Keys);

        public Visibility SecondaryKeysVisibility
            => (Entry.Selective && SecondaryKeys.Count > 0) ? Visibility.Visible : Visibility.Collapsed;
        public string SecondaryKeysText => string.Join(", ", SecondaryKeys);

        public string ContentText => string.IsNullOrWhiteSpace(Entry.Content) ? "(empty)" : Entry.Content;

        public string PositionName
        {
            get
            {
                switch (Entry.Position)
                {
                    case 0: return "Before Char";
                    case 1: return "After Char";
                    case 2: return "Top of AN";
                    case 3: return "Bottom of AN";
                    case 4: return "@ Depth";
                    default: return "Unknown";
                }
            }
        }

        public string DepthText => Entry.Depth.ToString(CultureInfo.InvariantCulture);
        public string ProbabilityText => Entry.Probability.ToString(CultureInfo.InvariantCulture) + "%";

        public Visibility GroupVisibility
            => string.IsNullOrWhiteSpace(Entry.Group) ? Visibility.Collapsed : Visibility.Visible;
        public string GroupText => "Group: " + (Entry.Group ?? "");
    }

    public sealed partial class LorebookEntriesPage : Page
    {
        private readonly LoreBookStorage _storage = new LoreBookStorage();
        private string _lorebookName;
        private List<WorldInfoEntry> _entries = new List<WorldInfoEntry>();
        private readonly ObservableCollection<LorebookEntryViewModel> _vms
            = new ObservableCollection<LorebookEntryViewModel>();
        private WorldInfoEntry _expanded;
        private bool _dialogOpen;

        private enum EditOutcome { Cancel, Save, Delete }

        public LorebookEntriesPage()
        {
            this.InitializeComponent();
            EntriesList.ItemsSource = _vms;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            try
            {
                _lorebookName = e.Parameter as string;
                if (string.IsNullOrEmpty(_lorebookName))
                {
                    App.Navigation.GoBack();
                    return;
                }

                TitleLabel.Text = _lorebookName;
                _entries = await _storage.LoadLorebookAsync(_lorebookName) ?? new List<WorldInfoEntry>();
                _expanded = null;
                Refresh();
            }
            catch (Exception ex)
            {
                await ShowErrorAsync(ex.Message);
            }
        }

        /// <summary>Rebuild the cards, sorted by insertion order (stable).</summary>
        private void Refresh()
        {
            _vms.Clear();
            foreach (var entry in _entries.OrderBy(x => x.Order))
                _vms.Add(new LorebookEntryViewModel { Entry = entry, IsExpanded = ReferenceEquals(entry, _expanded) });

            bool empty = _vms.Count == 0;
            EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            StatsCard.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
            StatTotal.Text = _entries.Count.ToString(CultureInfo.InvariantCulture);
            StatEnabled.Text = _entries.Count(x => x.Enabled).ToString(CultureInfo.InvariantCulture);
            StatConstant.Text = _entries.Count(x => x.Constant).ToString(CultureInfo.InvariantCulture);
        }

        private void OnBackClick(object sender, RoutedEventArgs e) => App.Navigation.GoBack();

        /// <summary>Tap a card to expand it; only one card is expanded at a time.</summary>
        private void OnEntryClicked(object sender, ItemClickEventArgs e)
        {
            var vm = e.ClickedItem as LorebookEntryViewModel;
            if (vm == null) return;
            bool expand = !vm.IsExpanded;
            foreach (var other in _vms)
                if (!ReferenceEquals(other, vm)) other.IsExpanded = false;
            vm.IsExpanded = expand;
            _expanded = expand ? vm.Entry : null;
        }

        private async void OnAddEntryClick(object sender, RoutedEventArgs e)
        {
            if (_dialogOpen) return;
            _dialogOpen = true;
            try
            {
                var entry = new WorldInfoEntry
                {
                    Uid = NextUid(),
                    Keys = new List<string>(),
                    SecondaryKeys = new List<string>(),
                    Content = "",
                    Comment = "New Entry",
                    Enabled = true,
                    Order = (_entries.Count > 0 ? _entries.Max(x => x.Order) : 0) + 10
                };
                var outcome = await ShowEntryDialogAsync(entry);
                if (outcome != EditOutcome.Save) return;   // deleting an unsaved entry just drops it
                _entries.Add(entry);
                Refresh();
                await SaveAsync();
            }
            catch (Exception ex)
            {
                await ShowErrorAsync(ex.Message);
            }
            finally
            {
                _dialogOpen = false;
            }
        }

        private async void OnEditEntryClick(object sender, RoutedEventArgs e)
        {
            if (_dialogOpen) return;
            var vm = (sender as FrameworkElement)?.Tag as LorebookEntryViewModel;
            if (vm == null) return;
            _dialogOpen = true;
            try
            {
                var outcome = await ShowEntryDialogAsync(vm.Entry);
                if (outcome == EditOutcome.Cancel) return;
                if (outcome == EditOutcome.Delete)
                {
                    _entries.Remove(vm.Entry);
                    if (ReferenceEquals(_expanded, vm.Entry)) _expanded = null;
                }
                Refresh();
                await SaveAsync();
            }
            catch (Exception ex)
            {
                await ShowErrorAsync(ex.Message);
            }
            finally
            {
                _dialogOpen = false;
            }
        }

        private Task SaveAsync() => _storage.SaveLorebookAsync(_lorebookName, _entries);

        /// <summary>
        /// Lorebook files store the uid as a number, so a new entry takes the next free one.
        /// </summary>
        private string NextUid()
        {
            long max = -1;
            foreach (var entry in _entries)
            {
                if (long.TryParse(entry.Uid, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n > max)
                    max = n;
            }
            if (max < _entries.Count - 1) max = _entries.Count - 1;
            return (max + 1).ToString(CultureInfo.InvariantCulture);
        }

        private static List<string> ParseKeys(string raw)
            => (raw ?? "")
                .Split(new[] { ',' })
                .Select(k => k.Trim())
                .Where(k => k.Length > 0)
                .ToList();

        /// <summary>
        /// Entry editor. On Save the edited values are written into <paramref name="entry"/>;
        /// fields the editor does not show (position, depth, probability, group, scan depth,
        /// case sensitivity, whole-word matching) are left as they are.
        /// </summary>
        private async Task<EditOutcome> ShowEntryDialogAsync(WorldInfoEntry entry)
        {
            bool isNew = string.IsNullOrEmpty(entry.Content) && entry.Comment == "New Entry";

            var commentBox = new TextBox
            {
                Header = "Name / Comment",
                Text = entry.Comment ?? ""
            };
            var keysBox = new TextBox
            {
                Header = "Primary keys (comma-separated)",
                Text = string.Join(", ", entry.Keys ?? new List<string>()),
                Margin = new Thickness(0, 10, 0, 0)
            };
            var selectiveToggle = new ToggleSwitch
            {
                OnContent = "Selective (AND with secondary keys)",
                OffContent = "Selective (AND with secondary keys)",
                IsOn = entry.Selective,
                Margin = new Thickness(0, 8, 0, 0)
            };
            var secondaryKeysBox = new TextBox
            {
                Header = "Secondary keys (comma-separated)",
                Text = string.Join(", ", entry.SecondaryKeys ?? new List<string>()),
                Margin = new Thickness(0, 4, 0, 0),
                Visibility = entry.Selective ? Visibility.Visible : Visibility.Collapsed
            };
            selectiveToggle.Toggled += (s, a) =>
                secondaryKeysBox.Visibility = selectiveToggle.IsOn ? Visibility.Visible : Visibility.Collapsed;

            var contentBox = new TextBox
            {
                Header = "Content",
                Text = entry.Content ?? "",
                AcceptsReturn = true,
                MinHeight = 120,
                MaxHeight = 220,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 10, 0, 0)
            };
            ScrollViewer.SetVerticalScrollBarVisibility(contentBox, ScrollBarVisibility.Auto);

            var constantToggle = new ToggleSwitch
            {
                OnContent = "Constant (always inject)",
                OffContent = "Constant (always inject)",
                IsOn = entry.Constant,
                Margin = new Thickness(0, 8, 0, 0)
            };
            var enabledToggle = new ToggleSwitch
            {
                OnContent = "Enabled",
                OffContent = "Enabled",
                IsOn = entry.Enabled
            };

            var scope = new InputScope();
            scope.Names.Add(new InputScopeName(InputScopeNameValue.Number));
            var orderBox = new TextBox
            {
                Header = "Order",
                Text = entry.Order.ToString(CultureInfo.InvariantCulture),
                InputScope = scope,
                Margin = new Thickness(0, 4, 0, 0)
            };

            var deleteButton = new Button
            {
                Content = "Delete Entry",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Background = new SolidColorBrush(Windows.UI.Colors.Transparent),
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xE0, 0x52, 0x52)),
                BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xE0, 0x52, 0x52)),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 14, 0, 0)
            };

            var panel = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
            panel.Children.Add(commentBox);
            panel.Children.Add(keysBox);
            panel.Children.Add(selectiveToggle);
            panel.Children.Add(secondaryKeysBox);
            panel.Children.Add(contentBox);
            panel.Children.Add(constantToggle);
            panel.Children.Add(enabledToggle);
            panel.Children.Add(orderBox);
            panel.Children.Add(deleteButton);

            var dialog = new ContentDialog
            {
                Title = isNew ? "New Entry" : "Edit Entry",
                Content = new ScrollViewer
                {
                    Content = panel,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    MaxHeight = 420
                },
                PrimaryButtonText = "Save",
                CloseButtonText = "Cancel",
                RequestedTheme = ElementTheme.Dark
            };

            bool deleteRequested = false;
            deleteButton.Click += (s, a) =>
            {
                deleteRequested = true;
                dialog.Hide();
            };

            // Only one ContentDialog can be open at a time, so the delete confirmation is
            // shown after the editor hides; cancelling it brings the editor back as it was.
            while (true)
            {
                deleteRequested = false;
                var result = await dialog.ShowAsync();

                if (deleteRequested)
                {
                    var label = string.IsNullOrWhiteSpace(entry.Comment) ? "this entry" : entry.Comment;
                    var confirm = new ContentDialog
                    {
                        Title = "Delete Entry",
                        Content = new TextBlock
                        {
                            Text = "Delete \"" + label + "\"? This cannot be undone.",
                            TextWrapping = TextWrapping.Wrap
                        },
                        PrimaryButtonText = "Delete",
                        CloseButtonText = "Cancel",
                        DefaultButton = ContentDialogButton.Close,
                        RequestedTheme = ElementTheme.Dark
                    };
                    if (await confirm.ShowAsync() == ContentDialogResult.Primary)
                        return EditOutcome.Delete;
                    continue;
                }

                if (result != ContentDialogResult.Primary) return EditOutcome.Cancel;

                entry.Comment = commentBox.Text ?? "";
                entry.Keys = ParseKeys(keysBox.Text);
                entry.SecondaryKeys = ParseKeys(secondaryKeysBox.Text);
                entry.Content = (contentBox.Text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
                entry.Constant = constantToggle.IsOn;
                entry.Enabled = enabledToggle.IsOn;
                entry.Selective = selectiveToggle.IsOn;

                // Digits only; anything unusable keeps the previous order
                var digits = new string((orderBox.Text ?? "").Where(c => c >= '0' && c <= '9').ToArray());
                if (int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var order))
                    entry.Order = order;

                return EditOutcome.Save;
            }
        }

        private static async Task ShowErrorAsync(string message)
        {
            try
            {
                var dialog = new ContentDialog
                {
                    Title = "Error",
                    Content = new TextBlock { Text = message ?? "", TextWrapping = TextWrapping.Wrap },
                    CloseButtonText = "OK",
                    RequestedTheme = ElementTheme.Dark
                };
                await dialog.ShowAsync();
            }
            catch { }
        }
    }
}
