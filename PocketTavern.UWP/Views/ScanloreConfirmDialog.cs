using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using PocketTavern.UWP.ViewModels;

namespace PocketTavern.UWP.Views
{
    /// <summary>
    /// /scanlore results (Android: ScanloreConfirmDialog). Opens in a "Scanning conversation..."
    /// state, runs the scan, then lists each extracted lore entry with a checkbox and an
    /// editable text box. "Add to Book" returns the checked, non-blank entries.
    /// </summary>
    public sealed class ScanloreConfirmDialog : ContentDialog
    {
        private readonly Func<Task<ScanloreResult>> _scan;
        private readonly StackPanel _root = new StackPanel();
        private readonly List<CheckBox> _checks = new List<CheckBox>();
        private readonly List<TextBox> _edits = new List<TextBox>();
        private bool _started;

        public ScanloreConfirmDialog(Func<Task<ScanloreResult>> scan)
        {
            _scan = scan;
            Title = "Scanlore Results";
            PrimaryButtonText = "Add to Book";
            CloseButtonText = "Cancel";
            IsPrimaryButtonEnabled = false;
            DefaultButton = ContentDialogButton.Primary;
            RequestedTheme = ElementTheme.Dark;
            Content = _root;
            ShowLoading();
            Opened += OnOpened;
        }

        /// <summary>Checked entries with their (possibly edited) text. Blank ones are left out.</summary>
        public List<string> GetSelectedEntries()
        {
            var result = new List<string>();
            for (int i = 0; i < _edits.Count; i++)
            {
                if (_checks[i].IsChecked != true) continue;
                var text = (_edits[i].Text ?? "").Trim();
                if (text.Length > 0) result.Add(text);
            }
            return result;
        }

        private async void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
        {
            if (_started) return;
            _started = true;
            try
            {
                var result = _scan != null ? await _scan() : null;
                if (result == null)
                    ShowMessage("Nothing notable found in recent messages.");
                else if (!string.IsNullOrEmpty(result.Error))
                    ShowMessage(result.Error);
                else if (result.Entries == null || result.Entries.Count == 0)
                    ShowMessage("Nothing notable found in recent messages.");
                else
                    ShowEntries(result.Entries);
            }
            catch (Exception ex)
            {
                ShowMessage("Scan failed: " + ex.Message);
            }
        }

        private static Brush Res(string key) => (Brush)Application.Current.Resources[key];

        private void ShowLoading()
        {
            _root.Children.Clear();
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 8) };
            row.Children.Add(new ProgressRing
            {
                IsActive = true,
                Width = 20,
                Height = 20,
                Margin = new Thickness(0, 0, 10, 0),
                Foreground = Res("AccentPrimaryBrush")
            });
            row.Children.Add(new TextBlock
            {
                Text = "Scanning conversation...",
                Style = (Style)Application.Current.Resources["BodyTextStyle"],
                VerticalAlignment = VerticalAlignment.Center
            });
            _root.Children.Add(row);
        }

        private void ShowMessage(string message)
        {
            _checks.Clear();
            _edits.Clear();
            _root.Children.Clear();
            IsPrimaryButtonEnabled = false;
            _root.Children.Add(new TextBlock
            {
                Text = message,
                Style = (Style)Application.Current.Resources["BodyTextStyle"],
                TextWrapping = TextWrapping.Wrap
            });
        }

        private void ShowEntries(List<string> entries)
        {
            _checks.Clear();
            _edits.Clear();
            _root.Children.Clear();

            _root.Children.Add(new TextBlock
            {
                Text = "Uncheck or edit entries before adding to World Book.",
                Style = (Style)Application.Current.Resources["SubtitleTextStyle"],
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            });

            var list = new StackPanel();
            foreach (var entry in entries)
            {
                var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var check = new CheckBox
                {
                    IsChecked = true,
                    MinWidth = 0,
                    Width = 32,
                    Padding = new Thickness(0),
                    VerticalAlignment = VerticalAlignment.Top
                };
                check.Checked += OnSelectionChanged;
                check.Unchecked += OnSelectionChanged;

                var edit = new TextBox
                {
                    Text = entry ?? "",
                    AcceptsReturn = true,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 13,
                    Style = (Style)Application.Current.Resources["DarkTextBoxStyle"]
                };
                Grid.SetColumn(edit, 1);

                row.Children.Add(check);
                row.Children.Add(edit);
                list.Children.Add(row);

                _checks.Add(check);
                _edits.Add(edit);
            }

            _root.Children.Add(new ScrollViewer
            {
                Content = list,
                MaxHeight = 300,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollMode = ScrollMode.Disabled
            });

            UpdatePrimaryEnabled();
        }

        private void OnSelectionChanged(object sender, RoutedEventArgs e) => UpdatePrimaryEnabled();

        private void UpdatePrimaryEnabled()
        {
            var any = false;
            foreach (var c in _checks)
                if (c.IsChecked == true) { any = true; break; }
            IsPrimaryButtonEnabled = any;
        }
    }
}
