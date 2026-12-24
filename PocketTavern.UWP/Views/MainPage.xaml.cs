using System;
using System.Collections.Generic;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using Windows.UI.Xaml.Shapes;
using PocketTavern.UWP.Models;
using PocketTavern.UWP.Services;
using PocketTavern.UWP.ViewModels;

namespace PocketTavern.UWP.Views
{
    public sealed partial class MainPage : Page
    {
        private readonly MainViewModel _vm = new MainViewModel();

        // ── Theme effects (particles + music) ────────
        private ParticleRenderer _particleRenderer;
        private bool _themeEffectsActive;

        public MainPage()
        {
            this.InitializeComponent();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            try
            {
                // The JS extension sandbox lives in App (app lifetime); this page only lists its panels.
                App.Extensions.PanelRegistrationsChanged += OnPanelRegistrationsChanged;
                RebuildExtensionPanelCards();

                await _vm.LoadAsync();
                ConnectionLabel.Text = _vm.ApiDisplayName;
                ApplyThemeAssets();

                await CheckForUpdatesAsync();
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[MainPage] OnNavigatedTo failed: {ex.Message}", LogLevel.Error);
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            App.Extensions.PanelRegistrationsChanged -= OnPanelRegistrationsChanged;
            StopThemeEffects();
        }

        // ── Extension panels ──────────────────────────────────────────────────

        private void OnPanelRegistrationsChanged(object sender, EventArgs e)
        {
            try { RebuildExtensionPanelCards(); }
            catch (Exception ex) { DebugLogger.Log($"[MainPage] panel cards: {ex.Message}", LogLevel.Error); }
        }

        /// <summary>One card per panel an extension registered, below Settings (as on Android).</summary>
        private void RebuildExtensionPanelCards()
        {
            ExtensionPanelCards.Children.Clear();
            var accent  = (Brush)Application.Current.Resources["AccentPrimaryBrush"];
            var cardBg  = (Brush)Application.Current.Resources["BackgroundCardBrush"];

            foreach (var panel in App.Extensions.GetPanelRegistrations().Values)
            {
                var extensionId = panel.ExtensionId;

                var icon = new Grid { Width = 64, Height = 64, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                icon.Children.Add(new Ellipse { Width = 64, Height = 64, Fill = accent, Opacity = 0.10 });
                icon.Children.Add(new Ellipse { Width = 46, Height = 46, Fill = accent, Opacity = 0.30 });
                icon.Children.Add(new TextBlock
                {
                    Text = "\uEA86", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 26,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    Foreground = accent
                });

                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
                text.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrEmpty(panel.Title) ? extensionId : panel.Title,
                    Style = (Style)Application.Current.Resources["TitleTextStyle"], FontSize = 18,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                text.Children.Add(new TextBlock
                {
                    Text = "Extension panel",
                    Style = (Style)Application.Current.Resources["SubtitleTextStyle"],
                    Margin = new Thickness(0, 3, 0, 0)
                });
                Grid.SetColumn(text, 1);

                var grid = new Grid { Padding = new Thickness(20, 16, 20, 16) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.Children.Add(icon);
                grid.Children.Add(text);

                var button = new Button
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Background = new SolidColorBrush(Windows.UI.Colors.Transparent),
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(0),
                    Content = new Border
                    {
                        Background = cardBg, Opacity = 0.85, CornerRadius = new CornerRadius(16),
                        BorderBrush = accent, BorderThickness = new Thickness(1.5),
                        Child = grid
                    }
                };
                button.Click += (s, a) => App.Navigation.NavigateToExtensionPanel(extensionId);
                ExtensionPanelCards.Children.Add(button);
            }

            ExtensionPanelCards.Visibility = ExtensionPanelCards.Children.Count > 0
                ? Visibility.Visible : Visibility.Collapsed;
        }

        // ── Update check ──────────────────────────────────────────────────────

        /// <summary>Once per app session: offer the newer GitHub release, if there is one.</summary>
        private async System.Threading.Tasks.Task CheckForUpdatesAsync()
        {
            var update = await UpdateChecker.CheckAsync();
            if (update == null) return;
            if (Frame == null || Frame.Content != this) return;

            var body = new StackPanel();
            body.Children.Add(new TextBlock
            {
                Text = "A new version of PocketTavern is available!",
                TextWrapping = TextWrapping.Wrap
            });
            body.Children.Add(new TextBlock
            {
                Text = "Current: v" + update.CurrentVersion, FontSize = 12, Margin = new Thickness(0, 8, 0, 0),
                Foreground = (Brush)Application.Current.Resources["TextSecondaryBrush"]
            });
            body.Children.Add(new TextBlock
            {
                Text = "Latest: v" + update.LatestVersion, FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["AccentPrimaryBrush"]
            });

            var dialog = new ContentDialog
            {
                Title = "Update Available",
                Content = body,
                PrimaryButtonText = "Download",
                SecondaryButtonText = "Later"
            };

            ContentDialogResult result;
            try { result = await dialog.ShowAsync(); }
            catch (Exception) { return; } // another dialog is already open

            if (result == ContentDialogResult.Primary && Uri.TryCreate(update.ReleaseUrl, UriKind.Absolute, out var uri))
                await Windows.System.Launcher.LaunchUriAsync(uri);
        }

        // ── Theme assets ──────────────────────────────────────────────────────

        private void ApplyThemeAssets()
        {
            try
            {
                // OnNavigatedTo awaits before calling this; do nothing if the page was left meanwhile.
                if (Frame == null || Frame.Content != this) return;

                var theme = App.Theme.Current;

                // Background image (sand_and_sea animated GIF etc.)
                var bgUri = theme.HasBackgroundImage ? ThemeManager.ToAppUri(theme.BackgroundImagePath) : null;
                if (bgUri != null && System.IO.File.Exists(theme.BackgroundImagePath))
                {
                    try
                    {
                        ThemeBackground.Source  = new BitmapImage(bgUri);
                        ThemeBackground.Stretch = ThemeManager.ToStretch(theme.BackgroundScaleMode);
                        ThemeBackground.Opacity = theme.BackgroundOpacity;
                        ThemeBackground.Visibility = Visibility.Visible;
                    }
                    catch { ThemeBackground.Visibility = Visibility.Collapsed; }
                }
                else
                {
                    ThemeBackground.Source = null;
                    ThemeBackground.Visibility = Visibility.Collapsed;
                }

                // Logo: the theme's own image, or the default logo (optionally tinted)
                ThemeLogo.Visibility   = Visibility.Visible;
                DefaultLogo.Visibility = Visibility.Collapsed;
                var defaultLogoUri = new Uri("ms-appx:///Assets/logo_pockettavern.png");
                var logoUri = theme.HasLogo ? ThemeManager.ToAppUri(theme.LogoPath) : null;
                if (logoUri != null && System.IO.File.Exists(theme.LogoPath))
                {
                    try { ThemeLogo.Source = new BitmapImage(logoUri); }
                    catch { ThemeLogo.Source = new BitmapImage(defaultLogoUri); }
                }
                else
                {
                    ThemeLogo.Source = new BitmapImage(defaultLogoUri);
                }

                // Particles
                if (_particleRenderer == null)
                    _particleRenderer = new ParticleRenderer(ParticleCanvas);
                _particleRenderer.Start(theme.ParticleEffect, theme.AccentPrimary);

                // Theme music plays on the main menu only
                _themeEffectsActive = true;
                var ignored = StartThemeMusicAsync(theme, logoUri == null);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[MainPage] ApplyThemeAssets failed: " + ex.Message);
            }
        }

        private async System.Threading.Tasks.Task StartThemeMusicAsync(PocketTavernTheme theme, bool usesDefaultLogo)
        {
            try
            {
                await App.Theme.StartMusicAsync();
                if (!_themeEffectsActive) App.Theme.PauseMusic();   // left the page while the track was loading

                if (usesDefaultLogo && theme.LogoTint.HasValue)
                {
                    var tinted = await ThemeManager.CreateTintedLogoAsync(theme.LogoTint.Value);
                    if (tinted != null && _themeEffectsActive && App.Theme.Current == theme)
                        ThemeLogo.Source = tinted;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[MainPage] Theme music failed: " + ex.Message);
            }
        }

        private void StopThemeEffects()
        {
            _themeEffectsActive = false;
            _particleRenderer?.Stop();
            App.Theme.PauseMusic();
        }

        // ── Navigation ────────────────────────────────────────────────────────

        private void OnCharactersClick(object sender, RoutedEventArgs e)
            => App.Navigation.NavigateToCharacters();

        private void OnRecentChatsClick(object sender, RoutedEventArgs e)
            => App.Navigation.NavigateToRecentChats();

        private void OnCreateCharacterClick(object sender, RoutedEventArgs e)
            => App.Navigation.NavigateToCreateCharacter();

        private void OnCardSearchClick(object sender, RoutedEventArgs e)
        {
            // Card search — CharaVault, Chub, RisuRealm or BotBooru
            switch (CardSourceCombo.SelectedIndex)
            {
                case 1:  App.Navigation.NavigateToChubBrowser(); break;
                case 2:  App.Navigation.NavigateToRisuRealmBrowser(); break;
                case 3:  App.Navigation.NavigateToBotBooruBrowser(); break;
                default: App.Navigation.NavigateToCharaVault(); break;
            }
        }

        private void OnSettingsClick(object sender, RoutedEventArgs e)
            => App.Navigation.NavigateToSettings();
    }
}
