using System.Collections.Generic;
using Windows.UI;

namespace PocketTavern.UWP.Models
{
    /// <summary>Avatar outline used in chat. Mirrors Android's AvatarShape (ST avatar_style 0/1/2).</summary>
    public enum ThemeAvatarShape
    {
        Circle = 0,
        RoundedSquare = 1,
        Square = 2
    }

    /// <summary>How the main-menu background image is scaled. Mirrors Android's BackgroundScaleMode.</summary>
    public enum ThemeBackgroundScaleMode
    {
        Fill,     // crop to fill the screen
        Fit,      // whole image visible, may letterbox
        Stretch   // stretched to the exact bounds
    }

    /// <summary>
    /// Parsed representation of a PocketTavern / SillyTavern theme JSON file.
    /// Mirrors Android's PocketTavernColors + ThemeAssets + ParticleEffectConfig.
    /// </summary>
    public class PocketTavernTheme
    {
        // ── Identity ──────────────────────────────────────────────────────────
        public string Name { get; set; }
        public string Key  { get; set; }   // "default", a bundled file stem, or a user theme folder name

        /// <summary>True for the default theme and the themes shipped in Assets\Themes.</summary>
        public bool IsBuiltIn { get; set; }

        /// <summary>Folder holding theme.json and its assets, or null for flat bundled JSON files.</summary>
        public string FolderPath { get; set; }

        // ── Colors ────────────────────────────────────────────────────────────
        public Color BackgroundDeep    { get; set; }  // shadow_color          (Android: background)
        public Color BackgroundSurface { get; set; }  // blur_tint_color       (Android: surface)
        public Color BackgroundCard    { get; set; }  // surface + 6% white    (Android: surfaceVariant)
        public Color InputBackground   { get; set; }  // surface + 10% white   (Android: inputBackground)
        public Color BorderColor       { get; set; }  // border_color, or surface + 12% white

        public Color AccentPrimary   { get; set; }    // underline_text_color
        public Color TextPrimary     { get; set; }    // main_text_color
        public Color TextSecondary   { get; set; }    // quote_text_color
        public Color TextTertiary    { get; set; }    // textSecondary at 65% alpha

        public Color UserBubble     { get; set; }   // user_mes_blur_tint_color (alpha kept)
        public Color UserBubbleText { get; set; }   // user_mes_text_color, or derived from contrast
        public Color AiBubble       { get; set; }   // bot_mes_blur_tint_color (alpha kept)
        public Color AiBubbleText   { get; set; }   // bot_mes_text_color, or TextPrimary

        public Color  QuoteText      { get; set; }  // quote_text_color
        /// <summary>italic_text_color; null = inherit the bubble text color.</summary>
        public Color? ItalicText     { get; set; }
        public Color  CodeBackground { get; set; }  // code_background_color

        public ThemeAvatarShape AvatarShape { get; set; } = ThemeAvatarShape.Circle;

        // ── Assets ────────────────────────────────────────────────────────────
        public bool   HasBackgroundImage   { get; set; }
        public string BackgroundImagePath  { get; set; }  // null or absolute path
        public float  BackgroundOpacity    { get; set; } = 0.3f;
        public ThemeBackgroundScaleMode BackgroundScaleMode { get; set; } = ThemeBackgroundScaleMode.Fill;

        public bool   HasLogo     { get; set; }
        public string LogoPath    { get; set; }
        /// <summary>logo_tint; only used when the theme has no logo image of its own.</summary>
        public Color? LogoTint    { get; set; }

        public bool   HasAudio    { get; set; }
        public string AudioPath   { get; set; }
        public bool   AudioLoop   { get; set; } = true;

        // ── Particles ─────────────────────────────────────────────────────────
        public ParticleEffectConfig ParticleEffect { get; set; }

        /// <summary>Display name of the particle effect ("Fire &amp; Ice", "Embers", "Custom", "None").</summary>
        public string EffectName
        {
            get
            {
                var e = ParticleEffect;
                if (e == null || !e.Enabled) return "None";
                if (string.IsNullOrEmpty(e.Preset))
                    return e.Layers.Count > 0 ? "Custom" : "None";
                if (e.Preset.ToLowerInvariant() == "fireandice") return "Fire & Ice";
                return char.ToUpperInvariant(e.Preset[0]) + e.Preset.Substring(1);
            }
        }

        public PocketTavernTheme Clone()
        {
            return (PocketTavernTheme)MemberwiseClone();
        }
    }

    /// <summary>Top-level particle effect configuration: one or more layers plus global settings.</summary>
    public class ParticleEffectConfig
    {
        public string              Preset            { get; set; }
        public List<ParticleLayer> Layers            { get; set; } = new List<ParticleLayer>();
        public int                 AnimationDuration { get; set; } = 10000;
        public float               FadeEdgePercent   { get; set; } = 0.20f;
        public bool                BackgroundGlow    { get; set; } = true;
        public float               BackgroundGlowOpacity { get; set; } = 0.07f;
        public bool                Enabled           { get; set; } = true;

        public static ParticleEffectConfig None()
        {
            return new ParticleEffectConfig { Preset = "none", Enabled = false };
        }
    }

    /// <summary>Configuration for a single particle layer. Defaults match Android's ParticleLayerConfig.</summary>
    public class ParticleLayer
    {
        public int     Count    { get; set; } = 35;
        public string  Shape    { get; set; } = "circle";  // circle, square, diamond, star, snowflake, raindrop, cloud
        public string  Direction{ get; set; } = "up";      // up, down, left, right, random
        public float   SizeMin  { get; set; } = 2f;
        public float   SizeMax  { get; set; } = 7f;
        public float   SpeedMin { get; set; } = 0.3f;
        public float   SpeedMax { get; set; } = 0.7f;
        public float   WobbleAmplitude  { get; set; } = 0.5f;
        public float   WobbleFrequency  { get; set; } = 1.0f;
        public float   OpacityMin { get; set; } = 0.25f;
        public float   OpacityMax { get; set; } = 0.7f;
        public bool    Glow      { get; set; } = true;
        public float   GlowRadius{ get; set; } = 2.8f;
        public float   GlowOpacity{ get; set; } = 0.25f;
        public bool    Rotation  { get; set; }
        /// <summary>Layer colors; empty = derive from the theme accent.</summary>
        public List<Color> Colors { get; set; } = new List<Color>();

        public ParticleLayer Clone()
        {
            var c = (ParticleLayer)MemberwiseClone();
            c.Colors = new List<Color>(Colors);
            return c;
        }
    }
}
