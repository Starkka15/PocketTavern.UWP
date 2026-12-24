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
    /// <summary>DALL-E (OpenAI) image generation backend.</summary>
    public class DalleImageGenBackend : IImageGenBackend
    {
        private static readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        private readonly Func<ImageGenConfig> _getConfig;

        public DalleImageGenBackend(Func<ImageGenConfig> getConfig)
        {
            _getConfig = getConfig;
        }

        public ImageGenBackendType Type => ImageGenBackendType.Dalle;

        public ImageGenCapabilities Capabilities => new ImageGenCapabilities
        {
            SupportsResolutionPresets = true,
            RequiresApiKey = true
        };

        public async Task<bool> TestConnectionAsync() =>
            (await TestConnectionDetailedAsync()).Success;

        public async Task<ImageGenTestResult> TestConnectionDetailedAsync()
        {
            var config = _getConfig();
            if (string.IsNullOrWhiteSpace(config.DalleApiKey))
                return ImageGenTestResult.Fail("No API key configured");
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, "https://api.openai.com/v1/models"))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.DalleApiKey.Trim());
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
        public Task<List<string>> GetModelsAsync() => Task.FromResult(new List<string> { "dall-e-3", "dall-e-2" });

        public async Task GenerateAsync(ForgeGenerationParams parameters, IProgress<GenerationState> progress, CancellationToken ct = default)
        {
            progress?.Report(new GenerationState.Starting());
            try
            {
                var config = _getConfig();
                if (string.IsNullOrWhiteSpace(config.DalleApiKey))
                {
                    progress?.Report(new GenerationState.Error { Message = "No OpenAI API key configured" });
                    return;
                }

                // DALL-E supports specific sizes
                var model = string.IsNullOrWhiteSpace(config.DalleModel) ? "dall-e-3" : config.DalleModel;
                var size = PickDalleSize(model, parameters.Width, parameters.Height);
                var body = new JObject
                {
                    ["model"] = model,
                    ["prompt"] = parameters.Prompt ?? "",
                    ["n"] = 1,
                    ["size"] = size,
                    ["response_format"] = "b64_json"
                };

                string respBody;
                int status;
                using (var req = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/images/generations"))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.DalleApiKey.Trim());
                    req.Content = new StringContent(body.ToString(Newtonsoft.Json.Formatting.None), Encoding.UTF8, "application/json");
                    using (var resp = await _http.SendAsync(req, ct))
                    {
                        status = (int)resp.StatusCode;
                        respBody = await resp.Content.ReadAsStringAsync();
                    }
                }
                if (string.IsNullOrEmpty(respBody)) throw new Exception("Empty response");

                // The API reports failures as {"error":{"message":...}} with a non-2xx status;
                // show its own message, as Android does.
                JObject json;
                try { json = JObject.Parse(respBody); }
                catch (Exception)
                {
                    throw new Exception($"HTTP {status}: {(respBody.Length > 300 ? respBody.Substring(0, 300) : respBody)}");
                }

                var error = json["error"];
                if (error != null && error.Type != JTokenType.Null)
                {
                    var msg = error.Type == JTokenType.Object ? error["message"]?.ToString() : error.ToString();
                    progress?.Report(new GenerationState.Error { Message = string.IsNullOrEmpty(msg) ? "DALL-E error" : msg });
                    return;
                }

                var data = json["data"] as JArray;
                var first = data != null && data.Count > 0 ? data[0] as JObject : null;
                var b64 = first?["b64_json"]?.ToString();
                if (!string.IsNullOrEmpty(b64))
                    progress?.Report(new GenerationState.Complete { ImageBase64 = b64 });
                else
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

        private static string PickDalleSize(string model, int width, int height)
        {
            if (model == "dall-e-3")
            {
                if (width > height) return "1792x1024";
                if (height > width) return "1024x1792";
                return "1024x1024";
            }
            if (width <= 256 && height <= 256) return "256x256";
            if (width <= 512 && height <= 512) return "512x512";
            return "1024x1024";
        }
    }
}
