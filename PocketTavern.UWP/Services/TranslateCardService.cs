using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using PocketTavern.UWP.Data;
using PocketTavern.UWP.Models;

namespace PocketTavern.UWP.Services
{
    /// <summary>
    /// Translates character card fields with the active LLM into the app's effective language
    /// (Android TranslateCardUseCase). Preserves {{macros}}, &lt;img&gt; sprite tags and markdown
    /// markers. (V3,V4,V5) All translations are collected before any is applied, so a failure
    /// part-way leaves the card untouched. (V9)
    /// </summary>
    public static class TranslateCardService
    {
        public enum Field
        {
            Description,
            Personality,
            Scenario,
            FirstMes,
            AlternateGreetings,
            MesExample,
            CreatorNotes
        }

        /// <summary>All fields in the order the dialog lists them.</summary>
        public static readonly IReadOnlyList<Field> AllFields = new[]
        {
            Field.Description, Field.Personality, Field.Scenario, Field.FirstMes,
            Field.AlternateGreetings, Field.MesExample, Field.CreatorNotes
        };

        public static string Label(Field field)
        {
            switch (field)
            {
                case Field.Description:        return "Description";
                case Field.Personality:        return "Personality";
                case Field.Scenario:           return "Scenario";
                case Field.FirstMes:           return "First Message";
                case Field.AlternateGreetings: return "Alternate Greetings";
                case Field.MesExample:         return "Example Messages";
                case Field.CreatorNotes:       return "Creator Notes";
                default:                       return field.ToString();
            }
        }

        private static readonly LlmService _llm = new LlmService();

        private const string SystemPromptTemplate =
            "Translate the following text to %LANG%.\n" +
            "Rules (follow exactly):\n" +
            "- Preserve {{user}}, {{char}}, {{original}} template variables verbatim\n" +
            "- Preserve <img src=(...)> tags verbatim\n" +
            "- Preserve all markdown: *italic*, **bold**, _italic_, ***bold italic***\n" +
            "- Preserve \u00A7text\u00A7 markers verbatim\n" +
            "- Preserve code blocks verbatim\n" +
            "- Translate only natural language content\n" +
            "Output ONLY the translated text with no explanation or preamble.";

        // ── Target language ──────────────────────────────────────────────────────

        /// <summary>
        /// BCP-47 tag of the language cards are translated into: the response language chosen
        /// in settings when there is one, otherwise the app language (which follows the system
        /// language unless overridden).
        /// </summary>
        public static string TargetLanguageTag()
        {
            try
            {
                var chosen = App.Settings?.GetResponseLanguage();
                if (!string.IsNullOrWhiteSpace(chosen))
                {
                    if (!string.Equals(chosen, ResponseLanguageHelper.SystemTag, StringComparison.OrdinalIgnoreCase))
                        return chosen.Trim();
                    var languages = Windows.System.UserProfile.GlobalizationPreferences.Languages;
                    if (languages != null && languages.Count > 0) return languages[0];
                }
            }
            catch { }
            try { return AppPreferences.EffectiveLanguageTag ?? "en"; }
            catch { return "en"; }
        }

        /// <summary>English name of the target language, for prompts and the dialog button.</summary>
        public static string TargetLanguageName()
        {
            var tag = TargetLanguageTag();
            try
            {
                var name = ResponseLanguageHelper.TargetLanguageName(tag);
                if (!string.IsNullOrWhiteSpace(name)) return name;
            }
            catch { }
            return string.IsNullOrWhiteSpace(tag) ? "English" : tag;
        }

        /// <summary>The target language in its own words ("Deutsch"), for the "Translate to ..." label.</summary>
        public static string DisplayLanguageName()
        {
            var tag = TargetLanguageTag();
            try
            {
                var name = new Windows.Globalization.Language(tag).NativeName;
                if (!string.IsNullOrWhiteSpace(name))
                    return char.ToUpper(name[0]) + name.Substring(1);
            }
            catch { }
            return TargetLanguageName();
        }

        private static string PrimaryLanguage()
        {
            var tag = TargetLanguageTag() ?? "";
            var dash = tag.IndexOf('-');
            return (dash > 0 ? tag.Substring(0, dash) : tag).ToLowerInvariant();
        }

        // ── Detection ────────────────────────────────────────────────────────────

        /// <summary>
        /// True when the text does not look like it is already in the target language and
        /// should be offered for translation.
        /// </summary>
        public static bool NeedsTranslation(string text)
        {
            if (text == null || text.Length < 20) return false;
            var sample = text.Length > 400 ? text.Substring(0, 400) : text;
            var language = PrimaryLanguage();

            // Target English: translate visibly foreign (non-ASCII heavy) text
            if (language == "en" || language.Length == 0)
                return NonAsciiRatio(sample) > 0.15f;
            // CJK targets: translate anything not already mostly CJK
            if (language == "zh" || language == "ja" || language == "ko")
                return CjkRatio(sample) < 0.10f;
            // Other targets: no cheap script check — offer translation
            return true;
        }

        public static bool HasTranslatableGreeting(IEnumerable<string> greetings)
            => greetings != null && greetings.Any(NeedsTranslation);

        /// <summary>The fields of a character that look like they need translating.</summary>
        public static List<Field> DetectFields(Character c)
        {
            var result = new List<Field>();
            if (c == null) return result;
            if (NeedsTranslation(c.FirstMessage)) result.Add(Field.FirstMes);
            if (NeedsTranslation(c.Description)) result.Add(Field.Description);
            if (NeedsTranslation(c.Personality)) result.Add(Field.Personality);
            if (NeedsTranslation(c.Scenario)) result.Add(Field.Scenario);
            if (NeedsTranslation(c.MessageExample)) result.Add(Field.MesExample);
            if (NeedsTranslation(c.CreatorNotes)) result.Add(Field.CreatorNotes);
            if (NeedsTranslation(string.Join("\n", c.AlternateGreetings ?? new List<string>())))
                result.Add(Field.AlternateGreetings);
            return result;
        }

        private static float NonAsciiRatio(string sample)
            => sample.Length == 0 ? 0f : (float)sample.Count(ch => ch > 127) / sample.Length;

        private static float CjkRatio(string sample)
            => sample.Length == 0 ? 0f : (float)sample.Count(IsCjk) / sample.Length;

        private static bool IsCjk(char ch)
        {
            int c = ch;
            return (c >= 0x4E00 && c <= 0x9FFF)      // Han
                || (c >= 0x3400 && c <= 0x4DBF)
                || (c >= 0xF900 && c <= 0xFAFF)
                || (c >= 0x3040 && c <= 0x309F)      // Hiragana
                || (c >= 0x30A0 && c <= 0x30FF)      // Katakana
                || (c >= 0x31F0 && c <= 0x31FF)
                || (c >= 0xFF66 && c <= 0xFF9F)
                || (c >= 0xAC00 && c <= 0xD7AF)      // Hangul
                || (c >= 0x1100 && c <= 0x11FF)
                || (c >= 0x3130 && c <= 0x318F);
        }

        // ── Translation ──────────────────────────────────────────────────────────

        /// <summary>
        /// Translates the chosen fields and returns the same character with them replaced.
        /// Fields that already read as the target language are left alone. Nothing on the
        /// character changes unless every request succeeded.
        /// </summary>
        public static async Task<Character> TranslateAsync(
            Character character,
            IList<Field> fields,
            ApiConfiguration config)
        {
            if (character == null) throw new ArgumentNullException(nameof(character));
            if (config == null) throw new ArgumentNullException(nameof(config));
            if (fields == null || fields.Count == 0) return character;

            var systemPrompt = SystemPromptTemplate.Replace("%LANG%", TargetLanguageName());
            var results = new Dictionary<Field, string>();

            foreach (var field in fields)
            {
                if (field == Field.AlternateGreetings) continue;   // handled below
                var text = GetField(character, field) ?? "";
                if (!string.IsNullOrWhiteSpace(text) && NeedsTranslation(text))
                    results[field] = await TranslateTextAsync(text, systemPrompt, config);
            }

            // Alternate greetings: translate each greeting that needs it, one at a time
            List<string> translatedGreetings = null;
            if (fields.Contains(Field.AlternateGreetings)
                && character.AlternateGreetings != null && character.AlternateGreetings.Count > 0)
            {
                translatedGreetings = new List<string>();
                foreach (var greeting in character.AlternateGreetings)
                {
                    if (!string.IsNullOrWhiteSpace(greeting) && NeedsTranslation(greeting))
                        translatedGreetings.Add(await TranslateTextAsync(greeting, systemPrompt, config));
                    else
                        translatedGreetings.Add(greeting);
                }
            }

            // Everything succeeded — apply
            foreach (var kv in results)
                SetField(character, kv.Key, kv.Value);
            if (translatedGreetings != null)
                character.AlternateGreetings = translatedGreetings;

            return character;
        }

        private static async Task<string> TranslateTextAsync(string text, string systemPrompt, ApiConfiguration config)
        {
            var result = await _llm.GenerateSimpleAsync(config, systemPrompt, text);
            var trimmed = (result ?? "").Trim();
            return trimmed.Length == 0 ? text : trimmed;
        }

        private static string GetField(Character c, Field field)
        {
            switch (field)
            {
                case Field.Description:  return c.Description;
                case Field.Personality:  return c.Personality;
                case Field.Scenario:     return c.Scenario;
                case Field.FirstMes:     return c.FirstMessage;
                case Field.MesExample:   return c.MessageExample;
                case Field.CreatorNotes: return c.CreatorNotes;
                default:                 return "";
            }
        }

        private static void SetField(Character c, Field field, string value)
        {
            switch (field)
            {
                case Field.Description:  c.Description = value; break;
                case Field.Personality:  c.Personality = value; break;
                case Field.Scenario:     c.Scenario = value; break;
                case Field.FirstMes:     c.FirstMessage = value; break;
                case Field.MesExample:   c.MessageExample = value; break;
                case Field.CreatorNotes: c.CreatorNotes = value; break;
            }
        }
    }
}
