using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using PocketTavern.UWP.Data;
using PocketTavern.UWP.Models;

namespace PocketTavern.UWP.Services
{
    /// <summary>
    /// Orchestrates image generation backends. Matches Android's ImageGenRepository.
    /// </summary>
    public class ImageGenService
    {
        public const string BaseNegativePrompt =
            "worst quality, low quality, bad anatomy, bad hands, " +
            "missing fingers, extra digit, fewer digits, cropped, " +
            "normal quality, jpeg artifacts, signature, watermark, " +
            "username, blurry, ugly, deformed, long neck, mutation, " +
            "mutated, extra limbs, fused body, gross proportions, " +
            "disfigured, malformed limbs, text, error, extra arms";

        /// <summary>Default img2img denoising for extension requests (portraits). Scenes pass 0.72.</summary>
        public const float DefaultExtensionDenoisingStrength = 0.55f;

        private readonly SettingsStorage _settings;
        private readonly Dictionary<ImageGenBackendType, IImageGenBackend> _backends;

        public ImageGenService(SettingsStorage settings)
        {
            _settings = settings;
            Func<ImageGenConfig> getConfig = () => _settings.GetImageGenConfig();
            _backends = new Dictionary<ImageGenBackendType, IImageGenBackend>
            {
                [ImageGenBackendType.SdWebui]    = new SdWebuiImageGenBackend(getConfig),
                [ImageGenBackendType.ComfyUI]    = new ComfyUiImageGenBackend(getConfig),
                [ImageGenBackendType.Dalle]      = new DalleImageGenBackend(getConfig),
                [ImageGenBackendType.Stability]  = new StabilityImageGenBackend(getConfig),
                [ImageGenBackendType.Pollinations] = new PollinationsImageGenBackend(getConfig),
                [ImageGenBackendType.HuggingFace] = new HuggingFaceImageGenBackend(getConfig),
                [ImageGenBackendType.NanoGpt]     = new NanoGptImageGenBackend(getConfig)
            };
        }

        public IImageGenBackend GetActiveBackend()
        {
            var config = _settings.GetImageGenConfig();
            var type = ImageGenConfig.ParseBackendKey(config.ActiveBackend);
            return _backends.TryGetValue(type, out var backend)
                ? backend
                : _backends[ImageGenBackendType.SdWebui];
        }

        public IImageGenBackend GetBackend(ImageGenBackendType type) =>
            _backends.TryGetValue(type, out var b) ? b : _backends[ImageGenBackendType.SdWebui];

        /// <summary>All backends this build offers, in display order.</summary>
        public List<ImageGenBackendType> GetAvailableBackends() => _backends.Keys.ToList();

        /// <summary>Capability flags of the active backend.</summary>
        public ImageGenCapabilities GetCapabilities() => GetActiveBackend().Capabilities;

        /// <summary>Whether the active backend has its URL or API key filled in.</summary>
        public bool IsActiveBackendConfigured() => _settings.GetImageGenConfig().IsActiveBackendConfigured;

        public Task GenerateAsync(ForgeGenerationParams parameters, IProgress<GenerationState> progress,
            CancellationToken ct = default)
        {
            var backend = GetActiveBackend();
            DebugLogger.Log("ImageGen: dispatching to " + backend.Type.ToKey());
            return backend.GenerateAsync(parameters, progress, ct);
        }

        public Task<bool> TestConnectionAsync() =>
            GetActiveBackend().TestConnectionAsync();

        /// <summary>Connection test with the backend's own failure message.</summary>
        public Task<ImageGenTestResult> TestConnectionDetailedAsync() =>
            GetActiveBackend().TestConnectionDetailedAsync();

        public Task<List<string>> GetSamplersAsync() =>
            GetActiveBackend().GetSamplersAsync();

        public Task<List<string>> GetSchedulersAsync() =>
            GetActiveBackend().GetSchedulersAsync();

        public Task<List<string>> GetModelsAsync() =>
            GetActiveBackend().GetModelsAsync();

        public Task InterruptAsync() =>
            GetActiveBackend().InterruptAsync();

        /// <summary>Switches the checkpoint on backends that hold it server-side (SD WebUI / Forge).</summary>
        public Task SetModelAsync(string model) =>
            GetActiveBackend().SetModelAsync(model);

        /// <summary>
        /// The active backend's capability flags as the JSON object PT.getImageBackendCapabilities()
        /// returns to JS extensions. Never throws: "{}" on failure.
        /// </summary>
        public string GetImageCapsJson()
        {
            try
            {
                var caps = GetCapabilities();
                return new JObject
                {
                    ["supportsImg2Img"] = caps.SupportsImg2Img,
                    ["supportsNegativePrompt"] = caps.SupportsNegativePrompt,
                    ["supportsSeed"] = caps.SupportsSeed,
                    ["supportsSteps"] = caps.SupportsSteps,
                    ["supportsCfgScale"] = caps.SupportsCfgScale,
                    ["supportsResolutionPresets"] = caps.SupportsResolutionPresets
                }.ToString(Newtonsoft.Json.Formatting.None);
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[ImageCaps] refresh failed: " + ex.Message);
                return "{}";
            }
        }

        /// <summary>
        /// Returns the source image to send for img2img, or null when the active backend cannot
        /// use one. Backends without img2img ignore init images entirely, which used to fail
        /// silently and look like "img2img did nothing"; this logs the fallback instead.
        /// </summary>
        public string ResolveSourceImage(string requestedSourceBase64)
        {
            if (string.IsNullOrEmpty(requestedSourceBase64)) return null;
            if (GetCapabilities().SupportsImg2Img) return requestedSourceBase64;
            DebugLogger.Log("[ImageGen] img2img requested but " + _settings.GetImageGenConfig().ActiveBackend +
                " does not support it -- falling back to txt2img");
            return null;
        }

        /// <summary>Build generation params from the current config.</summary>
        public ForgeGenerationParams BuildParams(string prompt, string sourceImageBase64 = null)
        {
            var config = _settings.GetImageGenConfig();
            return new ForgeGenerationParams
            {
                Prompt = prompt,
                NegativePrompt = CombineNegative(config.NegativePrompt),
                Width = config.Width,
                Height = config.Height,
                Steps = config.Steps,
                CfgScale = config.CfgScale,
                Sampler = config.Sampler,
                Seed = config.Seed,
                SourceImageBase64 = ResolveSourceImage(sourceImageBase64),
                ClipSkip = config.ClipSkip
            };
        }

        /// <summary>
        /// Build generation params for a JS extension request (PT.generateImage). optionsJson may
        /// override width, height, negativePrompt, seed, sourceImageBase64 and denoisingStrength;
        /// everything else comes from the saved config. The source image is dropped when the
        /// active backend has no img2img.
        /// </summary>
        public ForgeGenerationParams BuildExtensionParams(string prompt, string optionsJson)
        {
            var config = _settings.GetImageGenConfig();

            JObject options;
            try { options = string.IsNullOrWhiteSpace(optionsJson) ? new JObject() : JObject.Parse(optionsJson); }
            catch { options = new JObject(); }

            var userNeg = OptString(options, "negativePrompt") ?? config.NegativePrompt ?? "";
            var requestedSource = OptString(options, "sourceImageBase64");
            if (string.IsNullOrEmpty(requestedSource)) requestedSource = null;

            return new ForgeGenerationParams
            {
                Prompt = prompt,
                NegativePrompt = CombineNegative(userNeg),
                Width = OptInt(options, "width", config.Width),
                Height = OptInt(options, "height", config.Height),
                Steps = config.Steps,
                CfgScale = config.CfgScale,
                Sampler = config.Sampler,
                Seed = OptInt(options, "seed", config.Seed),
                SourceImageBase64 = ResolveSourceImage(requestedSource),
                DenoisingStrength = OptFloat(options, "denoisingStrength", DefaultExtensionDenoisingStrength),
                ClipSkip = config.ClipSkip
            };
        }

        /// <summary>The built-in negative prompt with the user's own appended.</summary>
        public static string CombineNegative(string userNegative)
        {
            return string.IsNullOrWhiteSpace(userNegative)
                ? BaseNegativePrompt
                : BaseNegativePrompt + ", " + userNegative;
        }

        private static string OptString(JObject o, string name)
        {
            var t = o[name];
            if (t == null || t.Type == JTokenType.Null) return null;
            return t.Type == JTokenType.String ? t.Value<string>() : t.ToString();
        }

        private static int OptInt(JObject o, string name, int fallback)
        {
            var t = o[name];
            if (t == null) return fallback;
            try
            {
                if (t.Type == JTokenType.Integer) return t.Value<int>();
                if (t.Type == JTokenType.Float) return (int)t.Value<double>();
                if (t.Type == JTokenType.String &&
                    double.TryParse(t.Value<string>(), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var d))
                    return (int)d;
            }
            catch { }
            return fallback;
        }

        private static float OptFloat(JObject o, string name, float fallback)
        {
            var t = o[name];
            if (t == null) return fallback;
            try
            {
                if (t.Type == JTokenType.Integer || t.Type == JTokenType.Float) return (float)t.Value<double>();
                if (t.Type == JTokenType.String &&
                    double.TryParse(t.Value<string>(), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var d))
                    return (float)d;
            }
            catch { }
            return fallback;
        }
    }
}
