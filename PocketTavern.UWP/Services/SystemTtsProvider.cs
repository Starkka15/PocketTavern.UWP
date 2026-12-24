using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Windows.Foundation.Metadata;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.SpeechSynthesis;

namespace PocketTavern.UWP.Services
{
    /// <summary>
    /// System text-to-speech through Windows.Media.SpeechSynthesis. Windows has a single
    /// speech engine, so the Android "engine package" argument is accepted and ignored.
    /// </summary>
    public class SystemTtsProvider
    {
        private SpeechSynthesizer _synth;
        private bool _ready;
        private bool _speaking;
        private MediaPlayer _player;
        private TaskCompletionSource<bool> _playback;
        private int _generation;

        public SystemTtsProvider() : this(null) { }

        public SystemTtsProvider(string engine)
        {
            try
            {
                _synth = new SpeechSynthesizer();
                _ready = true;
                int voiceCount = 0;
                try { voiceCount = SpeechSynthesizer.AllVoices.Count; } catch { }
                DebugLogger.Log($"[SystemTTS] Initialized, {voiceCount} voices available");
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[SystemTTS] Init failed: {ex.Message}");
            }
        }

        public bool IsReady => _ready;
        public bool IsSpeaking => _speaking;

        /// <summary>Initialization is synchronous on Windows; kept for parity with Android.</summary>
        public Task<bool> WaitForReadyAsync() => Task.FromResult(_ready);

        public async Task SpeakAsync(string text, string voiceId, float speed)
        {
            var synth = _synth;
            if (!_ready || synth == null) return;
            if (string.IsNullOrWhiteSpace(text)) return;

            Stop();
            var generation = ++_generation;

            // Set voice if specified, otherwise go back to the system default voice
            try
            {
                VoiceInformation match = null;
                if (!string.IsNullOrEmpty(voiceId))
                    match = SpeechSynthesizer.AllVoices.FirstOrDefault(v => v.Id == voiceId || v.DisplayName == voiceId);
                synth.Voice = match ?? SpeechSynthesizer.DefaultVoice;
            }
            catch { }

            // Speed: SpeakingRate where the platform has it, SSML prosody otherwise
            if (float.IsNaN(speed) || speed <= 0f) speed = 1.0f;
            bool rateSet = false;
            try
            {
                if (ApiInformation.IsPropertyPresent(
                        "Windows.Media.SpeechSynthesis.SpeechSynthesizerOptions", "SpeakingRate"))
                {
                    synth.Options.SpeakingRate = Math.Max(0.5, Math.Min(6.0, speed));
                    rateSet = true;
                }
            }
            catch { rateSet = false; }

            SpeechSynthesisStream stream = null;
            MediaPlayer player = null;
            MediaSource source = null;
            try
            {
                if (!rateSet && Math.Abs(speed - 1.0f) > 0.001f)
                {
                    string lang = "en-US";
                    try { lang = synth.Voice?.Language ?? lang; } catch { }
                    var ssml =
                        "<speak version='1.0' xmlns='http://www.w3.org/2001/10/synthesis' xml:lang='" + EscapeXml(lang) + "'>" +
                        "<prosody rate='" + speed.ToString("0.0#", CultureInfo.InvariantCulture) + "'>" +
                        EscapeXml(text) + "</prosody></speak>";
                    stream = await synth.SynthesizeSsmlToStreamAsync(ssml);
                }
                else
                {
                    stream = await synth.SynthesizeTextToStreamAsync(text);
                }

                // Stopped or superseded while synthesizing
                if (generation != _generation) return;

                var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                player = new MediaPlayer { AutoPlay = false };
                player.MediaEnded += (s, e) => tcs.TrySetResult(true);
                player.MediaFailed += (s, e) =>
                {
                    DebugLogger.Log($"[SystemTTS] Playback failed: {e.ErrorMessage}");
                    tcs.TrySetResult(false);
                };
                source = MediaSource.CreateFromStream(stream, stream.ContentType);
                player.Source = source;

                _player = player;
                _playback = tcs;
                _speaking = true;
                player.Play();

                await tcs.Task;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[SystemTTS] Speak failed: {ex.Message}");
            }
            finally
            {
                if (player != null && ReferenceEquals(_player, player))
                {
                    _player = null;
                    _playback = null;
                    _speaking = false;
                }
                try { player?.Dispose(); } catch { }
                try { source?.Dispose(); } catch { }
                try { stream?.Dispose(); } catch { }
            }
        }

        public void Stop()
        {
            _generation++;
            var player = _player;
            var playback = _playback;
            _player = null;
            _playback = null;
            _speaking = false;
            try { player?.Pause(); } catch { }
            // The pending SpeakAsync disposes the player once its wait completes.
            playback?.TrySetResult(false);
        }

        public Task<List<TtsVoice>> GetVoicesAsync()
        {
            var result = new List<TtsVoice>();
            if (!_ready) return Task.FromResult(result);
            try
            {
                foreach (var voice in SpeechSynthesizer.AllVoices)
                {
                    result.Add(new TtsVoice
                    {
                        Id = voice.Id,
                        Name = voice.DisplayName,
                        Language = LanguageDisplayName(voice.Language)
                    });
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[SystemTTS] Voice list failed: {ex.Message}");
            }
            result = result.OrderBy(v => v.Language, StringComparer.CurrentCultureIgnoreCase).ToList();
            return Task.FromResult(result);
        }

        public void Shutdown()
        {
            Stop();
            try { _synth?.Dispose(); } catch { }
            _synth = null;
            _ready = false;
        }

        private static string LanguageDisplayName(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return "";
            try { return new Windows.Globalization.Language(tag).DisplayName; }
            catch { return tag; }
        }

        private static string EscapeXml(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            var sb = new System.Text.StringBuilder(text.Length);
            foreach (char c in text)
            {
                switch (c)
                {
                    case '&':  sb.Append("&amp;");  break;
                    case '<':  sb.Append("&lt;");   break;
                    case '>':  sb.Append("&gt;");   break;
                    case '"':  sb.Append("&quot;"); break;
                    case '\'': sb.Append("&apos;"); break;
                    default:   sb.Append(c);        break;
                }
            }
            return sb.ToString();
        }
    }
}
