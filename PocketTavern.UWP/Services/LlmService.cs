using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PocketTavern.UWP.Models;

namespace PocketTavern.UWP.Services
{
    /// <summary>
    /// Dispatches LLM generation to the appropriate backend (mirrors Android LlmRepository):
    /// OpenAI-compatible chat completions (every named cloud provider, Claude, Vertex AI),
    /// KoboldCpp, llama.cpp server, Ollama and OpenAI-compatible text completions.
    /// Streams via IProgress&lt;StreamEvent&gt;: Token, ThinkingToken, then Complete or Error.
    /// A cancelled request reports nothing further.
    /// </summary>
    public class LlmService
    {
        /// <summary>Token budget for hidden (extension) generation. Sized for reasoning models, not chat replies.</summary>
        public const int HiddenGenerateMaxTokens = 4096;

        // No overall timeout: a streamed reply from a slow local model can legitimately run for
        // many minutes. Connect/first-byte is bounded per request instead (see SendAsync).
        private static readonly HttpClient _http = new HttpClient
        {
            Timeout = Timeout.InfiniteTimeSpan
        };

        /// <summary>How long to wait for response headers (Android: 5 min read timeout for slow local LLMs).</summary>
        private static readonly TimeSpan HeaderTimeout = TimeSpan.FromSeconds(300);

        /// <summary>Gemini publisher models available through Vertex, newest first.</summary>
        private static readonly string[] VertexModels =
        {
            "google/gemini-2.5-pro",
            "google/gemini-2.5-flash",
            "google/gemini-2.5-flash-lite",
            "google/gemini-2.0-flash",
            "google/gemini-2.0-flash-lite"
        };

        /// <summary>
        /// Bearer credential for a request. Every provider but Vertex uses a static API key;
        /// Vertex needs a short-lived OAuth token minted from its service account key, which
        /// is cached and reused until close to expiry.
        /// </summary>
        private static async Task<string> BearerForAsync(ApiConfiguration config, CancellationToken ct)
        {
            if (!config.IsVertexAi) return (config.ApiKey ?? "").Trim();
            var account = ServiceAccount.Parse(config.VertexServiceAccountJson);
            if (account == null)
                throw new InvalidOperationException(
                    "Vertex AI needs a service account key. Add one under API Configuration.");
            return await VertexAuthProvider.Instance.AccessTokenAsync(account, ct).ConfigureAwait(false);
        }

        /// <summary>
        /// Some OpenAI-compatible gateways reject sampler floats with a long decimal tail.
        /// Round to 3 decimals: enough to kill the tail, not so coarse that small but meaningful
        /// values are destroyed — 2 decimals would round min_p 0.002 down to 0.0 (disabled).
        /// </summary>
        private static double RoundSampler(float value) => Math.Round((double)value * 1000.0) / 1000.0;

        /// <summary>Float preset value as a clean JSON number (no single-to-double widening tail).</summary>
        private static double Num(float value) => Math.Round((double)value, 6);

        // ── Unified dispatch (Android LlmRepository.generate) ────────────────────

        /// <summary>
        /// Stream text generation, dispatching to the correct backend for <paramref name="config"/>.
        /// Pass <paramref name="messages"/> ({role, content} objects) for chat completion APIs;
        /// text completion backends use <paramref name="prompt"/>. When a chat completion backend
        /// gets no messages, the prompt is sent as a single user message.
        /// </summary>
        /// <param name="showThoughts">Report reasoning as ThinkingToken events. Null = config.ShowThoughts.</param>
        /// <param name="maxTokensOverride">
        /// One-off max_tokens for utility calls (chat completions only). Reasoning models spend
        /// their budget on thinking tokens before emitting any content, so a small budget can be
        /// consumed entirely and return an empty completion.
        /// </param>
        public async Task GenerateAsync(
            string prompt,
            ApiConfiguration config,
            TextGenPreset preset,
            IProgress<StreamEvent> progress,
            CancellationToken ct = default,
            IList<string> stopSequences = null,
            IList<JObject> messages = null,
            OaiPreset oaiPreset = null,
            bool? showThoughts = null,
            int? maxTokensOverride = null)
        {
            prompt = prompt ?? "";
            var stops = CleanStops(stopSequences);
            try
            {
                var endpoint = config.EffectiveBaseUrl;
                DebugLogger.Log($"LlmService: generating with {config.DisplayName} ({endpoint})");
                DebugLogger.LogApiRequest(endpoint, prompt.Length > 200 ? prompt.Substring(0, 200) : prompt);

                var apiKey = await BearerForAsync(config, ct).ConfigureAwait(false);
                var type = (config.TextGenType ?? "").ToLowerInvariant();

                if (config.UsesChatCompletions)
                    await StreamChatCompletionsAsync(prompt, messages, config, oaiPreset, stops, apiKey,
                        showThoughts ?? config.ShowThoughts, maxTokensOverride, progress, ct).ConfigureAwait(false);
                else if (type == "koboldcpp" || string.Equals(config.MainApi, "kobold", StringComparison.OrdinalIgnoreCase))
                    await StreamKoboldAsync(prompt, config, preset, stops, progress, ct).ConfigureAwait(false);
                else if (type == "ollama")
                    await StreamOllamaAsync(prompt, config, preset, stops, progress, ct).ConfigureAwait(false);
                else if (type == "llamacpp")
                    await StreamLlamaCppAsync(prompt, config, preset, stops, progress, ct).ConfigureAwait(false);
                else
                    // Fallback: OpenAI-compatible text completion (ooba, vLLM, Aphrodite, TabbyAPI, ...)
                    await StreamOaiTextAsync(prompt, config, preset, stops, apiKey, progress, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested) return; // cancelled by the user — not an error
                DebugLogger.LogError("LlmService", "Generation failed", ex);
                var msg = ex is TimeoutException ? ex.Message : "Generation failed: " + ex.Message;
                try { progress?.Report(new StreamEvent.Error { Message = msg }); } catch { }
            }
        }

        // ── Chat Completion (OpenAI-compatible) ──────────────────────────────────

        /// <summary>
        /// Called with a pre-built ordered message list (mirrors Android PromptBuilder output).
        /// Sampler parameters come exclusively from <paramref name="preset"/>; a null preset
        /// omits them all and falls back to max_tokens 1024.
        /// </summary>
        public Task GenerateChatCompletionAsync(
            ApiConfiguration config,
            OaiPreset preset,
            List<JObject> prebuiltMessages,
            IProgress<StreamEvent> progress,
            CancellationToken ct = default,
            IList<string> stopSequences = null,
            bool? showThoughts = null,
            int? maxTokensOverride = null)
        {
            return GenerateAsync("", config, null, progress, ct, stopSequences,
                prebuiltMessages, preset, showThoughts, maxTokensOverride);
        }

        /// <summary>
        /// Same, for the message list PromptBuilder.BuildChatCompletionMessages returns.
        /// </summary>
        public Task GenerateChatCompletionAsync(
            ApiConfiguration config,
            OaiPreset preset,
            IEnumerable<PromptMessage> promptMessages,
            IProgress<StreamEvent> progress,
            CancellationToken ct = default,
            IList<string> stopSequences = null,
            bool? showThoughts = null,
            int? maxTokensOverride = null)
        {
            return GenerateAsync("", config, null, progress, ct, stopSequences,
                ToJsonMessages(promptMessages), preset, showThoughts, maxTokensOverride);
        }

        /// <summary>Converts PromptBuilder messages to the {role, content} objects sent to the API.</summary>
        public static List<JObject> ToJsonMessages(IEnumerable<PromptMessage> promptMessages)
        {
            var list = new List<JObject>();
            if (promptMessages == null) return list;
            foreach (var m in promptMessages)
            {
                if (m == null) continue;
                list.Add(new JObject { ["role"] = m.Role ?? "user", ["content"] = m.Content ?? "" });
            }
            return list;
        }

        /// <summary>Legacy overload — builds messages from a flat history + system prompt string.</summary>
        public Task GenerateChatCompletionAsync(
            ApiConfiguration config,
            OaiPreset preset,
            List<ChatMessage> history,
            string systemPrompt,
            IProgress<StreamEvent> progress,
            CancellationToken ct = default)
        {
            var messages = BuildChatMessages(history, systemPrompt);
            return GenerateAsync("", config, null, progress, ct, null, messages, preset);
        }

        // ── Text Generation (KoboldCpp / llama.cpp / Ollama / OpenAI text) ───────

        public Task GenerateTextGenAsync(
            ApiConfiguration config,
            TextGenPreset preset,
            string prompt,
            IProgress<StreamEvent> progress,
            CancellationToken ct = default,
            IList<string> stopSequences = null)
        {
            return GenerateAsync(prompt, config, preset, progress, ct, stopSequences);
        }

        /// <summary>
        /// Hidden (extension) generation: runs to completion and returns the text ("" on error or
        /// cancel). Works on every backend — chat completion backends get the prompt as a single
        /// user message, with a <see cref="HiddenGenerateMaxTokens"/> budget by default so a
        /// reasoning model cannot spend the whole allowance thinking and return nothing.
        /// </summary>
        public async Task<string> GenerateTextGenSingleAsync(
            ApiConfiguration config,
            TextGenPreset preset,
            string prompt,
            CancellationToken ct = default,
            int? maxTokensOverride = HiddenGenerateMaxTokens)
        {
            var result = await GenerateHiddenAsync(config, preset, prompt, ct, maxTokensOverride).ConfigureAwait(false);
            return result.Text;
        }

        /// <summary>
        /// Same as <see cref="GenerateTextGenSingleAsync"/>, but also says whether the model produced
        /// reasoning tokens and why an empty result came back (see <see cref="HiddenGenerateResult"/>).
        /// </summary>
        public async Task<HiddenGenerateResult> GenerateHiddenAsync(
            ApiConfiguration config,
            TextGenPreset preset,
            string prompt,
            CancellationToken ct = default,
            int? maxTokensOverride = HiddenGenerateMaxTokens)
        {
            var result = new HiddenGenerateResult();
            var sink = new CallbackProgress(evt =>
            {
                if (evt is StreamEvent.ThinkingToken) result.SawThinking = true;
                else if (evt is StreamEvent.Complete c) result.Text = c.FullText ?? "";
                else if (evt is StreamEvent.Error e) result.Error = e.Message;
            });

            // showThoughts is forced on so reasoning deltas are visible to the sink; they are
            // never returned to the caller.
            await GenerateAsync(prompt, config, preset, sink, ct, null, null, null,
                showThoughts: true, maxTokensOverride: maxTokensOverride).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(result.Text) && result.SawThinking)
            {
                DebugLogger.Log(
                    "[HiddenGenerate] model produced only reasoning tokens and no content -- " +
                    $"the {maxTokensOverride ?? 1024}-token budget was exhausted before the answer");
            }
            return result;
        }

        /// <summary>
        /// Single-call completion for background tasks (translation, summarization). Chat completion
        /// backends get system + user messages; text backends get one flat prompt on their own
        /// endpoint. Throws when the backend reports an error.
        /// </summary>
        public async Task<string> GenerateSimpleAsync(
            ApiConfiguration config,
            string systemPrompt,
            string userMessage,
            CancellationToken ct = default)
        {
            string text = "";
            string error = null;
            var sink = new CallbackProgress(evt =>
            {
                if (evt is StreamEvent.Complete c) text = c.FullText ?? "";
                else if (evt is StreamEvent.Error e) error = e.Message;
            });

            List<JObject> messages = null;
            if (config.UsesChatCompletions)
            {
                messages = new List<JObject>
                {
                    new JObject { ["role"] = "system", ["content"] = systemPrompt ?? "" },
                    new JObject { ["role"] = "user",   ["content"] = userMessage  ?? "" }
                };
            }
            var flatPrompt = (systemPrompt ?? "") + "\n\n" + (userMessage ?? "");

            await GenerateAsync(flatPrompt, config, null, sink, ct, null, messages, null,
                showThoughts: false).ConfigureAwait(false);

            if (error != null) throw new Exception(error);
            return text;
        }

        // ── Abort / unload (KoboldCpp) ───────────────────────────────────────────

        /// <summary>
        /// Abort any in-flight generation on the server (KoboldCpp only supports this natively).
        /// For other backends, cancelling the CancellationToken is all that is needed.
        /// </summary>
        public async Task AbortGenerationAsync(ApiConfiguration config)
        {
            if (!string.Equals(config?.TextGenType, "koboldcpp", StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                var url = (config.ApiServer ?? "").TrimEnd('/') + "/api/extra/abort";
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
                using (var req = new HttpRequestMessage(HttpMethod.Post, url)
                    { Content = new StringContent("{}", Encoding.UTF8, "application/json") })
                using (await _http.SendAsync(req, cts.Token).ConfigureAwait(false)) { }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("LlmService", "abort failed", ex);
            }
        }

        /// <summary>
        /// Unload the model from VRAM (KoboldCpp only). Frees GPU memory so other apps (e.g. Forge)
        /// can use it. The model auto-reloads with the same settings on the next generation request.
        /// </summary>
        public async Task UnloadModelAsync(ApiConfiguration config)
        {
            if (!string.Equals(config?.TextGenType, "koboldcpp", StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                var url = (config.ApiServer ?? "").TrimEnd('/') + "/api/extra/unload";
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                using (var req = new HttpRequestMessage(HttpMethod.Post, url)
                    { Content = new StringContent("{}", Encoding.UTF8, "application/json") })
                using (var resp = await _http.SendAsync(req, cts.Token).ConfigureAwait(false))
                {
                    DebugLogger.Log(resp.IsSuccessStatusCode
                        ? "LlmService: KoboldCpp model unloaded from VRAM"
                        : $"LlmService: KoboldCpp unload returned {(int)resp.StatusCode}");
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("LlmService", "unload failed", ex);
            }
        }

        // ── Model listing ────────────────────────────────────────────────────────

        public async Task<List<AvailableModel>> GetAvailableModelsAsync(ApiConfiguration config)
        {
            try
            {
                var type = config.TextGenType?.ToLowerInvariant() ?? "";
                if (config.UsesChatCompletions || IsOaiCompatibleTextGen(type))
                    return await FetchOaiModelsAsync(config).ConfigureAwait(false);
                if (type == "ollama")
                    return await FetchOllamaModelsAsync(config).ConfigureAwait(false);
                if (type == "koboldcpp")
                    return await FetchKoboldModelAsync(config).ConfigureAwait(false);
                return new List<AvailableModel>();
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("LlmService", "getAvailableModels failed", ex);
                return new List<AvailableModel>();
            }
        }

        private static bool IsOaiCompatibleTextGen(string type) =>
            type == "ooba" || type == "vllm" || type == "aphrodite" || type == "tabby" ||
            type == "togetherai" || type == "infermaticai" || type == "openrouter" ||
            type == "featherless" || type == "mancer" || type == "dreamgen" ||
            type == "huggingface" || type == "generic";

        private async Task<List<AvailableModel>> FetchOaiModelsAsync(ApiConfiguration config)
        {
            // Vertex's OpenAI-compatible endpoint serves chat completions only — there is no
            // model listing to call. Publisher model IDs are well known, so offer them
            // directly rather than leaving the picker empty.
            if (config.UsesChatCompletions && config.IsVertexAi)
                return VertexModels.Select(m => new AvailableModel { Id = m, Name = m }).ToList();

            // Strip trailing /v1 — we always append it ourselves, so users entering
            // "http://ip:4141/v1" as the custom URL don't get ".../v1/v1/models".
            var baseUrl = ApiConfiguration.StripV1Suffix(config.EffectiveBaseUrl);
            var url = baseUrl + "/v1/models";
            DebugLogger.Log("fetchOaiModels: GET " + url);

            using (var req = new HttpRequestMessage(HttpMethod.Get, url))
            {
                req.Headers.TryAddWithoutValidation("Accept", "application/json");
                AddAuthHeaders(req, config, (config.ApiKey ?? "").Trim());

                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60)))
                using (var resp = await _http.SendAsync(req, cts.Token).ConfigureAwait(false))
                {
                    var text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    DebugLogger.Log($"fetchOaiModels: HTTP {(int)resp.StatusCode}, body={Truncate(text, 300)}");
                    if (!resp.IsSuccessStatusCode) return new List<AvailableModel>();

                    var json = JToken.Parse(text);
                    // Standard shape is {"data":[...]}; a few gateways return a bare array.
                    var data = json is JArray bare ? bare : json["data"] as JArray;
                    if (data == null) return new List<AvailableModel>();

                    return data
                        .Select(n => new AvailableModel
                        {
                            Id = Str(n["id"]) ?? "",
                            Name = Str(n["id"]) ?? "",
                            ContextLength = IntOrNull(n["context_length"])
                        })
                        .Where(m => !string.IsNullOrEmpty(m.Id))
                        .OrderBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
                        .ToList();
                }
            }
        }

        private async Task<List<AvailableModel>> FetchOllamaModelsAsync(ApiConfiguration config)
        {
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60)))
            using (var resp = await _http.GetAsync((config.ApiServer ?? "").TrimEnd('/') + "/api/tags", cts.Token).ConfigureAwait(false))
            {
                if (!resp.IsSuccessStatusCode) return new List<AvailableModel>();

                var json = JObject.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
                var models = json["models"] as JArray;
                if (models == null) return new List<AvailableModel>();

                return models
                    .Select(n => new AvailableModel { Id = Str(n["name"]) ?? "", Name = Str(n["name"]) ?? "" })
                    .Where(m => !string.IsNullOrEmpty(m.Id))
                    .OrderBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
        }

        private async Task<List<AvailableModel>> FetchKoboldModelAsync(ApiConfiguration config)
        {
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60)))
            using (var resp = await _http.GetAsync((config.ApiServer ?? "").TrimEnd('/') + "/api/v1/model", cts.Token).ConfigureAwait(false))
            {
                if (!resp.IsSuccessStatusCode) return new List<AvailableModel>();

                var json = JObject.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
                var result = Str(json["result"]);
                if (string.IsNullOrWhiteSpace(result)) return new List<AvailableModel>();
                return new List<AvailableModel> { new AvailableModel { Id = result, Name = result } };
            }
        }

        // ── Connection test ──────────────────────────────────────────────────────

        public async Task<ConnectionTestResult> TestConnectionAsync(ApiConfiguration config)
        {
            try
            {
                var type = (config.TextGenType ?? "").ToLowerInvariant();
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60)))
                {
                    if (!config.UsesChatCompletions && type == "koboldcpp")
                        return await ProbeAsync((config.ApiServer ?? "").TrimEnd('/') + "/api/v1/model",
                            config, null, false, cts.Token).ConfigureAwait(false);

                    if (!config.UsesChatCompletions && type == "ollama")
                        return await ProbeAsync((config.ApiServer ?? "").TrimEnd('/') + "/api/tags",
                            config, null, false, cts.Token).ConfigureAwait(false);

                    // Vertex has no /v1/models on its OpenAI-compatible endpoint, and the
                    // thing most likely to be wrong is the credentials. Minting a token
                    // exercises exactly that, and fails with a message worth showing.
                    if (config.UsesChatCompletions && config.IsVertexAi)
                    {
                        var vertexToken = await BearerForAsync(config, cts.Token).ConfigureAwait(false);
                        if (string.IsNullOrWhiteSpace(vertexToken))
                            return new ConnectionTestResult { Connected = false, Model = "", Error = "Vertex AI returned no access token" };
                        if (string.IsNullOrWhiteSpace(config.VertexProjectId))
                            return new ConnectionTestResult { Connected = false, Model = "", Error = "Vertex AI needs a project ID." };
                        return new ConnectionTestResult { Connected = true, Model = config.CurrentModel ?? "", Error = null };
                    }

                    var baseUrl = ApiConfiguration.StripV1Suffix(config.EffectiveBaseUrl);
                    if (string.IsNullOrWhiteSpace(baseUrl))
                        return new ConnectionTestResult { Connected = false, Model = "", Error = "No server URL is set." };
                    var token = await BearerForAsync(config, cts.Token).ConfigureAwait(false);
                    // 404 means the server is alive, it just has no /models
                    return await ProbeAsync(baseUrl + "/v1/models", config, token, true, cts.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                return new ConnectionTestResult { Connected = false, Model = "", Error = "The server did not answer in time." };
            }
            catch (Exception ex)
            {
                return new ConnectionTestResult { Connected = false, Model = "", Error = ex.Message };
            }
        }

        private async Task<ConnectionTestResult> ProbeAsync(
            string url, ApiConfiguration config, string token, bool acceptNotFound, CancellationToken ct)
        {
            using (var req = new HttpRequestMessage(HttpMethod.Get, url))
            {
                AddAuthHeaders(req, config, token);
                using (var resp = await _http.SendAsync(req, ct).ConfigureAwait(false))
                {
                    int code = (int)resp.StatusCode;
                    if (!resp.IsSuccessStatusCode && !(acceptNotFound && code == 404))
                    {
                        string errText = "";
                        try { errText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false); } catch { }
                        var detail = ExtractErrorMessage(errText);
                        return new ConnectionTestResult
                        {
                            Connected = false,
                            Model = "",
                            Error = $"HTTP {code} {resp.ReasonPhrase}" + (string.IsNullOrWhiteSpace(detail) ? "" : ": " + detail)
                        };
                    }

                    string model = "";
                    if (resp.IsSuccessStatusCode)
                    {
                        try
                        {
                            var obj = JToken.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
                            if (obj is JObject o)
                            {
                                // KoboldCpp: {"result": "..."}; Ollama: {"models":[{"name"}]}; OAI: {"data":[{"id"}]}
                                model = Str(o["result"]) ?? Str(o["model"]) ?? "";
                                if (string.IsNullOrEmpty(model) && !string.IsNullOrWhiteSpace(config.CurrentModel))
                                    model = config.CurrentModel;
                                if (string.IsNullOrEmpty(model))
                                    model = Str((o["data"] as JArray)?.FirstOrDefault()?["id"])
                                         ?? Str((o["models"] as JArray)?.FirstOrDefault()?["name"])
                                         ?? "";
                            }
                        }
                        catch { }
                    }
                    return new ConnectionTestResult { Connected = true, Model = model ?? "", Error = null };
                }
            }
        }

        // ── KoboldCpp ────────────────────────────────────────────────────────────

        private async Task StreamKoboldAsync(
            string prompt, ApiConfiguration config, TextGenPreset preset, List<string> stops,
            IProgress<StreamEvent> progress, CancellationToken ct)
        {
            var baseUrl = (config.ApiServer ?? "").TrimEnd('/');
            var body = new JObject
            {
                ["prompt"] = prompt,
                ["max_length"] = preset?.MaxNewTokens ?? 200,
                ["max_context_length"] = preset?.TruncationLength ?? 4096,
                ["min_length"] = preset?.MinTokens ?? 0,
                ["temperature"] = Num(preset?.Temperature ?? 0.7f),
                ["top_p"] = Num(preset?.TopP ?? 0.92f),
                ["top_k"] = preset?.TopK ?? 0,
                ["top_a"] = Num(preset?.TopA ?? 0f),
                ["min_p"] = Num(preset?.MinP ?? 0f),
                ["typical"] = Num(preset?.TypicalP ?? 1.0f),
                ["tfs"] = Num(preset?.Tfs ?? 1.0f),
                ["rep_pen"] = Num(preset?.RepPen ?? 1.0f),
                ["rep_pen_range"] = preset?.RepPenRange ?? 0,
                ["rep_pen_slope"] = Num(preset?.RepPenSlope ?? 1.0f),
                ["dry_multiplier"] = Num(preset?.DryMultiplier ?? 0f),
                ["dry_base"] = Num(preset?.DryBase ?? 1.75f),
                ["dry_allowed_length"] = preset?.DryAllowedLength ?? 2,
                ["dry_penalty_last_n"] = preset?.DryPenaltyLastN ?? 0,
                ["xtc_threshold"] = Num(preset?.XtcThreshold ?? 0.1f),
                ["xtc_probability"] = Num(preset?.XtcProbability ?? 0f),
                ["smoothing_factor"] = Num(preset?.SmoothingFactor ?? 0f),
                ["mirostat"] = preset?.MirostatMode ?? 0,
                ["mirostat_tau"] = Num(preset?.MirostatTau ?? 5f),
                ["mirostat_eta"] = Num(preset?.MirostatEta ?? 0.1f),
                ["stop_sequence"] = new JArray(stops.Cast<object>().ToArray()),
                ["trim_stop"] = true,
                ["ban_eos_token"] = preset?.BanEosToken ?? false,
                ["add_bos_token"] = preset?.AddBosToken ?? true,
                ["stream"] = true
            };

            var accumulated = new StringBuilder();
            using (var resp = await PostJsonAsync(baseUrl + "/api/extra/generate/stream", body, config, null, ct).ConfigureAwait(false))
            {
                if (!resp.IsSuccessStatusCode)
                {
                    await ReportHttpErrorAsync("KoboldCpp error", resp, progress).ConfigureAwait(false);
                    return;
                }
                await ReadLinesAsync(resp, ct, line =>
                {
                    var data = SseData(line);
                    if (data == null) return true;
                    if (data == "[DONE]") return false;
                    try
                    {
                        var obj = JObject.Parse(data);
                        var token = Str(obj["token"]);
                        if (token == null) return true;
                        accumulated.Append(token);
                        progress?.Report(new StreamEvent.Token { TokenText = token, Accumulated = accumulated.ToString() });
                    }
                    catch (JsonException) { /* skip malformed */ }
                    return true;
                }).ConfigureAwait(false);
            }
            if (ct.IsCancellationRequested) return;
            progress?.Report(new StreamEvent.Complete { FullText = accumulated.ToString() });
        }

        // ── Ollama ───────────────────────────────────────────────────────────────

        private async Task StreamOllamaAsync(
            string prompt, ApiConfiguration config, TextGenPreset preset, List<string> stops,
            IProgress<StreamEvent> progress, CancellationToken ct)
        {
            var baseUrl = (config.ApiServer ?? "").TrimEnd('/');
            var model = string.IsNullOrWhiteSpace(config.CurrentModel) ? "llama3" : config.CurrentModel;

            var options = new JObject
            {
                ["temperature"] = Num(preset?.Temperature ?? 0.7f),
                ["top_p"] = Num(preset?.TopP ?? 0.9f),
                ["top_k"] = preset?.TopK ?? 40,
                ["repeat_penalty"] = Num(preset?.RepPen ?? 1.1f),
                ["num_predict"] = preset?.MaxNewTokens ?? 200
            };
            if (stops.Count > 0)
                options["stop"] = new JArray(stops.Cast<object>().ToArray());

            var body = new JObject
            {
                ["model"] = model,
                ["prompt"] = prompt,
                ["stream"] = true,
                ["options"] = options
            };

            var accumulated = new StringBuilder();
            string streamError = null;
            using (var resp = await PostJsonAsync(baseUrl + "/api/generate", body, config, null, ct).ConfigureAwait(false))
            {
                if (!resp.IsSuccessStatusCode)
                {
                    await ReportHttpErrorAsync("Ollama error", resp, progress).ConfigureAwait(false);
                    return;
                }
                // Ollama streams raw JSON lines, not SSE
                await ReadLinesAsync(resp, ct, line =>
                {
                    if (string.IsNullOrWhiteSpace(line)) return true;
                    try
                    {
                        var chunk = JObject.Parse(line);
                        var err = Str(chunk["error"]);
                        if (err != null)
                        {
                            streamError = err;
                            return false;
                        }
                        var token = Str(chunk["response"]) ?? "";
                        if (token.Length > 0)
                        {
                            accumulated.Append(token);
                            progress?.Report(new StreamEvent.Token { TokenText = token, Accumulated = accumulated.ToString() });
                        }
                        if (BoolOr(chunk["done"], false)) return false;
                    }
                    catch (JsonException) { /* skip */ }
                    return true;
                }).ConfigureAwait(false);
            }
            if (ct.IsCancellationRequested) return;
            if (streamError != null)
            {
                progress?.Report(new StreamEvent.Error { Message = "Ollama: " + streamError });
                return;
            }
            progress?.Report(new StreamEvent.Complete { FullText = accumulated.ToString() });
        }

        // ── llama.cpp server ─────────────────────────────────────────────────────

        private async Task StreamLlamaCppAsync(
            string prompt, ApiConfiguration config, TextGenPreset preset, List<string> stops,
            IProgress<StreamEvent> progress, CancellationToken ct)
        {
            var baseUrl = (config.ApiServer ?? "").TrimEnd('/');
            var body = new JObject
            {
                ["prompt"] = prompt,
                ["n_predict"] = preset?.MaxNewTokens ?? 200,
                ["temperature"] = Num(preset?.Temperature ?? 0.8f),
                ["top_p"] = Num(preset?.TopP ?? 0.95f),
                ["top_k"] = preset?.TopK ?? 40,
                ["min_p"] = Num(preset?.MinP ?? 0.05f),
                ["repeat_penalty"] = Num(preset?.RepPen ?? 1.1f),
                ["repeat_last_n"] = preset?.RepPenRange ?? 64,
                ["frequency_penalty"] = Num(preset?.FrequencyPenalty ?? 0f),
                ["presence_penalty"] = Num(preset?.PresencePenalty ?? 0f),
                ["typical_p"] = Num(preset?.TypicalP ?? 1.0f),
                ["dry_multiplier"] = Num(preset?.DryMultiplier ?? 0f),
                ["dry_base"] = Num(preset?.DryBase ?? 1.75f),
                ["dry_allowed_length"] = preset?.DryAllowedLength ?? 2,
                ["dry_penalty_last_n"] = preset?.DryPenaltyLastN ?? 0,
                ["xtc_threshold"] = Num(preset?.XtcThreshold ?? 0.1f),
                ["xtc_probability"] = Num(preset?.XtcProbability ?? 0f),
                ["mirostat"] = preset?.MirostatMode ?? 0,
                ["mirostat_tau"] = Num(preset?.MirostatTau ?? 5f),
                ["mirostat_eta"] = Num(preset?.MirostatEta ?? 0.1f),
                ["stop"] = new JArray(stops.Cast<object>().ToArray()),
                ["stream"] = true,
                ["seed"] = -1,
                ["cache_prompt"] = true
            };

            var accumulated = new StringBuilder();
            // llama.cpp server accepts an optional --api-key as a bearer token
            using (var resp = await PostJsonAsync(baseUrl + "/completion", body, config, (config.ApiKey ?? "").Trim(), ct).ConfigureAwait(false))
            {
                if (!resp.IsSuccessStatusCode)
                {
                    await ReportHttpErrorAsync("llama.cpp error", resp, progress).ConfigureAwait(false);
                    return;
                }
                await ReadLinesAsync(resp, ct, line =>
                {
                    var data = SseData(line);
                    if (data == null) return true;
                    if (data == "[DONE]") return false;
                    try
                    {
                        var chunk = JObject.Parse(data);
                        var token = Str(chunk["content"]) ?? "";
                        if (token.Length > 0)
                        {
                            accumulated.Append(token);
                            progress?.Report(new StreamEvent.Token { TokenText = token, Accumulated = accumulated.ToString() });
                        }
                        if (BoolOr(chunk["stop"], false)) return false;
                    }
                    catch (JsonException) { /* skip */ }
                    return true;
                }).ConfigureAwait(false);
            }
            if (ct.IsCancellationRequested) return;
            progress?.Report(new StreamEvent.Complete { FullText = accumulated.ToString() });
        }

        // ── OpenAI text completions fallback (TextGenWebUI, vLLM, TabbyAPI, etc.) ─

        private async Task StreamOaiTextAsync(
            string prompt, ApiConfiguration config, TextGenPreset preset, List<string> stops, string apiKey,
            IProgress<StreamEvent> progress, CancellationToken ct)
        {
            var baseUrl = ApiConfiguration.StripV1Suffix(config.ApiServer);
            var body = new JObject
            {
                ["model"] = string.IsNullOrWhiteSpace(config.CurrentModel) ? "default" : config.CurrentModel,
                ["prompt"] = prompt,
                ["stream"] = true
            };
            if (preset != null)
            {
                body["temperature"] = Num(preset.Temperature);
                if (preset.MaxNewTokens.HasValue) body["max_tokens"] = preset.MaxNewTokens.Value;
                body["top_p"] = Num(preset.TopP);
                // Extended sampler params (ooba/vLLM/Aphrodite/TabbyAPI accept these; omitted when neutral)
                if (preset.TopK > 0) body["top_k"] = preset.TopK;
                if (preset.MinP > 0f) body["min_p"] = Num(preset.MinP);
                body["repetition_penalty"] = Num(preset.RepPen);
                if (preset.FrequencyPenalty != 0f) body["frequency_penalty"] = Num(preset.FrequencyPenalty);
                if (preset.PresencePenalty != 0f) body["presence_penalty"] = Num(preset.PresencePenalty);
                if (preset.GuidanceScale != 1f) body["guidance_scale"] = Num(preset.GuidanceScale);
                if (preset.SmoothingCurve != 1f) body["smoothing_curve"] = Num(preset.SmoothingCurve);
                body["skip_special_tokens"] = preset.SkipSpecialTokens;
            }
            if (stops.Count > 0)
                body["stop"] = new JArray(stops.Cast<object>().ToArray());

            var accumulated = new StringBuilder();
            using (var resp = await PostJsonAsync(baseUrl + "/v1/completions", body, config, apiKey, ct).ConfigureAwait(false))
            {
                if (!resp.IsSuccessStatusCode)
                {
                    await ReportHttpErrorAsync("API error", resp, progress).ConfigureAwait(false);
                    return;
                }
                await ReadLinesAsync(resp, ct, line =>
                {
                    var data = SseData(line);
                    if (data == null) return true;
                    if (data == "[DONE]") return false;
                    try
                    {
                        var obj = JObject.Parse(data);
                        var token = Str((obj["choices"] as JArray)?.FirstOrDefault()?["text"]);
                        if (!string.IsNullOrEmpty(token))
                        {
                            accumulated.Append(token);
                            progress?.Report(new StreamEvent.Token { TokenText = token, Accumulated = accumulated.ToString() });
                        }
                    }
                    catch (JsonException) { /* skip */ }
                    return true;
                }).ConfigureAwait(false);
            }
            if (ct.IsCancellationRequested) return;
            progress?.Report(new StreamEvent.Complete { FullText = accumulated.ToString() });
        }

        // ── OpenAI Chat Completions (shared by many backends) ────────────────────

        private async Task StreamChatCompletionsAsync(
            string prompt,
            IList<JObject> messages,
            ApiConfiguration config,
            OaiPreset oaiPreset,
            List<string> stops,
            string apiKey,
            bool showThoughts,
            int? maxTokensOverride,
            IProgress<StreamEvent> progress,
            CancellationToken ct)
        {
            if (config.IsVertexAi && string.IsNullOrWhiteSpace(config.VertexProjectId))
            {
                progress?.Report(new StreamEvent.Error { Message = "Vertex AI needs a project ID. Set one under API Configuration." });
                return;
            }

            var chatCompletionsUrl = config.EffectiveChatCompletionsUrl;
            // azure_openai and custom have no built-in host; without a URL there is nothing to call
            if (!chatCompletionsUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                progress?.Report(new StreamEvent.Error { Message = $"{config.DisplayName} needs an API URL. Set one under API Configuration." });
                return;
            }

            // Use structured messages from PromptBuilder when available,
            // otherwise fall back to wrapping the flat prompt as a single user message.
            var oaiMessages = new JArray();
            if (messages != null)
            {
                foreach (var m in messages)
                {
                    if (m == null) continue;
                    oaiMessages.Add(new JObject
                    {
                        ["role"] = Str(m["role"]) ?? "user",
                        ["content"] = ContentToString(m["content"])
                    });
                }
            }
            else
            {
                oaiMessages.Add(new JObject { ["role"] = "user", ["content"] = prompt });
            }

            // Parameters come exclusively from the OAI preset. TextGen preset values are never used
            // for chat completion — they're local sampler concepts that don't map to cloud APIs.
            // If no OAI preset is given, all params are omitted (model uses its own defaults),
            // except max_tokens which gets a safe fallback to prevent runaway generation.
            var model = string.IsNullOrWhiteSpace(config.CurrentModel) ? "gpt-4o-mini" : config.CurrentModel.Trim();
            var body = new JObject
            {
                ["model"] = model,
                ["messages"] = oaiMessages,
                ["stream"] = true
            };

            // Toggle off = omit; the 1024 fallback only applies when no preset exists at all
            int? maxTokens;
            if (maxTokensOverride.HasValue) maxTokens = maxTokensOverride.Value;
            else if (oaiPreset == null) maxTokens = 1024;
            else if (oaiPreset.MaxTokensEnabled) maxTokens = oaiPreset.MaxTokens;
            else maxTokens = null;

            double? temperature = null;
            if (oaiPreset != null)
            {
                if (oaiPreset.TemperatureEnabled) { temperature = RoundSampler(oaiPreset.Temperature); body["temperature"] = temperature.Value; }
                if (maxTokens.HasValue) body["max_tokens"] = maxTokens.Value;
                if (oaiPreset.TopPEnabled) body["top_p"] = RoundSampler(oaiPreset.TopP);
                if (oaiPreset.TopKEnabled) body["top_k"] = oaiPreset.TopK;
                if (oaiPreset.FrequencyPenaltyEnabled) body["frequency_penalty"] = RoundSampler(oaiPreset.FrequencyPenalty);
                if (oaiPreset.PresencePenaltyEnabled) body["presence_penalty"] = RoundSampler(oaiPreset.PresencePenalty);
                if (oaiPreset.RepetitionPenaltyEnabled) body["repetition_penalty"] = RoundSampler(oaiPreset.RepetitionPenalty);
                if (oaiPreset.MinPEnabled) body["min_p"] = RoundSampler(oaiPreset.MinP);
                if (oaiPreset.TopAEnabled) body["top_a"] = RoundSampler(oaiPreset.TopA);
                if (oaiPreset.SeedEnabled && oaiPreset.Seed >= 0) body["seed"] = oaiPreset.Seed;
            }
            else if (maxTokens.HasValue)
            {
                body["max_tokens"] = maxTokens.Value;
            }
            if (stops.Count > 0)
                body["stop"] = new JArray(stops.Cast<object>().ToArray());

            // Log the full request so the in-app Debug Log shows exactly what was sent
            DebugLogger.LogSection("Chat Completion Request → " + chatCompletionsUrl);
            DebugLogger.LogKeyValue("model", model);
            DebugLogger.LogKeyValue("oai_preset", string.IsNullOrEmpty(oaiPreset?.Name) ? "(none)" : oaiPreset.Name);
            DebugLogger.LogKeyValue("max_tokens", maxTokens.HasValue ? maxTokens.Value.ToString() : "(omitted)");
            DebugLogger.LogKeyValue("temperature", temperature.HasValue ? temperature.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "(omitted)");
            DebugLogger.LogKeyValue("messages count", oaiMessages.Count);
            for (int i = 0; i < oaiMessages.Count; i++)
            {
                DebugLogger.Log($"  [msg {i}] role={(string)oaiMessages[i]["role"]}");
                var lines = ((string)oaiMessages[i]["content"] ?? "").Split('\n');
                for (int l = 0; l < lines.Length && l < 8; l++) DebugLogger.Log("    " + lines[l].TrimEnd('\r'));
                if (lines.Length > 8) DebugLogger.Log($"    ... ({lines.Length - 8} more lines)");
            }

            var think = new ThinkState();
            string finalFinishReason = null;
            int streamChunkCount = 0;
            int malformedSseChunks = 0;
            var unexpectedResponseLines = new List<string>();

            using (var resp = await PostJsonAsync(chatCompletionsUrl, body, config, apiKey, ct).ConfigureAwait(false))
            {
                if (!resp.IsSuccessStatusCode)
                {
                    string errorBody = "";
                    try { errorBody = await resp.Content.ReadAsStringAsync().ConfigureAwait(false); } catch { }
                    int code = (int)resp.StatusCode;
                    DebugLogger.LogSection("Chat Completion Error");
                    DebugLogger.LogKeyValue("status", code);
                    DebugLogger.LogKeyValue("body", string.IsNullOrWhiteSpace(errorBody) ? "(empty)" : Truncate(errorBody, 1000));

                    var detail = ExtractErrorMessage(errorBody);
                    var message = string.IsNullOrWhiteSpace(detail)
                        ? $"{config.DisplayName} error HTTP {code}"
                        : $"{config.DisplayName} error HTTP {code}: {detail}";
                    progress?.Report(new StreamEvent.Error { Message = message });
                    return;
                }

                await ReadLinesAsync(resp, ct, line =>
                {
                    var data = SseData(line);
                    if (data == null)
                    {
                        // SSE comments (": keep-alive") and event:/id: fields are part of the protocol
                        if (!string.IsNullOrWhiteSpace(line) && !IsSseControlLine(line) && unexpectedResponseLines.Count < 10)
                            unexpectedResponseLines.Add(Truncate(line, 1000));
                        return true;
                    }
                    if (data == "[DONE]") return false;
                    try
                    {
                        var chunk = JObject.Parse(data);
                        streamChunkCount++;
                        var choice = (chunk["choices"] as JArray)?.FirstOrDefault() as JObject;
                        if (choice == null) return true;

                        var finish = Str(choice["finish_reason"]);
                        if (!string.IsNullOrWhiteSpace(finish)) finalFinishReason = finish;

                        var delta = choice["delta"] as JObject;
                        if (delta == null) return true;

                        // reasoning_content (OpenRouter/official) or reasoning (nano-gpt, some proxies)
                        var reasoningToken = Str(delta["reasoning_content"]) ?? Str(delta["reasoning"]);
                        if (!string.IsNullOrEmpty(reasoningToken))
                        {
                            think.SawReasoning = true;
                            if (showThoughts)
                            {
                                think.Thinking.Append(reasoningToken);
                                progress?.Report(new StreamEvent.ThinkingToken
                                {
                                    TokenText = reasoningToken,
                                    AccumulatedThinking = think.Thinking.ToString()
                                });
                            }
                            // NB: do NOT return here — the same delta may also carry the first
                            // content token(s) (transition chunk). Skipping it would drop the opening
                            // words of the response on reasoning models (R1). Fall through.
                        }

                        var rawToken = Str(delta["content"]);
                        if (string.IsNullOrEmpty(rawToken)) return true;

                        // <think>...</think> tag handling (local endpoints that embed thinking in content)
                        EmitTokenWithThinkHandling(rawToken, showThoughts, think, progress);
                    }
                    catch (JsonException)
                    {
                        malformedSseChunks++;
                        if (unexpectedResponseLines.Count < 10)
                            unexpectedResponseLines.Add("Malformed SSE chunk: " + Truncate(data, 1000));
                    }
                    return true;
                }).ConfigureAwait(false);
            }
            if (ct.IsCancellationRequested) return;

            var result = think.Content.ToString();
            DebugLogger.LogSection("Chat Completion Response");
            DebugLogger.LogKeyValue("finish_reason", finalFinishReason ?? "(not provided)");
            DebugLogger.LogKeyValue("stream chunks", streamChunkCount);
            DebugLogger.LogKeyValue("malformed chunks", malformedSseChunks);
            DebugLogger.LogKeyValue("content chars", result.Length);
            if (unexpectedResponseLines.Count > 0)
            {
                DebugLogger.LogSection("Unexpected Chat Completion Body");
                foreach (var l in unexpectedResponseLines) DebugLogger.Log("  " + l);
                if (streamChunkCount == 0 && result.Length == 0)
                {
                    progress?.Report(new StreamEvent.Error
                    {
                        Message = $"{config.DisplayName} returned non-stream response: " +
                                  Truncate(string.Join(" ", unexpectedResponseLines), 300)
                    });
                    return;
                }
            }
            if (result.Length == 0 && (think.SawReasoning || think.InThinkBlock))
            {
                DebugLogger.Log("  (no content — the model produced only reasoning tokens" +
                                (finalFinishReason == "length" ? " and ran out of max_tokens)" : ")"));
            }
            // Capped dump: 40 lines + count, never the whole reply
            var resultLines = result.Split('\n');
            for (int i = 0; i < resultLines.Length && i < 40; i++) DebugLogger.Log("  " + resultLines[i].TrimEnd('\r'));
            if (resultLines.Length > 40) DebugLogger.Log($"  ... ({resultLines.Length - 40} more lines)");

            progress?.Report(new StreamEvent.Complete { FullText = result, ThinkingText = think.Thinking.ToString() });
        }

        /// <summary>Running state of one chat completion stream: content, reasoning, and &lt;think&gt; position.</summary>
        private class ThinkState
        {
            public readonly StringBuilder Content = new StringBuilder();
            public readonly StringBuilder Thinking = new StringBuilder();
            public bool InThinkBlock;
            public bool SawReasoning;
        }

        /// <summary>
        /// Splits a raw content token around &lt;think&gt;...&lt;/think&gt; tags, reporting ThinkingToken or
        /// Token events accordingly. Handles blocks that span multiple tokens via InThinkBlock.
        /// </summary>
        private static void EmitTokenWithThinkHandling(
            string rawToken, bool showThoughts, ThinkState state, IProgress<StreamEvent> progress)
        {
            const string open = "<think>";
            const string close = "</think>";
            var remaining = rawToken;
            while (remaining.Length > 0)
            {
                if (!state.InThinkBlock)
                {
                    int startIdx = remaining.IndexOf(open, StringComparison.Ordinal);
                    if (startIdx < 0)
                    {
                        state.Content.Append(remaining);
                        progress?.Report(new StreamEvent.Token { TokenText = remaining, Accumulated = state.Content.ToString() });
                        break;
                    }
                    var before = remaining.Substring(0, startIdx);
                    if (before.Length > 0)
                    {
                        state.Content.Append(before);
                        progress?.Report(new StreamEvent.Token { TokenText = before, Accumulated = state.Content.ToString() });
                    }
                    remaining = remaining.Substring(startIdx + open.Length);
                    state.InThinkBlock = true;
                }
                else
                {
                    int endIdx = remaining.IndexOf(close, StringComparison.Ordinal);
                    if (endIdx < 0)
                    {
                        state.SawReasoning = true;
                        if (showThoughts)
                        {
                            state.Thinking.Append(remaining);
                            progress?.Report(new StreamEvent.ThinkingToken { TokenText = remaining, AccumulatedThinking = state.Thinking.ToString() });
                        }
                        break;
                    }
                    var thinkChunk = remaining.Substring(0, endIdx);
                    if (thinkChunk.Length > 0)
                    {
                        state.SawReasoning = true;
                        if (showThoughts)
                        {
                            state.Thinking.Append(thinkChunk);
                            progress?.Report(new StreamEvent.ThinkingToken { TokenText = thinkChunk, AccumulatedThinking = state.Thinking.ToString() });
                        }
                    }
                    remaining = remaining.Substring(endIdx + close.Length);
                    state.InThinkBlock = false;
                }
            }
        }

        // ── HTTP helpers ─────────────────────────────────────────────────────────

        /// <summary>Bearer for every provider; Claude also wants x-api-key + anthropic-version.</summary>
        private static void AddAuthHeaders(HttpRequestMessage req, ApiConfiguration config, string token)
        {
            if (string.IsNullOrWhiteSpace(token)) return;
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (config != null && config.UsesChatCompletions &&
                string.Equals(config.ChatCompletionSource, "claude", StringComparison.OrdinalIgnoreCase))
            {
                req.Headers.TryAddWithoutValidation("x-api-key", token);
                req.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
            }
        }

        /// <summary>
        /// POSTs a JSON body and returns as soon as the response headers arrive (the body is
        /// streamed by the caller). Throws TimeoutException when the server sends no headers within
        /// <see cref="HeaderTimeout"/>, OperationCanceledException when the user cancels.
        /// </summary>
        private static async Task<HttpResponseMessage> PostJsonAsync(
            string url, JObject body, ApiConfiguration config, string token, CancellationToken ct)
        {
            var json = body.ToString(Formatting.None);
            DebugLogger.LogRequest("POST", url, json);

            using (var req = new HttpRequestMessage(HttpMethod.Post, url))
            using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                req.Content = new StringContent(json, Encoding.UTF8, "application/json");
                AddAuthHeaders(req, config, token);
                timeoutCts.CancelAfter(HeaderTimeout);
                try
                {
                    return await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new TimeoutException("The server did not respond in time.");
                }
            }
        }

        /// <summary>
        /// Reads the response body line by line, calling <paramref name="onLine"/> until it returns
        /// false, the stream ends, or <paramref name="ct"/> is cancelled. Cancelling closes the
        /// response so a read that is waiting on a silent server returns at once.
        /// </summary>
        private static async Task ReadLinesAsync(HttpResponseMessage resp, CancellationToken ct, Func<string, bool> onLine)
        {
            using (ct.Register(() => { try { resp.Dispose(); } catch { } }))
            {
                try
                {
                    using (var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        string line;
                        while (!ct.IsCancellationRequested &&
                               (line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
                        {
                            if (ct.IsCancellationRequested) break;
                            if (!onLine(line)) break;
                        }
                    }
                }
                catch (Exception) when (ct.IsCancellationRequested)
                {
                    // The response was closed under the reader by the cancel — not an error.
                }
            }
        }

        /// <summary>Payload of an SSE "data:" line, or null when the line is not one.</summary>
        private static string SseData(string line)
        {
            if (line == null || !line.StartsWith("data:", StringComparison.Ordinal)) return null;
            return line.Substring(5).Trim();
        }

        private static bool IsSseControlLine(string line) =>
            line.StartsWith(":", StringComparison.Ordinal) ||
            line.StartsWith("event:", StringComparison.Ordinal) ||
            line.StartsWith("id:", StringComparison.Ordinal) ||
            line.StartsWith("retry:", StringComparison.Ordinal);

        private static async Task ReportHttpErrorAsync(string prefix, HttpResponseMessage resp, IProgress<StreamEvent> progress)
        {
            string errBody = "";
            try { errBody = await resp.Content.ReadAsStringAsync().ConfigureAwait(false); } catch { }
            int code = (int)resp.StatusCode;
            DebugLogger.LogResponse(code, Truncate(errBody, 1000));
            var detail = ExtractErrorMessage(errBody);
            var message = $"{prefix}: HTTP {code}" + (string.IsNullOrWhiteSpace(detail) ? "" : ": " + detail);
            progress?.Report(new StreamEvent.Error { Message = message });
        }

        /// <summary>
        /// Human-readable message out of an error body: {"error":"..."}, {"error":{"message":"..."}},
        /// {"message":"..."} or {"detail":"..."}; otherwise the (truncated) raw body.
        /// </summary>
        private static string ExtractErrorMessage(string errorBody)
        {
            if (string.IsNullOrWhiteSpace(errorBody)) return "";
            try
            {
                var tok = JToken.Parse(errorBody);
                // Some gateways (Google) wrap the error object in a one-element array
                if (tok is JArray arr && arr.Count > 0) tok = arr[0];
                if (tok is JObject obj)
                {
                    var err = obj["error"];
                    var msg = Str(err)
                           ?? Str((err as JObject)?["message"])
                           ?? Str(obj["message"])
                           ?? Str(obj["detail"]);
                    if (!string.IsNullOrWhiteSpace(msg)) return msg;
                }
            }
            catch (JsonException) { }
            var trimmed = errorBody.Trim();
            // An HTML error page is noise, not a message
            if (trimmed.StartsWith("<", StringComparison.Ordinal)) return "";
            return Truncate(trimmed, 500);
        }

        // ── Small helpers ────────────────────────────────────────────────────────

        private static List<string> CleanStops(IList<string> stopSequences)
        {
            var list = new List<string>();
            if (stopSequences == null) return list;
            foreach (var s in stopSequences)
                if (!string.IsNullOrEmpty(s) && !list.Contains(s)) list.Add(s);
            return list;
        }

        private static string Str(JToken t) =>
            t != null && t.Type == JTokenType.String ? (string)t : null;

        private static int? IntOrNull(JToken t)
        {
            if (t == null) return null;
            try
            {
                if (t.Type == JTokenType.Integer || t.Type == JTokenType.Float) return (int)t;
            }
            catch { }
            return null;
        }

        private static bool BoolOr(JToken t, bool fallback) =>
            t != null && t.Type == JTokenType.Boolean ? (bool)t : fallback;

        /// <summary>Message content as plain text (multi-part content arrays are flattened to their text parts).</summary>
        private static string ContentToString(JToken content)
        {
            if (content == null || content.Type == JTokenType.Null) return "";
            if (content.Type == JTokenType.String) return (string)content;
            if (content is JArray parts)
            {
                var sb = new StringBuilder();
                foreach (var part in parts)
                {
                    var text = part.Type == JTokenType.String ? (string)part : Str((part as JObject)?["text"]);
                    if (text != null) sb.Append(text);
                }
                return sb.ToString();
            }
            return content.ToString();
        }

        private static string Truncate(string s, int max) =>
            string.IsNullOrEmpty(s) || s.Length <= max ? (s ?? "") : s.Substring(0, max);

        private static List<JObject> BuildChatMessages(List<ChatMessage> history, string systemPrompt)
        {
            var messages = new List<JObject>();
            if (!string.IsNullOrEmpty(systemPrompt))
                messages.Add(new JObject { ["role"] = "system", ["content"] = systemPrompt });

            if (history != null)
            {
                foreach (var m in history)
                {
                    if (m.IsNarrator) continue;
                    messages.Add(new JObject
                    {
                        ["role"] = m.IsUser ? "user" : "assistant",
                        ["content"] = m.Content
                    });
                }
            }
            return messages;
        }

        /// <summary>IProgress that runs the callback inline on the reporting thread (no context hop).</summary>
        private sealed class CallbackProgress : IProgress<StreamEvent>
        {
            private readonly Action<StreamEvent> _callback;
            public CallbackProgress(Action<StreamEvent> callback) { _callback = callback; }
            public void Report(StreamEvent value) => _callback(value);
        }
    }

    public class ConnectionTestResult
    {
        public bool Connected { get; set; }
        public string Model   { get; set; }
        public string Error   { get; set; }
    }

    /// <summary>Outcome of a hidden (extension) generation.</summary>
    public class HiddenGenerateResult
    {
        /// <summary>The generated text; "" on error, cancel, or when the model returned no content.</summary>
        public string Text { get; set; } = "";
        /// <summary>True when the model emitted reasoning tokens. With an empty Text, the budget went on thinking.</summary>
        public bool SawThinking { get; set; }
        /// <summary>Backend error message, or null.</summary>
        public string Error { get; set; }
    }
}
