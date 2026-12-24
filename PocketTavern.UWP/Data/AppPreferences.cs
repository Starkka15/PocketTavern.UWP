using System;
using System.Collections.Generic;
using System.Globalization;
using Windows.Storage;

namespace PocketTavern.UWP.Data
{
    /// <summary>
    /// App-level preferences that are not part of <see cref="SettingsStorage"/>:
    /// app language, debug logging, update prompt state and theme music.
    /// Backed by LocalSettings, so every read is synchronous and cheap.
    /// </summary>
    public static class AppPreferences
    {
        private static ApplicationDataContainer Values => ApplicationData.Current.LocalSettings;

        private const string KeyLanguage          = "app_language";
        private const string KeyAiLanguage        = "ai_responds_in_language";
        private const string KeyDebugLogging      = "debug_logging_enabled";
        private const string KeySkippedUpdate     = "update_skipped_version";
        private const string KeyThemeMusicEnabled = "theme_music_enabled";

        // ── App language (mirrors Android LocaleHelper) ───────────────────────

        /// <summary>BCP-47 tags the app offers. "" = follow the system language.</summary>
        public static readonly IReadOnlyList<string> AvailableLanguages = new[] { "", "en", "zh-CN" };

        /// <summary>Raised after <see cref="AppLanguage"/> changes.</summary>
        public static event EventHandler LanguageChanged;

        /// <summary>The persisted language override. "" = system default.</summary>
        public static string AppLanguage
        {
            get => GetString(KeyLanguage, "");
            set
            {
                Values.Values[KeyLanguage] = value ?? "";
                LanguageChanged?.Invoke(null, EventArgs.Empty);
            }
        }

        /// <summary>
        /// Whether the model is told to answer in the selected language.
        /// Android always does this when the language is not English; here it can also be switched off.
        /// </summary>
        public static bool AiRespondsInLanguage
        {
            get => GetBool(KeyAiLanguage, true);
            set => Values.Values[KeyAiLanguage] = value;
        }

        /// <summary>The language tag the user actually gets: the override if set, else the system one.</summary>
        public static string EffectiveLanguageTag
        {
            get
            {
                var tag = AppLanguage;
                if (!string.IsNullOrEmpty(tag)) return tag;
                try { return CultureInfo.CurrentUICulture.Name ?? "en"; }
                catch { return "en"; }
            }
        }

        /// <summary>English name of the effective language, for use inside prompts.</summary>
        public static string TargetLanguageName
        {
            get
            {
                var tag = EffectiveLanguageTag;
                var lower = tag.ToLowerInvariant();
                if (lower.StartsWith("zh"))
                {
                    var traditional = lower.Contains("tw") || lower.Contains("hk") || lower.Contains("hant");
                    return traditional ? "Traditional Chinese" : "Simplified Chinese";
                }
                try
                {
                    var culture = new CultureInfo(tag);
                    var neutral = culture.IsNeutralCulture ? culture : culture.Parent;
                    var name = neutral != null && !string.IsNullOrEmpty(neutral.EnglishName)
                        ? neutral.EnglishName : culture.EnglishName;
                    return string.IsNullOrWhiteSpace(name) ? tag : name;
                }
                catch { return tag; }
            }
        }

        /// <summary>Name to show in the language picker for a tag from <see cref="AvailableLanguages"/>.</summary>
        public static string DisplayNameFor(string tag)
        {
            switch (tag ?? "")
            {
                case "":      return "System default";
                case "en":    return "English";
                case "zh-CN": return "简体中文 (Simplified Chinese)";
                default:      return tag;
            }
        }

        /// <summary>
        /// Prompt directive telling the model which language to respond in, or null for English.
        /// The chat view models read the response language from
        /// <c>SettingsStorage.GetResponseLanguage()</c> through <c>ResponseLanguageHelper</c>; this
        /// forwards to the same place so there is one source of truth.
        /// </summary>
        public static string ResponseLanguageDirective()
            => PocketTavern.UWP.Services.ResponseLanguageHelper.GetDirective();

        /// <summary>
        /// The response-language value (as stored by SettingsStorage.SaveResponseLanguage) that
        /// matches an app language: "" (system default) follows the system, English needs no
        /// directive, anything else is used as is.
        /// </summary>
        public static string ResponseLanguageFor(string appLanguageTag)
        {
            var tag = appLanguageTag ?? "";
            if (tag.Length == 0) return PocketTavern.UWP.Services.ResponseLanguageHelper.SystemTag;
            return tag.ToLowerInvariant().StartsWith("en") ? "" : tag;
        }

        /// <summary>
        /// When "AI responds in selected language" is on, make the response language follow the
        /// app language (what Android's LocaleHelper does implicitly).
        /// </summary>
        public static void ApplyLanguageToAiResponses()
        {
            if (!AiRespondsInLanguage) return;
            App.Settings.SaveResponseLanguage(ResponseLanguageFor(AppLanguage));
        }

        // ── Debug logging ─────────────────────────────────────────────────────

        /// <summary>Persisted debug-log switch. The default follows the build type.</summary>
        public static bool DebugLoggingEnabled
        {
            get
            {
#if DEBUG
                return GetBool(KeyDebugLogging, true);
#else
                return GetBool(KeyDebugLogging, false);
#endif
            }
            set => Values.Values[KeyDebugLogging] = value;
        }

        // ── Update check ──────────────────────────────────────────────────────

        /// <summary>Version the user chose to skip in the update prompt, or "".</summary>
        public static string SkippedUpdateVersion
        {
            get => GetString(KeySkippedUpdate, "");
            set => Values.Values[KeySkippedUpdate] = value ?? "";
        }

        // ── Theme music ───────────────────────────────────────────────────────

        /// <summary>Whether a theme's bundled music may play.</summary>
        public static bool ThemeMusicEnabled
        {
            get => GetBool(KeyThemeMusicEnabled, true);
            set => Values.Values[KeyThemeMusicEnabled] = value;
        }

        // ── Helpers ───────────────────────────────────────────────────────────

        private static string GetString(string key, string def)
        {
            try { return Values.Values.TryGetValue(key, out var v) && v is string s ? s : def; }
            catch { return def; }
        }

        private static bool GetBool(string key, bool def)
        {
            try { return Values.Values.TryGetValue(key, out var v) && v is bool b ? b : def; }
            catch { return def; }
        }
    }
}
