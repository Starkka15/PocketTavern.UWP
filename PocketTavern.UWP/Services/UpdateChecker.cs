using System;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Newtonsoft.Json.Linq;

namespace PocketTavern.UWP.Services
{
    /// <summary>A newer release found on GitHub.</summary>
    public class UpdateInfo
    {
        public string LatestVersion { get; set; }
        public string CurrentVersion { get; set; }
        public string ReleaseUrl { get; set; }
        public string ReleaseNotes { get; set; }
    }

    /// <summary>
    /// Checks the latest GitHub release of the UWP port against the installed package version.
    /// Mirrors Android's MainViewModel.checkForUpdates / isNewerVersion.
    /// </summary>
    public static class UpdateChecker
    {
        private const string LatestReleaseUrl =
            "https://api.github.com/repos/Starkka15/PocketTavern.UWP/releases/latest";
        private const string ReleasesPage =
            "https://github.com/Starkka15/PocketTavern.UWP/releases";

        private static bool _checkedThisSession;

        /// <summary>Installed version as "major.minor.build" (the package revision is not part of release tags).</summary>
        public static string CurrentVersion
        {
            get
            {
                var v = Package.Current.Id.Version;
                return $"{v.Major}.{v.Minor}.{v.Build}";
            }
        }

        /// <summary>
        /// Returns the newer release, or null when up to date, offline, or already checked in this
        /// session (unless <paramref name="force"/>). Never throws.
        /// </summary>
        public static async Task<UpdateInfo> CheckAsync(bool force = false)
        {
            if (_checkedThisSession && !force) return null;
            _checkedThisSession = true;
            try
            {
                using (var http = new HttpClient())
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
                using (var req = new HttpRequestMessage(HttpMethod.Get, LatestReleaseUrl))
                {
                    // GitHub rejects requests without a User-Agent
                    req.Headers.TryAddWithoutValidation("User-Agent", "PocketTavern-UWP");
                    req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
                    using (var resp = await http.SendAsync(req, cts.Token).ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode)
                        {
                            DebugLogger.Log($"[UpdateChecker] HTTP {(int)resp.StatusCode}");
                            return null;
                        }
                        var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        var json = JObject.Parse(body);
                        var tag = json.Value<string>("tag_name") ?? "";
                        var latest = NormalizeVersion(tag);
                        var current = CurrentVersion;
                        if (latest.Length == 0 || !IsNewerVersion(latest, current)) return null;

                        var url = json.Value<string>("html_url");
                        // Only ever open a GitHub page, whatever the response says
                        if (string.IsNullOrEmpty(url) ||
                            !url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
                            url = ReleasesPage;

                        return new UpdateInfo
                        {
                            LatestVersion = latest,
                            CurrentVersion = current,
                            ReleaseUrl = url,
                            ReleaseNotes = json.Value<string>("body")
                        };
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[UpdateChecker] Failed to check for updates: {ex.Message}");
                return null;
            }
        }

        /// <summary>"v1.2.3-beta" → "1.2.3".</summary>
        public static string NormalizeVersion(string tag)
        {
            var s = (tag ?? "").Trim();
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s.Substring(1);
            var dash = s.IndexOf('-');
            if (dash >= 0) s = s.Substring(0, dash);
            return s;
        }

        /// <summary>Numeric, part-by-part comparison; missing or non-numeric parts count as 0.</summary>
        public static bool IsNewerVersion(string latest, string current)
        {
            try
            {
                var l = (latest ?? "").Split('.');
                var c = (current ?? "").Split('.');
                var n = Math.Max(l.Length, c.Length);
                for (int i = 0; i < n; i++)
                {
                    int lv = 0, cv = 0;
                    if (i < l.Length) int.TryParse(l[i], out lv);
                    if (i < c.Length) int.TryParse(c[i], out cv);
                    if (lv > cv) return true;
                    if (lv < cv) return false;
                }
                return false;
            }
            catch { return false; }
        }
    }
}
