using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PocketTavern.UWP.Data;
using PocketTavern.UWP.Models;

namespace PocketTavern.UWP.Services
{
    /// <summary>Event names shared by native and JavaScript extensions (Android's ExtensionEvent enum).</summary>
    public static class ExtensionEvents
    {
        public const string MessageSent         = "MESSAGE_SENT";
        public const string MessageReceived     = "MESSAGE_RECEIVED";
        public const string MessageEdited       = "MESSAGE_EDITED";
        public const string MessageDeleted      = "MESSAGE_DELETED";
        public const string GenerationStarted   = "GENERATION_STARTED";
        public const string GenerationStopped   = "GENERATION_STOPPED";
        public const string ChatChanged         = "CHAT_CHANGED";
        /// <summary>A new chat was created (first message not yet sent).</summary>
        public const string ChatStarted         = "CHAT_STARTED";
        public const string CharacterChanged    = "CHARACTER_CHANGED";
        /// <summary>Card loaded (fires after CHAT_CHANGED, with vars ready).</summary>
        public const string CharacterLoaded     = "CHARACTER_LOADED";
        public const string PromptAboutToBuild  = "PROMPT_ABOUT_TO_BUILD";
        public const string PromptBeforeSend    = "PROMPT_BEFORE_SEND";
        public const string ButtonClicked       = "BUTTON_CLICKED";
        public const string HeaderLongPressed   = "HEADER_LONG_PRESSED";
        public const string MessageLongPressed  = "MESSAGE_LONG_PRESSED";

        /// <summary>The events a quick reply button can be auto-triggered by.</summary>
        public static readonly IReadOnlyList<string> Triggerable = new[]
        {
            ChatChanged, MessageReceived, MessageSent, GenerationStopped
        };
    }

    // ── Quick Reply ───────────────────────────────────────────────────────────

    /// <summary>Native Quick Reply extension. Mirrors Android's QuickReplyExtension.</summary>
    public class QuickReplyExtension
    {
        public const string ExtensionId = "quick_reply";
        public string Id => ExtensionId;
        public string DisplayName => "Quick Reply";

        private readonly QuickReplyStorage _storage = new QuickReplyStorage();
        private List<QuickReplyPreset> _presets = new List<QuickReplyPreset>();
        private bool _enabled = true;
        private bool _loaded;

        internal QuickReplyExtension()
        {
            QuickReplyStorage.Changed += (s, e) => { _loaded = false; RaiseButtonsChanged(); };
        }

        public bool Enabled { get { EnsureLoaded(); return _enabled; } }

        public IReadOnlyList<QuickReplyPreset> Presets { get { EnsureLoaded(); return _presets; } }

        /// <summary>Flat list of the buttons of every enabled preset — what the chat UI shows.</summary>
        public List<QuickReplyButton> ActiveButtons
        {
            get
            {
                EnsureLoaded();
                return _enabled
                    ? _presets.Where(p => p.Enabled).SelectMany(p => p.Buttons).ToList()
                    : new List<QuickReplyButton>();
            }
        }

        /// <summary>Raised when the enabled switch or the presets change.</summary>
        public event EventHandler ActiveButtonsChanged;

        /// <summary>
        /// Raised (on the UI thread, after the event that caused it has been fully dispatched)
        /// whenever one of a button's auto-triggers fires. The chat view model should send the
        /// button the same way a tap would, if a character is open and nothing is generating.
        /// </summary>
        public event EventHandler<QuickReplyButton> AutoTriggered;

        public void Load()
        {
            _enabled = App.Settings.GetExtQuickReplyEnabled();
            try { _presets = _storage.Load() ?? new List<QuickReplyPreset>(); }
            catch { _presets = new List<QuickReplyPreset>(); }
            _loaded = true;
        }

        public void SetEnabled(bool value)
        {
            EnsureLoaded();
            _enabled = value;
            App.Settings.SetExtQuickReplyEnabled(value);
            RaiseButtonsChanged();
        }

        public void SavePresets(List<QuickReplyPreset> presets)
        {
            _presets = presets ?? new List<QuickReplyPreset>();
            _loaded = true;
            _storage.Save(_presets); // raises QuickReplyStorage.Changed → ActiveButtonsChanged
        }

        /// <summary>The buttons whose auto-triggers contain <paramref name="eventName"/>.</summary>
        public List<QuickReplyButton> GetAutoTriggerButtons(string eventName)
        {
            EnsureLoaded();
            if (!_enabled || string.IsNullOrEmpty(eventName)) return new List<QuickReplyButton>();
            return _presets.Where(p => p.Enabled)
                           .SelectMany(p => p.Buttons)
                           .Where(b => b.AutoTriggers != null && b.AutoTriggers.Contains(eventName))
                           .ToList();
        }

        internal void OnEvent(string eventName, CoreDispatcher dispatcher)
        {
            if (AutoTriggered == null || !ExtensionEvents.Triggerable.Contains(eventName)) return;
            var buttons = GetAutoTriggerButtons(eventName);
            if (buttons.Count == 0) return;

            // Deliver after the current call stack unwinds, like Android's autoTriggerFlow: the view
            // model has then finished the work that raised the event (e.g. IsGenerating is settled).
            if (dispatcher == null)
            {
                foreach (var b in buttons) RaiseAutoTriggered(b);
                return;
            }
            var ignored = dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
            {
                foreach (var b in buttons) RaiseAutoTriggered(b);
            });
        }

        private void RaiseAutoTriggered(QuickReplyButton button)
        {
            try { AutoTriggered?.Invoke(this, button); }
            catch (Exception ex) { DebugLogger.Log($"[QuickReply] auto-trigger handler failed: {ex.Message}", LogLevel.Error); }
        }

        private void RaiseButtonsChanged()
        {
            try { ActiveButtonsChanged?.Invoke(this, EventArgs.Empty); }
            catch (Exception ex) { DebugLogger.Log($"[QuickReply] {ex.Message}", LogLevel.Error); }
        }

        private void EnsureLoaded() { if (!_loaded) Load(); }
    }

    // ── Regex ─────────────────────────────────────────────────────────────────

    /// <summary>Native Regex extension. Mirrors Android's RegexExtension.</summary>
    public class RegexExtension
    {
        public const string ExtensionId = "regex";
        public string Id => ExtensionId;
        public string DisplayName => "Regex";

        private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(2000);

        private readonly RegexStorage _storage = new RegexStorage();
        private List<RegexRule> _rules = new List<RegexRule>();
        private bool _enabled = true;
        private bool _loaded;

        internal RegexExtension()
        {
            RegexStorage.Changed += (s, e) => _loaded = false;
        }

        public bool Enabled { get { EnsureLoaded(); return _enabled; } }
        public IReadOnlyList<RegexRule> Rules { get { EnsureLoaded(); return _rules; } }

        public void Load()
        {
            _enabled = App.Settings.GetExtRegexEnabled();
            try { _rules = _storage.Load() ?? new List<RegexRule>(); }
            catch { _rules = new List<RegexRule>(); }
            _loaded = true;
        }

        public void SetEnabled(bool value)
        {
            EnsureLoaded();
            _enabled = value;
            App.Settings.SetExtRegexEnabled(value);
        }

        public void SaveRules(List<RegexRule> rules)
        {
            _rules = rules ?? new List<RegexRule>();
            _loaded = true;
            _storage.Save(_rules);
        }

        /// <summary>Apply all enabled output rules to a received AI message.</summary>
        public string ProcessOutput(string text) => Enabled ? ApplyRules(text, applyToOutput: true) : text;

        /// <summary>Apply all enabled input rules to a user message before sending.</summary>
        public string ProcessInput(string text) => Enabled ? ApplyRules(text, applyToOutput: false) : text;

        private string ApplyRules(string text, bool applyToOutput)
        {
            if (string.IsNullOrEmpty(text)) return text;
            var result = text;
            foreach (var rule in _rules.ToList())
            {
                if (rule == null || !rule.Enabled) continue;
                if (!(applyToOutput ? rule.ApplyToOutput : rule.ApplyToInput)) continue;
                if (string.IsNullOrEmpty(rule.Pattern)) continue;
                try
                {
                    var options = rule.CaseInsensitive ? RegexOptions.IgnoreCase : RegexOptions.None;
                    result = rule.IsRegex
                        ? Regex.Replace(result, rule.Pattern, ToDotNetReplacement(rule.Replacement), options, Timeout)
                        // Plain text: escape both sides so nothing is treated as a pattern or a group reference
                        : Regex.Replace(result, Regex.Escape(rule.Pattern),
                              (rule.Replacement ?? "").Replace("$", "$$"), options, Timeout);
                }
                catch (RegexMatchTimeoutException) { /* V31: keep the text unchanged */ }
                catch (ArgumentException) { /* malformed pattern — skip silently */ }
            }
            return result;
        }

        /// <summary>
        /// Android's replacement strings use Java syntax, where a literal "$" is written "\$" and a
        /// literal "\" is written "\\". Convert those two escapes to .NET's ("$$" and "\"), so rules
        /// behave the same on both platforms. Group references ($1, ${name}) need no conversion.
        /// </summary>
        private static string ToDotNetReplacement(string replacement)
        {
            if (string.IsNullOrEmpty(replacement)) return "";
            if (replacement.IndexOf('\\') < 0) return replacement;
            var sb = new StringBuilder(replacement.Length);
            for (int i = 0; i < replacement.Length; i++)
            {
                var c = replacement[i];
                if (c == '\\' && i + 1 < replacement.Length)
                {
                    var next = replacement[++i];
                    sb.Append(next == '$' ? "$$" : next.ToString());
                }
                else sb.Append(c);
            }
            return sb.ToString();
        }

        private void EnsureLoaded() { if (!_loaded) Load(); }
    }

    // ── Token Counter ─────────────────────────────────────────────────────────

    /// <summary>Native Token Counter extension. Mirrors Android's TokenCounterExtension.</summary>
    public class TokenCounterExtension
    {
        public const string ExtensionId = "token_counter";
        public string Id => ExtensionId;
        public string DisplayName => "Token Counter";

        /// <summary>Off by default (non-intrusive).</summary>
        public bool Enabled => App.Settings.GetExtTokenCounterEnabled();

        public void SetEnabled(bool value) => App.Settings.SetExtTokenCounterEnabled(value);

        /// <summary>
        /// Estimate the token count of a string: 1 token ≈ 4 characters for Latin text.
        /// Good enough for a live counter; not meant for hard context limits.
        /// </summary>
        public int EstimateTokens(string text) => string.IsNullOrEmpty(text) ? 0 : Math.Max(0, text.Length / 4);

        /// <summary>The estimate when the extension is on, otherwise 0 (what the chat input shows).</summary>
        public int EstimateIfEnabled(string text) => Enabled ? EstimateTokens(text) : 0;
    }

    // ── Manager ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Central coordinator for all extensions — the native ones (Quick Reply, Regex, Token Counter)
    /// and the JavaScript extensions in the WebView sandbox. Mirrors Android's ExtensionManager.
    /// Reach it through <c>App.ExtensionManager</c>; call its members on the UI thread.
    /// </summary>
    public class ExtensionManager
    {
        public QuickReplyExtension QuickReply { get; } = new QuickReplyExtension();
        public RegexExtension Regex { get; } = new RegexExtension();
        public TokenCounterExtension TokenCounter { get; } = new TokenCounterExtension();
        public JsExtensionHost JsHost { get; }
        public JsExtensionStorage JsStorage { get; } = new JsExtensionStorage();

        private static readonly HttpClient _http = new HttpClient();
        private CoreDispatcher _dispatcher;
        private bool _dialogOpen;

        public ExtensionManager(JsExtensionHost jsHost)
        {
            JsHost = jsHost ?? throw new ArgumentNullException(nameof(jsHost));
            JsHost.EditDialogRequested      += OnEditDialogRequested;
            JsHost.ModelsRequested          += OnModelsRequested;
            JsHost.SetModelRequested        += OnSetModelRequested;
            JsHost.ImportCharacterRequested += OnImportCharacterRequested;
            JsHost.ButtonSetsChanged        += (s, e) => RaiseQuickReplyButtonsChanged();
            // Every event sent to the JS sandbox also reaches the native extensions (auto-triggers)
            JsHost.EventDispatched          += (s, eventName) => NotifyNative(eventName);
            QuickReply.ActiveButtonsChanged += (s, e) => RaiseQuickReplyButtonsChanged();
        }

        /// <summary>Raised when the combined (native + JS) quick reply button list changes.</summary>
        public event EventHandler QuickReplyButtonsChanged;

        /// <summary>Load persisted settings and start the JS sandbox. Call once at app start (UI thread).</summary>
        public async Task LoadAsync()
        {
            try
            {
                _dispatcher = Window.Current?.Dispatcher;
                QuickReply.Load();
                Regex.Load();
                await JsHost.LoadAsync();
                await RefreshImageCapsAsync();
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[ExtensionManager] Load failed: {ex.Message}", LogLevel.Error);
            }
        }

        // ── Text processing ───────────────────────────────────────────────────

        /// <summary>Process a received AI message through all enabled output regex rules.</summary>
        public string ProcessOutput(string text) => Regex.ProcessOutput(text);

        /// <summary>Process a user input message through all enabled input regex rules.</summary>
        public string ProcessInput(string text) => Regex.ProcessInput(text);

        /// <summary>Apply JS extension output filters to strip metadata tags from displayed text.</summary>
        public string ApplyOutputFilters(string text) => JsHost.ApplyOutputFilters(text);

        // ── Quick reply ───────────────────────────────────────────────────────

        /// <summary>Native quick reply buttons followed by the ones JS extensions registered.</summary>
        public List<QuickReplyButton> GetQuickReplyButtons()
        {
            var result = QuickReply.ActiveButtons;
            result.AddRange(JsHost.GetJsButtons());
            return result;
        }

        private void RaiseQuickReplyButtonsChanged()
        {
            try { QuickReplyButtonsChanged?.Invoke(this, EventArgs.Empty); }
            catch (Exception ex) { DebugLogger.Log($"[ExtensionManager] {ex.Message}", LogLevel.Error); }
        }

        // ── Events ────────────────────────────────────────────────────────────

        /// <summary>Update the context JSON available to JS extensions via PT.getContext().</summary>
        public Task UpdateContextAsync(string json) => JsHost.UpdateContextAsync(json);

        /// <summary>
        /// Emit an event with a plain string payload (or none) to the native extensions and the
        /// JS sandbox. Use <see cref="ExtensionEvents"/> for the names.
        /// </summary>
        public Task EmitAsync(string eventName, string data = null)
        {
            return JsHost.DispatchEventAsync(eventName, data == null ? null : JsonConvert.SerializeObject(data));
        }

        /// <summary>
        /// Emit an event with a structured JSON payload, e.g. MESSAGE_RECEIVED carrying
        /// { text, index } so JS extensions can call PT.setMessageHeader(data.index, ...).
        /// </summary>
        public Task EmitJsonAsync(string eventName, string jsonData)
        {
            return JsHost.DispatchEventAsync(eventName, jsonData);
        }

        /// <summary>
        /// Tell the native extensions about an event. Runs automatically for every event that goes
        /// through EmitAsync / EmitJsonAsync or straight to the JS host
        /// (<c>App.Extensions.DispatchEventAsync</c>), so callers never need to call it themselves.
        /// </summary>
        public void NotifyNative(string eventName)
        {
            try
            {
                if (_dispatcher == null) _dispatcher = Window.Current?.Dispatcher;
                QuickReply.OnEvent(eventName, _dispatcher);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[ExtensionManager] native event failed: {ex.Message}", LogLevel.Error);
            }
        }

        /// <summary>
        /// Fire PROMPT_BEFORE_SEND (fire-and-forget on Android). The payload is
        /// { "prompt": first 500 characters, "messageCount": N }; the prompt itself is not changed.
        /// </summary>
        public Task FireBeforePromptSendAsync(string prompt, int messageCount)
        {
            var p = prompt ?? "";
            var payload = new JObject
            {
                ["prompt"] = p.Length > 500 ? p.Substring(0, 500) : p,
                ["messageCount"] = messageCount
            };
            return EmitJsonAsync(ExtensionEvents.PromptBeforeSend, payload.ToString(Formatting.None));
        }

        /// <summary>Prompt injections of the JS extensions (the native ones add none).</summary>
        public List<string> GetPromptInjections() => JsHost.GetInjectionTexts();

        // ── Message headers ───────────────────────────────────────────────────

        public Task ClearMessageHeadersAsync() => JsHost.ClearMessageHeadersAsync();

        public Task RestoreMessageHeadersAsync(Dictionary<int, List<MessageHeaderEntry>> headers)
            => JsHost.RestoreMessageHeadersAsync(headers);

        public Task ReplaceMessageHeadersAsync(Dictionary<int, List<MessageHeaderEntry>> headers)
            => JsHost.ReplaceMessageHeadersAsync(headers);

        // ── Per-character filter ──────────────────────────────────────────────

        /// <summary>
        /// Call when the active character changes. Records the character file (so
        /// PT.getCharacterAvatar() resolves — Android commit f01bedd) and applies the
        /// per-character extension switches.
        /// </summary>
        public async Task UpdateCharacterFilterAsync(string characterFile)
        {
            try
            {
                await JsHost.UpdateCurrentCharacterFileAsync(characterFile ?? "");
                await JsHost.UpdateDisabledExtensionsAsync(JsStorage.GetDisabledExtensionsForCharacter(characterFile ?? ""));
                await RefreshImageCapsAsync();
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[ExtensionManager] character filter failed: {ex.Message}", LogLevel.Error);
            }
        }

        /// <summary>Clear the per-character filter (e.g. when leaving a chat).</summary>
        public async Task ClearCharacterFilterAsync()
        {
            await JsHost.UpdateCurrentCharacterFileAsync("");
            await JsHost.UpdateDisabledExtensionsAsync(new List<string>());
        }

        // ── pt-variables ──────────────────────────────────────────────────────

        /// <summary>Load the vars of a chat. Await this before emitting CHAT_CHANGED.</summary>
        public Task VarsLoadAsync(string characterName, string chatFileName)
            => JsHost.VarsLoadAsync(characterName, chatFileName);

        /// <summary>Delete the vars of a chat that is being deleted.</summary>
        public Task VarsDeleteForChatAsync(string characterName, string chatFileName)
            => JsHost.VarsDeleteForChatAsync(characterName, chatFileName);

        // ── Image backend ─────────────────────────────────────────────────────

        /// <summary>Push the active image backend's capability flags to the JS sandbox.</summary>
        public async Task RefreshImageCapsAsync()
        {
            try
            {
                var caps = new ImageGenService(App.Settings).GetActiveBackend().Capabilities;
                var json = new JObject
                {
                    ["supportsImg2Img"]           = caps.SupportsImg2Img,
                    ["supportsNegativePrompt"]    = caps.SupportsNegativePrompt,
                    ["supportsSeed"]              = caps.SupportsSeed,
                    ["supportsSteps"]             = caps.SupportsSteps,
                    ["supportsCfgScale"]          = caps.SupportsCfgScale,
                    ["supportsResolutionPresets"] = caps.SupportsResolutionPresets
                };
                await JsHost.UpdateImageCapsAsync(json.ToString(Formatting.None));
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[ImageCaps] refresh failed: {ex.Message}");
            }
        }

        private async void OnModelsRequested(object sender, string cbId)
        {
            List<string> models = null;
            try { models = await new ImageGenService(App.Settings).GetModelsAsync(); }
            catch (Exception ex) { DebugLogger.Log($"[ExtensionManager] getAvailableModels failed: {ex.Message}"); }
            try { await JsHost.CompleteGetModelsAsync(cbId, models); } catch { }
        }

        private async void OnSetModelRequested(object sender, SetModelRequest e)
        {
            var success = false;
            try
            {
                if (!string.IsNullOrWhiteSpace(e.ModelName))
                {
                    var service = new ImageGenService(App.Settings);
                    if (service.GetActiveBackend() is SdWebuiImageGenBackend sd)
                    {
                        await sd.SetModelAsync(e.ModelName);
                        success = true;
                    }
                    var config = App.Settings.GetImageGenConfig();
                    switch ((config.ActiveBackend ?? "").ToUpperInvariant())
                    {
                        case "DALLE":        config.DalleModel = e.ModelName; success = true; break;
                        case "POLLINATIONS": config.PollinationsModel = e.ModelName; success = true; break;
                        case "HUGGINGFACE":  config.HuggingfaceModel = e.ModelName; success = true; break;
                        case "NANOGPT":      config.NanoGptModel = e.ModelName; success = true; break;
                        default:             config.SdModel = e.ModelName; break;
                    }
                    if (success) App.Settings.SaveImageGenConfig(config);
                }
            }
            catch (Exception ex)
            {
                success = false;
                DebugLogger.Log($"[ExtensionManager] setCurrentModel failed: {ex.Message}");
            }
            try { await JsHost.CompleteSetModelAsync(e.CbId, success); } catch { }
        }

        // ── Character import ──────────────────────────────────────────────────

        private async void OnImportCharacterRequested(object sender, ImportCharacterRequest e)
        {
            var success = false;
            try
            {
                byte[] bytes;
                if (!string.IsNullOrWhiteSpace(e.Base64))
                {
                    var b64 = e.Base64;
                    var comma = b64.IndexOf(',');
                    if (b64.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma > 0)
                        b64 = b64.Substring(comma + 1);
                    bytes = Convert.FromBase64String(b64);
                }
                else
                {
                    if (!Uri.TryCreate(e.Url, UriKind.Absolute, out var uri) ||
                        (uri.Scheme != "https" && uri.Scheme != "http"))
                        throw new InvalidOperationException("Unsupported URL");
                    bytes = await _http.GetByteArrayAsync(uri);
                }

                var name = Path.GetFileNameWithoutExtension(e.FileName ?? "");
                if (string.IsNullOrWhiteSpace(name)) name = "imported_character";
                var imported = await App.Characters.ImportCharacterFromBytesAsync(name, bytes);
                success = !string.IsNullOrEmpty(imported);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[ExtensionManager] character import failed: {ex.Message}");
            }
            try { await JsHost.DeliverImportResultAsync(e.CbId, success); } catch { }
        }

        // ── Card-embedded scripts ─────────────────────────────────────────────

        /// <summary>
        /// Load the script embedded in a character card (extensions.pockettavern.script), or unload
        /// the active one when the card has none. Call after UpdateCharacterFilterAsync when a chat opens.
        /// </summary>
        public async Task LoadCardExtensionAsync(string characterFile, string characterName)
        {
            try
            {
                var meta = await Task.Run(() =>
                {
                    try { return CardScriptReader.Read(App.Characters.GetAvatarPath(characterFile)); }
                    catch { return null; } // V30
                });
                if (meta == null || string.IsNullOrWhiteSpace(meta.Script))
                {
                    await JsHost.UnloadCardScriptAsync();
                    return;
                }
                var scriptName = string.IsNullOrWhiteSpace(meta.ScriptName) ? characterName : meta.ScriptName;
                DebugLogger.Log($"[ExtensionManager] Card script found: '{scriptName}' ({meta.Script.Length} chars)");
                await JsHost.LoadCardScriptAsync(meta.Script, scriptName, characterName ?? "");
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[ExtensionManager] Card script load error: {ex.Message}");
            }
        }

        /// <summary>Disable the active card script.</summary>
        public Task UnloadCardScriptAsync() => JsHost.UnloadCardScriptAsync();

        /// <summary>Scan every character card and return the ones that carry an embedded script.</summary>
        public async Task<List<CardExtensionMeta>> ListCardExtensionsAsync()
        {
            var result = new List<CardExtensionMeta>();
            try
            {
                var characters = await App.Characters.GetAllCharactersAsync();
                var active = JsHost.ActiveCardExtId;
                var found = await Task.Run(() =>
                {
                    var list = new List<CardExtensionMeta>();
                    foreach (var ch in characters)
                    {
                        try
                        {
                            var file = ch.Avatar ?? "";
                            if (file.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                                file = file.Substring(0, file.Length - 4);
                            if (file.Length == 0) continue;
                            var meta = CardScriptReader.Read(App.Characters.GetAvatarPath(file));
                            if (meta == null || string.IsNullOrWhiteSpace(meta.Script)) continue;
                            list.Add(new CardExtensionMeta
                            {
                                CharacterFile     = file,
                                CharacterName     = ch.Name ?? "",
                                ScriptName        = string.IsNullOrWhiteSpace(meta.ScriptName) ? (ch.Name ?? "") : meta.ScriptName,
                                ScriptVersion     = meta.ScriptVersion ?? "",
                                ScriptDescription = meta.ScriptDescription ?? ""
                            });
                        }
                        catch { /* unreadable card — skip (V30) */ }
                    }
                    return list;
                });
                foreach (var item in found)
                {
                    item.IsActive = active != null && active.EndsWith(":" + item.CharacterName, StringComparison.Ordinal);
                    result.Add(item);
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[ExtensionManager] card scan failed: {ex.Message}");
            }
            return result;
        }

        // ── Native edit dialog for PT.showEditDialog() ────────────────────────

        private async void OnEditDialogRequested(object sender, EditDialogRequest request)
        {
            try
            {
                if (_dialogOpen)
                {
                    await JsHost.CancelEditDialogAsync(request.CbId);
                    return;
                }
                _dialogOpen = true;
                Dictionary<string, string> results = null;
                try { results = await ShowEditDialogAsync(request); }
                finally { _dialogOpen = false; }

                if (results != null) await JsHost.CompleteEditDialogAsync(request.CbId, results);
                else await JsHost.CancelEditDialogAsync(request.CbId);
            }
            catch (Exception ex)
            {
                // Typically another ContentDialog is already open
                DebugLogger.Log($"[ExtensionManager] edit dialog failed: {ex.Message}");
                try { await JsHost.CancelEditDialogAsync(request.CbId); } catch { }
            }
        }

        private static async Task<Dictionary<string, string>> ShowEditDialogAsync(EditDialogRequest request)
        {
            var resources = Application.Current.Resources;
            var panel = new StackPanel();
            var readers = new List<KeyValuePair<string, Func<string>>>();

            foreach (var field in request.Fields)
            {
                var isSelect = string.Equals(field.Type, "select", StringComparison.OrdinalIgnoreCase)
                               && field.Options.Count > 0;
                if (isSelect)
                {
                    var combo = new ComboBox
                    {
                        Header = field.Label,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        Margin = new Thickness(0, 0, 0, 10)
                    };
                    foreach (var option in field.Options) combo.Items.Add(option);
                    var index = field.Options.IndexOf(field.Value);
                    combo.SelectedIndex = index >= 0 ? index : 0;
                    panel.Children.Add(combo);
                    var fallback = field.Value;
                    readers.Add(new KeyValuePair<string, Func<string>>(field.Key,
                        () => combo.SelectedItem as string ?? fallback ?? ""));
                }
                else
                {
                    var multiline = string.Equals(field.Type, "textarea", StringComparison.OrdinalIgnoreCase)
                                    || (field.Value ?? "").Length > 60;
                    var box = new TextBox
                    {
                        Header = field.Label,
                        Text = field.Value ?? "",
                        TextWrapping = TextWrapping.Wrap,
                        AcceptsReturn = multiline,
                        MaxHeight = 140,
                        Margin = new Thickness(0, 0, 0, 10)
                    };
                    if (resources.ContainsKey("DarkTextBoxStyle"))
                        box.Style = resources["DarkTextBoxStyle"] as Style;
                    ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
                    panel.Children.Add(box);
                    readers.Add(new KeyValuePair<string, Func<string>>(field.Key, () => box.Text ?? ""));
                }
            }

            var dialog = new ContentDialog
            {
                Title = request.Title,
                Content = new ScrollViewer
                {
                    Content = panel,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    MaxHeight = 380
                },
                PrimaryButtonText = "Save",
                SecondaryButtonText = "Cancel"
            };

            var result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary) return null;

            var values = new Dictionary<string, string>();
            foreach (var reader in readers) values[reader.Key] = reader.Value();
            return values;
        }
    }

    // ── Card script reader ────────────────────────────────────────────────────

    /// <summary>The PocketTavern script block of a character card.</summary>
    public class CardScript
    {
        public string Script { get; set; }
        public string ScriptName { get; set; }
        public string ScriptVersion { get; set; }
        public string ScriptDescription { get; set; }
    }

    /// <summary>
    /// Reads data.extensions.pockettavern from the "chara" (or "ccv3") tEXt chunk of a card PNG.
    /// The typed card model does not carry the extensions block, so the raw JSON is read here.
    /// </summary>
    public static class CardScriptReader
    {
        private const long MaxCardBytes = 64L * 1024 * 1024;

        public static CardScript Read(string pngPath)
        {
            if (string.IsNullOrEmpty(pngPath) || !File.Exists(pngPath)) return null;
            if (new FileInfo(pngPath).Length > MaxCardBytes) return null;
            var json = ExtractCardJson(File.ReadAllBytes(pngPath));
            if (json == null) return null;

            var root = JsonConvert.DeserializeObject<JObject>(json,
                new JsonSerializerSettings { DateParseHandling = DateParseHandling.None });
            var data = root?["data"] as JObject ?? root;
            if (!(data?["extensions"] is JObject extensions)) return null;

            var pt = extensions["pockettavern"];
            JObject ptObj = pt as JObject;
            if (ptObj == null && pt != null && pt.Type == JTokenType.String)
            {
                try { ptObj = JObject.Parse(pt.Value<string>()); } catch { ptObj = null; }
            }
            if (ptObj == null) return null;

            return new CardScript
            {
                Script            = ptObj.Value<string>("script") ?? "",
                ScriptName        = ptObj.Value<string>("script_name") ?? "",
                ScriptVersion     = ptObj.Value<string>("script_version") ?? "",
                ScriptDescription = ptObj.Value<string>("script_description") ?? ""
            };
        }

        private static string ExtractCardJson(byte[] png)
        {
            if (png == null || png.Length < 16) return null;
            byte[] signature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
            for (int i = 0; i < signature.Length; i++)
                if (png[i] != signature[i]) return null;

            string chara = null, ccv3 = null;
            long pos = 8;
            while (pos + 12 <= png.Length)
            {
                long length = ((long)png[pos] << 24) | ((long)png[pos + 1] << 16) | ((long)png[pos + 2] << 8) | png[pos + 3];
                var type = Encoding.ASCII.GetString(png, (int)pos + 4, 4);
                long dataStart = pos + 8;
                if (length < 0 || dataStart + length + 4 > png.Length) break;

                if (type == "tEXt")
                {
                    int start = (int)dataStart, len = (int)length;
                    int sep = Array.IndexOf(png, (byte)0, start, len);
                    if (sep > start)
                    {
                        var keyword = Encoding.ASCII.GetString(png, start, sep - start);
                        if (keyword == "chara" || keyword == "ccv3")
                        {
                            var b64 = Encoding.ASCII.GetString(png, sep + 1, start + len - sep - 1);
                            try
                            {
                                var text = Encoding.UTF8.GetString(Convert.FromBase64String(b64.Trim()));
                                if (keyword == "chara") chara = text; else ccv3 = text;
                            }
                            catch { /* not base64 — ignore this chunk */ }
                        }
                    }
                }
                else if (type == "IEND") break;

                pos = dataStart + length + 4; // skip the CRC
            }
            return chara ?? ccv3;
        }
    }
}
