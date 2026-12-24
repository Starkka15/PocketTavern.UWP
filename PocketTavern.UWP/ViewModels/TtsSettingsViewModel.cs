using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using PocketTavern.UWP.Models;
using PocketTavern.UWP.Services;

namespace PocketTavern.UWP.ViewModels
{
    public class TtsSettingsViewModel : ViewModelBase
    {
        public const string TestSentence = "Hello! This is a test of the text to speech system.";

        private readonly TtsManager _tts = new TtsManager();
        private TtsConfig _config;
        private bool _isTesting;
        private int _testRun;

        public TtsConfig Config
        {
            get => _config;
            set => Set(ref _config, value);
        }

        public bool IsTesting
        {
            get => _isTesting;
            private set => Set(ref _isTesting, value);
        }

        public void Load()
        {
            Config = App.Settings.GetTtsConfig();
        }

        public void Save()
        {
            if (_config != null)
                App.Settings.SaveTtsConfig(_config);
        }

        /// <summary>The system speech engines (always the single Windows engine).</summary>
        public List<TtsEngineInfo> GetSystemEngines() => _tts.GetSystemEngines();

        /// <summary>Voices of the OpenAI-compatible server, or the standard OpenAI voices.</summary>
        public Task<List<TtsVoice>> GetVoicesAsync() => GetVoicesForProviderAsync("openai");

        /// <summary>Voices for a provider ("system" or "openai"), using the current settings.</summary>
        public async Task<List<TtsVoice>> GetVoicesForProviderAsync(string provider)
        {
            // The manager reads the saved config, so store pending edits first.
            Save();
            try
            {
                return await _tts.GetVoicesForProviderAsync(provider) ?? new List<TtsVoice>();
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[TtsSettings] Voice list failed: {ex.Message}");
                return provider == "openai" ? OpenAiTtsProvider.GetDefaultVoices() : new List<TtsVoice>();
            }
        }

        /// <summary>Installed Windows voices.</summary>
        public Task<List<TtsVoice>> GetSystemVoicesAsync()
            => _tts.GetVoicesForSystemEngineAsync(_config?.SystemEngine);

        /// <summary>Speaks the test sentence with the current settings; completes when playback ends.</summary>
        public async Task TestVoiceAsync()
        {
            if (_config == null) return;
            Save();
            var run = ++_testRun;
            IsTesting = true;
            try
            {
                await _tts.SpeakAsync(TestSentence, null);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[TtsSettings] Test failed: {ex.Message}");
            }
            finally
            {
                // A newer test (or Stop) owns the flag now.
                if (run == _testRun) IsTesting = false;
            }
        }

        public void StopVoice()
        {
            _testRun++;
            try { _tts.Stop(); } catch { }
            IsTesting = false;
        }

        public static List<TtsVoice> GetDefaultVoiceList() => OpenAiTtsProvider.GetDefaultVoices();
    }
}
