using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using PocketTavern.UWP.Models;

namespace PocketTavern.UWP.Services
{
    /// <summary>
    /// Stable Diffusion WebUI / Forge image generation backend.
    /// Endpoint: /sdapi/v1/
    /// </summary>
    public class SdWebuiImageGenBackend : IImageGenBackend
    {
        private static readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromSeconds(300) };
        private readonly Func<ImageGenConfig> _getConfig;

        public SdWebuiImageGenBackend(Func<ImageGenConfig> getConfig)
        {
            _getConfig = getConfig;
        }

        public ImageGenBackendType Type => ImageGenBackendType.SdWebui;

        public ImageGenCapabilities Capabilities => new ImageGenCapabilities
        {
            SupportsSamplers = true,
            SupportsSchedulers = false,
            SupportsModels = true,
            SupportsSteps = true,
            SupportsCfgScale = true,
            SupportsSeed = true,
            SupportsNegativePrompt = true,
            SupportsImg2Img = true,
            SupportsClipSkip = true,
            SupportsVae = true,
            SupportsResolutionPresets = true,
            SupportsProgress = true,
            RequiresUrl = true
        };

        // Android falls back to http://localhost when no URL is set.
        private string BaseUrl
        {
            get
            {
                var url = (_getConfig().SdWebuiUrl ?? "").Trim().TrimEnd('/');
                return url.Length == 0 ? "http://localhost" : url;
            }
        }

        public async Task<bool> TestConnectionAsync() =>
            (await TestConnectionDetailedAsync()).Success;

        public async Task<ImageGenTestResult> TestConnectionDetailedAsync()
        {
            try
            {
                using (var resp = await _http.GetAsync(BaseUrl + "/sdapi/v1/options"))
                {
                    if (!resp.IsSuccessStatusCode)
                        return ImageGenTestResult.Fail($"Connection failed: HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}");
                    // Android decodes the body as JSON; a non-JSON page (wrong port, a proxy
                    // login page) is a failure there too.
                    JObject.Parse(await resp.Content.ReadAsStringAsync());
                    return ImageGenTestResult.Ok();
                }
            }
            catch (Exception ex)
            {
                return ImageGenTestResult.Fail("Connection failed: " + ex.Message);
            }
        }

        public async Task<List<string>> GetSamplersAsync()
        {
            try
            {
                using (var resp = await _http.GetAsync(BaseUrl + "/sdapi/v1/samplers"))
                {
                    if (!resp.IsSuccessStatusCode) return new List<string>();
                    var arr = JArray.Parse(await resp.Content.ReadAsStringAsync());
                    return arr.Select(t => t["name"]?.ToString()).Where(n => n != null).ToList();
                }
            }
            catch { return new List<string>(); }
        }

        public Task<List<string>> GetSchedulersAsync() => Task.FromResult(new List<string>());

        public async Task<List<string>> GetModelsAsync()
        {
            try
            {
                using (var resp = await _http.GetAsync(BaseUrl + "/sdapi/v1/sd-models"))
                {
                    if (!resp.IsSuccessStatusCode) return new List<string>();
                    var arr = JArray.Parse(await resp.Content.ReadAsStringAsync());
                    return arr.Select(t => t["title"]?.ToString()).Where(n => n != null).ToList();
                }
            }
            catch { return new List<string>(); }
        }

        public async Task GenerateAsync(ForgeGenerationParams parameters, IProgress<GenerationState> progress, CancellationToken ct = default)
        {
            progress?.Report(new GenerationState.Starting());
            try
            {
                var isImg2Img = parameters.SourceImageBase64 != null;
                var endpoint = isImg2Img ? "/sdapi/v1/img2img" : "/sdapi/v1/txt2img";

                var requestBody = new JObject { ["prompt"] = parameters.Prompt ?? "" };
                // e.g. {"CLIP_stop_at_last_layers": 2}; left out when CLIP skip is the server default
                if (parameters.ClipSkip > 1)
                    requestBody["override_settings"] = new JObject { ["CLIP_stop_at_last_layers"] = parameters.ClipSkip };
                requestBody["override_settings_restore_afterwards"] = true;
                requestBody["negative_prompt"] = parameters.NegativePrompt ?? "";
                if (isImg2Img)
                    requestBody["init_images"] = new JArray(parameters.SourceImageBase64);
                requestBody["steps"] = parameters.Steps;
                requestBody["cfg_scale"] = parameters.CfgScale;
                requestBody["width"] = parameters.Width;
                requestBody["height"] = parameters.Height;
                requestBody["sampler_name"] = parameters.Sampler ?? "Euler";
                if (isImg2Img)
                    requestBody["denoising_strength"] = parameters.DenoisingStrength;
                requestBody["seed"] = parameters.Seed;
                requestBody["batch_size"] = 1;
                requestBody["n_iter"] = 1;
                requestBody["send_images"] = true;
                requestBody["save_images"] = false;

                using (var content = new StringContent(requestBody.ToString(Newtonsoft.Json.Formatting.None), Encoding.UTF8, "application/json"))
                using (var resp = await _http.PostAsync(BaseUrl + endpoint, content, ct))
                {
                    var text = await resp.Content.ReadAsStringAsync();
                    if (!resp.IsSuccessStatusCode)
                        throw new Exception($"HTTP {(int)resp.StatusCode}: {Truncate(text, 300)}");

                    var body = JObject.Parse(text);
                    var images = body["images"] as JArray;
                    var image = images?.FirstOrDefault()?.ToString();
                    if (!string.IsNullOrEmpty(image))
                        progress?.Report(new GenerationState.Complete { ImageBase64 = image });
                    else
                        progress?.Report(new GenerationState.Error { Message = "No image generated" });
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (OperationCanceledException)
            {
                progress?.Report(new GenerationState.Error { Message = "Request timed out" });
            }
            catch (Exception ex)
            {
                progress?.Report(new GenerationState.Error { Message = string.IsNullOrEmpty(ex.Message) ? "Generation failed" : ex.Message });
            }
        }

        public async Task InterruptAsync()
        {
            try
            {
                using (var content = new StringContent("{}", Encoding.UTF8, "application/json"))
                using (await _http.PostAsync(BaseUrl + "/sdapi/v1/interrupt", content)) { }
            }
            catch { }
        }

        public async Task SetModelAsync(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return;
            try
            {
                var body = new JObject { ["sd_model_checkpoint"] = model };
                using (var content = new StringContent(body.ToString(Newtonsoft.Json.Formatting.None), Encoding.UTF8, "application/json"))
                using (await _http.PostAsync(BaseUrl + "/sdapi/v1/options", content)) { }
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[ImageGen] Failed to set model: " + ex.Message);
            }
        }

        private static string Truncate(string s, int max) =>
            string.IsNullOrEmpty(s) || s.Length <= max ? (s ?? "") : s.Substring(0, max);
    }
}
