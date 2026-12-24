using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace PocketTavern.UWP.Models
{
    public class ForgeGenerationParams
    {
        public string Prompt { get; set; } = "";
        public string NegativePrompt { get; set; } = "blurry, low quality, distorted, deformed, bad anatomy";
        public int Width { get; set; } = 512;
        public int Height { get; set; } = 768;
        public int Steps { get; set; } = 20;
        public float CfgScale { get; set; } = 7f;
        public string Sampler { get; set; } = "Euler";
        public int Seed { get; set; } = -1;
        /// <summary>Base64-encoded source image for img2img. Null = txt2img.</summary>
        public string SourceImageBase64 { get; set; }
        /// <summary>How much to change the source image (0.0 = identical, 1.0 = ignore source).</summary>
        public float DenoisingStrength { get; set; } = 0.5f;
        /// <summary>CLIP skip (SD WebUI: CLIP_stop_at_last_layers). 0/1 = server default.</summary>
        public int ClipSkip { get; set; } = 0;
    }

    public abstract class GenerationState
    {
        public sealed class Idle : GenerationState { }
        public sealed class Starting : GenerationState { }
        public sealed class InProgress : GenerationState
        {
            public float Progress { get; set; }
            public float Eta { get; set; }
            public string PreviewImage { get; set; }
        }
        public sealed class Complete : GenerationState
        {
            public string ImageBase64 { get; set; }
        }
        public sealed class Error : GenerationState
        {
            public string Message { get; set; }
        }
    }


    public enum ImageGenBackendType
    {
        SdWebui,
        ComfyUI,
        Dalle,
        Stability,
        Pollinations,
        HuggingFace,
        NanoGpt
    }

    public static class ImageGenBackendTypeExtensions
    {
        /// <summary>Stored config key. Same strings as the Android enum names.</summary>
        public static string ToKey(this ImageGenBackendType type)
        {
            switch (type)
            {
                case ImageGenBackendType.ComfyUI:      return "COMFYUI";
                case ImageGenBackendType.Dalle:        return "DALLE";
                case ImageGenBackendType.Stability:    return "STABILITY";
                case ImageGenBackendType.Pollinations: return "POLLINATIONS";
                case ImageGenBackendType.HuggingFace:  return "HUGGINGFACE";
                case ImageGenBackendType.NanoGpt:      return "NANO_GPT";
                default:                               return "SD_WEBUI";
            }
        }

        public static string DisplayName(this ImageGenBackendType type)
        {
            switch (type)
            {
                case ImageGenBackendType.ComfyUI:      return "ComfyUI";
                case ImageGenBackendType.Dalle:        return "DALL-E (OpenAI)";
                case ImageGenBackendType.Stability:    return "Stability AI";
                case ImageGenBackendType.Pollinations: return "Pollinations";
                case ImageGenBackendType.HuggingFace:  return "HuggingFace";
                case ImageGenBackendType.NanoGpt:      return "nano-gpt";
                default:                               return "SD WebUI / Forge";
            }
        }
    }

    public class ImageGenCapabilities
    {
        public bool SupportsSamplers { get; set; } = false;
        public bool SupportsSchedulers { get; set; } = false;
        public bool SupportsModels { get; set; } = false;
        public bool SupportsSteps { get; set; } = false;
        public bool SupportsCfgScale { get; set; } = false;
        public bool SupportsSeed { get; set; } = false;
        public bool SupportsNegativePrompt { get; set; } = false;
        public bool SupportsImg2Img { get; set; } = false;
        public bool SupportsClipSkip { get; set; } = false;
        public bool SupportsVae { get; set; } = false;
        public bool SupportsResolutionPresets { get; set; } = true;
        public bool SupportsProgress { get; set; } = false;
        public bool RequiresApiKey { get; set; } = false;
        public bool RequiresUrl { get; set; } = false;
        /// <summary>Whether interrupt/cancel really stops an in-flight generation.</summary>
        public bool SupportsCancel { get; set; } = true;
    }

    /// <summary>Outcome of a backend connection test. Message is the error text on failure.</summary>
    public class ImageGenTestResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }

        public static ImageGenTestResult Ok() =>
            new ImageGenTestResult { Success = true, Message = "Connection successful!" };

        public static ImageGenTestResult Fail(string message) =>
            new ImageGenTestResult { Success = false, Message = string.IsNullOrEmpty(message) ? "Connection failed" : message };
    }

    public class ImageGenConfig
    {
        public bool   Enabled       { get; set; } = false;
        public string ActiveBackend { get; set; } = "SD_WEBUI";
        public string SdWebuiUrl { get; set; } = "";
        public string ComfyuiUrl { get; set; } = "";
        public string DalleApiKey { get; set; } = "";
        public string DalleModel { get; set; } = "dall-e-3";
        public string StabilityApiKey { get; set; } = "";
        public string PollinationsApiKey { get; set; } = "";
        public string PollinationsModel { get; set; } = "flux";
        public string HuggingfaceApiKey { get; set; } = "";
        public string HuggingfaceModel { get; set; } = "stabilityai/stable-diffusion-xl-base-1.0";
        public string NanoGptApiKey { get; set; } = "";
        public string NanoGptModel { get; set; } = "chroma";
        public string SdModel { get; set; } = "";
        public string Sampler { get; set; } = "Euler";
        public string Scheduler { get; set; } = "";
        public int Steps { get; set; } = 20;
        public float CfgScale { get; set; } = 7f;
        public int Seed { get; set; } = -1;
        public string NegativePrompt { get; set; } = "blurry, low quality, distorted, deformed, bad anatomy";
        public int ClipSkip { get; set; } = 1;
        public int Width { get; set; } = 512;
        public int Height { get; set; } = 768;

        /// <summary>
        /// Parses a stored backend key. Unknown keys fall back to SD WebUI, as on Android.
        /// "NANOGPT" is the key older UWP builds wrote; Android writes "NANO_GPT".
        /// </summary>
        public static ImageGenBackendType ParseBackendKey(string key)
        {
            switch ((key ?? "").Trim().ToUpperInvariant())
            {
                case "COMFYUI":      return ImageGenBackendType.ComfyUI;
                case "DALLE":        return ImageGenBackendType.Dalle;
                case "STABILITY":    return ImageGenBackendType.Stability;
                case "POLLINATIONS": return ImageGenBackendType.Pollinations;
                case "HUGGINGFACE":  return ImageGenBackendType.HuggingFace;
                case "NANO_GPT":
                case "NANOGPT":      return ImageGenBackendType.NanoGpt;
                default:             return ImageGenBackendType.SdWebui;
            }
        }

        [JsonIgnore]
        public ImageGenBackendType ActiveBackendType => ParseBackendKey(ActiveBackend);

        /// <summary>Whether the active backend has its required connection info filled in.</summary>
        [JsonIgnore]
        public bool IsActiveBackendConfigured
        {
            get
            {
                switch (ActiveBackendType)
                {
                    case ImageGenBackendType.SdWebui:     return !string.IsNullOrWhiteSpace(SdWebuiUrl);
                    case ImageGenBackendType.ComfyUI:     return !string.IsNullOrWhiteSpace(ComfyuiUrl);
                    case ImageGenBackendType.Dalle:       return !string.IsNullOrWhiteSpace(DalleApiKey);
                    case ImageGenBackendType.Stability:   return !string.IsNullOrWhiteSpace(StabilityApiKey);
                    case ImageGenBackendType.HuggingFace: return !string.IsNullOrWhiteSpace(HuggingfaceApiKey);
                    case ImageGenBackendType.NanoGpt:     return !string.IsNullOrWhiteSpace(NanoGptApiKey);
                    default:                              return true; // Pollinations: no required field
                }
            }
        }
    }
}
