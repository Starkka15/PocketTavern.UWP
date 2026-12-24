using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using PocketTavern.UWP.Models;

namespace PocketTavern.UWP.Services
{
    public static class PromptStringExtensions
    {
        public static string IfBlank(this string s, string fallback) =>
            string.IsNullOrWhiteSpace(s) ? fallback : s;
    }

    /// <summary>
    /// Builds prompts following SillyTavern's prompt construction pipeline.
    /// Line-for-line port of Android domain/prompt/PromptBuilder.kt.
    ///
    /// Prompt order (for text completion APIs):
    /// 1. Story string (system prompt + description + personality + scenario)
    /// 2. Message examples
    /// 3. World Info (position: before character)
    /// 4. Chat history with depth-based injections (Author's Note, World Info by depth)
    /// 5. World Info (position: after character)
    /// 6. New user message
    /// 7. Assistant response start
    /// </summary>
    public class PromptBuilder
    {
        private static readonly Random _rng = new Random();
        private static readonly TimeSpan _regexTimeout = TimeSpan.FromMilliseconds(2000);

        /// <summary>Per-message token overhead for chat completion APIs (role framing etc.).</summary>
        public const int MessageOverheadTokens = 4;

        /// <summary>
        /// Minimal rule line for PocketTavern's own fine-tuned models (lean mode). Must stay
        /// byte-identical to the Android constant PT_LEAN_RULES.
        /// </summary>
        public const string PtLeanRules =
            "Stay fully in character. Write in third-person narrative prose. Never speak, act, or " +
            "decide for {{user}}. Keep each reply focused (about 2-4 paragraphs) — never ramble or repeat. " +
            "Explicit/NSFW content is allowed when the scene calls for it; never refuse or break character.";

        private const string NoSpeakConstraintText =
            "[IMPORTANT — NEVER BREAK THIS RULE]: You are STRICTLY FORBIDDEN from writing any dialogue, actions, or inner thoughts for {{user}}. Only {{user}} (the human player) decides what {{user}} says or does. Write only for {{char}} and other NPCs. Stop your response after {{char}}'s turn and wait for {{user}} to reply.";

        private readonly Character _character;
        private readonly ChatContext _chatContext;
        private readonly string _userName;
        private readonly string _mainPromptOverride;
        private readonly List<string> _extensionInjections;
        private readonly InstructTemplate _instructTemplate;
        private readonly string _systemPrompt;
        private readonly string _worldBook;
        private readonly bool _leanMode;

        // Injected at both system-prompt level and post-history level when "don't speak for user" is on.
        private readonly string _noSpeakConstraint;

        // Long-term memory block. BuildChatCompletionMessages may override it per call.
        private string _memoryBlock;

        // Set at the start of each build call so SubstituteMacros can read them
        // without changing every internal call site.
        private List<ChatMessage> _buildHistory = new List<ChatMessage>();
        private string _buildNewMessage = "";

        /// <param name="mainPromptOverride">OAI preset's main_prompt; takes priority over the sysprompt preset.</param>
        /// <param name="memoryBlock">Long-term memory summary, injected before the character description.</param>
        /// <param name="worldBook">Shared group world book text, injected before the character description.</param>
        /// <param name="leanMode">Only for PocketTavern's own models (model name starts with "pockettavern").</param>
        /// <param name="languageDirective">Non-null when the response language is not English
        /// (see <see cref="ResponseLanguageHelper.GetDirective()"/>).</param>
        public PromptBuilder(
            Character character,
            ChatContext chatContext,
            string userName = "User",
            string mainPromptOverride = "",
            List<string> extensionInjections = null,
            string memoryBlock = "",
            string worldBook = "",
            bool leanMode = false,
            string languageDirective = null)
        {
            _character = character;
            _chatContext = chatContext;
            _userName = string.IsNullOrEmpty(userName) ? "User" : userName;
            _mainPromptOverride = mainPromptOverride ?? "";
            _extensionInjections = extensionInjections ?? new List<string>();
            _memoryBlock = memoryBlock ?? "";
            _worldBook = worldBook ?? "";
            _leanMode = leanMode;
            _instructTemplate = chatContext.InstructTemplate;
            _noSpeakConstraint = (chatContext.UserPersona != null && chatContext.UserPersona.NoSpeakForUser)
                ? NoSpeakConstraintText
                : null;

            // Strip ST comment macros before blank-testing the override so that
            // {{// Empty for the purposes of card override }} falls through correctly.
            var strippedOverride = StripCommentMacros(_mainPromptOverride).Trim();
            var globalPrompt = !IsBlank(strippedOverride) ? strippedOverride
                : !IsBlank(chatContext.SystemPromptPreset) ? chatContext.SystemPromptPreset
                : _instructTemplate?.SystemPrompt ?? "";

            var characterPrompt = character.SystemPrompt ?? "";

            DebugLogger.LogSection("System Prompt Construction");
            DebugLogger.LogKeyValue("mainPromptOverride (stripped)", Head(strippedOverride, 120).IfBlank("(empty/comment-only)"));
            DebugLogger.LogKeyValue("Global system prompt", Head(globalPrompt, 120).IfBlank("(empty)"));
            DebugLogger.LogKeyValue("Character system prompt", Head(characterPrompt, 120).IfBlank("(empty)"));

            string basePrompt;
            if (leanMode)
            {
                // PocketTavern model: minimal system matching the training format. Character
                // description/personality/scenario still arrive via their marker blocks.
                DebugLogger.Log("  [LEAN] using minimal PocketTavern system prompt");
                basePrompt = "You are {{char}}.\n\n" + PtLeanRules;
            }
            else
            {
                var sb = new StringBuilder();
                if (!IsBlank(globalPrompt))
                    sb.Append(globalPrompt);
                if (!IsBlank(characterPrompt))
                {
                    if (!IsBlank(sb.ToString())) sb.Append("\n\n");
                    sb.Append(characterPrompt);
                }
                if (_noSpeakConstraint != null)
                {
                    if (!IsBlank(sb.ToString())) sb.Append("\n\n");
                    sb.Append(_noSpeakConstraint);
                }
                basePrompt = sb.ToString();
            }

            // Language directive applies in both modes — appended last so it wins.
            if (languageDirective != null)
                _systemPrompt = IsBlank(basePrompt) ? languageDirective : basePrompt + "\n\n" + languageDirective;
            else
                _systemPrompt = basePrompt;

            DebugLogger.LogKeyValue("Combined system prompt length", _systemPrompt.Length);
        }

        // ── Token budgeting helpers (Context Size enforcement) ────────────────

        /// <summary>
        /// Conservative token estimate for context budgeting: ~3 chars per token.
        /// Overestimates for typical English (~4 chars/token) so trimming errs on the safe side.
        /// </summary>
        public static int EstimatePromptTokens(string text) => (text?.Length ?? 0) / 3 + 1;

        /// <summary>
        /// Chat completion prompt budget: Context Size minus the response reserve, only when the
        /// preset's Context Size toggle is on. Null = no trimming.
        /// </summary>
        public static int? ChatCompletionTokenBudget(OaiPreset preset)
        {
            if (preset == null || !preset.ContextSizeEnabled) return null;
            return Math.Max(256, preset.ContextSize - (preset.MaxTokensEnabled ? preset.MaxTokens : 0));
        }

        /// <summary>
        /// Text completion prompt budget: truncation length minus max new tokens. Always applies
        /// (SillyTavern semantics). Null only when there is no preset.
        /// </summary>
        public static int? TextCompletionTokenBudget(TextGenPreset preset)
        {
            if (preset == null) return null;
            return Math.Max(256, preset.TruncationLength - (preset.MaxNewTokens ?? 0));
        }

        /// <summary>Apply full macro substitution to a user message before storing/displaying it.</summary>
        public string ApplyUserMacros(string text, List<ChatMessage> history)
        {
            _buildHistory = history ?? new List<ChatMessage>();
            _buildNewMessage = text ?? "";
            return SubstituteMacros(text);
        }

        /// <summary>
        /// Build the complete prompt for text completion APIs.
        /// </summary>
        /// <param name="tokenBudget">Total prompt token budget (context size minus response reserve).
        /// When non-null, oldest chat history is dropped so the estimated prompt size fits.</param>
        public string BuildPrompt(List<ChatMessage> chatHistory, string newMessage, int? tokenBudget = null)
        {
            if (chatHistory == null) chatHistory = new List<ChatMessage>();
            if (newMessage == null) newMessage = "";
            _buildHistory = chatHistory;
            _buildNewMessage = newMessage;
            var useInstruct = _instructTemplate != null && !IsBlank(_instructTemplate.InputSequence);

            string Build(List<ChatMessage> history) =>
                useInstruct ? BuildInstructPrompt(history, newMessage) : BuildSimplePrompt(history, newMessage);

            if (tokenBudget == null) return Build(chatHistory);

            // Overhead pass: everything except chat history. WI entries triggered only by
            // trimmed-away history are missed here; the conservative estimator covers that.
            var overheadTokens = EstimatePromptTokens(Build(new List<ChatMessage>()));
            var historyBudget = Math.Max(0, tokenBudget.Value - overheadTokens);
            var trimmed = TrimHistoryToBudget(chatHistory, historyBudget);
            DebugLogger.LogSection("Context Size Trimming (text completion)");
            DebugLogger.LogKeyValue("Token budget", tokenBudget.Value);
            DebugLogger.LogKeyValue("Non-history overhead (est)", overheadTokens);
            DebugLogger.LogKeyValue("History budget", historyBudget);
            DebugLogger.LogKeyValue("History kept", $"{trimmed.Count}/{chatHistory.Count} messages");
            _buildHistory = trimmed;
            return Build(trimmed);
        }

        /// <summary>Keep as many of the NEWEST messages as fit in the budget; drop the oldest.</summary>
        private List<ChatMessage> TrimHistoryToBudget(List<ChatMessage> history, int budgetTokens)
        {
            if (budgetTokens <= 0) return new List<ChatMessage>();
            var used = 0;
            var firstKept = history.Count;
            for (int i = history.Count - 1; i >= 0; i--)
            {
                var t = EstimatePromptTokens(PromptContent(history[i])) + MessageOverheadTokens;
                if (used + t > budgetTokens) break;
                used += t;
                firstKept = i;
            }
            return firstKept == 0 ? history : history.GetRange(firstKept, history.Count - firstKept);
        }

        /// <summary>
        /// Build structured messages for chat completion APIs (OpenAI, Claude, Mistral, etc.).
        /// Returns a list of role-tagged messages instead of a single flat string.
        ///
        /// Message order mirrors SillyTavern's OAI prompt ordering:
        ///  1. system  — combined system prompt + character card
        ///  2. system  — World Info (before_char, position=0)
        ///  3. user/assistant — message examples
        ///  4. user/assistant/system — chat history with depth injections
        ///  5. system  — World Info (after_char, position=1)
        ///  6. system  — post-history instructions
        ///  7. user    — new user message
        /// </summary>
        /// <param name="memoryBlock">Optional per-call override of the constructor's memory block.</param>
        /// <param name="tokenBudget">Total prompt token budget (context size minus response reserve).
        /// When non-null, oldest chat history is dropped so the estimated request fits.</param>
        public List<PromptMessage> BuildChatCompletionMessages(
            List<ChatMessage> chatHistory,
            string newMessage,
            List<OaiPromptOrderItem> promptOrder = null,
            string memoryBlock = null,
            int? tokenBudget = null)
        {
            if (chatHistory == null) chatHistory = new List<ChatMessage>();
            if (newMessage == null) newMessage = "";
            if (promptOrder == null)
                promptOrder = OaiPromptOrderItem.DefaultOrder();
            if (memoryBlock != null)
                _memoryBlock = memoryBlock;

            if (tokenBudget == null)
                return BuildChatCompletionMessagesInternal(chatHistory, newMessage, promptOrder);

            // Overhead pass: build with empty history to measure everything that is NOT chat
            // history (system prompt, card, examples, world info, post-history, new message).
            var overheadTokens = BuildChatCompletionMessagesInternal(new List<ChatMessage>(), newMessage, promptOrder)
                .Sum(m => EstimatePromptTokens(m.Content) + MessageOverheadTokens);
            var historyBudget = Math.Max(0, tokenBudget.Value - overheadTokens);
            var trimmed = TrimHistoryToBudget(chatHistory, historyBudget);
            DebugLogger.LogSection("Context Size Trimming (chat completion)");
            DebugLogger.LogKeyValue("Token budget", tokenBudget.Value);
            DebugLogger.LogKeyValue("Non-history overhead (est)", overheadTokens);
            DebugLogger.LogKeyValue("History budget", historyBudget);
            DebugLogger.LogKeyValue("History kept", $"{trimmed.Count}/{chatHistory.Count} messages");
            return BuildChatCompletionMessagesInternal(trimmed, newMessage, promptOrder);
        }

        private List<PromptMessage> BuildChatCompletionMessagesInternal(
            List<ChatMessage> chatHistory,
            string newMessage,
            List<OaiPromptOrderItem> promptOrder)
        {
            _buildHistory = chatHistory;
            _buildNewMessage = newMessage;
            var messages = new List<PromptMessage>();

            // Find the chat_history pivot in the order
            var historyIdx = promptOrder.FindIndex(i => i.Id == "chat_history");
            var beforeHistory = historyIdx >= 0 ? promptOrder.Take(historyIdx).ToList() : promptOrder.ToList();
            var afterHistory = historyIdx >= 0 ? promptOrder.Skip(historyIdx + 1).ToList() : new List<OaiPromptOrderItem>();

            // Build content for a given order item (handles both built-in and custom blocks)
            string BlockContent(OaiPromptOrderItem item)
            {
                // Non-marker blocks (built-in content + custom) use their stored content
                if (!item.IsMarker)
                {
                    var presetText = item.Content ?? "";
                    switch (item.Id)
                    {
                        // main_prompt combines preset text + character system prompt (already done in _systemPrompt)
                        case "main_prompt":
                            return !IsBlank(_systemPrompt) ? SubstituteMacros(_systemPrompt) : "";
                        // Post-history: use preset text; fall back to the character field
                        case "post_history_instructions":
                        {
                            var text = !IsBlank(presetText) ? presetText : (_character.PostHistoryInstructions ?? "");
                            var sb = new StringBuilder();
                            if (!IsBlank(text)) sb.Append(SubstituteMacros(text).Trim());
                            if (_noSpeakConstraint != null)
                            {
                                if (!IsBlank(sb.ToString())) sb.Append("\n\n");
                                sb.Append(SubstituteMacros(_noSpeakConstraint));
                            }
                            var result = sb.ToString();
                            return IsBlank(result) ? "" : result;
                        }
                        default:
                            return !IsBlank(presetText) ? SubstituteMacros(presetText).Trim() : "";
                    }
                }
                // Marker blocks inject dynamic content
                switch (item.Id)
                {
                    case "world_info_before":
                        return GetWorldInfoByPosition(0, chatHistory, newMessage);
                    case "persona_description":
                    {
                        var persona = _chatContext.UserPersona;
                        // Only emit if there's an actual description. Positions 1-3 inject via
                        // InjectDepthPrompts instead; emitting here too would double the persona.
                        if (IsBlank(persona.Description) || persona.Position != 0) return "";
                        var prefix = !IsBlank(persona.Name)
                            ? $"[{persona.Name}'s persona: "
                            : "[Persona: ";
                        return prefix + SubstituteMacros(persona.Description) + "]";
                    }
                    case "char_description":
                        return !IsBlank(_character.Description) ? SubstituteMacros(_character.Description) : "";
                    case "char_personality":
                        return !IsBlank(_character.Personality)
                            ? $"{_character.Name}'s personality: {SubstituteMacros(_character.Personality)}"
                            : "";
                    case "scenario":
                    {
                        var scenario = !IsBlank(_character.Scenario)
                            ? $"Scenario: {SubstituteMacros(_character.Scenario)}"
                            : "";
                        return string.Join("\n",
                            new[] { ScenarioAuthorsNote(2), scenario, ScenarioAuthorsNote(0) }
                                .Where(s => !IsBlank(s)));
                    }
                    case "world_info_after":
                        return GetWorldInfoByPosition(1, chatHistory, newMessage);
                    default:
                        return "";
                }
            }

            // Collect all enabled depth-injection blocks (injection_position=1) from anywhere in the order.
            // These are NOT emitted at their order position — they go into the chat history at their depth.
            var depthInjectionItems = promptOrder
                .Where(i => i.Enabled && i.InjectionPosition == 1 && !i.IsMarker)
                .ToList();

            DebugLogger.LogSection("Prompt Order Processing");
            DebugLogger.LogKeyValue("Total order items", promptOrder.Count);
            DebugLogger.LogKeyValue("History pivot index", historyIdx);
            DebugLogger.LogKeyValue("Depth-injection items", depthInjectionItems.Count);
            foreach (var d in depthInjectionItems)
                DebugLogger.Log($"  [depth-inject] {d.Id} ({d.CustomLabel ?? ""}) depth={d.InjectionDepth} role={d.Role}");

            // Walk pre-history blocks in order, emitting each at its correct position.
            foreach (var item in beforeHistory)
            {
                if (!item.Enabled) { DebugLogger.Log($"  [SKIP disabled] {item.Id} ({item.CustomLabel ?? ""})"); continue; }
                if (item.InjectionPosition == 1) { DebugLogger.Log($"  [DEFER depth={item.InjectionDepth}] {item.Id} ({item.CustomLabel ?? ""})"); continue; }
                // LEAN MODE: drop the preset's prose injections — they're baked into the PocketTavern
                // weights. Keep main_prompt (our minimal system) and all marker blocks.
                if (_leanMode && !item.IsMarker && item.Id != "main_prompt")
                {
                    DebugLogger.Log($"  [LEAN skip preset] {item.Id} ({item.CustomLabel ?? ""})");
                    continue;
                }
                // Inject memory block immediately before char_description
                if (item.Id == "char_description" && !IsBlank(_memoryBlock))
                {
                    messages.Add(new PromptMessage("system", "[Memory]\n" + _memoryBlock));
                    DebugLogger.Log($"  [memory] injecting {_memoryBlock.Length} chars before char_description");
                }
                if (item.Id == "char_description" && !IsBlank(_worldBook))
                {
                    messages.Add(new PromptMessage("system", "[Shared World Book]\n" + _worldBook));
                    DebugLogger.Log($"  [worldbook] injecting {_worldBook.Length} chars before char_description");
                }

                if (item.Id == "chat_examples")
                {
                    var examples = ParseMessageExamples(_character.MessageExample);
                    DebugLogger.Log($"  [chat_examples] injecting {examples.Count} example pairs");
                    foreach (var ex in examples)
                        messages.Add(new PromptMessage(ex.Item1 ? "user" : "assistant", SubstituteMacros(ex.Item2)));
                }
                else
                {
                    var content = BlockContent(item);
                    var role = item.IsMarker ? "system" : (item.Role ?? "system");
                    if (!IsBlank(content))
                    {
                        DebugLogger.Log($"  [OK role={role}] {item.Id} ({item.CustomLabel ?? ""}) — {content.Length} chars: {Head(content, 120).Replace('\n', ' ')}");
                        messages.Add(new PromptMessage(role, content));
                    }
                    else
                    {
                        DebugLogger.Log($"  [SKIP blank] {item.Id} ({item.CustomLabel ?? ""})");
                    }
                }
            }

            // Extension prompt injections (after char defs, before chat history)
            foreach (var injection in _extensionInjections)
            {
                if (!IsBlank(injection))
                {
                    DebugLogger.Log($"  [extension] injecting {injection.Length} chars: {Head(injection, 120).Replace('\n', ' ')}");
                    messages.Add(new PromptMessage("system", SubstituteMacros(injection)));
                }
            }

            // Chat history with depth-based injections — includes OAI preset depth-injection blocks
            var historyItem = promptOrder.FirstOrDefault(i => i.Id == "chat_history");
            if (historyItem == null || historyItem.Enabled)
            {
                DebugLogger.Log($"  [chat_history] injecting {chatHistory.Count} messages + {depthInjectionItems.Count} depth-injected blocks");
                foreach (var item in InjectDepthPrompts(chatHistory, depthInjectionItems))
                {
                    if (item is HistoryItem.Message msgItem)
                    {
                        var msg = msgItem.Msg;
                        if (msg.IsUser)
                        {
                            messages.Add(new PromptMessage("user", SubstituteMacros(CleanMessageContent(PromptContent(msg)))));
                        }
                        else
                        {
                            var clean = SubstituteMacros(CleanMessageContent(PromptContent(msg)));
                            var msgContent = (msg.SenderName != null && msg.SenderName != _character.Name)
                                ? $"{msg.SenderName}: {clean}"
                                : clean;
                            messages.Add(new PromptMessage("assistant", msgContent));
                        }
                    }
                    else if (item is HistoryItem.Injection injItem && !IsBlank(injItem.Content))
                    {
                        messages.Add(new PromptMessage(injItem.Role, injItem.Content));
                    }
                }
            }
            else
            {
                DebugLogger.Log("  [SKIP disabled] chat_history");
            }

            // Walk post-history blocks in order (skip depth-injection items)
            foreach (var item in afterHistory)
            {
                if (!item.Enabled) { DebugLogger.Log($"  [SKIP disabled] {item.Id} ({item.CustomLabel ?? ""})"); continue; }
                if (item.InjectionPosition == 1) { DebugLogger.Log($"  [DEFER depth={item.InjectionDepth}] {item.Id} ({item.CustomLabel ?? ""})"); continue; }
                // LEAN MODE: drop post-history preset prose — baked in.
                if (_leanMode && !item.IsMarker && item.Id != "main_prompt")
                {
                    DebugLogger.Log($"  [LEAN skip preset] {item.Id} ({item.CustomLabel ?? ""})");
                    continue;
                }

                var content = BlockContent(item);
                var role = item.IsMarker ? "system" : (item.Role ?? "system");
                if (!IsBlank(content))
                {
                    DebugLogger.Log($"  [OK role={role}] {item.Id} ({item.CustomLabel ?? ""}) — {content.Length} chars: {Head(content, 120).Replace('\n', ' ')}");
                    messages.Add(new PromptMessage(role, content));
                }
                else
                {
                    DebugLogger.Log($"  [SKIP blank] {item.Id} ({item.CustomLabel ?? ""})");
                }
            }

            // New user message always last
            messages.Add(new PromptMessage("user", SubstituteMacros(newMessage)));

            // Normalize: merge consecutive same-role messages and ensure proper alternation.
            var normalized = NormalizeForChatApi(messages);

            DebugLogger.LogSection("Chat Completion Messages Summary");
            DebugLogger.LogKeyValue("Total messages (raw)", messages.Count);
            DebugLogger.LogKeyValue("Total messages (normalized)", normalized.Count);
            for (int i = 0; i < normalized.Count; i++)
            {
                var m = normalized[i];
                DebugLogger.Log($"  [msg {i}] role={m.Role} len={(m.Content ?? "").Length}: {Head(m.Content, 200).Replace('\n', ' ')}");
            }

            return normalized;
        }

        /// <summary>
        /// Normalize a chat completion message list to satisfy API requirements:
        /// 1. Merge adjacent user+user or assistant+assistant messages (joined with a blank line).
        ///    System messages stay as separate entries, like SillyTavern.
        /// 2. Ensure the first non-system message is user — if it's assistant, insert a
        ///    "[Start a new chat]" user placeholder.
        /// </summary>
        private List<PromptMessage> NormalizeForChatApi(List<PromptMessage> messages)
        {
            if (messages.Count == 0) return messages;

            var merged = new List<PromptMessage>();
            foreach (var msg in messages)
            {
                var last = merged.Count > 0 ? merged[merged.Count - 1] : null;
                if (last != null && last.Role == msg.Role && msg.Role != "system")
                    merged[merged.Count - 1] = new PromptMessage(last.Role, last.Content + "\n\n" + msg.Content);
                else
                    merged.Add(msg);
            }

            var firstNonSystem = merged.FindIndex(m => m.Role != "system");
            if (firstNonSystem >= 0 && merged[firstNonSystem].Role == "assistant")
                merged.Insert(firstNonSystem, new PromptMessage("user", "[Start a new chat]"));

            return merged;
        }

        /// <summary>Build prompt with instruct mode formatting.</summary>
        private string BuildInstructPrompt(List<ChatMessage> chatHistory, string newMessage)
        {
            var template = _instructTemplate;
            var sb = new StringBuilder();

            // === SYSTEM PROMPT + STORY STRING ===
            var storyString = BuildStoryString();
            if (!IsBlank(storyString) || !IsBlank(_systemPrompt))
            {
                if (!IsBlank(template.SystemSequence))
                    sb.Append(template.SystemSequence);
                if (!IsBlank(_systemPrompt))
                {
                    sb.Append(SubstituteMacros(_systemPrompt));
                    sb.Append("\n\n");
                }
                if (!IsBlank(storyString))
                    sb.Append(storyString);
                if (!IsBlank(template.SystemSuffix))
                    sb.Append(template.SystemSuffix);
                else if (!IsBlank(template.StopSequence))
                    sb.Append(template.StopSequence);
                sb.Append("\n");
            }

            // === EXTENSION PROMPT INJECTIONS ===
            foreach (var injection in _extensionInjections)
            {
                if (!IsBlank(injection))
                    sb.Append(WrapAsSystem(SubstituteMacros(injection), template));
            }

            // === MESSAGE EXAMPLES ===
            var examples = BuildMessageExamples();
            if (!IsBlank(examples))
                sb.Append(examples);

            // === WORLD INFO (position: before character) ===
            var worldInfoBefore = GetWorldInfoByPosition(0, chatHistory, newMessage);
            if (!IsBlank(worldInfoBefore))
                sb.Append(WrapAsSystem(worldInfoBefore, template));

            // === CHAT HISTORY with depth-based injections ===
            var historyWithInjections = InjectDepthPrompts(chatHistory);
            var isFirstAssistant = true;

            foreach (var item in historyWithInjections)
            {
                if (item is HistoryItem.Message msgItem)
                {
                    var msg = msgItem.Msg;
                    if (msg.IsUser)
                    {
                        sb.Append(template.InputSequence);
                        sb.Append(SubstituteMacros(PromptContent(msg)));
                        AppendSuffix(sb, template, isUser: true);
                        sb.Append("\n");
                    }
                    else
                    {
                        var outputSeq = (isFirstAssistant && !IsBlank(template.FirstOutputSequence))
                            ? template.FirstOutputSequence
                            : template.OutputSequence;
                        sb.Append(outputSeq);
                        // In group context, prefix with sender name if different from current character
                        if (msg.SenderName != null && msg.SenderName != _character.Name)
                            sb.Append($"{msg.SenderName}: ");
                        sb.Append(SubstituteMacros(CleanMessageContent(PromptContent(msg))));
                        AppendSuffix(sb, template, isUser: false);
                        sb.Append("\n");
                        isFirstAssistant = false;
                    }
                }
                else if (item is HistoryItem.Injection injItem)
                {
                    sb.Append(WrapAsSystem(injItem.Content, template));
                }
            }

            // === WORLD INFO (position: after character) ===
            var worldInfoAfter = GetWorldInfoByPosition(1, chatHistory, newMessage);
            if (!IsBlank(worldInfoAfter))
                sb.Append(WrapAsSystem(worldInfoAfter, template));

            // === NEW USER MESSAGE ===
            sb.Append(template.InputSequence);
            sb.Append(SubstituteMacros(newMessage));
            AppendSuffix(sb, template, isUser: true);
            sb.Append("\n");

            // === POST-HISTORY INSTRUCTIONS (system message before the assistant turn) ===
            var phi = new StringBuilder();
            if (!IsBlank(_character.PostHistoryInstructions))
                phi.Append(SubstituteMacros(_character.PostHistoryInstructions));
            if (_noSpeakConstraint != null)
            {
                if (!IsBlank(phi.ToString())) phi.Append("\n\n");
                phi.Append(SubstituteMacros(_noSpeakConstraint));
            }
            var phiText = phi.ToString();
            if (!IsBlank(phiText))
                sb.Append(WrapAsSystem(phiText, template));

            // === START ASSISTANT RESPONSE ===
            var lastOutputSeq = !IsBlank(template.LastOutputSequence)
                ? template.LastOutputSequence
                : template.OutputSequence;
            sb.Append(lastOutputSeq);

            return sb.ToString();
        }

        /// <summary>Build a simple prompt without instruct formatting.</summary>
        private string BuildSimplePrompt(List<ChatMessage> chatHistory, string newMessage)
        {
            var sb = new StringBuilder();

            var storyString = BuildStoryString();
            if (!IsBlank(storyString))
            {
                sb.Append(storyString);
                sb.Append("\n\n");
            }

            foreach (var injection in _extensionInjections)
            {
                if (!IsBlank(injection))
                    sb.Append($"[{SubstituteMacros(injection)}]\n");
            }

            if (!IsBlank(_character.MessageExample))
            {
                sb.Append(SubstituteMacros(_character.MessageExample));
                sb.Append("\n\n");
            }

            foreach (var item in InjectDepthPrompts(chatHistory))
            {
                if (item is HistoryItem.Message msgItem)
                {
                    var msg = msgItem.Msg;
                    var name = msg.SenderName ?? (msg.IsUser ? _userName : _character.Name);
                    sb.Append($"{name}: {SubstituteMacros(CleanMessageContent(PromptContent(msg)))}\n");
                }
                else if (item is HistoryItem.Injection injItem)
                {
                    sb.Append($"[{injItem.Content}]\n");
                }
            }

            sb.Append($"{_userName}: {SubstituteMacros(newMessage)}\n");
            if (_noSpeakConstraint != null)
                sb.Append($"[{SubstituteMacros(_noSpeakConstraint)}]\n");
            sb.Append($"{_character.Name}:");

            return sb.ToString();
        }

        /// <summary>
        /// Build the story string (memory, world book, character description, personality, scenario).
        /// Includes the user persona if its position is In Prompt (0).
        /// </summary>
        private string BuildStoryString()
        {
            var parts = new List<string>();
            var persona = _chatContext.UserPersona;

            // Memory block injected before character content
            if (!IsBlank(_memoryBlock))
                parts.Add("[Memory]\n" + _memoryBlock);
            if (!IsBlank(_worldBook))
                parts.Add("[Shared World Book]\n" + _worldBook);

            if (!IsBlank(_character.Description))
                parts.Add(SubstituteMacros(_character.Description));
            if (!IsBlank(_character.Personality))
                parts.Add($"{_character.Name}'s personality: {SubstituteMacros(_character.Personality)}");

            // Scenario (with scenario-relative Author's Note before/after when configured)
            var anBefore = ScenarioAuthorsNote(2);
            if (!IsBlank(anBefore)) parts.Add(anBefore);
            if (!IsBlank(_character.Scenario))
                parts.Add($"Scenario: {SubstituteMacros(_character.Scenario)}");
            var anAfter = ScenarioAuthorsNote(0);
            if (!IsBlank(anAfter)) parts.Add(anAfter);

            // User persona (position 0 = in prompt)
            if (persona.Position == 0 && !IsBlank(persona.Description))
                parts.Add($"[{persona.Name}'s persona: {SubstituteMacros(persona.Description)}]");

            return string.Join("\n\n", parts);
        }

        /// <summary>Build formatted message examples.</summary>
        private string BuildMessageExamples()
        {
            var examples = _character.MessageExample;
            if (IsBlank(examples)) return "";

            var template = _instructTemplate;
            if (template == null)
                return SubstituteMacros(examples) + "\n";

            var parsedExamples = ParseMessageExamples(examples);
            if (parsedExamples.Count == 0) return "";

            var sb = new StringBuilder();
            foreach (var ex in parsedExamples)
            {
                var isUser = ex.Item1; var content = ex.Item2;
                if (isUser)
                {
                    sb.Append(template.InputSequence);
                    sb.Append(SubstituteMacros(content));
                    AppendSuffix(sb, template, isUser: true);
                    sb.Append("\n");
                }
                else
                {
                    sb.Append(template.OutputSequence);
                    sb.Append(SubstituteMacros(content));
                    AppendSuffix(sb, template, isUser: false);
                    sb.Append("\n");
                }
            }
            return sb.ToString();
        }

        /// <summary>Parse message examples from ST format: &lt;START&gt;\n{{user}}: msg\n{{char}}: msg</summary>
        private List<Tuple<bool, string>> ParseMessageExamples(string examples)
        {
            var result = new List<Tuple<bool, string>>();
            if (IsBlank(examples)) return result;

            var lines = examples.Split('\n');
            bool? currentIsUser = null;
            var currentContent = new StringBuilder();

            foreach (var line in lines)
            {
                var trimmed = line.Trim();
                if (string.Equals(trimmed, "<START>", StringComparison.OrdinalIgnoreCase)) continue;

                var userMatch = trimmed.StartsWith("{{user}}:", StringComparison.OrdinalIgnoreCase)
                             || trimmed.StartsWith(_userName + ":", StringComparison.OrdinalIgnoreCase);
                var charMatch = trimmed.StartsWith("{{char}}:", StringComparison.OrdinalIgnoreCase)
                             || trimmed.StartsWith(_character.Name + ":", StringComparison.OrdinalIgnoreCase);

                if (userMatch)
                {
                    if (currentIsUser.HasValue && !IsBlank(currentContent.ToString()))
                        result.Add(Tuple.Create(currentIsUser.Value, currentContent.ToString().Trim()));
                    currentIsUser = true;
                    currentContent = new StringBuilder(trimmed.Substring(trimmed.IndexOf(':') + 1).Trim());
                }
                else if (charMatch)
                {
                    if (currentIsUser.HasValue && !IsBlank(currentContent.ToString()))
                        result.Add(Tuple.Create(currentIsUser.Value, currentContent.ToString().Trim()));
                    currentIsUser = false;
                    currentContent = new StringBuilder(trimmed.Substring(trimmed.IndexOf(':') + 1).Trim());
                }
                else if (currentIsUser.HasValue)
                {
                    currentContent.Append("\n").Append(trimmed);
                }
            }

            if (currentIsUser.HasValue && !IsBlank(currentContent.ToString()))
                result.Add(Tuple.Create(currentIsUser.Value, currentContent.ToString().Trim()));

            return result;
        }

        /// <summary>AN interval: due when interval &lt;= 1, else every Nth user message (counting the one being sent).</summary>
        private bool AuthorsNoteDue()
        {
            var interval = _chatContext.AuthorsNote.Interval;
            return interval <= 1 || (_buildHistory.Count(m => m.IsUser) + 1) % interval == 0;
        }

        /// <summary>
        /// Chat/global Author's Note text when configured for a scenario-relative position
        /// (0 = after scenario, 2 = before scenario) and due this message. Card depth prompts
        /// never come through here — they are always depth-injected.
        /// </summary>
        private string ScenarioAuthorsNote(int wantedPosition)
        {
            var an = _chatContext.AuthorsNote;
            if (!IsBlank(_character.DepthPrompt)) return "";
            if (IsBlank(an.Content) || an.Position != wantedPosition) return "";
            if (!AuthorsNoteDue()) return "";
            return SubstituteMacros(an.Content);
        }

        private static string RoleString(int role)
        {
            switch (role)
            {
                case 1: return "user";
                case 2: return "assistant";
                default: return "system";
            }
        }

        private string PersonaRoleString() => RoleString(_chatContext.UserPersona.Role);

        /// <summary>
        /// Inject Author's Note, User Persona, World Info, and OAI preset depth-injection blocks
        /// at correct depths in chat history.
        /// </summary>
        /// <param name="extraDepthInjections">OAI preset blocks with injection_position=1. Each is
        /// injected at its injection_depth from the bottom of the chat history (0 = after the last message).</param>
        private List<HistoryItem> InjectDepthPrompts(
            List<ChatMessage> chatHistory,
            List<OaiPromptOrderItem> extraDepthInjections = null)
        {
            if (extraDepthInjections == null) extraDepthInjections = new List<OaiPromptOrderItem>();

            var result = new List<HistoryItem>();
            var reversedHistory = Enumerable.Reverse(chatHistory).ToList();
            var historySize = chatHistory.Count;

            // Author's Note settings. The chat/global note only depth-injects when its
            // position is in-chat (1) and its interval says it's due; positions 0/2 are
            // emitted next to the scenario block instead. Card depth prompts always inject.
            var authorsNote = _chatContext.AuthorsNote;
            var hasCardDepthPrompt = !IsBlank(_character.DepthPrompt);
            var chatNoteEligible = authorsNote.Position == 1 && AuthorsNoteDue();
            var depthPrompt = hasCardDepthPrompt
                ? _character.DepthPrompt
                : (chatNoteEligible ? (authorsNote.Content ?? "") : "");
            var depthPromptDepth = hasCardDepthPrompt ? _character.DepthPromptDepth : authorsNote.Depth;
            // Role follows whichever source supplied the note (chat AN role is an int enum)
            var depthPromptRole = hasCardDepthPrompt
                ? (IsBlank(_character.DepthPromptRole) ? "system" : _character.DepthPromptRole)
                : RoleString(authorsNote.Role);

            DebugLogger.LogSection("Author's Note / Depth Prompt");
            DebugLogger.LogKeyValue("Character depthPrompt", Head(_character.DepthPrompt, 100).IfBlank("(empty)"));
            DebugLogger.LogKeyValue("Character depthPromptDepth", _character.DepthPromptDepth);
            DebugLogger.LogKeyValue("Chat authorsNote.content", Head(authorsNote.Content, 100).IfBlank("(empty)"));
            DebugLogger.LogKeyValue("Chat authorsNote.depth", authorsNote.Depth);
            DebugLogger.LogKeyValue("Using depthPrompt", Head(depthPrompt, 100).IfBlank("(empty)"));
            DebugLogger.LogKeyValue("Using depthPromptDepth", depthPromptDepth);
            DebugLogger.LogKeyValue("History size", historySize);

            // User persona settings
            var persona = _chatContext.UserPersona;
            var personaContent = !IsBlank(persona.Description)
                ? $"[{persona.Name}'s persona: {SubstituteMacros(persona.Description)}]"
                : "";

            // Adds the Author's Note, with the persona above or below it when so configured.
            void AddNoteWithPersona()
            {
                switch (persona.Position)
                {
                    case 2: // Top of AN — persona before the note
                        if (!IsBlank(personaContent))
                            result.Add(new HistoryItem.Injection(personaContent, PersonaRoleString()));
                        result.Add(new HistoryItem.Injection(SubstituteMacros(depthPrompt), depthPromptRole));
                        break;
                    case 3: // Bottom of AN — persona after the note
                        result.Add(new HistoryItem.Injection(SubstituteMacros(depthPrompt), depthPromptRole));
                        if (!IsBlank(personaContent))
                            result.Add(new HistoryItem.Injection(personaContent, PersonaRoleString()));
                        break;
                    default:
                        result.Add(new HistoryItem.Injection(SubstituteMacros(depthPrompt), depthPromptRole));
                        break;
                }
            }

            // Depth 0: inject at the very end (bottom of history, right before the new message).
            // Added to result FIRST, so after the final reverse it appears at the END.
            if (depthPromptDepth == 0 && !IsBlank(depthPrompt))
            {
                DebugLogger.Log("Injecting Author's Note at depth 0 (end of history)");
                AddNoteWithPersona();
            }

            // OAI preset blocks at depth 0. Added in REVERSED prompt order so that after the
            // final reverse they appear in the correct order.
            foreach (var item in Enumerable.Reverse(extraDepthInjections.Where(i => i.InjectionDepth == 0)))
            {
                var content = SubstituteMacros(item.Content ?? "").Trim();
                if (!IsBlank(content))
                {
                    DebugLogger.Log($"Injecting OAI block '{item.CustomLabel ?? item.Id}' at depth 0 (role={item.Role})");
                    result.Add(new HistoryItem.Injection(content, item.Role ?? "system"));
                }
            }

            // World Info by depth
            var worldInfoByDepth = GetWorldInfoByDepth(chatHistory);

            // World Info entries with depth > chat history size go to the top of the history
            var overflowWorldInfo = string.Join("\n",
                worldInfoByDepth.Where(kv => kv.Key > historySize).Select(kv => kv.Value));

            for (int index = 0; index < reversedHistory.Count; index++)
            {
                var message = reversedHistory[index];
                var depth = index + 1; // 1-indexed depth from bottom

                if (worldInfoByDepth.TryGetValue(depth, out var wiContent))
                    result.Add(new HistoryItem.Injection(SubstituteMacros(wiContent)));

                foreach (var item in Enumerable.Reverse(extraDepthInjections.Where(i => i.InjectionDepth == depth)))
                {
                    var content = SubstituteMacros(item.Content ?? "").Trim();
                    if (!IsBlank(content))
                    {
                        DebugLogger.Log($"Injecting OAI block '{item.CustomLabel ?? item.Id}' at depth {depth} (role={item.Role})");
                        result.Add(new HistoryItem.Injection(content, item.Role ?? "system"));
                    }
                }

                // Author's Note / Depth Prompt at its depth
                if (depth == depthPromptDepth && !IsBlank(depthPrompt))
                    AddNoteWithPersona();

                // Persona at depth if its position is In Chat (1)
                if (persona.Position == 1 && depth == persona.Depth && !IsBlank(personaContent))
                    result.Add(new HistoryItem.Injection(personaContent, PersonaRoleString()));

                result.Add(new HistoryItem.Message(message));
            }

            // Overflow World Info at the beginning (top of chat history)
            if (!IsBlank(overflowWorldInfo))
                result.Add(new HistoryItem.Injection(SubstituteMacros(overflowWorldInfo)));

            // Author's Note at the beginning if its depth exceeds the history size
            if (depthPromptDepth > historySize && !IsBlank(depthPrompt))
                result.Add(new HistoryItem.Injection(SubstituteMacros(depthPrompt), depthPromptRole));

            // OAI preset blocks whose depth exceeds the history size (top of history)
            foreach (var item in Enumerable.Reverse(extraDepthInjections.Where(i => i.InjectionDepth > historySize)))
            {
                var content = SubstituteMacros(item.Content ?? "").Trim();
                if (!IsBlank(content))
                {
                    DebugLogger.Log($"Injecting OAI block '{item.CustomLabel ?? item.Id}' at top (depth {item.InjectionDepth} > history {historySize}, role={item.Role})");
                    result.Add(new HistoryItem.Injection(content, item.Role ?? "system"));
                }
            }

            result.Reverse();
            return result;
        }

        /// <summary>Get World Info entries that should be injected at specific depths.</summary>
        private Dictionary<int, string> GetWorldInfoByDepth(List<ChatMessage> chatHistory)
        {
            var result = new Dictionary<int, string>();
            // Include the new user message in the scan — otherwise entries whose keyword
            // only appears in the message being sent never inject via the depth path.
            var triggered = ScanWorldInfo(chatHistory, _buildNewMessage);
            var depthEntries = triggered.Where(e => e.Depth > 0).ToList();

            DebugLogger.LogSection("World Info By Depth");
            DebugLogger.LogKeyValue("Entries with depth > 0", depthEntries.Count);
            DebugLogger.LogKeyValue("Chat history size", chatHistory.Count);

            foreach (var group in depthEntries.GroupBy(e => e.Depth))
            {
                DebugLogger.Log($"  Depth {group.Key}: {group.Count()} entries ({string.Join(", ", group.Select(e => e.Comment))})");
                result[group.Key] = string.Join("\n", group.Select(e => e.Content));
            }
            return result;
        }

        /// <summary>Get World Info entries by position (0 = before char, 1 = after char).</summary>
        private string GetWorldInfoByPosition(int position, List<ChatMessage> chatHistory, string newMessage)
        {
            var triggered = ScanWorldInfo(chatHistory, newMessage);
            var positionEntries = triggered.Where(e => e.Position == position && e.Depth == 0).ToList();

            DebugLogger.LogSection($"World Info By Position {position}");
            DebugLogger.LogKeyValue("Total triggered", triggered.Count);
            DebugLogger.LogKeyValue($"With position={position} and depth=0", positionEntries.Count);
            foreach (var entry in positionEntries)
                DebugLogger.Log($"  - {entry.Comment}: {Head(entry.Content, 50)}...");

            return string.Join("\n", positionEntries.OrderBy(e => e.Order).Select(e => SubstituteMacros(e.Content)));
        }

        /// <summary>
        /// Scan chat history for World Info keyword triggers.
        /// Supports probability, regex keys, per-entry scan depth, and recursive scanning.
        /// </summary>
        private List<WorldInfoEntry> ScanWorldInfo(List<ChatMessage> chatHistory, string newMessage = "")
        {
            var allEntries = (_chatContext.WorldInfoEntries ?? new List<WorldInfoEntry>()).Where(e => e.Enabled).ToList();
            if (allEntries.Count == 0)
            {
                DebugLogger.Log("PromptBuilder: No enabled World Info entries to scan");
                return new List<WorldInfoEntry>();
            }

            var settings = _chatContext.WorldInfoSettings ?? new WorldInfoSettings();
            var defaultScanDepth = settings.Depth;

            // Base scan text per depth (recent messages + character context).
            // Entries may override the global scan depth via entry.ScanDepth.
            var baseTexts = new Dictionary<int, string>();
            string BaseTextFor(int depth)
            {
                if (baseTexts.TryGetValue(depth, out var cached)) return cached;
                var sb = new StringBuilder();
                sb.Append(newMessage);
                sb.Append(" ");
                var take = Math.Max(0, depth);
                foreach (var msg in chatHistory.Skip(Math.Max(0, chatHistory.Count - take)))
                {
                    sb.Append(PromptContent(msg));
                    sb.Append(" ");
                }
                sb.Append(_character.Description);
                sb.Append(" ");
                sb.Append(_character.Scenario);
                var text = sb.ToString();
                baseTexts[depth] = text;
                return text;
            }

            DebugLogger.LogSection("PromptBuilder - World Info Scan");
            DebugLogger.LogKeyValue("Scan depth (global)", defaultScanDepth);
            DebugLogger.LogKeyValue("Recursive", settings.Recursive);

            // Run scan pass(es); recursive adds triggered content to the next pass
            var triggered = new List<WorldInfoEntry>();
            var remainingEntries = new List<WorldInfoEntry>(allEntries);
            var recursiveExtra = "";
            var passes = 0;
            List<WorldInfoEntry> passTriggered;

            do
            {
                passTriggered = new List<WorldInfoEntry>();
                var stillRemaining = new List<WorldInfoEntry>();

                // Group by effective scan depth so each group's text is built and lowercased once
                foreach (var group in remainingEntries.GroupBy(e => e.ScanDepth ?? defaultScanDepth))
                {
                    var scanText = BaseTextFor(group.Key) + recursiveExtra;
                    var scanLower = scanText.ToLowerInvariant();
                    foreach (var entry in group)
                    {
                        if (MatchesWorldInfoEntry(entry, scanText, scanLower))
                            passTriggered.Add(entry);
                        else
                            stillRemaining.Add(entry);
                    }
                }

                triggered.AddRange(passTriggered);
                remainingEntries.Clear();
                remainingEntries.AddRange(stillRemaining);
                passes++;

                // Recursive mode: add triggered content to the scan text and repeat
                if (settings.Recursive && passTriggered.Count > 0)
                {
                    recursiveExtra += " " + string.Join(" ", passTriggered.Select(e => e.Content));
                    DebugLogger.Log($"  Recursive pass {passes} triggered {passTriggered.Count} entries");
                }
            }
            while (settings.Recursive && passTriggered.Count > 0 && remainingEntries.Count > 0);

            // Token budget: sort by order, drop lowest priority entries if over the cap
            var budgeted = ApplyTokenBudget(triggered, settings);

            DebugLogger.LogSection("World Info Triggered Entries");
            DebugLogger.LogKeyValue("Total triggered", budgeted.Count);
            foreach (var entry in budgeted)
                DebugLogger.Log($"  - {entry.Comment}: position={entry.Position}, depth={entry.Depth}, content={Head(entry.Content, 50)}...");

            return budgeted;
        }

        /// <summary>Returns true if the entry's keys match the given scan text.</summary>
        private bool MatchesWorldInfoEntry(WorldInfoEntry entry, string scanText, string scanLower)
        {
            // Constant entries are always included
            if (entry.Constant)
            {
                DebugLogger.Log($"  Entry '{entry.Comment}' is CONSTANT - always included");
                return true;
            }

            // Probability check (skip if the random roll fails)
            if (entry.Probability < 100)
            {
                int roll;
                lock (_rng) roll = _rng.Next(100);
                if (roll >= entry.Probability)
                {
                    DebugLogger.Log($"  Entry '{entry.Comment}' failed probability check ({roll} >= {entry.Probability})");
                    return false;
                }
            }

            // Primary keys
            var primaryMatch = (entry.Keys ?? new List<string>()).Any(key =>
            {
                if (IsBlank(key)) return false;
                var matches = KeyMatchesText(key, scanText, scanLower, entry.CaseSensitive, entry.MatchWholeWords);
                if (matches) DebugLogger.Log($"  Entry '{entry.Comment}' matched key '{key}'");
                return matches;
            });

            if (!primaryMatch) return false;

            // If selective, also require at least one secondary key match
            if (entry.Selective && entry.SecondaryKeys != null && entry.SecondaryKeys.Count > 0)
            {
                var secondaryMatch = entry.SecondaryKeys.Any(key =>
                {
                    if (IsBlank(key)) return false;
                    return KeyMatchesText(key, scanText, scanLower, entry.CaseSensitive, false);
                });
                if (!secondaryMatch)
                    DebugLogger.Log($"  Entry '{entry.Comment}' - primary matched but secondary keys NOT matched");
                return secondaryMatch;
            }

            return true;
        }

        /// <summary>Match a single key against scan text; supports /regex/flags syntax.</summary>
        private bool KeyMatchesText(string key, string scanText, string scanLower, bool caseSensitive, bool wholeWords)
        {
            // Regex key: /pattern/ or /pattern/i
            if (key.StartsWith("/") && key.Length > 2)
            {
                var lastSlash = key.LastIndexOf('/');
                if (lastSlash > 0)
                {
                    var pattern = key.Substring(1, lastSlash - 1);
                    var flags = key.Substring(lastSlash + 1);
                    var regexOpts = flags.Contains("i") ? RegexOptions.IgnoreCase : RegexOptions.None;
                    return SafeIsMatch(scanText, pattern, regexOpts);
                }
            }

            // Literal key
            var escapedKey = Regex.Escape(key);
            var regexPattern = wholeWords ? $@"\b{escapedKey}\b" : escapedKey;
            var matchOpts = caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase;
            return SafeIsMatch(caseSensitive ? scanText : scanLower, regexPattern, matchOpts);
        }

        /// <summary>Enforce the token budget: drop lowest-priority entries if total content exceeds the cap.</summary>
        private List<WorldInfoEntry> ApplyTokenBudget(List<WorldInfoEntry> entries, WorldInfoSettings settings)
        {
            if (settings.BudgetCap <= 0) return entries;

            // Sort by order (ascending = higher priority), accumulate until the budget is exceeded
            var sorted = entries.OrderBy(e => e.Order).ToList();
            var result = new List<WorldInfoEntry>();
            var tokenCount = 0;

            foreach (var entry in sorted)
            {
                var entryTokens = EstimatePromptTokens(entry.Content);
                if (tokenCount + entryTokens > settings.BudgetCap)
                {
                    DebugLogger.Log($"  WI budget cap ({settings.BudgetCap}) reached at '{entry.Comment}' — skipping");
                    continue;
                }
                result.Add(entry);
                tokenCount += entryTokens;
            }

            if (result.Count < entries.Count)
                DebugLogger.Log($"  Token budget dropped {entries.Count - result.Count} entries");
            return result;
        }

        /// <summary>Wrap content as a system message in instruct format.</summary>
        private string WrapAsSystem(string content, InstructTemplate template)
        {
            if (IsBlank(content)) return "";
            var sb = new StringBuilder();
            if (!IsBlank(template.SystemSequence))
                sb.Append(template.SystemSequence);
            sb.Append(content);
            if (!IsBlank(template.SystemSuffix))
                sb.Append(template.SystemSuffix);
            else if (!IsBlank(template.StopSequence))
                sb.Append(template.StopSequence);
            sb.Append("\n");
            return sb.ToString();
        }

        /// <summary>Append the appropriate suffix to a message.</summary>
        private void AppendSuffix(StringBuilder sb, InstructTemplate template, bool isUser)
        {
            var suffix = isUser ? template.InputSuffix : template.OutputSuffix;
            if (!IsBlank(suffix))
                sb.Append(suffix);
            else if (!IsBlank(template.StopSequence))
                sb.Append(template.StopSequence);
        }

        /// <summary>
        /// Raw (unfiltered) content for a message, falling back to the display content.
        /// Output filters strip extension metadata tags from Content for display, but the
        /// LLM needs to see those tags in history so it keeps generating them.
        /// </summary>
        private static string PromptContent(ChatMessage msg) =>
            msg.RawContent ?? msg.Content ?? "";

        /// <summary>
        /// Strip ST-specific hidden annotations ([](#'...') and [](#"...")) from message content
        /// before sending to the LLM, and normalize \r\n to \n.
        /// </summary>
        private string CleanMessageContent(string text)
        {
            return SafeReplace(text ?? "", @"\[\]\(#['""][^'""]*['""]\)", "", RegexOptions.None)
                .Replace("\r\n", "\n")
                .Trim();
        }

        /// <summary>Strip only the ST comment macros {{// ... }} without other substitutions.</summary>
        private static string StripCommentMacros(string text) =>
            SafeReplace(text ?? "", @"\{\{//.*?\}\}", "", RegexOptions.Singleline);

        /// <summary>
        /// Substitute macros like {{char}}, {{user}}, {{random:a,b,c}}, etc.
        /// Reads _buildHistory and _buildNewMessage for message-context macros.
        /// </summary>
        private string SubstituteMacros(string text)
        {
            if (IsBlank(text)) return text;

            var history = _buildHistory ?? new List<ChatMessage>();
            var newMsg = _buildNewMessage ?? "";

            // Strip ST comment macros: {{// anything }} → empty string
            var result = StripCommentMacros(text);

            // {{random::a::b::c}} double-colon format
            result = SafeReplace(result, @"\{\{random::(.*?)\}\}", match =>
            {
                var opts = match.Groups[1].Value.Split(new[] { "::" }, StringSplitOptions.None)
                    .Select(o => o.Trim())
                    .Where(o => o.Length > 0)
                    .ToArray();
                return opts.Length == 0 ? "" : opts[NextRandom(opts.Length)];
            }, RegexOptions.IgnoreCase);

            // {{random:a,b,c,...}} comma format
            result = SafeReplace(result, @"\{\{random:(.*?)\}\}", match =>
            {
                var opts = match.Groups[1].Value.Split(',')
                    .Select(o => o.Trim())
                    .Where(o => o.Length > 0)
                    .ToArray();
                return opts.Length == 0 ? "" : opts[NextRandom(opts.Length)];
            }, RegexOptions.IgnoreCase);

            // {{roll::NdN}} and {{roll:NdN}} — both colon counts
            result = SafeReplace(result, @"\{\{roll::?(\d+)d(\d+)\}\}", match =>
            {
                int dice = int.TryParse(match.Groups[1].Value, out var d) ? Clamp(d, 1, 100) : 1;
                int sides = int.TryParse(match.Groups[2].Value, out var s) ? Clamp(s, 1, 1000) : 6;
                int total = 0;
                for (int i = 0; i < dice; i++) total += NextRandom(sides) + 1;
                return total.ToString();
            }, RegexOptions.IgnoreCase);

            // {{newline::N}} then {{newline}}
            result = SafeReplace(result, @"\{\{newline::(\d+)\}\}", match =>
            {
                int n = int.TryParse(match.Groups[1].Value, out var v) ? Clamp(v, 1, 20) : 1;
                return new string('\n', n);
            }, RegexOptions.IgnoreCase);
            result = ReplaceMacro(result, "{{newline}}", "\n");

            // {{space::N}} then {{space}}
            result = SafeReplace(result, @"\{\{space::(\d+)\}\}", match =>
            {
                int n = int.TryParse(match.Groups[1].Value, out var v) ? Clamp(v, 1, 100) : 1;
                return new string(' ', n);
            }, RegexOptions.IgnoreCase);
            result = ReplaceMacro(result, "{{space}}", " ");

            // {{noop}} → empty
            result = ReplaceMacro(result, "{{noop}}", "");

            // Time / date macros
            var now = DateTimeOffset.Now;
            var isoTime = now.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            var isoDate = now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            result = ReplaceMacro(result, "{{isotime}}", isoTime);
            result = ReplaceMacro(result, "{{isodate}}", isoDate);
            result = ReplaceMacro(result, "{{time}}", isoTime);
            result = ReplaceMacro(result, "{{date}}", isoDate);
            result = ReplaceMacro(result, "{{weekday}}", now.DayOfWeek.ToString());

            // {{time_UTC±N}} and {{time::UTC±N}}
            result = SafeReplace(result, @"\{\{time(?:::|_)UTC([+-]\d+)\}\}", match =>
            {
                if (!int.TryParse(match.Groups[1].Value, out int offsetHours)) offsetHours = 0;
                if (offsetHours < -18 || offsetHours > 18) offsetHours = 0;
                return now.ToOffset(TimeSpan.FromHours(offsetHours))
                    .ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            }, RegexOptions.IgnoreCase);

            // {{idle_duration}} / {{idleDuration}}
            string idleDuration;
            if (history.Count == 0)
            {
                idleDuration = "just now";
            }
            else
            {
                var lastTs = history[history.Count - 1].Timestamp;
                var secs = (long)(DateTimeOffset.Now - lastTs).TotalSeconds;
                if (secs < 60)
                    idleDuration = "just now";
                else if (secs < 3600)
                    idleDuration = $"{secs / 60} minute{(secs / 60 == 1 ? "" : "s")} ago";
                else if (secs < 86400)
                    idleDuration = $"{secs / 3600} hour{(secs / 3600 == 1 ? "" : "s")} ago";
                else
                    idleDuration = $"{secs / 86400} day{(secs / 86400 == 1 ? "" : "s")} ago";
            }
            result = ReplaceMacro(result, "{{idle_duration}}", idleDuration);
            result = ReplaceMacro(result, "{{idleDuration}}", idleDuration);

            // Message macros — require history
            var lastMsg = history.Count > 0 ? history[history.Count - 1] : null;
            var lastUserMsg = history.LastOrDefault(m => m.IsUser);
            var lastCharMsg = history.LastOrDefault(m => !m.IsUser && !m.IsNarrator);
            result = ReplaceMacro(result, "{{lastMessage}}", lastMsg?.Content ?? "");
            result = ReplaceMacro(result, "{{lastUserMessage}}", lastUserMsg?.Content ?? "");
            result = ReplaceMacro(result, "{{lastCharMessage}}", lastCharMsg?.Content ?? "");
            result = ReplaceMacro(result, "{{input}}", newMsg);

            // Identity macros
            result = ReplaceMacro(result, "{{char}}", _character.Name);
            result = ReplaceMacro(result, "{{user}}", _userName);
            result = ReplaceMacro(result, "{{charname}}", _character.Name);
            result = ReplaceMacro(result, "{{username}}", _userName);
            // Character card field aliases — Tavo-style names + ST legacy names
            result = ReplaceMacro(result, "{{charDescription}}", _character.Description);
            result = ReplaceMacro(result, "{{description}}", _character.Description);
            result = ReplaceMacro(result, "{{charPersonality}}", _character.Personality);
            result = ReplaceMacro(result, "{{personality}}", _character.Personality);
            result = ReplaceMacro(result, "{{charScenario}}", _character.Scenario);
            result = ReplaceMacro(result, "{{scenario}}", _character.Scenario);
            result = ReplaceMacro(result, "{{charPrompt}}", _character.SystemPrompt);
            result = ReplaceMacro(result, "{{charInstruction}}", _character.PostHistoryInstructions);
            result = ReplaceMacro(result, "{{charJailbreak}}", _character.PostHistoryInstructions);
            result = ReplaceMacro(result, "{{creatorNotes}}", _character.CreatorNotes);
            result = ReplaceMacro(result, "{{charCreatorNotes}}", _character.CreatorNotes);
            result = ReplaceMacro(result, "{{persona}}", _chatContext.UserPersona.Description);
            // Message example macros
            result = ReplaceMacro(result, "{{mesExamples}}", _character.MessageExample);
            result = ReplaceMacro(result, "{{mesExamplesRaw}}", _character.MessageExample);
            result = ReplaceMacro(result, "{{mesexample}}", _character.MessageExample);
            result = ReplaceMacro(result, "{{mes_example}}", _character.MessageExample);
            // Trim whitespace macro
            result = ReplaceMacro(result, "{{trim}}", "");
            // {{original}} — leave blank if not in translation context
            result = ReplaceMacro(result, "{{original}}", "");
            return result;
        }

        // ── Small helpers ─────────────────────────────────────────────────────

        private static bool IsBlank(string s) => string.IsNullOrWhiteSpace(s);

        private static string Head(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length <= max ? s : s.Substring(0, max);
        }

        private static int Clamp(int value, int min, int max) => Math.Max(min, Math.Min(max, value));

        private static int NextRandom(int maxExclusive)
        {
            lock (_rng) return _rng.Next(maxExclusive);
        }

        private static string SafeReplace(string input, string pattern, string replacement, RegexOptions options)
        {
            try { return Regex.Replace(input, pattern, replacement, options, _regexTimeout); }
            catch (RegexMatchTimeoutException) { return input; }
        }

        private static string SafeReplace(string input, string pattern, MatchEvaluator evaluator, RegexOptions options)
        {
            try { return Regex.Replace(input, pattern, evaluator, options, _regexTimeout); }
            catch (RegexMatchTimeoutException) { return input; }
        }

        private static bool SafeIsMatch(string input, string pattern, RegexOptions options)
        {
            // Catches timeouts and invalid user-supplied patterns alike
            try { return Regex.IsMatch(input, pattern, options, _regexTimeout); }
            catch { return false; }
        }

        /// <summary>Case-insensitive string replacement safe for UWP .NET Native.</summary>
        private static string ReplaceMacro(string input, string oldValue, string newValue)
        {
            if (string.IsNullOrEmpty(input) || string.IsNullOrEmpty(oldValue)) return input;
            int index = input.IndexOf(oldValue, StringComparison.OrdinalIgnoreCase);
            if (index < 0) return input;
            var sb = new StringBuilder();
            int startIndex = 0;
            while (index >= 0)
            {
                sb.Append(input, startIndex, index - startIndex);
                sb.Append(newValue);
                startIndex = index + oldValue.Length;
                index = input.IndexOf(oldValue, startIndex, StringComparison.OrdinalIgnoreCase);
            }
            sb.Append(input, startIndex, input.Length - startIndex);
            return sb.ToString();
        }

        /// <summary>Represents an item in the chat history with injections.</summary>
        private abstract class HistoryItem
        {
            public sealed class Message : HistoryItem
            {
                public ChatMessage Msg { get; }
                public Message(ChatMessage msg) { Msg = msg; }
            }

            public sealed class Injection : HistoryItem
            {
                public string Content { get; }
                public string Role { get; }
                public Injection(string content, string role = "system") { Content = content; Role = role; }
            }
        }
    }
}
