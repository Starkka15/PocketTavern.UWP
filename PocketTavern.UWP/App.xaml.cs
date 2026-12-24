using System;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using PocketTavern.UWP.Data;
using PocketTavern.UWP.Services;

namespace PocketTavern.UWP
{
    sealed partial class App : Application
    {
        public static SettingsStorage Settings { get; private set; }
        public static CharacterStorage Characters { get; private set; }
        public static ChatStorage Chats { get; private set; }
        public static ConnectionProfileStorage ConnectionProfiles { get; private set; }
        public static PresetStorage Presets { get; private set; }
        public static GroupStorage Groups { get; private set; }
        public static SpriteStorage Sprites { get; private set; }
        public static NavigationService Navigation { get; private set; }
        public static ThemeManager Theme { get; private set; }

        /// <summary>The JavaScript extension sandbox.</summary>
        public static JsExtensionHost Extensions { get; private set; }

        /// <summary>Coordinator for native (Quick Reply, Regex, Token Counter) and JS extensions.</summary>
        public static ExtensionManager ExtensionManager { get; private set; }

        /// <summary>
        /// Page-level Back handlers (e.g. a site browser's own history). The global Back handler
        /// asks them, newest first, before it navigates the frame back. Each returns true when it
        /// used the Back press. Register on page entry, remove on page exit (UI thread).
        /// </summary>
        public static readonly System.Collections.Generic.List<Func<bool>> BackInterceptors =
            new System.Collections.Generic.List<Func<bool>>();

        private static Exception _startupException;

        private Frame _rootFrame;

        public App()
        {
            this.UnhandledException += OnUnhandledException;
            try
            {
                this.InitializeComponent();
                this.Suspending += OnSuspending;

                Settings = new SettingsStorage();
                Characters = new CharacterStorage();
                Chats = new ChatStorage();
                ConnectionProfiles = new ConnectionProfileStorage();
                Presets = new PresetStorage();
                Groups = new GroupStorage();
                Sprites = new SpriteStorage();
                Navigation = new NavigationService();
                Theme = new ThemeManager();
                Extensions = new JsExtensionHost();
                ExtensionManager = new ExtensionManager(Extensions);
            }
            catch (Exception ex)
            {
                _startupException = ex;
            }
        }

        private async void OnUnhandledException(object sender, Windows.UI.Xaml.UnhandledExceptionEventArgs e)
        {
            e.Handled = true;
            try
            {
                DebugLogger.LogError("App", "Unhandled exception", e.Exception);
                var dialog = new Windows.UI.Popups.MessageDialog(e.Exception?.ToString() ?? e.Message, "Unhandled Error");
                await dialog.ShowAsync();
            }
            catch { /* a second dialog or a dead window must not take the app down (V28) */ }
        }

        protected override async void OnLaunched(LaunchActivatedEventArgs e)
        {
            try
            {
                if (_startupException != null)
                {
                    Window.Current.Content = new Frame();
                    Window.Current.Activate();
                    var dialog = new Windows.UI.Popups.MessageDialog(_startupException.ToString(), "Startup Error");
                    await dialog.ShowAsync();
                    return;
                }

                if (_rootFrame == null)
                {
                    var rootFrame = new Frame();
                    rootFrame.NavigationFailed += OnNavigationFailed;

                    // Initialize database
                    DatabaseHelper.Initialize();

                    // Start (or keep off) the debug log according to the saved preference
                    DebugLogger.Init();

                    // Copy bundled presets to local storage on first launch
                    await Presets.SeedBundledPresetsAsync();

                    // Load and apply selected theme before showing any UI
                    await Theme.InitializeAsync(Settings.GetThemeKey());

                    // The JS extension sandbox lives beside the navigation frame, not inside a page,
                    // so it (and every extension's in-memory state) survives page navigation.
                    // 1x1 and transparent rather than collapsed, so scripts keep running.
                    var sandbox = new WebView
                    {
                        Width = 1,
                        Height = 1,
                        Opacity = 0,
                        IsHitTestVisible = false,
                        HorizontalAlignment = HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Top
                    };
                    var root = new Grid();
                    root.Children.Add(sandbox);
                    root.Children.Add(rootFrame);

                    _rootFrame = rootFrame;
                    Window.Current.Content = root;
                    Navigation.SetFrame(rootFrame);

                    // Hardware Back (and the tablet-mode Back button)
                    Windows.UI.Core.SystemNavigationManager.GetForCurrentView().BackRequested += OnBackRequested;

                    Extensions.InitializeAppLevel(sandbox);
                    // Not awaited: the first page must not wait for extension scripts. LoadAsync
                    // catches and logs its own failures.
                    var extensionsLoading = ExtensionManager.LoadAsync();
                }

                if (e.PrelaunchActivated == false)
                {
                    if (_rootFrame.Content == null)
                        _rootFrame.Navigate(typeof(Views.MainPage), e.Arguments);
                    Window.Current.Activate();
                }
            }
            catch (Exception ex)
            {
                // V28: nothing may escape an async void handler
                try
                {
                    if (Window.Current.Content == null) Window.Current.Content = new Frame();
                    Window.Current.Activate();
                    var dialog = new Windows.UI.Popups.MessageDialog(ex.ToString(), "Startup Error");
                    await dialog.ShowAsync();
                }
                catch { }
            }
        }

        /// <summary>
        /// Global Back: close what is on top first (image viewer, dialog, menu), then let the
        /// current page use it (BackInterceptors), then go back one page. On the first page the
        /// press is left unhandled, so the system leaves the app as usual.
        /// This handler is subscribed before any page-level one, so it runs first; the image
        /// viewer's and the site browsers' own handlers then see the press already handled.
        /// </summary>
        private void OnBackRequested(object sender, Windows.UI.Core.BackRequestedEventArgs e)
        {
            try
            {
                if (e.Handled) return;

                if (Controls.ImageViewer.IsOpen)
                {
                    Controls.ImageViewer.Close();
                    e.Handled = true;
                    return;
                }

                if (CloseTopOverlay())
                {
                    e.Handled = true;
                    return;
                }

                for (int i = BackInterceptors.Count - 1; i >= 0; i--)
                {
                    bool used = false;
                    try { used = BackInterceptors[i](); } catch { }
                    if (used)
                    {
                        e.Handled = true;
                        return;
                    }
                }

                if (_rootFrame != null && _rootFrame.CanGoBack)
                {
                    _rootFrame.GoBack();
                    e.Handled = true;
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("App", "Back handling failed", ex);
            }
        }

        /// <summary>Close one open dialog or flyout. Toasts are left alone. True when something was closed.</summary>
        private static bool CloseTopOverlay()
        {
            try
            {
                var popups = Windows.UI.Xaml.Media.VisualTreeHelper.GetOpenPopups(Window.Current);
                if (popups == null) return false;
                foreach (var popup in popups)
                {
                    if (popup == null || Equals(popup.Tag, Controls.ToastOverlay.PopupTag)) continue;
                    if (popup.Child is ContentDialog dialog) dialog.Hide();
                    else popup.IsOpen = false;
                    return true;
                }
            }
            catch { }
            return false;
        }

        void OnNavigationFailed(object sender, NavigationFailedEventArgs e)
        {
            throw new Exception("Failed to load Page " + e.SourcePageType.FullName);
        }

        private void OnSuspending(object sender, SuspendingEventArgs e)
        {
            var deferral = e.SuspendingOperation.GetDeferral();
            try
            {
                // Extension variables are written with a short delay; do not lose the last change
                Extensions?.FlushVars();
            }
            catch { }
            finally
            {
                deferral.Complete();
            }
        }
    }
}
