using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.UI.Core;
using Windows.UI.Xaml.Controls;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PocketTavern.UWP.Data;
using PocketTavern.UWP.Models;

namespace PocketTavern.UWP.Services
{
    /// <summary>
    /// Manages the hidden WebView sandbox that runs JavaScript extensions.
    /// Mirrors Android's JsExtensionHost.
    ///
    ///   C# → JS : InvokeScriptAsync("eval", [...])
    ///   JS → C# : window.external.notify(json) → ScriptNotify (see Assets/Extensions/uwp_bridge_shim.js)
    ///
    /// ScriptNotify cannot return a value, so everything Android's bridge answers synchronously
    /// (context, headers, vars, avatar, image capabilities) is mirrored into the page by this class.
    /// Every value that crosses into JS is serialized with JsonConvert (V34).
    /// All members must be called on the UI thread; evals are marshalled there if they are not.
    /// </summary>
    public class JsExtensionHost
    {
        private const string AvatarMarker = "__PT_AVATAR__";
        private const string ImageMarker  = "__PT_IMAGE__:";
        private const int    MaxAvatarBytes = 6 * 1024 * 1024;
        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(2000);

        private WebView _webView;
        private bool _pinned;
        private readonly JsExtensionStorage _storage = new JsExtensionStorage();
        private readonly VarsStorage _vars = new VarsStorage();

        // ── Registered extension state ────────────────────────────────────────

        // key = the id the extension passed to PT.setExtensionPrompt()
        private readonly Dictionary<string, PromptInjection> _promptInjections = new Dictionary<string, PromptInjection>();

        // extId → list of JObject {label, message, action}
        private readonly Dictionary<string, List<object>> _buttonSets = new Dictionary<string, List<object>>();
        private readonly Dictionary<string, List<object>> _headerButtonSets = new Dictionary<string, List<object>>();
        private readonly Dictionary<string, List<object>> _headerMenuSets   = new Dictionary<string, List<object>>();
        private readonly Dictionary<string, List<object>> _messageActionSets = new Dictionary<string, List<object>>();

        // extId → regex pattern stripped from displayed AI text
        private readonly Dictionary<string, string> _outputFilters = new Dictionary<string, string>();

        // message index → list of MessageHeaderEntry
        private readonly Dictionary<int, List<object>> _messageHeaders = new Dictionary<int, List<object>>();

        // extId → event names registered via PT.eventSource.on()
        private readonly Dictionary<string, HashSet<string>> _extensionHooks = new Dictionary<string, HashSet<string>>();

        private readonly Dictionary<string, List<ExtensionCharSettingField>> _charSettingsDefs =
            new Dictionary<string, List<ExtensionCharSettingField>>();

        private readonly Dictionary<string, ExtensionPanelRegistration> _panelRegistrations =
            new Dictionary<string, ExtensionPanelRegistration>();

        private HashSet<string> _disabledExtensions = new HashSet<string>();
        private readonly HashSet<string> _disabledCardExtIds = new HashSet<string>();
        private HashSet<string> _userExtensionIds = new HashSet<string>();

        private string _contextJson = "{}";
        private string _imageCapsJson = "{}";
        private string _currentCharacterFile = "";
        private string _avatarBase64 = "";
        private bool _avatarWanted;
        private string _status = "";

        private string _activeCardExtId;
        private string _activeCardScript;

        // token → base64 of recently generated images (lets JS hand an image back by reference)
        private readonly List<KeyValuePair<string, string>> _recentImages = new List<KeyValuePair<string, string>>();
        private int _imageCounter;

        private bool _loaded;
        private Task _loadTask;

        // ── Events ────────────────────────────────────────────────────────────

        /// Fired when an extension calls PT.sendMessage(text).
        public event EventHandler<string> MessageSendRequested;

        /// Fired when PT.registerButtons or PT.clearButtons changes the button sets.
        public event EventHandler ButtonSetsChanged;

        /// Fired when an extension calls PT.showEditDialog(...)
        public event EventHandler<EditDialogRequest> EditDialogRequested;

        /// Fired when an extension calls PT.generateHidden(...)
        public event EventHandler<HiddenGenerateRequest> HiddenGenerateRequested;

        /// Fired when an extension calls PT.generateImage(...)
        public event EventHandler<ImageGenerateRequest> ImageGenerateRequested;

        /// Fired when an extension calls PT.insertMessage(...)
        public event EventHandler<InsertMessageRequest> InsertMessageRequested;

        /// Fired when message headers change (PT.setMessageHeader / clear / restore).
        public event EventHandler MessageHeadersChanged;

        /// Fired when header buttons, header menus or message actions change.
        public event EventHandler ActionSetsChanged;

        /// Fired when an extension calls PT.setStatus(message). Empty string = clear the status row.
        public event EventHandler<string> StatusChanged;

        /// Fired when an extension calls PT.getAvailableModels(); the argument is the callback id.
        public event EventHandler<string> ModelsRequested;

        /// Fired when an extension calls PT.setCurrentModel(name).
        public event EventHandler<SetModelRequest> SetModelRequested;

        /// Fired when an extension asks to import a character card.
        public event EventHandler<ImportCharacterRequest> ImportCharacterRequested;

        /// Fired when an extension asks for a toast.
        public event EventHandler<ToastRequest> ToastRequested;

        /// Fired for every event passed to DispatchEventAsync, even while the sandbox is not loaded.
        /// The argument is the event name. Native extensions listen here.
        public event EventHandler<string> EventDispatched;

        /// Fired when the set of registered panels changes.
        public event EventHandler PanelRegistrationsChanged;

        // ── Init ──────────────────────────────────────────────────────────────

        /// <summary>
        /// Attach the sandbox WebView. Once a WebView has been pinned with
        /// <see cref="InitializeAppLevel"/> later calls with another instance are ignored, so the
        /// sandbox (and every extension's in-memory state) lives as long as the app does.
        /// </summary>
        public void Initialize(WebView webView)
        {
            if (webView == null || _webView == webView) return;
            if (_pinned) return;
            Attach(webView);
        }

        /// <summary>Attach the app-lifetime sandbox WebView created by App.xaml.cs.</summary>
        public void InitializeAppLevel(WebView webView)
        {
            if (webView == null) return;
            if (_webView != webView) Attach(webView);
            _pinned = true;
        }

        private void Attach(WebView webView)
        {
            if (_webView != null)
            {
                _webView.ScriptNotify -= OnScriptNotify;
                _webView.NavigationFailed -= OnNavigationFailed;
            }
            _webView = webView;
            _webView.ScriptNotify += OnScriptNotify;
            _webView.NavigationFailed += OnNavigationFailed;
            // A different WebView is an empty page: everything has to be loaded again.
            _loaded = false;
            _loadTask = null;
        }

        private void OnNavigationFailed(object sender, WebViewNavigationFailedEventArgs e)
        {
            // V33: silence would be indistinguishable from success
            _loaded = false;
            DebugLogger.Log($"[JsExtensionHost] Navigation failed: {e.WebErrorStatus} — {e.Uri}", LogLevel.Error);
        }

        public bool IsLoaded => _loaded;

        public Task LoadAsync()
        {
            if (_loaded || _webView == null) return Task.CompletedTask;
            if (_loadTask != null && !_loadTask.IsCompleted) return _loadTask;
            _loadTask = LoadCoreAsync();
            return _loadTask;
        }

        /// <summary>Call after installing, uninstalling or toggling an extension to reload the sandbox.</summary>
        public async Task ReloadAsync()
        {
            if (_loadTask != null && !_loadTask.IsCompleted)
            {
                try { await _loadTask; } catch { }
            }
            _loaded = false;
            ClearAllState();
            await LoadAsync();
        }

        private async Task LoadCoreAsync()
        {
            try
            {
                var navigated = await NavigateToBlankAsync();
                if (!navigated)
                {
                    DebugLogger.Log("[JsExtensionHost] Sandbox page did not load", LogLevel.Error);
                    return;
                }
                await LoadExtensionScriptsAsync();
                _loaded = true;
                await PushStateAfterLoadAsync();
            }
            catch (Exception ex)
            {
                _loaded = false;
                DebugLogger.Log($"[JsExtensionHost] Load failed: {ex.Message}", LogLevel.Error);
            }
        }

        // ── Context ───────────────────────────────────────────────────────────

        /// <summary>Update the JSON PT.getContext() returns. <paramref name="contextJson"/> must be a JSON object.</summary>
        public async Task UpdateContextAsync(string contextJson)
        {
            _contextJson = string.IsNullOrWhiteSpace(contextJson) ? "{}" : contextJson;
            if (!_loaded) return;
            await EvalAsync($"window.__ptUwpSetContext({JsStr(_contextJson)});");
        }

        /// <summary>Update the JSON PT.getImageBackendCapabilities() returns.</summary>
        public async Task UpdateImageCapsAsync(string capsJson)
        {
            _imageCapsJson = string.IsNullOrWhiteSpace(capsJson) ? "{}" : capsJson;
            if (!_loaded) return;
            await EvalAsync($"window.__ptUwpSetImageCaps({JsStr(_imageCapsJson)});");
        }

        // ── C# → JS events ───────────────────────────────────────────────────

        /// <summary>
        /// Dispatch an event to every JS handler. <paramref name="dataJson"/> is JSON text
        /// (an object, array, number or quoted string) or null. Text that is not valid JSON
        /// is delivered as a plain string, like Android's dispatchEvent.
        /// </summary>
        public async Task DispatchEventAsync(string eventName, string dataJson = null)
        {
            if (string.IsNullOrEmpty(eventName)) return;
            try { EventDispatched?.Invoke(this, eventName); }
            catch (Exception ex) { DebugLogger.Log($"[JsExtensionHost] event listener failed: {ex.Message}", LogLevel.Error); }
            if (!_loaded || _webView == null) return;
            string dataArg = "null";
            if (dataJson != null)
            {
                dataArg = IsValidJson(dataJson)
                    ? $"JSON.parse({JsStr(dataJson)})"
                    : JsStr(dataJson);
            }
            await EvalAsync($"if(window.__ptDispatchEvent)window.__ptDispatchEvent({JsStr(eventName)},{dataArg});");
        }

        // ── Message headers ───────────────────────────────────────────────────

        public IReadOnlyDictionary<int, List<object>> GetMessageHeaders() => _messageHeaders;

        /// <summary>Headers of one message, or an empty list.</summary>
        public List<MessageHeaderEntry> GetHeadersForMessage(int messageIndex)
            => _messageHeaders.TryGetValue(messageIndex, out var list)
                ? list.OfType<MessageHeaderEntry>().ToList()
                : new List<MessageHeaderEntry>();

        /// <summary>A typed copy of every header, for persisting with the chat.</summary>
        public Dictionary<int, List<MessageHeaderEntry>> GetAllMessageHeaders()
            => _messageHeaders.ToDictionary(kv => kv.Key, kv => kv.Value.OfType<MessageHeaderEntry>().ToList());

        /// <summary>Replace the page-side header mirror (kept for existing callers).</summary>
        public async Task PushMessageHeadersAsync(Dictionary<int, List<object>> headers)
        {
            if (!_loaded) return;
            var json = JsonConvert.SerializeObject(headers ?? new Dictionary<int, List<object>>());
            await EvalAsync($"window.__ptUwpSetHeaders(JSON.parse({JsStr(json)}));");
        }

        /// <summary>Clear all message headers without reloading the sandbox (call when changing chat).</summary>
        public async Task ClearMessageHeadersAsync()
        {
            _messageHeaders.Clear();
            MessageHeadersChanged?.Invoke(this, EventArgs.Empty);
            await PushMessageHeadersAsync(_messageHeaders);
        }

        /// <summary>Replace the whole header map (e.g. after a deleted message shifted the indexes).</summary>
        public async Task ReplaceMessageHeadersAsync(Dictionary<int, List<MessageHeaderEntry>> headers)
        {
            _messageHeaders.Clear();
            if (headers != null)
                foreach (var kv in headers)
                    if (kv.Value != null && kv.Value.Count > 0)
                        _messageHeaders[kv.Key] = kv.Value.Cast<object>().ToList();
            MessageHeadersChanged?.Invoke(this, EventArgs.Empty);
            await PushMessageHeadersAsync(_messageHeaders);
        }

        /// <summary>
        /// Restore persisted headers when a chat is loaded from disk. Deferred until the JS event
        /// queue has drained so CHAT_CHANGED handlers (which usually call PT.clearAllHeaders())
        /// run first.
        /// </summary>
        public async Task RestoreMessageHeadersAsync(Dictionary<int, List<MessageHeaderEntry>> headers)
        {
            if (headers == null || headers.Count == 0) return;
            if (_loaded)
            {
                await EvalAsync("0");
                await Task.Delay(50); // let ScriptNotify calls queued by those handlers arrive
            }
            await ReplaceMessageHeadersAsync(headers);
        }

        // ── Output filters ────────────────────────────────────────────────────

        /// <summary>Apply every registered output filter to strip extension metadata from displayed text.</summary>
        public string ApplyOutputFilters(string text)
        {
            if (text == null || _outputFilters.Count == 0) return text;
            var result = text;
            foreach (var kv in _outputFilters)
            {
                if (_disabledExtensions.Contains(kv.Key)) continue;
                try
                {
                    result = Regex.Replace(result, kv.Value, "", RegexOptions.IgnoreCase, RegexTimeout); // V31
                }
                catch (RegexMatchTimeoutException) { /* leave the text as it is */ }
                catch (ArgumentException) { /* bad pattern — skip */ }
            }
            return result.Trim();
        }

        // ── Settings ──────────────────────────────────────────────────────────

        /// <summary>Push a single setting change to the running sandbox without a full reload.</summary>
        public async Task UpdateSettingInSandboxAsync(string extensionId, string key, object value)
        {
            if (!_loaded) return;
            var valueJson = JsonConvert.SerializeObject(value);
            await EvalAsync(
                "(function(i,k,v){if(window.PT&&PT.extension_settings[i]){PT.extension_settings[i][k]=v;}})(" +
                $"{JsStr(extensionId)},{JsStr(key)},JSON.parse({JsStr(valueJson)}));");
        }

        // ── Per-character filtering ───────────────────────────────────────────

        /// <summary>Current character file (the avatar key, e.g. "seraphina"), or "".</summary>
        public string CurrentCharacterFile => _currentCharacterFile;

        /// <summary>
        /// Record the current character so PT.getCharacterAvatar() and per-character settings
        /// resolve against it (Android commit f01bedd). Pass "" when leaving a chat.
        /// </summary>
        public async Task UpdateCurrentCharacterFileAsync(string characterFile)
        {
            characterFile = characterFile ?? "";
            if (characterFile == _currentCharacterFile && (_avatarBase64.Length > 0 || !_avatarWanted)) return;
            _currentCharacterFile = characterFile;
            await PushAvatarAsync();
        }

        /// <summary>Update the list of extensions disabled for the current character.</summary>
        public async Task UpdateDisabledExtensionsAsync(IEnumerable<string> disabledIds)
        {
            _disabledExtensions = new HashSet<string>(disabledIds ?? Enumerable.Empty<string>());
            DebugLogger.Log("[JsExtensionHost] Disabled extensions: " + string.Join(", ", _disabledExtensions));
            await PushDisabledAsync();
        }

        /// <summary>Kept for existing callers; same as <see cref="UpdateDisabledExtensionsAsync"/>.</summary>
        public Task SetDisabledExtensionsAsync(IEnumerable<string> disabledIds)
            => UpdateDisabledExtensionsAsync(disabledIds);

        private async Task PushDisabledAsync()
        {
            if (!_loaded) return;
            var all = _disabledExtensions.Concat(_disabledCardExtIds).Distinct().ToList();
            await EvalAsync($"window.__ptDisabledExtensions=JSON.parse({JsStr(JsonConvert.SerializeObject(all))});");
        }

        private async Task PushAvatarAsync()
        {
            _avatarBase64 = "";
            var file = _currentCharacterFile;
            if (_avatarWanted && !string.IsNullOrEmpty(file))
            {
                try
                {
                    var key = file.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? file.Substring(0, file.Length - 4) : file;
                    var path = App.Characters.GetAvatarPath(key);
                    _avatarBase64 = await Task.Run(() =>
                    {
                        try
                        {
                            if (!File.Exists(path)) return "";
                            var info = new FileInfo(path);
                            if (info.Length > MaxAvatarBytes) return "";
                            return Convert.ToBase64String(File.ReadAllBytes(path));
                        }
                        catch { return ""; } // V30
                    });
                }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[JsExt] getCharacterAvatar error: {ex.Message}");
                }
                // The character may have changed while the file was being read
                if (file != _currentCharacterFile) return;
            }
            if (_loaded) await EvalAsync($"window.__ptUwpSetAvatar({JsStr(_avatarBase64)});");
        }

        // ── Query state ───────────────────────────────────────────────────────

        /// Returns all active prompt injections (extensions disabled for the character are left out).
        public IEnumerable<PromptInjection> GetPromptInjections()
            => _promptInjections
                .Where(kv => !_disabledExtensions.Contains(kv.Key))
                .Select(kv => kv.Value)
                .ToList();

        /// <summary>Just the injection texts, as Android's getInjections() returns them.</summary>
        public List<string> GetInjectionTexts()
            => GetPromptInjections().Select(i => i.Text).ToList();

        public IReadOnlyDictionary<string, List<object>> GetButtonSets() => _buttonSets;
        public IReadOnlyDictionary<string, List<object>> GetMessageActionSets() => _messageActionSets;

        /// <summary>Quick-reply buttons registered by JS extensions, flattened.</summary>
        public List<QuickReplyButton> GetJsButtons()
        {
            var result = new List<QuickReplyButton>();
            foreach (var set in _buttonSets.Values)
                foreach (var jo in set.OfType<JObject>())
                    result.Add(new QuickReplyButton
                    {
                        Label   = jo.Value<string>("label") ?? "?",
                        Message = jo.Value<string>("message") ?? "",
                        Action  = jo.Value<string>("action") ?? ""
                    });
            return result;
        }

        /// <summary>Inline header buttons registered by extensions.</summary>
        public List<ExtensionAction> GetHeaderButtons() => ToActions(_headerButtonSets);

        /// <summary>Header long-press menu items registered by extensions.</summary>
        public List<ExtensionAction> GetHeaderMenuItems() => ToActions(_headerMenuSets);

        /// <summary>Message long-press actions registered by extensions.</summary>
        public List<ExtensionAction> GetMessageActions() => ToActions(_messageActionSets);

        private static List<ExtensionAction> ToActions(Dictionary<string, List<object>> sets)
        {
            var result = new List<ExtensionAction>();
            foreach (var kv in sets)
                foreach (var jo in kv.Value.OfType<JObject>())
                    result.Add(new ExtensionAction
                    {
                        ExtensionId = kv.Key,
                        Label  = jo.Value<string>("label") ?? "?",
                        Action = jo.Value<string>("action") ?? ""
                    });
            return result;
        }

        public IReadOnlyList<string> GetActiveHooksForExtension(string extId)
            => _extensionHooks.TryGetValue(extId ?? "", out var h) ? h.ToList() : new List<string>();

        public IReadOnlyDictionary<string, List<ExtensionCharSettingField>> GetCharacterSettingDefs() => _charSettingsDefs;

        public IReadOnlyDictionary<string, ExtensionPanelRegistration> GetPanelRegistrations() => _panelRegistrations;

        /// <summary>The last text passed to PT.setStatus(), or "".</summary>
        public string CurrentStatus => _status;

        /// <summary>Id of the active card-embedded script ("{scriptName}:{characterName}"), or null.</summary>
        public string ActiveCardExtId => _activeCardExtId;

        // ── Public fire methods for external callers (e.g. ExtensionPanelPage) ──

        public void FireMessageSendRequest(string text)
        {
            if (!string.IsNullOrWhiteSpace(text)) MessageSendRequested?.Invoke(this, text);
        }

        public void FireImageGenerateRequest(string prompt, string optionsJson, string cbId)
            => RaiseImageGenerate(prompt, optionsJson, cbId);

        public void FireInsertMessageRequest(string content, string optionsJson)
            => InsertMessageRequested?.Invoke(this, new InsertMessageRequest
            {
                Content = content ?? "",
                OptionsJson = ExpandImageMarkers(optionsJson, "imageBase64")
            });

        public void FireEditDialogRequest(string title, string fieldsJson, string cbId)
            => RaiseEditDialog(title, fieldsJson, cbId);

        public void FireHiddenGenerateRequest(string prompt, string cbId)
            => RaiseHiddenGenerate(prompt, cbId);

        public void HandleRegisterButtons(string id, string json)
        {
            _buttonSets[id ?? ""] = ParseObjectList(json, "registerButtons");
            ButtonSetsChanged?.Invoke(this, EventArgs.Empty);
        }

        public void HandleClearButtons(string id)
        {
            _buttonSets.Remove(id ?? "");
            ButtonSetsChanged?.Invoke(this, EventArgs.Empty);
        }

        // ── Callback completions (C# → JS resolve) ───────────────────────────

        /// <summary>Resolve PT.showEditDialog(). <paramref name="resultJson"/> is a JSON object, or null/"null" for cancel.</summary>
        public async Task ResolveEditDialogAsync(string cbId, string resultJson)
        {
            if (!_loaded) return;
            var arg = string.IsNullOrWhiteSpace(resultJson) || resultJson == "null" || !IsValidJson(resultJson)
                ? "null"
                : $"JSON.parse({JsStr(resultJson)})";
            await EvalAsync($"if(window.__ptEditDialogResult)window.__ptEditDialogResult({JsStr(cbId)},{arg});");
        }

        /// <summary>Resolve PT.showEditDialog() with the submitted values.</summary>
        public Task CompleteEditDialogAsync(string cbId, Dictionary<string, string> results)
            => ResolveEditDialogAsync(cbId, JsonConvert.SerializeObject(results ?? new Dictionary<string, string>()));

        /// <summary>Resolve PT.showEditDialog() with null (dialog canceled).</summary>
        public Task CancelEditDialogAsync(string cbId) => ResolveEditDialogAsync(cbId, null);

        public async Task ResolveHiddenGenerateAsync(string cbId, string resultText)
        {
            if (!_loaded) return;
            await EvalAsync($"if(window.__ptHiddenGenerateResult)window.__ptHiddenGenerateResult({JsStr(cbId)},{JsStr(resultText)});");
        }

        /// <summary>Resolve PT.generateImage() with a base64 image ("" on failure).</summary>
        public async Task ResolveImageGenerateAsync(string cbId, string base64)
        {
            if (!_loaded) return;
            base64 = base64 ?? "";
            string token = "";
            if (base64.Length > 0)
            {
                token = "img" + (++_imageCounter);
                _recentImages.Add(new KeyValuePair<string, string>(token, base64));
                while (_recentImages.Count > 2) _recentImages.RemoveAt(0);
            }
            await EvalAsync(
                "(function(t,c,b){if(t&&window.__ptUwpRememberImage)window.__ptUwpRememberImage(t,b);" +
                "if(window.__ptImageGenerateResult)window.__ptImageGenerateResult(c,b);})(" +
                $"{JsStr(token)},{JsStr(cbId)},{JsStr(base64)});");
        }

        /// <summary>Resolve PT.getAvailableModels() with a list of model names.</summary>
        public async Task CompleteGetModelsAsync(string cbId, IEnumerable<string> models)
        {
            if (!_loaded) return;
            var json = JsonConvert.SerializeObject((models ?? Enumerable.Empty<string>()).ToList());
            await EvalAsync($"if(window.__ptGetModelsResult)window.__ptGetModelsResult({JsStr(cbId)},JSON.parse({JsStr(json)}));");
        }

        /// <summary>Resolve PT.setCurrentModel().</summary>
        public async Task CompleteSetModelAsync(string cbId, bool success)
        {
            if (!_loaded) return;
            await EvalAsync($"if(window.__ptSetModelResult)window.__ptSetModelResult({JsStr(cbId)},{(success ? "true" : "false")});");
        }

        /// <summary>Deliver a character import result back to the JS callback.</summary>
        public async Task DeliverImportResultAsync(string cbId, bool success)
        {
            if (!_loaded) return;
            await EvalAsync($"if(window.__ptImportCharacterResult)window.__ptImportCharacterResult({JsStr(cbId)},{(success ? "true" : "false")});");
        }

        // ── pt-variables ──────────────────────────────────────────────────────

        /// <summary>Load the vars of a chat. Call before CHAT_CHANGED is dispatched.</summary>
        public async Task VarsLoadAsync(string characterName, string chatFileName)
        {
            try
            {
                await Task.Run(() =>
                {
                    try { _vars.LoadForChat(characterName, chatFileName); }
                    catch (Exception ex) { DebugLogger.Log($"[VarsStorage] Load error: {ex.Message}"); } // V30
                });
            }
            catch { }
            await PushVarsAsync();
        }

        /// <summary>Delete the vars sidecar when a chat is deleted.</summary>
        public async Task VarsDeleteForChatAsync(string characterName, string chatFileName)
        {
            _vars.DeleteForChat(characterName, chatFileName);
            await PushVarsAsync();
        }

        /// <summary>Write pending var changes now (app suspend).</summary>
        public void FlushVars() => _vars.Flush();

        private async Task PushVarsAsync()
        {
            if (!_loaded) return;
            var json = JsonConvert.SerializeObject(_vars.Snapshot());
            await EvalAsync($"window.__ptUwpSetVars(JSON.parse({JsStr(json)}));");
        }

        // ── Card script loader ────────────────────────────────────────────────

        /// <summary>
        /// Inject and run a card-embedded script. Disables any previously active card script so
        /// its event handlers stop firing. Re-injection is skipped if the same script is active.
        /// </summary>
        public async Task LoadCardScriptAsync(string script, string scriptName, string characterName)
        {
            var extId = $"{scriptName}:{characterName}";
            if (_activeCardExtId == extId) return;

            if (_activeCardExtId != null) DropActiveCardState(_activeCardExtId);

            _disabledCardExtIds.Remove(extId);
            _activeCardExtId = extId;
            _activeCardScript = script ?? "";
            if (!_avatarWanted && _activeCardScript.IndexOf("getCharacterAvatar", StringComparison.Ordinal) >= 0)
            {
                _avatarWanted = true;
                await PushAvatarAsync();
            }
            await PushDisabledAsync();

            if (!_loaded) return; // PushStateAfterLoadAsync re-injects it once the sandbox is up
            await InjectCardScriptAsync();
        }

        /// <summary>Disable the active card script (the new character has none).</summary>
        public async Task UnloadCardScriptAsync()
        {
            if (_activeCardExtId == null) return;
            DropActiveCardState(_activeCardExtId);
            _activeCardExtId = null;
            _activeCardScript = null;
            await PushDisabledAsync();
        }

        private void DropActiveCardState(string oldExtId)
        {
            // Injection keys are the JS-side ids, not the composite card id: drop every key that
            // does not belong to a known user or bundled extension.
            foreach (var key in _promptInjections.Keys.Where(k => !_userExtensionIds.Contains(k)).ToList())
                _promptInjections.Remove(key);
            _disabledCardExtIds.Add(oldExtId);
            _messageActionSets.Clear();
            _buttonSets.Clear();
            _headerButtonSets.Remove(oldExtId);
            _headerMenuSets.Remove(oldExtId);
            ButtonSetsChanged?.Invoke(this, EventArgs.Empty);
            ActionSetsChanged?.Invoke(this, EventArgs.Empty);
        }

        private async Task InjectCardScriptAsync()
        {
            var extId = _activeCardExtId;
            var script = _activeCardScript;
            if (extId == null || string.IsNullOrWhiteSpace(script)) return;
            await EvalAsync($"window.__ptCurrentExtId={JsStr(extId)};if(window.PT)window.PT.cardExtensionId={JsStr(extId)};");
            await RunScriptAsync(script, extId);
            await EvalAsync("window.__ptCurrentExtId=null;");
            DebugLogger.Log($"[JsExtensionHost] Card script '{extId}' loaded");
            await DispatchEventAsync("CHARACTER_LOADED");
        }

        // ── ScriptNotify handler ──────────────────────────────────────────────

        private void OnScriptNotify(object sender, NotifyEventArgs e)
        {
            // V28: nothing may escape to the dispatcher
            try
            {
                JObject msg;
                try { msg = JObject.Parse(e.Value); }
                catch { return; }
                HandleBridgeMessage(msg);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[JsExtensionHost] bridge error: {ex.Message}", LogLevel.Error);
            }
        }

        /// <summary>
        /// Handle one bridge message. Public so a panel page that hosts its own WebView can forward
        /// the messages it receives.
        /// </summary>
        public void HandleBridgeMessage(JObject msg)
        {
            if (msg == null) return;
            var m = msg.Value<string>("m");
            switch (m)
            {
                case "setPromptInjection":
                {
                    var id   = msg.Value<string>("id") ?? "";
                    var text = msg.Value<string>("text");
                    if (string.IsNullOrWhiteSpace(text))
                        _promptInjections.Remove(id);
                    else
                        _promptInjections[id] = new PromptInjection
                        {
                            ExtensionId = id,
                            Text     = text,
                            Position = ReadInt(msg["pos"], 1),
                            Depth    = ReadInt(msg["dep"], 0)
                        };
                    break;
                }

                case "registerButtons":
                    HandleRegisterButtons(msg.Value<string>("id"), msg.Value<string>("json"));
                    break;

                case "clearButtons":
                    HandleClearButtons(msg.Value<string>("id"));
                    break;

                case "setMessageHeader":
                {
                    var idx   = ReadInt(msg["idx"], -1);
                    var extId = msg.Value<string>("extId") ?? "";
                    var text  = msg.Value<string>("text") ?? "";
                    if (idx < 0) break;
                    var list = _messageHeaders.TryGetValue(idx, out var existing) ? existing : new List<object>();
                    list.RemoveAll(h => (h as MessageHeaderEntry)?.ExtensionId == extId);
                    if (!string.IsNullOrWhiteSpace(text))
                        list.Add(new MessageHeaderEntry
                        {
                            Text = text,
                            ExtensionId = extId,
                            CollapsibleText = msg.Value<string>("collapsible") ?? ""
                        });
                    if (list.Count == 0) _messageHeaders.Remove(idx);
                    else _messageHeaders[idx] = list;
                    MessageHeadersChanged?.Invoke(this, EventArgs.Empty);
                    break;
                }

                case "clearMessageHeader":
                    if (_messageHeaders.Remove(ReadInt(msg["idx"], -1)))
                        MessageHeadersChanged?.Invoke(this, EventArgs.Empty);
                    break;

                case "clearAllHeaders":
                    _messageHeaders.Clear();
                    MessageHeadersChanged?.Invoke(this, EventArgs.Empty);
                    break;

                case "registerHeaderButtons":
                    _headerButtonSets[msg.Value<string>("id") ?? ""] = ParseObjectList(msg.Value<string>("json"), m);
                    ActionSetsChanged?.Invoke(this, EventArgs.Empty);
                    break;

                case "clearHeaderButtons":
                    _headerButtonSets.Remove(msg.Value<string>("id") ?? "");
                    ActionSetsChanged?.Invoke(this, EventArgs.Empty);
                    break;

                case "registerHeaderMenu":
                    _headerMenuSets[msg.Value<string>("id") ?? ""] = ParseObjectList(msg.Value<string>("json"), m);
                    ActionSetsChanged?.Invoke(this, EventArgs.Empty);
                    break;

                case "clearHeaderMenu":
                    _headerMenuSets.Remove(msg.Value<string>("id") ?? "");
                    ActionSetsChanged?.Invoke(this, EventArgs.Empty);
                    break;

                case "registerMessageActions":
                    _messageActionSets[msg.Value<string>("id") ?? ""] = ParseObjectList(msg.Value<string>("json"), m);
                    ActionSetsChanged?.Invoke(this, EventArgs.Empty);
                    break;

                case "clearMessageActions":
                    _messageActionSets.Remove(msg.Value<string>("id") ?? "");
                    ActionSetsChanged?.Invoke(this, EventArgs.Empty);
                    break;

                case "registerOutputFilter":
                {
                    var id = msg.Value<string>("id") ?? "";
                    var pattern = msg.Value<string>("pattern") ?? "";
                    try
                    {
                        // Validate now so a bad pattern is reported once instead of on every message
                        Regex.IsMatch("", pattern, RegexOptions.IgnoreCase, RegexTimeout);
                        _outputFilters[id] = pattern;
                        DebugLogger.Log($"[JsExt] Output filter registered for '{id}': {pattern}");
                    }
                    catch (Exception ex)
                    {
                        DebugLogger.Log($"[JsExt] Invalid output filter regex for '{id}': {ex.Message}");
                    }
                    break;
                }

                case "clearOutputFilter":
                    _outputFilters.Remove(msg.Value<string>("id") ?? "");
                    break;

                case "sendMessage":
                    FireMessageSendRequest(msg.Value<string>("text"));
                    break;

                case "saveAllSettings":
                    _storage.SaveAllSettingsJson(msg.Value<string>("json"));
                    break;

                case "showEditDialog":
                    RaiseEditDialog(msg.Value<string>("title"), msg.Value<string>("fields"), msg.Value<string>("cbId"));
                    break;

                case "generateHidden":
                    RaiseHiddenGenerate(msg.Value<string>("prompt"), msg.Value<string>("cbId"));
                    break;

                case "generateImage":
                    RaiseImageGenerate(msg.Value<string>("prompt"), msg.Value<string>("options"), msg.Value<string>("cbId"));
                    break;

                case "insertMessage":
                    FireInsertMessageRequest(msg.Value<string>("content"), msg.Value<string>("options"));
                    break;

                case "setStatus":
                    _status = msg.Value<string>("message") ?? "";
                    StatusChanged?.Invoke(this, _status);
                    break;

                case "getAvailableModels":
                {
                    var cbId = msg.Value<string>("cbId") ?? "";
                    if (ModelsRequested != null) ModelsRequested.Invoke(this, cbId);
                    else Forget(CompleteGetModelsAsync(cbId, null));
                    break;
                }

                case "setCurrentModel":
                {
                    var req = new SetModelRequest
                    {
                        ModelName = msg.Value<string>("model") ?? "",
                        CbId      = msg.Value<string>("cbId") ?? ""
                    };
                    if (SetModelRequested != null) SetModelRequested.Invoke(this, req);
                    else Forget(CompleteSetModelAsync(req.CbId, false));
                    break;
                }

                case "importCharacterFromUrl":
                case "importCharacterFromBase64":
                {
                    var req = new ImportCharacterRequest
                    {
                        Url      = msg.Value<string>("url") ?? "",
                        Base64   = msg.Value<string>("base64") ?? "",
                        FileName = msg.Value<string>("filename") ?? "",
                        CbId     = msg.Value<string>("cbId") ?? ""
                    };
                    var empty = m == "importCharacterFromUrl"
                        ? string.IsNullOrWhiteSpace(req.Url)
                        : string.IsNullOrWhiteSpace(req.Base64);
                    if (empty || ImportCharacterRequested == null) Forget(DeliverImportResultAsync(req.CbId, false));
                    else ImportCharacterRequested.Invoke(this, req);
                    break;
                }

                case "showToast":
                    ToastRequested?.Invoke(this, new ToastRequest
                    {
                        Type    = msg.Value<string>("type") ?? "",
                        Message = msg.Value<string>("message") ?? ""
                    });
                    break;

                case "varsSet":
                    _vars.Set(msg.Value<string>("key"), msg.Value<string>("value"));
                    break;

                case "varsDelete":
                    _vars.Delete(msg.Value<string>("key"));
                    break;

                case "varsClear":
                    _vars.Clear();
                    break;

                case "registerCharacterSettings":
                    RegisterCharacterSettings(msg.Value<string>("id") ?? "", msg.Value<string>("json"));
                    break;

                case "registerPanel":
                    RegisterPanel(msg.Value<string>("id") ?? "", msg.Value<string>("json"));
                    break;

                case "reportHook":
                {
                    var extId     = msg.Value<string>("extId") ?? "";
                    var eventName = msg.Value<string>("event") ?? "";
                    if (extId.Length > 0 && eventName.Length > 0)
                    {
                        if (!_extensionHooks.TryGetValue(extId, out var set))
                            _extensionHooks[extId] = set = new HashSet<string>();
                        set.Add(eventName);
                    }
                    break;
                }

                case "log":
                    DebugLogger.Log($"[JsExt] {msg.Value<string>("msg")}");
                    break;
            }
        }

        private void RaiseEditDialog(string title, string fieldsJson, string cbId)
        {
            var req = new EditDialogRequest
            {
                Title      = string.IsNullOrEmpty(title) ? "Edit" : title,
                FieldsJson = fieldsJson ?? "[]",
                CbId       = cbId ?? ""
            };
            try
            {
                var arr = JArray.Parse(req.FieldsJson);
                for (int i = 0; i < arr.Count; i++)
                {
                    if (!(arr[i] is JObject obj)) continue;
                    var field = new ExtensionEditField
                    {
                        Key   = obj.Value<string>("key") ?? ("field" + i),
                        Label = obj.Value<string>("label") ?? ("Field " + (i + 1)),
                        Value = obj["value"]?.ToString() ?? "",
                        Type  = obj.Value<string>("type") ?? "text"
                    };
                    if (obj["options"] is JArray opts)
                        field.Options = opts.Select(o => o.ToString()).ToList();
                    req.Fields.Add(field);
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[JsExt] showEditDialog parse error: {ex.Message}");
                Forget(CancelEditDialogAsync(req.CbId));
                return;
            }

            if (EditDialogRequested != null) EditDialogRequested.Invoke(this, req);
            else Forget(CancelEditDialogAsync(req.CbId)); // nobody can show it — never leave the promise pending
        }

        private void RaiseHiddenGenerate(string prompt, string cbId)
        {
            if (string.IsNullOrWhiteSpace(prompt)) { Forget(ResolveHiddenGenerateAsync(cbId ?? "", "")); return; } // never leave the JS promise pending
            if (HiddenGenerateRequested != null)
                HiddenGenerateRequested.Invoke(this, new HiddenGenerateRequest { Prompt = prompt, CbId = cbId ?? "" });
            else
                Forget(ResolveHiddenGenerateAsync(cbId ?? "", "")); // no chat open
        }

        private void RaiseImageGenerate(string prompt, string optionsJson, string cbId)
        {
            if (string.IsNullOrWhiteSpace(prompt)) { Forget(ResolveImageGenerateAsync(cbId ?? "", "")); return; } // never leave the JS promise pending
            if (ImageGenerateRequested != null)
                ImageGenerateRequested.Invoke(this, new ImageGenerateRequest
                {
                    Prompt      = prompt,
                    OptionsJson = ExpandImageMarkers(optionsJson, "sourceImageBase64"),
                    CbId        = cbId ?? ""
                });
            else
                Forget(ResolveImageGenerateAsync(cbId ?? "", ""));
        }

        /// <summary>Replace the short references the shim sends for images C# already holds.</summary>
        private string ExpandImageMarkers(string optionsJson, string field)
        {
            if (string.IsNullOrWhiteSpace(optionsJson)) return "{}";
            if (optionsJson.IndexOf("__PT_", StringComparison.Ordinal) < 0) return optionsJson;
            try
            {
                var obj = JObject.Parse(optionsJson);
                var value = obj.Value<string>(field);
                if (value == null) return optionsJson;
                if (value == AvatarMarker)
                {
                    if (_avatarBase64.Length > 0) obj[field] = _avatarBase64;
                    else obj.Remove(field);
                }
                else if (value.StartsWith(ImageMarker, StringComparison.Ordinal))
                {
                    var token = value.Substring(ImageMarker.Length);
                    var found = _recentImages.FirstOrDefault(kv => kv.Key == token).Value;
                    if (!string.IsNullOrEmpty(found)) obj[field] = found;
                    else obj.Remove(field);
                }
                else return optionsJson;
                return obj.ToString(Formatting.None);
            }
            catch { return optionsJson; }
        }

        private void RegisterCharacterSettings(string extId, string fieldsJson)
        {
            try
            {
                var arr = JArray.Parse(fieldsJson ?? "[]");
                var fields = new List<ExtensionCharSettingField>();
                for (int i = 0; i < arr.Count; i++)
                {
                    if (!(arr[i] is JObject obj)) continue;
                    var field = new ExtensionCharSettingField
                    {
                        Key     = obj.Value<string>("key") ?? ("field" + i),
                        Label   = obj.Value<string>("label") ?? ("Field " + (i + 1)),
                        Type    = obj.Value<string>("type") ?? "text",
                        Default = obj["default"]?.ToString() ?? "",
                        Source  = obj.Value<string>("source")
                    };
                    if (obj["options"] is JArray opts)
                        field.Options = opts.OfType<JObject>()
                            .Select(o => new KeyValuePair<string, string>(
                                o.Value<string>("label") ?? "", o.Value<string>("value") ?? ""))
                            .ToList();
                    fields.Add(field);
                }
                _charSettingsDefs[extId] = fields;
                DebugLogger.Log($"[JsExt] Character settings registered for '{extId}': {fields.Count} field(s)");
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[JsExt] registerCharacterSettings parse error: {ex.Message}");
            }
        }

        private void RegisterPanel(string extId, string configJson)
        {
            try
            {
                var cfg = JObject.Parse(configJson ?? "{}");
                _panelRegistrations[extId] = new ExtensionPanelRegistration
                {
                    ExtensionId = extId,
                    Title = cfg.Value<string>("title") ?? extId,
                    Html  = cfg.Value<string>("html") ?? "",
                    Css   = cfg.Value<string>("css") ?? ""
                };
                PanelRegistrationsChanged?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[JsExt] registerPanel parse error: {ex.Message}");
            }
        }

        // ── Sandbox loading ───────────────────────────────────────────────────

        private const string SandboxHtml =
            "<!DOCTYPE html><html><head><meta charset='utf-8'>" +
            // No network or other resources from inside the sandbox. 'unsafe-eval' is needed because
            // every script is delivered through InvokeScriptAsync("eval", ...).
            "<meta http-equiv='Content-Security-Policy' content=\"default-src 'none'; script-src 'unsafe-inline' 'unsafe-eval';\">" +
            "</head><body></body></html>";

        private async Task<bool> NavigateToBlankAsync()
        {
            var webView = _webView;
            var tcs = new TaskCompletionSource<bool>();
            TypedEventHandler<WebView, WebViewNavigationCompletedEventArgs> handler = null;
            handler = (s, e) =>
            {
                webView.NavigationCompleted -= handler;
                tcs.TrySetResult(e.IsSuccess);
            };
            webView.NavigationCompleted += handler;
            webView.NavigateToString(SandboxHtml);

            var finished = await Task.WhenAny(tcs.Task, Task.Delay(15000));
            if (finished != tcs.Task)
            {
                webView.NavigationCompleted -= handler;
                return false;
            }
            return await tcs.Task;
        }

        private async Task LoadExtensionScriptsAsync()
        {
            // 1. Bridge shim, then the PT API (identical to the Android copy)
            await EvalAsync(ReadAsset("uwp_bridge_shim.js"));
            var apiJs = _storage.GetPtApiScript();
            if (string.IsNullOrEmpty(apiJs))
            {
                DebugLogger.Log("[JsExtensionHost] Failed to read pt_api.js", LogLevel.Error);
                return;
            }
            await EvalAsync(apiJs);
            await EvalAsync("if(window.__ptUwpPostInit)window.__ptUwpPostInit();");

            // 2. Restore persisted settings
            var settingsJson = _storage.LoadAllSettingsJson();
            if (!IsValidJson(settingsJson)) settingsJson = "{}";
            await EvalAsync(
                "(function(s){if(!window.PT||!s)return;for(var k in s){if(s.hasOwnProperty(k))PT.extension_settings[k]=s[k];}})(" +
                $"JSON.parse({JsStr(settingsJson)}));");

            // 3. Optional bundled jQuery and SillyTavern compatibility shim (loaded only if shipped)
            var jquery = ReadAsset("jquery.min.js", optional: true);
            if (jquery != null) await EvalAsync(jquery);
            var compat = ReadAsset("st_compat.js", optional: true);
            if (compat != null) await EvalAsync(compat);

            // 4. Every enabled extension — bundled first, then user-installed
            var extensions = _storage.ListExtensions();
            var enabled = extensions.Where(e => e.Enabled)
                                    .OrderByDescending(e => e.Bundled)
                                    .ToList();
            DebugLogger.Log($"[JsExtensionHost] Loading {enabled.Count} JS extension(s)");
            _avatarWanted = (_activeCardScript ?? "").IndexOf("getCharacterAvatar", StringComparison.Ordinal) >= 0;
            foreach (var ext in enabled)
            {
                try
                {
                    var rawScript = _storage.GetExtensionScript(ext);
                    if (string.IsNullOrWhiteSpace(rawScript)) continue;
                    if (rawScript.IndexOf("getCharacterAvatar", StringComparison.Ordinal) >= 0) _avatarWanted = true;

                    var script = !ext.Bundled && (rawScript.Contains("import ") || rawScript.Contains("export "))
                        ? StripEsModuleSyntax(rawScript)
                        : rawScript;
                    var extUrl = ext.Bundled ? null : $"https://pt-ext.local/extensions/{ext.Id}/index.js";

                    DebugLogger.Log($"[JsExtensionHost] Loading '{ext.Name}' ({script.Length} chars)");
                    await EvalAsync($"window.__ptCurrentExtId={JsStr(ext.Id)};window.__ptCurrentExtUrl={(extUrl == null ? "null" : JsStr(extUrl))};");
                    await RunScriptAsync(script, ext.Id);
                    await EvalAsync("window.__ptCurrentExtId=null;window.__ptCurrentExtUrl=null;");

                    if (!ext.Bundled) AutoRegisterPanel(ext, rawScript);
                }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[JsExtensionHost] Error loading '{ext.Name}': {ex.Message}", LogLevel.Error);
                }
            }

            // Known user/bundled ids, so card-script cleanup can tell their injections apart
            _userExtensionIds = new HashSet<string>(extensions.Select(e => e.Id));

            // 5. Lifecycle events for extensions that wait for APP_READY
            await EvalAsync(
                "(function(){['SETTINGS_LOADED_BEFORE','SETTINGS_LOADED_AFTER','EXTENSION_SETTINGS_LOADED','APP_READY']" +
                ".forEach(function(e){if(window.__ptDispatchEvent)window.__ptDispatchEvent(e,null);});})();");
        }

        /// <summary>Re-apply everything C# mirrors into the page after a (re)load.</summary>
        private async Task PushStateAfterLoadAsync()
        {
            await EvalAsync($"window.__ptUwpSetContext({JsStr(_contextJson)});");
            await EvalAsync($"window.__ptUwpSetImageCaps({JsStr(_imageCapsJson)});");
            await PushDisabledAsync();
            await PushVarsAsync();
            await PushAvatarAsync();
            if (_messageHeaders.Count > 0) await PushMessageHeadersAsync(_messageHeaders);
            if (_activeCardExtId != null) await InjectCardScriptAsync();
        }

        /// <summary>
        /// Script that seeds another WebView (an extension panel that loaded the shim and pt_api.js
        /// itself) with the current context, image capabilities, variables and saved settings.
        /// </summary>
        public string BuildPanelStateScript()
        {
            var settingsJson = _storage.LoadAllSettingsJson();
            if (!IsValidJson(settingsJson)) settingsJson = "{}";
            var varsJson = JsonConvert.SerializeObject(_vars.Snapshot());
            return
                "if(window.__ptUwpPostInit)window.__ptUwpPostInit();" +
                $"if(window.__ptUwpSetContext)window.__ptUwpSetContext({JsStr(_contextJson)});" +
                $"if(window.__ptUwpSetImageCaps)window.__ptUwpSetImageCaps({JsStr(_imageCapsJson)});" +
                $"if(window.__ptUwpSetVars)window.__ptUwpSetVars(JSON.parse({JsStr(varsJson)}));" +
                "(function(s){if(!window.PT||!s)return;for(var k in s){if(s.hasOwnProperty(k))PT.extension_settings[k]=s[k];}})(" +
                $"JSON.parse({JsStr(settingsJson)}));";
        }

        /// <summary>
        /// Run one extension script. The script is evaluated inside a try/catch in the page so a
        /// syntax or load error is logged with its message instead of failing silently.
        /// </summary>
        private Task RunScriptAsync(string script, string extId)
            => EvalAsync(
                "(function(){try{(0,eval)(" + JsStr(script) + ");}catch(e){" +
                "if(window.PtBridge)PtBridge.log('[' + " + JsStr(extId) + " + '] load error: ' + (e&&e.message?e.message:e));}})();");

        private static string ReadAsset(string filename, bool optional = false)
        {
            try
            {
                var path = Path.Combine(
                    Windows.ApplicationModel.Package.Current.InstalledLocation.Path,
                    "Assets", "Extensions", filename);
                if (File.Exists(path)) return File.ReadAllText(path);
            }
            catch { }
            return optional ? null : $"/* missing: {filename} */";
        }

        // ── Panel entry point detection ───────────────────────────────────────

        private void AutoRegisterPanel(JsExtensionItem ext, string rawScript)
        {
            try
            {
                var extDir = _storage.GetExtensionDir(ext);
                var entryPoint = DetectPanelEntryPoint(extDir, rawScript);
                if (entryPoint == null) return;

                var title = ReadManifestDisplayName(extDir) ?? PrettifyName(ext.Name);
                _panelRegistrations[ext.Id] = new ExtensionPanelRegistration
                {
                    ExtensionId  = ext.Id,
                    Title        = title,
                    ExtensionDir = extDir,
                    EntryPoint   = entryPoint,
                    UrlParams    = entryPoint.Contains("library.html") ? "?embedded=1&csrf=pt-panel-noop" : "?csrf=pt-panel-noop",
                    Bundled      = ext.Bundled
                };
                PanelRegistrationsChanged?.Invoke(this, EventArgs.Empty);
                DebugLogger.Log($"[JsExtensionHost] Auto-registered panel '{title}' for '{ext.Id}' (entry: {entryPoint})");
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[JsExtensionHost] Panel detection failed for '{ext.Id}': {ex.Message}");
            }
        }

        /// <summary>
        /// Finds a standalone web panel entry point: an .html file in the extension root (or one
        /// folder below) whose file name is referenced in index.js. Returns a relative path such as
        /// "browser.html" or "app/library.html", or null when the extension has no web panel.
        /// </summary>
        public static string DetectPanelEntryPoint(string extDir, string scriptContent)
        {
            if (string.IsNullOrEmpty(extDir) || !Directory.Exists(extDir)) return null;
            var candidates = new List<string>();
            foreach (var f in Directory.GetFiles(extDir))
                if (f.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
                    candidates.Add(Path.GetFileName(f));
            foreach (var sub in Directory.GetDirectories(extDir).OrderBy(d => d, StringComparer.Ordinal))
                foreach (var f in Directory.GetFiles(sub))
                    if (f.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
                        candidates.Add(Path.GetFileName(sub) + "/" + Path.GetFileName(f));

            if (candidates.Count == 0) return null;

            var script = scriptContent ?? "";
            var referenced = candidates
                .Where(rel => script.Contains(rel.Substring(rel.LastIndexOf('/') + 1)))
                .ToList();

            return referenced.FirstOrDefault(r => !r.Contains("/"))
                ?? referenced.FirstOrDefault()
                ?? candidates.FirstOrDefault(r => !r.Contains("/"));
        }

        private static string ReadManifestDisplayName(string extDir)
        {
            try
            {
                var manifest = Path.Combine(extDir, "manifest.json");
                if (!File.Exists(manifest)) return null;
                var json = JObject.Parse(File.ReadAllText(manifest));
                var raw = json.Value<string>("display_name");
                if (string.IsNullOrWhiteSpace(raw))
                {
                    raw = json.Value<string>("name");
                    if (string.IsNullOrWhiteSpace(raw) || raw.Contains("-") || raw.Contains("_")) return null;
                }
                // "BotBrowser" → "Bot Browser"
                raw = Regex.Replace(raw, "([a-z])([A-Z])", "$1 $2", RegexOptions.None, RegexTimeout);
                raw = Regex.Replace(raw, "([A-Z]+)([A-Z][a-z])", "$1 $2", RegexOptions.None, RegexTimeout);
                return raw.Trim();
            }
            catch { return null; }
        }

        private static string PrettifyName(string name)
        {
            try
            {
                var s = Regex.Replace(name ?? "", "^sillytavern-", "", RegexOptions.IgnoreCase, RegexTimeout);
                s = Regex.Replace(s, "-(?:master|main|latest)$", "", RegexOptions.IgnoreCase, RegexTimeout);
                var words = s.Replace("-", " ").Replace("_", " ")
                    .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(w => char.ToUpperInvariant(w[0]) + w.Substring(1));
                return string.Join(" ", words);
            }
            catch { return name ?? ""; }
        }

        // ── ES module syntax ──────────────────────────────────────────────────

        /// <summary>
        /// Strip ES module import/export syntax so SillyTavern-style extensions written as modules
        /// can run in the (non-module) eval context. On any regex timeout the script is returned
        /// unchanged (V31).
        /// </summary>
        public static string StripEsModuleSyntax(string script)
        {
            if (string.IsNullOrEmpty(script)) return script;
            try
            {
                var result = script;
                const string spec = @"(?:\{[^}]*\}|\*\s+as\s+\w+|\w+)";

                // import ... from '...'  (braces may span lines)
                result = Regex.Replace(result,
                    @"^[ \t]*import\s+" + spec + @"(?:\s*,\s*" + spec + @")*\s+from\s+['""][^'""]*['""][ \t]*;?[ \t]*\r?$",
                    "", RegexOptions.Multiline, RegexTimeout);
                // fallback for brace imports in the middle of a line
                result = Regex.Replace(result,
                    @"import\s*\{[^}]*\}\s*from\s*['""][^'""]*['""];?",
                    "", RegexOptions.None, RegexTimeout);
                // bare side-effect imports: import '...'
                result = Regex.Replace(result,
                    @"^[ \t]*import\s+['""][^'""]*['""][ \t]*;?[ \t]*\r?$",
                    "", RegexOptions.Multiline, RegexTimeout);
                // export default <value>  → <value>
                result = Regex.Replace(result,
                    @"^[ \t]*export\s+default\s+",
                    "", RegexOptions.Multiline, RegexTimeout);
                // export const/let/var/function/async function/class → the declaration
                result = Regex.Replace(result,
                    @"^[ \t]*export\s+((?:async\s+)?(?:const|let|var|function|class)\s)",
                    "$1", RegexOptions.Multiline, RegexTimeout);
                // export { ... } [from '...'];
                result = Regex.Replace(result,
                    @"^[ \t]*export\s*\{[^}]*\}\s*(?:from\s*['""][^'""]*['""])?[ \t]*;?[ \t]*\r?$",
                    "", RegexOptions.Multiline, RegexTimeout);

                // import.meta cannot be assigned ('import' is a reserved word), so replace it textually
                result = result.Replace("import.meta.url", "(window.__ptCurrentExtUrl||'https://pt-ext.local/index.js')");
                result = result.Replace("import.meta.resolve", "function(s){return s;}");
                result = result.Replace("import.meta", "({url:(window.__ptCurrentExtUrl||'https://pt-ext.local/index.js'),resolve:function(s){return s;}})");
                return result;
            }
            catch (RegexMatchTimeoutException)
            {
                return script;
            }
        }

        // ── Private helpers ───────────────────────────────────────────────────

        /// <summary>JSON string literal — also a valid JavaScript string literal (V34).</summary>
        private static string JsStr(string s) => JsonConvert.SerializeObject(s ?? "");

        private static bool IsValidJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return false;
            try { JToken.Parse(json); return true; }
            catch { return false; }
        }

        private static int ReadInt(JToken token, int fallback)
        {
            if (token == null) return fallback;
            try
            {
                switch (token.Type)
                {
                    case JTokenType.Integer: return (int)token.Value<long>();
                    case JTokenType.Float:   return (int)token.Value<double>();
                    case JTokenType.String:  return int.TryParse(token.Value<string>(), out var n) ? n : fallback;
                    default: return fallback;
                }
            }
            catch { return fallback; }
        }

        private static List<object> ParseObjectList(string json, string what)
        {
            try
            {
                var arr = JArray.Parse(string.IsNullOrWhiteSpace(json) ? "[]" : json);
                return arr.OfType<JObject>().Cast<object>().ToList();
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[JsExt] {what} parse error: {ex.Message}");
                return new List<object>();
            }
        }

        /// <summary>Observe a fire-and-forget task so its exception is never left unobserved.</summary>
        private static void Forget(Task task)
        {
            task?.ContinueWith(
                t => DebugLogger.Log($"[JsExtensionHost] {t.Exception?.GetBaseException().Message}", LogLevel.Error),
                TaskContinuationOptions.OnlyOnFaulted);
        }

        private async Task EvalAsync(string script)
        {
            var webView = _webView;
            if (webView == null || string.IsNullOrEmpty(script)) return;
            try
            {
                if (webView.Dispatcher.HasThreadAccess)
                {
                    await webView.InvokeScriptAsync("eval", new[] { script });
                }
                else
                {
                    var tcs = new TaskCompletionSource<bool>();
                    await webView.Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
                    {
                        try { await webView.InvokeScriptAsync("eval", new[] { script }); }
                        catch (Exception ex) { DebugLogger.Log($"[JsExtensionHost] eval error: {ex.Message}"); }
                        finally { tcs.TrySetResult(true); }
                    });
                    await tcs.Task;
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[JsExtensionHost] eval error: {ex.Message}");
            }
        }

        private void ClearAllState()
        {
            _promptInjections.Clear();
            _buttonSets.Clear();
            _headerButtonSets.Clear();
            _headerMenuSets.Clear();
            _messageActionSets.Clear();
            _outputFilters.Clear();
            _messageHeaders.Clear();
            _extensionHooks.Clear();
            _charSettingsDefs.Clear();
            _panelRegistrations.Clear();
            _status = "";
            ButtonSetsChanged?.Invoke(this, EventArgs.Empty);
            ActionSetsChanged?.Invoke(this, EventArgs.Empty);
            MessageHeadersChanged?.Invoke(this, EventArgs.Empty);
            PanelRegistrationsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // ── Supporting types ──────────────────────────────────────────────────────

    public class PromptInjection
    {
        public string ExtensionId { get; set; }
        public string Text     { get; set; }
        public int    Position { get; set; }  // 0 = before char defs, 1 = after char defs, 2 = in chat
        public int    Depth    { get; set; }
    }

    public class EditDialogRequest
    {
        public string Title      { get; set; }
        public string FieldsJson { get; set; }
        public string CbId       { get; set; }
        /// <summary>The parsed fields of <see cref="FieldsJson"/>.</summary>
        public List<ExtensionEditField> Fields { get; } = new List<ExtensionEditField>();
    }

    public class HiddenGenerateRequest
    {
        public string Prompt { get; set; }
        public string CbId   { get; set; }
    }

    public class ImageGenerateRequest
    {
        public string Prompt      { get; set; }
        public string OptionsJson { get; set; }
        public string CbId        { get; set; }
    }

    public class InsertMessageRequest
    {
        public string Content     { get; set; }
        public string OptionsJson { get; set; }
    }

    public class SetModelRequest
    {
        public string ModelName { get; set; }
        public string CbId      { get; set; }
    }

    public class ImportCharacterRequest
    {
        public string Url      { get; set; }
        public string Base64   { get; set; }
        public string FileName { get; set; }
        public string CbId     { get; set; }
    }

    public class ToastRequest
    {
        public string Type    { get; set; }
        public string Message { get; set; }
    }
}
