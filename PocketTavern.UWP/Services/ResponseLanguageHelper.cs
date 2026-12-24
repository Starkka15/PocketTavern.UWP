using System;
using System.Collections.Generic;
using System.Globalization;

namespace PocketTavern.UWP.Services
{
    /// <summary>
    /// "AI responds in selected language" — port of Android LocaleHelper.responseLanguageDirective.
    /// Android derives the language from the app language; this app has no translated UI, so the
    /// language is its own setting (SettingsStorage.GetResponseLanguage):
    /// "" = English (no directive), "system" = follow the system language, otherwise a BCP-47 tag.
    /// </summary>
    public static class ResponseLanguageHelper
    {
        public const string SystemTag = "system";

        /// <summary>Choices offered in Context Settings: BCP-47 tag (or "" / "system") and label.</summary>
        public static readonly IReadOnlyList<KeyValuePair<string, string>> Choices =
            new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("", "English (default)"),
                new KeyValuePair<string, string>(SystemTag, "System language"),
                new KeyValuePair<string, string>("zh-CN", "Simplified Chinese"),
                new KeyValuePair<string, string>("zh-TW", "Traditional Chinese"),
                new KeyValuePair<string, string>("ja", "Japanese"),
                new KeyValuePair<string, string>("ko", "Korean"),
                new KeyValuePair<string, string>("es", "Spanish"),
                new KeyValuePair<string, string>("pt", "Portuguese"),
                new KeyValuePair<string, string>("fr", "French"),
                new KeyValuePair<string, string>("de", "German"),
                new KeyValuePair<string, string>("it", "Italian"),
                new KeyValuePair<string, string>("ru", "Russian"),
                new KeyValuePair<string, string>("pl", "Polish"),
                new KeyValuePair<string, string>("tr", "Turkish"),
                new KeyValuePair<string, string>("ar", "Arabic"),
                new KeyValuePair<string, string>("hi", "Hindi"),
                new KeyValuePair<string, string>("id", "Indonesian"),
                new KeyValuePair<string, string>("vi", "Vietnamese"),
                new KeyValuePair<string, string>("th", "Thai"),
            };

        /// <summary>Directive for the saved setting, or null when the language is English.</summary>
        public static string GetDirective() => GetDirective(App.Settings.GetResponseLanguage());

        /// <summary>
        /// Prompt directive telling the model which language to respond in, or null when the
        /// effective language is English (models default to it).
        /// </summary>
        public static string GetDirective(string languageTag)
        {
            var tag = ResolveTag(languageTag);
            if (string.IsNullOrEmpty(tag)) return null;
            var language = PrimarySubtag(tag);
            if (language.Length == 0 || language == "en") return null;
            var name = TargetLanguageName(tag);
            return $"[IMPORTANT]: Write ALL narration and dialogue in {name}. " +
                   $"Respond only in {name}, regardless of the language used elsewhere in this prompt.";
        }

        /// <summary>English name of the language, for use inside LLM prompts.</summary>
        public static string TargetLanguageName(string languageTag)
        {
            var tag = ResolveTag(languageTag) ?? "";
            var language = PrimarySubtag(tag);
            if (language == "zh")
            {
                var upper = tag.ToUpperInvariant();
                var traditional = upper.Contains("-TW") || upper.Contains("-HK") || upper.Contains("-MO") || upper.Contains("HANT");
                return traditional ? "Traditional Chinese" : "Simplified Chinese";
            }
            try
            {
                var culture = new CultureInfo(tag);
                while (!culture.IsNeutralCulture && culture.Parent != null && !string.IsNullOrEmpty(culture.Parent.Name))
                    culture = culture.Parent;
                var name = culture.EnglishName;
                if (!string.IsNullOrWhiteSpace(name)) return name;
            }
            catch (Exception) { }
            return tag;
        }

        private static string ResolveTag(string languageTag)
        {
            if (string.IsNullOrWhiteSpace(languageTag)) return "";
            if (!string.Equals(languageTag, SystemTag, StringComparison.OrdinalIgnoreCase)) return languageTag.Trim();
            try
            {
                var languages = Windows.System.UserProfile.GlobalizationPreferences.Languages;
                return languages != null && languages.Count > 0 ? languages[0] : "";
            }
            catch (Exception) { return ""; }
        }

        private static string PrimarySubtag(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return "";
            var dash = tag.IndexOf('-');
            return (dash > 0 ? tag.Substring(0, dash) : tag).ToLowerInvariant();
        }
    }
}
