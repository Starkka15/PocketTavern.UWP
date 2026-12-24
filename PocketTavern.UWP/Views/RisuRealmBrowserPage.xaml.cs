using System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using PocketTavern.UWP.Services;

namespace PocketTavern.UWP.Views
{
    /// <summary>
    /// RisuRealm card browser. The site runs in a WebView and supplies its own search,
    /// paging and preview; card downloads are caught and imported as characters.
    /// </summary>
    public sealed partial class RisuRealmBrowserPage : Page
    {
        private const string StartUrl = "https://realm.risuai.net/";
        private readonly CardSiteBrowser _browser;

        public RisuRealmBrowserPage()
        {
            this.InitializeComponent();
            _browser = new CardSiteBrowser(Web, "RisuRealm", StartUrl, IsCardUrl, false, SetBusy);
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

        private static bool Has(string url, string part)
            => url.IndexOf(part, StringComparison.Ordinal) >= 0;

        private static bool IsCardUrl(string url)
        {
            return Has(url, "/api/v1/download/")
                || (Has(url, "/download/") &&
                    (Has(url, ".charx") || Has(url, ".png") || Has(url, "charx") || Has(url, "png-v")));
        }
    }
}
