using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;

namespace PocketTavern.UWP.Services
{
    public class OpenAiTtsProvider
    {
        public string ApiUrl { get; set; } = "";
        public string ApiKey { get; set; } = "";
        public string Model { get; set; } = "tts-1";

        private MediaPlayer _player;
        private TaskCompletionSource<bool> _playback;
        private CancellationTokenSource _requestCts;
        private bool _speaking;
        private int _generation;

        public bool IsReady => !string.IsNullOrWhiteSpace(ApiUrl);
        public bool IsSpeaking => _speaking;

        public async Task SpeakAsync(string text, string voiceId, float speed)
        {
            if (string.IsNullOrWhiteSpace(ApiUrl)) return;
            Stop();
            var generation = ++_generation;

            var voice = !string.IsNullOrWhiteSpace(voiceId) ? voiceId : "alloy";
            var url = $"{ApiUrl.TrimEnd('/')}/v1/audio/speech";
            if (float.IsNaN(speed) || speed <= 0f) speed = 1.0f;

            // Same body as Android: {"model","input","voice","speed"}
            var jsonBody = new JObject
            {
                ["model"] = string.IsNullOrWhiteSpace(Model) ? "tts-1" : Model,
                ["input"] = text ?? "",
                ["voice"] = voice,
                ["speed"] = Math.Round((double)speed, 2)
            }.ToString(Newtonsoft.Json.Formatting.None);

            var cts = new CancellationTokenSource();
            _requestCts = cts;

            InMemoryRandomAccessStream audioStream = null;
            MediaPlayer player = null;
            MediaSource source = null;
            try
            {
                byte[] audioBytes;
                string contentType = null;
                using (var client = new HttpClient())
                {
                    if (!string.IsNullOrWhiteSpace(ApiKey))
                        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiKey);
                    client.DefaultRequestHeaders.Add("User-Agent", "PocketTavern/1.0");

                    var content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
                    using (var response = await client.PostAsync(url, content, cts.Token))
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            DebugLogger.Log($"[OpenAiTTS] API error: {(int)response.StatusCode} {response.ReasonPhrase}");
                            return;
                        }
                        contentType = response.Content.Headers.ContentType?.MediaType;
                        audioBytes = await response.Content.ReadAsByteArrayAsync();
                    }
                }

                if (audioBytes == null || audioBytes.Length == 0) return;
                // Stopped or superseded while the request was running
                if (generation != _generation) return;

                if (string.IsNullOrWhiteSpace(contentType) ||
                    !contentType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
                    contentType = "audio/mpeg";

                audioStream = new InMemoryRandomAccessStream();
                using (var writer = new DataWriter(audioStream.GetOutputStreamAt(0)))
                {
                    writer.WriteBytes(audioBytes);
                    await writer.StoreAsync();
                    await writer.FlushAsync();
                }
                audioStream.Seek(0);

                if (generation != _generation) return;

                var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                player = new MediaPlayer { AutoPlay = false };
                player.MediaEnded += (s, e) => tcs.TrySetResult(true);
                player.MediaFailed += (s, e) =>
                {
                    DebugLogger.Log($"[OpenAiTTS] MediaPlayer error: {e.ErrorMessage}");
                    tcs.TrySetResult(false);
                };
                source = MediaSource.CreateFromStream(audioStream, contentType);
                player.Source = source;

                _player = player;
                _playback = tcs;
                _speaking = true;
                player.Play();

                await tcs.Task;
            }
            catch (OperationCanceledException)
            {
                // Stop() while the request was running
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[OpenAiTTS] Speak failed: {ex.Message}");
            }
            finally
            {
                if (ReferenceEquals(_requestCts, cts)) _requestCts = null;
                try { cts.Dispose(); } catch { }
                if (player != null && ReferenceEquals(_player, player))
                {
                    _player = null;
                    _playback = null;
                    _speaking = false;
                }
                try { player?.Dispose(); } catch { }
                try { source?.Dispose(); } catch { }
                try { audioStream?.Dispose(); } catch { }
            }
        }

        public void Stop()
        {
            _generation++;
            var cts = _requestCts;
            _requestCts = null;
            try { cts?.Cancel(); } catch { }

            var player = _player;
            var playback = _playback;
            _player = null;
            _playback = null;
            _speaking = false;
            try { player?.Pause(); } catch { }
            // The pending SpeakAsync disposes the player once its wait completes.
            playback?.TrySetResult(false);
        }

        public async Task<List<TtsVoice>> GetVoicesAsync()
        {
            // Try fetching from server (Kokoro, AllTalk, etc. expose /v1/audio/voices)
            if (!string.IsNullOrWhiteSpace(ApiUrl))
            {
                try
                {
                    var serverVoices = await FetchVoicesFromServerAsync();
                    if (serverVoices.Count > 0) return serverVoices;
                }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[OpenAiTTS] Failed to fetch voices from server: {ex.Message}");
                }
            }
            // Fallback: standard OpenAI voices
            return GetDefaultVoices();
        }

        /// <summary>Standard OpenAI voices, used when the server does not list its own.</summary>
        public static List<TtsVoice> GetDefaultVoices() => new List<TtsVoice>
        {
            new TtsVoice { Id = "alloy", Name = "Alloy" },
            new TtsVoice { Id = "echo", Name = "Echo" },
            new TtsVoice { Id = "fable", Name = "Fable" },
            new TtsVoice { Id = "onyx", Name = "Onyx" },
            new TtsVoice { Id = "nova", Name = "Nova" },
            new TtsVoice { Id = "shimmer", Name = "Shimmer" }
        };

        private async Task<List<TtsVoice>> FetchVoicesFromServerAsync()
        {
            var baseUrl = ApiUrl.TrimEnd('/');
            // Try standard OpenAI-compatible path first, then fallback
            var paths = new[] { "/v1/audio/voices", "/v1/voices" };
            string body = null;

            using (var client = new HttpClient())
            {
                client.Timeout = TimeSpan.FromSeconds(20);
                if (!string.IsNullOrWhiteSpace(ApiKey))
                    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiKey);
                client.DefaultRequestHeaders.Add("User-Agent", "PocketTavern/1.0");

                foreach (var path in paths)
                {
                    try
                    {
                        using (var response = await client.GetAsync($"{baseUrl}{path}"))
                        {
                            if (response.IsSuccessStatusCode)
                            {
                                body = await response.Content.ReadAsStringAsync();
                                if (!string.IsNullOrWhiteSpace(body)) break;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        DebugLogger.Log($"[OpenAiTTS] Failed to fetch from {path}: {ex.Message}");
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(body)) return new List<TtsVoice>();

            // Parse JSON — handles both {"voices": ["name1", "name2"]} (Kokoro)
            // and {"voices": [{"id":"...","name":"..."}]}
            var voices = new List<TtsVoice>();
            try
            {
                var json = JObject.Parse(body);
                var arr = json["voices"] as JArray;
                if (arr == null) return voices;

                foreach (var elem in arr)
                {
                    if (elem is JValue val)
                    {
                        var name = val.Value?.ToString();
                        if (!string.IsNullOrEmpty(name))
                            voices.Add(new TtsVoice { Id = name, Name = name });
                    }
                    else if (elem is JObject obj)
                    {
                        var id = AsString(obj["id"]) ?? AsString(obj["voice_id"]);
                        if (id == null) continue;
                        var displayName = AsString(obj["name"]) ?? id;
                        voices.Add(new TtsVoice { Id = id, Name = displayName });
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[OpenAiTTS] Voice parse error: {ex.Message}");
                return new List<TtsVoice>();
            }
            return voices;
        }

        private static string AsString(JToken token)
        {
            var value = token as JValue;
            return value?.Value?.ToString();
        }
    }
}
