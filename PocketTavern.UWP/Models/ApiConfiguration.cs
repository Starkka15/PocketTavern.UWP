using System;
using System.Collections.Generic;

namespace PocketTavern.UWP.Models
{
    public class AvailableModel
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public int? ContextLength { get; set; }
    }

    public class ApiConfiguration
    {
        public string MainApi { get; set; } = "textgenerationwebui";
        public string TextGenType { get; set; } = "koboldcpp";
        public string ApiServer { get; set; } = "http://127.0.0.1:5001";
        public string ChatCompletionSource { get; set; } = "openai";
        public string CustomUrl { get; set; }
        /// <summary>Optional full chat completions endpoint override (only used when the source is "custom").</summary>
        public string CustomChatCompletionsUrl { get; set; }
        public string ApiKey { get; set; } = "";

        // Vertex AI. Unlike every other provider, Vertex is not addressed by a fixed host and
        // is not authenticated with a static key: the endpoint embeds the GCP project and
        // region, and requests carry a short-lived OAuth token minted from a service account
        // key file.
        public string VertexServiceAccountJson { get; set; } = "";
        public string VertexProjectId { get; set; } = "";
        public string VertexRegion { get; set; } = DefaultVertexRegion;

        public string CurrentModel { get; set; } = "";
        public List<AvailableModel> AvailableModels { get; set; } = new List<AvailableModel>();
        public bool IsConnected { get; set; } = false;
        public string ConnectionError { get; set; }

        /// <summary>Show reasoning/thinking tokens (DeepSeek R1, QwQ, etc.).</summary>
        public bool ShowThoughts { get; set; } = false;

        /// <summary>Vertex's most widely enabled region; also the one Google's own docs default to.</summary>
        public const string DefaultVertexRegion = "us-central1";

        /// <summary>Regions that serve Gemini models. Offered in the picker; any value is accepted.</summary>
        public static readonly string[] VertexRegions =
        {
            "us-central1", "us-east1", "us-east4", "us-west1", "us-west4",
            "europe-west1", "europe-west2", "europe-west3", "europe-west4", "europe-west9",
            "asia-east1", "asia-northeast1", "asia-northeast3", "asia-south1", "asia-southeast1",
            "australia-southeast1", "northamerica-northeast1", "southamerica-east1", "global"
        };

        public bool UsesChatCompletions =>
            string.Equals(MainApi, "openai", StringComparison.OrdinalIgnoreCase);

        /// <summary>Google Vertex AI, which authenticates with a service account rather than a key.</summary>
        public bool IsVertexAi =>
            string.Equals(ChatCompletionSource, "vertexai", StringComparison.OrdinalIgnoreCase);

        /// <summary>True once Vertex has everything it needs to build a request.</summary>
        public bool IsVertexConfigured =>
            IsVertexAi && !string.IsNullOrWhiteSpace(VertexServiceAccountJson) &&
            !string.IsNullOrWhiteSpace(VertexProjectId) && !string.IsNullOrWhiteSpace(VertexRegion);

        private string VertexRegionOrDefault =>
            string.IsNullOrWhiteSpace(VertexRegion) ? DefaultVertexRegion : VertexRegion.Trim();

        /// <summary>
        /// Canonical base URL for chat completion providers.
        /// Cloud providers have hardcoded endpoints — they must never fall back to ApiServer (a local IP).
        /// CustomUrl always takes priority (allows overriding any provider's endpoint).
        /// azure_openai and custom always require a CustomUrl.
        /// </summary>
        public string ChatCompletionBaseUrl
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(CustomUrl))
                    return CustomUrl.TrimEnd('/');
                switch (ChatCompletionSource?.ToLowerInvariant())
                {
                    case "openai":       return "https://api.openai.com";
                    case "nanogpt":      return "https://nano-gpt.com/api";
                    case "openrouter":   return "https://openrouter.ai/api";
                    case "deepseek":     return "https://api.deepseek.com";
                    case "mistralai":    return "https://api.mistral.ai";
                    case "cohere":       return "https://api.cohere.ai/v1";
                    case "perplexity":   return "https://api.perplexity.ai";
                    case "groq":         return "https://api.groq.com/openai";
                    case "makersuite":   return "https://generativelanguage.googleapis.com/v1beta/openai";
                    case "ai21":         return "https://api.ai21.com/studio/v1";
                    case "xai":          return "https://api.x.ai";
                    case "fireworks":    return "https://api.fireworks.ai/inference";
                    case "moonshot":     return "https://api.moonshot.cn";
                    case "aimlapi":      return "https://api.aimlapi.com";
                    case "pollinations": return "https://text.pollinations.ai/openai";
                    case "chutes":       return "https://llm.chutes.ai";
                    case "electronhub":  return "https://api.electronhub.top";
                    case "siliconflow":  return "https://api.siliconflow.cn";
                    case "zai":          return "https://api.z.ai";
                    case "claude":       return "https://api.anthropic.com";
                    // Vertex is region-scoped: the host itself varies with the location.
                    case "vertexai":     return "https://" + VertexRegionOrDefault + "-aiplatform.googleapis.com";
                    default:             return CustomUrl?.TrimEnd('/') ?? "";
                }
            }
        }

        /// <summary>Removes trailing slashes and one trailing "/v1" — callers append "/v1/..." themselves.</summary>
        public static string StripV1Suffix(string url)
        {
            url = (url ?? "").TrimEnd('/');
            if (url.EndsWith("/v1", StringComparison.Ordinal))
                url = url.Substring(0, url.Length - 3);
            return url;
        }

        /// <summary>Default full endpoint derived from <see cref="ChatCompletionBaseUrl"/>.</summary>
        public string DefaultChatCompletionsUrl =>
            StripV1Suffix(ChatCompletionBaseUrl) + "/v1/chat/completions";

        /// <summary>
        /// Vertex's OpenAI-compatible endpoint. The project and region are part of the path
        /// rather than headers, so this cannot be expressed as base + /v1/chat/completions.
        /// </summary>
        public string VertexChatCompletionsUrl =>
            "https://" + VertexRegionOrDefault + "-aiplatform.googleapis.com/v1beta1/projects/" +
            (VertexProjectId ?? "").Trim() + "/locations/" + VertexRegionOrDefault +
            "/endpoints/openapi/chat/completions";

        /// <summary>Full endpoint used for chat completion requests.</summary>
        public string EffectiveChatCompletionsUrl
        {
            get
            {
                if (IsVertexAi) return VertexChatCompletionsUrl;
                if (string.Equals(ChatCompletionSource, "custom", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(CustomChatCompletionsUrl))
                    return CustomChatCompletionsUrl.Trim().TrimEnd('/');
                return DefaultChatCompletionsUrl;
            }
        }

        /// <summary>
        /// Effective base URL for generation requests. Chat completion sources use their cloud URL
        /// (or the CustomUrl override); text completion sources always use ApiServer.
        /// </summary>
        public string EffectiveBaseUrl =>
            UsesChatCompletions ? ChatCompletionBaseUrl : (ApiServer ?? "").TrimEnd('/');

        public string DisplayName => UsesChatCompletions
            ? ChatCompletionSourceDisplayName(ChatCompletionSource)
            : TextGenTypeDisplayName(TextGenType);

        public static ApiConfiguration Default => new ApiConfiguration();

        public static string TextGenTypeDisplayName(string type)
        {
            switch (type?.ToLowerInvariant())
            {
                case "koboldcpp":    return "KoboldCpp";
                case "llamacpp":     return "llama.cpp";
                case "ooba":         return "Text Gen WebUI";
                case "vllm":         return "vLLM";
                case "aphrodite":    return "Aphrodite";
                case "tabby":        return "TabbyAPI";
                case "ollama":       return "Ollama";
                case "togetherai":   return "Together AI";
                case "infermaticai": return "Infermatic AI";
                case "openrouter":   return "OpenRouter";
                case "featherless":  return "Featherless";
                case "mancer":       return "Mancer";
                case "dreamgen":     return "DreamGen";
                case "huggingface":  return "HuggingFace";
                case "generic":      return "Generic";
                default:             return type ?? "";
            }
        }

        public static string ChatCompletionSourceDisplayName(string source)
        {
            switch (source?.ToLowerInvariant())
            {
                case "openai":       return "OpenAI";
                case "claude":       return "Claude";
                case "openrouter":   return "OpenRouter";
                case "nanogpt":      return "NanoGPT";
                case "deepseek":     return "DeepSeek";
                case "mistralai":    return "Mistral AI";
                case "cohere":       return "Cohere";
                case "perplexity":   return "Perplexity";
                case "groq":         return "Groq";
                case "makersuite":   return "Google AI Studio";
                case "vertexai":     return "Vertex AI";
                case "ai21":         return "AI21";
                case "xai":          return "xAI (Grok)";
                case "fireworks":    return "Fireworks";
                case "moonshot":     return "Moonshot";
                case "aimlapi":      return "AIML API";
                case "pollinations": return "Pollinations";
                case "chutes":       return "Chutes";
                case "electronhub":  return "ElectronHub";
                case "siliconflow":  return "SiliconFlow";
                case "zai":          return "Z.AI";
                case "azure_openai": return "Azure OpenAI";
                case "custom":       return "Custom";
                default:             return source ?? "";
            }
        }
    }
}
