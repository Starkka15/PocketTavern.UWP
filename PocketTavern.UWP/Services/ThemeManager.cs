using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using PocketTavern.UWP.Models;

namespace PocketTavern.UWP.Services
{
    /// <summary>
    /// Loads PocketTavern / SillyTavern theme JSON files (bundled and user-imported) and applies
    /// their colors to Application.Resources brushes at runtime. All pages use StaticResource
    /// brushes by name; updating the brush Color property propagates automatically.
    /// Port of Android's ThemeManager.
    /// </summary>
    public class ThemeManager
    {
        public const string DefaultKey = "default";

        /// <summary>Bundled themes in the order Android lists them.</summary>
        private static readonly string[] BundledOrder = { "fire_and_ice", "midnight_plum", "ember", "sand_and_sea" };

        private const long MaxZipBytes = 50L * 1024 * 1024;   // 50 MB cap, as on Android

        // ── Built-in default (matches the Android app's base palette) ─────────
        public static readonly PocketTavernTheme DefaultTheme = new PocketTavernTheme
        {
            Name             = "PocketTavern",
            Key              = DefaultKey,
            IsBuiltIn        = true,
            BackgroundDeep   = ColorFromHex("#0A0A0F"),
            BackgroundSurface= ColorFromHex("#12121A"),
            BackgroundCard   = ColorFromHex("#1A1A25"),
            InputBackground  = ColorFromHex("#1E1E2A"),
            BorderColor      = ColorFromHex("#1A1A25"),
            AccentPrimary    = ColorFromHex("#FF6B00"),
            TextPrimary      = ColorFromHex("#EEEEEE"),
            TextSecondary    = ColorFromHex("#888888"),
            TextTertiary     = ColorFromHex("#666666"),
            UserBubble       = ColorFromHex("#2A1200"),
            UserBubbleText   = ColorFromHex("#EEEEEE"),
            AiBubble         = ColorFromHex("#0A0F1A"),
            AiBubbleText     = ColorFromHex("#EEEEEE"),
            QuoteText        = ColorFromHex("#888888"),
            ItalicText       = null,
            CodeBackground   = ColorFromHex("#2D2D2D"),
            ParticleEffect   = ParticlePresets.FireAndIce()
        };

        private static readonly Color DefaultAccentSecondary = ColorFromHex("#00BFFF");

        private PocketTavernTheme _current = DefaultTheme;
        public  PocketTavernTheme Current => _current;

        // ── All available themes (loaded on Initialize) ───────────────────────
        private readonly List<PocketTavernTheme> _available = new List<PocketTavernTheme>();
        public  IReadOnlyList<PocketTavernTheme> Available => _available;

        /// <summary>Raised on the calling (UI) thread after a theme has been applied.</summary>
        public event EventHandler ThemeChanged;

        /// <summary>Theme music playback (main menu only).</summary>
        public ThemeMusicPlayer Music { get; } = new ThemeMusicPlayer();

        private static string BundledThemesDir =>
            Path.Combine(Package.Current.InstalledLocation.Path, "Assets", "Themes");

        private static string UserThemesDir
        {
            get
            {
                var dir = Path.Combine(ApplicationData.Current.LocalFolder.Path, "themes");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        // ── Initialization ────────────────────────────────────────────────────

        public async Task InitializeAsync(string savedKey)
        {
            EnsureExtraBrushes();
            // File scanning is plain disk I/O; keep it off the UI thread (V30: body catches everything).
            List<PocketTavernTheme> loaded = null;
            await Task.Run(() =>
            {
                try { loaded = ScanThemes(); }
                catch (Exception ex) { DebugLogger.Log("[ThemeManager] Theme scan failed: " + ex.Message); }
            });

            _available.Clear();
            _available.Add(DefaultTheme);
            if (loaded != null) _available.AddRange(loaded);

            // Apply saved selection (fall back to default if not found)
            ApplyInternal(Find(savedKey) ?? DefaultTheme, save: false);
        }

        /// <summary>Re-reads the theme folders. Call after importing or deleting outside this class.</summary>
        public void Reload()
        {
            List<PocketTavernTheme> loaded;
            try { loaded = ScanThemes(); }
            catch (Exception ex)
            {
                DebugLogger.Log("[ThemeManager] Theme scan failed: " + ex.Message);
                return;
            }
            _available.Clear();
            _available.Add(DefaultTheme);
            _available.AddRange(loaded);
        }

        private static List<PocketTavernTheme> ScanThemes()
        {
            var result = new List<PocketTavernTheme>();

            // Bundled themes: Assets\Themes\{id}.json or Assets\Themes\{id}\theme.json
            var bundled = new Dictionary<string, PocketTavernTheme>();
            var bundledDir = BundledThemesDir;
            if (Directory.Exists(bundledDir))
            {
                foreach (var file in Directory.GetFiles(bundledDir, "*.json"))
                {
                    var key = Path.GetFileNameWithoutExtension(file);
                    var theme = TryParseFile(file, key, null, true);
                    if (theme != null) bundled[key] = theme;
                }
                foreach (var dir in Directory.GetDirectories(bundledDir))
                {
                    var file = Path.Combine(dir, "theme.json");
                    if (!File.Exists(file)) continue;
                    var key = Path.GetFileName(dir);
                    var theme = TryParseFile(file, key, dir, true);
                    if (theme != null) bundled[key] = theme;
                }
            }
            foreach (var key in BundledOrder)
                if (bundled.TryGetValue(key, out var t)) { result.Add(t); bundled.Remove(key); }
            foreach (var kv in bundled.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                result.Add(kv.Value);

            // User themes: LocalFolder\themes\{id}\theme.json
            var userDir = UserThemesDir;
            MigrateFlatFiles(userDir);
            foreach (var dir in Directory.GetDirectories(userDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var file = Path.Combine(dir, "theme.json");
                if (!File.Exists(file)) continue;
                var key = Path.GetFileName(dir);
                if (key == DefaultKey || result.Any(t => t.Key == key)) continue;
                var theme = TryParseFile(file, key, dir, false);
                if (theme != null) result.Add(theme);
            }
            return result;
        }

        /// <summary>Moves themes\{id}.json to themes\{id}\theme.json (Android's migrateIfNeeded).</summary>
        private static void MigrateFlatFiles(string userDir)
        {
            try
            {
                foreach (var jsonFile in Directory.GetFiles(userDir, "*.json"))
                {
                    var id = Path.GetFileNameWithoutExtension(jsonFile);
                    var dir = Path.Combine(userDir, id);
                    Directory.CreateDirectory(dir);
                    var target = Path.Combine(dir, "theme.json");
                    if (File.Exists(target)) File.Delete(jsonFile);
                    else File.Move(jsonFile, target);
                }
            }
            catch { }
        }

        private static PocketTavernTheme TryParseFile(string file, string key, string themeDir, bool builtIn)
        {
            try { return StThemeParser.Parse(File.ReadAllText(file), key, themeDir, builtIn); }
            catch (Exception ex)
            {
                DebugLogger.Log("[ThemeManager] Failed to load '" + key + "': " + ex.Message);
                return null;
            }
        }

        private PocketTavernTheme Find(string key)
        {
            if (string.IsNullOrEmpty(key) || key == DefaultKey) return DefaultTheme;
            foreach (var t in _available)
                if (t.Key == key) return t;
            return null;
        }

        // ── Import / delete ───────────────────────────────────────────────────

        /// <summary>
        /// Imports a theme file picked by the user: a theme JSON, or a ZIP bundle containing
        /// theme.json plus optional background / logo / music files. Returns the new theme key.
        /// Throws with a user-readable message when the file is not a valid theme.
        /// </summary>
        public async Task<string> ImportThemeFileAsync(StorageFile file)
        {
            if (file == null) throw new ArgumentNullException(nameof(file));
            byte[] bytes;
            using (var stream = await file.OpenStreamForReadAsync())
            using (var ms = new MemoryStream())
            {
                if (stream.CanSeek && stream.Length > MaxZipBytes)
                    throw new InvalidDataException("File exceeds the 50 MB limit");
                await stream.CopyToAsync(ms);
                bytes = ms.ToArray();
            }

            var isZip = file.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                     || (bytes.Length > 3 && bytes[0] == 0x50 && bytes[1] == 0x4B && bytes[2] == 0x03 && bytes[3] == 0x04);

            string id = null;
            Exception error = null;
            await Task.Run(() =>
            {
                try
                {
                    id = isZip ? ImportZipBytes(bytes) : ImportJsonText(DecodeText(bytes), null, null);
                }
                catch (Exception ex) { error = ex; }
            });
            if (error != null) throw error;
            if (id == null) throw new InvalidDataException("Invalid theme file");
            Reload();
            return id;
        }

        /// <summary>
        /// Saves theme JSON (plus an optional background image) as a user theme and returns its key.
        /// Used by the theme builder. Throws when the JSON is invalid.
        /// </summary>
        public async Task<string> ImportThemeAsync(string json, byte[] backgroundBytes = null, string backgroundExt = null)
        {
            string id = null;
            Exception error = null;
            await Task.Run(() =>
            {
                try { id = ImportJsonText(json, backgroundBytes, backgroundExt); }
                catch (Exception ex) { error = ex; }
            });
            if (error != null) throw error;
            Reload();
            return id;
        }

        private static string DecodeText(byte[] bytes)
        {
            using (var ms = new MemoryStream(bytes))
            using (var reader = new StreamReader(ms, System.Text.Encoding.UTF8, true))
                return reader.ReadToEnd();
        }

        private static string ImportJsonText(string json, byte[] backgroundBytes, string backgroundExt)
        {
            // Reject anything that is not a JSON object before it lands on disk.
            try { Newtonsoft.Json.Linq.JObject.Parse(json); }
            catch { throw new InvalidDataException("Invalid theme file"); }

            var name = StThemeParser.ExtractName(json) ?? "imported";
            var id = GenerateId(name);
            var themeDir = Path.Combine(UserThemesDir, id);
            Directory.CreateDirectory(themeDir);
            File.WriteAllText(Path.Combine(themeDir, "theme.json"), json);
            if (backgroundBytes != null && !string.IsNullOrEmpty(backgroundExt))
            {
                // Drop any background left by an earlier theme of the same name
                foreach (var old in Directory.GetFiles(themeDir, "background.*"))
                {
                    try { File.Delete(old); } catch { }
                }
                File.WriteAllBytes(Path.Combine(themeDir, "background." + backgroundExt), backgroundBytes);
            }
            DebugLogger.Log("[ThemeManager] Imported '" + name + "' as '" + id + "'");
            return id;
        }

        private static string ImportZipBytes(byte[] zipBytes)
        {
            var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            using (var ms = new MemoryStream(zipBytes))
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Read))
            {
                foreach (var entry in zip.Entries)
                {
                    // Directory entries have an empty Name. Using only the file name also
                    // protects against ZipSlip paths.
                    var safeName = Path.GetFileName(entry.FullName.Replace('\\', '/'));
                    if (string.IsNullOrEmpty(safeName)) continue;
                    if (entry.Length > MaxZipBytes) throw new InvalidDataException("ZIP exceeds 50 MB limit");
                    using (var es = entry.Open())
                    using (var outMs = new MemoryStream())
                    {
                        var buf = new byte[8192];
                        int len;
                        while ((len = es.Read(buf, 0, buf.Length)) > 0)
                        {
                            total += len;
                            if (total > MaxZipBytes) throw new InvalidDataException("ZIP exceeds 50 MB limit");
                            outMs.Write(buf, 0, len);
                        }
                        files[safeName] = outMs.ToArray();
                    }
                }
            }

            if (!files.TryGetValue("theme.json", out var jsonBytes))
                throw new InvalidDataException("ZIP must contain theme.json");

            var json = DecodeText(jsonBytes);
            try { Newtonsoft.Json.Linq.JObject.Parse(json); }
            catch { throw new InvalidDataException("Invalid theme file"); }

            var name = StThemeParser.ExtractName(json) ?? "imported";
            var id = GenerateId(name);
            var themeDir = Path.Combine(UserThemesDir, id);
            if (Directory.Exists(themeDir)) Directory.Delete(themeDir, true);
            Directory.CreateDirectory(themeDir);
            foreach (var kv in files)
                File.WriteAllBytes(Path.Combine(themeDir, kv.Key), kv.Value);

            DebugLogger.Log("[ThemeManager] Imported ZIP theme '" + name + "' as '" + id + "'");
            return id;
        }

        /// <summary>Deletes a user theme. Built-in themes cannot be deleted.</summary>
        public void DeleteTheme(string key)
        {
            var theme = Find(key);
            if (theme == null || theme.IsBuiltIn || key == DefaultKey) return;
            var wasActive = _current.Key == key;
            if (wasActive) ApplyInternal(DefaultTheme, save: true);   // release its assets first
            try
            {
                var dir = Path.Combine(UserThemesDir, key);
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[ThemeManager] Delete failed for '" + key + "': " + ex.Message);
            }
            _available.Remove(theme);
            DebugLogger.Log("[ThemeManager] Deleted '" + key + "'");
        }

        private static string GenerateId(string name)
        {
            string id;
            try
            {
                id = Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9_]", "_", RegexOptions.None,
                    TimeSpan.FromMilliseconds(2000));
            }
            catch (RegexMatchTimeoutException) { id = ""; }
            if (id.Length > 40) id = id.Substring(0, 40);
            if (string.IsNullOrWhiteSpace(id.Replace("_", "")))
                id = "theme_" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            // A user theme must not shadow the default or a bundled theme of the same name.
            if (id == DefaultKey
                || File.Exists(Path.Combine(BundledThemesDir, id + ".json"))
                || Directory.Exists(Path.Combine(BundledThemesDir, id)))
                id += "_custom";
            return id;
        }

        // ── Application ───────────────────────────────────────────────────────

        /// <summary>Applies the theme with the given key and remembers it. Unknown keys fall back to the default.</summary>
        public void Apply(string key)
        {
            ApplyInternal(Find(key) ?? DefaultTheme, save: true);
        }

        public void Apply(PocketTavernTheme theme)
        {
            ApplyInternal(theme ?? DefaultTheme, save: true);
        }

        private void ApplyInternal(PocketTavernTheme theme, bool save)
        {
            _current = theme;
            ApplyToResources(theme);

            // Music belongs to the main menu: it is started there by StartMusicAsync().
            // Here only a track that no longer matches the theme is stopped.
            if (Music.CurrentPath != null && Music.CurrentPath != theme.AudioPath)
                Music.Stop();

            if (save)
            {
                try { App.Settings.SaveThemeKey(theme.Key); } catch { }
            }
            ThemeChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Starts (or resumes) the current theme's music, if it has any and theme music is enabled.
        /// Call when the main menu is shown.
        /// </summary>
        public Task StartMusicAsync()
        {
            var t = _current;
            return Music.PlayAsync(t.HasAudio ? t.AudioPath : null, t.AudioLoop);
        }

        /// <summary>Pauses theme music. Call when the main menu is left.</summary>
        public void PauseMusic() => Music.Pause();

        // ── Resource brushes ──────────────────────────────────────────────────

        /// <summary>
        /// Brushes this class adds to Application.Resources on top of the ones declared in App.xaml,
        /// so pages can pick up the extra theme colors with {StaticResource ...}:
        /// InputBackgroundBrush, ThemeBorderBrush, TextTertiaryBrush, UserBubbleTextBrush,
        /// AiBubbleTextBrush, QuoteTextBrush, ItalicTextBrush, CodeBackgroundBrush.
        /// </summary>
        private static readonly string[] ExtraBrushKeys =
        {
            "InputBackgroundBrush", "ThemeBorderBrush", "TextTertiaryBrush", "UserBubbleTextBrush",
            "AiBubbleTextBrush", "QuoteTextBrush", "ItalicTextBrush", "CodeBackgroundBrush"
        };

        public ThemeManager()
        {
            EnsureExtraBrushes();
        }

        private static void EnsureExtraBrushes()
        {
            try
            {
                var res = Application.Current?.Resources;
                if (res == null) return;
                foreach (var key in ExtraBrushKeys)
                    if (!res.ContainsKey(key)) res[key] = new SolidColorBrush(Colors.Transparent);
                ApplyExtraBrushes(res, DefaultTheme);
            }
            catch { }
        }

        private static void ApplyToResources(PocketTavernTheme theme)
        {
            var res = Application.Current.Resources;
            SetBrush(res, "BackgroundDeepBrush",    theme.BackgroundDeep);
            SetBrush(res, "BackgroundSurfaceBrush", theme.BackgroundSurface);
            SetBrush(res, "BackgroundCardBrush",    theme.BackgroundCard);
            SetBrush(res, "AccentPrimaryBrush",     theme.AccentPrimary);
            // Android uses the accent for "secondary" too; only the default theme keeps its ice cyan.
            SetBrush(res, "AccentSecondaryBrush",
                theme.Key == DefaultKey ? DefaultAccentSecondary : theme.AccentPrimary);
            SetBrush(res, "TextPrimaryBrush",       theme.TextPrimary);
            SetBrush(res, "TextSecondaryBrush",     theme.TextSecondary);
            SetBrush(res, "UserBubbleBrush",        theme.UserBubble);
            SetBrush(res, "AiBubbleBrush",          theme.AiBubble);
            ApplyExtraBrushes(res, theme);
        }

        private static void ApplyExtraBrushes(ResourceDictionary res, PocketTavernTheme theme)
        {
            SetBrush(res, "InputBackgroundBrush", theme.InputBackground);
            SetBrush(res, "ThemeBorderBrush",     theme.BorderColor);
            SetBrush(res, "TextTertiaryBrush",    theme.TextTertiary);
            SetBrush(res, "UserBubbleTextBrush",  theme.UserBubbleText);
            SetBrush(res, "AiBubbleTextBrush",    theme.AiBubbleText);
            SetBrush(res, "QuoteTextBrush",       theme.QuoteText);
            // "Inherit" for italics means the assistant bubble text color.
            SetBrush(res, "ItalicTextBrush",      theme.ItalicText ?? theme.AiBubbleText);
            SetBrush(res, "CodeBackgroundBrush",  theme.CodeBackground);
        }

        private static void SetBrush(ResourceDictionary res, string key, Color color)
        {
            if (res.ContainsKey(key) && res[key] is SolidColorBrush brush)
                brush.Color = color;
        }

        // ── Asset helpers for pages ───────────────────────────────────────────

        /// <summary>
        /// Converts an absolute path inside the app package or LocalFolder into a URI that
        /// BitmapImage can load (ms-appx:/// or ms-appdata:///local/). Returns null for other paths.
        /// </summary>
        public static Uri ToAppUri(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            try
            {
                var install = Package.Current.InstalledLocation.Path.TrimEnd('\\');
                var local = ApplicationData.Current.LocalFolder.Path.TrimEnd('\\');
                if (path.StartsWith(install + "\\", StringComparison.OrdinalIgnoreCase))
                    return new Uri("ms-appx:///" + EscapePath(path.Substring(install.Length + 1)));
                if (path.StartsWith(local + "\\", StringComparison.OrdinalIgnoreCase))
                    return new Uri("ms-appdata:///local/" + EscapePath(path.Substring(local.Length + 1)));
            }
            catch { }
            return null;
        }

        private static string EscapePath(string relative)
        {
            var parts = relative.Split('\\', '/');
            for (int i = 0; i < parts.Length; i++) parts[i] = Uri.EscapeDataString(parts[i]);
            return string.Join("/", parts);
        }

        /// <summary>XAML Stretch value for a background scale mode.</summary>
        public static Stretch ToStretch(ThemeBackgroundScaleMode mode)
        {
            switch (mode)
            {
                case ThemeBackgroundScaleMode.Fit:     return Stretch.Uniform;
                case ThemeBackgroundScaleMode.Stretch: return Stretch.Fill;
                default:                               return Stretch.UniformToFill;
            }
        }

        /// <summary>
        /// Returns the default PocketTavern logo recolored with <paramref name="tint"/> (logo_tint),
        /// keeping the image's own alpha. Returns null if the logo cannot be decoded.
        /// </summary>
        public static async Task<ImageSource> CreateTintedLogoAsync(Color tint)
        {
            try
            {
                var file = await StorageFile.GetFileFromApplicationUriAsync(
                    new Uri("ms-appx:///Assets/logo_pockettavern.png"));
                using (var stream = await file.OpenAsync(FileAccessMode.Read))
                {
                    var decoder = await BitmapDecoder.CreateAsync(stream);
                    // The logo is shown at most 56 px tall; decode small to keep memory low on phones.
                    uint w = decoder.PixelWidth, h = decoder.PixelHeight;
                    const uint maxH = 224;
                    if (h > maxH)
                    {
                        w = (uint)Math.Max(1, Math.Round(w * (double)maxH / h));
                        h = maxH;
                    }
                    var transform = new BitmapTransform
                    {
                        ScaledWidth = w,
                        ScaledHeight = h,
                        InterpolationMode = BitmapInterpolationMode.Fant
                    };
                    var data = await decoder.GetPixelDataAsync(
                        BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                        ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
                    var pixels = data.DetachPixelData();
                    for (int i = 0; i + 3 < pixels.Length; i += 4)
                    {
                        int a = pixels[i + 3];
                        pixels[i]     = (byte)(tint.B * a / 255);
                        pixels[i + 1] = (byte)(tint.G * a / 255);
                        pixels[i + 2] = (byte)(tint.R * a / 255);
                    }
                    var bmp = new WriteableBitmap((int)w, (int)h);
                    using (var pb = bmp.PixelBuffer.AsStream())
                        await pb.WriteAsync(pixels, 0, pixels.Length);
                    bmp.Invalidate();
                    return bmp;
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[ThemeManager] Logo tint failed: " + ex.Message);
                return null;
            }
        }

        // ── Color parsing helpers ─────────────────────────────────────────────

        /// <summary>Parses rgb()/rgba() or CSS hex, or falls back to the default.</summary>
        public static Color ParseRgba(string rgba, Color fallback)
            => StThemeParser.ParseColor(rgba) ?? fallback;

        /// <summary>Parses #RRGGBB or #AARRGGBB (leading alpha). Used for particle colors and constants.</summary>
        public static Color ColorFromHex(string hex)
        {
            if (string.IsNullOrEmpty(hex)) return Colors.Transparent;
            hex = hex.TrimStart('#');
            try
            {
                if (hex.Length == 6)
                    return Color.FromArgb(255,
                        Convert.ToByte(hex.Substring(0, 2), 16),
                        Convert.ToByte(hex.Substring(2, 2), 16),
                        Convert.ToByte(hex.Substring(4, 2), 16));
                if (hex.Length == 8)
                    return Color.FromArgb(
                        Convert.ToByte(hex.Substring(0, 2), 16),
                        Convert.ToByte(hex.Substring(2, 2), 16),
                        Convert.ToByte(hex.Substring(4, 2), 16),
                        Convert.ToByte(hex.Substring(6, 2), 16));
            }
            catch { }
            return Colors.Transparent;
        }
    }
}
