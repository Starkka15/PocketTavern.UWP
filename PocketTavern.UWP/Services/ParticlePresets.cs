using System.Collections.Generic;
using Windows.UI;
using PocketTavern.UWP.Models;

namespace PocketTavern.UWP.Services
{
    /// <summary>Named particle presets. Mirrors Android's ParticlePresets.</summary>
    public static class ParticlePresets
    {
        public static ParticleEffectConfig Resolve(string name)
        {
            switch ((name ?? "").ToLowerInvariant())
            {
                case "embers":     return Embers();
                case "snow":       return Snow();
                case "bubbles":    return Bubbles();
                case "rain":       return Rain();
                case "sparkles":   return Sparkles();
                case "fireandice": return FireAndIce();
                default:           return ParticleEffectConfig.None();
            }
        }

        private static List<Color> Hex(params string[] colors)
        {
            var list = new List<Color>();
            foreach (var c in colors) list.Add(ThemeManager.ColorFromHex(c));
            return list;
        }

        public static ParticleEffectConfig Embers()
        {
            return new ParticleEffectConfig
            {
                Preset = "embers",
                BackgroundGlow = true,
                Layers =
                {
                    new ParticleLayer
                    {
                        Count = 35, Shape = "circle", Direction = "up",
                        SizeMin = 2f, SizeMax = 7f, SpeedMin = 0.3f, SpeedMax = 0.7f,
                        WobbleAmplitude = 0.5f, WobbleFrequency = 1.0f,
                        OpacityMin = 0.25f, OpacityMax = 0.7f,
                        Glow = true, GlowRadius = 2.8f, GlowOpacity = 0.25f,
                        Colors = Hex("#FF6B00", "#FFB347", "#E84A1B")
                    }
                }
            };
        }

        public static ParticleEffectConfig Snow()
        {
            return new ParticleEffectConfig
            {
                Preset = "snow",
                BackgroundGlow = false,
                Layers =
                {
                    new ParticleLayer
                    {
                        Count = 40, Shape = "snowflake", Direction = "down",
                        SizeMin = 3f, SizeMax = 9f, SpeedMin = 0.15f, SpeedMax = 0.4f,
                        WobbleAmplitude = 0.6f, WobbleFrequency = 0.8f,
                        OpacityMin = 0.3f, OpacityMax = 0.8f,
                        Glow = false, Rotation = true,
                        Colors = Hex("#FFFFFF", "#E0F0FF", "#B0D8F0")
                    }
                }
            };
        }

        public static ParticleEffectConfig Bubbles()
        {
            return new ParticleEffectConfig
            {
                Preset = "bubbles",
                BackgroundGlow = false,
                AnimationDuration = 14000,
                Layers =
                {
                    new ParticleLayer
                    {
                        Count = 20, Shape = "circle", Direction = "up",
                        SizeMin = 6f, SizeMax = 16f, SpeedMin = 0.1f, SpeedMax = 0.3f,
                        WobbleAmplitude = 0.3f, WobbleFrequency = 0.6f,
                        OpacityMin = 0.08f, OpacityMax = 0.25f,
                        Glow = true, GlowRadius = 1.5f, GlowOpacity = 0.15f,
                        Colors = Hex("#80D0FF", "#60E0C0", "#FFFFFF")
                    }
                }
            };
        }

        public static ParticleEffectConfig Rain()
        {
            return new ParticleEffectConfig
            {
                Preset = "rain",
                BackgroundGlow = false,
                AnimationDuration = 6000,
                Layers =
                {
                    new ParticleLayer
                    {
                        Count = 60, Shape = "raindrop", Direction = "down",
                        SizeMin = 2f, SizeMax = 4f, SpeedMin = 0.8f, SpeedMax = 1.5f,
                        WobbleAmplitude = 0.05f, WobbleFrequency = 0.3f,
                        OpacityMin = 0.15f, OpacityMax = 0.5f,
                        Glow = false,
                        Colors = Hex("#AACCEE", "#DDEEFF", "#88AADD")
                    }
                }
            };
        }

        public static ParticleEffectConfig Sparkles()
        {
            return new ParticleEffectConfig
            {
                Preset = "sparkles",
                BackgroundGlow = false,
                AnimationDuration = 8000,
                Layers =
                {
                    new ParticleLayer
                    {
                        Count = 50, Shape = "star", Direction = "random",
                        SizeMin = 1.5f, SizeMax = 4f, SpeedMin = 0.1f, SpeedMax = 0.5f,
                        WobbleAmplitude = 0.2f, WobbleFrequency = 2.0f,
                        OpacityMin = 0.1f, OpacityMax = 0.9f,
                        Glow = true, GlowRadius = 3.0f, GlowOpacity = 0.3f,
                        Rotation = true,
                        Colors = Hex("#FFFFFF", "#FFD700", "#FFFACD")
                    }
                }
            };
        }

        public static ParticleEffectConfig FireAndIce()
        {
            return new ParticleEffectConfig
            {
                Preset = "fireAndIce",
                BackgroundGlow = true,
                BackgroundGlowOpacity = 0.10f,
                Layers =
                {
                    // Fire embers rising
                    new ParticleLayer
                    {
                        Count = 25, Shape = "circle", Direction = "up",
                        SizeMin = 2f, SizeMax = 6f, SpeedMin = 0.3f, SpeedMax = 0.7f,
                        WobbleAmplitude = 0.5f, WobbleFrequency = 1.0f,
                        OpacityMin = 0.25f, OpacityMax = 0.6f,
                        Glow = true, GlowRadius = 2.8f, GlowOpacity = 0.25f,
                        Colors = Hex("#FF6B00", "#FFB347", "#E84A1B")
                    },
                    // Ice snowflakes falling
                    new ParticleLayer
                    {
                        Count = 15, Shape = "snowflake", Direction = "down",
                        SizeMin = 3f, SizeMax = 7f, SpeedMin = 0.15f, SpeedMax = 0.35f,
                        WobbleAmplitude = 0.6f, WobbleFrequency = 0.8f,
                        OpacityMin = 0.2f, OpacityMax = 0.5f,
                        Glow = false, Rotation = true,
                        Colors = Hex("#00BFFF", "#4DD0E1", "#E0F0FF")
                    }
                }
            };
        }
    }
}
