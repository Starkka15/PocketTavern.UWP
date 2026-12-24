using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PocketTavern.UWP.Data;
using PocketTavern.UWP.Models;
using PocketTavern.UWP.Services;
using Windows.Storage;
using Windows.UI.Core;

namespace PocketTavern.UWP.ViewModels
{
    /// <summary>Outcome of a /scanlore pass: extracted entries, or an error/empty message.</summary>
    public class ScanloreResult
    {
        public List<string> Entries { get; set; } = new List<string>();
        public string Error { get; set; }
    }

    public class ChatViewModel : ViewModelBase
    {
        /// <summary>Hidden "user" turn used by Continue (Android CONTINUE_PROMPT).</summary>
        private const string ContinuePrompt =
            "(OOC: Please continue the story from where it left off, maintaining the current tone and situation.)";

        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(2000);

        private readonly LlmService _llm = new LlmService();
        private readonly BackgroundStorage _backgroundStorage = new BackgroundStorage();
        private readonly TtsManager _ttsManager = new TtsManager();
        private readonly GenerationKeepAliveService _keepAlive = new GenerationKeepAliveService();

        private enum GenMode { Normal, Continue, Hidden, Swipe }

        // ── State ─────────────────────────────────────────────────────────────

        private string _characterAvatar;
        private Character _character;
        private ObservableCollection<ChatMessage> _messages = new ObservableCollection<ChatMessage>();
        private string _inputText = "";
        private bool _isGenerating = false;
        private string _currentStreamingText = "";
        private string _chatFileName;
        private CancellationTokenSource _generationCts;
        private CancellationTokenSource _imageGenCts;
        private CancellationTokenSource _firstMessageCts;
        private ChatMessage _streamingMessage;
        // What a regenerate took off the end of the chat, so Stop can put it back
        private List<ChatMessage> _pendingRemoved;
        private int _pendingRemovedAt;
        private bool _pendingSwipe;
        // True while a chat is loading: header changes from the sandbox are not copied onto messages
        private bool _suppressHeaderSync;
        private string _extensionStatusText = "";
        /// <summary>Status line an extension set with PT.setStatus(); empty when there is none.</summary>
        public string ExtensionStatusText
        {
            get => _extensionStatusText;
            private set => Set(ref _extensionStatusText, value ?? "");
        }
        private string _currentApiName = "";
        private string _currentModelName = "";
        private string _backgroundPath;
        private int _tokenCount;
        private bool _showTokenCount;
        private bool _showDeleteDialog;
        private bool _showGreetingPicker;
        private ObservableCollection<QuickReplyButton> _quickReplyButtons = new ObservableCollection<QuickReplyButton>();
        private ObservableCollection<string> _availableGreetings = new ObservableCollection<string>();
        private bool _isTtsSpeaking;
        private bool _isTtsEnabled;
        private bool _disposed;

        // Search
        private List<int> _searchResults = new List<int>();
        private int _searchIndex = -1;

        // Auto-continue
        private bool _autoContinueEnabled;
        private int _autoContinueMinLength = 200;
        private int _autoContinueCount;

        // Persona: name used for macros / multi-turn trimming. /persona overrides it for the session.
        private string _currentUserName = "User";
        private string _personaOverrideName;
        private string _personaDescription = "";

        // Serialize concurrent save operations to prevent file-in-use errors
        private readonly SemaphoreSlim _saveLock = new SemaphoreSlim(1, 1);

        // UI thread dispatcher — captured in InitializeAsync; used to marshal callbacks safely
        private CoreDispatcher _dispatcher;

        // Long-term memory
        private string _memoryBlock = "";
        private int _summarizedTurnCount = 0;
        private bool _memorySummarizing;

        // Linked group (shared world book)
        private string _groupId;
        private string _worldBook = "";
        private string _linkedGroupName;
        private bool _hasWorldBook;

        // UI state surfaced to the page
        private string _errorMessage;
        private bool _isImageGenRunning;
        private double _imageGenProgress;
        private string _imageGenStatusText = "";
        private int _contextUsedTokens;
        private bool _showReasoningBubbles = true;
        private bool _needsFirstMessagePrompt;

        // Expression sprite
        private string _currentSpriteName;
        // Matches both ST-style <img src=(name)> and RisuRealm-style <img="name">
        private static readonly Regex _spriteTagRegex =
            new Regex(@"<img\s+src=\(?([^)>\s""]+)\)?>|<img=""([^""]+)"">",
                RegexOptions.IgnoreCase | RegexOptions.Compiled, RegexTimeout);

        // ── Events ────────────────────────────────────────────────────────────

        /// <summary>Raised by /scanlore [N]; the page shows the confirm dialog and calls RunScanloreAsync.</summary>
        public event EventHandler<int> ScanloreRequested;

        // ── Properties ───────────────────────────────────────────────────────

        public string CurrentApiName   { get => _currentApiName;   set => Set(ref _currentApiName,   value); }
        public string CurrentModelName { get => _currentModelName; set => Set(ref _currentModelName, value); }
        public string BackgroundPath   { get => _backgroundPath;   set => Set(ref _backgroundPath,   value); }
        public int    TokenCount       { get => _tokenCount;       set => Set(ref _tokenCount,       value); }
        public bool   ShowTokenCount   { get => _showTokenCount;   set => Set(ref _showTokenCount,   value); }
        public bool   ShowDeleteDialog { get => _showDeleteDialog; set => Set(ref _showDeleteDialog, value); }
        public bool   ShowGreetingPicker { get => _showGreetingPicker; set => Set(ref _showGreetingPicker, value); }
        public bool   IsTtsSpeaking    { get => _isTtsSpeaking;   set => Set(ref _isTtsSpeaking,   value); }
        public bool   IsTtsEnabled     { get => _isTtsEnabled;    set => Set(ref _isTtsEnabled,    value); }

        /// <summary>Last error to show the user (Android uiState.error). The page shows it, then calls ClearError.</summary>
        public string ErrorMessage { get => _errorMessage; private set => Set(ref _errorMessage, value); }

        /// <summary>True while an image is being generated for an extension or the image button.</summary>
        public bool IsImageGenRunning { get => _isImageGenRunning; private set => Set(ref _isImageGenRunning, value); }
        /// <summary>Image generation progress, 0..1.</summary>
        public double ImageGenProgress { get => _imageGenProgress; private set => Set(ref _imageGenProgress, value); }
        /// <summary>"Generating image... N%" while an image is being generated.</summary>
        public string ImageGenStatusText { get => _imageGenStatusText; private set => Set(ref _imageGenStatusText, value); }

        /// <summary>Rough context usage estimate: card fields + all messages, chars / 4.</summary>
        public int ContextUsedTokens { get => _contextUsedTokens; private set => Set(ref _contextUsedTokens, value); }

        /// <summary>Name of the group this character belongs to (shared world book), or null.</summary>
        public string LinkedGroupName { get => _linkedGroupName; private set => Set(ref _linkedGroupName, value); }
        public bool HasWorldBook { get => _hasWorldBook; private set => Set(ref _hasWorldBook, value); }

        /// <summary>"Hide/Show Reasoning" state for the thinking blocks on AI messages.</summary>
        public bool ShowReasoningBubbles { get => _showReasoningBubbles; private set => Set(ref _showReasoningBubbles, value); }

        /// <summary>True when Show Reasoning Tokens is on for the active API (the menu toggle is offered then).</summary>
        public bool IsShowThoughtsEnabled
        {
            get { try { return App.Settings.GetLlmConfig().ShowThoughts; } catch { return false; } }
        }

        /// <summary>
        /// Set when a new chat was requested for a card with no greeting at all. The page then
        /// offers to generate a first message and calls ConfirmGeneratedGreetingAsync or
        /// SkipGeneratedGreetingAsync.
        /// </summary>
        public bool NeedsFirstMessagePrompt { get => _needsFirstMessagePrompt; private set => Set(ref _needsFirstMessagePrompt, value); }

        public string CurrentChatFileName => _chatFileName;
        public string CurrentUserName => _currentUserName;

        public string CurrentSpriteName
        {
            get => _currentSpriteName;
            set => Set(ref _currentSpriteName, value);
        }

        public Character Character
        {
            get => _character;
            set => Set(ref _character, value);
        }

        public ObservableCollection<ChatMessage> Messages
        {
            get => _messages;
            set => Set(ref _messages, value);
        }

        public string InputText
        {
            get => _inputText;
            set => Set(ref _inputText, value);
        }

        public bool IsGenerating
        {
            get => _isGenerating;
            set
            {
                if (Set(ref _isGenerating, value))
                    OnPropertyChanged(nameof(CanRegenerate));
            }
        }

        public string CurrentStreamingText
        {
            get => _currentStreamingText;
            set => Set(ref _currentStreamingText, value);
        }

        public ObservableCollection<QuickReplyButton> QuickReplyButtons
        {
            get => _quickReplyButtons;
            set => Set(ref _quickReplyButtons, value);
        }

        public ObservableCollection<string> AvailableGreetings
        {
            get => _availableGreetings;
            set => Set(ref _availableGreetings, value);
        }

        /// <summary>
        /// Regenerate / Continue are offered only when the last message is a character reply
        /// (not the user's, not a narrator line) and nothing is generating.
        /// </summary>
        public bool CanRegenerate
        {
            get
            {
                if (_isGenerating || Messages.Count == 0) return false;
                var last = Messages[Messages.Count - 1];
                return !last.IsUser && !last.IsNarrator;
            }
        }

        // ── Initialization ───────────────────────────────────────────────────

        public async Task InitializeAsync(string characterAvatar)
        {
            _dispatcher = Windows.UI.Xaml.Window.Current?.Dispatcher;
            _characterAvatar = characterAvatar;
            _disposed = false;

            // Set persona name early so extensions see it before first generation
            RefreshPersona();

            Character = await App.Characters.GetCharacterAsync(characterAvatar);
            if (_disposed) return; // page left while the card was loading: do not subscribe to anything
            if (Character == null)
            {
                ErrorMessage = "Character not found.";
                return;
            }

            Messages.CollectionChanged += OnMessagesCollectionChanged;

            // Wire extension events
            App.Extensions.MessageSendRequested    += OnExtensionMessageSend;
            App.ExtensionManager.QuickReplyButtonsChanged += OnButtonSetsChanged;
            App.ExtensionManager.QuickReply.AutoTriggered  += OnQuickReplyAutoTriggered;
            App.Extensions.ActionSetsChanged       += OnActionSetsChanged;
            _keepAlive.Revoked                     += OnKeepAliveRevoked;
            App.Extensions.HiddenGenerateRequested += OnHiddenGenerateRequested;
            App.Extensions.ImageGenerateRequested  += OnImageGenerateRequested;
            App.Extensions.InsertMessageRequested  += OnInsertMessageRequested;
            App.Extensions.MessageHeadersChanged   += OnMessageHeadersChanged;
            App.Extensions.StatusChanged           += OnExtensionStatusChanged;
            ExtensionStatusText = App.Extensions.CurrentStatus;
            _ttsManager.SpeakingChanged            += OnTtsSpeakingChanged;

            // Load settings
            _autoContinueEnabled    = App.Settings.GetAutoContinueEnabled();
            _autoContinueMinLength  = App.Settings.GetAutoContinueMinLength();

            RefreshQuickReplyButtons();
            RefreshApiIndicator();

            var ttsConfig = App.Settings.GetTtsConfig();
            IsTtsEnabled = ttsConfig.Enabled;
            ShowTokenCount = App.ExtensionManager.TokenCounter.Enabled;

            BackgroundPath = _backgroundStorage.GetBackgroundPathOrNull(_characterAvatar);

            // Extensions: per-character switches first, then the script embedded in the card.
            // A previous chat page may still be clearing its filter; let that finish first.
            try { await _extensionTeardown; } catch { }
            if (_disposed) return;
            await App.ExtensionManager.UpdateCharacterFilterAsync(characterAvatar);
            await App.ExtensionManager.LoadCardExtensionAsync(characterAvatar, Character.Name ?? "");
            if (_disposed) return;

            // Linked group: its shared world book is injected into prompts and fed by /addlore, /scanlore
            await RefreshLinkedGroupAsync();

            var chats = await App.Chats.GetChatInfosAsync(Character.Name);
            if (chats.Count > 0)
                await LoadExistingChatAsync(chats[0].FileName);
            else
                await NewChatAsync();
        }

        public void Cleanup()
        {
            _disposed = true;
            _keepAlive.Dispose();
            _generationCts?.Cancel(); // V36: cancel in-flight generation before releasing VM
            _generationCts = null;
            _imageGenCts?.Cancel();
            _imageGenCts = null;
            _firstMessageCts?.Cancel();
            _firstMessageCts = null;

            _ttsManager?.Stop(); // V37: stop TTS playback on navigation away
            _ttsManager.SpeakingChanged -= OnTtsSpeakingChanged;

            Messages.CollectionChanged -= OnMessagesCollectionChanged;

            App.Extensions.MessageSendRequested    -= OnExtensionMessageSend;
            App.ExtensionManager.QuickReplyButtonsChanged -= OnButtonSetsChanged;
            App.ExtensionManager.QuickReply.AutoTriggered  -= OnQuickReplyAutoTriggered;
            App.Extensions.ActionSetsChanged       -= OnActionSetsChanged;
            _keepAlive.Revoked                     -= OnKeepAliveRevoked;
            App.Extensions.HiddenGenerateRequested -= OnHiddenGenerateRequested;
            App.Extensions.ImageGenerateRequested  -= OnImageGenerateRequested;
            App.Extensions.InsertMessageRequested  -= OnInsertMessageRequested;
            App.Extensions.MessageHeadersChanged   -= OnMessageHeadersChanged;
            App.Extensions.StatusChanged           -= OnExtensionStatusChanged;

            // Leaving the chat: drop the per-character extension filter and the card script
            _extensionTeardown = TearDownExtensionsAsync(_extensionTeardown);
        }

        // The last chat page's extension teardown; the next page awaits it before setting its own filter
        private static Task _extensionTeardown = Task.CompletedTask;

        private static async Task TearDownExtensionsAsync(Task previous)
        {
            try
            {
                try { await previous; } catch { }
                await App.ExtensionManager.UnloadCardScriptAsync();
                await App.ExtensionManager.ClearCharacterFilterAsync();
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("ChatViewModel", "Clearing the extension filter failed", ex);
            }
        }

        private void OnMessagesCollectionChanged(object sender,
            System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            OnPropertyChanged(nameof(CanRegenerate));
        }

        private void OnTtsSpeakingChanged(bool speaking)
        {
            RunOnUi(() => IsTtsSpeaking = speaking);
        }

        /// <summary>Run on the UI thread: inline when already there, queued otherwise (V25).</summary>
        private void RunOnUi(Action action)
        {
            var dispatcher = _dispatcher;
            if (dispatcher == null || dispatcher.HasThreadAccess)
            {
                action();
            }
            else
            {
                var _ = dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    try { action(); } catch { }
                });
            }
        }

        public void ClearError() => ErrorMessage = null;

        private void RefreshPersona()
        {
            string name = null;
            try { name = (App.Settings.GetUserPersonaName() ?? "").Trim(); } catch { }
            if (!string.IsNullOrWhiteSpace(_personaOverrideName)) name = _personaOverrideName;
            _currentUserName = string.IsNullOrWhiteSpace(name) ? "User" : name;
            try { _personaDescription = App.Settings.GetUserPersonaDesc() ?? ""; } catch { _personaDescription = ""; }
        }

        private async Task RefreshLinkedGroupAsync()
        {
            Models.Group linked = null;
            try
            {
                var charFile = Character?.Avatar ?? _characterAvatar;
                linked = await GroupWorldBookService.GetGroupForCharacterAsync(charFile);
                if (linked == null && !string.Equals(charFile, _characterAvatar, StringComparison.OrdinalIgnoreCase))
                    linked = await GroupWorldBookService.GetGroupForCharacterAsync(_characterAvatar);
            }
            catch { }
            _groupId = linked?.Id;
            _worldBook = linked?.WorldBook ?? "";
            LinkedGroupName = linked?.Name;
            HasWorldBook = !string.IsNullOrWhiteSpace(_worldBook);
        }

        // ── API / Character refresh ──────────────────────────────────────────

        public void RefreshApiIndicator()
        {
            var cfg = App.Settings.GetLlmConfig();
            CurrentApiName   = cfg.DisplayName;
            CurrentModelName = cfg.CurrentModel ?? "";
        }

        public async Task ReloadCharacterAsync()
        {
            if (string.IsNullOrEmpty(_characterAvatar)) return;
            var ch = await App.Characters.GetCharacterAsync(_characterAvatar);
            if (ch != null) Character = ch;
            RefreshPersona();
            await RefreshLinkedGroupAsync();
            UpdateContextEstimate();
        }

        // ── Model picker ─────────────────────────────────────────────────────

        /// <summary>Model ids offered by the active API; empty on failure.</summary>
        public async Task<List<string>> GetAvailableModelIdsAsync()
        {
            try
            {
                var config = App.Settings.GetLlmConfig();
                var models = await _llm.GetAvailableModelsAsync(config);
                return models == null
                    ? new List<string>()
                    : models.Select(m => m.Id).Where(id => !string.IsNullOrEmpty(id)).ToList();
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("ChatViewModel", "Model list failed", ex);
                return new List<string>();
            }
        }

        public void ApplyModelChange(string modelName)
        {
            if (string.IsNullOrWhiteSpace(modelName)) return;
            var config = App.Settings.GetLlmConfig();
            config.CurrentModel = modelName;
            App.Settings.SaveLlmConfig(config);
            RefreshApiIndicator();
        }

        // ── Input handling ───────────────────────────────────────────────────

        public void UpdateInput(string text)
        {
            InputText = text;
            ShowTokenCount = App.ExtensionManager.TokenCounter.Enabled;
            TokenCount = App.ExtensionManager.TokenCounter.EstimateIfEnabled(text);
        }

        public async Task SendMessageAsync()
        {
            if (string.IsNullOrWhiteSpace(InputText) || IsGenerating || Character == null) return;

            var rawText = InputText.Trim();
            InputText = "";
            TokenCount = 0;

            // /sys <text> — insert narrator message without sending to LLM
            if (rawText.StartsWith("/sys ", StringComparison.Ordinal))
            {
                var narratorText = rawText.Substring(5).Trim();
                if (!string.IsNullOrEmpty(narratorText))
                    await InsertNarratorMessageAsync(narratorText);
                return;
            }

            // /ooc <text> — send OOC message to LLM without showing a user bubble
            if (rawText.StartsWith("/ooc ", StringComparison.Ordinal))
            {
                var oocText = rawText.Substring(5).Trim();
                if (!string.IsNullOrEmpty(oocText))
                    await SendHiddenUserTurnAsync("(OOC: " + oocText + ")");
                return;
            }

            // /addlore <text> — append entry to the linked group's shared world book
            if (rawText.StartsWith("/addlore ", StringComparison.Ordinal))
            {
                var entry = rawText.Substring(9).Trim();
                if (string.IsNullOrEmpty(entry)) return;
                if (_groupId != null)
                {
                    try
                    {
                        var updated = await GroupWorldBookService.AppendEntryAsync(_groupId, entry);
                        if (updated != null) _worldBook = updated;
                        HasWorldBook = !string.IsNullOrWhiteSpace(_worldBook);
                        await InsertNarratorMessageAsync("* [World Book] Added: " + entry + " *");
                    }
                    catch (Exception ex)
                    {
                        ErrorMessage = "Failed to update world book: " + ex.Message;
                    }
                }
                else
                {
                    await InsertNarratorMessageAsync("* [World Book] No group linked to this character *");
                }
                return;
            }

            // /scanlore [N] — scan last N messages and extract lore entries
            if (rawText.StartsWith("/scanlore", StringComparison.Ordinal))
            {
                int count;
                if (!int.TryParse(rawText.Substring(9).Trim(), out count)) count = 30;
                ScanloreRequested?.Invoke(this, count);
                return;
            }

            // /persona <name> — temporarily override persona name for the session
            if (rawText.StartsWith("/persona ", StringComparison.Ordinal))
            {
                var personaName = rawText.Substring(9).Trim();
                if (!string.IsNullOrEmpty(personaName))
                {
                    _personaOverrideName = personaName;
                    _currentUserName = personaName;
                    await InsertNarratorMessageAsync("* Persona changed to: " + personaName + " *");
                }
                return;
            }

            await SendTextAsync(rawText);
        }

        private async Task SendTextAsync(string rawText)
        {
            if (IsGenerating || Character == null) return;
            _autoContinueCount = 0;
            RefreshPersona();

            // Apply native input regex rules, then full macro substitution
            var processed = App.ExtensionManager.ProcessInput(rawText) ?? "";
            string message;
            try
            {
                var macroContext = new ChatContext
                {
                    UserPersona = new UserPersonaInfo { Name = _currentUserName, Description = _personaDescription }
                };
                var macroBuilder = new PromptBuilder(Character, macroContext, _currentUserName);
                message = macroBuilder.ApplyUserMacros(processed, new List<ChatMessage>(Messages));
            }
            catch
            {
                message = ReplaceIgnoreCase(ReplaceIgnoreCase(processed, "{{char}}", Character?.Name ?? ""),
                    "{{user}}", _currentUserName);
            }

            if (_chatFileName == null)
                _chatFileName = App.Chats.CreateChatFileName(Character?.Name ?? "chat");

            var history = new List<ChatMessage>(Messages);
            var userMsg = new ChatMessage { Content = message, IsUser = true };
            Messages.Add(userMsg);

            await SaveChatAsync();

            await PushExtensionContextAsync();
            await App.ExtensionManager.EmitJsonAsync("MESSAGE_SENT", JsonConvert.SerializeObject(message));

            await RunGenerationAsync(history, message, GenMode.Normal, null, -1);
        }

        public async Task SendQuickReplyAsync(QuickReplyButton button)
        {
            if (IsGenerating || button == null || Character == null) return;

            // Action buttons dispatch BUTTON_CLICKED to JS instead of sending a message
            if (!string.IsNullOrEmpty(button.Action))
            {
                var payload = new JObject { ["action"] = button.Action, ["label"] = button.Label ?? "" };
                await App.ExtensionManager.EmitJsonAsync("BUTTON_CLICKED", payload.ToString(Formatting.None));
                return;
            }

            var text = (button.Message ?? "").Trim();
            if (string.IsNullOrEmpty(text)) return;
            await SendTextAsync(text);
        }

        public async Task InsertNarratorMessageAsync(string text)
        {
            var msg = new ChatMessage { Content = text, IsUser = false, IsNarrator = true };
            Messages.Add(msg);
            await SaveChatAsync();
            UpdateContextEstimate();
        }

        public void StopGeneration()
        {
            _keepAlive.Release();
            var cts = _generationCts;
            _generationCts = null;
            try { cts?.Cancel(); } catch { }

            // Tell the server to stop too (KoboldCpp only supports this natively)
            try
            {
                var config = App.Settings.GetLlmConfig();
                var abortTask = Task.Run(async () =>
                {
                    try { await _llm.AbortGenerationAsync(config); } catch { }
                });
            }
            catch { }

            // Keep whatever was streamed so far as the reply; drop an empty placeholder
            var streaming = _streamingMessage;
            _streamingMessage = null;
            if (streaming != null)
            {
                streaming.IsReasoningStreaming = false;
                var removed = _pendingRemoved;
                _pendingRemoved = null;
                if (string.IsNullOrWhiteSpace(streaming.Content))
                {
                    Messages.Remove(streaming);
                    if (removed != null)
                    {
                        // Stopped a regenerate before any text arrived: put the old reply back
                        var insertAt = Math.Min(Math.Max(_pendingRemovedAt, 0), Messages.Count);
                        foreach (var m in removed) Messages.Insert(insertAt++, m);
                    }
                }
                else if (_pendingSwipe && removed != null && removed.Count > 0)
                {
                    // Stopped mid-reply: keep the partial text as a new swipe next to the old ones
                    var old = removed[0];
                    var swipes = old.Alternates != null && old.Alternates.Count > 0
                        ? new List<string>(old.Alternates)
                        : new List<string> { old.Content ?? "" };
                    if (old.Alternates != null && old.CurrentSwipeIndex >= 0 && old.CurrentSwipeIndex < swipes.Count)
                        swipes[old.CurrentSwipeIndex] = old.Content ?? "";
                    swipes.Add(streaming.Content ?? "");
                    streaming.Alternates = swipes;
                    streaming.CurrentSwipeIndex = swipes.Count - 1;
                    streaming.NotifySwipeChanged();
                }
                var saveTask = SaveChatAsync();
            }

            IsGenerating = false;
            CurrentStreamingText = "";
            UpdateContextEstimate();
            var stopTask = App.ExtensionManager.EmitAsync("GENERATION_STOPPED");
        }

        // ── Quick reply refresh ──────────────────────────────────────────────

        public void RefreshQuickReplyButtons()
        {
            // Native Quick Reply presets (when that extension is on), then the JS extensions' buttons
            _quickReplyButtons.Clear();
            try
            {
                foreach (var btn in App.ExtensionManager.GetQuickReplyButtons())
                    if (btn != null) _quickReplyButtons.Add(btn);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("ChatViewModel", "Loading quick reply buttons failed", ex);
            }

            OnPropertyChanged(nameof(QuickReplyButtons));
        }

        // ── Chat management ──────────────────────────────────────────────────

        public async Task<List<ChatInfo>> GetChatInfosAsync()
        {
            if (Character == null) return new List<ChatInfo>();
            return await App.Chats.GetChatInfosAsync(Character.Name);
        }

        public async Task SelectChatAsync(string fileName)
        {
            if (Character == null || string.IsNullOrEmpty(fileName)) return;
            if (IsGenerating) StopGeneration();
            await LoadExistingChatAsync(fileName);
        }

        private async Task LoadExistingChatAsync(string fileName)
        {
            Chat chat = null;
            try { chat = await App.Chats.LoadChatAsync(Character.Name, fileName); }
            catch (Exception ex) { DebugLogger.LogError("ChatViewModel", "Failed to load chat", ex); }

            if (chat == null)
            {
                await NewChatAsync();
                return;
            }

            _chatFileName = fileName;
            OnPropertyChanged(nameof(CurrentChatFileName));
            NormalizeLoadedMessages(chat.Messages);

            // Headers saved with the chat, by message index
            var restoredHeaders = new Dictionary<int, List<MessageHeaderEntry>>();
            if (chat.Messages != null)
            {
                for (int i = 0; i < chat.Messages.Count; i++)
                {
                    var saved = chat.Messages[i].ExtensionHeaders;
                    if (saved != null && saved.Count > 0)
                        restoredHeaders[i] = new List<MessageHeaderEntry>(saved);
                }
            }

            _suppressHeaderSync = true;
            try
            {
                // Clear stale state from the previous chat before loading the new one
                await App.ExtensionManager.ClearMessageHeadersAsync();

                Messages.Clear();
                if (chat.Messages != null)
                {
                    foreach (var m in chat.Messages)
                    {
                        m.ReasoningBubblesEnabled = _showReasoningBubbles;
                        Messages.Add(m);
                    }
                }
                _memoryBlock = chat.MemoryBlock ?? "";
                _summarizedTurnCount = chat.SummarizedTurnCount;
                _autoContinueCount = 0;
                // CurrentSpriteName set by NormalizeLoadedMessages (null if no sprite tags in history)
                UpdateContextEstimate();

                // Vars of this chat must be loaded before CHAT_CHANGED fires
                await App.ExtensionManager.VarsLoadAsync(Character.Name, fileName);
                await PushExtensionContextAsync();
                await App.ExtensionManager.EmitJsonAsync("CHAT_CHANGED", JsonConvert.SerializeObject(fileName));
                await App.ExtensionManager.RestoreMessageHeadersAsync(restoredHeaders);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("ChatViewModel", "Extension setup for the chat failed", ex);
            }
            finally
            {
                _suppressHeaderSync = false;
            }
        }

        /// <summary>All greetings of the card: first message, then non-blank alternates.</summary>
        public List<string> GetAllGreetings()
        {
            var greetings = new List<string>();
            if (Character == null) return greetings;
            if (!string.IsNullOrWhiteSpace(Character.FirstMessage))
                greetings.Add(Character.FirstMessage);
            if (Character.AlternateGreetings != null)
                greetings.AddRange(Character.AlternateGreetings.Where(g => !string.IsNullOrWhiteSpace(g)));
            return greetings;
        }

        /// <summary>
        /// Start a new chat. With no greeting given: several greetings open the greeting picker,
        /// no greeting at all raises NeedsFirstMessagePrompt, exactly one greeting starts right away.
        /// </summary>
        public async Task NewChatAsync(string greeting = null)
        {
            if (Character == null) return;
            if (IsGenerating) StopGeneration();

            if (greeting == null)
            {
                var greetings = GetAllGreetings();
                if (greetings.Count > 1)
                {
                    AvailableGreetings.Clear();
                    foreach (var g in greetings) AvailableGreetings.Add(g);
                    ShowGreetingPicker = true;
                    return;
                }
                if (greetings.Count == 0)
                {
                    NeedsFirstMessagePrompt = true;
                    return;
                }
                greeting = greetings[0];
            }

            await StartNewChatWithGreetingAsync(greeting);
        }

        public void DismissGreetingPicker()
        {
            ShowGreetingPicker = false;
            AvailableGreetings.Clear();
        }

        public async Task SelectGreetingAsync(string greeting)
        {
            ShowGreetingPicker = false;
            AvailableGreetings.Clear();
            await StartNewChatWithGreetingAsync(greeting);
        }

        // ── Generate first message (cards with no greeting) ──────────────────

        /// <summary>
        /// Ask the model to write an opening message from the card info. Streams partial text
        /// through <paramref name="onPartial"/> (UI thread). Returns the final text, or throws
        /// with the backend's error message.
        /// </summary>
        public async Task<string> GenerateFirstMessageAsync(Action<string> onPartial)
        {
            var character = Character;
            if (character == null) return "";

            _firstMessageCts?.Cancel();
            var cts = new CancellationTokenSource();
            _firstMessageCts = cts;

            var config = App.Settings.GetLlmConfig();

            var card = new StringBuilder();
            card.Append("Name: ").Append(character.Name).Append("\n");
            if (!string.IsNullOrWhiteSpace(character.Description)) card.Append("Description: ").Append(character.Description).Append("\n");
            if (!string.IsNullOrWhiteSpace(character.Personality)) card.Append("Personality: ").Append(character.Personality).Append("\n");
            if (!string.IsNullOrWhiteSpace(character.Scenario)) card.Append("Scenario: ").Append(character.Scenario).Append("\n");
            if (!string.IsNullOrWhiteSpace(character.CreatorNotes)) card.Append("Creator notes: ").Append(character.CreatorNotes).Append("\n");
            if (!string.IsNullOrWhiteSpace(character.SystemPrompt)) card.Append("System prompt: ").Append(character.SystemPrompt).Append("\n");
            if (!string.IsNullOrWhiteSpace(character.MessageExample)) card.Append("Example dialogue:\n").Append(character.MessageExample).Append("\n");

            var userName = (App.Settings.GetUserPersonaName() ?? "").Trim();
            if (string.IsNullOrEmpty(userName)) userName = "User";

            var prompt =
                "You are writing the opening message for a roleplay character.\n" +
                "Write a first message as " + character.Name + " that establishes their personality, voice, and the scenario.\n" +
                "The user's name is " + userName + ". Use {{user}} for the user and {{char}} for the character name.\n" +
                "Write only the character's opening message — no preamble, no meta-commentary, no instructions.\n" +
                "\n" +
                "CHARACTER CARD:\n" +
                card;

            List<JObject> oaiMessages = null;
            if (config.UsesChatCompletions)
                oaiMessages = new List<JObject> { new JObject { ["role"] = "user", ["content"] = prompt } };

            string fullText = null;
            string error = null;
            var finished = false;
            var progress = new SyncProgress<StreamEvent>(evt =>
            {
                if (evt is StreamEvent.Complete c) fullText = c.FullText ?? "";
                else if (evt is StreamEvent.Error e) error = e.Message;
                else if (evt is StreamEvent.Token t && onPartial != null)
                {
                    var partial = t.Accumulated ?? "";
                    RunOnUi(() => { if (!finished) onPartial(partial); });
                }
            });

            try
            {
                await _llm.GenerateAsync(prompt, config, null, progress, cts.Token, null, oaiMessages, null,
                    showThoughts: false);
            }
            finally
            {
                finished = true;
                if (ReferenceEquals(_firstMessageCts, cts)) _firstMessageCts = null;
            }

            if (error != null) throw new Exception(error);
            return (fullText ?? "").Trim();
        }

        public void CancelFirstMessageGeneration()
        {
            try { _firstMessageCts?.Cancel(); } catch { }
            _firstMessageCts = null;
        }

        /// <summary>"Use This": start the new chat with the generated greeting (blank = empty chat).</summary>
        public async Task ConfirmGeneratedGreetingAsync(string text)
        {
            NeedsFirstMessagePrompt = false;
            CancelFirstMessageGeneration();
            await StartNewChatWithGreetingAsync(string.IsNullOrWhiteSpace(text) ? null : text);
        }

        /// <summary>"Skip": start the new chat empty.</summary>
        public async Task SkipGeneratedGreetingAsync()
        {
            NeedsFirstMessagePrompt = false;
            CancelFirstMessageGeneration();
            await StartNewChatWithGreetingAsync(null);
        }

        private async Task StartNewChatWithGreetingAsync(string greeting)
        {
            if (Character == null) return;
            _memoryBlock = "";
            _summarizedTurnCount = 0;
            _autoContinueCount = 0;
            _chatFileName = App.Chats.CreateChatFileName(Character.Name ?? "chat");
            OnPropertyChanged(nameof(CurrentChatFileName));
            Messages.Clear();
            CurrentSpriteName = null;

            if (!string.IsNullOrWhiteSpace(greeting))
            {
                var userName = (App.Settings.GetUserPersonaName() ?? "").Trim();
                if (string.IsNullOrEmpty(userName)) userName = "User";
                var charName = Character.Name ?? "";
                var substituted = ReplaceIgnoreCase(greeting, "{{user}}", userName);
                substituted = ReplaceIgnoreCase(substituted, "{{username}}", userName);
                substituted = ReplaceIgnoreCase(substituted, "{{char}}", charName);
                substituted = ReplaceIgnoreCase(substituted, "{{charname}}", charName);

                var list = new List<ChatMessage>
                {
                    new ChatMessage { Content = substituted, IsUser = false, SenderName = charName }
                };
                NormalizeLoadedMessages(list);
                Messages.Add(list[0]);
                await SaveChatAsync();
            }

            UpdateContextEstimate();
            try
            {
                await App.ExtensionManager.ClearMessageHeadersAsync();
                await App.ExtensionManager.VarsLoadAsync(Character.Name, _chatFileName);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("ChatViewModel", "Extension setup for the new chat failed", ex);
            }
            await PushExtensionContextAsync();
            var fileJson = JsonConvert.SerializeObject(_chatFileName);
            await App.ExtensionManager.EmitJsonAsync("CHAT_CHANGED", fileJson);
            await App.ExtensionManager.EmitJsonAsync("CHAT_STARTED", fileJson);
        }

        public async Task<bool> DeleteCurrentChatAsync()
        {
            if (Character == null) return false;
            if (IsGenerating) StopGeneration();
            await App.Chats.DeleteChatAsync(Character.Name, _chatFileName);
            try { await App.ExtensionManager.VarsDeleteForChatAsync(Character.Name, _chatFileName); }
            catch (Exception ex) { DebugLogger.LogError("ChatViewModel", "Deleting chat vars failed", ex); }
            var remaining = await App.Chats.GetChatInfosAsync(Character.Name);
            if (remaining.Count > 0)
            {
                await LoadExistingChatAsync(remaining[0].FileName);
                return true;
            }
            _chatFileName = null;
            Messages.Clear();
            await NewChatAsync();
            return false;
        }

        // Delete dialog state
        public void ShowDeleteDialogMethod() => ShowDeleteDialog = true;
        public void DismissDeleteDialogMethod() => ShowDeleteDialog = false;

        public async Task ClearChatAsync()
        {
            if (Character == null) return;
            if (IsGenerating) StopGeneration();
            // Same file, emptied back to the opening message
            Messages.Clear();
            try { await App.ExtensionManager.ClearMessageHeadersAsync(); }
            catch (Exception ex) { DebugLogger.LogError("ChatViewModel", "Clearing headers failed", ex); }
            _memoryBlock = "";
            _summarizedTurnCount = 0;
            if (_chatFileName == null)
                _chatFileName = App.Chats.CreateChatFileName(Character.Name);
            if (!string.IsNullOrWhiteSpace(Character.FirstMessage))
            {
                var list = new List<ChatMessage>
                {
                    new ChatMessage
                    {
                        Content = ApplyMacros(Character.FirstMessage),
                        IsUser = false,
                        SenderName = Character.Name ?? ""
                    }
                };
                NormalizeLoadedMessages(list);
                Messages.Add(list[0]);
            }
            await SaveChatAsync();
            try { await App.Chats.SaveChatMemoryAsync(Character.Name, _chatFileName, "", 0); } catch { }
            UpdateContextEstimate();
            await PushExtensionContextAsync();
        }

        // ── Rename / Fork / Export ───────────────────────────────────────────

        /// <summary>
        /// Rename a chat of this character. Returns false when nothing was renamed (blank name,
        /// or a chat with that name already exists).
        /// </summary>
        public async Task<bool> RenameChatAsync(string oldFileName, string newName)
        {
            if (Character == null || string.IsNullOrEmpty(oldFileName)) return false;
            newName = (newName ?? "").Trim();
            if (string.IsNullOrEmpty(newName)) return false;
            try
            {
                var wasCurrent = _chatFileName == oldFileName;
                if (wasCurrent) await SaveChatAsync();
                var newFileName = await App.Chats.RenameChatAsync(Character.Name, oldFileName, newName);
                if (string.IsNullOrEmpty(newFileName) || newFileName == oldFileName) return false;
                if (wasCurrent)
                {
                    _chatFileName = newFileName;
                    OnPropertyChanged(nameof(CurrentChatFileName));
                }
                return true;
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("ChatViewModel", "Rename chat failed", ex);
                ErrorMessage = "Failed to rename chat";
                return false;
            }
        }

        /// <summary>Fork From Here: copy messages up to and including this one into a new chat, then open it.</summary>
        public async Task ForkChatAtMessageAsync(ChatMessage msg)
        {
            if (Character == null || msg == null) return;
            var idx = IndexOf(msg);
            if (idx < 0) return;
            if (IsGenerating) StopGeneration();
            try
            {
                var upTo = new List<ChatMessage>(Messages).Take(idx + 1).ToList();
                var newFileName = await App.Chats.ForkChatAsync(Character.Name, upTo);
                if (string.IsNullOrEmpty(newFileName))
                {
                    ErrorMessage = "Failed to fork chat";
                    return;
                }
                await LoadExistingChatAsync(newFileName);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("ChatViewModel", "Fork chat failed", ex);
                ErrorMessage = "Failed to fork chat";
            }
        }

        /// <summary>Suggested file name for an exported chat: "CharName - chatFile".</summary>
        public string GetExportFileName()
        {
            var name = (Character?.Name ?? "chat") + " - " + (_chatFileName ?? "chat");
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            return name;
        }

        /// <summary>Export Chat: copy the current chat's .jsonl file to a user-picked file.</summary>
        public async Task<bool> ExportCurrentChatAsync(StorageFile destination)
        {
            if (Character == null || destination == null || string.IsNullOrEmpty(_chatFileName)) return false;
            try
            {
                await SaveChatAsync();
                var path = App.Chats.GetChatFilePath(Character.Name, _chatFileName);
                if (path == null || !File.Exists(path))
                {
                    ErrorMessage = "Export failed: this chat has no messages yet.";
                    return false;
                }
                var bytes = await Task.Run(() =>
                {
                    try { return File.ReadAllBytes(path); }
                    catch { return null; }
                });
                if (bytes == null)
                {
                    ErrorMessage = "Export failed: could not read the chat file.";
                    return false;
                }
                await FileIO.WriteBytesAsync(destination, bytes);
                return true;
            }
            catch (Exception ex)
            {
                ErrorMessage = "Export failed: " + ex.Message;
                return false;
            }
        }

        // ── Generation ───────────────────────────────────────────────────────

        private int LastNonUserIndex()
        {
            for (int i = Messages.Count - 1; i >= 0; i--)
                if (!Messages[i].IsUser) return i;
            return -1;
        }

        private int PreviousUserIndex(int before)
        {
            for (int i = before - 1; i >= 0; i--)
                if (Messages[i].IsUser) return i;
            return -1;
        }

        /// <summary>Regenerate the last reply, replacing it (message menu "Regenerate").</summary>
        public async Task RegenerateAsync()
        {
            if (IsGenerating || Messages.Count == 0 || Character == null) return;

            var lastAssistantIdx = LastNonUserIndex();
            if (lastAssistantIdx == -1) return;
            var userMsgIdx = PreviousUserIndex(lastAssistantIdx);
            if (userMsgIdx == -1) return;

            var userMessage = Messages[userMsgIdx].Content;
            var history = new List<ChatMessage>(Messages).Take(userMsgIdx).ToList();

            var removed = new List<ChatMessage>();
            while (Messages.Count > lastAssistantIdx)
            {
                removed.Insert(0, Messages[Messages.Count - 1]);
                Messages.RemoveAt(Messages.Count - 1);
            }

            await RunGenerationAsync(history, userMessage, GenMode.Normal, removed, lastAssistantIdx);
        }

        /// <summary>
        /// Regenerate the last reply and keep the old one as a swipe (the Regenerate button).
        /// The new reply becomes the last alternate; on error the old reply is put back.
        /// </summary>
        public async Task RegenerateWithSwipeAsync()
        {
            if (IsGenerating || Messages.Count == 0 || Character == null) return;

            var lastAssistantIdx = LastNonUserIndex();
            if (lastAssistantIdx == -1) return;
            var userMsgIdx = PreviousUserIndex(lastAssistantIdx);
            if (userMsgIdx == -1) return;

            var userMessage = Messages[userMsgIdx].Content;
            var history = new List<ChatMessage>(Messages).Take(userMsgIdx).ToList();

            var removed = new List<ChatMessage>();
            while (Messages.Count > lastAssistantIdx)
            {
                removed.Insert(0, Messages[Messages.Count - 1]);
                Messages.RemoveAt(Messages.Count - 1);
            }

            await RunGenerationAsync(history, userMessage, GenMode.Swipe, removed, lastAssistantIdx);
        }

        /// <summary>Continue: full history as context, hidden continue prompt as the "user" turn, new message.</summary>
        public async Task ContinueAsync()
        {
            if (IsGenerating || Messages.Count == 0 || Character == null) return;
            await RunGenerationAsync(new List<ChatMessage>(Messages), ContinuePrompt, GenMode.Continue, null, -1);
        }

        /// <summary>Send a hidden user turn (e.g. OOC) — no user bubble, generates a new AI message.</summary>
        private async Task SendHiddenUserTurnAsync(string userTurn)
        {
            if (IsGenerating || Character == null) return;
            RefreshPersona();
            if (_chatFileName == null)
                _chatFileName = App.Chats.CreateChatFileName(Character.Name ?? "chat");
            await RunGenerationAsync(new List<ChatMessage>(Messages), userTurn, GenMode.Hidden, null, -1);
        }

        /// <summary>
        /// Strips sprite tags from all loaded AI messages (normalizes content for display),
        /// preserves original in RawContent, and resolves CurrentSpriteName from the last tag found.
        /// Covers charx import, chat restore, and extension injection paths in one pass.
        /// </summary>
        private void NormalizeLoadedMessages(List<ChatMessage> messages)
        {
            if (messages == null) return;
            string lastSpriteName = null;
            foreach (var msg in messages)
            {
                if (msg.IsUser) continue;
                var spriteName = FindSpriteName(msg.Content);
                if (spriteName == null) continue;
                if (msg.RawContent == null) msg.RawContent = msg.Content;
                msg.Content = StripSpriteTags(msg.Content);
                lastSpriteName = spriteName;
            }
            CurrentSpriteName = lastSpriteName;
        }

        /// <summary>Name inside the first sprite tag, or null. Group 1: &lt;img src=name&gt;, group 2: &lt;img="name"&gt;.</summary>
        private static string FindSpriteName(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            try
            {
                var match = _spriteTagRegex.Match(text);
                if (!match.Success) return null;
                return match.Groups[1].Success && match.Groups[1].Length > 0
                    ? match.Groups[1].Value
                    : match.Groups[2].Value;
            }
            catch (RegexMatchTimeoutException) { return null; }
        }

        private static string StripSpriteTags(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            try { return _spriteTagRegex.Replace(text, "").Trim(); }
            catch (RegexMatchTimeoutException) { return text; }
        }

        private async Task AutoContinueAfterDelayAsync(string capturedFileName)
        {
            try
            {
                await Task.Delay(500);
                if (_disposed || _chatFileName != capturedFileName) return; // V35: abort if chat changed during delay
                await ContinueAsync();
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("ChatViewModel", "Auto-continue failed", ex);
            }
        }

        private sealed class GenerationRequest
        {
            public ApiConfiguration Config;
            public string Prompt;
            public List<JObject> Messages;
            public TextGenPreset TextPreset;
            public OaiPreset OaiPreset;
            public List<string> StopSequences;
        }

        /// <summary>
        /// Load the chat context, build the prompt with PromptBuilder (World Info, Author's Note,
        /// persona, instruct/context templates, memory, shared world book, Context Size budget)
        /// and pick presets and stop sequences. Port of Android ChatViewModel.doGenerate.
        /// </summary>
        private async Task<GenerationRequest> BuildGenerationRequestAsync(List<ChatMessage> history, string userMessage)
        {
            var character = Character;
            if (character == null) throw new Exception("No character loaded");

            ChatContext chatContext;
            try
            {
                var note = Messages.Count > 0 ? Messages[0].ChatMetadata : null;
                chatContext = await ChatContextLoader.LoadAsync(character, note,
                    App.Settings.GetUserPersonaLorebook());
            }
            catch (Exception ex)
            {
                throw new Exception("Failed to load context: " + ex.Message);
            }

            var config = App.Settings.GetLlmConfig();

            var textPreset = !config.UsesChatCompletions ? await App.Presets.GetActiveTextGenPresetAsync() : null;
            var oaiPreset = config.UsesChatCompletions ? await App.Presets.GetActiveOaiPresetAsync() : null;

            // Persona: the /persona session override wins over the saved persona name
            var userName = !string.IsNullOrWhiteSpace(_personaOverrideName)
                ? _personaOverrideName
                : (chatContext.UserPersona?.Name ?? "").Trim();
            if (string.IsNullOrWhiteSpace(userName)) userName = "User";
            if (chatContext.UserPersona != null) chatContext.UserPersona.Name = userName;
            _currentUserName = userName;
            _personaDescription = chatContext.UserPersona?.Description ?? "";

            var mainPromptItem = oaiPreset?.PromptOrder?.FirstOrDefault(i => i.Id == "main_prompt");
            var mainPromptOverride = config.UsesChatCompletions && mainPromptItem != null && mainPromptItem.Enabled
                ? (mainPromptItem.Content ?? "")
                : "";

            var extensionInjections = (App.ExtensionManager.GetPromptInjections() ?? new List<string>())
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .ToList();

            // PocketTavern's own models have the format/rules baked into the weights: lean prompt.
            var leanMode = (config.CurrentModel ?? "").StartsWith("pockettavern", StringComparison.OrdinalIgnoreCase);

            // Long-term memory: when the toggle is off, stop injecting the stored block too.
            // The block stays saved on the chat, so flipping the toggle back on restores it.
            var effectiveMemory = App.Settings.GetMemoryEnabled() ? (_memoryBlock ?? "") : "";

            var builder = new PromptBuilder(character, chatContext, userName, mainPromptOverride,
                extensionInjections, effectiveMemory, _worldBook ?? "", leanMode,
                ResponseLanguageHelper.GetDirective());

            // Context Size budget: total prompt budget = configured context size minus room
            // reserved for the response. PromptBuilder drops the oldest history to fit.
            var tokenBudget = config.UsesChatCompletions
                ? PromptBuilder.ChatCompletionTokenBudget(oaiPreset)
                : PromptBuilder.TextCompletionTokenBudget(textPreset);

            // The flat prompt is only sent to text completion backends; chat completion
            // backends get the structured messages below, so it is not built twice for them.
            var prompt = config.UsesChatCompletions ? "" : builder.BuildPrompt(history, userMessage, tokenBudget);

            List<JObject> messages = null;
            if (config.UsesChatCompletions)
            {
                var promptOrder = oaiPreset?.PromptOrder ?? OaiPromptOrderItem.DefaultOrder();
                var built = builder.BuildChatCompletionMessages(history, userMessage, promptOrder, null, tokenBudget);
                messages = built
                    .Select(m => new JObject { ["role"] = m.Role, ["content"] = m.Content ?? "" })
                    .ToList();
            }

            // Stop sequences: instruct template markers only apply to text completion backends.
            var stops = new List<string>();
            if (!config.UsesChatCompletions && chatContext.InstructTemplate != null)
            {
                var t = chatContext.InstructTemplate;
                if (!string.IsNullOrWhiteSpace(t.InputSequence)) stops.Add(t.InputSequence);
                if (!string.IsNullOrWhiteSpace(t.StopSequence)) stops.Add(t.StopSequence);
            }

            // Tell extensions a prompt is about to be sent (first 500 characters + message count).
            // The flat prompt is not built for chat completions here, so the messages stand in for it.
            try
            {
                var preview = !string.IsNullOrEmpty(prompt) || messages == null
                    ? (prompt ?? "")
                    : string.Join("\n", messages.Take(4).Select(m => m.Value<string>("content") ?? ""));
                var fireTask = App.ExtensionManager.FireBeforePromptSendAsync(preview, messages?.Count ?? 0);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("ChatViewModel", "PROMPT_BEFORE_SEND failed", ex);
            }

            return new GenerationRequest
            {
                Config = config,
                Prompt = prompt,
                Messages = messages,
                TextPreset = textPreset,
                OaiPreset = oaiPreset,
                StopSequences = stops
            };
        }

        /// <summary>
        /// Stream one reply into a new message.
        /// <paramref name="removed"/> holds the messages a regenerate took off the end of the
        /// chat (put back on error in Swipe mode); <paramref name="removedAt"/> is where they were.
        /// </summary>
        private async Task RunGenerationAsync(List<ChatMessage> history, string userTurn, GenMode mode,
            List<ChatMessage> removed, int removedAt)
        {
            var character = Character;
            if (character == null) return;

            var cts = new CancellationTokenSource();
            _generationCts = cts;
            IsGenerating = true;
            CurrentStreamingText = "";

            var chatFileAtStart = _chatFileName;

            var aiMsg = new ChatMessage
            {
                Content = "",
                IsUser = false,
                SenderName = character.Name ?? "",
                ReasoningBubblesEnabled = _showReasoningBubbles
            };
            Messages.Add(aiMsg);
            _streamingMessage = aiMsg;
            _pendingRemoved = removed;
            _pendingRemovedAt = removedAt;
            _pendingSwipe = mode == GenMode.Swipe;

            StreamEvent.Complete complete = null;
            string error = null;
            var finished = false;

            try
            {
                if (mode == GenMode.Normal || mode == GenMode.Hidden)
                {
                    await PushExtensionContextAsync();
                    await App.ExtensionManager.EmitAsync("GENERATION_STARTED");
                }

                var request = await BuildGenerationRequestAsync(history, userTurn);
                if (cts.IsCancellationRequested) return;

                if (ShowTokenCount)
                {
                    TokenCount = request.Messages != null
                        ? App.ExtensionManager.TokenCounter.EstimateTokens(string.Join(" ", request.Messages.Select(m => m.Value<string>("content") ?? "")))
                        : App.ExtensionManager.TokenCounter.EstimateTokens(request.Prompt);
                }

                var progress = new SyncProgress<StreamEvent>(evt =>
                {
                    if (evt is StreamEvent.Complete c) { complete = c; return; }
                    if (evt is StreamEvent.Error e) { error = e.Message ?? "Generation failed"; return; }
                    if (evt is StreamEvent.Token t)
                    {
                        var accumulated = t.Accumulated ?? "";
                        RunOnUi(() =>
                        {
                            if (finished || cts.IsCancellationRequested) return;
                            if (aiMsg.IsReasoningStreaming) { aiMsg.IsReasoningStreaming = false; aiMsg.ReasoningExpanded = false; }
                            aiMsg.Content = accumulated;
                            CurrentStreamingText = accumulated;
                        });
                    }
                    else if (evt is StreamEvent.ThinkingToken tt)
                    {
                        var thinking = tt.AccumulatedThinking ?? "";
                        RunOnUi(() =>
                        {
                            if (finished || cts.IsCancellationRequested) return;
                            aiMsg.IsReasoningStreaming = true;
                            aiMsg.ReasoningExpanded = true; // live thinking is shown while it streams
                            aiMsg.Reasoning = thinking;
                        });
                    }
                });

                await _keepAlive.RequestAsync();
                await _llm.GenerateAsync(request.Prompt, request.Config, request.TextPreset, progress, cts.Token,
                    request.StopSequences.Count > 0 ? request.StopSequences : null,
                    request.Messages, request.OaiPreset, request.Config.ShowThoughts);
            }
            catch (Exception ex)
            {
                if (!cts.IsCancellationRequested)
                    error = ex.Message ?? "Generation failed";
            }
            finally
            {
                finished = true;
                _keepAlive.Release();
            }

            // Stopped by the user (or the page went away): StopGeneration already settled the message
            if (cts.IsCancellationRequested || !ReferenceEquals(_generationCts, cts))
                return;

            _generationCts = null;
            _streamingMessage = null;
            _pendingRemoved = null;
            if (aiMsg.IsReasoningStreaming) { aiMsg.IsReasoningStreaming = false; aiMsg.ReasoningExpanded = false; }
            CurrentStreamingText = "";

            if (complete == null)
            {
                // Error (or the stream ended without a result): drop the placeholder, show the error
                Messages.Remove(aiMsg);
                if (removed != null && _chatFileName == chatFileAtStart)
                {
                    // Put the old reply back
                    var insertAt = Math.Min(Math.Max(removedAt, 0), Messages.Count);
                    foreach (var m in removed) Messages.Insert(insertAt++, m);
                }
                IsGenerating = false;
                ErrorMessage = error ?? "Generation returned no response";
                await App.ExtensionManager.EmitAsync("GENERATION_STOPPED");
                await SaveChatAsync();
                OnPropertyChanged(nameof(QuickReplyButtons));
                return;
            }

            // Step 1: native regex rules + multi-turn trim (keeps extension tags intact), then
            // resolve {{user}}/{{char}} — PocketTavern's RP-tuned models emit them literally.
            var charName = character.Name ?? "";
            var fullText = complete.FullText ?? "";
            var reasoning = complete.ThinkingText ?? "";

            // Think tags that reached the content anyway (backend without tag handling)
            string inlineThinking;
            fullText = SplitThinkTags(fullText, out inlineThinking);
            if (string.IsNullOrWhiteSpace(reasoning) && IsShowThoughtsEnabled && !string.IsNullOrWhiteSpace(inlineThinking))
                reasoning = inlineThinking;

            var processed = TrimMultiTurn(App.ExtensionManager.ProcessOutput(fullText) ?? "");
            processed = ReplaceIgnoreCase(processed, "{{user}}", _currentUserName);
            if (!string.IsNullOrWhiteSpace(charName))
                processed = ReplaceIgnoreCase(processed, "{{char}}", charName);

            // Expression sprite: clear first so a tagless message hides the previous sprite
            CurrentSpriteName = FindSpriteName(processed);
            var stripped = StripSpriteTags(processed);

            // Step 2: show the text and emit MESSAGE_RECEIVED before output filters run
            aiMsg.Content = stripped;
            aiMsg.Reasoning = string.IsNullOrWhiteSpace(reasoning) ? null : reasoning.Trim();
            aiMsg.Timestamp = DateTimeOffset.Now;

            if (mode == GenMode.Swipe && removed != null && removed.Count > 0)
            {
                // Old reply's swipes (or just its text), plus the new text as the last alternate
                var old = removed[0];
                var swipes = old.Alternates != null && old.Alternates.Count > 0
                    ? new List<string>(old.Alternates)
                    : new List<string> { old.Content ?? "" };
                if (old.Alternates != null && old.CurrentSwipeIndex >= 0 && old.CurrentSwipeIndex < swipes.Count)
                    swipes[old.CurrentSwipeIndex] = old.Content ?? "";
                else if (swipes.Count == 0 || swipes[swipes.Count - 1] != (old.Content ?? ""))
                    swipes.Add(old.Content ?? "");
                swipes.Add(stripped);
                aiMsg.Alternates = swipes;
                aiMsg.CurrentSwipeIndex = swipes.Count - 1;
                aiMsg.NotifySwipeChanged();
            }

            IsGenerating = false;

            var msgIndex = IndexOf(aiMsg);
            await PushExtensionContextAsync();
            if (mode == GenMode.Normal)
            {
                var payload = new JObject { ["text"] = stripped, ["index"] = msgIndex, ["isUser"] = false };
                await App.ExtensionManager.EmitJsonAsync("MESSAGE_RECEIVED", payload.ToString(Formatting.None));
            }

            // Step 3: JS output filters strip metadata tags from the displayed text
            var displayText = App.ExtensionManager.ApplyOutputFilters(stripped) ?? stripped;
            if (displayText != stripped)
            {
                aiMsg.Content = displayText;
                if (aiMsg.Alternates != null && aiMsg.Alternates.Count > 0 &&
                    aiMsg.CurrentSwipeIndex < aiMsg.Alternates.Count)
                    aiMsg.Alternates[aiMsg.CurrentSwipeIndex] = displayText;
            }
            aiMsg.RawContent = processed != displayText ? processed : null;

            // Step 4: refresh context (RawContent now set), persist headers
            await PushExtensionContextAsync();
            ApplyExtensionHeaders();
            UpdateContextEstimate();
            await App.ExtensionManager.EmitAsync("GENERATION_STOPPED");
            await SaveChatAsync();
            OnPropertyChanged(nameof(QuickReplyButtons));

            // Headers are set by extensions in response to MESSAGE_RECEIVED and arrive a moment later
            var headerTask = ReapplyHeadersLaterAsync(chatFileAtStart);

            if (mode == GenMode.Normal)
            {
                // Long-term memory: summarize when enough unsummarized chat has piled up
                TriggerMemorySummarizationIfNeeded();

                // Auto-play TTS for the new AI message
                try
                {
                    var ttsConfig = App.Settings.GetTtsConfig();
                    if (ttsConfig.Enabled && ttsConfig.AutoPlay && !string.IsNullOrWhiteSpace(displayText))
                    {
                        var charFile = _characterAvatar ?? ((character.Name ?? "unknown") + ".png");
                        var ttsTask = SpeakSafeAsync(displayText, charFile);
                    }
                }
                catch { }
            }

            // Auto-continue: if the response is shorter than the minimum length, request more
            if (mode == GenMode.Normal || mode == GenMode.Continue)
            {
                var estimatedTokens = App.ExtensionManager.TokenCounter.EstimateTokens(processed);
                if (_autoContinueEnabled && _autoContinueCount < 3 && estimatedTokens < _autoContinueMinLength)
                {
                    _autoContinueCount++;
                    var capturedFileName = _chatFileName; // V35: capture before delay
                    var continueTask = AutoContinueAfterDelayAsync(capturedFileName);
                }
            }
        }

        private async Task SpeakSafeAsync(string text, string charFile)
        {
            try { await _ttsManager.SpeakAsync(text, charFile); }
            catch (Exception ex) { DebugLogger.LogError("ChatViewModel", "TTS failed", ex); }
        }

        /// <summary>
        /// Remove &lt;think&gt;...&lt;/think&gt; blocks from model output and return them separately.
        /// An unterminated block runs to the end of the text.
        /// </summary>
        private static string SplitThinkTags(string text, out string thinking)
        {
            thinking = "";
            if (string.IsNullOrEmpty(text) || text.IndexOf("<think>", StringComparison.OrdinalIgnoreCase) < 0)
                return text ?? "";

            var content = new StringBuilder();
            var thought = new StringBuilder();
            var pos = 0;
            while (pos < text.Length)
            {
                var start = text.IndexOf("<think>", pos, StringComparison.OrdinalIgnoreCase);
                if (start < 0)
                {
                    content.Append(text, pos, text.Length - pos);
                    break;
                }
                content.Append(text, pos, start - pos);
                var bodyStart = start + "<think>".Length;
                var end = text.IndexOf("</think>", bodyStart, StringComparison.OrdinalIgnoreCase);
                if (end < 0)
                {
                    thought.Append(text, bodyStart, text.Length - bodyStart);
                    break;
                }
                thought.Append(text, bodyStart, end - bodyStart);
                pos = end + "</think>".Length;
            }
            thinking = thought.ToString().Trim();
            return content.ToString().TrimStart();
        }

        // ── Reasoning display ────────────────────────────────────────────────

        /// <summary>Hide/Show Reasoning: toggles the thinking blocks on all AI messages.</summary>
        public void ToggleReasoningBubbles()
        {
            ShowReasoningBubbles = !_showReasoningBubbles;
            foreach (var m in Messages)
                m.ReasoningBubblesEnabled = _showReasoningBubbles;
        }

        // ── Message operations ───────────────────────────────────────────────

        public async Task SwipeLeftAsync(ChatMessage msg)
        {
            if (msg == null || msg.IsUser || !msg.HasPrevSwipe) return;
            msg.SwipeLeft();
            msg.RawContent = null;
            msg.NotifySwipeChanged();
            await SaveChatAsync();
        }

        public async Task SwipeRightAsync(ChatMessage msg)
        {
            if (msg == null || msg.IsUser || !msg.HasNextSwipe) return;
            msg.SwipeRight();
            msg.RawContent = null;
            msg.NotifySwipeChanged();
            await SaveChatAsync();
        }

        public async Task EditMessageAsync(ChatMessage msg, string newContent)
        {
            if (msg == null) return;
            var idx = IndexOf(msg);
            if (idx < 0) return;
            var target = Messages[idx];
            // Edit in place (same as Kotlin's copy(content = ...)): everything else is kept
            target.Content = newContent ?? "";
            target.RawContent = null;
            if (target.Alternates != null && target.Alternates.Count > 0 &&
                target.CurrentSwipeIndex >= 0 && target.CurrentSwipeIndex < target.Alternates.Count)
                target.Alternates[target.CurrentSwipeIndex] = target.Content;
            UpdateContextEstimate();
            await PushExtensionContextAsync();
            await SaveChatAsync();
            var payload = new JObject { ["text"] = target.Content, ["index"] = idx, ["isUser"] = target.IsUser };
            await App.ExtensionManager.EmitJsonAsync(ExtensionEvents.MessageEdited, payload.ToString(Formatting.None));
        }

        public async Task DeleteMessageAsync(ChatMessage msg)
        {
            if (msg == null) return;
            var idx = IndexOf(msg);
            if (idx < 0) return;
            Messages.RemoveAt(idx);

            // Shift headers: drop the deleted index, move higher indexes down by one
            var shifted = new Dictionary<int, List<MessageHeaderEntry>>();
            foreach (var kv in App.Extensions.GetAllMessageHeaders())
            {
                if (kv.Key < idx) shifted[kv.Key] = kv.Value;
                else if (kv.Key > idx) shifted[kv.Key - 1] = kv.Value;
            }
            await App.ExtensionManager.ReplaceMessageHeadersAsync(shifted);

            UpdateContextEstimate();
            await PushExtensionContextAsync();
            await SaveChatAsync();
        }

        public async Task DeleteFromHereAsync(ChatMessage msg)
        {
            if (msg == null) return;
            var idx = IndexOf(msg);
            if (idx < 0) return;
            while (Messages.Count > idx)
                Messages.RemoveAt(Messages.Count - 1);

            // Keep only the headers before the cutoff
            var kept = new Dictionary<int, List<MessageHeaderEntry>>();
            foreach (var kv in App.Extensions.GetAllMessageHeaders())
                if (kv.Key < idx) kept[kv.Key] = kv.Value;
            await App.ExtensionManager.ReplaceMessageHeadersAsync(kept);

            UpdateContextEstimate();
            await PushExtensionContextAsync();
            await SaveChatAsync();
            // Notify extensions
            await App.ExtensionManager.EmitJsonAsync("MESSAGE_DELETED", idx.ToString());
        }

        public void ShowMessageActions(int messageIndex)
        {
            var payload = new JObject { ["messageIndex"] = messageIndex };
            var _ = App.ExtensionManager.EmitJsonAsync("MESSAGE_LONG_PRESSED", payload.ToString(Formatting.None));
        }

        public int GetMessageIndex(ChatMessage msg) => msg == null ? -1 : IndexOf(msg);
        public string EscapeJsonString(string s) => EscapeJson(s);

        /// <summary>True when this is the last character reply in the chat (Regenerate is offered on it).</summary>
        public bool IsLastAssistantMessage(ChatMessage msg)
        {
            if (msg == null || msg.IsUser) return false;
            var idx = IndexOf(msg);
            return idx >= 0 && idx == LastNonUserIndex();
        }

        private int IndexOf(ChatMessage msg)
        {
            for (int i = 0; i < Messages.Count; i++)
                if (Messages[i].Id == msg.Id) return i;
            return -1;
        }

        // ── Extension headers ────────────────────────────────────────────────

        /// <summary>
        /// Copy the headers extensions set for each message index onto the messages (so they are
        /// drawn and saved with the chat). A message the sandbox has no entry for ends up with
        /// no headers. Skipped while a chat is loading. Returns true if anything changed.
        /// </summary>
        private bool ApplyExtensionHeaders()
        {
            var changed = false;
            if (_suppressHeaderSync) return false;
            try
            {
                // Same as Android's persistExtensionHeaders: every message takes the sandbox's
                // current headers, and a message the sandbox has nothing for loses its headers
                // (cleared, or shifted away by a delete).
                var headers = App.Extensions.GetAllMessageHeaders();
                for (int i = 0; i < Messages.Count; i++)
                {
                    List<MessageHeaderEntry> entries;
                    if (!headers.TryGetValue(i, out entries) || entries == null)
                        entries = new List<MessageHeaderEntry>();
                    var msg = Messages[i];
                    if (!SameHeaders(msg.ExtensionHeaders, entries))
                    {
                        msg.ExtensionHeaders = new List<MessageHeaderEntry>(entries);
                        changed = true;
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("ChatViewModel", "Applying extension headers failed", ex);
            }
            return changed;
        }

        /// <summary>The sandbox changed its headers: copy them onto the messages and save.</summary>
        private void OnMessageHeadersChanged(object sender, EventArgs e)
        {
            RunOnUi(() =>
            {
                if (_disposed || _suppressHeaderSync || Messages.Count == 0) return;
                if (ApplyExtensionHeaders())
                {
                    var saveTask = SaveChatAsync();
                }
            });
        }

        private void OnExtensionStatusChanged(object sender, string message)
        {
            RunOnUi(() => { if (!_disposed) ExtensionStatusText = message ?? ""; });
        }

        /// <summary>Inline header buttons the extension registered (PT.registerHeaderButtons).</summary>
        public List<ExtensionAction> GetHeaderButtons(string extensionId)
            => App.Extensions.GetHeaderButtons().Where(a => a.ExtensionId == extensionId).ToList();

        /// <summary>Header menu items the extension registered (PT.registerHeaderMenu).</summary>
        public List<ExtensionAction> GetHeaderMenuItems(string extensionId)
            => App.Extensions.GetHeaderMenuItems().Where(a => a.ExtensionId == extensionId).ToList();

        /// <summary>Header long-pressed and the extension offers no buttons or menu: tell the extension.</summary>
        public void NotifyHeaderLongPressed(int messageIndex, string extensionId)
        {
            if (string.IsNullOrWhiteSpace(extensionId)) return;
            var payload = new JObject { ["messageIndex"] = messageIndex, ["extensionId"] = extensionId };
            var _ = App.ExtensionManager.EmitJsonAsync("HEADER_LONG_PRESSED", payload.ToString(Formatting.None));
        }

        /// <summary>A header button or header menu item was tapped.</summary>
        public Task OnHeaderActionClickedAsync(string action, string label)
        {
            var payload = new JObject { ["action"] = action ?? "", ["label"] = label ?? "" };
            return App.ExtensionManager.EmitJsonAsync("BUTTON_CLICKED", payload.ToString(Formatting.None));
        }

        private static bool SameHeaders(List<MessageHeaderEntry> a, List<MessageHeaderEntry> b)
        {
            if (a == null) a = new List<MessageHeaderEntry>();
            if (b == null) b = new List<MessageHeaderEntry>();
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                if (a[i].Text != b[i].Text || a[i].ExtensionId != b[i].ExtensionId ||
                    a[i].CollapsibleText != b[i].CollapsibleText) return false;
            }
            return true;
        }

        private async Task ReapplyHeadersLaterAsync(string chatFileAtStart)
        {
            try
            {
                await Task.Delay(800);
                if (_disposed || _chatFileName != chatFileAtStart) return;
                if (ApplyExtensionHeaders())
                    await SaveChatAsync();
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("ChatViewModel", "Header refresh failed", ex);
            }
        }

        // ── Author's Note ─────────────────────────────────────────────────────

        public void UpdateAuthorsNote(string content, int depth = 4, int interval = 1,
            int position = 0, int role = 0)
        {
            if (Messages.Count == 0) return;
            Messages[0].ChatMetadata = new ChatMessageMetadata
            {
                NotePrompt   = string.IsNullOrWhiteSpace(content) ? null : content,
                NoteInterval = interval,
                NoteDepth    = depth,
                NotePosition = position,
                NoteRole     = role
            };
            var _ = SaveChatAsync();
        }

        public ChatMessageMetadata GetAuthorsNote()
            => Messages.Count > 0 ? Messages[0].ChatMetadata : null;

        // ── Background ──────────────────────────────────────────────────────

        public async Task UploadBackgroundAsync(StorageFile file)
        {
            if (string.IsNullOrEmpty(_characterAvatar) || file == null) return;
            var success = await _backgroundStorage.SaveFromStorageFileAsync(_characterAvatar, file);
            if (success)
            {
                // Same path as before when replacing: force the page to reload the image
                _backgroundPath = null;
                BackgroundPath = _backgroundStorage.GetBackgroundPathOrNull(_characterAvatar);
            }
        }

        public void ClearBackground()
        {
            if (string.IsNullOrEmpty(_characterAvatar)) return;
            _backgroundStorage.DeleteBackground(_characterAvatar);
            BackgroundPath = null;
        }

        // ── Image Gallery ───────────────────────────────────────────────────

        public async Task<List<GalleryImage>> GetGalleryImagesAsync()
        {
            if (Character == null) return new List<GalleryImage>();
            var images = new List<GalleryImage>();
            var chats = await App.Chats.GetChatInfosAsync(Character.Name);
            foreach (var chatInfo in chats)
            {
                var chat = await App.Chats.LoadChatAsync(Character.Name, chatInfo.FileName);
                if (chat?.Messages == null) continue;
                for (int i = 0; i < chat.Messages.Count; i++)
                {
                    var path = chat.Messages[i].ImagePath;
                    if (string.IsNullOrEmpty(path)) continue;
                    var fullPath = Path.Combine(ApplicationData.Current.LocalFolder.Path, path);
                    if (!File.Exists(fullPath)) continue;
                    var ts = new FileInfo(fullPath).LastWriteTime.Ticks;
                    images.Add(new GalleryImage
                    {
                        ImagePath    = fullPath,
                        ChatFileName = chatInfo.FileName,
                        Timestamp    = ts,
                        MessageIndex = i
                    });
                }
            }
            images.Sort((a, b) => b.Timestamp.CompareTo(a.Timestamp));
            return images;
        }

        /// <summary>Save Image: copy a chat image to Pictures\PocketTavern. Returns false on failure.</summary>
        public async Task<bool> SaveImageToGalleryAsync(int messageIndex)
        {
            var msg = messageIndex >= 0 && messageIndex < Messages.Count ? Messages[messageIndex] : null;
            if (msg?.ImagePath == null) return false;
            var fullPath = Path.Combine(ApplicationData.Current.LocalFolder.Path, msg.ImagePath);
            if (!File.Exists(fullPath)) return false;
            return await SaveImageFileToGalleryAsync(fullPath);
        }

        public async Task<bool> SaveGalleryImageAsync(GalleryImage image)
        {
            if (image == null || !File.Exists(image.ImagePath)) return false;
            return await SaveImageFileToGalleryAsync(image.ImagePath);
        }

        private async Task<bool> SaveImageFileToGalleryAsync(string sourcePath)
        {
            try
            {
                var picturesLibrary = await StorageLibrary.GetLibraryAsync(KnownLibraryId.Pictures);
                var folder = picturesLibrary.SaveFolder;
                var pocketTavernFolder = await folder.CreateFolderAsync("PocketTavern",
                    CreationCollisionOption.OpenIfExists);
                var safeName = Character?.Name ?? "image";
                foreach (var c in Path.GetInvalidFileNameChars()) safeName = safeName.Replace(c, '_');
                var fileName = $"{safeName}_{DateTimeOffset.Now.ToUnixTimeMilliseconds()}.png";
                var bytes = await Task.Run(() =>
                {
                    try { return File.ReadAllBytes(sourcePath); }
                    catch { return null; }
                });
                if (bytes == null) return false;
                var destFile = await pocketTavernFolder.CreateFileAsync(fileName,
                    CreationCollisionOption.GenerateUniqueName);
                await FileIO.WriteBytesAsync(destFile, bytes);
                return true;
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("ChatViewModel", "Saving image failed", ex);
                return false;
            }
        }

        public Task DeleteGalleryImageAsync(GalleryImage image)
        {
            try
            {
                if (image != null && File.Exists(image.ImagePath))
                    File.Delete(image.ImagePath);
            }
            catch { }
            return Task.CompletedTask;
        }

        // ── Delete Character ─────────────────────────────────────────────────

        public async Task DeleteCharacterAsync()
        {
            if (Character == null || string.IsNullOrEmpty(_characterAvatar)) return;
            if (IsGenerating) StopGeneration();
            var chatDir = App.Chats.GetChatDir(Character.Name);
            try
            {
                if (Directory.Exists(chatDir))
                    Directory.Delete(chatDir, true);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("ChatViewModel", "Deleting chat folder failed", ex);
            }
            await App.Characters.DeleteCharacterAsync(_characterAvatar);
            _backgroundStorage.DeleteBackground(_characterAvatar);
        }

        // ── TTS ───────────────────────────────────────────────────────────────

        public async Task SpeakMessageAsync(ChatMessage msg)
        {
            if (msg == null) return;
            var charFile = _characterAvatar ?? $"{Character?.Name ?? "unknown"}.png";
            await _ttsManager.SpeakAsync(msg.Content, charFile);
        }

        public void StopTts() => _ttsManager.Stop();

        // ── Lore tracking (/scanlore) ────────────────────────────────────────

        /// <summary>
        /// Scan the last <paramref name="messageCount"/> messages for events worth recording in
        /// the linked group's world book, using the character's Lore Tracking hints.
        /// </summary>
        public async Task<ScanloreResult> RunScanloreAsync(int messageCount)
        {
            var result = new ScanloreResult();
            var character = Character;
            if (_groupId == null)
            {
                result.Error = "No group linked — /scanlore requires a group world book.";
                return result;
            }
            var loreHints = character?.LoreHints ?? "";
            if (string.IsNullOrWhiteSpace(loreHints))
            {
                result.Error = "No lore tracking hints set on this character. Edit the character and fill in the Lore Tracking field.";
                return result;
            }

            var all = new List<ChatMessage>(Messages);
            var recent = messageCount > 0 && all.Count > messageCount
                ? all.GetRange(all.Count - messageCount, messageCount)
                : (messageCount > 0 ? all : new List<ChatMessage>());
            var transcript = string.Join("\n", recent.Select(msg =>
            {
                var role = msg.IsNarrator ? "Narrator"
                    : msg.IsUser ? _currentUserName
                    : (character?.Name ?? "Character");
                var content = msg.Content ?? "";
                return role + ": " + (content.Length > 500 ? content.Substring(0, 500) : content);
            }));

            var extractionPrompt =
                "You are a lore extraction assistant. Read the following conversation excerpt and extract notable events worth recording in a shared world log.\n" +
                "\n" +
                "TRACKING CRITERIA:\n" +
                loreHints + "\n" +
                "\n" +
                "CONVERSATION:\n" +
                transcript + "\n" +
                "\n" +
                "OUTPUT FORMAT:\n" +
                "Return ONLY a numbered list of concise lore entries, one per line, in past tense.\n" +
                "Only include events that actually occurred in this conversation.\n" +
                "If nothing notable happened, return exactly: Nothing notable to record.\n" +
                "No preamble, no explanation. Just the numbered list.";

            try
            {
                var config = App.Settings.GetLlmConfig();
                var fullResponse = "";
                string error = null;
                List<JObject> oaiMessages = null;
                if (config.UsesChatCompletions)
                    oaiMessages = new List<JObject> { new JObject { ["role"] = "user", ["content"] = extractionPrompt } };

                var progress = new SyncProgress<StreamEvent>(evt =>
                {
                    if (evt is StreamEvent.Token t) fullResponse = t.Accumulated ?? fullResponse;
                    else if (evt is StreamEvent.Complete c) fullResponse = c.FullText ?? "";
                    else if (evt is StreamEvent.Error e) error = e.Message;
                });
                await _llm.GenerateAsync(extractionPrompt, config, null, progress, CancellationToken.None, null,
                    oaiMessages, null, showThoughts: false);

                if (error != null && string.IsNullOrWhiteSpace(fullResponse))
                {
                    result.Error = "Scan failed: " + error;
                    return result;
                }

                string unusedThinking;
                var entries = ParseScanloreResponse(SplitThinkTags(fullResponse, out unusedThinking));
                if (entries.Count == 0)
                    result.Error = "Nothing notable found in the last " + messageCount + " messages.";
                else
                    result.Entries = entries;
            }
            catch (Exception ex)
            {
                result.Error = "Scan failed: " + ex.Message;
            }
            return result;
        }

        private static List<string> ParseScanloreResponse(string raw)
        {
            var entries = new List<string>();
            if (string.IsNullOrWhiteSpace(raw)) return entries;
            if (raw.IndexOf("nothing notable", StringComparison.OrdinalIgnoreCase) >= 0) return entries;
            foreach (var rawLine in raw.Replace("\r\n", "\n").Split('\n'))
            {
                var line = rawLine.Trim();
                if (line.Length == 0) continue;
                // Strip leading "1. " "- " "* " etc.
                line = SafeReplace(line, @"^[\d]+\.\s*", "", RegexOptions.None);
                line = SafeReplace(line, @"^[-*•]\s*", "", RegexOptions.None).Trim();
                if (line.Length > 0) entries.Add(line);
            }
            return entries;
        }

        /// <summary>"Add to Book": append the confirmed entries to the group's world book.</summary>
        public async Task ConfirmScanloreAsync(List<string> entries)
        {
            var groupId = _groupId;
            if (groupId == null || entries == null) return;
            var clean = entries.Where(e => !string.IsNullOrWhiteSpace(e)).Select(e => e.Trim()).ToList();
            if (clean.Count == 0) return;
            try
            {
                foreach (var entry in clean)
                {
                    var updated = await GroupWorldBookService.AppendEntryAsync(groupId, entry);
                    if (updated != null) _worldBook = updated;
                }
                HasWorldBook = !string.IsNullOrWhiteSpace(_worldBook);
                var summary = clean.Count == 1 ? clean[0] : clean.Count + " entries";
                await InsertNarratorMessageAsync("* [World Book] Added: " + summary + " *");
            }
            catch (Exception ex)
            {
                ErrorMessage = "Failed to update world book: " + ex.Message;
            }
        }

        // ── Extension: hidden generation ──────────────────────────────────────

        private async Task DoHiddenGenerateAsync(string prompt, string cbId)
        {
            try
            {
                var config = App.Settings.GetLlmConfig();
                var preset = await App.Presets.GetActiveTextGenPresetAsync();

                // Build a context-aware prompt: include character info and recent chat history
                // so the LLM has full scene context for hidden generation.
                var messages = new List<ChatMessage>(Messages);
                var character = Character;
                var sb = new StringBuilder();

                // World book first: lore entries commonly hold the appearance details that
                // extensions (e.g. Scene Painter) need, and they live nowhere in the card fields.
                if (!string.IsNullOrWhiteSpace(_worldBook))
                    sb.Append("[Shared World Book]\n").Append(_worldBook).Append("\n\n");
                if (App.Settings.GetMemoryEnabled() && !string.IsNullOrWhiteSpace(_memoryBlock))
                    sb.Append("[Memory]\n").Append(_memoryBlock).Append("\n\n");

                if (character != null)
                {
                    sb.Append("Character: ").Append(character.Name).Append("\n");
                    // Untruncated: detailed cards put the appearance block at the END of a long
                    // description, so head-truncation dropped exactly what an image prompt needs.
                    if (!string.IsNullOrWhiteSpace(character.Description))
                        sb.Append("Description: ").Append(character.Description).Append("\n");
                    if (!string.IsNullOrWhiteSpace(character.Personality))
                        sb.Append("Personality: ").Append(character.Personality).Append("\n");
                    if (!string.IsNullOrWhiteSpace(character.Scenario))
                        sb.Append("Scenario: ").Append(character.Scenario).Append("\n");
                    sb.Append("\n");
                }
                if (!string.IsNullOrWhiteSpace(_personaDescription))
                    sb.Append(_currentUserName).Append(" (user): ").Append(_personaDescription).Append("\n\n");

                // Recent messages for context (up to 20, 2000 chars each)
                var recent = messages.Count > 20 ? messages.GetRange(messages.Count - 20, 20) : messages;
                if (recent.Count > 0)
                {
                    sb.Append("Recent conversation:\n");
                    foreach (var msg in recent)
                    {
                        var role = msg.IsUser ? _currentUserName : (character?.Name ?? "Assistant");
                        var text = msg.RawContent ?? msg.Content ?? "";
                        sb.Append(role).Append(": ")
                          .Append(text.Length > 2000 ? text.Substring(0, 2000) : text).Append("\n");
                    }
                    sb.Append("\n");
                }
                sb.Append(prompt);
                var contextPrompt = sb.ToString();

                // Text completion backends: wrap with the instruct template so the model knows
                // it has to answer. Without this it sees a finished document and emits EOS.
                var finalPrompt = contextPrompt;
                if (!config.UsesChatCompletions)
                {
                    InstructTemplate instruct = null;
                    try
                    {
                        var instructName = App.Settings.GetSelectedInstructPreset();
                        if (!string.IsNullOrEmpty(instructName))
                            instruct = await App.Presets.GetInstructTemplateAsync(instructName);
                    }
                    catch { }

                    finalPrompt = instruct != null
                        ? (instruct.InputSequence ?? "") + contextPrompt + (instruct.InputSuffix ?? "") + (instruct.OutputSequence ?? "")
                        : contextPrompt + "\n\nResponse:\n";
                }

                // Reasoning models emit thinking tokens first; LlmService gives hidden requests a
                // 4096-token budget and logs when only reasoning came back.
                var result = await _llm.GenerateHiddenAsync(config, preset, finalPrompt);
                string unusedThinking;
                var text2 = SplitThinkTags(result?.Text ?? "", out unusedThinking);
                await App.Extensions.ResolveHiddenGenerateAsync(cbId, text2);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("ChatViewModel", "Hidden generation failed", ex);
                try { await App.Extensions.ResolveHiddenGenerateAsync(cbId, ""); } catch { }
            }
        }

        // ── Extension: image generation ───────────────────────────────────────

        private void SetImageGenProgress(double? progress)
        {
            if (progress == null)
            {
                IsImageGenRunning = false;
                ImageGenProgress = 0;
                ImageGenStatusText = "";
                return;
            }
            var p = Math.Max(0, Math.Min(1, progress.Value));
            ImageGenProgress = p;
            ImageGenStatusText = "Generating image... " + (int)(p * 100) + "%";
            IsImageGenRunning = true;
        }

        /// <summary>Run one image generation with progress shown in chat. Returns base64, or "" on failure.</summary>
        private async Task<string> RunImageGenerationAsync(ImageGenService imgSvc, ForgeGenerationParams parameters)
        {
            var resultBase64 = "";
            string errorMessage = null;
            var finished = false;

            _imageGenCts?.Cancel();
            var cts = new CancellationTokenSource();
            _imageGenCts = cts;

            SetImageGenProgress(0);
            try
            {
                var progress = new SyncProgress<GenerationState>(s =>
                {
                    if (s is GenerationState.Complete c) resultBase64 = c.ImageBase64 ?? "";
                    else if (s is GenerationState.Error e) errorMessage = e.Message ?? "Unknown error";
                    else if (s is GenerationState.InProgress p)
                    {
                        var value = (double)p.Progress;
                        RunOnUi(() => { if (!finished) SetImageGenProgress(value); });
                    }
                });
                await imgSvc.GenerateAsync(parameters, progress, cts.Token);
            }
            catch (Exception ex)
            {
                if (!cts.IsCancellationRequested) errorMessage = ex.Message;
            }
            finally
            {
                finished = true;
                if (ReferenceEquals(_imageGenCts, cts)) _imageGenCts = null;
                SetImageGenProgress(null);
            }

            if (errorMessage != null && !cts.IsCancellationRequested)
                ErrorMessage = "Image generation failed: " + errorMessage;
            return resultBase64 ?? "";
        }

        private async Task DoExtensionImageGenerateAsync(string prompt, string optionsJson, string cbId)
        {
            try
            {
                var imageConfig = App.Settings.GetImageGenConfig();
                if (!imageConfig.Enabled)
                {
                    DebugLogger.Log("[ImageGen] extension requested an image but image generation is turned off");
                    await App.Extensions.ResolveImageGenerateAsync(cbId, "");
                    return;
                }

                // optionsJson may override width, height, negativePrompt, seed, sourceImageBase64
                // (img2img — dropped with a log line when the backend has none) and denoisingStrength.
                var imgSvc = new ImageGenService(App.Settings);
                var parameters = imgSvc.BuildExtensionParams(prompt, optionsJson);

                var resultBase64 = await RunImageGenerationAsync(imgSvc, parameters);
                await App.Extensions.ResolveImageGenerateAsync(cbId, resultBase64);
            }
            catch (Exception ex)
            {
                SetImageGenProgress(null);
                ErrorMessage = "Image generation failed: " + ex.Message;
                try { await App.Extensions.ResolveImageGenerateAsync(cbId, ""); } catch { }
            }
        }

        // ── Extension: insert message ─────────────────────────────────────────

        private async Task DoExtensionInsertMessageAsync(string content, string optionsJson)
        {
            JObject options;
            try { options = JObject.Parse(optionsJson); }
            catch { options = new JObject(); }

            var type        = options.Value<string>("type") ?? "narrator";
            var imageBase64 = options.Value<string>("imageBase64") ?? "";

            if (type == "image")
            {
                if (string.IsNullOrWhiteSpace(imageBase64)) return;
                var imagePath = await SaveExtensionImageAsync(imageBase64);
                if (imagePath != null)
                {
                    var imgMsg = new ChatMessage
                    {
                        Content    = content ?? "",
                        IsUser     = false,
                        IsNarrator = true,
                        ImagePath  = imagePath
                    };
                    Messages.Add(imgMsg);
                    await SaveChatAsync();
                }
            }
            else if (!string.IsNullOrWhiteSpace(content))
            {
                await InsertNarratorMessageAsync(content);
            }
        }

        /// <summary>Save a base64 image under chat_images\{chat} and return the path relative to LocalFolder.</summary>
        private async Task<string> SaveExtensionImageAsync(string base64)
        {
            var chatFolder = _chatFileName ?? "default";
            return await Task.Run(() =>
            {
                try
                {
                    var imageBytes = Convert.FromBase64String(base64);
                    var chatImages = Path.Combine(ApplicationData.Current.LocalFolder.Path,
                        "chat_images", chatFolder);
                    Directory.CreateDirectory(chatImages);
                    var filename = $"{DateTimeOffset.Now.ToUnixTimeMilliseconds()}.png";
                    File.WriteAllBytes(Path.Combine(chatImages, filename), imageBytes);
                    // Path relative to LocalFolder
                    return Path.Combine("chat_images", chatFolder, filename);
                }
                catch (Exception ex)
                {
                    DebugLogger.LogError("ChatViewModel", "Saving chat image failed", ex);
                    return null;
                }
            });
        }

        // ── Event handlers ────────────────────────────────────────────────────

        private void OnButtonSetsChanged(object sender, EventArgs e) => RunOnUi(RefreshQuickReplyButtons);

        /// <summary>Raised when extensions change their header buttons, header menus or message actions.</summary>
        public event EventHandler ExtensionActionsChanged;

        private void OnActionSetsChanged(object sender, EventArgs e)
        {
            RunOnUi(() =>
            {
                if (_disposed) return;
                try { ExtensionActionsChanged?.Invoke(this, EventArgs.Empty); } catch { }
            });
        }

        /// <summary>Message menu entries registered by extensions (PT.registerMessageActions).</summary>
        public List<ExtensionAction> GetMessageActions() => App.Extensions.GetMessageActions();

        /// <summary>
        /// A quick reply button's auto-trigger fired: send it the way a tap would, when a
        /// character is open and nothing is generating.
        /// </summary>
        private async void OnQuickReplyAutoTriggered(object sender, QuickReplyButton button)
        {
            try
            {
                if (_disposed || Character == null || IsGenerating || button == null) return;
                await SendQuickReplyAsync(button);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("ChatViewModel", "Quick reply auto-trigger failed", ex);
            }
        }

        /// <summary>
        /// The system took the background keep-alive away (the app may be suspended next). Android's
        /// counterpart is the foreground service being killed: nothing can keep the request alive,
        /// so save what has streamed so far. If the request then dies, the normal error path
        /// clears IsGenerating; if the app comes back in time, the reply simply finishes.
        /// </summary>
        private void OnKeepAliveRevoked(object sender, KeepAliveRevokedEventArgs e)
        {
            RunOnUi(() =>
            {
                try
                {
                    if (_disposed) return;
                    var streaming = _streamingMessage;
                    if (streaming != null && !string.IsNullOrWhiteSpace(streaming.Content))
                    {
                        var saveTask = SaveChatAsync();
                    }
                }
                catch (Exception ex)
                {
                    DebugLogger.LogError("ChatViewModel", "Saving after keep-alive loss failed", ex);
                }
            });
        }

        private async void OnExtensionMessageSend(object sender, string text)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(text) || IsGenerating) return;
                await SendTextAsync(text);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("ChatViewModel", "Extension send failed", ex);
            }
        }

        private async void OnHiddenGenerateRequested(object sender, HiddenGenerateRequest req)
        {
            try { await DoHiddenGenerateAsync(req.Prompt, req.CbId); }
            catch (Exception ex) { DebugLogger.LogError("ChatViewModel", "Hidden generate failed", ex); }
        }

        private async void OnImageGenerateRequested(object sender, ImageGenerateRequest req)
        {
            try { await DoExtensionImageGenerateAsync(req.Prompt, req.OptionsJson, req.CbId); }
            catch (Exception ex) { DebugLogger.LogError("ChatViewModel", "Extension image generate failed", ex); }
        }

        private async void OnInsertMessageRequested(object sender, InsertMessageRequest req)
        {
            try { await DoExtensionInsertMessageAsync(req.Content, req.OptionsJson); }
            catch (Exception ex) { DebugLogger.LogError("ChatViewModel", "Extension insert failed", ex); }
        }

        public bool IsImageGenEnabled => App.Settings.GetImageGenConfig().Enabled;

        /// <summary>Image button: generate an image from the character description and the last reply.</summary>
        public async Task GenerateImageDirectAsync()
        {
            if (IsGenerating || IsImageGenRunning || _character == null) return;
            var imageConfig = App.Settings.GetImageGenConfig();
            if (!imageConfig.Enabled) return;

            // Build prompt from character description + last assistant message for context
            var promptParts = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(_character.Description))
                promptParts.Append(_character.Description.Length > 200
                    ? _character.Description.Substring(0, 200)
                    : _character.Description);

            var lastAssistant = Messages.LastOrDefault(m => !m.IsUser && !m.IsNarrator);
            if (lastAssistant != null && !string.IsNullOrWhiteSpace(lastAssistant.Content))
            {
                var snippet = lastAssistant.Content.Length > 150
                    ? lastAssistant.Content.Substring(0, 150)
                    : lastAssistant.Content;
                if (promptParts.Length > 0) promptParts.Append(", ");
                promptParts.Append(snippet);
            }

            var prompt = promptParts.Length > 0 ? promptParts.ToString() : _character.Name;

            try
            {
                var imgSvc = new ImageGenService(App.Settings);
                var parameters = imgSvc.BuildParams(prompt);
                var resultBase64 = await RunImageGenerationAsync(imgSvc, parameters);

                if (!string.IsNullOrEmpty(resultBase64))
                {
                    var imagePath = await SaveExtensionImageAsync(resultBase64);
                    if (imagePath != null)
                    {
                        var msg = new ChatMessage
                        {
                            IsUser     = false,
                            IsNarrator = true,
                            Content    = "",
                            ImagePath  = imagePath,
                            Timestamp  = DateTimeOffset.Now
                        };
                        Messages.Add(msg);
                        await SaveChatAsync();
                    }
                }
            }
            catch (Exception ex)
            {
                SetImageGenProgress(null);
                ErrorMessage = "Image generation failed: " + ex.Message;
            }
        }

        // ── Extension context ─────────────────────────────────────────────────

        private async Task PushExtensionContextAsync()
        {
            try
            {
                var ctx = new JObject();

                if (Character != null)
                {
                    ctx["character"] = new JObject
                    {
                        ["name"] = Character.Name ?? "",
                        ["description"] = Character.Description ?? "",
                        ["personality"] = Character.Personality ?? "",
                        ["scenario"] = Character.Scenario ?? ""
                    };
                }

                var recent = new JArray();
                var msgList = new List<ChatMessage>(Messages);
                for (int i = 0; i < msgList.Count; i++)
                {
                    var msg = msgList[i];
                    recent.Add(new JObject
                    {
                        ["index"] = i,
                        ["text"] = msg.RawContent ?? msg.Content ?? "",
                        ["isUser"] = msg.IsUser
                    });
                }
                ctx["recentMessages"] = recent;
                ctx["personaName"] = _currentUserName ?? "User";
                ctx["apiType"] = App.Settings.GetLlmConfig().DisplayName ?? "";

                await App.ExtensionManager.UpdateContextAsync(ctx.ToString(Formatting.None));

                var headers = App.Extensions.GetMessageHeaders()
                    .ToDictionary(kv => kv.Key, kv => kv.Value);
                await App.Extensions.PushMessageHeadersAsync(headers);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("ChatViewModel", "Pushing extension context failed", ex);
            }
        }

        // ── Helpers ───────────────────────────────────────────────────────────

        private string ApplyMacros(string text)
        {
            if (text == null) return "";
            var personaName = _currentUserName;
            var charName = Character?.Name ?? "";
            var result = ReplaceIgnoreCase(text, "{{char}}", charName);
            result = ReplaceIgnoreCase(result, "{{charname}}", charName);
            result = ReplaceIgnoreCase(result, "{{user}}", personaName);
            result = ReplaceIgnoreCase(result, "{{username}}", personaName);
            return result;
        }

        /// <summary>Literal, case-insensitive replace (no regex).</summary>
        private static string ReplaceIgnoreCase(string text, string oldValue, string newValue)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(oldValue)) return text ?? "";
            if (newValue == null) newValue = "";
            var idx = text.IndexOf(oldValue, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return text;
            var sb = new StringBuilder(text.Length);
            var pos = 0;
            while (idx >= 0)
            {
                sb.Append(text, pos, idx - pos);
                sb.Append(newValue);
                pos = idx + oldValue.Length;
                idx = text.IndexOf(oldValue, pos, StringComparison.OrdinalIgnoreCase);
            }
            sb.Append(text, pos, text.Length - pos);
            return sb.ToString();
        }

        /// <summary>Regex replace with a timeout; returns the input unchanged on timeout or a bad pattern (V31).</summary>
        private static string SafeReplace(string text, string pattern, string replacement, RegexOptions options)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(pattern)) return text ?? "";
            try { return Regex.Replace(text, pattern, replacement ?? "", options, RegexTimeout); }
            catch (RegexMatchTimeoutException) { return text; }
            catch (ArgumentException) { return text; }
        }

        /// <summary>
        /// Strips any multi-turn continuation the model generated past its own response.
        /// Cuts at the first occurrence of a user-role marker on its own line.
        /// </summary>
        private string TrimMultiTurn(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            var personaName = (_currentUserName ?? "").Trim();
            var extras = !string.IsNullOrEmpty(personaName) && personaName != "User"
                ? "|" + Regex.Escape(personaName)
                : "";
            var pattern = $@"\n\s*(User|You|Human{extras})\s*:";
            try
            {
                var match = Regex.Match(text, pattern, RegexOptions.None, RegexTimeout);
                if (!match.Success) return text;
                return text.Substring(0, match.Index).TrimEnd();
            }
            catch (RegexMatchTimeoutException) { return text; }
            catch (ArgumentException) { return text; }
        }

        /// <summary>Context usage estimate shown under the chat: card fields + messages, chars / 4.</summary>
        private void UpdateContextEstimate()
        {
            var chars = 0;
            var character = Character;
            if (character != null)
            {
                chars += (character.Description ?? "").Length + (character.Personality ?? "").Length +
                         (character.Scenario ?? "").Length + (character.SystemPrompt ?? "").Length;
            }
            foreach (var m in Messages) chars += (m.Content ?? "").Length;
            ContextUsedTokens = chars / 4;
        }

        // ── Message search ────────────────────────────────────────────────────

        public string SearchResultText { get; private set; } = "";

        public void SearchMessages(string query)
        {
            _searchResults.Clear();
            _searchIndex = -1;
            if (!string.IsNullOrWhiteSpace(query))
            {
                for (int i = 0; i < _messages.Count; i++)
                    if (_messages[i].Content?.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                        _searchResults.Add(i);
                // Start at the newest match
                if (_searchResults.Count > 0) _searchIndex = _searchResults.Count - 1;
            }
            UpdateSearchResultText();
        }

        public int SearchNext()
        {
            if (_searchResults.Count == 0) return -1;
            _searchIndex = (_searchIndex + 1) % _searchResults.Count;
            UpdateSearchResultText();
            return _searchResults[_searchIndex];
        }

        public int SearchPrev()
        {
            if (_searchResults.Count == 0) return -1;
            _searchIndex = (_searchIndex - 1 + _searchResults.Count) % _searchResults.Count;
            UpdateSearchResultText();
            return _searchResults[_searchIndex];
        }

        public int CurrentSearchMessageIndex()
        {
            if (_searchIndex < 0 || _searchIndex >= _searchResults.Count) return -1;
            return _searchResults[_searchIndex];
        }

        private void UpdateSearchResultText()
        {
            SearchResultText = _searchResults.Count == 0
                ? ""
                : $"{_searchIndex + 1}/{_searchResults.Count}";
            OnPropertyChanged(nameof(SearchResultText));
        }

        private static string EscapeJson(string s)
        {
            if (s == null) return "";
            var quoted = JsonConvert.SerializeObject(s);
            return quoted.Substring(1, quoted.Length - 2);
        }

        // ── Long-term memory ──────────────────────────────────────────────────

        /// <summary>The running summary given to the AI as context (memory editor).</summary>
        public string GetMemoryBlock() => _memoryBlock ?? "";

        /// <summary>
        /// Save an edited (or cleared) memory block. The summarized-turn count is left as-is, so
        /// editing or clearing won't force a full re-summarization of past turns.
        /// </summary>
        public async Task SaveMemoryBlockAsync(string block)
        {
            _memoryBlock = block ?? "";
            if (Character == null || string.IsNullOrEmpty(_chatFileName)) return;
            try
            {
                await App.Chats.SaveChatMemoryAsync(Character.Name, _chatFileName, _memoryBlock, _summarizedTurnCount);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("ChatViewModel", "Saving memory failed", ex);
                ErrorMessage = "Failed to save memory: " + ex.Message;
            }
        }

        public Task ClearMemoryBlockAsync() => SaveMemoryBlockAsync("");

        private void TriggerMemorySummarizationIfNeeded()
        {
            if (_memorySummarizing) return;
            if (!App.Settings.GetMemoryEnabled()) return;
            if (Character == null || string.IsNullOrEmpty(_chatFileName)) return;

            var msgs = new List<ChatMessage>(Messages);
            var skip = Math.Max(0, Math.Min(_summarizedTurnCount, msgs.Count));
            var unsummarized = msgs.Skip(skip).Select(m => m.Clone()).ToList();

            int charCount = unsummarized.Sum(m => (m.Content ?? "").Length);
            if (charCount < SummarizeHistoryService.SummarizeThresholdChars) return;

            var config = App.Settings.GetLlmConfig();
            var charName = Character.Name;
            var chatFile = _chatFileName;
            var newCount = msgs.Count;
            var blockAtStart = _memoryBlock ?? "";

            _memorySummarizing = true;
            Task.Run(async () =>
            {
                try
                {
                    var summary = await SummarizeHistoryService.SummarizeAsync(unsummarized, config);
                    if (string.IsNullOrWhiteSpace(summary)) return;

                    var newBlock = string.IsNullOrWhiteSpace(blockAtStart) ? summary : blockAtStart + "\n" + summary;

                    // Compact when the accumulated block outgrows its budget — otherwise marathon
                    // chats build an ever-growing [Memory] preamble. On a failed compaction keep
                    // the uncompacted block; never lose memory.
                    if (newBlock.Length > SummarizeHistoryService.MemoryBlockCompactChars)
                    {
                        var compacted = await SummarizeHistoryService.CompactAsync(newBlock, config);
                        if (!string.IsNullOrWhiteSpace(compacted))
                        {
                            DebugLogger.Log($"ChatViewModel: memory compacted {newBlock.Length} -> {compacted.Length} chars");
                            newBlock = compacted;
                        }
                    }

                    await App.Chats.SaveChatMemoryAsync(charName, chatFile, newBlock, newCount);
                    DebugLogger.Log($"ChatViewModel: memory summarized {newCount} turns, block={newBlock.Length} chars");

                    var finalBlock = newBlock;
                    RunOnUi(() =>
                    {
                        // Only adopt it if the user is still in the chat it was made for
                        if (_chatFileName != chatFile) return;
                        _memoryBlock = finalBlock;
                        _summarizedTurnCount = newCount;
                    });
                }
                catch (Exception ex)
                {
                    // Memory block and turn count intentionally unchanged (V30)
                    DebugLogger.LogError("ChatViewModel", "Memory summarization failed", ex);
                }
                finally
                {
                    _memorySummarizing = false;
                }
            });
        }

        private async Task SaveChatAsync()
        {
            if (Character == null) return;
            if (_chatFileName == null)
                _chatFileName = App.Chats.CreateChatFileName(Character.Name ?? "chat");
            var fileName = _chatFileName;
            var charName = Character.Name;
            // Never persist a still-empty streaming placeholder
            var list = new List<ChatMessage>(Messages)
                .Where(m => !(ReferenceEquals(m, _streamingMessage) && string.IsNullOrWhiteSpace(m.Content)))
                .ToList();
            await _saveLock.WaitAsync();
            try
            {
                await App.Chats.SaveChatAsync(charName, fileName, list);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("ChatViewModel", "Saving chat failed", ex);
            }
            finally
            {
                _saveLock.Release();
            }
        }
    }

    public class GalleryImage
    {
        public string ImagePath    { get; set; }
        public string ChatFileName { get; set; }
        public long   Timestamp    { get; set; }
        public int    MessageIndex { get; set; }
    }

    internal sealed class SyncProgress<T> : IProgress<T>
    {
        private readonly Action<T> _callback;
        public SyncProgress(Action<T> callback) => _callback = callback;
        void IProgress<T>.Report(T value) => _callback(value);
    }
}
