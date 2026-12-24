using System;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace PocketTavern.UWP.Services
{
    /// <summary>
    /// Drives a WebView that shows a card site (Chub, RisuRealm, BotBooru) and imports
    /// the card files the site hands out. Port of the Android WebView browsers: the site
    /// supplies search, paging and preview; the app only catches the card download.
    /// </summary>
    public sealed class CardSiteBrowser
    {
        // Same user agent the Android browsers set on their WebView and on card downloads.
        public const string UserAgent =
            "Mozilla/5.0 (Linux; Android 10; Mobile) AppleWebKit/537.36 (KHTML, like Gecko) " +
            "Chrome/120.0.0.0 Mobile Safari/537.36";

        // Catches blob: downloads, which never reach the navigation or download events.
        // The page side queues the file as base64; the host polls the queue.
        private const string BlobHookJs =
            "(function(){" +
            "if(window.__ptBlobHooked){return 'ok';}" +
            "window.__ptBlobHooked=true;window.__ptBlobQueue=[];" +
            "var store={};" +
            "var oc=URL.createObjectURL,orv=URL.revokeObjectURL;" +
            "URL.createObjectURL=function(b){var u=oc.call(URL,b);try{if(b instanceof Blob){store[u]=b;}}catch(e){}return u;};" +
            "URL.revokeObjectURL=function(u){setTimeout(function(){delete store[u];},5000);return orv.call(URL,u);};" +
            "function send(blob){var r=new FileReader();r.onloadend=function(){var s=String(r.result||'');var i=s.indexOf(',');if(i>=0){window.__ptBlobQueue.push(s.substring(i+1));}};r.readAsDataURL(blob);}" +
            "function handle(a){try{var h=a&&a.href;if(a&&a.hasAttribute&&a.hasAttribute('download')&&h&&h.indexOf('blob:')===0&&store[h]){send(store[h]);return true;}}catch(e){}return false;}" +
            "var ocl=HTMLAnchorElement.prototype.click;" +
            "HTMLAnchorElement.prototype.click=function(){if(handle(this)){return;}return ocl.apply(this,arguments);};" +
            "document.addEventListener('click',function(e){var t=e.target;while(t&&t.tagName!=='A'){t=t.parentElement;}if(t&&handle(t)){e.preventDefault();e.stopPropagation();}},true);" +
            "try{if(navigator.msSaveBlob){navigator.msSaveBlob=function(b){send(b);return true;};}" +
            "if(navigator.msSaveOrOpenBlob){navigator.msSaveOrOpenBlob=function(b){send(b);return true;};}}catch(e){}" +
            "return 'ok';})()";

        private const string BlobPollJs =
            "(function(){var q=window.__ptBlobQueue;if(q&&q.length){return q.shift();}return '';})()";

        private static readonly HttpClient _http = CreateHttpClient();

        private static HttpClient CreateHttpClient()
        {
            // Cookies are passed by hand from the WebView's jar, as Android does.
            var handler = new HttpClientHandler { UseCookies = false };
            return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(150) };
        }

        private readonly WebView _web;
        private readonly string _tag;
        private readonly string _startUrl;
        private readonly Func<string, bool> _isCardUrl;
        private readonly bool _useBlobHook;
        private readonly Action<bool> _setBusy;
        private DispatcherTimer _pollTimer;
        private bool _started;
        private Func<bool> _backInterceptor;
        private bool _importing;
        private bool _polling;
        private bool _dialogOpen;

        public CardSiteBrowser(WebView web, string tag, string startUrl,
            Func<string, bool> isCardUrl, bool useBlobHook, Action<bool> setBusy)
        {
            _web = web;
            _backInterceptor = TryGoBack;
            _tag = tag;
            _startUrl = startUrl;
            _isCardUrl = isCardUrl;
            _useBlobHook = useBlobHook;
            _setBusy = setBusy;
        }

        public void Start()
        {
            if (_started) return;
            _started = true;

            _web.NavigationStarting += OnNavigationStarting;
            _web.NavigationCompleted += OnNavigationCompleted;
            _web.DOMContentLoaded += OnDomContentLoaded;
            _web.NewWindowRequested += OnNewWindowRequested;
            _web.UnviewableContentIdentified += OnUnviewableContent;
            SystemNavigationManager.GetForCurrentView().BackRequested += OnBackRequested;
            // The global Back handler in App runs first; let it use the site history before leaving the page
            if (!App.BackInterceptors.Contains(_backInterceptor)) App.BackInterceptors.Add(_backInterceptor);

            if (_useBlobHook)
            {
                _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
                _pollTimer.Tick += OnPollTick;
                _pollTimer.Start();
            }

            try
            {
                var request = new Windows.Web.Http.HttpRequestMessage(
                    Windows.Web.Http.HttpMethod.Get, new Uri(_startUrl));
                request.Headers.TryAppendWithoutValidation("User-Agent", UserAgent);
                _web.NavigateWithHttpRequestMessage(request);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError(_tag, "Could not open site", ex);
                try { _web.Navigate(new Uri(_startUrl)); } catch { }
            }
        }

        public void Stop()
        {
            if (!_started) return;
            _started = false;

            _web.NavigationStarting -= OnNavigationStarting;
            _web.NavigationCompleted -= OnNavigationCompleted;
            _web.DOMContentLoaded -= OnDomContentLoaded;
            _web.NewWindowRequested -= OnNewWindowRequested;
            _web.UnviewableContentIdentified -= OnUnviewableContent;
            SystemNavigationManager.GetForCurrentView().BackRequested -= OnBackRequested;
            App.BackInterceptors.Remove(_backInterceptor);

            if (_pollTimer != null)
            {
                _pollTimer.Stop();
                _pollTimer.Tick -= OnPollTick;
                _pollTimer = null;
            }
            try { _web.NavigateToString(""); } catch { }
        }

        /// <summary>Goes back in the site's history. False when there is none.</summary>
        public bool TryGoBack()
        {
            try
            {
                if (_web.CanGoBack)
                {
                    _web.GoBack();
                    return true;
                }
            }
            catch { }
            return false;
        }

        private void OnBackRequested(object sender, BackRequestedEventArgs e)
        {
            if (e.Handled) return;
            if (TryGoBack()) e.Handled = true;
        }

        private static bool IsBlob(string url)
            => url != null && url.StartsWith("blob:", StringComparison.OrdinalIgnoreCase);

        private bool Matches(string url)
        {
            try { return !string.IsNullOrEmpty(url) && !IsBlob(url) && _isCardUrl(url); }
            catch { return false; }
        }

        private async void OnNavigationStarting(WebView sender, WebViewNavigationStartingEventArgs args)
        {
            try
            {
                var url = args.Uri?.AbsoluteUri;
                if (!Matches(url)) return;
                args.Cancel = true;
                await ImportFromUrlAsync(url);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError(_tag, "Navigation check failed", ex);
            }
        }

        private async void OnNewWindowRequested(WebView sender, WebViewNewWindowRequestedEventArgs args)
        {
            try
            {
                // One view only: links that ask for a new window open in place.
                args.Handled = true;
                var url = args.Uri?.AbsoluteUri;
                if (string.IsNullOrEmpty(url) || IsBlob(url)) return;
                if (Matches(url)) await ImportFromUrlAsync(url);
                else _web.Navigate(args.Uri);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError(_tag, "New window request failed", ex);
            }
        }

        private async void OnUnviewableContent(WebView sender, WebViewUnviewableContentIdentifiedEventArgs args)
        {
            try
            {
                // The download listener: anything the view cannot show is a file download.
                var url = args.Uri?.AbsoluteUri;
                if (string.IsNullOrEmpty(url) || IsBlob(url)) return;
                await ImportFromUrlAsync(url);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError(_tag, "Download failed", ex);
            }
        }

        private async void OnDomContentLoaded(WebView sender, WebViewDOMContentLoadedEventArgs args)
        {
            try { await InjectHookAsync(); }
            catch { }
        }

        private async void OnNavigationCompleted(WebView sender, WebViewNavigationCompletedEventArgs args)
        {
            try
            {
                if (!args.IsSuccess)
                    DebugLogger.Log("[" + _tag + "] load error " + args.WebErrorStatus + " " + args.Uri, LogLevel.Error);
                await InjectHookAsync();
            }
            catch { }
        }

        private async Task InjectHookAsync()
        {
            if (!_useBlobHook || !_started) return;
            try { await _web.InvokeScriptAsync("eval", new[] { BlobHookJs }); }
            catch { /* page not ready or script blocked */ }
        }

        private async void OnPollTick(object sender, object e)
        {
            if (_polling || _importing || !_started) return;
            _polling = true;
            try
            {
                string base64 = null;
                try { base64 = await _web.InvokeScriptAsync("eval", new[] { BlobPollJs }); }
                catch { }
                if (!string.IsNullOrEmpty(base64))
                {
                    byte[] bytes;
                    try { bytes = Convert.FromBase64String(base64); }
                    catch (Exception ex)
                    {
                        await ShowDialogAsync("Import failed", ex.Message);
                        return;
                    }
                    await ImportBytesAsync(bytes);
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError(_tag, "Blob import failed", ex);
            }
            finally
            {
                _polling = false;
            }
        }

        private async Task ImportFromUrlAsync(string url)
        {
            if (_importing) return;
            _importing = true;
            _setBusy(true);
            string name = null;
            string error = null;
            try
            {
                var cookies = GetCookieHeader(url);
                var bytes = await DownloadAsync(url, cookies);
                name = await SaveCardAsync(bytes);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError(_tag, "Import failed for " + url, ex);
                error = string.IsNullOrEmpty(ex.Message) ? "Unknown error" : ex.Message;
            }
            finally
            {
                _importing = false;
                _setBusy(false);
            }
            if (error != null) await ShowDialogAsync("Import failed", error);
            else await ShowDialogAsync("Imported", "Added to characters: " + name);
        }

        private async Task ImportBytesAsync(byte[] bytes)
        {
            if (_importing) return;
            _importing = true;
            _setBusy(true);
            string name = null;
            string error = null;
            try
            {
                name = await SaveCardAsync(bytes);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError(_tag, "Blob import failed", ex);
                error = string.IsNullOrEmpty(ex.Message) ? "Unknown error" : ex.Message;
            }
            finally
            {
                _importing = false;
                _setBusy(false);
            }
            if (error != null) await ShowDialogAsync("Import failed", error);
            else await ShowDialogAsync("Imported", "Added to characters: " + name);
        }

        private static async Task<string> SaveCardAsync(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) throw new Exception("Downloaded file is empty");
            var stem = await App.Characters.ImportCharacterCardBytesAsync(bytes);
            string name = null;
            try { name = App.Characters.GetCharacterNameSync(stem); } catch { }
            return string.IsNullOrEmpty(name) ? stem : name;
        }

        // The WebView and Windows.Web.Http share one cookie jar.
        private static string GetCookieHeader(string url)
        {
            try
            {
                var filter = new Windows.Web.Http.Filters.HttpBaseProtocolFilter();
                var cookies = filter.CookieManager.GetCookies(new Uri(url));
                var sb = new StringBuilder();
                foreach (var c in cookies)
                {
                    if (sb.Length > 0) sb.Append("; ");
                    sb.Append(c.Name).Append('=').Append(c.Value);
                }
                return sb.Length > 0 ? sb.ToString() : null;
            }
            catch
            {
                return null;
            }
        }

        // Plain GET with the browser user agent and the site's cookies, nothing else.
        private static async Task<byte[]> DownloadAsync(string url, string cookies)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                if (!string.IsNullOrEmpty(cookies))
                    request.Headers.TryAddWithoutValidation("Cookie", cookies);

                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(150)))
                using (var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cts.Token).ConfigureAwait(false))
                {
                    if ((int)response.StatusCode != 200)
                        throw new Exception("HTTP " + (int)response.StatusCode);
                    return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                }
            }
        }

        private async Task ShowDialogAsync(string title, string message)
        {
            if (_dialogOpen) return;
            _dialogOpen = true;
            try
            {
                var dialog = new ContentDialog
                {
                    Title = title,
                    Content = new TextBlock { Text = message ?? "", TextWrapping = TextWrapping.Wrap },
                    CloseButtonText = "OK",
                    RequestedTheme = ElementTheme.Dark
                };
                await dialog.ShowAsync();
            }
            catch (Exception ex)
            {
                DebugLogger.LogError(_tag, "Dialog failed", ex);
            }
            finally
            {
                _dialogOpen = false;
            }
        }
    }
}
