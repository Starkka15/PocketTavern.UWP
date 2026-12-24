using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using PocketTavern.UWP.Data;
using PocketTavern.UWP.Models;
using PocketTavern.UWP.Services;

namespace PocketTavern.UWP.ViewModels
{
    /// <summary>One row of the per-character extension switches (Android ExtensionToggle).</summary>
    public class CharacterExtensionToggle
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public bool Enabled { get; set; } = true;
    }

    /// <summary>
    /// Per-character settings (Android CharacterSettingsViewModel). The page copies its
    /// controls into these properties before calling <see cref="SaveAsync"/>; the TTS voice,
    /// TTS provider and extension switches are saved the moment they change, as on Android.
    /// </summary>
    public class CharacterSettingsViewModel : ViewModelBase
    {
        public const string VoiceTestText = "Hello, this is a voice test for this character.";

        private string _avatarFileName;
        private Character _character;
        private readonly TtsManager _tts = new TtsManager();
        private JsExtensionStorage _extensionStorage;

        public string FileName => _avatarFileName;
        public bool IsLoaded => _character != null;
        public string CharacterName { get; private set; } = "";
        public bool IsSaving { get; private set; }
        public string Error { get; set; }

        // ── Saved with the character ────────────────────────────────────────────
        public string SystemPrompt { get; set; } = "";
        public string PostHistoryInstructions { get; set; } = "";
        public string DepthPrompt { get; set; } = "";
        public string DepthPromptRole { get; set; } = "system";
        public string AttachedWorldInfo { get; set; } = "";
        public string Notes { get; set; } = "";
        public string LoreHints { get; set; } = "";
        public bool IsFavorite { get; set; }
        public bool UseAvatarForImageGen { get; set; } = true;

        private int _depthPromptDepth = 4;
        /// <summary>Kept within 0..999 like Android.</summary>
        public int DepthPromptDepth
        {
            get => _depthPromptDepth;
            set => _depthPromptDepth = value < 0 ? 0 : (value > 999 ? 999 : value);
        }

        private float _talkativeness = 0.5f;
        /// <summary>Kept within 0..1 like Android.</summary>
        public float Talkativeness
        {
            get => _talkativeness;
            set => _talkativeness = value < 0f ? 0f : (value > 1f ? 1f : value);
        }

        public bool HasCharacterBook => _character?.HasCharacterBook ?? false;
        public int CharacterBookEntryCount => _character?.CharacterBookEntryCount ?? 0;

        // ── Saved right away ────────────────────────────────────────────────────
        public List<string> AvailableWorldInfo { get; private set; } = new List<string>();
        public List<CharacterExtensionToggle> ExtensionToggles { get; private set; } = new List<CharacterExtensionToggle>();
        public List<TtsVoice> AvailableVoices { get; private set; } = new List<TtsVoice>();
        /// <summary>null = the global default voice.</summary>
        public string TtsVoiceId { get; private set; }
        /// <summary>null = the global provider; otherwise "system" or "openai".</summary>
        public string TtsProviderOverride { get; private set; }

        public bool TtsEnabled
        {
            get
            {
                try { return App.Settings.GetTtsConfig().Enabled; }
                catch { return false; }
            }
        }

        // ── Load ────────────────────────────────────────────────────────────────

        public async Task<bool> InitializeAsync(string avatarUrl)
        {
            _avatarFileName = avatarUrl;
            _character = string.IsNullOrEmpty(avatarUrl) ? null : await App.Characters.GetCharacterAsync(avatarUrl);
            if (_character == null)
            {
                Error = "Failed to load character";
                return false;
            }

            CharacterName = _character.Name ?? "";
            SystemPrompt = _character.SystemPrompt ?? "";
            PostHistoryInstructions = _character.PostHistoryInstructions ?? "";
            DepthPrompt = _character.DepthPrompt ?? "";
            DepthPromptDepth = _character.DepthPromptDepth;
            DepthPromptRole = string.IsNullOrEmpty(_character.DepthPromptRole) ? "system" : _character.DepthPromptRole;
            IsFavorite = _character.IsFavorite;
            Talkativeness = _character.Talkativeness;
            AttachedWorldInfo = _character.AttachedWorldInfo ?? "";
            LoreHints = _character.LoreHints ?? "";
            Notes = _character.Notes ?? "";
            UseAvatarForImageGen = _character.UseAvatarForImageGen;

            try
            {
                AvailableWorldInfo = await new LoreBookStorage().ListLorebooksAsync() ?? new List<string>();
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[CharacterSettings] lorebook list failed: " + ex.Message);
                AvailableWorldInfo = new List<string>();
            }

            await LoadExtensionTogglesAsync();

            TtsVoiceId = NullIfEmpty(TtsVoiceStorage.GetVoiceId(_avatarFileName));
            TtsProviderOverride = NullIfEmpty(TtsVoiceStorage.GetProviderOverride(_avatarFileName));
            await LoadVoicesAsync();
            return true;
        }

        private static string NullIfEmpty(string s) => string.IsNullOrEmpty(s) ? null : s;

        // ── Extensions ──────────────────────────────────────────────────────────

        private async Task LoadExtensionTogglesAsync()
        {
            var file = _avatarFileName;
            try
            {
                ExtensionToggles = await IoTask.Run(() =>
                {
                    if (_extensionStorage == null) _extensionStorage = new JsExtensionStorage();
                    var overrides = _extensionStorage.GetCharacterOverrides(file);
                    var list = new List<CharacterExtensionToggle>();
                    foreach (var ext in _extensionStorage.ListExtensions().Where(x => x.Enabled))
                    {
                        bool enabled;
                        if (!overrides.TryGetValue(ext.Id, out enabled)) enabled = true;
                        list.Add(new CharacterExtensionToggle { Id = ext.Id, Name = ext.Name, Enabled = enabled });
                    }
                    return list;
                });
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[CharacterSettings] extension list failed: " + ex.Message);
                ExtensionToggles = new List<CharacterExtensionToggle>();
            }
        }

        /// <summary>Android setExtensionEnabled: stored at once.</summary>
        public async Task SetExtensionEnabledAsync(string extensionId, bool enabled)
        {
            var file = _avatarFileName;
            foreach (var t in ExtensionToggles)
                if (t.Id == extensionId) t.Enabled = enabled;
            try
            {
                await IoTask.Run(() =>
                {
                    if (_extensionStorage == null) _extensionStorage = new JsExtensionStorage();
                    _extensionStorage.SetCharacterExtensionEnabled(file, extensionId, enabled);
                });
            }
            catch (Exception ex)
            {
                Error = "Failed to save extension setting: " + ex.Message;
            }
        }

        // ── TTS ─────────────────────────────────────────────────────────────────

        private async Task LoadVoicesAsync()
        {
            try
            {
                var provider = TtsProviderOverride ?? App.Settings.GetTtsConfig().Provider;
                AvailableVoices = await _tts.GetVoicesForProviderAsync(provider) ?? new List<TtsVoice>();
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[CharacterSettings] voice list failed: " + ex.Message);
                AvailableVoices = new List<TtsVoice>();
            }
        }

        /// <summary>Android updateTtsVoice: null clears the per-character voice.</summary>
        public void UpdateTtsVoice(string voiceId)
        {
            TtsVoiceId = NullIfEmpty(voiceId);
            try
            {
                if (TtsVoiceId != null) TtsVoiceStorage.SetVoiceId(_avatarFileName, TtsVoiceId);
                else
                {
                    // ClearVoice also drops the provider override; put back the one the
                    // screen still shows so storage and screen agree.
                    TtsVoiceStorage.ClearVoice(_avatarFileName);
                    if (TtsProviderOverride != null)
                        TtsVoiceStorage.SetProviderOverride(_avatarFileName, TtsProviderOverride);
                }
            }
            catch (Exception ex)
            {
                Error = "Failed to save voice: " + ex.Message;
            }
        }

        /// <summary>Android updateTtsProviderOverride: saves, then reloads that provider's voices.</summary>
        public async Task UpdateTtsProviderOverrideAsync(string provider)
        {
            TtsProviderOverride = NullIfEmpty(provider);
            try
            {
                TtsVoiceStorage.SetProviderOverride(_avatarFileName, TtsProviderOverride);
            }
            catch (Exception ex)
            {
                Error = "Failed to save provider: " + ex.Message;
            }
            await LoadVoicesAsync();
        }

        /// <summary>Android testTtsVoice. Does nothing while TTS is turned off in Settings.</summary>
        public Task TestTtsVoiceAsync() => _tts.SpeakAsync(VoiceTestText, _avatarFileName);

        public void StopTts()
        {
            try { _tts.Stop(); } catch { }
        }

        public void Shutdown()
        {
            try { _tts.Shutdown(); } catch { }
        }

        // ── Save / export / delete ──────────────────────────────────────────────

        /// <summary>Android saveSettings. Returns true on success; on failure Error is set.</summary>
        public async Task<bool> SaveAsync()
        {
            if (_character == null || IsSaving) return false;
            IsSaving = true;
            try
            {
                // Start from what is on disk now, so changes made elsewhere since this page
                // opened (the embedded lorebook editor) are kept.
                var ch = await App.Characters.GetCharacterAsync(_avatarFileName) ?? _character;

                ch.SystemPrompt = SystemPrompt ?? "";
                ch.PostHistoryInstructions = PostHistoryInstructions ?? "";
                ch.DepthPrompt = DepthPrompt ?? "";
                ch.DepthPromptDepth = DepthPromptDepth;
                ch.DepthPromptRole = string.IsNullOrEmpty(DepthPromptRole) ? "system" : DepthPromptRole;
                ch.IsFavorite = IsFavorite;
                ch.Talkativeness = Talkativeness;
                ch.AttachedWorldInfo = string.IsNullOrWhiteSpace(AttachedWorldInfo) ? null : AttachedWorldInfo;
                ch.LoreHints = LoreHints ?? "";
                ch.Notes = Notes ?? "";
                ch.UseAvatarForImageGen = UseAvatarForImageGen;

                await App.Characters.SaveCharacterAsync(_avatarFileName, ch);
                _character = ch;
                return true;
            }
            catch (Exception ex)
            {
                Error = "Failed to save: " + ex.Message;
                return false;
            }
            finally
            {
                IsSaving = false;
            }
        }

        /// <summary>The character as a PNG card, or null when it cannot be built.</summary>
        public async Task<byte[]> ExportCardAsync()
        {
            if (string.IsNullOrEmpty(_avatarFileName)) return null;
            return await App.Characters.ExportCharacterPngAsync(_avatarFileName);
        }

        public async Task<bool> DeleteAsync()
        {
            if (string.IsNullOrEmpty(_avatarFileName)) return false;
            try
            {
                await App.Characters.DeleteCharacterAsync(_avatarFileName);
                return true;
            }
            catch (Exception ex)
            {
                Error = "Failed to delete: " + ex.Message;
                return false;
            }
        }
    }
}
