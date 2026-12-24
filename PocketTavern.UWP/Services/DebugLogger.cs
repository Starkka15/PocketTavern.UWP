using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using PocketTavern.UWP.Data;

namespace PocketTavern.UWP.Services
{
    /// <summary>
    /// In-memory circular log + file persistence for API requests, responses and errors.
    /// Mirrors Android DebugLogger: logging is a persisted user choice, the file is capped at
    /// 2 MB, and turning logging off deletes the file.
    /// </summary>
    public static class DebugLogger
    {
        private const int MaxEntries = 200;
        private const string LogFileName = "debug_log.txt";

        /// <summary>
        /// Hard cap on the log file. Logging is opt-in, but a session left running with it on
        /// must not quietly eat storage: past this the file is restarted from a fresh header.
        /// </summary>
        private const long MaxLogBytes = 2L * 1024 * 1024;

        private static readonly List<LogEntry> _entries = new List<LogEntry>();
        private static readonly object _lock = new object();
        private static string _logFolder;
        private static string _logFilePath;
        private static long _logFileBytes;
        private static volatile bool _enabled;
        private static volatile bool _initialized;

        public static event EventHandler EntryAdded;

        /// <summary>Whether logging is currently on. Backs the Debug Log page's toggle.</summary>
        public static bool IsEnabled
        {
            get { EnsureInitialized(); return _enabled; }
        }

        /// <summary>Full path of the log file, or null while logging is off.</summary>
        public static string LogFilePath
        {
            get { lock (_lock) return _logFilePath; }
        }

        /// <summary>
        /// Initialize logging. Call once at app startup; safe to call again.
        /// The stored preference wins; its default follows the build type, so debug builds log
        /// out of the box while release users pay no storage cost until they turn it on.
        /// </summary>
        public static void Init() => Init(null);

        /// <summary>
        /// Initialize logging with an explicit writable folder
        /// (defaults to ApplicationData.Current.LocalFolder.Path).
        /// </summary>
        public static void Init(string logFolder)
        {
            bool enabled;
            try { enabled = AppPreferences.DebugLoggingEnabled; }
            catch { enabled = false; }

            bool opened = false;
            lock (_lock)
            {
                if (!string.IsNullOrEmpty(logFolder)) _logFolder = logFolder;
                _initialized = true;
                _enabled = enabled;
                if (_enabled && _logFilePath == null)
                {
                    OpenLogFileLocked();
                    opened = true;
                }
            }
            if (opened)
            {
                Log("DebugLogger initialized");
                Log($"Log file location: {LogFilePath ?? "(memory only)"}");
            }
        }

        /// <summary>Turn logging on or off and remember the choice across launches.</summary>
        public static void SetEnabled(bool enabled)
        {
            EnsureInitialized();
            try { AppPreferences.DebugLoggingEnabled = enabled; } catch { }

            bool opened = false;
            lock (_lock)
            {
                _enabled = enabled;
                if (enabled)
                {
                    if (_logFilePath == null)
                    {
                        OpenLogFileLocked();
                        opened = true;
                    }
                }
                else
                {
                    // Reclaim the space now: leaving the old file on disk would defeat the toggle.
                    try
                    {
                        var path = _logFilePath ?? DefaultLogPath();
                        if (path != null && File.Exists(path)) File.Delete(path);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[DebugLogger] Failed to delete log file: {ex.Message}");
                    }
                    _logFilePath = null;
                    _logFileBytes = 0;
                    _entries.Clear();
                }
            }

            if (opened)
            {
                Log("DebugLogger initialized");
                Log($"Log file location: {LogFilePath ?? "(memory only)"}");
            }
            else
            {
                RaiseEntryAdded();
            }
        }

        public static void Log(string message, LogLevel level = LogLevel.Info)
        {
            EnsureInitialized();
            if (!_enabled) return;

            var entry = new LogEntry
            {
                Timestamp = DateTimeOffset.Now,
                Level     = level,
                Message   = message ?? ""
            };
            lock (_lock)
            {
                if (!_enabled) return;
                _entries.Add(entry);
                if (_entries.Count > MaxEntries)
                    _entries.RemoveAt(0);
                AppendCappedLocked($"[{entry.Timestamp:HH:mm:ss.fff}] [{level}] {entry.Message}\n");
            }
            RaiseEntryAdded();
            System.Diagnostics.Debug.WriteLine($"[{level}] {message}");
        }

        public static void LogSection(string title)
            => Log($"===== {title} =====", LogLevel.Info);

        public static void LogKeyValue(string key, object value)
            => Log($"  {key}: {value ?? "(null)"}", LogLevel.Info);

        public static void LogRequest(string method, string url, string body = null)
        {
            var sb = new StringBuilder();
            sb.Append($"\u2192 {method} {url}");
            if (!string.IsNullOrEmpty(body))
            {
                var truncated = body.Length > 2000 ? body.Substring(0, 2000) + "\u2026" : body;
                sb.AppendLine().Append(truncated);
            }
            Log(sb.ToString(), LogLevel.Request);
        }

        public static void LogResponse(int statusCode, string body = null)
        {
            var sb = new StringBuilder();
            sb.Append($"\u2190 {statusCode}");
            if (!string.IsNullOrEmpty(body))
            {
                var truncated = body.Length > 2000 ? body.Substring(0, 2000) + "\u2026" : body;
                sb.AppendLine().Append(truncated);
            }
            Log(sb.ToString(), statusCode >= 400 ? LogLevel.Error : LogLevel.Response);
        }

        public static void LogError(string message) => Log(message, LogLevel.Error);

        public static void LogError(string tag, string message, Exception ex = null)
        {
            var msg = ex != null ? $"[{tag}] {message}\n{ex}" : $"[{tag}] {message}";
            Log(msg, LogLevel.Error);
        }

        public static void LogPrompt(string label, string prompt)
        {
            if (!IsEnabled) return;
            LogSection(label);
            Log("--- BEGIN PROMPT ---");
            foreach (var line in (prompt ?? "").Split('\n'))
                Log(line);
            Log("--- END PROMPT ---");
        }

        public static void LogApiRequest(string endpoint, string requestBody)
        {
            if (!IsEnabled) return;
            LogSection($"API Request to {endpoint}");
            Log("--- REQUEST BODY ---");
            var lines = (requestBody ?? "").Split('\n');
            for (int i = 0; i < Math.Min(100, lines.Length); i++)
                Log(lines[i]);
            if (lines.Length > 100)
                Log($"... (truncated, {lines.Length - 100} more lines)");
            Log("--- END REQUEST ---");
        }

        /// <summary>
        /// The whole log file as text. While logging is off this explains that,
        /// instead of reporting an initialization failure.
        /// </summary>
        public static string GetLogContents()
        {
            EnsureInitialized();
            if (!_enabled) return "Debug logging is off. Turn it on above to start collecting a log.";
            lock (_lock)
            {
                if (_logFilePath != null)
                {
                    try { return File.ReadAllText(_logFilePath); } catch { }
                }
            }
            return ExportText();
        }

        /// <summary>Clears the in-memory entries and restarts the log file.</summary>
        public static void ClearLog()
        {
            lock (_lock)
            {
                _entries.Clear();
                if (_logFilePath != null)
                {
                    try
                    {
                        var header = $"=== Log Cleared {DateTime.Now:yyyy-MM-dd HH:mm:ss} ===\n\n";
                        File.WriteAllText(_logFilePath, header);
                        _logFileBytes = Encoding.UTF8.GetByteCount(header);
                    }
                    catch { }
                }
            }
            RaiseEntryAdded();
        }

        public static IReadOnlyList<LogEntry> GetEntries()
        {
            lock (_lock) return _entries.ToArray();
        }

        /// <summary>Clears the in-memory entries only; <see cref="ClearLog"/> also restarts the file.</summary>
        public static void Clear()
        {
            lock (_lock) _entries.Clear();
            RaiseEntryAdded();
        }

        public static string ExportText()
        {
            var sb = new StringBuilder();
            lock (_lock)
            {
                foreach (var e in _entries)
                    sb.AppendLine($"[{e.Timestamp:HH:mm:ss.fff}] [{e.Level}] {e.Message}");
            }
            return sb.ToString();
        }

        // ── File handling (call with _lock held) ─────────────────────────────

        private static string Header() =>
            $"=== PocketTavern Debug Log Started {DateTime.Now:yyyy-MM-dd HH:mm:ss} ===\n\n";

        private static string DefaultLogPath()
        {
            try
            {
                var folder = _logFolder;
                if (string.IsNullOrEmpty(folder))
                    folder = Windows.Storage.ApplicationData.Current.LocalFolder.Path;
                return Path.Combine(folder, LogFileName);
            }
            catch { return null; }
        }

        /// <summary>Opens (and truncates) the log file. On failure logging stays memory-only.</summary>
        private static void OpenLogFileLocked()
        {
            try
            {
                var path = DefaultLogPath();
                if (path == null) { _logFilePath = null; return; }
                var header = Header();
                File.WriteAllText(path, header);
                _logFilePath = path;
                _logFileBytes = Encoding.UTF8.GetByteCount(header);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[DebugLogger] Failed to open log file: {ex.Message}");
                _logFilePath = null;
                _logFileBytes = 0;
            }
        }

        /// <summary>Appends one line, restarting the file if it has outgrown <see cref="MaxLogBytes"/>.</summary>
        private static void AppendCappedLocked(string line)
        {
            if (_logFilePath == null) return;
            try
            {
                if (_logFileBytes > MaxLogBytes)
                {
                    var header = Header();
                    File.WriteAllText(_logFilePath, header);
                    _logFileBytes = Encoding.UTF8.GetByteCount(header);
                }
                File.AppendAllText(_logFilePath, line);
                _logFileBytes += Encoding.UTF8.GetByteCount(line);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[DebugLogger] Failed to write to log file: {ex.Message}");
            }
        }

        private static void EnsureInitialized()
        {
            if (_initialized) return;
            Init(null);
        }

        private static void RaiseEntryAdded()
        {
            // A subscriber must never break the code path that happened to log.
            try { EntryAdded?.Invoke(null, EventArgs.Empty); }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[DebugLogger] EntryAdded handler failed: {ex.Message}");
            }
        }
    }

    public class LogEntry
    {
        public DateTimeOffset Timestamp { get; set; }
        public LogLevel       Level     { get; set; }
        public string         Message   { get; set; }
    }

    public enum LogLevel { Info, Request, Response, Error }
}
