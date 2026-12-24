using System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using PocketTavern.UWP.Services;

namespace PocketTavern.UWP.Views
{
    /// <summary>
    /// Chub card browser. The site runs in a WebView and supplies its own search,
    /// paging and preview; card downloads are caught and imported as characters.
    /// </summary>
    public sealed partial class ChubBrowserPage : Page
    {
        private const string StartUrl = "https://chub.ai/";
        private readonly CardSiteBrowser _browser;

        public ChubBrowserPage()
        {
            this.InitializeComponent();
            _browser = new CardSiteBrowser(Web, "Chub", StartUrl, IsCardUrl, true, SetBusy);
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _browser.Start();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            _browser.Stop();
        }

        private void SetBusy(bool busy)
        {
            BusyRing.IsActive = busy;
            BusyOverlay.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        }

        // Back steps through the site's history first, then leaves the browser.
        private void OnBackClick(object sender, RoutedEventArgs e)
        {
            if (!_browser.TryGoBack()) App.Navigation.GoBack();
        }

        // Cards are served from avatars.charhub.io/avatars/<creator>/<slug>/chara_card_v2.png.
        // Avatar thumbnails are left alone so the browse grid does not start imports.
        private static bool IsCardUrl(string url)
        {
            var lower = url.ToLowerInvariant();
            string host;
            try { host = new Uri(lower).Host; } catch { host = ""; }
            if (host.IndexOf("avatars.charhub.io", StringComparison.Ordinal) < 0 &&
                host.IndexOf("chub.ai", StringComparison.Ordinal) < 0)
                return false;
            return lower.IndexOf("chara_card", StringComparison.Ordinal) >= 0
                || lower.IndexOf("/download", StringComparison.Ordinal) >= 0
                || lower.EndsWith(".charx", StringComparison.Ordinal);
        }
    }
}
