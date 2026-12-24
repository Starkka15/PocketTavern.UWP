using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Windows.Storage;
using Windows.UI.Core;
using PocketTavern.UWP.Data;
using PocketTavern.UWP.Models;
using PocketTavern.UWP.Services;
// Aliases instead of "using System.Text.RegularExpressions": that namespace has its own Group type.
using Regex = System.Text.RegularExpressions.Regex;
using RegexOptions = System.Text.RegularExpressions.RegexOptions;
using RegexMatchTimeoutException = System.Text.RegularExpressions.RegexMatchTimeoutException;

namespace PocketTavern.UWP.ViewModels
{
    /// <summary>Outcome of a /scanlore run: either lore entries to confirm, or an error text.</summary>
    public class GroupScanloreResult
    {
        public List<string> Entries { get; set; } = new List<string>();
        public string Error { get; set; }
    }

    /// <summary>
    /// Group chat view model — port of Android GroupChatViewModel.kt.
    /// All public members must be called on the UI thread; every await resumes there, and the
    /// stream callbacks are marshaled through the CoreDispatcher (GroupStreamCollector).
    /// </summary>
    public class GroupChatViewModel : ViewModelBase
    {
        private const int MaxFollowUps = 3;
        private const int MaxHistoryMessages = 24;
        private const string NarratorName = "Narrator";
        private const string StreamingPlaceholderText = "\u2026";
        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(2000);

        private readonly LlmService _llm = new LlmService();
        private readonly SemaphoreSlim _saveLock = new SemaphoreSlim(1, 1);
        private readonly Random _rng = new Random();
        private readonly CoreDispatcher _dispatcher;

        private Group _group;
        private Dictionary<string, Character> _members = new Dictionary<string, Character>();
        private string _chatKey;
        private string _chatFileName;
        private string _lastSpeakerAvatar;

        private CancellationTokenSource _cts;
        private CancellationTokenSource _imageCts;
        private int _turnSeq;
        private ChatMessage _streamingMsg;
        private bool _cleanedUp;

        private string _inputText = "";
        private bool _isGenerating;
        private bool _isGeneratingImage;
        private bool _isLoading;
        private string _currentSpeaker = "";
        private string _currentApiName = "";
        private string _currentModelName = "";
        private string _error;

        /// <summary>One generation turn: its sequence number, the chat it writes to, its token.</summary>
        private sealed class TurnContext
        {
            public int Seq;
            public string ChatFile;
            public CancellationToken Ct;
        }

        /// <summary>Everything one LLM request needs, for either API style.</summary>
        private sealed class GenRequest
        {
            public string Prompt;
            public List<JObject> OaiMessages;
            public IList<string> StopSequences;
            public OaiPreset OaiPreset;
            public TextGenPreset TextGenPreset;
        }

        public GroupChatViewModel()
        {
            try { _dispatcher = Windows.ApplicationModel.Core.CoreApplication.MainView.CoreWindow.Dispatcher; }
            catch (Exception) { _dispatcher = null; }
        }

        // ── State ────────────────────────────────────────────────────────────

        public Group Group { get => _group; private set => Set(ref _group, value); }
        public ObservableCollection<ChatMessage> Messages { get; } = new ObservableCollection<ChatMessage>();

        /// <summary>Loaded member characters, in group order.</summary>
        public IReadOnlyList<Character> Members
        {
            get
            {
                var list = new List<Character>();
                if (_group?.Members == null) return list;
                foreach (var avatar in _group.Members)
                    if (avatar != null && _members.TryGetValue(avatar, out var ch)) list.Add(ch);
                return list;
            }
        }

        public string InputText { get => _inputText; set => Set(ref _inputText, value ?? ""); }
        public bool IsGenerating { get => _isGenerating; private set => Set(ref _isGenerating, value); }
        public bool IsGeneratingImage { get => _isGeneratingImage; private set => Set(ref _isGeneratingImage, value); }
        public bool IsLoading { get => _isLoading; private set => Set(ref _isLoading, value); }
        /// <summary>Name of whoever is being generated right now ("" when idle).</summary>
        public string CurrentSpeaker { get => _currentSpeaker; private set => Set(ref _currentSpeaker, value ?? ""); }
        public string CurrentApiName { get => _currentApiName; private set => Set(ref _currentApiName, value ?? ""); }
        public string CurrentModelName { get => _currentModelName; private set => Set(ref _currentModelName, value ?? ""); }
        public string CurrentChatFileName => _chatFileName;
        public string Error { get => _error; private set => Set(ref _error, value); }

        /// <summary>Raised on the UI thread whenever the streaming bubble's text grew.</summary>
        public event EventHandler StreamingUpdated;
        /// <summary>Raised when the user typed /scanlore [N]; the argument is the message count.</summary>
        public event EventHandler<int> ScanloreRequested;

        public void ClearError() => Error = null;

        public Character GetMemberByAvatar(string avatar)
            => avatar != null && _members.TryGetValue(avatar, out var ch) ? ch : null;

        public bool IsStreamingMessage(ChatMessage msg) => msg != null && ReferenceEquals(msg, _streamingMsg);

        /// <summary>True when this is the last character (non-user, non-narrator) message.</summary>
        public bool IsLastAiMessage(ChatMessage msg)
        {
            if (msg == null || msg.IsUser || msg.IsNarrator) return false;
            var idx = LastAiIndex();
            return idx >= 0 && ReferenceEquals(Messages[idx], msg);
        }

        // ── Load ─────────────────────────────────────────────────────────────

        public async Task LoadGroupAsync(string groupId)
        {
            IsLoading = true;
            try
            {
                var group = App.Groups.GetGroup(groupId);
                if (group == null)
                {
                    Error = "Group not found";
                    return;
                }
                NormalizeGroup(group);
                _chatKey = App.Groups.ChatFolderName(groupId);
                _members = await LoadMemberCharactersAsync(group.Members);
                Group = group;

                var config = App.Settings.GetLlmConfig();
                CurrentApiName = config.DisplayName;
                CurrentModelName = config.CurrentModel;

                // Load chat list; pick most recent or create new
                var chats = await App.Chats.GetChatInfosAsync(_chatKey);
                string chatFile;
                List<ChatMessage> messages;
                if (chats.Count > 0)
                {
                    chatFile = chats[0].FileName;
                    messages = await LoadMessagesAsync(chatFile);
                }
                else
                {
                    chatFile = await CreateChatFileAsync();
                    messages = new List<ChatMessage>();
                }

                if (_cleanedUp) return;
                _lastSpeakerAvatar = null;
                SetCurrentChat(chatFile);
                ReplaceMessages(messages);
            }
            catch (Exception ex)
            {
                Error = "Could not load the group: " + ex.Message;
            }
            finally
            {
                IsLoading = false;
            }
        }

        private static void NormalizeGroup(Group group)
        {
            if (group.Members == null) group.Members = new List<string>();
            if (group.DisabledMembers == null) group.DisabledMembers = new List<string>();
            if (group.Chats == null) group.Chats = new List<string>();
            if (group.SystemPrompt == null) group.SystemPrompt = "";
            if (group.WorldBook == null) group.WorldBook = "";
            if (group.Name == null) group.Name = "";
        }

        private static async Task<Dictionary<string, Character>> LoadMemberCharactersAsync(IEnumerable<string> avatars)
        {
            var result = new Dictionary<string, Character>();
            if (avatars == null) return result;
            foreach (var avatar in avatars)
            {
                if (string.IsNullOrEmpty(avatar) || result.ContainsKey(avatar)) continue;
                try
                {
                    var ch = await App.Characters.GetCharacterAsync(avatar);
                    if (ch != null) result[avatar] = ch;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine("GroupChat: could not load member " + avatar + ": " + ex.Message);
                }
            }
            return result;
        }

        private async Task<List<ChatMessage>> LoadMessagesAsync(string chatFile)
        {
            var chat = await App.Chats.LoadChatAsync(_chatKey, chatFile);
            var messages = chat?.Messages ?? new List<ChatMessage>();
            // Chats written by older builds have no sender avatar: fill it in from the name so
            // the bubble avatar and Regenerate work for them too.
            foreach (var m in messages)
            {
                if (m.IsUser || m.IsNarrator || !string.IsNullOrEmpty(m.SenderAvatar)) continue;
                m.SenderAvatar = FindAvatarByName(m.SenderName);
            }
            return messages;
        }

        private string FindAvatarByName(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            foreach (var kv in _members)
                if (kv.Value != null && kv.Value.Name == name) return kv.Key;
            return null;
        }

        private void ReplaceMessages(List<ChatMessage> messages)
        {
            _streamingMsg = null;
            Messages.Clear();
            if (messages == null) return;
            foreach (var m in messages) Messages.Add(m);
        }

        private void SetCurrentChat(string chatFile)
        {
            if (_chatFileName == chatFile) return;
            _chatFileName = chatFile;
            OnPropertyChanged(nameof(CurrentChatFileName));
        }

        /// <summary>Creates a new empty chat file and returns its name (Android: createNewChat).</summary>
        private async Task<string> CreateChatFileAsync()
        {
            var baseName = App.Chats.CreateChatFileName(_chatKey);
            var name = baseName;
            // Two chats created inside the same second must not overwrite each other
            var n = 2;
            while (App.Chats.GetChatFilePath(_chatKey, name) != null)
                name = baseName + " (" + (n++) + ")";

            await _saveLock.WaitAsync();
            try { await App.Chats.SaveChatAsync(_chatKey, name, new List<ChatMessage>()); }
            finally { _saveLock.Release(); }
            return name;
        }

        // ── Chat selector ────────────────────────────────────────────────────

        public async Task<List<ChatInfo>> GetChatsAsync()
        {
            if (_chatKey == null) return new List<ChatInfo>();
            return await App.Chats.GetChatInfosAsync(_chatKey);
        }

        public async Task SelectChatAsync(string fileName)
        {
            if (_group == null || _chatKey == null || string.IsNullOrEmpty(fileName)) return;
            StopGeneration();
            IsLoading = true;
            try
            {
                var messages = await LoadMessagesAsync(fileName);
                if (_cleanedUp) return;
                _lastSpeakerAvatar = null;
                SetCurrentChat(fileName);
                ReplaceMessages(messages);
            }
            catch (Exception ex)
            {
                Error = "Could not open the chat: " + ex.Message;
            }
            finally
            {
                IsLoading = false;
            }
        }

        public async Task DeleteChatAsync(string fileName)
        {
            if (_group == null || _chatKey == null || string.IsNullOrEmpty(fileName)) return;
            var isCurrent = fileName == _chatFileName;
            if (isCurrent) StopGeneration();
            try
            {
                await _saveLock.WaitAsync();
                try { await App.Chats.DeleteChatAsync(_chatKey, fileName); }
                finally { _saveLock.Release(); }

                if (!isCurrent) return;

                var chats = await App.Chats.GetChatInfosAsync(_chatKey);
                var newFile = chats.Count > 0 ? chats[0].FileName : await CreateChatFileAsync();
                var messages = await LoadMessagesAsync(newFile);
                if (_cleanedUp) return;
                _lastSpeakerAvatar = null;
                SetCurrentChat(newFile);
                ReplaceMessages(messages);
            }
            catch (Exception ex)
            {
                Error = "Could not delete the chat: " + ex.Message;
            }
        }

        public Task DeleteCurrentChatAsync()
            => _chatFileName == null ? Task.CompletedTask : DeleteChatAsync(_chatFileName);

        public async Task CreateNewChatAsync()
        {
            if (_group == null || _chatKey == null) return;
            StopGeneration();
            try
            {
                var fileName = await CreateChatFileAsync();
                if (_cleanedUp) return;
                _lastSpeakerAvatar = null;
                SetCurrentChat(fileName);
                ReplaceMessages(new List<ChatMessage>());
            }
            catch (Exception ex)
            {
                Error = "Could not create a new chat: " + ex.Message;
            }
        }

        // ── Input ────────────────────────────────────────────────────────────

        public async Task SendMessageAsync()
        {
            var group = _group;
            var chatFile = _chatFileName;
            if (group == null || chatFile == null) return;
            var text = (InputText ?? "").Trim();
            if (text.Length == 0 || IsGenerating) return;

            // /addlore <text> — append to group world book
            if (text.StartsWith("/addlore ", StringComparison.Ordinal))
            {
                var entry = text.Substring("/addlore ".Length).Trim();
                InputText = "";
                if (entry.Length > 0)
                {
                    try
                    {
                        var updated = await GroupWorldBookService.AppendEntryAsync(group.Id, entry);
                        if (updated != null) SetWorldBookText(group, updated);
                        await AddWorldBookNoticeAsync("* [World Book] Added: " + entry + " *", chatFile);
                    }
                    catch (Exception ex)
                    {
                        Error = "Could not add the lore entry: " + ex.Message;
                    }
                }
                return;
            }

            // /sysauto [hint] — generate a narrator scene description, optionally guided
            if (text.StartsWith("/sysauto", StringComparison.Ordinal))
            {
                var hint = text.Substring("/sysauto".Length).Trim();
                InputText = "";
                await RunTurnAsync(t => GenerateNarratorMessageAsync(group, hint.Length == 0 ? null : hint, t));
                return;
            }

            // /scanlore [N] — scan last N messages and extract lore entries
            if (text.StartsWith("/scanlore", StringComparison.Ordinal))
            {
                var arg = text.Substring("/scanlore".Length).Trim();
                var count = int.TryParse(arg, out var parsed) ? Math.Max(0, parsed) : 30;
                InputText = "";
                ScanloreRequested?.Invoke(this, count);
                return;
            }

            var userMsg = new ChatMessage { Content = text, IsUser = true };
            Messages.Add(userMsg);
            InputText = "";
            await RunTurnAsync(async t =>
            {
                await AppendMessageAsync(t.ChatFile, userMsg);
                await GenerateResponsesAsync(group, t);
            });
        }

        private async Task AddWorldBookNoticeAsync(string content, string chatFile)
        {
            var narratorMsg = new ChatMessage
            {
                Content = content,
                IsUser = false,
                IsNarrator = true,
                SenderName = NarratorName
            };
            if (_chatFileName == chatFile && !_cleanedUp) Messages.Add(narratorMsg);
            await AppendMessageAsync(chatFile, narratorMsg);
        }

        private void SetWorldBookText(Group group, string text)
        {
            group.WorldBook = text ?? "";
            if (ReferenceEquals(group, _group)) OnPropertyChanged(nameof(Group));
        }

        // ── Turn plumbing ────────────────────────────────────────────────────

        /// <summary>
        /// Runs one generation turn (one or more speakers). The chat file is captured up front;
        /// every step checks <see cref="IsTurnAlive"/> so nothing lands in another chat after the
        /// user switched chats, stopped the turn or left the page.
        /// </summary>
        private async Task RunTurnAsync(Func<TurnContext, Task> body)
        {
            if (IsGenerating || _cleanedUp) return;
            var chatFile = _chatFileName;
            if (chatFile == null) return;

            var cts = new CancellationTokenSource();
            _cts = cts;
            var turn = new TurnContext { Seq = ++_turnSeq, ChatFile = chatFile, Ct = cts.Token };
            Error = null;
            IsGenerating = true;
            try
            {
                await body(turn);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (turn.Seq == _turnSeq && !_cleanedUp) Error = ex.Message;
            }
            finally
            {
                if (turn.Seq == _turnSeq)
                {
                    RemoveStreamingMessage();
                    CurrentSpeaker = "";
                    IsGenerating = false;
                }
                if (ReferenceEquals(_cts, cts)) _cts = null;
                try { cts.Dispose(); } catch (Exception) { }
            }
        }

        private bool IsTurnAlive(TurnContext t)
        {
            if (_cleanedUp || t.Seq != _turnSeq || _chatFileName != t.ChatFile) return false;
            try { return !t.Ct.IsCancellationRequested; }
            catch (ObjectDisposedException) { return false; }
        }

        private void RemoveStreamingMessage()
        {
            var msg = _streamingMsg;
            _streamingMsg = null;
            if (msg != null) Messages.Remove(msg);
        }

        public void StopGeneration()
        {
            try { _cts?.Cancel(); } catch (Exception) { }
            // Invalidate the running turn: whatever it still reports is ignored from here on.
            _turnSeq++;
            RemoveStreamingMessage();
            CurrentSpeaker = "";
            IsGenerating = false;
        }

        /// <summary>Cancel everything in flight. Called from the page's OnNavigatedFrom.</summary>
        public void Cleanup()
        {
            _cleanedUp = true;
            StopGeneration();
            try { _imageCts?.Cancel(); } catch (Exception) { }
            // Android's group chat has no TTS, so there is no playback to stop here.
        }

        /// <summary>Messages as the prompt builders see them: without the streaming placeholder.</summary>
        private List<ChatMessage> HistorySnapshot()
        {
            var list = new List<ChatMessage>(Messages.Count);
            foreach (var m in Messages)
                if (!ReferenceEquals(m, _streamingMsg)) list.Add(m);
            return list;
        }

        private static string PersonaName()
        {
            var name = App.Settings.GetUserPersonaName();
            return string.IsNullOrWhiteSpace(name) ? "User" : name;
        }

        private static async Task<OaiPreset> LoadCurrentOaiPresetAsync()
        {
            try
            {
                var name = App.Settings.GetSelectedOaiPreset();
                return name != null ? await App.Presets.GetOaiPresetAsync(name) : null;
            }
            catch (Exception) { return null; }
        }

        private static async Task<TextGenPreset> LoadCurrentTextGenPresetAsync()
        {
            try
            {
                var name = App.Settings.GetSelectedTextGenPreset();
                return name != null ? await App.Presets.GetTextGenPresetAsync(name) : null;
            }
            catch (Exception) { return null; }
        }

        /// <summary>
        /// Streams one message into a placeholder bubble and, on success, commits it to the chat.
        /// On error the bubble is removed and <see cref="Error"/> is set; on stop it is removed.
        /// </summary>
        private async Task StreamMessageAsync(
            TurnContext t,
            string speakerName,
            string speakerAvatar,
            bool isNarrator,
            Func<ApiConfiguration, List<ChatMessage>, Task<GenRequest>> buildRequest,
            Func<string, string> finalize)
        {
            if (!IsTurnAlive(t)) return;

            var history = HistorySnapshot();
            CurrentSpeaker = speakerName;
            var placeholder = new ChatMessage
            {
                Content = StreamingPlaceholderText,
                IsUser = false,
                IsNarrator = isNarrator,
                SenderName = speakerName,
                SenderAvatar = speakerAvatar
            };
            _streamingMsg = placeholder;
            Messages.Add(placeholder);

            var collector = new GroupStreamCollector(_dispatcher, text => OnStreamText(placeholder, text));
            string errorMessage = null;
            try
            {
                var config = App.Settings.GetLlmConfig();
                var request = await buildRequest(config, history);
                if (IsTurnAlive(t))
                {
                    if (config.UsesChatCompletions)
                    {
                        await _llm.GenerateChatCompletionAsync(
                            config, request.OaiPreset ?? new OaiPreset(),
                            request.OaiMessages ?? new List<JObject>(), collector, t.Ct,
                            request.StopSequences); // "other speaker" stops apply here too, as on Android
                    }
                    else
                    {
                        await _llm.GenerateTextGenAsync(
                            config, request.TextGenPreset ?? new TextGenPreset(),
                            request.Prompt ?? "", collector, t.Ct, request.StopSequences);
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
            }
            finally
            {
                collector.Close();
            }

            // Stopped, chat switched or page left while streaming: drop the bubble, keep nothing.
            if (!IsTurnAlive(t) || !ReferenceEquals(_streamingMsg, placeholder))
            {
                if (ReferenceEquals(_streamingMsg, placeholder)) _streamingMsg = null;
                Messages.Remove(placeholder);
                return;
            }

            if (errorMessage == null) errorMessage = collector.ErrorMessage;
            if (errorMessage != null || !collector.IsComplete)
            {
                _streamingMsg = null;
                Messages.Remove(placeholder);
                if (errorMessage != null) Error = errorMessage;
                return;
            }

            var content = (collector.FullText ?? "").Trim();
            if (finalize != null) content = finalize(content);
            placeholder.Content = content ?? "";
            placeholder.Timestamp = DateTimeOffset.Now;
            _streamingMsg = null;
            await AppendMessageAsync(t.ChatFile, placeholder);
        }

        private void OnStreamText(ChatMessage placeholder, string text)
        {
            if (_cleanedUp || !ReferenceEquals(_streamingMsg, placeholder)) return;
            placeholder.Content = string.IsNullOrEmpty(text) ? StreamingPlaceholderText : text;
            StreamingUpdated?.Invoke(this, EventArgs.Empty);
        }

        // ── Generation ───────────────────────────────────────────────────────

        private async Task GenerateResponsesAsync(Group group, TurnContext t)
        {
            var enabled = group.EnabledMembers;
            if (enabled.Count == 0) return;

            if (group.ActivationStrategyValue == ActivationStrategy.List)
            {
                foreach (var avatar in enabled)
                {
                    if (!IsTurnAlive(t)) return;
                    if (!_members.TryGetValue(avatar, out var character)) continue;
                    await GenerateForCharacterAsync(group, character, avatar, t);
                    if (!IsTurnAlive(t)) return;
                    _lastSpeakerAvatar = avatar;
                }
                return;
            }

            // Natural / Pooled / Manual (Android treats Manual like Natural)
            var pool = enabled.Where(a => a != _lastSpeakerAvatar).ToList();
            if (pool.Count == 0) pool = enabled;
            var lastUserText = HistorySnapshot().LastOrDefault(m => m.IsUser)?.Content ?? "";
            // Search all enabled members for a name mention (not just pool, so last speaker can be re-triggered)
            var mentioned = DetectMentionedCharacter(lastUserText, enabled);
            string first;
            if (mentioned != null && pool.Contains(mentioned))
                first = mentioned;
            else if (mentioned != null)
                first = pool[0]; // mentioned is last speaker; pick anyone else first
            else if (group.ActivationStrategyValue == ActivationStrategy.Pooled)
                first = pool[_rng.Next(pool.Count)];
            else
                first = PickByTalkativeness(pool);

            if (!_members.TryGetValue(first, out var firstChar)) return;
            await GenerateForCharacterAsync(group, firstChar, first, t);
            if (!IsTurnAlive(t)) return;
            _lastSpeakerAvatar = first;

            // If someone was explicitly mentioned but didn't speak first, guarantee them as followUp 0
            var pendingMentioned = mentioned != null && mentioned != first ? mentioned : null;

            var followUps = 0;
            while (followUps < MaxFollowUps)
            {
                if (!IsTurnAlive(t)) return;
                var others = enabled.Where(a => a != _lastSpeakerAvatar).ToList();
                if (others.Count == 0) break;
                string next;
                if (pendingMentioned != null && others.Contains(pendingMentioned) && followUps == 0)
                {
                    next = pendingMentioned;
                }
                else
                {
                    var guaranteed = followUps == 0 && pendingMentioned == null;
                    next = PickFollowUp(others, guaranteed);
                }
                followUps++;
                if (next == null) continue;
                if (!_members.TryGetValue(next, out var nextChar)) break;
                await GenerateForCharacterAsync(group, nextChar, next, t);
                if (!IsTurnAlive(t)) return;
                _lastSpeakerAvatar = next;
            }
        }

        /// <summary>
        /// Stop sequences prevent the model from writing dialogue for anyone other than the
        /// current character. Includes the user persona and every other member by name.
        /// </summary>
        private List<string> BuildStopSequences(string currentCharacterName, string personaName, Group group)
        {
            var stops = new List<string>
            {
                // Stop if model starts a new "speaker:" line for the user or another character
                "\n" + personaName + ":",
                "\n" + personaName + ": "
            };
            foreach (var avatar in group.EnabledMembers)
            {
                if (!_members.TryGetValue(avatar, out var ch) || ch.Name == null) continue;
                if (ch.Name == currentCharacterName) continue;
                stops.Add("\n" + ch.Name + ":");
                stops.Add("\n" + ch.Name + ": ");
            }
            // Stop if model starts dumping a JSON block or code fence
            stops.Add("```");
            stops.Add("\njson\n{");
            stops.Add("\n{\"");
            return stops;
        }

        /// <summary>Returns the first candidate whose name (full or first word) appears as a word in the text, or null.</summary>
        private string DetectMentionedCharacter(string text, List<string> candidates)
        {
            if (string.IsNullOrEmpty(text)) return null;
            foreach (var avatar in candidates)
            {
                if (!_members.TryGetValue(avatar, out var ch) || string.IsNullOrEmpty(ch.Name)) continue;
                var name = ch.Name;
                if (ContainsWord(text, name)) return avatar;
                // Also match by first name alone when the name is multi-word
                var space = name.IndexOf(' ');
                var firstName = space >= 0 ? name.Substring(0, space) : name;
                if (firstName.Length >= 3 && firstName != name && ContainsWord(text, firstName)) return avatar;
            }
            return null;
        }

        private static bool ContainsWord(string text, string word)
        {
            try
            {
                return Regex.IsMatch(text, "\\b" + Regex.Escape(word) + "\\b", RegexOptions.IgnoreCase, RegexTimeout);
            }
            catch (RegexMatchTimeoutException) { return false; }
            catch (ArgumentException) { return false; }
        }

        private string PickByTalkativeness(List<string> candidates)
        {
            if (candidates.Count == 1) return candidates[0];
            var weights = candidates.Select(a =>
                _members.TryGetValue(a, out var ch)
                    ? Math.Max(0.01f, Math.Min(1f, ch.Talkativeness))
                    : 0.5f).ToList();
            var total = weights.Sum();
            var r = (float)_rng.NextDouble() * total;
            for (int i = 0; i < weights.Count; i++)
            {
                r -= weights[i];
                if (r <= 0f) return candidates[i];
            }
            return candidates[candidates.Count - 1];
        }

        private string PickFollowUp(List<string> candidates, bool guaranteed)
        {
            if (candidates.Count == 0) return null;
            var picked = PickByTalkativeness(candidates);
            if (guaranteed) return picked;
            var talk = _members.TryGetValue(picked, out var ch)
                ? Math.Max(0f, Math.Min(1f, ch.Talkativeness)) : 0.5f;
            return (float)_rng.NextDouble() < 0.3f + talk * 0.6f ? picked : null;
        }

        private Task GenerateForCharacterAsync(Group group, Character character, string avatar, TurnContext t)
        {
            var personaName = PersonaName();
            return StreamMessageAsync(t, character.Name, avatar, false,
                async (config, history) =>
                {
                    var request = new GenRequest();
                    var textGenPreset = await LoadCurrentTextGenPresetAsync();
                    var oaiPreset = config.UsesChatCompletions ? await LoadCurrentOaiPresetAsync() : null;
                    var allLoreEntries = await LoadGroupLoreEntriesAsync(group);
                    var loreEntries = FilterLoreEntries(allLoreEntries, history);

                    // Context Size budget: context size minus response reserve; the builders
                    // subtract their fixed blocks and trim oldest history to fit.
                    int? contextBudget = null;
                    if (config.UsesChatCompletions)
                    {
                        if (oaiPreset != null && oaiPreset.ContextSizeEnabled)
                            contextBudget = Math.Max(256,
                                oaiPreset.ContextSize - (oaiPreset.MaxTokensEnabled ? oaiPreset.MaxTokens : 0));
                    }
                    else if (textGenPreset != null)
                    {
                        contextBudget = Math.Max(256,
                            textGenPreset.TruncationLength - (textGenPreset.MaxNewTokens ?? 0));
                    }

                    request.OaiPreset = oaiPreset;
                    request.TextGenPreset = textGenPreset;
                    request.StopSequences = BuildStopSequences(character.Name, personaName, group);
                    if (config.UsesChatCompletions)
                        request.OaiMessages = BuildGroupOaiMessages(character, avatar, personaName, group, history, loreEntries, contextBudget);
                    else
                        request.Prompt = BuildGroupPrompt(character, avatar, personaName, group, history, loreEntries, contextBudget);
                    return request;
                },
                text => CleanResponse(text, character.Name, personaName));
        }

        /// <summary>
        /// Conservative token estimate for context budgeting: ~3 chars per token
        /// (overestimates so trimming errs on the safe side). Mirrors PromptBuilder.
        /// </summary>
        private static int EstimatePromptTokens(string text) => (text ?? "").Length / 3 + 1;

        /// <summary>
        /// Keep as many of the NEWEST messages as fit in the budget; drop the oldest.
        /// Null budget = no token limit (only the fixed 24-message cap applies).
        /// </summary>
        private static List<ChatMessage> TrimGroupHistory(List<ChatMessage> msgs, int? budgetTokens)
        {
            var capped = msgs.Count > MaxHistoryMessages
                ? msgs.GetRange(msgs.Count - MaxHistoryMessages, MaxHistoryMessages)
                : msgs;
            if (budgetTokens == null) return capped;
            if (budgetTokens.Value <= 0) return new List<ChatMessage>();
            var used = 0;
            var firstKept = capped.Count;
            for (int i = capped.Count - 1; i >= 0; i--)
            {
                var tokens = EstimatePromptTokens(capped[i].Content) + 8; // +8 for "Name: " prefix/framing
                if (used + tokens > budgetTokens.Value) break;
                used += tokens;
                firstKept = i;
            }
            return firstKept == 0 ? capped : capped.GetRange(firstKept, capped.Count - firstKept);
        }

        private static string RoleName(ChatMessage msg, string personaName)
            => msg.IsUser ? personaName : (msg.SenderName ?? "Unknown");

        private static ChatMessage FindSceneNarration(List<ChatMessage> history)
            => history.FirstOrDefault(m => m.IsNarrator && m.SenderName == NarratorName);

        private List<Character> OtherEnabledCharacters(Group group, string exceptAvatar)
        {
            var list = new List<Character>();
            foreach (var a in group.EnabledMembers)
                if (a != exceptAvatar && _members.TryGetValue(a, out var ch)) list.Add(ch);
            return list;
        }

        private string OtherNames(Group group, Character character)
        {
            var names = new List<string>();
            foreach (var a in group.EnabledMembers)
                if (_members.TryGetValue(a, out var ch) && ch.Name != character.Name) names.Add(ch.Name);
            var joined = string.Join("/", names);
            return string.IsNullOrWhiteSpace(joined) ? "other characters" : joined;
        }

        private static string Snippet(Character ch, int max)
        {
            var s = Take(ch.Personality, max);
            return string.IsNullOrWhiteSpace(s) ? Take(ch.Description, max) : s;
        }

        private static void AppendCharacterFields(StringBuilder sb, Character character)
        {
            if (!IsBlank(character.Description)) sb.Append("description: ").Append(Take(character.Description, 3000)).Append('\n');
            if (!IsBlank(character.Personality)) sb.Append("personality: ").Append(Take(character.Personality, 1200)).Append('\n');
            if (!IsBlank(character.Scenario)) sb.Append("scenario: ").Append(Take(character.Scenario, 800)).Append('\n');
        }

        private string BuildGroupPrompt(
            Character character, string avatar, string personaName, Group group,
            List<ChatMessage> history, List<WorldInfoEntry> loreEntries, int? contextBudget)
        {
            var name = character.Name;
            var sb = new StringBuilder();
            sb.Append("### RULE: You are ").Append(name).Append(". You ONLY write ").Append(name).Append("'s words and actions. ");
            sb.Append(personaName).Append(" is the human user — NEVER write their dialogue, thoughts, feelings, or reactions. ");
            sb.Append("Stop writing the moment ").Append(name).Append("'s turn ends. ###\n\n");
            var langDirective = ResponseLanguageHelper.GetDirective();
            if (langDirective != null) sb.Append(langDirective).Append("\n\n");
            sb.Append("[character(\"").Append(name).Append("\")\n");
            AppendCharacterFields(sb, character);
            sb.Append("]\n\n");

            if (!IsBlank(group.SystemPrompt))
                sb.Append("[scenario]\n").Append(group.SystemPrompt).Append("\n\n");
            if (!IsBlank(group.WorldBook))
                sb.Append("[Shared World Book]\n").Append(group.WorldBook).Append("\n\n");
            var beforeCharEntries = loreEntries.Where(e => e.Position == 0).ToList();
            if (beforeCharEntries.Count > 0)
            {
                sb.Append("[World Info]\n");
                foreach (var e in beforeCharEntries) sb.Append(e.Content).Append("\n\n");
            }

            var others = OtherEnabledCharacters(group, avatar);
            if (others.Count > 0)
            {
                sb.Append("[other characters in this conversation]\n");
                foreach (var other in others)
                {
                    sb.Append(other.Name);
                    var snippet = Snippet(other, 120);
                    if (!IsBlank(snippet)) sb.Append(": ").Append(snippet);
                    sb.Append('\n');
                }
                sb.Append('\n');
            }

            var otherNames = OtherNames(group, character);
            if (group.ChatStyleValue == ChatStyle.RP)
            {
                sb.Append("You are ").Append(name).Append(". The scene is \"").Append(group.Name).Append("\".\n");
                sb.Append(personaName).Append(" is who you are talking to. Always acknowledge or respond to them.\n");
                sb.Append("Write in FIRST PERSON using proper Markdown: *asterisks* for actions, \"double quotes\" for all spoken words.\n");
                sb.Append("Do NOT refer to yourself in third person. Do NOT describe or control what ").Append(otherNames).Append(" does. Keep it to 1-3 short paragraphs.\n");
            }
            else
            {
                sb.Append("You are ").Append(name).Append(". The setting is \"").Append(group.Name).Append("\".\n");
                sb.Append(personaName).Append(" is who you are talking to. Always acknowledge or respond to them.\n");
                sb.Append("Write spoken dialogue in \"double quotes\". No action descriptions. Keep it concise.\n");
            }
            sb.Append("Be responsive to what ").Append(personaName).Append(" wants — engage with their direction rather than repeatedly pushing your own agenda. Stay in character, but follow their lead.\n");
            sb.Append("IMPORTANT: Write ONLY ").Append(name).Append("'s response. Do NOT prefix lines with your name. Do NOT write for ").Append(personaName).Append(" or any other character.\n\n");

            // Show narrator scene context once at the top if present
            var narratorMsg = FindSceneNarration(history);
            if (narratorMsg != null)
                sb.Append("[Scene: ").Append(narratorMsg.Content).Append("]\n\n");

            // sb.Length here = everything already appended (fixed blocks); trim history to what's left
            int? historyBudget = contextBudget == null
                ? (int?)null
                : Math.Max(0, contextBudget.Value - sb.Length / 3);
            var recent = TrimGroupHistory(history.Where(m => !m.IsNarrator).ToList(), historyBudget);
            foreach (var msg in recent)
                sb.Append(RoleName(msg, personaName)).Append(": ").Append(msg.Content).Append('\n');
            sb.Append(name).Append(':');
            return sb.ToString();
        }

        // ── First message ────────────────────────────────────────────────────

        public async Task GenerateFirstMessageAsync()
        {
            var group = _group;
            if (group == null || IsGenerating) return;
            await RunTurnAsync(async t =>
            {
                var enabled = group.EnabledMembers;
                if (enabled.Count == 0) return;

                // Narrator sets the scene first
                await GenerateNarratorMessageAsync(group, null, t);
                if (!IsTurnAlive(t)) return;

                var openers = group.ActivationStrategyValue == ActivationStrategy.List
                    ? enabled
                    : new List<string> { PickByTalkativeness(enabled) };
                foreach (var avatar in openers)
                {
                    if (!IsTurnAlive(t)) return;
                    if (!_members.TryGetValue(avatar, out var character)) continue;
                    await GenerateFirstMessageForAsync(group, character, avatar, t);
                    if (!IsTurnAlive(t)) return;
                    _lastSpeakerAvatar = avatar;
                }
            });
        }

        private Task GenerateNarratorMessageAsync(Group group, string hint, TurnContext t)
        {
            var personaName = PersonaName();
            var chars = new List<Character>();
            foreach (var a in group.EnabledMembers)
                if (_members.TryGetValue(a, out var ch)) chars.Add(ch);

            return StreamMessageAsync(t, NarratorName, null, true,
                async (config, history) =>
                {
                    var request = new GenRequest
                    {
                        TextGenPreset = await LoadCurrentTextGenPresetAsync(),
                        OaiPreset = config.UsesChatCompletions ? await LoadCurrentOaiPresetAsync() : null,
                        StopSequences = new List<string>()
                    };
                    if (config.UsesChatCompletions)
                        request.OaiMessages = BuildNarratorOaiMessages(personaName, chars, hint);
                    else
                        request.Prompt = BuildNarratorPrompt(personaName, chars, hint);
                    return request;
                },
                null);
        }

        private static string BuildNarratorPrompt(string personaName, List<Character> characters, string hint)
        {
            var sb = new StringBuilder();
            sb.Append("You are a neutral narrator describing a scene.\n\n");
            var langDirective = ResponseLanguageHelper.GetDirective();
            if (langDirective != null) sb.Append(langDirective).Append("\n\n");
            sb.Append("Characters present:\n");
            foreach (var ch in characters)
            {
                sb.Append("- ").Append(ch.Name);
                var snippet = Snippet(ch, 200);
                if (!IsBlank(snippet)) sb.Append(": ").Append(snippet);
                sb.Append('\n');
            }
            sb.Append('\n');
            if (hint != null)
            {
                sb.Append("Scene direction from the writer: ").Append(hint).Append("\n\n");
                sb.Append("Write a vivid narration (3-5 sentences) based on the above direction. ");
            }
            else
            {
                sb.Append("Write a vivid scene-setting narration (3-5 sentences) that:\n");
                sb.Append("- Describes a specific, random location\n");
                sb.Append("- Describes each character's demeanor and what they are doing\n");
                sb.Append("- Naturally establishes ").Append(personaName).Append("'s presence in the scene\n");
            }
            sb.Append("Do NOT describe ").Append(personaName).Append("'s appearance or personality. Write in third person. Be immersive and creative.\n\n");
            sb.Append("Narration:");
            return sb.ToString();
        }

        private Task GenerateFirstMessageForAsync(Group group, Character character, string avatar, TurnContext t)
        {
            var personaName = PersonaName();
            var others = new List<Character>();
            foreach (var a in group.EnabledMembers)
                if (_members.TryGetValue(a, out var ch) && ch.Name != character.Name) others.Add(ch);

            return StreamMessageAsync(t, character.Name, avatar, false,
                async (config, history) =>
                {
                    var request = new GenRequest
                    {
                        TextGenPreset = await LoadCurrentTextGenPresetAsync(),
                        OaiPreset = config.UsesChatCompletions ? await LoadCurrentOaiPresetAsync() : null,
                        StopSequences = BuildStopSequences(character.Name, personaName, group)
                    };
                    if (config.UsesChatCompletions)
                        request.OaiMessages = BuildFirstMessageOaiMessages(character, group, personaName, others, history);
                    else
                        request.Prompt = BuildFirstMessagePrompt(character, group, personaName, others, history);
                    return request;
                },
                text => CleanResponse(text, character.Name, personaName));
        }

        private static string BuildFirstMessagePrompt(
            Character character, Group group, string personaName,
            List<Character> others, List<ChatMessage> priorMessages)
        {
            var name = character.Name;
            var sb = new StringBuilder();
            var langDirective = ResponseLanguageHelper.GetDirective();
            if (langDirective != null) sb.Append(langDirective).Append("\n\n");
            sb.Append("[character(\"").Append(name).Append("\")\n");
            AppendCharacterFields(sb, character);
            sb.Append("]\n\n");

            if (!IsBlank(group.SystemPrompt))
                sb.Append("[scenario]\n").Append(group.SystemPrompt).Append("\n\n");

            if (others.Count > 0)
            {
                sb.Append("[other characters present]\n");
                foreach (var other in others)
                {
                    sb.Append(other.Name);
                    var snippet = Snippet(other, 100);
                    if (!IsBlank(snippet)) sb.Append(": ").Append(snippet);
                    sb.Append('\n');
                }
                sb.Append('\n');
            }

            if (group.ChatStyleValue == ChatStyle.RP)
            {
                sb.Append("You are ").Append(name).Append(". The scene is \"").Append(group.Name).Append("\".\n");
                sb.Append("Write in FIRST PERSON using proper Markdown: *asterisks* for actions, \"double quotes\" for all spoken words. Do NOT refer to yourself in third person. Do NOT control other characters' actions. Keep it to 1-3 short paragraphs.\n");
            }
            else
            {
                sb.Append("You are ").Append(name).Append(". The setting is \"").Append(group.Name).Append("\".\n");
                sb.Append("Write spoken dialogue in \"double quotes\". No action descriptions. Keep it concise.\n");
            }
            // Include the narrator message as scene context if present
            var narratorMsg = FindSceneNarration(priorMessages);
            if (narratorMsg != null)
                sb.Append("\n[Scene: ").Append(narratorMsg.Content).Append("]\n\n");

            var nonNarratorMessages = priorMessages.Where(m => !m.IsNarrator).ToList();
            if (nonNarratorMessages.Count == 0)
            {
                sb.Append("You MUST speak directly to ").Append(personaName).Append(" in your response — address them, react to their presence, or engage with them in whatever way fits the scene. Stay in character. Be creative and concise.\n");
            }
            else
            {
                sb.Append("The scene is underway. Speak directly to ").Append(personaName).Append(" or react to what they said. Join naturally, in character.\n\n");
                var recent = nonNarratorMessages.Count > 10
                    ? nonNarratorMessages.GetRange(nonNarratorMessages.Count - 10, 10)
                    : nonNarratorMessages;
                foreach (var msg in recent)
                    sb.Append(RoleName(msg, personaName)).Append(": ").Append(msg.Content).Append('\n');
            }
            sb.Append("IMPORTANT: Write ONLY ").Append(name).Append("'s response. Do NOT prefix lines with your name. Do NOT write for anyone else.\n");
            sb.Append(name).Append(':');
            return sb.ToString();
        }

        // ── Group settings ───────────────────────────────────────────────────

        /// <summary>Writes the group, keeping whatever world book is on disk (other screens append to it).</summary>
        private async Task SaveGroupAsync(Group group)
        {
            try
            {
                var onDisk = App.Groups.GetGroup(group.Id);
                if (onDisk != null) group.WorldBook = onDisk.WorldBook ?? "";
            }
            catch (Exception) { }
            await App.Groups.SaveGroupAsync(group);
        }

        public async Task SetActivationStrategyAsync(int strategy)
        {
            var group = _group;
            if (group == null) return;
            group.ActivationStrategyValue = strategy;
            OnPropertyChanged(nameof(Group));
            try { await SaveGroupAsync(group); }
            catch (Exception ex) { Error = "Could not save the group: " + ex.Message; }
        }

        public async Task SetChatStyleAsync(int style)
        {
            var group = _group;
            if (group == null) return;
            group.ChatStyleValue = style;
            OnPropertyChanged(nameof(Group));
            try { await SaveGroupAsync(group); }
            catch (Exception ex) { Error = "Could not save the group: " + ex.Message; }
        }

        public async Task SaveGroupPromptAsync(string prompt)
        {
            var group = _group;
            if (group == null) return;
            group.SystemPrompt = (prompt ?? "").Trim();
            OnPropertyChanged(nameof(Group));
            try { await SaveGroupAsync(group); }
            catch (Exception ex) { Error = "Could not save the group: " + ex.Message; }
        }

        public async Task SaveWorldBookAsync(string content)
        {
            var group = _group;
            if (group == null) return;
            var text = (content ?? "").Trim();
            try
            {
                await GroupWorldBookService.SaveAsync(group.Id, text);
                SetWorldBookText(group, text);
            }
            catch (Exception ex)
            {
                Error = "Could not save the world book: " + ex.Message;
            }
        }

        public async Task SaveGroupSettingsAsync(
            string systemPrompt, int chatStyle,
            int activationStrategy, int generationMode,
            bool allowSelfResponses, List<string> disabledMembers)
        {
            var group = _group;
            if (group == null) return;
            group.SystemPrompt            = systemPrompt ?? "";
            group.ChatStyleValue          = chatStyle;
            group.ActivationStrategyValue = activationStrategy;
            group.GenerationModeValue     = generationMode;
            group.AllowSelfResponses      = allowSelfResponses;
            group.DisabledMembers         = disabledMembers ?? new List<string>();
            OnPropertyChanged(nameof(Group));
            try { await SaveGroupAsync(group); }
            catch (Exception ex) { Error = "Could not save the group: " + ex.Message; }
        }

        // ── Edit group ───────────────────────────────────────────────────────

        public Task<List<Character>> GetAllCharactersAsync() => App.Characters.GetAllCharactersAsync();

        /// <summary>Rename the group and replace its member list. Needs a name and at least two members.</summary>
        public async Task<bool> SaveEditGroupAsync(string name, IEnumerable<string> members)
        {
            var group = _group;
            if (group == null) return false;
            var trimmed = (name ?? "").Trim();
            var selected = new List<string>();
            if (members != null)
                foreach (var m in members)
                    if (!string.IsNullOrEmpty(m) && !selected.Contains(m)) selected.Add(m);
            if (trimmed.Length == 0 || selected.Count < 2) return false;

            // Keep the existing order for members that stay; new members go to the end
            var ordered = group.Members.Where(m => selected.Contains(m)).Distinct().ToList();
            foreach (var m in selected)
                if (!ordered.Contains(m)) ordered.Add(m);

            try
            {
                var loaded = await LoadMemberCharactersAsync(ordered);
                group.Name = trimmed;
                group.Members = ordered;
                await SaveGroupAsync(group);
                _members = loaded;
                OnPropertyChanged(nameof(Group));
                OnPropertyChanged(nameof(Members));
                return true;
            }
            catch (Exception ex)
            {
                Error = "Could not save the group: " + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Strips leading "CharacterName:" prefixes and truncates any content where
        /// the model starts narrating or speaking for the user persona.
        /// </summary>
        private static string CleanResponse(string text, string characterName, string personaName)
        {
            var p1 = characterName + ": ";
            var p2 = characterName + ":";
            var lines = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (line.StartsWith(p1, StringComparison.Ordinal)) lines[i] = line.Substring(p1.Length);
                else if (line.StartsWith(p2, StringComparison.Ordinal)) lines[i] = line.Substring(p2.Length).TrimStart();
            }
            var stripped = string.Join("\n", lines).Trim();

            // Discard JSON/code dumps (model echoing character card data)
            var t = stripped.TrimStart();
            if (t.StartsWith("json\n{", StringComparison.Ordinal) || t.StartsWith("```", StringComparison.Ordinal) ||
                (t.StartsWith("{", StringComparison.Ordinal) && t.Contains("\"name\"") && t.TrimEnd().EndsWith("}", StringComparison.Ordinal)))
            {
                // Try to salvage any text after the closing brace
                var brace = stripped.LastIndexOf('}');
                var afterBlock = (brace < 0 ? stripped : stripped.Substring(brace + 1)).Trim();
                return afterBlock.Length > 0 ? afterBlock : "";
            }

            if (string.IsNullOrWhiteSpace(personaName)) return stripped;

            // Truncate at any paragraph where the model narrates for or speaks as the user.
            // With quotes enforced, anything starting with personaName outside "quotes"/*actions* is wrong.
            var paragraphs = stripped.Split(new[] { "\n\n" }, StringSplitOptions.None);
            var result = new List<string>();
            foreach (var para in paragraphs)
            {
                var pt = para.TrimStart();
                var isUserNarration = pt.StartsWith(personaName, StringComparison.OrdinalIgnoreCase)
                    && !pt.StartsWith("\"", StringComparison.Ordinal) && !pt.StartsWith("'", StringComparison.Ordinal)
                    && !pt.StartsWith("*", StringComparison.Ordinal) && !pt.StartsWith("(", StringComparison.Ordinal);
                var isUserSpeaker =
                    pt.StartsWith(personaName + ":", StringComparison.OrdinalIgnoreCase) ||
                    pt.StartsWith(personaName + ": ", StringComparison.OrdinalIgnoreCase);
                if (isUserNarration || isUserSpeaker) break;
                result.Add(para);
            }
            return string.Join("\n\n", result).Trim();
        }

        // ── Scanlore ─────────────────────────────────────────────────────────

        /// <summary>
        /// /scanlore: asks the model to extract lore entries from the last
        /// <paramref name="messageCount"/> messages, guided by the members' Lore Tracking hints.
        /// </summary>
        public async Task<GroupScanloreResult> RunScanloreAsync(int messageCount, CancellationToken ct)
        {
            var result = new GroupScanloreResult();
            var group = _group;
            if (group == null)
            {
                result.Error = "Group not found";
                return result;
            }

            var hintBlocks = new List<string>();
            foreach (var a in group.EnabledMembers)
                if (_members.TryGetValue(a, out var ch) && !IsBlank(ch.LoreHints))
                    hintBlocks.Add(ch.Name + ":\n" + ch.LoreHints);
            var loreHints = string.Join("\n\n", hintBlocks);

            if (IsBlank(loreHints))
            {
                result.Error = "No lore tracking hints set on any character in this group. Edit a character and fill in the Lore Tracking field.";
                return result;
            }

            var all = HistorySnapshot();
            var count = Math.Max(0, messageCount);
            var messages = all.Count > count ? all.GetRange(all.Count - count, count) : all;
            var personaName = PersonaName();
            var transcript = string.Join("\n", messages.Select(msg =>
            {
                var role = msg.IsUser ? personaName : (msg.SenderName ?? "Character");
                return role + ": " + Take(msg.Content, 500);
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
                var collector = new GroupStreamCollector(_dispatcher, null);
                try
                {
                    if (config.UsesChatCompletions)
                    {
                        var oaiMessages = new List<JObject>
                        {
                            new JObject { ["role"] = "user", ["content"] = extractionPrompt }
                        };
                        await _llm.GenerateChatCompletionAsync(config, new OaiPreset(), oaiMessages, collector, ct);
                    }
                    else
                    {
                        await _llm.GenerateTextGenAsync(config, new TextGenPreset(), extractionPrompt, collector, ct, new List<string>());
                    }
                }
                finally
                {
                    collector.Close();
                }

                if (ct.IsCancellationRequested)
                {
                    result.Error = "Scan canceled.";
                    return result;
                }
                if (collector.ErrorMessage != null)
                {
                    result.Error = "Scan failed: " + collector.ErrorMessage;
                    return result;
                }

                var entries = ParseScanloreResponse(collector.FullText);
                if (entries.Count == 0)
                    result.Error = "Nothing notable found in the last " + messageCount + " messages.";
                else
                    result.Entries = entries;
            }
            catch (OperationCanceledException)
            {
                result.Error = "Scan canceled.";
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
            if (string.IsNullOrEmpty(raw)) return entries;
            if (raw.IndexOf("nothing notable", StringComparison.OrdinalIgnoreCase) >= 0) return entries;
            var lines = raw.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            foreach (var rawLine in lines)
            {
                var line = rawLine.Trim();
                if (line.Length == 0) continue;
                line = SafeRegexReplace(line, "^[\\d]+\\.\\s*", "");
                line = SafeRegexReplace(line, "^[-*\u2022]\\s*", "");
                line = line.Trim();
                if (line.Length > 0) entries.Add(line);
            }
            return entries;
        }

        private static string SafeRegexReplace(string input, string pattern, string replacement)
        {
            try { return Regex.Replace(input, pattern, replacement, RegexOptions.None, RegexTimeout); }
            catch (RegexMatchTimeoutException) { return input; }
            catch (ArgumentException) { return input; }
        }

        /// <summary>Adds the confirmed /scanlore entries to the group's world book.</summary>
        public async Task ConfirmScanloreAsync(List<string> entries)
        {
            var group = _group;
            var chatFile = _chatFileName;
            if (group == null || chatFile == null || entries == null || entries.Count == 0) return;
            try
            {
                string updated = null;
                foreach (var entry in entries)
                {
                    var text = await GroupWorldBookService.AppendEntryAsync(group.Id, entry);
                    if (text != null) updated = text;
                }
                if (updated != null) SetWorldBookText(group, updated);
                var summary = entries.Count == 1 ? entries[0] : entries.Count + " entries";
                await AddWorldBookNoticeAsync("* [World Book] Added: " + summary + " *", chatFile);
            }
            catch (Exception ex)
            {
                Error = "Could not add the lore entries: " + ex.Message;
            }
        }

        // ── OAI message builders (chat completions mode) ─────────────────────

        private static JObject OaiMessage(string role, string content)
            => new JObject { ["role"] = role, ["content"] = content };

        private List<JObject> BuildGroupOaiMessages(
            Character character, string avatar, string personaName, Group group,
            List<ChatMessage> history, List<WorldInfoEntry> loreEntries, int? contextBudget)
        {
            var name = character.Name;
            var otherNames = OtherNames(group, character);

            var sys = new StringBuilder();
            sys.Append("You are ").Append(name).Append(". You ONLY write ").Append(name).Append("'s words and actions. ");
            sys.Append(personaName).Append(" is the human user — NEVER write their dialogue, thoughts, feelings, or reactions. ");
            sys.Append("Stop writing the moment ").Append(name).Append("'s turn ends.\n\n");
            var langDirective = ResponseLanguageHelper.GetDirective();
            if (langDirective != null) sys.Append(langDirective).Append("\n\n");

            sys.Append("[Character: ").Append(name).Append("]\n");
            AppendCharacterFields(sys, character);
            sys.Append('\n');

            if (!IsBlank(group.SystemPrompt)) sys.Append("[Group Scenario]\n").Append(group.SystemPrompt).Append("\n\n");
            if (!IsBlank(group.WorldBook)) sys.Append("[Shared World Book]\n").Append(group.WorldBook).Append("\n\n");
            if (loreEntries.Count > 0)
            {
                sys.Append("[World Info]\n");
                foreach (var e in loreEntries) sys.Append(e.Content).Append("\n\n");
            }

            var others = OtherEnabledCharacters(group, avatar);
            if (others.Count > 0)
            {
                sys.Append("[Other characters present]\n");
                foreach (var other in others)
                {
                    var snippet = Snippet(other, 120);
                    sys.Append(other.Name);
                    if (!IsBlank(snippet)) sys.Append(": ").Append(snippet);
                    sys.Append('\n');
                }
                sys.Append('\n');
            }

            if (group.ChatStyleValue == ChatStyle.RP)
            {
                sys.Append("Write in FIRST PERSON using *asterisks* for actions and \"double quotes\" for spoken words. ");
                sys.Append("Do NOT refer to yourself in third person. Do NOT control what ").Append(otherNames).Append(" does. Keep it to 1-3 short paragraphs.\n");
            }
            else
            {
                sys.Append("Write spoken dialogue in \"double quotes\". No action descriptions. Keep it concise.\n");
            }
            sys.Append("Be responsive to ").Append(personaName).Append(" — follow their lead. ");
            sys.Append("Write ONLY ").Append(name).Append("'s response. Do NOT prefix with your name. Do NOT write for ").Append(personaName).Append(" or any other character.");
            var systemContent = sys.ToString();

            var user = new StringBuilder();
            var narratorMsg = FindSceneNarration(history);
            if (narratorMsg != null) user.Append("[Scene: ").Append(narratorMsg.Content).Append("]\n\n");

            int? historyBudget = contextBudget == null
                ? (int?)null
                : Math.Max(0, contextBudget.Value - (EstimatePromptTokens(systemContent) + user.Length / 3));
            var recent = TrimGroupHistory(history.Where(m => !m.IsNarrator).ToList(), historyBudget);
            foreach (var msg in recent)
                user.Append(RoleName(msg, personaName)).Append(": ").Append(msg.Content).Append('\n');
            user.Append("\nRespond now as ").Append(name).Append('.');

            return new List<JObject>
            {
                OaiMessage("system", systemContent),
                OaiMessage("user", user.ToString())
            };
        }

        private static List<JObject> BuildNarratorOaiMessages(string personaName, List<Character> characters, string hint)
        {
            var sb = new StringBuilder();
            sb.Append("You are a neutral narrator describing a scene.\n\nCharacters present:\n");
            foreach (var ch in characters)
            {
                var snippet = Snippet(ch, 200);
                sb.Append("- ").Append(ch.Name);
                if (!IsBlank(snippet)) sb.Append(": ").Append(snippet);
                sb.Append('\n');
            }
            if (hint != null)
            {
                sb.Append("\nScene direction from the writer: ").Append(hint)
                  .Append("\n\nWrite a vivid narration (3-5 sentences) based on the above direction. ");
            }
            else
            {
                sb.Append("\nWrite a vivid scene-setting narration (3-5 sentences) that:\n");
                sb.Append("- Describes a specific, random location\n");
                sb.Append("- Describes each character's demeanor and what they are doing\n");
                sb.Append("- Naturally establishes ").Append(personaName).Append("'s presence in the scene\n");
            }
            sb.Append("Do NOT describe ").Append(personaName).Append("'s appearance or personality. Write in third person. Be immersive and creative.");
            return new List<JObject> { OaiMessage("user", sb.ToString()) };
        }

        private static List<JObject> BuildFirstMessageOaiMessages(
            Character character, Group group, string personaName,
            List<Character> others, List<ChatMessage> priorMessages)
        {
            var name = character.Name;
            var sys = new StringBuilder();
            sys.Append("You are ").Append(name).Append(". Write ONLY ").Append(name).Append("'s opening response. Do NOT prefix with your name. Do NOT write for anyone else.\n\n");
            sys.Append("[Character: ").Append(name).Append("]\n");
            AppendCharacterFields(sys, character);
            sys.Append('\n');
            if (!IsBlank(group.SystemPrompt)) sys.Append("[Group Scenario]\n").Append(group.SystemPrompt).Append("\n\n");
            if (others.Count > 0)
            {
                sys.Append("[Other characters present]\n");
                foreach (var other in others)
                {
                    var snippet = Snippet(other, 100);
                    sys.Append(other.Name);
                    if (!IsBlank(snippet)) sys.Append(": ").Append(snippet);
                    sys.Append('\n');
                }
                sys.Append('\n');
            }
            if (group.ChatStyleValue == ChatStyle.RP)
                sys.Append("Write in FIRST PERSON using *asterisks* for actions and \"double quotes\" for spoken words. Keep it to 1-3 short paragraphs.");
            else
                sys.Append("Write spoken dialogue in \"double quotes\". Keep it concise.");

            var user = new StringBuilder();
            var narratorMsg = FindSceneNarration(priorMessages);
            if (narratorMsg != null) user.Append("[Scene: ").Append(narratorMsg.Content).Append("]\n\n");

            var nonNarrator = priorMessages.Where(m => !m.IsNarrator).ToList();
            if (nonNarrator.Count == 0)
            {
                user.Append("You MUST speak directly to ").Append(personaName).Append(" — address them, react to their presence. Be creative and concise.\n");
            }
            else
            {
                user.Append("The scene is underway. Join naturally, in character.\n\n");
                var recent = nonNarrator.Count > 10 ? nonNarrator.GetRange(nonNarrator.Count - 10, 10) : nonNarrator;
                foreach (var msg in recent)
                    user.Append(RoleName(msg, personaName)).Append(": ").Append(msg.Content).Append('\n');
            }
            user.Append("\nRespond now as ").Append(name).Append(". Speak directly to ").Append(personaName).Append('.');

            return new List<JObject>
            {
                OaiMessage("system", sys.ToString()),
                OaiMessage("user", user.ToString())
            };
        }

        // ── Lorebook support ─────────────────────────────────────────────────

        /// <summary>Load and deduplicate all lore entries across every enabled group member.</summary>
        private async Task<List<WorldInfoEntry>> LoadGroupLoreEntriesAsync(Group group)
        {
            var seen = new HashSet<string>();
            var result = new List<WorldInfoEntry>();
            LoreBookStorage loreBooks = null;

            foreach (var avatar in group.EnabledMembers)
            {
                if (!_members.TryGetValue(avatar, out var character)) continue;

                // 1. Attached external lorebook
                if (!string.IsNullOrWhiteSpace(character.AttachedWorldInfo))
                {
                    try
                    {
                        if (loreBooks == null) loreBooks = new LoreBookStorage();
                        var entries = await loreBooks.LoadLorebookAsync(character.AttachedWorldInfo);
                        foreach (var entry in entries)
                        {
                            if (entry == null) continue;
                            // Keyed per lorebook: the same book attached to several members is
                            // loaded once, while different books that reuse uids all stay.
                            var id = IsBlank(entry.Uid) ? Take(entry.Content, 80) : entry.Uid;
                            if (seen.Add("book:" + character.AttachedWorldInfo + "\n" + id)) result.Add(entry);
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine("GroupChat: lorebook load failed: " + ex.Message);
                    }
                }

                // 2. Embedded character book
                if (!string.IsNullOrWhiteSpace(character.CharacterBookJson))
                {
                    CharacterBook book = null;
                    try { book = JsonConvert.DeserializeObject<CharacterBook>(character.CharacterBookJson); }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine("GroupChat: character book parse failed: " + ex.Message);
                    }
                    if (book?.Entries == null) continue;
                    foreach (var entry in book.Entries)
                    {
                        if (entry == null) continue;
                        var id = entry.Id != null ? entry.Id.Value.ToString() : Take(entry.Content, 80);
                        if (!seen.Add("char:" + avatar + "\n" + id)) continue;
                        result.Add(new WorldInfoEntry
                        {
                            Uid = entry.Id != null ? entry.Id.Value.ToString() : "",
                            Keys = entry.Keys ?? new List<string>(),
                            SecondaryKeys = entry.SecondaryKeys ?? new List<string>(),
                            Content = entry.Content ?? "",
                            Comment = IsBlank(entry.Comment) ? (entry.Name ?? "") : entry.Comment,
                            Constant = entry.Constant,
                            Selective = entry.Selective,
                            Order = entry.InsertionOrder,
                            Position = entry.Position == "after_char" ? 1 : 0,
                            Depth = 4,
                            Probability = 100,
                            Enabled = entry.Enabled
                        });
                    }
                }
            }

            // 3. Lorebook attached to the active persona (scanned with the members' entries)
            try
            {
                var personaBook = App.Settings.GetUserPersonaLorebook();
                if (!string.IsNullOrWhiteSpace(personaBook))
                {
                    if (loreBooks == null) loreBooks = new LoreBookStorage();
                    var entries = await loreBooks.LoadLorebookAsync(personaBook);
                    foreach (var entry in entries)
                    {
                        if (entry == null) continue;
                        var id = IsBlank(entry.Uid) ? Take(entry.Content, 80) : entry.Uid;
                        if (seen.Add("book:" + personaBook + "\n" + id)) result.Add(entry);
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("GroupChat: persona lorebook load failed: " + ex.Message);
            }
            return result;
        }

        /// <summary>Filter lore entries by keyword match against recent messages + character descriptions.</summary>
        private List<WorldInfoEntry> FilterLoreEntries(List<WorldInfoEntry> entries, List<ChatMessage> history, int scanDepth = 50)
        {
            var scan = new StringBuilder();
            var start = Math.Max(0, history.Count - scanDepth);
            for (int i = start; i < history.Count; i++) scan.Append(history[i].Content).Append(' ');
            foreach (var ch in _members.Values)
                scan.Append(ch.Description).Append(' ').Append(ch.Scenario).Append(' ');
            var scanLower = scan.ToString().ToLowerInvariant();

            var kept = new List<WorldInfoEntry>();
            foreach (var entry in entries)
            {
                if (!entry.Enabled) continue;
                if (entry.Constant) { kept.Add(entry); continue; }
                if (entry.Keys == null || entry.Keys.Count == 0) continue;

                if (!AnyKeyFound(entry.Keys, scanLower)) continue;

                if (entry.Selective && entry.SecondaryKeys != null && entry.SecondaryKeys.Count > 0)
                {
                    if (AnyKeyFound(entry.SecondaryKeys, scanLower)) kept.Add(entry);
                }
                else
                {
                    kept.Add(entry);
                }
            }
            // OrderBy is a stable sort, like Kotlin's sortedBy
            return kept.OrderBy(e => e.Order).ToList();
        }

        private static bool AnyKeyFound(List<string> keys, string scanLower)
        {
            foreach (var k in keys)
            {
                var kl = (k ?? "").ToLowerInvariant().Trim();
                if (kl.Length > 0 && scanLower.Contains(kl)) return true;
            }
            return false;
        }

        // ── Message actions ──────────────────────────────────────────────────

        private int LastAiIndex()
        {
            for (int i = Messages.Count - 1; i >= 0; i--)
            {
                var m = Messages[i];
                if (ReferenceEquals(m, _streamingMsg)) continue;
                if (!m.IsUser && !m.IsNarrator) return i;
            }
            return -1;
        }

        public async Task DeleteMessageAsync(ChatMessage msg)
        {
            var chatFile = _chatFileName;
            if (_group == null || chatFile == null || msg == null || IsStreamingMessage(msg)) return;
            if (!Messages.Remove(msg)) return;
            await SaveMessagesAsync(chatFile);
        }

        public async Task DeleteMessagesFromAsync(ChatMessage msg)
        {
            var chatFile = _chatFileName;
            if (_group == null || chatFile == null || msg == null || IsStreamingMessage(msg)) return;
            var index = Messages.IndexOf(msg);
            if (index < 0) return;
            // Everything from here on goes, so a turn still writing to this chat has to stop too
            if (IsGenerating) StopGeneration();
            while (Messages.Count > index) Messages.RemoveAt(Messages.Count - 1);
            await SaveMessagesAsync(chatFile);
        }

        public async Task SaveEditedMessageAsync(ChatMessage msg, string text)
        {
            var chatFile = _chatFileName;
            if (_group == null || chatFile == null || msg == null || IsStreamingMessage(msg)) return;
            if (Messages.IndexOf(msg) < 0) return;
            msg.Content = text ?? "";
            await SaveMessagesAsync(chatFile);
        }

        public async Task RegenerateLastResponseAsync()
        {
            var group = _group;
            if (group == null || _chatFileName == null || IsGenerating) return;
            var lastAiIndex = LastAiIndex();
            if (lastAiIndex < 0) return;
            var lastAiMsg = Messages[lastAiIndex];
            var avatarKey = !string.IsNullOrEmpty(lastAiMsg.SenderAvatar)
                ? lastAiMsg.SenderAvatar
                : FindAvatarByName(lastAiMsg.SenderName);
            if (avatarKey == null || !_members.TryGetValue(avatarKey, out var character)) return;

            while (Messages.Count > lastAiIndex) Messages.RemoveAt(Messages.Count - 1);
            await RunTurnAsync(async t =>
            {
                await SaveMessagesAsync(t.ChatFile);
                await GenerateForCharacterAsync(group, character, avatarKey, t);
            });
        }

        // ── Group scene image ────────────────────────────────────────────────

        public async Task GenerateGroupSceneImageAsync()
        {
            var group = _group;
            var chatFile = _chatFileName;
            if (group == null || chatFile == null) return;
            if (IsGeneratingImage || IsGenerating) return;

            IsGeneratingImage = true;
            var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            _imageCts = cts;
            try
            {
                var imageGenConfig = App.Settings.GetImageGenConfig();
                var characters = new List<Character>();
                foreach (var a in group.EnabledMembers)
                    if (_members.TryGetValue(a, out var ch)) characters.Add(ch);

                // Build SD prompt from character descriptions
                var charParts = string.Join(", ", characters.Select(ch =>
                {
                    var desc = Take((ch.Description ?? "").Replace("\n", " ").Trim(), 200);
                    return IsBlank(desc) ? ch.Name : desc;
                }));
                var sdPrompt = characters.Count + " people, " + charParts + ", detailed, high quality";

                var parameters = new ForgeGenerationParams
                {
                    Prompt = sdPrompt,
                    NegativePrompt = imageGenConfig.NegativePrompt ?? "",
                    Width = imageGenConfig.Width,
                    Height = imageGenConfig.Height,
                    Steps = imageGenConfig.Steps,
                    CfgScale = imageGenConfig.CfgScale,
                    Sampler = imageGenConfig.Sampler,
                    Seed = imageGenConfig.Seed
                };

                var gate = new object();
                var resultBase64 = "";
                string backendError = null;
                var progress = new GroupSyncProgress<GenerationState>(state =>
                {
                    lock (gate)
                    {
                        if (state is GenerationState.Complete done) resultBase64 = done.ImageBase64 ?? "";
                        else if (state is GenerationState.Error failed) backendError = failed.Message;
                    }
                });

                var imageGen = new ImageGenService(App.Settings);
                await imageGen.GenerateAsync(parameters, progress, cts.Token);

                string base64;
                string error;
                lock (gate)
                {
                    base64 = resultBase64;
                    error = backendError;
                }

                if (_cleanedUp) return;
                if (!IsBlank(base64))
                {
                    var imagePath = await SaveGroupImageAsync(group.Id, base64);
                    if (imagePath != null)
                    {
                        var imageMsg = new ChatMessage
                        {
                            Content = "",
                            IsUser = false,
                            IsNarrator = true,
                            SenderName = "Scene",
                            ImagePath = imagePath
                        };
                        if (_chatFileName == chatFile && !_cleanedUp) Messages.Add(imageMsg);
                        await AppendMessageAsync(chatFile, imageMsg);
                    }
                }
                else if (!IsBlank(error))
                {
                    Error = "Image generation error: " + error;
                }
                else
                {
                    Error = "Image generation failed or no backend configured";
                }
            }
            catch (OperationCanceledException)
            {
                if (!_cleanedUp) Error = "Image generation failed or no backend configured";
            }
            catch (Exception ex)
            {
                if (!_cleanedUp) Error = "Image generation error: " + ex.Message;
            }
            finally
            {
                IsGeneratingImage = false;
                if (ReferenceEquals(_imageCts, cts)) _imageCts = null;
                try { cts.Dispose(); } catch (Exception) { }
            }
        }

        /// <summary>Writes the image under LocalFolder\group_images\{groupId}; returns the relative path or null.</summary>
        private static Task<string> SaveGroupImageAsync(string groupId, string base64)
        {
            var localPath = ApplicationData.Current.LocalFolder.Path;
            return Task.Run(() =>
            {
                try
                {
                    var data = base64;
                    var comma = data.IndexOf(',');
                    if (data.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma >= 0)
                        data = data.Substring(comma + 1);
                    var imageBytes = Convert.FromBase64String(data);
                    var dir = Path.Combine(localPath, "group_images", groupId);
                    Directory.CreateDirectory(dir);
                    var fileName = DateTimeOffset.Now.ToUnixTimeMilliseconds() + ".png";
                    File.WriteAllBytes(Path.Combine(dir, fileName), imageBytes);
                    return "group_images/" + groupId + "/" + fileName;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine("GroupChat: could not save scene image: " + ex.Message);
                    return (string)null;
                }
            });
        }

        // ── Storage ──────────────────────────────────────────────────────────

        private async Task AppendMessageAsync(string chatFile, ChatMessage msg)
        {
            if (_chatKey == null || chatFile == null || msg == null) return;
            await _saveLock.WaitAsync();
            try
            {
                await App.Chats.AppendMessageAsync(_chatKey, chatFile, msg);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("GroupChat: append failed: " + ex.Message);
            }
            finally
            {
                _saveLock.Release();
            }
        }

        /// <summary>Rewrites the chat file from the current message list (minus the streaming bubble).</summary>
        private async Task SaveMessagesAsync(string chatFile)
        {
            if (_chatKey == null || chatFile == null) return;
            // Snapshot now, on the UI thread, so a queued save writes the state it was asked for
            var snapshot = HistorySnapshot();
            await _saveLock.WaitAsync();
            try
            {
                await App.Chats.SaveChatAsync(_chatKey, chatFile, snapshot);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("GroupChat: save failed: " + ex.Message);
            }
            finally
            {
                _saveLock.Release();
            }
        }

        // ── Helpers ──────────────────────────────────────────────────────────

        private static bool IsBlank(string s) => string.IsNullOrWhiteSpace(s);

        private static string Take(string s, int max)
            => s == null ? "" : (s.Length > max ? s.Substring(0, max) : s);
    }
}
