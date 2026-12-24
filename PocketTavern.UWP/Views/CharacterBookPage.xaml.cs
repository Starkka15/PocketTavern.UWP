using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PocketTavern.UWP.Models;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Navigation;

namespace PocketTavern.UWP.Views
{
    /// <summary>
    /// One entry of the character's embedded book. Wraps the entry's own JSON object, so
    /// fields this page does not edit (extensions, priority, id, ...) survive a save.
    /// </summary>
    public class CharacterBookEntryViewModel
    {
        public JObject Json { get; set; }

        public string Name => CharacterBookPage.Str(Json, "name");
        public string Comment => CharacterBookPage.Str(Json, "comment");
        public List<string> Keys => CharacterBookPage.StrList(Json, "keys");

        public string DisplayName => string.IsNullOrWhiteSpace(Name)
            ? (string.IsNullOrWhiteSpace(Comment) ? "(unnamed)" : Comment)
            : Name;

        public string DisplayKeys
        {
            get
            {
                var keys = Keys;
                return keys.Count > 0 ? "Keys: " + string.Join(", ", keys) : "No trigger keys";
            }
        }
    }

    public sealed partial class CharacterBookPage : Page
    {
        private string _avatar;
        private Character _character;
        /// <summary>The whole book object (spec-shaped: "entries" is an array). Null until there is one.</summary>
        private JObject _book;
        private readonly ObservableCollection<CharacterBookEntryViewModel> _vms
            = new ObservableCollection<CharacterBookEntryViewModel>();
        private bool _dialogOpen;

        public CharacterBookPage()
        {
            this.InitializeComponent();
            EntriesList.ItemsSource = _vms;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            try
            {
                _avatar = e.Parameter as string;
                if (string.IsNullOrEmpty(_avatar))
                {
                    App.Navigation.GoBack();
                    return;
                }

                _character = await App.Characters.GetCharacterAsync(_avatar);
                if (_character == null)
                {
                    App.Navigation.GoBack();
                    return;
                }

                TitleLabel.Text = _character.Name + " — Lore";

                _book = null;
                if (!string.IsNullOrEmpty(_character.CharacterBookJson))
                {
                    try { _book = BookFormat.NormalizeBook(JToken.Parse(_character.CharacterBookJson)); }
                    catch { _book = null; }
                }

                Refresh();
            }
            catch (Exception ex)
            {
                await ShowErrorAsync(ex.Message);
            }
        }

        private JArray Entries => _book?["entries"] as JArray;

        private void Refresh()
        {
            _vms.Clear();
            var entries = Entries;
            if (entries != null)
            {
                foreach (var el in entries)
                {
                    var obj = el as JObject;
                    if (obj != null) _vms.Add(new CharacterBookEntryViewModel { Json = obj });
                }
            }
            EmptyState.Visibility = _vms.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnBackClick(object sender, RoutedEventArgs e) => App.Navigation.GoBack();

        private async void OnAddEntryClick(object sender, RoutedEventArgs e)
        {
            if (_dialogOpen || _character == null) return;
            _dialogOpen = true;
            try
            {
                var entry = new JObject
                {
                    ["keys"] = new JArray(),
                    ["content"] = "",
                    ["extensions"] = new JObject(),
                    ["enabled"] = true,
                    ["insertion_order"] = 100
                };
                if (!await ShowEntryDialogAsync(entry, isNew: true)) return;

                if (_book == null)
                    _book = new JObject { ["extensions"] = new JObject(), ["entries"] = new JArray() };
                var entries = Entries;
                if (entries == null)
                {
                    entries = new JArray();
                    _book["entries"] = entries;
                }
                entry["id"] = NextId(entries);
                entries.Add(entry);

                await SaveAsync();
                Refresh();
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
            if (_dialogOpen || _character == null) return;
            var vm = (sender as FrameworkElement)?.Tag as CharacterBookEntryViewModel;
            if (vm == null) return;
            _dialogOpen = true;
            try
            {
                if (!await ShowEntryDialogAsync(vm.Json, isNew: false)) return;
                await SaveAsync();
                Refresh();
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

        private async void OnDeleteEntryClick(object sender, RoutedEventArgs e)
        {
            if (_dialogOpen || _character == null) return;
            var vm = (sender as FrameworkElement)?.Tag as CharacterBookEntryViewModel;
            if (vm == null) return;
            _dialogOpen = true;
            try
            {
                var confirm = new ContentDialog
                {
                    Title = "Delete entry?",
                    Content = new TextBlock
                    {
                        Text = "Delete \"" + vm.DisplayName + "\"?",
                        TextWrapping = TextWrapping.Wrap
                    },
                    PrimaryButtonText = "Delete",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close,
                    RequestedTheme = ElementTheme.Dark
                };
                if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;

                vm.Json.Remove();
                await SaveAsync();
                Refresh();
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

        /// <summary>
        /// Write the book back to the character. The book object is saved as it is, so its
        /// name, description, scan depth, token budget and extensions are kept. Storage
        /// recomputes the "has book" flag and entry count from this JSON.
        /// </summary>
        private async Task SaveAsync()
        {
            if (_book == null) return;
            _character.CharacterBookJson = _book.ToString(Formatting.None);
            await App.Characters.SaveCharacterAsync(_avatar, _character);
        }

        private static int NextId(JArray entries)
        {
            int max = 0;
            foreach (var el in entries)
            {
                var obj = el as JObject;
                if (obj == null) continue;
                var id = Int(obj, "id", 0);
                if (id > max) max = id;
            }
            return max + 1;
        }

        // ── Tolerant readers (cards in the wild are not always spec-typed) ────────

        internal static string Str(JObject o, string key)
        {
            var t = o?[key];
            if (t == null || t.Type == JTokenType.Null) return "";
            if (t.Type == JTokenType.String) return (string)t ?? "";
            if (t is JValue) return t.ToString();
            return "";
        }

        internal static bool Bool(JObject o, string key, bool fallback)
        {
            var t = o?[key];
            if (t == null || t.Type == JTokenType.Null) return fallback;
            if (t.Type == JTokenType.Boolean) return (bool)t;
            if (t.Type == JTokenType.Integer) return (long)t != 0;
            if (t.Type == JTokenType.String)
            {
                bool b;
                return bool.TryParse((string)t, out b) ? b : fallback;
            }
            return fallback;
        }

        internal static int Int(JObject o, string key, int fallback)
        {
            var t = o?[key];
            if (t == null || t.Type == JTokenType.Null) return fallback;
            try
            {
                if (t.Type == JTokenType.Integer) return checked((int)(long)t);
                if (t.Type == JTokenType.Float) return checked((int)(double)t);
            }
            catch { return fallback; }
            if (t.Type == JTokenType.String)
            {
                int n;
                return int.TryParse((string)t, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) ? n : fallback;
            }
            return fallback;
        }

        internal static List<string> StrList(JObject o, string key)
        {
            var result = new List<string>();
            var t = o?[key];
            var arr = t as JArray;
            if (arr != null)
            {
                foreach (var el in arr)
                {
                    if (el is JValue && el.Type != JTokenType.Null)
                    {
                        var s = el.ToString();
                        if (!string.IsNullOrWhiteSpace(s)) result.Add(s);
                    }
                }
            }
            else if (t != null && t.Type == JTokenType.String)
            {
                result.AddRange(ParseKeys((string)t));
            }
            return result;
        }

        private static List<string> ParseKeys(string raw)
            => (raw ?? "")
                .Split(new[] { ',' })
                .Select(k => k.Trim())
                .Where(k => k.Length > 0)
                .ToList();

        private static JArray ToJArray(List<string> items)
        {
            var arr = new JArray();
            foreach (var s in items) arr.Add(s);
            return arr;
        }

        /// <summary>
        /// Entry editor. On Save the edited values are written into <paramref name="entry"/>
        /// in place and true is returned; every other property of the entry is left alone.
        /// </summary>
        private async Task<bool> ShowEntryDialogAsync(JObject entry, bool isNew)
        {
            var nameBox = new TextBox
            {
                Header = "Name",
                Text = Str(entry, "name"),
                PlaceholderText = "Entry name (optional)"
            };
            var commentBox = new TextBox
            {
                Header = "Comment",
                Text = Str(entry, "comment"),
                PlaceholderText = "Internal note about this entry",
                Margin = new Thickness(0, 8, 0, 0)
            };
            var keysBox = new TextBox
            {
                Header = "Trigger keys (comma-separated)",
                Text = string.Join(", ", StrList(entry, "keys")),
                PlaceholderText = "keyword1, keyword2",
                Margin = new Thickness(0, 8, 0, 0)
            };
            var secondaryKeysBox = new TextBox
            {
                Header = "Secondary keys (comma-separated)",
                Text = string.Join(", ", StrList(entry, "secondary_keys")),
                PlaceholderText = "secondary1, secondary2",
                Margin = new Thickness(0, 8, 0, 0)
            };
            var contentBox = new TextBox
            {
                Header = "Content",
                Text = Str(entry, "content"),
                PlaceholderText = "Lore content injected when triggered",
                AcceptsReturn = true,
                MinHeight = 120,
                MaxHeight = 220,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0)
            };
            ScrollViewer.SetVerticalScrollBarVisibility(contentBox, ScrollBarVisibility.Auto);

            var enabledToggle = new ToggleSwitch
            {
                OnContent = "Enabled", OffContent = "Enabled",
                IsOn = Bool(entry, "enabled", true),
                Margin = new Thickness(0, 8, 0, 0)
            };
            var constantToggle = new ToggleSwitch
            {
                OnContent = "Always active (constant)", OffContent = "Always active (constant)",
                IsOn = Bool(entry, "constant", false)
            };
            var selectiveToggle = new ToggleSwitch
            {
                OnContent = "Selective (AND with secondary keys)",
                OffContent = "Selective (AND with secondary keys)",
                IsOn = Bool(entry, "selective", false)
            };
            var caseSensitiveToggle = new ToggleSwitch
            {
                OnContent = "Case sensitive", OffContent = "Case sensitive",
                IsOn = Bool(entry, "case_sensitive", false)
            };

            int oldOrder = Int(entry, "insertion_order", 100);
            var scope = new InputScope();
            scope.Names.Add(new InputScopeName(InputScopeNameValue.Number));
            var orderBox = new TextBox
            {
                Header = "Insertion order",
                Text = oldOrder.ToString(CultureInfo.InvariantCulture),
                InputScope = scope,
                Margin = new Thickness(0, 4, 0, 0)
            };

            string oldPosition = entry["position"] == null ? "" : BookFormat.PositionString(entry["position"]);
            var positionBox = new ComboBox
            {
                Header = "Position",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 8, 0, 0)
            };
            positionBox.Items.Add("Before character");
            positionBox.Items.Add("After character");
            positionBox.SelectedIndex = oldPosition == "after_char" ? 1 : 0;
            int oldPositionIndex = positionBox.SelectedIndex;

            var panel = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
            panel.Children.Add(nameBox);
            panel.Children.Add(commentBox);
            panel.Children.Add(keysBox);
            panel.Children.Add(secondaryKeysBox);
            panel.Children.Add(contentBox);
            panel.Children.Add(enabledToggle);
            panel.Children.Add(constantToggle);
            panel.Children.Add(selectiveToggle);
            panel.Children.Add(caseSensitiveToggle);
            panel.Children.Add(orderBox);
            panel.Children.Add(positionBox);

            var dialog = new ContentDialog
            {
                Title = isNew ? "New Lore Entry" : "Edit Lore Entry",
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

            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return false;

            entry["keys"] = ToJArray(ParseKeys(keysBox.Text));
            entry["secondary_keys"] = ToJArray(ParseKeys(secondaryKeysBox.Text));
            entry["content"] = (contentBox.Text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
            entry["comment"] = (commentBox.Text ?? "").Trim();
            entry["name"] = (nameBox.Text ?? "").Trim();
            entry["enabled"] = enabledToggle.IsOn;
            entry["constant"] = constantToggle.IsOn;
            entry["selective"] = selectiveToggle.IsOn;
            entry["case_sensitive"] = caseSensitiveToggle.IsOn;

            int order;
            if (!int.TryParse((orderBox.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out order))
                order = oldOrder;
            entry["insertion_order"] = order;

            // Leave an unusual or missing position alone unless the user changed it
            if (isNew || positionBox.SelectedIndex != oldPositionIndex
                || oldPosition == "before_char" || oldPosition == "after_char")
            {
                entry["position"] = positionBox.SelectedIndex == 1 ? "after_char" : "before_char";
            }

            return true;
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
