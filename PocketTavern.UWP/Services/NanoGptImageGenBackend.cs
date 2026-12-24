using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using PocketTavern.UWP.Models;

namespace PocketTavern.UWP.Services
{
    /// <summary>nano-gpt image generation backend.</summary>
    public class NanoGptImageGenBackend : IImageGenBackend
    {
        private const string BaseUrl = "https://nano-gpt.com";
        private static readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        private readonly Func<ImageGenConfig> _getConfig;

        public NanoGptImageGenBackend(Func<ImageGenConfig> getConfig)
        {
            _getConfig = getConfig;
        }

        public ImageGenBackendType Type => ImageGenBackendType.NanoGpt;

        public ImageGenCapabilities Capabilities => new ImageGenCapabilities
        {
            SupportsResolutionPresets = false,
            SupportsImg2Img = true,
            RequiresApiKey = true
        };

        public async Task<bool> TestConnectionAsync() =>
            (await TestConnectionDetailedAsync()).Success;

        public async Task<ImageGenTestResult> TestConnectionDetailedAsync()
        {
            var config = _getConfig();
            if (string.IsNullOrWhiteSpace(config.NanoGptApiKey))
                return ImageGenTestResult.Fail("No API key configured");
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, BaseUrl + "/api/models"))
                {
                    req.Headers.TryAddWithoutValidation("x-api-key", config.NanoGptApiKey.Trim());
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

        public async Task<List<string>> GetModelsAsync()
        {
            var config = _getConfig();
            if (string.IsNullOrWhiteSpace(config.NanoGptApiKey)) return new List<string>();
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, BaseUrl + "/api/models"))
                {
                    req.Headers.TryAddWithoutValidation("x-api-key", config.NanoGptApiKey.Trim());
                    using (var resp = await _http.SendAsync(req))
                    {
                        if (!resp.IsSuccessStatusCode) return new List<string>();
                        var root = JObject.Parse(await resp.Content.ReadAsStringAsync());
                        var imageSection = root["models"]?["image"] as JObject;
                        if (imageSection == null) return new List<string>();
                        var ids = new List<string>(imageSection.Count);
                        foreach (var kv in imageSection) ids.Add(kv.Key);
                        ids.Sort(StringComparer.Ordinal);
                        return ids;
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[ImageGen] nano-gpt: failed to fetch models: " + ex.Message);
                return new List<string>();
            }
        }

        public async Task GenerateAsync(ForgeGenerationParams parameters, IProgress<GenerationState> progress, CancellationToken ct = default)
        {
            DebugLogger.LogSection("NanoGpt Generate");
            progress?.Report(new GenerationState.Starting());
            try
            {
                var config = _getConfig();
                if (string.IsNullOrWhiteSpace(config.NanoGptApiKey))
                {
                    progress?.Report(new GenerationState.Error { Message = "No nano-gpt API key configured" });
                    return;
                }

                var apiKey = config.NanoGptApiKey.Trim();
                var model = !string.IsNullOrWhiteSpace(config.NanoGptModel) ? config.NanoGptModel.Trim() : "chroma";
                var prompt = parameters.Prompt ?? "";

                DebugLogger.LogKeyValue("model", model);
                DebugLogger.LogKeyValue("prompt", Take(prompt, 80));

                var payload = new JObject
                {
                    ["prompt"] = prompt,
                    ["model"] = model
                };

                // img2img: nano-gpt takes reference images as input_references[].image_url.url.
                // The documented example uses a public https URL; we only ever have local bytes,
                // so we send a data: URL. If a model rejects that, the call fails loudly with the
                // API's own error rather than silently producing an unrelated txt2img result.
                // The field is left out entirely for txt2img.
                if (parameters.SourceImageBase64 != null)
                {
                    var src = parameters.SourceImageBase64;
                    var dataUrl = src.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                        ? src
                        : "data:image/png;base64," + src;
                    payload["input_references"] = new JArray(new JObject
                    {
                        ["type"] = "image_url",
                        ["image_url"] = new JObject { ["url"] = dataUrl }
                    });
                    DebugLogger.LogKeyValue("img2img", "1 reference image (data URL)");
                }

                var reqBody = payload.ToString(Newtonsoft.Json.Formatting.None);
                // Truncated: a data URL reference would otherwise dump ~1MB of base64 into the log.
                DebugLogger.LogKeyValue("requestBody", Take(reqBody, 500));

                progress?.Report(new GenerationState.InProgress { Progress = 0f, Eta = 0f });

                string body;
                int status;
                bool ok;
                using (var req = new HttpRequestMessage(HttpMethod.Post, BaseUrl + "/v1/images/generations"))
                {
                    req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + apiKey);
                    req.Content = new StringContent(reqBody, Encoding.UTF8, "application/json");
                    using (var resp = await _http.SendAsync(req, ct))
                    {
                        status = (int)resp.StatusCode;
                        ok = resp.IsSuccessStatusCode;
                        body = await resp.Content.ReadAsStringAsync();
                    }
                }

                DebugLogger.LogKeyValue("responseCode", status);
                DebugLogger.LogKeyValue("responseBody", Take(body, 300));
                if (string.IsNullOrEmpty(body)) throw new Exception("Empty response");
                if (!ok) throw new Exception($"HTTP {status}: {body}");

                var root = JObject.Parse(body);

                var error = root["error"];
                if (error != null && error.Type != JTokenType.Null)
                {
                    var msg = error.Type == JTokenType.Object
                        ? (error["message"]?.ToString() ?? error.ToString(Newtonsoft.Json.Formatting.None))
                        : error.ToString();
                    if (!string.IsNullOrEmpty(msg))
                    {
                        progress?.Report(new GenerationState.Error { Message = msg });
                        return;
                    }
                }

                var data = root["data"] as JArray;
                var first = data != null && data.Count > 0 ? data[0] as JObject : null;
                var b64 = first?["b64_json"]?.ToString();

                if (!string.IsNullOrEmpty(b64))
                {
                    progress?.Report(new GenerationState.Complete { ImageBase64 = b64 });
                    return;
                }

                // Some models answer with a URL instead of inline base64: download it.
                var imageUrl = first?["url"]?.ToString();
                if (!string.IsNullOrEmpty(imageUrl))
                {
                    using (var imgResp = await _http.GetAsync(imageUrl, ct))
                    {
                        if (!imgResp.IsSuccessStatusCode)
                            throw new Exception($"Failed to download image: HTTP {(int)imgResp.StatusCode}");
                        var imageBytes = await imgResp.Content.ReadAsByteArrayAsync();
                        progress?.Report(new GenerationState.Complete { ImageBase64 = Convert.ToBase64String(imageBytes) });
                    }
                    return;
                }

                progress?.Report(new GenerationState.Error { Message = "No image returned" });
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

        private static string Take(string s, int max) =>
            string.IsNullOrEmpty(s) || s.Length <= max ? (s ?? "") : s.Substring(0, max);
    }
}
