using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PocketTavern.UWP.Models;

namespace PocketTavern.UWP.Services
{
    /// <summary>Pollinations image generation backend.</summary>
    public class PollinationsImageGenBackend : IImageGenBackend
    {
        private const string BaseUrl = "https://gen.pollinations.ai/image";
        private static readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        private readonly Func<ImageGenConfig> _getConfig;

        public PollinationsImageGenBackend(Func<ImageGenConfig> getConfig)
        {
            _getConfig = getConfig;
        }

        public ImageGenBackendType Type => ImageGenBackendType.Pollinations;

        public ImageGenCapabilities Capabilities => new ImageGenCapabilities
        {
            SupportsResolutionPresets = true,
            SupportsNegativePrompt = true,
            SupportsSeed = true,
            SupportsModels = true,
            RequiresApiKey = true
        };

        public async Task<bool> TestConnectionAsync() =>
            (await TestConnectionDetailedAsync()).Success;

        public async Task<ImageGenTestResult> TestConnectionDetailedAsync()
        {
            try
            {
                var config = _getConfig();
                var url = new StringBuilder(BaseUrl + "/test?width=64&height=64&nologo=true");
                if (!string.IsNullOrWhiteSpace(config.PollinationsApiKey))
                    url.Append("&key=").Append(Uri.EscapeDataString(config.PollinationsApiKey.Trim()));

                using (var req = new HttpRequestMessage(HttpMethod.Head, url.ToString()))
                {
                    req.Headers.TryAddWithoutValidation("User-Agent", "PocketTavern");
                    using (var resp = await _http.SendAsync(req))
                    {
                        return resp.IsSuccessStatusCode || (int)resp.StatusCode == 302
                            ? ImageGenTestResult.Ok()
                            : ImageGenTestResult.Fail($"HTTP {(int)resp.StatusCode}");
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
            "flux", "flux-realism", "flux-anime", "flux-3d", "flux-cablyai", "turbo"
        });

        public async Task GenerateAsync(ForgeGenerationParams parameters, IProgress<GenerationState> progress, CancellationToken ct = default)
        {
            progress?.Report(new GenerationState.Starting());
            try
            {
                var config = _getConfig();
                var inv = CultureInfo.InvariantCulture;
                var url = new StringBuilder(BaseUrl + "/" + Uri.EscapeDataString(parameters.Prompt ?? ""));
                url.Append("?width=").Append(parameters.Width.ToString(inv));
                url.Append("&height=").Append(parameters.Height.ToString(inv));
                url.Append("&nologo=true");

                var model = !string.IsNullOrWhiteSpace(config.PollinationsModel) ? config.PollinationsModel.Trim() : "flux";
                url.Append("&model=").Append(Uri.EscapeDataString(model));

                if (parameters.Seed != -1)
                    url.Append("&seed=").Append(parameters.Seed.ToString(inv));
                if (!string.IsNullOrWhiteSpace(parameters.NegativePrompt))
                    url.Append("&negative=").Append(Uri.EscapeDataString(parameters.NegativePrompt));
                if (!string.IsNullOrWhiteSpace(config.PollinationsApiKey))
                    url.Append("&key=").Append(Uri.EscapeDataString(config.PollinationsApiKey.Trim()));

                progress?.Report(new GenerationState.InProgress { Progress = 0f, Eta = 0f });

                using (var req = new HttpRequestMessage(HttpMethod.Get, url.ToString()))
                {
                    req.Headers.TryAddWithoutValidation("User-Agent", "PocketTavern");
                    using (var resp = await _http.SendAsync(req, ct))
                    {
                        if (!resp.IsSuccessStatusCode)
                            throw new Exception($"HTTP {(int)resp.StatusCode}: {resp.ReasonPhrase}");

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
