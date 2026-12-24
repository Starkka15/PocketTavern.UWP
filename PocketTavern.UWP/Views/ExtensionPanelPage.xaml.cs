using System;
using System.IO;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PocketTavern.UWP.Data;
using PocketTavern.UWP.Models;
using PocketTavern.UWP.Services;

namespace PocketTavern.UWP.Views
{
    /// <summary>
    /// Full-screen panel of a JS extension: either a page shipped in the extension's folder
    /// (the entry point the host detected, or browser.html / panel.html) or the HTML an
    /// extension passed to PT.registerPanel().
    /// </summary>
    public sealed partial class ExtensionPanelPage : Page
    {
        private string _extensionId;
        private ExtensionPanelRegistration _panel;

        public ExtensionPanelPage() { this.InitializeComponent(); }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            try
            {
                _extensionId = e.Parameter as string;
                if (string.IsNullOrEmpty(_extensionId))
                {
                    ShowEmpty("No extension specified.");
                    return;
                }

                _panel = ResolvePanel(_extensionId, out var title);
                PageTitle.Text = title ?? _extensionId;
                if (_panel == null)
                {
                    ShowEmpty($"Extension \"{PageTitle.Text}\" does not provide a panel UI.");
                    return;
                }
                LoadPanel();
            }
            catch (Exception ex)
            {
                ShowEmpty("The panel could not be opened: " + ex.Message);
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            PanelWebView.NavigationCompleted -= OnPanelNavigationCompleted;
            PanelWebView.NavigationFailed -= OnPanelNavigationFailed;
        }

        /// <summary>Find the panel: a registration made by the sandbox first, then well-known file names.</summary>
        private static ExtensionPanelRegistration ResolvePanel(string extensionId, out string title)
        {
            title = null;
            if (App.Extensions.GetPanelRegistrations().TryGetValue(extensionId, out var registered))
            {
                title = registered.Title;
                return registered;
            }

            var storage = new JsExtensionStorage();
            var ext = storage.ListExtensions().Find(x => x.Id == extensionId);
            if (ext == null) return null;
            title = ext.Name;

            var dir = storage.GetExtensionDir(ext);
            foreach (var name in new[] { "browser.html", "panel.html" })
            {
                if (File.Exists(Path.Combine(dir, name)))
                    return new ExtensionPanelRegistration
                    {
                        ExtensionId = ext.Id, Title = ext.Name, ExtensionDir = dir,
                        EntryPoint = name, Bundled = ext.Bundled
                    };
            }
            return null;
        }

        private void ShowEmpty(string message)
        {
            EmptyState.Visibility = Visibility.Visible;
            PanelWebView.Visibility = Visibility.Collapsed;
            ReloadBtn.Visibility = Visibility.Collapsed;
            EmptySubtext.Text = message;
        }

        private void LoadPanel()
        {
            EmptyState.Visibility = Visibility.Collapsed;
            PanelWebView.Visibility = Visibility.Visible;
            ReloadBtn.Visibility = Visibility.Visible;

            PanelWebView.NavigationCompleted -= OnPanelNavigationCompleted;
            PanelWebView.NavigationFailed -= OnPanelNavigationFailed;
            PanelWebView.NavigationCompleted += OnPanelNavigationCompleted;
            PanelWebView.NavigationFailed += OnPanelNavigationFailed;

            if (string.IsNullOrEmpty(_panel.ExtensionDir))
            {
                // Inline panel from PT.registerPanel({ title, html, css })
                var html =
                    "<!DOCTYPE html><html><head><meta charset='utf-8'>" +
                    "<meta name='viewport' content='width=device-width, initial-scale=1'>" +
                    "<style>" + (_panel.Css ?? "") + "</style></head><body>" +
                    (_panel.Html ?? "") + "</body></html>";
                PanelWebView.NavigateToString(html);
                return;
            }

            var entry = (_panel.EntryPoint ?? "browser.html").Replace('\\', '/').TrimStart('/');
            var prefix = _panel.Bundled
                ? "ms-appx-web:///Assets/Extensions/"
                : "ms-appdata:///local/js_extensions/";
            var uri = new Uri(prefix + Uri.EscapeDataString(_extensionId) + "/" + entry + (_panel.UrlParams ?? ""));
            PanelWebView.Navigate(uri);
        }

        private void OnPanelNavigationFailed(object sender, WebViewNavigationFailedEventArgs e)
        {
            // V33: a failed load must not look like an empty panel
            DebugLogger.Log($"[ExtensionPanel] Navigation failed for {_extensionId}: {e.WebErrorStatus} — {e.Uri}", LogLevel.Error);
            ShowEmpty("The panel failed to load (" + e.WebErrorStatus + ").");
        }

        private async void OnPanelNavigationCompleted(WebView sender, WebViewNavigationCompletedEventArgs e)
        {
            try
            {
                if (!e.IsSuccess) return;
                await InjectBridgeAsync();
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[ExtensionPanel] bridge inject failed: {ex.Message}", LogLevel.Error);
            }
        }

        private async Task InjectBridgeAsync()
        {
            var assetDir = Path.Combine(
                Windows.ApplicationModel.Package.Current.InstalledLocation.Path, "Assets", "Extensions");
            var shimPath = Path.Combine(assetDir, "uwp_bridge_shim.js");
            if (!File.Exists(shimPath)) return;

            // The page may already define PT itself; only add what is missing
            await PanelWebView.InvokeScriptAsync("eval", new[]
            {
                "if(!window.PtBridge){(0,eval)(" + JsonConvert.SerializeObject(File.ReadAllText(shimPath)) + ");}"
            });

            var apiPath = Path.Combine(assetDir, "pt_api.js");
            if (File.Exists(apiPath))
            {
                await PanelWebView.InvokeScriptAsync("eval", new[]
                {
                    "if(!window.PT){(0,eval)(" + JsonConvert.SerializeObject(File.ReadAllText(apiPath)) + ");}"
                });
            }

            await PanelWebView.InvokeScriptAsync("eval", new[] { App.Extensions.BuildPanelStateScript() });
            DebugLogger.Log($"[ExtensionPanel] bridge injected for {_extensionId}");
        }

        private void OnScriptNotify(object sender, NotifyEventArgs e)
        {
            try
            {
                var msg = JObject.Parse(e.Value);
                var m = msg.Value<string>("m");
                if (m == null) return;

                if (m == "log")
                {
                    DebugLogger.Log($"[ExtPanel:{_extensionId}] {msg.Value<string>("msg")}");
                    return;
                }

                // Everything else is the same bridge protocol the sandbox speaks
                App.Extensions.HandleBridgeMessage(msg);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[ExtPanel] ScriptNotify error: {ex.Message}", LogLevel.Error);
            }
        }

        private void OnBackClick(object sender, RoutedEventArgs e) => App.Navigation.GoBack();

        private void OnReloadClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_panel != null) LoadPanel();
            }
            catch (Exception ex)
            {
                ShowEmpty("The panel could not be reloaded: " + ex.Message);
            }
        }
    }
}
