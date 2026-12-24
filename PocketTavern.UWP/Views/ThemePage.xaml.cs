using System;
using System.Collections.ObjectModel;
using Windows.Storage.Pickers;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;
using PocketTavern.UWP.Data;
using PocketTavern.UWP.Models;

namespace PocketTavern.UWP.Views
{
    /// <summary>
    /// Binding wrapper for a theme entry shown in the theme list.
    /// </summary>
    public class ThemePageItem
    {
        public PocketTavernTheme Theme { get; }

        public string Name => Theme.Name;
        public bool IsActive => Theme.Key == App.Theme.Current.Key;

        public string EffectText => "Effect: " + Theme.EffectName;

        public string ExtrasText
        {
            get
            {
                if (Theme.HasBackgroundImage && Theme.HasAudio) return "Background image · Music";
                if (Theme.HasBackgroundImage) return "Background image";
                if (Theme.HasAudio) return "Music";
                return "";
            }
        }

        public Visibility ExtrasVisibility   => ExtrasText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility BuiltInVisibility  => Theme.IsBuiltIn ? Visibility.Visible : Visibility.Collapsed;
        public Visibility DeleteVisibility   => Theme.IsBuiltIn ? Visibility.Collapsed : Visibility.Visible;
        public Visibility IsActiveVisibility => IsActive ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ApplyVisibility    => IsActive ? Visibility.Collapsed : Visibility.Visible;

        /// <summary>Accent outline on the active theme's card.</summary>
        public Brush CardBorderBrush => IsActive
            ? (Brush)Application.Current.Resources["AccentPrimaryBrush"]
            : new SolidColorBrush(Colors.Transparent);

        // Color swatches for the preview strip
        public SolidColorBrush SwatchDeep       => new SolidColorBrush(Theme.BackgroundDeep);
        public SolidColorBrush SwatchSurface    => new SolidColorBrush(Theme.BackgroundSurface);
        public SolidColorBrush SwatchAccent     => new SolidColorBrush(Theme.AccentPrimary);
        public SolidColorBrush SwatchUserBubble => new SolidColorBrush(Theme.UserBubble);
        public SolidColorBrush SwatchAiBubble   => new SolidColorBrush(Theme.AiBubble);

        public ThemePageItem(PocketTavernTheme theme) { Theme = theme; }
    }

    public sealed partial class ThemePage : Page
    {
        private readonly ObservableCollection<ThemePageItem> _items
            = new ObservableCollection<ThemePageItem>();
        private bool _suppressToggle;
        private bool _busy;

        public ThemePage()
        {
            this.InitializeComponent();
            ThemeList.ItemsSource = _items;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _suppressToggle = true;
            MusicToggle.IsOn = AppPreferences.ThemeMusicEnabled;
            _suppressToggle = false;
            Refresh();
        }

        private void Refresh()
        {
            _items.Clear();
            foreach (var theme in App.Theme.Available)
                _items.Add(new ThemePageItem(theme));
        }

        private void ShowError(string message)
        {
            ImportErrorText.Text = message ?? "";
            ImportErrorText.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void OnThemeClicked(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is ThemePageItem item && !item.IsActive)
            {
                App.Theme.Apply(item.Theme);
                // Rebuild list so checkmarks update
                Refresh();
            }
        }

        private async void OnDeleteClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!((sender as FrameworkElement)?.Tag is ThemePageItem item) || item.Theme.IsBuiltIn) return;
                var confirm = new ContentDialog
                {
                    Title = "Delete \"" + item.Name + "\"?",
                    Content = "This will permanently remove the theme file.",
                    PrimaryButtonText = "Delete",
                    SecondaryButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Secondary
                };
                if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
                App.Theme.DeleteTheme(item.Theme.Key);
                Refresh();
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
            }
        }

        private async void OnImportClick(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            _busy = true;
            try
            {
                var picker = new FileOpenPicker
                {
                    ViewMode = PickerViewMode.List,
                    SuggestedStartLocation = PickerLocationId.Downloads
                };
                picker.FileTypeFilter.Add(".json");
                picker.FileTypeFilter.Add(".zip");

                var file = await picker.PickSingleFileAsync();
                if (file == null) return;

                ImportButton.IsEnabled = false;
                var id = await App.Theme.ImportThemeFileAsync(file);
                App.Theme.Apply(id);
                ShowError(null);
                Refresh();
            }
            catch (Exception ex)
            {
                ShowError(string.IsNullOrEmpty(ex.Message) ? "Import failed" : ex.Message);
            }
            finally
            {
                ImportButton.IsEnabled = true;
                _busy = false;
            }
        }

        private void OnMusicToggled(object sender, RoutedEventArgs e)
        {
            if (_suppressToggle) return;
            AppPreferences.ThemeMusicEnabled = MusicToggle.IsOn;
            // Music only plays on the home screen; switching it off must also drop a loaded track.
            if (!MusicToggle.IsOn) App.Theme.Music.Stop();
        }

        private void OnBackClick(object sender, RoutedEventArgs e)
            => App.Navigation.GoBack();

        private void OnCreateThemeClick(object sender, RoutedEventArgs e)
            => App.Navigation.NavigateToThemeBuilder();
    }
}
