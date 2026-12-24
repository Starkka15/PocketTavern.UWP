using System;
using System.Text.RegularExpressions;

namespace PocketTavern.UWP.Services
{
    public static class TtsTextFilter
    {
        // V31: every regex on message text carries a timeout.
        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(2000);

        public static string Filter(string text, string mode)
        {
            if (string.IsNullOrEmpty(text)) return "";
            switch (mode)
            {
                case "quotes_only": return ExtractQuotes(text);
                case "no_asterisks": return RemoveAsterisks(text);
                default: return CleanForSpeech(text);
            }
        }

        /// <summary>Extract only text between double quotes.</summary>
        private static string ExtractQuotes(string text)
        {
            try
            {
                var matches = Regex.Matches(text, "\"([^\"]+)\"", RegexOptions.None, RegexTimeout);
                var parts = new System.Collections.Generic.List<string>();
                foreach (Match m in matches)
                    parts.Add(m.Groups[1].Value);
                var joined = string.Join(" ", parts);
                return string.IsNullOrWhiteSpace(joined) ? "" : joined;
            }
            catch (RegexMatchTimeoutException)
            {
                return text;
            }
        }

        /// <summary>Remove action text wrapped in asterisks (*action*).</summary>
        private static string RemoveAsterisks(string text)
        {
            return CollapseWhitespace(SafeReplace(text, @"\*[^*]+\*", ""));
        }

        /// <summary>Basic cleanup: strip markdown artifacts, collapse whitespace.</summary>
        private static string CleanForSpeech(string text)
        {
            var result = text;
            result = SafeReplace(result, @"\*\*([^*]+)\*\*", "$1");  // **bold** → bold
            result = SafeReplace(result, @"\*([^*]+)\*", "$1");       // *italic* → italic
            result = SafeReplace(result, @"`[^`]+`", "");             // strip inline code
            return CollapseWhitespace(result);
        }

        private static string CollapseWhitespace(string text)
            => SafeReplace(text, @"\s+", " ").Trim();

        private static string SafeReplace(string input, string pattern, string replacement)
        {
            try
            {
                return Regex.Replace(input, pattern, replacement, RegexOptions.None, RegexTimeout);
            }
            catch (RegexMatchTimeoutException)
            {
                return input;
            }
        }
    }
}
