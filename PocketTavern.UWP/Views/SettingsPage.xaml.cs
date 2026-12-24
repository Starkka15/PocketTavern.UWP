using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using PocketTavern.UWP.ViewModels;

namespace PocketTavern.UWP.Views
{
    public sealed partial class SettingsPage : Page
    {
        private readonly SettingsViewModel _vm = new SettingsViewModel();

        public SettingsPage()
        {
            this.InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _vm.Load();
            ConnectionStatusLabel.Text = _vm.ConnectionStatusText;
            UpdateLanguageSubtitle();
        }

        // ── Language ──────────────────────────────────────────────────────────

        private void UpdateLanguageSubtitle()
            => LanguageSubtitle.Text = PocketTavern.UWP.Data.AppPreferences.DisplayNameFor(
                   PocketTavern.UWP.Data.AppPreferences.AppLanguage);

        private async void OnLanguageClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var current = PocketTavern.UWP.Data.AppPreferences.AppLanguage;
                var panel = new StackPanel();
                var radios = new System.Collections.Generic.List<RadioButton>();
                foreach (var tag in PocketTavern.UWP.Data.AppPreferences.AvailableLanguages)
                {
                    var radio = new RadioButton
                    {
                        Content = PocketTavern.UWP.Data.AppPreferences.DisplayNameFor(tag),
                        Tag = tag,
                        GroupName = "AppLanguage",
                        IsChecked = tag == current
                    };
                    radios.Add(radio);
                    panel.Children.Add(radio);
                }
                var aiToggle = new CheckBox
                {
                    Content = "AI responds in selected language",
                    IsChecked = PocketTavern.UWP.Data.AppPreferences.AiRespondsInLanguage,
                    Margin = new Thickness(0, 12, 0, 0)
                };
                panel.Children.Add(aiToggle);
                panel.Children.Add(new TextBlock
                {
                    Text = "The app's own menus are in English for now. With the box checked, the AI is asked to write in this language. More languages are under Context Settings.",
                    TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.7,
                    Margin = new Thickness(0, 8, 0, 0)
                });

                var dialog = new ContentDialog
                {
                    Title = "Language",
                    Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                    PrimaryButtonText = "OK",
                    SecondaryButtonText = "Cancel"
                };
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

                var wasOn = PocketTavern.UWP.Data.AppPreferences.AiRespondsInLanguage;
                var isOn = aiToggle.IsChecked == true;
                var changed = isOn != wasOn;
                PocketTavern.UWP.Data.AppPreferences.AiRespondsInLanguage = isOn;
                foreach (var radio in radios)
                {
                    if (radio.IsChecked == true)
                    {
                        var tag = radio.Tag as string ?? "";
                        if (tag != current)
                        {
                            PocketTavern.UWP.Data.AppPreferences.AppLanguage = tag;
                            changed = true;
                        }
                        break;
                    }
                }
                // The chat prompt reads the response language from Context Settings' store.
                // Only touch it when something was changed here, so a finer choice made in
                // Context Settings is not overwritten by just opening this dialog.
                if (changed) PocketTavern.UWP.Data.AppPreferences.ApplyLanguageToAiResponses();
                UpdateLanguageSubtitle();
            }
            catch (System.Exception ex)
            {
                PocketTavern.UWP.Services.DebugLogger.Log("[Settings] language dialog failed: " + ex.Message);
            }
        }

        private void OnBackClick(object sender, RoutedEventArgs e)      => App.Navigation.GoBack();
        private void OnApiConfigClick(object sender, RoutedEventArgs e) => App.Navigation.NavigateToApiConfig();
        private void OnTextGenClick(object sender, RoutedEventArgs e)            => App.Navigation.NavigateToTextGen();
        private void OnOaiPresetClick(object sender, RoutedEventArgs e)         => App.Navigation.NavigateToOaiPreset();
        private void OnFormattingClick(object sender, RoutedEventArgs e)         => App.Navigation.NavigateToFormatting();
        private void OnContextSettingsClick(object sender, RoutedEventArgs e)    => App.Navigation.NavigateToContextSettings();
        private void OnWorldInfoClick(object sender, RoutedEventArgs e)          => App.Navigation.NavigateToWorldInfo();
        private void OnPersonaClick(object sender, RoutedEventArgs e)            => App.Navigation.NavigateToPersona();
        private void OnAppearanceClick(object sender, RoutedEventArgs e)         => App.Navigation.NavigateToTheme();
        private void OnExtensionsClick(object sender, RoutedEventArgs e)         => App.Navigation.NavigateToExtensions();
        private void OnConnectionProfilesClick(object sender, RoutedEventArgs e) => App.Navigation.NavigateToConnectionProfiles();
        private void OnCardSearchClick(object sender, RoutedEventArgs e)         => App.Navigation.NavigateToCharaVault();
        private void OnImageGenClick(object sender, RoutedEventArgs e)           => App.Navigation.NavigateToImageGenSettings();
        private void OnTtsClick(object sender, RoutedEventArgs e)                => App.Navigation.NavigateToTtsSettings();
        private void OnDebugLogClick(object sender, RoutedEventArgs e)           => App.Navigation.NavigateToDebugLog();
        private void OnStorageBrowserClick(object sender, RoutedEventArgs e)     => App.Navigation.NavigateToStorageBrowser();
        private void OnStImportClick(object sender, RoutedEventArgs e)           => App.Navigation.NavigateToStImport();
        private void OnExportClick(object sender, RoutedEventArgs e)             => App.Navigation.NavigateToBackupExport();
        private void OnHelpClick(object sender, RoutedEventArgs e)               => App.Navigation.NavigateToSetupGuide();
    }
}
