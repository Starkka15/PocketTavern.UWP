using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Windows.UI;
using Newtonsoft.Json.Linq;
using PocketTavern.UWP.Models;

namespace PocketTavern.UWP.Services
{
    /// <summary>
    /// Parses a SillyTavern / PocketTavern theme JSON string into a <see cref="PocketTavernTheme"/>.
    /// Port of Android's StThemeParser.
    ///
    /// Fields consumed (CSS / web-only fields are ignored):
    ///   underline_text_color     → AccentPrimary
    ///   main_text_color          → TextPrimary / AiBubbleText
    ///   quote_text_color         → TextSecondary / QuoteText
    ///   blur_tint_color          → BackgroundSurface
    ///   shadow_color             → BackgroundDeep
    ///   border_color             → BorderColor (derived from the surface when transparent)
    ///   user_mes_blur_tint_color → UserBubble (falls back to the accent when absent)
    ///   bot_mes_blur_tint_color  → AiBubble (falls back to chat_tint_color, then the default)
    ///   user_mes_text_color / bot_mes_text_color → bubble text (PocketTavern extension)
    ///   italic_text_color, code_background_color, avatar_style
    ///
    /// Color values may be rgb()/rgba() or CSS hex (#RGB, #RGBA, #RRGGBB, #RRGGBBAA).
    /// Bubble colors keep their alpha so a theme can let the chat background show through.
    /// </summary>
    public static class StThemeParser
    {
        // Android base palette (ui/theme/Color.kt)
        private static readonly Color DarkBackground  = Color.FromArgb(255, 0x0A, 0x0A, 0x0F);
        private static readonly Color DarkSurface     = Color.FromArgb(255, 0x12, 0x12, 0x1A);
        private static readonly Color FireOrange      = Color.FromArgb(255, 0xFF, 0x6B, 0x00);
        private static readonly Color DefTextPrimary  = Color.FromArgb(255, 0xEE, 0xEE, 0xEE);
        private static readonly Color DefTextSecondary= Color.FromArgb(255, 0x88, 0x88, 0x88);
        private static readonly Color DefAiBubble     = Color.FromArgb(255, 0x1A, 0x2A, 0x3A);
        public  static readonly Color DefaultQuoteText      = Color.FromArgb(255, 0x88, 0x88, 0x88);
        public  static readonly Color DefaultCodeBackground = Color.FromArgb(255, 0x2D, 0x2D, 0x2D);

        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(2000);

        private static readonly string[] BackgroundNames = { "background.gif", "background.png", "background.jpg", "background.webp" };
        private static readonly string[] LogoNames       = { "logo.gif", "logo.png" };
        private static readonly string[] AudioNames      = { "music.mp3", "music.ogg", "music.wav" };

        // ── Full theme ────────────────────────────────────────────────────────

        /// <summary>
        /// Parses colors, particle effect and assets. Throws if <paramref name="json"/> is not a JSON object.
        /// </summary>
        public static PocketTavernTheme Parse(string json, string key, string themeDir, bool isBuiltIn)
        {
            var root = JObject.Parse(json);
            var theme = new PocketTavernTheme
            {
                Key        = key,
                Name       = ExtractName(root) ?? key,
                IsBuiltIn  = isBuiltIn,
                FolderPath = themeDir
            };
            ParseColors(root, theme);
            theme.ParticleEffect = ParseParticleEffect(root);
            ParseAssets(root, theme, themeDir);
            return theme;
        }

        /// <summary>The theme's "name" field, or null when missing/blank or the JSON is invalid.</summary>
        public static string ExtractName(string json)
        {
            try { return ExtractName(JObject.Parse(json)); }
            catch { return null; }
        }

        private static string ExtractName(JObject root)
        {
            var name = Str(root, "name");
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }

        // ── Colors ────────────────────────────────────────────────────────────

        private static void ParseColors(JObject root, PocketTavernTheme theme)
        {
            Color? C(string field) => ParseColor(Str(root, field));

            var accent        = C("underline_text_color") ?? FireOrange;
            var textPrimary   = C("main_text_color")      ?? DefTextPrimary;
            var textSecondary = C("quote_text_color")     ?? DefTextSecondary;

            // ST blur_tint_color is meant for CSS backdrop-filter; strip alpha for a solid background
            var surface    = Opaque(C("blur_tint_color")) ?? DarkSurface;
            var background = Opaque(C("shadow_color"))    ?? DarkBackground;

            theme.BackgroundDeep    = background;
            theme.BackgroundSurface = surface;
            theme.BackgroundCard    = Lerp(surface, Colors.White, 0.06f);
            theme.InputBackground   = Lerp(surface, Colors.White, 0.10f);

            // Avatar shape: 0 = circle (default), 1 = rounded square, 2 = square
            switch (IntField(root, "avatar_style"))
            {
                case 1:  theme.AvatarShape = ThemeAvatarShape.RoundedSquare; break;
                case 2:  theme.AvatarShape = ThemeAvatarShape.Square; break;
                default: theme.AvatarShape = ThemeAvatarShape.Circle; break;
            }

            // Border: use the explicit ST field if visible, otherwise derive a subtle separator
            var borderRaw = C("border_color");
            theme.BorderColor = borderRaw.HasValue && borderRaw.Value.A > 0.05f * 255f
                ? borderRaw.Value
                : Lerp(surface, Colors.White, 0.12f);

            // Bubble colors keep their alpha. Alpha 0 exactly is SillyTavern's idiom for
            // "no tint, use default styling", so it is treated as unset rather than invisible.
            var userBubble = Visible(C("user_mes_blur_tint_color")) ?? accent;
            var aiBubble   = Visible(C("bot_mes_blur_tint_color"))
                          ?? Visible(C("chat_tint_color"))
                          ?? DefAiBubble;

            theme.AccentPrimary  = accent;
            theme.TextPrimary    = textPrimary;
            theme.TextSecondary  = textSecondary;
            theme.TextTertiary   = Color.FromArgb((byte)Math.Round(textSecondary.A * 0.65), textSecondary.R, textSecondary.G, textSecondary.B);
            theme.UserBubble     = userBubble;
            theme.UserBubbleText = Visible(C("user_mes_text_color")) ?? AutoBubbleTextColor(userBubble, background);
            theme.AiBubble       = aiBubble;
            theme.AiBubbleText   = Visible(C("bot_mes_text_color")) ?? textPrimary;
            theme.QuoteText      = C("quote_text_color") ?? DefaultQuoteText;
            // A fully transparent italic color is never deliberate — it would hide italics. Treat as "inherit".
            theme.ItalicText     = Visible(C("italic_text_color"));
            theme.CodeBackground = C("code_background_color") ?? DefaultCodeBackground;
        }

        /// <summary>
        /// Legible text color for <paramref name="bubble"/> once composited over <paramref name="background"/>:
        /// black on light, white on dark. Shared with the theme builder so its preview matches the parser.
        /// </summary>
        public static Color AutoBubbleTextColor(Color bubble, Color background)
        {
            double a = bubble.A / 255.0;
            double r = (bubble.R * a + background.R * (1 - a)) / 255.0;
            double g = (bubble.G * a + background.G * (1 - a)) / 255.0;
            double b = (bubble.B * a + background.B * (1 - a)) / 255.0;
            double luminance = 0.2126 * r + 0.7152 * g + 0.0722 * b;
            return luminance > 0.4 ? Colors.Black : Colors.White;
        }

        public static Color Lerp(Color from, Color to, float t)
        {
            return Color.FromArgb(
                (byte)Math.Round(from.A + (to.A - from.A) * t),
                (byte)Math.Round(from.R + (to.R - from.R) * t),
                (byte)Math.Round(from.G + (to.G - from.G) * t),
                (byte)Math.Round(from.B + (to.B - from.B) * t));
        }

        private static Color? Opaque(Color? c)
            => c.HasValue ? Color.FromArgb(255, c.Value.R, c.Value.G, c.Value.B) : (Color?)null;

        private static Color? Visible(Color? c)
            => c.HasValue && c.Value.A > 0 ? c : null;

        // ── Color strings ─────────────────────────────────────────────────────

        /// <summary>Accepts rgb()/rgba() or CSS hex. Returns null if neither form matches.</summary>
        public static Color? ParseColor(string s)
        {
            if (s == null) return null;
            var raw = s.Trim();
            if (raw.Length == 0) return null;
            return raw.StartsWith("#") ? ParseCssHex(raw) : ParseRgba(raw);
        }

        /// <summary>
        /// Parses #RGB, #RGBA, #RRGGBB and #RRGGBBAA. Alpha is the trailing component (CSS Color 4),
        /// not the leading one: an 8-digit value here means RGBA, not ARGB.
        /// </summary>
        private static Color? ParseCssHex(string s)
        {
            var hex = s.Substring(1);
            if (hex.Length == 0) return null;
            foreach (var ch in hex)
                if (!IsHexDigit(ch)) return null;

            string full;
            if (hex.Length == 3 || hex.Length == 4)
            {
                var sb = new System.Text.StringBuilder();
                foreach (var ch in hex) sb.Append(ch).Append(ch);
                full = sb.ToString();
            }
            else if (hex.Length == 6 || hex.Length == 8) full = hex;
            else return null;

            byte B(int i) => Convert.ToByte(full.Substring(i, 2), 16);
            return Color.FromArgb(full.Length == 8 ? B(6) : (byte)255, B(0), B(2), B(4));
        }

        private static Color? ParseRgba(string s)
        {
            try
            {
                var m = Regex.Match(s,
                    @"rgba?\(\s*([\d.]+)\s*,\s*([\d.]+)\s*,\s*([\d.]+)(?:\s*,\s*([\d.]+))?\s*\)",
                    RegexOptions.IgnoreCase, RegexTimeout);
                if (!m.Success) return null;
                if (!TryFloat(m.Groups[1].Value, out var r)) return null;
                if (!TryFloat(m.Groups[2].Value, out var g)) return null;
                if (!TryFloat(m.Groups[3].Value, out var b)) return null;
                float a = 1f;
                if (m.Groups[4].Success && !TryFloat(m.Groups[4].Value, out a)) a = 1f;
                return Color.FromArgb(ToByte(a * 255f), ToByte(r), ToByte(g), ToByte(b));
            }
            catch (RegexMatchTimeoutException) { return null; }
        }

        // Uri.IsHexDigit is not part of the .NET surface this project compiles against (netcore50).
        private static bool IsHexDigit(char c)
            => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

        private static bool TryFloat(string s, out float value)
            => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

        private static byte ToByte(float v)
        {
            if (v < 0) v = 0;
            if (v > 255) v = 255;
            return (byte)Math.Round(v);
        }

        /// <summary>
        /// Serializes a color as rgba(r,g,b,a) with the alpha kept (up to 3 decimals, invariant culture).
        /// Writing a literal 1 here is what once made every saved theme's bubbles opaque.
        /// </summary>
        public static string ToRgba(Color c)
        {
            var a = (c.A / 255.0).ToString("0.###", CultureInfo.InvariantCulture);
            return "rgba(" + c.R + "," + c.G + "," + c.B + "," + a + ")";
        }

        /// <summary>#RRGGBB, widening to #RRGGBBAA (trailing alpha) once the color is translucent.</summary>
        public static string ToHexLabel(Color c)
        {
            return c.A >= 255
                ? string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B)
                : string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}{3:X2}", c.R, c.G, c.B, c.A);
        }

        // ── Particle effect ───────────────────────────────────────────────────

        /// <summary>
        /// Reads "particle_effect": either a preset name or an object (optionally based on a preset).
        /// Themes without the field get no particles.
        /// </summary>
        public static ParticleEffectConfig ParseParticleEffect(JObject root)
        {
            try
            {
                var token = root["particle_effect"];
                if (token == null || token.Type == JTokenType.Null) return ParticleEffectConfig.None();
                if (token.Type == JTokenType.String) return ParticlePresets.Resolve(token.Value<string>());
                if (token is JObject obj) return ParseEffectObject(obj);
                return ParticleEffectConfig.None();
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[StThemeParser] Failed to parse particle_effect: " + ex.Message);
                return ParticleEffectConfig.None();
            }
        }

        private static ParticleEffectConfig ParseEffectObject(JObject obj)
        {
            var presetName = Str(obj, "preset");
            var cfg = presetName != null ? ParticlePresets.Resolve(presetName) : new ParticleEffectConfig();

            if (obj["layers"] is JArray layers)
            {
                var parsed = new List<ParticleLayer>();
                for (int i = 0; i < layers.Count; i++)
                {
                    if (!(layers[i] is JObject layerObj)) continue;
                    var baseLayer = i < cfg.Layers.Count ? cfg.Layers[i].Clone() : new ParticleLayer();
                    parsed.Add(ParseLayerObject(layerObj, baseLayer));
                }
                if (parsed.Count > 0) cfg.Layers = parsed;
            }

            cfg.AnimationDuration     = Int(obj, "animation_duration")       ?? cfg.AnimationDuration;
            cfg.FadeEdgePercent       = Float(obj, "fade_edge_percent")      ?? cfg.FadeEdgePercent;
            cfg.BackgroundGlow        = Bool(obj, "background_glow")         ?? cfg.BackgroundGlow;
            cfg.BackgroundGlowOpacity = Float(obj, "background_glow_opacity")?? cfg.BackgroundGlowOpacity;
            cfg.Enabled               = Bool(obj, "enabled")                 ?? cfg.Enabled;
            return cfg;
        }

        private static ParticleLayer ParseLayerObject(JObject obj, ParticleLayer layer)
        {
            layer.Count           = Int(obj, "count")               ?? layer.Count;
            layer.Shape           = ParseShape(Str(obj, "shape"))   ?? layer.Shape;
            layer.Direction       = ParseDirection(Str(obj, "direction")) ?? layer.Direction;
            layer.SizeMin         = Float(obj, "size_min")          ?? layer.SizeMin;
            layer.SizeMax         = Float(obj, "size_max")          ?? layer.SizeMax;
            layer.SpeedMin        = Float(obj, "speed_min")         ?? layer.SpeedMin;
            layer.SpeedMax        = Float(obj, "speed_max")         ?? layer.SpeedMax;
            layer.WobbleAmplitude = Float(obj, "wobble_amplitude")  ?? layer.WobbleAmplitude;
            layer.WobbleFrequency = Float(obj, "wobble_frequency")  ?? layer.WobbleFrequency;
            layer.OpacityMin      = Float(obj, "opacity_min")       ?? layer.OpacityMin;
            layer.OpacityMax      = Float(obj, "opacity_max")       ?? layer.OpacityMax;
            layer.Glow            = Bool(obj, "glow")               ?? layer.Glow;
            layer.GlowRadius      = Float(obj, "glow_radius")       ?? layer.GlowRadius;
            layer.GlowOpacity     = Float(obj, "glow_opacity")      ?? layer.GlowOpacity;
            layer.Rotation        = Bool(obj, "rotation")           ?? layer.Rotation;

            if (obj["colors"] is JArray colors)
            {
                var list = new List<Color>();
                foreach (var c in colors)
                {
                    if (c.Type != JTokenType.String) continue;
                    var parsed = ParseParticleHex(c.Value<string>());
                    if (parsed.HasValue) list.Add(parsed.Value);
                }
                layer.Colors = list;
            }
            return layer;
        }

        /// <summary>Particle colors use #RRGGBB or #AARRGGBB (leading alpha), as on Android.</summary>
        private static Color? ParseParticleHex(string hex)
        {
            if (string.IsNullOrEmpty(hex)) return null;
            var clean = hex.TrimStart('#');
            if (clean.Length != 6 && clean.Length != 8) return null;
            foreach (var ch in clean)
                if (!IsHexDigit(ch)) return null;
            return ThemeManager.ColorFromHex(clean);
        }

        private static string ParseShape(string s)
        {
            switch ((s ?? "").ToLowerInvariant())
            {
                case "circle": case "square": case "diamond": case "star":
                case "snowflake": case "raindrop": case "cloud":
                    return s.ToLowerInvariant();
                default: return null;
            }
        }

        private static string ParseDirection(string s)
        {
            switch ((s ?? "").ToLowerInvariant())
            {
                case "up": case "down": case "left": case "right": case "random":
                    return s.ToLowerInvariant();
                default: return null;
            }
        }

        // ── Assets ────────────────────────────────────────────────────────────

        private static void ParseAssets(JObject root, PocketTavernTheme theme, string themeDir)
        {
            try
            {
                // Background image
                if (Bool(root, "background_image") == true && themeDir != null)
                    theme.BackgroundImagePath = FirstExisting(themeDir, BackgroundNames);
                theme.HasBackgroundImage = theme.BackgroundImagePath != null;

                switch ((Str(root, "background_image_mode") ?? "").ToLowerInvariant())
                {
                    case "fit":     theme.BackgroundScaleMode = ThemeBackgroundScaleMode.Fit; break;
                    case "stretch": theme.BackgroundScaleMode = ThemeBackgroundScaleMode.Stretch; break;
                    default:        theme.BackgroundScaleMode = ThemeBackgroundScaleMode.Fill; break;
                }

                var opacity = Float(root, "background_opacity") ?? 0.3f;
                theme.BackgroundOpacity = Math.Max(0f, Math.Min(1f, opacity));

                // Logo
                if (Bool(root, "logo_image") == true && themeDir != null)
                    theme.LogoPath = FirstExisting(themeDir, LogoNames);
                theme.HasLogo  = theme.LogoPath != null;
                theme.LogoTint = theme.LogoPath != null ? null : ParseColor(Str(root, "logo_tint"));

                // Audio
                if (Bool(root, "theme_audio") == true && themeDir != null)
                    theme.AudioPath = FirstExisting(themeDir, AudioNames);
                theme.HasAudio  = theme.AudioPath != null;
                theme.AudioLoop = Bool(root, "theme_audio_loop") ?? true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[StThemeParser] Failed to parse theme assets: " + ex.Message);
            }
        }

        private static string FirstExisting(string dir, string[] names)
        {
            foreach (var n in names)
            {
                var p = Path.Combine(dir, n);
                if (File.Exists(p)) return p;
            }
            return null;
        }

        // ── JSON helpers (tolerant of wrong token types) ──────────────────────

        private static string Str(JObject o, string key)
        {
            var t = o[key];
            return t != null && t.Type == JTokenType.String ? t.Value<string>() : null;
        }

        private static bool? Bool(JObject o, string key)
        {
            var t = o[key];
            return t != null && t.Type == JTokenType.Boolean ? t.Value<bool>() : (bool?)null;
        }

        private static float? Float(JObject o, string key)
        {
            var t = o[key];
            if (t == null) return null;
            if (t.Type == JTokenType.Float || t.Type == JTokenType.Integer) return t.Value<float>();
            if (t.Type == JTokenType.String && TryFloat(t.Value<string>(), out var f)) return f;
            return null;
        }

        private static int? Int(JObject o, string key)
        {
            var t = o[key];
            if (t == null) return null;
            if (t.Type == JTokenType.Integer) return t.Value<int>();
            if (t.Type == JTokenType.Float) return (int)t.Value<float>();
            return null;
        }

        private static int? IntField(JObject o, string key) => Int(o, key);
    }
}
