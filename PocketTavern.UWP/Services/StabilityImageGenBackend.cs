using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using PocketTavern.UWP.Models;

namespace PocketTavern.UWP.Services
{
    /// <summary>Stability AI image generation backend.</summary>
    public class StabilityImageGenBackend : IImageGenBackend
    {
        private const string EngineId = "stable-diffusion-xl-1024-v1-0";
        private static readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        private readonly Func<ImageGenConfig> _getConfig;

        public StabilityImageGenBackend(Func<ImageGenConfig> getConfig)
        {
            _getConfig = getConfig;
        }

        public ImageGenBackendType Type => ImageGenBackendType.Stability;

        public ImageGenCapabilities Capabilities => new ImageGenCapabilities
        {
            SupportsSteps = true,
            SupportsCfgScale = true,
            SupportsSeed = true,
            SupportsNegativePrompt = true,
            SupportsImg2Img = true,
            SupportsResolutionPresets = true,
            RequiresApiKey = true
        };

        public async Task<bool> TestConnectionAsync() =>
            (await TestConnectionDetailedAsync()).Success;

        public async Task<ImageGenTestResult> TestConnectionDetailedAsync()
        {
            var config = _getConfig();
            if (string.IsNullOrWhiteSpace(config.StabilityApiKey))
                return ImageGenTestResult.Fail("No API key configured");
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, "https://api.stability.ai/v1/user/account"))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.StabilityApiKey.Trim());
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
            "stable-diffusion-xl-1024-v1-0",
            "stable-diffusion-v1-6"
        });

        public async Task GenerateAsync(ForgeGenerationParams parameters, IProgress<GenerationState> progress, CancellationToken ct = default)
        {
            progress?.Report(new GenerationState.Starting());
            try
            {
                var config = _getConfig();
                if (string.IsNullOrWhiteSpace(config.StabilityApiKey))
                {
                    progress?.Report(new GenerationState.Error { Message = "No Stability AI API key configured" });
                    return;
                }

                // Stability requires dimensions to be multiples of 64
                var width = (parameters.Width / 64) * 64;
                var height = (parameters.Height / 64) * 64;

                var prompts = new List<KeyValuePair<string, float>>
                {
                    new KeyValuePair<string, float>(parameters.Prompt ?? "", 1f)
                };
                if (!string.IsNullOrWhiteSpace(parameters.NegativePrompt))
                    prompts.Add(new KeyValuePair<string, float>(parameters.NegativePrompt, -1f));

                var seed = parameters.Seed == -1 ? 0 : parameters.Seed;

                string respBody;
                bool ok;
                int status;
                using (var req = BuildRequest(parameters, prompts, width, height, seed))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.StabilityApiKey.Trim());
                    req.Headers.Accept.ParseAdd("application/json");
                    using (var resp = await _http.SendAsync(req, ct))
                    {
                        ok = resp.IsSuccessStatusCode;
                        status = (int)resp.StatusCode;
                        respBody = await resp.Content.ReadAsStringAsync();
                    }
                }

                if (!ok)
                    throw new Exception(string.IsNullOrEmpty(respBody) ? $"HTTP {status}" : respBody);
                if (string.IsNullOrEmpty(respBody)) throw new Exception("Empty response");

                var json = JObject.Parse(respBody);
                var artifacts = json["artifacts"] as JArray;
                var first = artifacts != null && artifacts.Count > 0 ? artifacts[0] as JObject : null;
                var b64 = first?["base64"]?.ToString();
                if (!string.IsNullOrEmpty(b64))
                    progress?.Report(new GenerationState.Complete { ImageBase64 = b64 });
                else
                    progress?.Report(new GenerationState.Error { Message = json["message"]?.ToString() ?? "No image returned" });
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

        /// <summary>
        /// image-to-image is a different endpoint with a multipart body: it takes the init image
        /// as binary and rejects the JSON text-to-image shape, so the two paths cannot share a
        /// request body. image_strength is the inverse of A1111's denoising_strength: 1.0 keeps
        /// the source, 0.0 discards it.
        /// </summary>
        private static HttpRequestMessage BuildRequest(ForgeGenerationParams parameters,
            List<KeyValuePair<string, float>> prompts, int width, int height, int seed)
        {
            var inv = CultureInfo.InvariantCulture;

            if (parameters.SourceImageBase64 != null)
            {
                var initBytes = Convert.FromBase64String(StripDataUrlPrefix(parameters.SourceImageBase64));
                var imageStrength = Math.Max(0f, Math.Min(1f, 1f - parameters.DenoisingStrength));

                var multipart = new MultipartFormDataContent();
                // Plain boundary: some servers reject the quoted form HttpClient writes by default.
                var boundary = multipart.Headers.ContentType.Parameters.FirstOrDefault(p => p.Name == "boundary");
                if (boundary != null) boundary.Value = boundary.Value.Trim('"');

                var image = new ByteArrayContent(initBytes);
                image.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                image.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data")
                {
                    Name = "\"init_image\"",
                    FileName = "\"init.png\""
                };
                multipart.Add(image);

                AddField(multipart, "init_image_mode", "IMAGE_STRENGTH");
                AddField(multipart, "image_strength", imageStrength.ToString(inv));
                AddField(multipart, "cfg_scale", parameters.CfgScale.ToString(inv));
                AddField(multipart, "steps", parameters.Steps.ToString(inv));
                AddField(multipart, "samples", "1");
                AddField(multipart, "seed", seed.ToString(inv));
                // Prompts are indexed form fields here, not a JSON array.
                for (int i = 0; i < prompts.Count; i++)
                {
                    AddField(multipart, "text_prompts[" + i.ToString(inv) + "][text]", prompts[i].Key);
                    AddField(multipart, "text_prompts[" + i.ToString(inv) + "][weight]", prompts[i].Value.ToString(inv));
                }

                return new HttpRequestMessage(HttpMethod.Post,
                    "https://api.stability.ai/v1/generation/" + EngineId + "/image-to-image")
                {
                    Content = multipart
                };
            }

            var promptArray = new JArray();
            foreach (var p in prompts)
                promptArray.Add(new JObject { ["text"] = p.Key, ["weight"] = p.Value });

            var body = new JObject
            {
                ["text_prompts"] = promptArray,
                ["width"] = Math.Max(512, Math.Min(1024, width)),
                ["height"] = Math.Max(512, Math.Min(1024, height)),
                ["steps"] = parameters.Steps,
                ["cfg_scale"] = parameters.CfgScale,
                ["seed"] = seed,
                ["samples"] = 1
            };

            return new HttpRequestMessage(HttpMethod.Post,
                "https://api.stability.ai/v1/generation/" + EngineId + "/text-to-image")
            {
                Content = new StringContent(body.ToString(Newtonsoft.Json.Formatting.None), Encoding.UTF8, "application/json")
            };
        }

        private static void AddField(MultipartFormDataContent multipart, string name, string value)
        {
            var part = new StringContent(value ?? "", Encoding.UTF8);
            // Quoted name: field names here contain brackets, which are not legal unquoted.
            part.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data")
            {
                Name = "\"" + name + "\""
            };
            multipart.Add(part);
        }

        private static string StripDataUrlPrefix(string b64)
        {
            if (b64.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                var comma = b64.IndexOf(',');
                if (comma >= 0) return b64.Substring(comma + 1);
            }
            return b64;
        }

        public Task InterruptAsync() => Task.CompletedTask;

        public Task SetModelAsync(string model) => Task.CompletedTask;
    }
}
