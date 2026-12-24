using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PocketTavern.UWP.Services;

namespace PocketTavern.UWP.Data
{
    /// <summary>
    /// Per-chat key-value store for JS extensions (PT.vars), backed by a JSON sidecar file.
    /// Mirrors Android's VarsStorage.
    ///
    /// File: LocalFolder/chat_vars/{sanitizedCharacterName}/{chatFileName}.vars.json
    /// (Android keeps the sidecar inside the chat folder; here it lives in its own folder
    /// because the chat list enumerates every *.json file in a chat folder as a chat.)
    ///
    /// Values are kept as raw JSON strings so every JSON type round-trips unchanged.
    /// Disk writes are debounced by 300 ms.
    /// </summary>
    public class VarsStorage
    {
        private const int SaveDelayMs = 300;

        private readonly object _lock = new object();
        private readonly Dictionary<string, string> _store = new Dictionary<string, string>(); // key → JSON value
        private readonly string _varsDir;
        private string _currentFile;
        private CancellationTokenSource _saveCts;

        public VarsStorage()
        {
            _varsDir = Path.Combine(ApplicationData.Current.LocalFolder.Path, "chat_vars");
        }

        private string FileFor(string characterName, string chatFileName)
        {
            var chat = chatFileName ?? "";
            if (chat.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
                chat = chat.Substring(0, chat.Length - ".jsonl".Length);
            return Path.Combine(_varsDir, Sanitize(characterName), Sanitize(chat) + ".vars.json");
        }

        /// <summary>Load the vars of a chat, replacing whatever was loaded before. Call on chat switch.</summary>
        public void LoadForChat(string characterName, string chatFileName)
        {
            var path = FileFor(characterName, chatFileName);
            lock (_lock)
            {
                // Flush the outgoing chat first so a pending debounced write is not lost
                FlushLocked();
                _currentFile = path;
                _store.Clear();
                if (!File.Exists(path)) return;
                try
                {
                    // DateParseHandling.None: keep date-looking strings exactly as the extension stored them
                    var json = JsonConvert.DeserializeObject<JObject>(File.ReadAllText(path),
                        new JsonSerializerSettings { DateParseHandling = DateParseHandling.None }) ?? new JObject();
                    foreach (var prop in json.Properties())
                        _store[prop.Name] = prop.Value.ToString(Formatting.None);
                    DebugLogger.Log($"[VarsStorage] Loaded {_store.Count} var(s) for {chatFileName}");
                }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[VarsStorage] Load error: {ex.Message}");
                }
            }
        }

        /// <summary>Delete the vars sidecar when a chat is deleted.</summary>
        public void DeleteForChat(string characterName, string chatFileName)
        {
            var path = FileFor(characterName, chatFileName);
            lock (_lock)
            {
                if (string.Equals(_currentFile, path, StringComparison.OrdinalIgnoreCase))
                {
                    _saveCts?.Cancel();
                    _saveCts = null;
                    _store.Clear();
                    _currentFile = null;
                }
            }
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception ex) { DebugLogger.Log($"[VarsStorage] Delete error: {ex.Message}"); }
            DebugLogger.Log($"[VarsStorage] Deleted vars for {chatFileName}");
        }

        /// <summary>Returns the JSON-encoded value for a key, or "null" if missing.</summary>
        public string Get(string key)
        {
            lock (_lock) return _store.TryGetValue(key ?? "", out var v) ? v : "null";
        }

        /// <summary>Sets a key to a JSON-encoded value and schedules a save.</summary>
        public void Set(string key, string valueJson)
        {
            if (key == null) return;
            // Reject anything that is not valid JSON so one bad value cannot corrupt the file
            if (!IsValidJson(valueJson)) valueJson = JsonConvert.SerializeObject(valueJson ?? "");
            lock (_lock) { _store[key] = valueJson; }
            ScheduleSave();
        }

        /// <summary>Removes a key and schedules a save.</summary>
        public void Delete(string key)
        {
            lock (_lock) { _store.Remove(key ?? ""); }
            ScheduleSave();
        }

        /// <summary>Returns all current vars as a JSON object string.</summary>
        public string GetAll()
        {
            lock (_lock) return GetAllLocked();
        }

        /// <summary>A copy of the store: key → JSON-encoded value (used to mirror it into the sandbox).</summary>
        public Dictionary<string, string> Snapshot()
        {
            lock (_lock) return new Dictionary<string, string>(_store);
        }

        /// <summary>Clears all vars of the current chat and schedules a save.</summary>
        public void Clear()
        {
            lock (_lock) { _store.Clear(); }
            ScheduleSave();
        }

        /// <summary>Writes any pending change now (call on app suspend).</summary>
        public void Flush()
        {
            lock (_lock) FlushLocked();
        }

        // ── Private ───────────────────────────────────────────────────────────

        private string GetAllLocked()
        {
            if (_store.Count == 0) return "{}";
            var sb = new StringBuilder("{");
            var first = true;
            foreach (var kv in _store)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append(JsonConvert.SerializeObject(kv.Key)).Append(':').Append(kv.Value);
            }
            sb.Append('}');
            return sb.ToString();
        }

        private void ScheduleSave()
        {
            CancellationTokenSource cts;
            lock (_lock)
            {
                _saveCts?.Cancel();
                _saveCts = cts = new CancellationTokenSource();
            }
            var token = cts.Token;
            Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(SaveDelayMs, token);
                    lock (_lock)
                    {
                        if (token.IsCancellationRequested) return;
                        _saveCts = null;
                        WriteLocked();
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { DebugLogger.Log($"[VarsStorage] Save error: {ex.Message}"); }
            });
        }

        private void FlushLocked()
        {
            if (_saveCts == null) return;
            _saveCts.Cancel();
            _saveCts = null;
            WriteLocked();
        }

        private void WriteLocked()
        {
            var file = _currentFile;
            if (file == null) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(file, GetAllLocked());
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[VarsStorage] Save error: {ex.Message}");
            }
        }

        private static bool IsValidJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return false;
            try { JToken.Parse(json); return true; }
            catch { return false; }
        }

        private static string Sanitize(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var s = string.Concat((name ?? "").Select(c => invalid.Contains(c) ? '_' : c)).Trim();
            return s.Length == 0 ? "_" : s;
        }
    }
}
