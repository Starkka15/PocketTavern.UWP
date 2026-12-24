using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using PocketTavern.UWP.Data;
using PocketTavern.UWP.Models;

namespace PocketTavern.UWP.Services
{
    public class TtsVoice
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Language { get; set; } = "";
    }

    /// <summary>
    /// A system speech engine. Android lists installed engine packages; Windows has a
    /// single built-in engine, so the list always holds exactly one entry.
    /// </summary>
    public class TtsEngineInfo
    {
        public string PackageName { get; set; }
        public string Label { get; set; }
    }

    public class TtsManager
    {
        /// <summary>Id of the one Windows speech engine (stored in TtsConfig.SystemEngine).</summary>
        public const string WindowsEngineId = "windows.media.speechsynthesis";

        private SystemTtsProvider _systemProvider;
        private OpenAiTtsProvider _openAiProvider;
        private bool _speaking;
        private int _speakGeneration;

        /// <summary>
        /// Raised when speaking starts or stops (the Android speakingState flow). It fires on
        /// the thread that called SpeakAsync/Stop, so call those from the UI thread when the
        /// handler updates bound properties.
        /// </summary>
        public event Action<bool> SpeakingChanged;

        public bool IsSpeaking => _speaking;

        public Task SpeakAsync(string text, string characterFile)
        {
            // Per-character provider override and voice, as on Android
            string providerOverride = null;
            string voiceId = null;
            if (characterFile != null)
            {
                providerOverride = TtsVoiceStorage.GetProviderOverride(characterFile);
                voiceId = TtsVoiceStorage.GetVoiceId(characterFile);
            }
            return SpeakCoreAsync(text, providerOverride, voiceId);
        }

        /// <summary>
        /// Speaks with an explicit provider and voice instead of the saved per-character ones
        /// (for testing a selection before it is saved). Null or empty arguments fall back to
        /// the global settings. Like SpeakAsync, it does nothing while TTS is disabled.
        /// </summary>
        public Task SpeakWithAsync(string text, string providerOverride, string voiceId)
            => SpeakCoreAsync(text, providerOverride, voiceId);

        private async Task SpeakCoreAsync(string text, string providerOverride, string voiceId)
        {
            var config = App.Settings.GetTtsConfig();
            if (!config.Enabled) return;

            var filteredText = TtsTextFilter.Filter(text, config.FilterMode);
            if (string.IsNullOrWhiteSpace(filteredText)) return;

            // Determine provider: per-character override or global
            var providerName = !string.IsNullOrEmpty(providerOverride) ? providerOverride : config.Provider;
            if (string.IsNullOrWhiteSpace(voiceId)) voiceId = null;

            var generation = ++_speakGeneration;
            SetSpeaking(true);
            try
            {
                switch (providerName)
                {
                    case "openai":
                        var openAi = GetOpenAiProvider();
                        ApplyOpenAiConfig(openAi, config);
                        var voice = voiceId
                            ?? (!string.IsNullOrWhiteSpace(config.OpenAiVoice) ? config.OpenAiVoice : null);
                        await openAi.SpeakAsync(filteredText, voice, config.Speed);
                        break;
                    default:
                        // Global default system voice applies when the character has none.
                        var systemVoice = voiceId
                            ?? (!string.IsNullOrEmpty(config.SystemVoice) ? config.SystemVoice : null);
                        var system = GetSystemProvider(config.SystemEngine);
                        await system.SpeakAsync(filteredText, systemVoice, config.Speed);
                        break;
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[TtsManager] Speak failed: {ex.Message}");
            }
            finally
            {
                // A newer SpeakAsync call owns the speaking state now.
                if (generation == _speakGeneration) SetSpeaking(false);
            }
        }

        public void Stop()
        {
            _speakGeneration++;
            _systemProvider?.Stop();
            _openAiProvider?.Stop();
            SetSpeaking(false);
        }

        /// <summary>The system speech engines. Windows has exactly one.</summary>
        public List<TtsEngineInfo> GetSystemEngines()
        {
            return new List<TtsEngineInfo>
            {
                new TtsEngineInfo { PackageName = WindowsEngineId, Label = "Windows Speech" }
            };
        }

        public async Task<List<TtsVoice>> GetVoicesAsync()
        {
            var config = App.Settings.GetTtsConfig();
            return await GetVoicesForProviderAsync(config.Provider);
        }

        public async Task<List<TtsVoice>> GetVoicesForProviderAsync(string provider)
        {
            var config = App.Settings.GetTtsConfig();
            switch (provider)
            {
                case "openai":
                    var p = GetOpenAiProvider();
                    ApplyOpenAiConfig(p, config);
                    return await p.GetVoicesAsync();
                default:
                    return await GetSystemProvider(config.SystemEngine).GetVoicesAsync();
            }
        }

        /// <summary>
        /// Voices of one system engine. Windows has a single engine, so every value of
        /// <paramref name="engine"/> returns the installed Windows voices.
        /// </summary>
        public async Task<List<TtsVoice>> GetVoicesForSystemEngineAsync(string engine)
        {
            try
            {
                return await GetSystemProvider(engine).GetVoicesAsync();
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[TtsManager] Voice list failed: {ex.Message}");
                return new List<TtsVoice>();
            }
        }

        public void Shutdown()
        {
            _speakGeneration++;
            _systemProvider?.Shutdown();
            _openAiProvider?.Stop();
            _systemProvider = null;
            _openAiProvider = null;
            SetSpeaking(false);
        }

        private void SetSpeaking(bool value)
        {
            if (_speaking == value) return;
            _speaking = value;
            try { SpeakingChanged?.Invoke(value); }
            catch (Exception ex) { DebugLogger.Log($"[TtsManager] SpeakingChanged handler failed: {ex.Message}"); }
        }

        private static void ApplyOpenAiConfig(OpenAiTtsProvider provider, TtsConfig config)
        {
            provider.ApiUrl = config.OpenAiUrl ?? "";
            provider.ApiKey = config.OpenAiKey ?? "";
            provider.Model = !string.IsNullOrWhiteSpace(config.OpenAiModel) ? config.OpenAiModel : "tts-1";
        }

        // Windows has one engine, so the engine id never forces a new provider.
        private SystemTtsProvider GetSystemProvider(string engine)
            => _systemProvider ?? (_systemProvider = new SystemTtsProvider(engine));

        private OpenAiTtsProvider GetOpenAiProvider()
            => _openAiProvider ?? (_openAiProvider = new OpenAiTtsProvider());
    }
}
