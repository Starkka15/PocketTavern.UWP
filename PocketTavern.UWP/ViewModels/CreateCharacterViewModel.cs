using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.Core;
using Windows.UI.Core;
using PocketTavern.UWP.Data;
using PocketTavern.UWP.Models;
using PocketTavern.UWP.Services;

namespace PocketTavern.UWP.ViewModels
{
    /// <summary>
    /// Character editor state (Android CreateCharacterViewModel). The page copies the text
    /// boxes into these properties before calling <see cref="SaveAsync"/>.
    /// </summary>
    public class CreateCharacterViewModel : ViewModelBase
    {
        private string _editingFileName;
        private ImageGenService _imageGen;
        private CancellationTokenSource _generationCts;
        private int _generationId;

        // ── Card fields ─────────────────────────────────────────────────────────
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public string Personality { get; set; } = "";
        public string Scenario { get; set; } = "";
        public string FirstMessage { get; set; } = "";
        public string MessageExample { get; set; } = "";
        public string CreatorNotes { get; set; } = "";
        public string SystemPrompt { get; set; } = "";
        public string PostHistoryInstructions { get; set; } = "";
        public string LoreHints { get; set; } = "";
        public string Creator { get; set; } = "";
        public string AvatarPrompt { get; set; } = "";

        public List<string> AlternateGreetings { get; private set; } = new List<string>();
        public List<string> Tags { get; private set; } = new List<string>();

        // ── Avatar ──────────────────────────────────────────────────────────────
        /// <summary>A picture picked or generated in this session (not saved yet); null for none.</summary>
        public byte[] AvatarBytes { get; private set; }

        /// <summary>True when the pending picture is the imported card's own picture.</summary>
        private bool _avatarIsCardImage;

        // ── State ───────────────────────────────────────────────────────────────
        public bool IsEditing => _editingFileName != null;
        public string EditingFileName => _editingFileName;
        public bool IsSaving { get; private set; }
        public bool HasCharacterBook { get; private set; }
        public int CharacterBookEntryCount { get; private set; }
        public bool IsCardImport { get; private set; }
        public byte[] CardPngBytes { get; private set; }
        public string Error { get; set; }

        public bool IsGenerating { get; private set; }
        /// <summary>0..1 while the backend reports progress, -1 while starting.</summary>
        public float GenerationProgress { get; private set; } = -1f;

        /// <summary>Raised on the UI thread when IsGenerating / GenerationProgress / AvatarBytes / Error change during generation.</summary>
        public event Action GenerationChanged;

        /// <summary>Whether the active image generation backend is set up (Android forgeAvailable).</summary>
        public bool ImageGenAvailable
        {
            get
            {
                try { return App.Settings.GetImageGenConfig().IsActiveBackendConfigured; }
                catch { return false; }
            }
        }

        // ── Load ────────────────────────────────────────────────────────────────

        public async Task<bool> LoadForEditAsync(string fileName)
        {
            _editingFileName = fileName;
            var ch = await App.Characters.GetCharacterAsync(fileName);
            if (ch == null)
            {
                Error = "Failed to load character";
                return false;
            }

            Name = ch.Name ?? "";
            Description = ch.Description ?? "";
            Personality = ch.Personality ?? "";
            Scenario = ch.Scenario ?? "";
            FirstMessage = ch.FirstMessage ?? "";
            MessageExample = ch.MessageExample ?? "";
            CreatorNotes = ch.CreatorNotes ?? "";
            SystemPrompt = ch.SystemPrompt ?? "";
            PostHistoryInstructions = ch.PostHistoryInstructions ?? "";
            LoreHints = ch.LoreHints ?? "";
            Creator = ch.Creator ?? "";
            AlternateGreetings = ch.AlternateGreetings != null
                ? new List<string>(ch.AlternateGreetings) : new List<string>();
            Tags = ch.Tags != null ? new List<string>(ch.Tags) : new List<string>();
            HasCharacterBook = ch.HasCharacterBook;
            CharacterBookEntryCount = ch.CharacterBookEntryCount;
            return true;
        }

        // ── Tags / greetings (Android addTag / removeTag / *AlternateGreeting) ──

        public bool AddTag(string tag)
        {
            if (string.IsNullOrWhiteSpace(tag)) return false;
            tag = tag.Trim();
            if (Tags.Contains(tag)) return false;
            Tags.Add(tag);
            return true;
        }

        public void RemoveTag(string tag) => Tags.Remove(tag);

        public void AddAlternateGreeting() => AlternateGreetings.Add("");

        public void UpdateAlternateGreeting(int index, string value)
        {
            if (index >= 0 && index < AlternateGreetings.Count)
                AlternateGreetings[index] = value ?? "";
        }

        public void RemoveAlternateGreeting(int index)
        {
            if (index >= 0 && index < AlternateGreetings.Count)
                AlternateGreetings.RemoveAt(index);
        }

        // ── Avatar ──────────────────────────────────────────────────────────────

        /// <summary>
        /// Android setAvatarFromBytes: a PNG with an embedded character card fills the editor
        /// and is kept whole so its lorebook and extension data survive; any other image just
        /// becomes the picture. Returns true when a card was found.
        /// </summary>
        public async Task<bool> SetAvatarFromBytesAsync(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return false;

            Character card = null;
            // A card can only be taken in while creating; an edit keeps its own data.
            if (!IsEditing && PngCharacterCard.IsPng(bytes))
            {
                try
                {
                    var json = await IoTask.Run(() => PngCharacterCard.ExtractCardJson(bytes));
                    if (!string.IsNullOrEmpty(json))
                        card = CharacterStorage.ParseCardJson(json);
                }
                catch (Exception ex)
                {
                    DebugLogger.Log("[CreateCharacter] card read failed: " + ex.Message);
                    card = null;
                }
            }

            if (card != null)
            {
                Name = card.Name ?? "";
                Description = card.Description ?? "";
                Personality = card.Personality ?? "";
                Scenario = card.Scenario ?? "";
                FirstMessage = card.FirstMessage ?? "";
                MessageExample = card.MessageExample ?? "";
                SystemPrompt = card.SystemPrompt ?? "";
                PostHistoryInstructions = card.PostHistoryInstructions ?? "";
                CreatorNotes = card.CreatorNotes ?? "";
                if (!string.IsNullOrEmpty(card.LoreHints)) LoreHints = card.LoreHints;
                AlternateGreetings = card.AlternateGreetings != null
                    ? new List<string>(card.AlternateGreetings) : new List<string>();
                Tags = card.Tags != null ? new List<string>(card.Tags) : new List<string>();
                Creator = card.Creator ?? "";
                HasCharacterBook = card.HasCharacterBook && card.CharacterBookEntryCount > 0;
                CharacterBookEntryCount = card.CharacterBookEntryCount;
                IsCardImport = true;
                CardPngBytes = bytes;
                AvatarBytes = bytes;
                _avatarIsCardImage = true;
                return true;
            }

            // Plain picture: apply the photo's rotation the way Android's ImageOrientation does.
            var png = await ImageUtil.NormalizeToPngAsync(bytes);
            if (png == null)
            {
                if (!PngCharacterCard.IsPng(bytes))
                    throw new Exception("This image could not be read.");
                png = bytes;
            }
            AvatarBytes = png;
            _avatarIsCardImage = false;
            return false;
        }

        /// <summary>Android clearAvatar: drops the pending picture and resets generation.</summary>
        public void ClearAvatar()
        {
            AvatarBytes = null;
            _avatarIsCardImage = false;
            GenerationProgress = -1f;
        }

        public async Task GenerateAvatarAsync()
        {
            if (IsGenerating) return;

            var prompt = !string.IsNullOrWhiteSpace(AvatarPrompt) ? AvatarPrompt : BuildDefaultAvatarPrompt();
            var myId = ++_generationId;
            var cts = new CancellationTokenSource();
            _generationCts = cts;
            IsGenerating = true;
            GenerationProgress = -1f;
            RaiseGenerationChanged();

            string resultBase64 = null;
            string errorMessage = null;
            try
            {
                if (_imageGen == null) _imageGen = new ImageGenService(App.Settings);
                var genParams = _imageGen.BuildParams(prompt);
                var progress = new SyncProgress<GenerationState>(s =>
                {
                    if (s is GenerationState.Complete c) resultBase64 = c.ImageBase64;
                    else if (s is GenerationState.Error err) errorMessage = err.Message;
                    else if (s is GenerationState.InProgress p)
                    {
                        var value = p.Progress;
                        RunOnUi(() =>
                        {
                            if (myId != _generationId || !IsGenerating) return;
                            GenerationProgress = value;
                            GenerationChanged?.Invoke();
                        });
                    }
                });
                await _imageGen.GenerateAsync(genParams, progress, cts.Token);
            }
            catch (OperationCanceledException)
            {
                // cancelled by the user
            }
            catch (Exception ex)
            {
                if (!cts.IsCancellationRequested) errorMessage = ex.Message;
            }

            RunOnUi(() =>
            {
                if (myId != _generationId) return;   // cancelled and superseded
                if (ReferenceEquals(_generationCts, cts)) _generationCts = null;
                cts.Dispose();
                IsGenerating = false;
                GenerationProgress = -1f;
                if (!string.IsNullOrEmpty(resultBase64))
                {
                    try
                    {
                        AvatarBytes = Convert.FromBase64String(StripDataUri(resultBase64));
                        _avatarIsCardImage = false;
                    }
                    catch (Exception ex)
                    {
                        Error = "Generated image could not be read: " + ex.Message;
                    }
                }
                else if (!string.IsNullOrEmpty(errorMessage))
                {
                    Error = errorMessage;
                }
                GenerationChanged?.Invoke();
            });
        }

        /// <summary>Android cancelGeneration: interrupt the backend and go back to idle.</summary>
        public async Task CancelGenerationAsync()
        {
            if (!IsGenerating) return;
            _generationId++;                       // the running call's result is ignored
            var cts = _generationCts;
            _generationCts = null;
            try { cts?.Cancel(); } catch { }
            IsGenerating = false;
            GenerationProgress = -1f;
            RaiseGenerationChanged();
            try
            {
                if (_imageGen != null) await _imageGen.InterruptAsync();
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[CreateCharacter] interrupt failed: " + ex.Message);
            }
        }

        /// <summary>Stops a running generation when the page is left.</summary>
        public void Shutdown()
        {
            _generationId++;
            try { _generationCts?.Cancel(); } catch { }
            _generationCts = null;
            IsGenerating = false;
        }

        private string BuildDefaultAvatarPrompt()
        {
            var name = (Name ?? "").Trim();
            var desc = Description ?? "";
            var snippet = desc.Length > 100 ? desc.Substring(0, 100) : desc;
            return "portrait of " + name + ", " + snippet + ", high quality, detailed, fantasy character art";
        }

        private static string StripDataUri(string base64)
        {
            if (base64.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                var comma = base64.IndexOf(',');
                if (comma >= 0) return base64.Substring(comma + 1);
            }
            return base64;
        }

        // ── Save ────────────────────────────────────────────────────────────────

        /// <summary>
        /// Android createCharacter. Returns true when the character was saved; on failure
        /// <see cref="Error"/> holds the message.
        /// </summary>
        public async Task<bool> SaveAsync()
        {
            if (IsSaving) return false;
            if (string.IsNullOrWhiteSpace(Name))
            {
                Error = "Character name is required";
                return false;
            }

            IsSaving = true;
            try
            {
                if (IsEditing)
                {
                    // The file name is the character's key: a rename changes only the name inside.
                    var existing = await App.Characters.GetCharacterAsync(_editingFileName)
                                   ?? new Character { Name = Name.Trim(), Avatar = _editingFileName };
                    ApplyFields(existing);
                    await App.Characters.SaveCharacterAsync(_editingFileName, existing);
                    if (AvatarBytes != null)
                        await App.Characters.SetAvatarAsync(_editingFileName, AvatarBytes);
                }
                else if (IsCardImport && CardPngBytes != null)
                {
                    // Import the card whole (keeps its lorebook and extension data), then
                    // apply what was changed in the editor.
                    var fileName = await App.Characters.ImportCharacterCardBytesAsync(CardPngBytes);
                    var imported = await App.Characters.GetCharacterAsync(fileName);
                    if (imported != null)
                    {
                        ApplyFields(imported);
                        await App.Characters.SaveCharacterAsync(fileName, imported);
                    }
                    if (AvatarBytes == null)
                        await App.Characters.DeleteAvatarAsync(fileName);
                    else if (!_avatarIsCardImage)
                        await App.Characters.SetAvatarAsync(fileName, AvatarBytes);
                }
                else
                {
                    var character = new Character();
                    ApplyFields(character);
                    await App.Characters.CreateCharacterAsync(character, AvatarBytes);
                }
                return true;
            }
            catch (Exception ex)
            {
                Error = string.IsNullOrEmpty(ex.Message) ? "Failed to save character" : ex.Message;
                return false;
            }
            finally
            {
                IsSaving = false;
            }
        }

        private void ApplyFields(Character ch)
        {
            ch.Name = (Name ?? "").Trim();
            ch.Description = (Description ?? "").Trim();
            ch.Personality = (Personality ?? "").Trim();
            ch.Scenario = (Scenario ?? "").Trim();
            ch.FirstMessage = (FirstMessage ?? "").Trim();
            ch.MessageExample = (MessageExample ?? "").Trim();
            ch.SystemPrompt = (SystemPrompt ?? "").Trim();
            ch.PostHistoryInstructions = (PostHistoryInstructions ?? "").Trim();
            ch.CreatorNotes = (CreatorNotes ?? "").Trim();
            ch.LoreHints = (LoreHints ?? "").Trim();
            ch.Creator = (Creator ?? "").Trim();
            ch.AlternateGreetings = new List<string>(AlternateGreetings);
            ch.Tags = new List<string>(Tags);
        }

        // ── Helpers ─────────────────────────────────────────────────────────────

        private void RaiseGenerationChanged() => RunOnUi(() => GenerationChanged?.Invoke());

        private static void RunOnUi(Action action)
        {
            var dispatcher = CoreApplication.MainView.Dispatcher;
            if (dispatcher.HasThreadAccess)
            {
                action();
                return;
            }
            var ignored = dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                try { action(); }
                catch (Exception ex) { DebugLogger.Log("[CreateCharacter] UI update failed: " + ex.Message); }
            });
        }

        private sealed class SyncProgress<T> : IProgress<T>
        {
            private readonly Action<T> _callback;
            public SyncProgress(Action<T> callback) => _callback = callback;
            void IProgress<T>.Report(T value) => _callback(value);
        }
    }
}
