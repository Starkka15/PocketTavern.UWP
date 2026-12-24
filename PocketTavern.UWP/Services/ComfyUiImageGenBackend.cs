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
    /// <summary>ComfyUI image generation backend.</summary>
    public class ComfyUiImageGenBackend : IImageGenBackend
    {
        private static readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromSeconds(300) };
        private static readonly Random _rng = new Random();
        private readonly Func<ImageGenConfig> _getConfig;

        public ComfyUiImageGenBackend(Func<ImageGenConfig> getConfig)
        {
            _getConfig = getConfig;
        }

        public ImageGenBackendType Type => ImageGenBackendType.ComfyUI;

        public ImageGenCapabilities Capabilities => new ImageGenCapabilities
        {
            SupportsSamplers = true,
            SupportsSteps = true,
            SupportsCfgScale = true,
            SupportsSeed = true,
            SupportsNegativePrompt = true,
            SupportsResolutionPresets = true,
            SupportsProgress = true,
            RequiresUrl = true
        };

        private string BaseUrl => (_getConfig().ComfyuiUrl ?? "").Trim().TrimEnd('/');

        private static List<string> FallbackSamplers() =>
            new List<string> { "euler", "euler_ancestral", "dpmpp_2m", "dpmpp_sde", "ddim", "uni_pc" };

        private static List<string> FallbackSchedulers() =>
            new List<string> { "normal", "karras", "exponential", "sgm_uniform" };

        public async Task<bool> TestConnectionAsync() =>
            (await TestConnectionDetailedAsync()).Success;

        public async Task<ImageGenTestResult> TestConnectionDetailedAsync()
        {
            try
            {
                var baseUrl = BaseUrl;
                if (string.IsNullOrWhiteSpace(baseUrl))
                    return ImageGenTestResult.Fail("No ComfyUI URL configured");
                using (var resp = await _http.GetAsync(baseUrl + "/system_stats"))
                {
                    return resp.IsSuccessStatusCode
                        ? ImageGenTestResult.Ok()
                        : ImageGenTestResult.Fail($"HTTP {(int)resp.StatusCode}");
                }
            }
            catch (Exception ex)
            {
                return ImageGenTestResult.Fail("Connection failed: " + ex.Message);
            }
        }

        /// <summary>Reads one option list out of /object_info/{node}. Throws when the request or parse failed.</summary>
        private async Task<List<string>> GetObjectInfoListAsync(string node, string input)
        {
            using (var resp = await _http.GetAsync(BaseUrl + "/object_info/" + node))
            {
                var root = JObject.Parse(await resp.Content.ReadAsStringAsync());
                var options = root[node]?["input"]?["required"]?[input] as JArray;
                var first = options != null && options.Count > 0 ? options[0] as JArray : null;
                if (first == null) return new List<string>();
                return first
                    .Where(t => t.Type == JTokenType.String)
                    .Select(t => t.Value<string>())
                    .ToList();
            }
        }

        public async Task<List<string>> GetSamplersAsync()
        {
            try { return await GetObjectInfoListAsync("KSampler", "sampler_name"); }
            catch { return FallbackSamplers(); }
        }

        public async Task<List<string>> GetSchedulersAsync()
        {
            try { return await GetObjectInfoListAsync("KSampler", "scheduler"); }
            catch { return FallbackSchedulers(); }
        }

        public async Task<List<string>> GetModelsAsync()
        {
            try { return await GetObjectInfoListAsync("CheckpointLoaderSimple", "ckpt_name"); }
            catch { return new List<string>(); }
        }

        public async Task GenerateAsync(ForgeGenerationParams parameters, IProgress<GenerationState> progress, CancellationToken ct = default)
        {
            progress?.Report(new GenerationState.Starting());
            try
            {
                var baseUrl = BaseUrl;
                if (string.IsNullOrWhiteSpace(baseUrl))
                {
                    progress?.Report(new GenerationState.Error { Message = "No ComfyUI URL configured" });
                    return;
                }

                var config = _getConfig();
                long seed;
                if (parameters.Seed == -1)
                {
                    lock (_rng) { seed = _rng.Next(int.MaxValue); }
                }
                else
                {
                    seed = parameters.Seed;
                }
                var sampler = (config.Sampler ?? "euler").ToLowerInvariant().Replace(" ", "_");

                var workflow = BuildDefaultWorkflow(
                    parameters.Prompt ?? "", parameters.NegativePrompt ?? "",
                    parameters.Width, parameters.Height,
                    parameters.Steps, parameters.CfgScale,
                    sampler, seed);

                var payload = new JObject { ["prompt"] = workflow };
                string promptId;
                using (var req = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/prompt"))
                {
                    req.Content = new StringContent(payload.ToString(Newtonsoft.Json.Formatting.None), Encoding.UTF8, "application/json");
                    using (var resp = await _http.SendAsync(req, ct))
                    {
                        if (!resp.IsSuccessStatusCode)
                            throw new Exception($"HTTP {(int)resp.StatusCode}");
                        var promptResp = JObject.Parse(await resp.Content.ReadAsStringAsync());
                        promptId = promptResp["prompt_id"]?.ToString();
                        if (string.IsNullOrEmpty(promptId))
                            throw new Exception("No prompt_id returned");
                    }
                }

                // Poll for completion
                while (true)
                {
                    await Task.Delay(1000, ct);

                    string histBody;
                    using (var histResp = await _http.GetAsync(baseUrl + "/history/" + promptId, ct))
                    {
                        histBody = await histResp.Content.ReadAsStringAsync();
                    }
                    if (string.IsNullOrEmpty(histBody)) continue;

                    var histRoot = JObject.Parse(histBody);
                    var promptHist = histRoot[promptId] as JObject;
                    if (promptHist == null) continue;

                    // The SaveImage node output (node "9" in our workflow)
                    var outputs = promptHist["outputs"] as JObject;
                    var saveNode = outputs?["9"] as JObject;
                    var images = saveNode?["images"] as JArray;
                    var firstImage = images?.FirstOrDefault() as JObject;
                    if (firstImage == null) continue;

                    var filename = firstImage["filename"]?.ToString();
                    if (filename == null) continue;

                    var subfolder = firstImage["subfolder"]?.ToString() ?? "";
                    var imageType = firstImage["type"]?.ToString() ?? "output";
                    var imgUrl = baseUrl + "/view?filename=" + Uri.EscapeDataString(filename)
                        + "&subfolder=" + Uri.EscapeDataString(subfolder)
                        + "&type=" + Uri.EscapeDataString(imageType);

                    using (var imgResp = await _http.GetAsync(imgUrl, ct))
                    {
                        if (!imgResp.IsSuccessStatusCode) throw new Exception("Failed to download image");
                        var imageBytes = await imgResp.Content.ReadAsByteArrayAsync();
                        progress?.Report(new GenerationState.Complete { ImageBase64 = Convert.ToBase64String(imageBytes) });
                    }
                    return;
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
                using (var content = new StringContent("", Encoding.UTF8, "application/json"))
                using (await _http.PostAsync(BaseUrl + "/interrupt", content)) { }
            }
            catch { }
        }

        public Task SetModelAsync(string model) => Task.CompletedTask;

        /// <summary>
        /// Minimal ComfyUI workflow: CheckpointLoader -> KSampler -> VAEDecode -> SaveImage.
        /// Built as a JObject so prompt text (quotes, newlines) is always escaped correctly and
        /// numbers never pick up a locale decimal comma.
        /// </summary>
        private static JObject BuildDefaultWorkflow(
            string prompt, string negativePrompt,
            int width, int height, int steps, float cfgScale,
            string sampler, long seed)
        {
            return new JObject
            {
                ["3"] = new JObject
                {
                    ["class_type"] = "KSampler",
                    ["inputs"] = new JObject
                    {
                        ["seed"] = seed,
                        ["steps"] = steps,
                        ["cfg"] = cfgScale,
                        ["sampler_name"] = sampler,
                        ["scheduler"] = "normal",
                        ["denoise"] = 1,
                        ["model"] = new JArray("4", 0),
                        ["positive"] = new JArray("6", 0),
                        ["negative"] = new JArray("7", 0),
                        ["latent_image"] = new JArray("5", 0)
                    }
                },
                ["4"] = new JObject
                {
                    ["class_type"] = "CheckpointLoaderSimple",
                    ["inputs"] = new JObject { ["ckpt_name"] = "v1-5-pruned-emaonly.safetensors" }
                },
                ["5"] = new JObject
                {
                    ["class_type"] = "EmptyLatentImage",
                    ["inputs"] = new JObject { ["width"] = width, ["height"] = height, ["batch_size"] = 1 }
                },
                ["6"] = new JObject
                {
                    ["class_type"] = "CLIPTextEncode",
                    ["inputs"] = new JObject { ["text"] = prompt, ["clip"] = new JArray("4", 1) }
                },
                ["7"] = new JObject
                {
                    ["class_type"] = "CLIPTextEncode",
                    ["inputs"] = new JObject { ["text"] = negativePrompt, ["clip"] = new JArray("4", 1) }
                },
                ["8"] = new JObject
                {
                    ["class_type"] = "VAEDecode",
                    ["inputs"] = new JObject { ["samples"] = new JArray("3", 0), ["vae"] = new JArray("4", 2) }
                },
                ["9"] = new JObject
                {
                    ["class_type"] = "SaveImage",
                    ["inputs"] = new JObject { ["filename_prefix"] = "PocketTavern", ["images"] = new JArray("8", 0) }
                }
            };
        }
    }
}
