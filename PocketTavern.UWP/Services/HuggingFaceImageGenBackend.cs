using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using PocketTavern.UWP.Models;

namespace PocketTavern.UWP.Services
{
    /// <summary>HuggingFace Inference API image generation backend.</summary>
    public class HuggingFaceImageGenBackend : IImageGenBackend
    {
        private const string DefaultModel = "stabilityai/stable-diffusion-xl-base-1.0";
        private static readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromSeconds(180) };
        private readonly Func<ImageGenConfig> _getConfig;

        public HuggingFaceImageGenBackend(Func<ImageGenConfig> getConfig)
        {
            _getConfig = getConfig;
        }

        public ImageGenBackendType Type => ImageGenBackendType.HuggingFace;

        public ImageGenCapabilities Capabilities => new ImageGenCapabilities
        {
            SupportsSteps = true,
            SupportsCfgScale = true,
            SupportsSeed = true,
            SupportsNegativePrompt = true,
            SupportsResolutionPresets = true,
            RequiresApiKey = true
        };

        public async Task<bool> TestConnectionAsync() =>
            (await TestConnectionDetailedAsync()).Success;

        public async Task<ImageGenTestResult> TestConnectionDetailedAsync()
        {
            var config = _getConfig();
            if (string.IsNullOrWhiteSpace(config.HuggingfaceApiKey))
                return ImageGenTestResult.Fail("No API key configured");
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, "https://huggingface.co/api/whoami-v2"))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.HuggingfaceApiKey.Trim());
                    using (var resp = await _http.SendAsync(req))
                    {
                        return resp.IsSuccessStatusCode
                            ? ImageGenTestResult.Ok()
                            : ImageGenTestResult.Fail($"HTTP {(int)resp.StatusCode}: {resp.ReasonPhrase}");
                    }
                }
            }
            catch (Exception ex)
            {
                return ImageGenTestResult.Fail("Connection failed: " + ex.Message);
            }
        }

        public Task<List<string>> GetSamplersAsync() => Task.FromResult(new List<string>());
        public Task<List<string>> GetSchedulersAsync() => Task.FromResult(new List<string>());
        public Task<List<string>> GetModelsAsync() => Task.FromResult(new List<string>
        {
            "stabilityai/stable-diffusion-xl-base-1.0",
            "runwayml/stable-diffusion-v1-5",
            "CompVis/stable-diffusion-v1-4",
            "stabilityai/stable-diffusion-2-1"
        });

        public async Task GenerateAsync(ForgeGenerationParams parameters, IProgress<GenerationState> progress, CancellationToken ct = default)
        {
            progress?.Report(new GenerationState.Starting());
            try
            {
                var config = _getConfig();
                if (string.IsNullOrWhiteSpace(config.HuggingfaceApiKey))
                {
                    progress?.Report(new GenerationState.Error { Message = "No HuggingFace API key configured" });
                    return;
                }

                // Null fields are left out of the request, as on Android.
                var hfParams = new JObject();
                if (!string.IsNullOrWhiteSpace(parameters.NegativePrompt))
                    hfParams["negative_prompt"] = parameters.NegativePrompt;
                hfParams["width"] = parameters.Width;
                hfParams["height"] = parameters.Height;
                hfParams["num_inference_steps"] = parameters.Steps;
                hfParams["guidance_scale"] = parameters.CfgScale;
                if (parameters.Seed != -1)
                    hfParams["seed"] = parameters.Seed;

                var body = new JObject
                {
                    ["inputs"] = parameters.Prompt ?? "",
                    ["parameters"] = hfParams
                };

                var modelId = !string.IsNullOrWhiteSpace(config.HuggingfaceModel)
                    ? config.HuggingfaceModel.Trim()
                    : DefaultModel;

                using (var req = new HttpRequestMessage(HttpMethod.Post,
                    "https://api-inference.huggingface.co/models/" + modelId))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.HuggingfaceApiKey.Trim());
                    req.Content = new StringContent(body.ToString(Newtonsoft.Json.Formatting.None), Encoding.UTF8, "application/json");

                    using (var resp = await _http.SendAsync(req, ct))
                    {
                        if (!resp.IsSuccessStatusCode)
                        {
                            var err = await resp.Content.ReadAsStringAsync();
                            throw new Exception(string.IsNullOrEmpty(err) ? $"HTTP {(int)resp.StatusCode}" : err);
                        }

                        var imageBytes = await resp.Content.ReadAsByteArrayAsync();
                        if (imageBytes == null || imageBytes.Length == 0) throw new Exception("Empty response");
                        progress?.Report(new GenerationState.Complete { ImageBase64 = Convert.ToBase64String(imageBytes) });
                    }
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

        public Task InterruptAsync() => Task.CompletedTask;

        public Task SetModelAsync(string model) => Task.CompletedTask;
    }
}
