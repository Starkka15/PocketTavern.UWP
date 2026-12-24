using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using PocketTavern.UWP.Models;

namespace PocketTavern.UWP.Services
{
    /// <summary>
    /// Long-term memory: summarizes a batch of chat turns into bullet points and compacts an
    /// overgrown memory block. Port of Android SummarizeHistoryUseCase (same prompts and shaping).
    /// Both calls return "" when the backend reports an error or produces nothing.
    /// </summary>
    public static class SummarizeHistoryService
    {
        private static readonly LlmService _llm = new LlmService();

        /// <summary>
        /// When the accumulated memory block grows past this many characters it is compacted
        /// into a fresh deduplicated summary (Android MEMORY_BLOCK_COMPACT_CHARS).
        /// </summary>
        public const int MemoryBlockCompactChars = 4000;

        /// <summary>Unsummarized chat characters that trigger a summarization pass.</summary>
        public const int SummarizeThresholdChars = 12000;

        private const string SummarizeInstruction =
            "Summarize the key facts, relationship developments, and ongoing plot threads " +
            "from the conversation excerpt below as concise bullet points. " +
            "Maximum 300 tokens. Output only the bullet list — no preamble, no roleplay.";

        private const string CompactInstruction =
            "The following are accumulated memory notes from a long roleplay conversation, " +
            "oldest first. Consolidate them into a single deduplicated bullet list. Keep every " +
            "still-relevant fact, relationship development, and open plot thread; merge duplicates; " +
            "prefer the newest version of any fact that changed. Maximum 300 tokens. " +
            "Output only the bullet list — no preamble, no roleplay.";

        /// <summary>Summarize a batch of turns into bullet points.</summary>
        public static async Task<string> SummarizeAsync(
            IList<ChatMessage> turns,
            ApiConfiguration config,
            CancellationToken ct = default)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            if (turns == null || turns.Count == 0) return "";

            var messages = new List<JObject> { Msg("system", SummarizeInstruction) };
            foreach (var turn in turns)
            {
                var content = Head(turn.Content, 1000);
                if (!string.IsNullOrWhiteSpace(content))
                    messages.Add(Msg(turn.IsUser ? "user" : "assistant", content));
            }
            // Some APIs reject system -> assistant without a user turn first
            if (messages.Count > 1 && (string)messages[1]["role"] == "assistant")
                messages.Insert(1, Msg("user", "[conversation excerpt]"));

            // Flat prompt for text completion APIs, structured messages for chat APIs
            var flat = new StringBuilder();
            flat.Append("Summarize key facts and plot threads from this conversation as bullet points (max 300 tokens):\n\n");
            foreach (var turn in turns)
            {
                flat.Append(turn.IsUser ? "User" : "Character").Append(": ")
                    .Append(Head(turn.Content, 500)).Append("\n");
            }
            flat.Append("\nSummary bullets:");

            return await RunAsync(flat.ToString(), messages, config, ct).ConfigureAwait(false);
        }

        /// <summary>
        /// Consolidate an overgrown memory block into a fresh deduplicated summary. Memory blocks
        /// are appended to on every summarization pass; without this a marathon chat accumulates
        /// an ever-growing [Memory] preamble.
        /// </summary>
        public static async Task<string> CompactAsync(
            string memoryBlock,
            ApiConfiguration config,
            CancellationToken ct = default)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            if (string.IsNullOrWhiteSpace(memoryBlock)) return memoryBlock ?? "";

            var messages = new List<JObject>
            {
                Msg("system", CompactInstruction),
                Msg("user", memoryBlock)
            };
            var flat = CompactInstruction + "\n\n" + memoryBlock + "\n\nConsolidated bullets:";

            return await RunAsync(flat, messages, config, ct).ConfigureAwait(false);
        }

        private static async Task<string> RunAsync(
            string flatPrompt, List<JObject> messages, ApiConfiguration config, CancellationToken ct)
        {
            var result = "";
            var sink = new Sink(evt =>
            {
                if (evt is StreamEvent.Complete c) result = (c.FullText ?? "").Trim();
            });

            await _llm.GenerateAsync(
                flatPrompt, config, null, sink, ct, null,
                config.UsesChatCompletions ? messages : null, null,
                showThoughts: false).ConfigureAwait(false);

            return result;
        }

        private static JObject Msg(string role, string content) =>
            new JObject { ["role"] = role, ["content"] = content };

        private static string Head(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length > max ? s.Substring(0, max) : s;
        }

        // Synchronous IProgress: Progress<T> would post to a captured context and could deliver
        // the Complete event after RunAsync has already returned.
        private sealed class Sink : IProgress<StreamEvent>
        {
            private readonly Action<StreamEvent> _callback;
            public Sink(Action<StreamEvent> callback) { _callback = callback; }
            public void Report(StreamEvent value) => _callback(value);
        }
    }
}
