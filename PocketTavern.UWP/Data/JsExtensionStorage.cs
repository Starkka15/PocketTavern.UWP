using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Windows.Storage;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PocketTavern.UWP.Models;

namespace PocketTavern.UWP.Data
{
    /// <summary>
    /// Manages JavaScript extension lifecycle: bundled assets, user-installed extensions,
    /// enable/disable state, per-extension settings, and install/uninstall.
    /// Mirrors Android's JsExtensionStorage.
    /// </summary>
    public class JsExtensionStorage
    {
        private readonly string _jsExtDir;
        private readonly string _settingsFile;
        private readonly string _enabledFile;
        private readonly string _charOverridesFile;
        private const long MaxZipEntryBytes = 64L * 1024 * 1024;
        private readonly HttpClient _http = new HttpClient();

        public JsExtensionStorage()
        {
            var local = ApplicationData.Current.LocalFolder.Path;
            _jsExtDir = Path.Combine(local, "js_extensions");
            Directory.CreateDirectory(_jsExtDir);
            _settingsFile = Path.Combine(_jsExtDir, "_settings.json");
            _enabledFile  = Path.Combine(_jsExtDir, "_enabled.json");
            _charOverridesFile = Path.Combine(_jsExtDir, "_char_overrides.json");
        }

        // ── Listing ───────────────────────────────────────────────────────────

        public List<JsExtensionItem> ListExtensions()
        {
            var enabledMap = LoadEnabledMap();
            var result = new List<JsExtensionItem>();
            var seenIds = new HashSet<string>();

            // Bundled extensions from Assets/Extensions/
            var assetExtDir = Path.Combine(Windows.ApplicationModel.Package.Current.InstalledLocation.Path,
                                           "Assets", "Extensions");
            if (Directory.Exists(assetExtDir))
            {
                foreach (var dir in Directory.GetDirectories(assetExtDir))
                {
                    var id = Path.GetFileName(dir);
                    if (id == null) continue;
                    var indexJs = Path.Combine(dir, "index.js");
                    if (!File.Exists(indexJs)) continue;
                    var manifest = LoadManifest(dir);
                    seenIds.Add(id);
                    result.Add(new JsExtensionItem
                    {
                        Id          = id,
                        Name        = manifest.Value<string>("name") ?? id,
                        Version     = manifest.Value<string>("version") ?? "1.0.0",
                        Description = manifest.Value<string>("description") ?? "",
                        Author      = manifest.Value<string>("author") ?? "",
                        SourceUrl   = "",
                        Enabled     = enabledMap.TryGetValue(id, out var en) ? en : true,
                        Bundled     = true
                    });
                }
            }

            // User-installed extensions from LocalFolder
            foreach (var dir in Directory.GetDirectories(_jsExtDir))
            {
                var id = Path.GetFileName(dir);
                if (id == null || id.StartsWith("_") || seenIds.Contains(id)) continue;
                var indexJs = Path.Combine(dir, "index.js");
                if (!File.Exists(indexJs)) continue;
                var manifest = LoadManifest(dir);
                result.Add(new JsExtensionItem
                {
                    Id          = id,
                    Name        = manifest.Value<string>("name") ?? id,
                    Version     = manifest.Value<string>("version") ?? "1.0.0",
                    Description = manifest.Value<string>("description") ?? "",
                    Author      = manifest.Value<string>("author") ?? "",
                    SourceUrl   = manifest.Value<string>("sourceUrl") ?? "",
                    Enabled     = enabledMap.TryGetValue(id, out var en) ? en : true,
                    Bundled     = false
                });
            }

            result.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        // ── Install from URL ──────────────────────────────────────────────────

        public async Task<JsExtensionItem> InstallFromUrlAsync(string url)
        {
            var scriptUrl = url.TrimEnd('/').EndsWith(".js", StringComparison.OrdinalIgnoreCase)
                ? url.Trim()
                : url.TrimEnd('/') + "/index.js";
            var baseUrl = scriptUrl.EndsWith("/index.js")
                ? scriptUrl.Substring(0, scriptUrl.Length - "/index.js".Length)
                : scriptUrl.Substring(0, scriptUrl.LastIndexOf('/'));

            // Try manifest.json
            JObject manifest = null;
            try
            {
                var manifestText = await _http.GetStringAsync(baseUrl + "/manifest.json");
                manifest = JObject.Parse(manifestText);
            }
            catch { /* optional */ }

            var id = (manifest?.Value<string>("id")
                ?? baseUrl.Split('/').Last()
                          .ToLowerInvariant()
                          .Replace(' ', '_'))
                .If(s => !string.IsNullOrWhiteSpace(s), s => s, _ => $"ext_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}");

            id = SanitizeExtensionId(id);
            var scriptText = await _http.GetStringAsync(scriptUrl);
            var extDir = Directory.CreateDirectory(Path.Combine(_jsExtDir, SanitizeExtensionId(id))).FullName;

            File.WriteAllText(Path.Combine(extDir, "index.js"), scriptText);
            var name = manifest?.Value<string>("display_name") ?? manifest?.Value<string>("name") ?? id;
            WriteManifest(extDir, id, name, manifest, baseUrl);

            return new JsExtensionItem
            {
                Id = id, Name = name,
                Version     = manifest?.Value<string>("version") ?? "1.0.0",
                Description = manifest?.Value<string>("description") ?? "",
                Author      = manifest?.Value<string>("author") ?? "",
                SourceUrl   = baseUrl,
                Enabled     = true,
                Bundled     = false
            };
        }

        // ── Install from file (.js or .zip) ───────────────────────────────────

        public async Task<JsExtensionItem> InstallFromFileAsync(Windows.Storage.StorageFile file)
        {
            var name = file.Name;
            if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                return await InstallFromZipAsync(file);
            return await InstallFromJsFileAsync(file);
        }

        private async Task<JsExtensionItem> InstallFromJsFileAsync(Windows.Storage.StorageFile file)
        {
            var scriptText = await FileIO.ReadTextAsync(file);
            var baseName = Path.GetFileNameWithoutExtension(file.Name)
                .ToLowerInvariant().Replace(' ', '_').If(
                    s => !string.IsNullOrWhiteSpace(s), s => s, _ => $"ext_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}");

            var extDir = Directory.CreateDirectory(Path.Combine(_jsExtDir, baseName)).FullName;
            File.WriteAllText(Path.Combine(extDir, "index.js"), scriptText);
            WriteManifest(extDir, baseName, baseName, null, "");

            return new JsExtensionItem { Id = baseName, Name = baseName, Version = "1.0.0",
                Description = "Imported from file", Enabled = true };
        }

        private async Task<JsExtensionItem> InstallFromZipAsync(Windows.Storage.StorageFile file)
        {
            var entries = new Dictionary<string, byte[]>();
            using (var stream = await file.OpenStreamForReadAsync())
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                foreach (var entry in zip.Entries)
                {
                    if (entry.Length == 0) continue;
                    if (entry.Length > MaxZipEntryBytes)
                        throw new InvalidDataException("Zip entry too large: " + entry.FullName);
                    using (var ms = new MemoryStream())
                    using (var es = entry.Open())
                    {
                        await es.CopyToAsync(ms);
                        entries[entry.FullName.Replace('\\', '/')] = ms.ToArray();
                    }
                }
            }

            // Find index.js — root or inside single top-level folder
            var indexPath = entries.Keys.FirstOrDefault(k => k == "index.js")
                         ?? entries.Keys.FirstOrDefault(k => k.EndsWith("/index.js") && k.Count(c => c == '/') == 1);
            if (indexPath == null) throw new InvalidOperationException("Zip must contain index.js");

            var prefix = indexPath == "index.js" ? "" : indexPath.Substring(0, indexPath.Length - "index.js".Length);
            var manifestPath = prefix + "manifest.json";
            JObject manifest = null;
            if (entries.TryGetValue(manifestPath, out var manifestBytes))
            {
                try { manifest = JObject.Parse(System.Text.Encoding.UTF8.GetString(manifestBytes)); }
                catch { /* ignore */ }
            }

            var id = (manifest?.Value<string>("id")
                ?? prefix.TrimEnd('/').Split('/').Last().ToLowerInvariant().Replace(' ', '_'))
                .If(s => !string.IsNullOrWhiteSpace(s), s => s, _ => $"ext_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}");

            id = SanitizeExtensionId(id);
            var extDir = Directory.CreateDirectory(Path.Combine(_jsExtDir, SanitizeExtensionId(id))).FullName;
            foreach (var kv in entries)
            {
                if (!kv.Key.StartsWith(prefix)) continue;
                var relPath = kv.Key.Substring(prefix.Length).TrimStart('/');
                if (string.IsNullOrEmpty(relPath)) continue;
                // Never let an archive write outside its own extension folder
                if (relPath.Split('/').Any(part => part == ".." || part.Contains(":"))) continue;
                var outPath = Path.Combine(extDir, relPath.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(outPath));
                File.WriteAllBytes(outPath, kv.Value);
            }

            var name = manifest?.Value<string>("display_name") ?? manifest?.Value<string>("name") ?? id;
            WriteManifest(extDir, id, name, manifest, "");

            return new JsExtensionItem
            {
                Id = id, Name = name,
                Version     = manifest?.Value<string>("version") ?? "1.0.0",
                Description = manifest?.Value<string>("description") ?? "",
                Author      = manifest?.Value<string>("author") ?? "",
                Enabled     = true
            };
        }

        // ── Uninstall / Enable ────────────────────────────────────────────────

        public void Uninstall(string id)
        {
            var dir = Path.Combine(_jsExtDir, id);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            var map = LoadEnabledMap();
            map.Remove(id);
            SaveEnabledMap(map);
        }

        public void SetEnabled(string id, bool enabled)
        {
            var map = LoadEnabledMap();
            map[id] = enabled;
            SaveEnabledMap(map);
        }

        // ── Settings ──────────────────────────────────────────────────────────

        /// <summary>The raw settings blob of every extension ({ extId: { key: value } }), as JSON.</summary>
        public string LoadAllSettingsJson()
        {
            try { return File.Exists(_settingsFile) ? File.ReadAllText(_settingsFile) : "{}"; }
            catch { return "{}"; }
        }

        /// <summary>Persists the blob PT.saveSettings() sends. Ignored unless it is a JSON object.</summary>
        public void SaveAllSettingsJson(string settingsJson)
        {
            if (string.IsNullOrWhiteSpace(settingsJson)) return;
            try
            {
                if (!(JToken.Parse(settingsJson) is JObject)) return;
                File.WriteAllText(_settingsFile, settingsJson);
            }
            catch { /* not JSON — keep the old file */ }
        }

        /// <summary>
        /// The primitive (string / number / boolean) settings of one extension, for the settings UI.
        /// Nested objects and arrays are left out, exactly as on Android.
        /// </summary>
        public Dictionary<string, object> GetExtensionSettings(string extensionId)
        {
            var result = new Dictionary<string, object>();
            try
            {
                var root = LoadSettingsRoot();
                if (!(root[extensionId] is JObject ext)) return result;
                foreach (var prop in ext.Properties())
                {
                    switch (prop.Value.Type)
                    {
                        case JTokenType.Boolean: result[prop.Name] = prop.Value.Value<bool>(); break;
                        case JTokenType.Integer: result[prop.Name] = prop.Value.Value<long>(); break;
                        case JTokenType.Float:   result[prop.Name] = prop.Value.Value<double>(); break;
                        case JTokenType.String:  result[prop.Name] = prop.Value.Value<string>() ?? ""; break;
                    }
                }
            }
            catch { }
            return result;
        }

        /// <summary>Updates one setting in place, leaving every other key (including nested objects) untouched.</summary>
        public void UpdateExtensionSetting(string extensionId, string key, object value)
        {
            var root = LoadSettingsRoot();
            if (!(root[extensionId] is JObject ext))
            {
                ext = new JObject();
                root[extensionId] = ext;
            }
            ext[key] = value == null ? JValue.CreateNull() : JToken.FromObject(value);
            File.WriteAllText(_settingsFile, root.ToString(Formatting.None));
        }

        private JObject LoadSettingsRoot()
        {
            try
            {
                return JsonConvert.DeserializeObject<JObject>(LoadAllSettingsJson(),
                           new JsonSerializerSettings { DateParseHandling = DateParseHandling.None })
                       ?? new JObject();
            }
            catch { return new JObject(); }
        }

        // ── Per-character overrides ───────────────────────────────────────────

        /// <summary>extensionId → enabled, for the overrides set on one character.</summary>
        public Dictionary<string, bool> GetCharacterOverrides(string characterFile)
        {
            var result = new Dictionary<string, bool>();
            if (string.IsNullOrEmpty(characterFile)) return result;
            try
            {
                if (LoadCharOverrides()[characterFile] is JObject obj)
                    foreach (var prop in obj.Properties())
                        if (prop.Value.Type == JTokenType.Boolean)
                            result[prop.Name] = prop.Value.Value<bool>();
            }
            catch { }
            return result;
        }

        /// <summary>Sets (or with null, removes) a per-character override for one extension.</summary>
        public void SetCharacterExtensionEnabled(string characterFile, string extensionId, bool? enabled)
        {
            if (string.IsNullOrEmpty(characterFile) || string.IsNullOrEmpty(extensionId)) return;
            var all = LoadCharOverrides();
            var obj = all[characterFile] as JObject ?? new JObject();
            if (enabled.HasValue) obj[extensionId] = enabled.Value;
            else obj.Remove(extensionId);

            if (obj.Count == 0) all.Remove(characterFile);
            else all[characterFile] = obj;

            try { File.WriteAllText(_charOverridesFile, all.ToString(Formatting.None)); }
            catch { }
        }

        /// <summary>Ids of the extensions that are off for this character (global switch + overrides).</summary>
        public List<string> GetDisabledExtensionsForCharacter(string characterFile)
        {
            var overrides = GetCharacterOverrides(characterFile);
            var result = new List<string>();
            foreach (var ext in ListExtensions())
            {
                var enabled = overrides.TryGetValue(ext.Id, out var o) ? o : ext.Enabled;
                if (!enabled) result.Add(ext.Id);
            }
            return result;
        }

        private JObject LoadCharOverrides()
        {
            try
            {
                return File.Exists(_charOverridesFile)
                    ? JObject.Parse(File.ReadAllText(_charOverridesFile))
                    : new JObject();
            }
            catch { return new JObject(); }
        }

        // ── Script access (for JS sandbox) ───────────────────────────────────

        public string GetPtApiScript()
        {
            var path = Path.Combine(
                Windows.ApplicationModel.Package.Current.InstalledLocation.Path,
                "Assets", "Extensions", "pt_api.js");
            return File.Exists(path) ? File.ReadAllText(path) : "";
        }

        /// <summary>Folder that holds an extension's files (package assets for bundled ones).</summary>
        /// <summary>An extension id is used as a folder name: keep it to one safe path segment.</summary>
        private static string SanitizeExtensionId(string id)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var c in id ?? "")
                sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.' ? c : '_');
            var clean = sb.ToString().Trim('.');
            if (clean.Length == 0 || clean.StartsWith("_")) clean = "ext" + clean;
            return clean;
        }

        public string GetExtensionDir(JsExtensionItem ext)
        {
            return ext.Bundled
                ? Path.Combine(Windows.ApplicationModel.Package.Current.InstalledLocation.Path,
                               "Assets", "Extensions", ext.Id)
                : Path.Combine(_jsExtDir, ext.Id);
        }

        public string GetExtensionScript(JsExtensionItem ext)
        {
            if (ext.Bundled)
            {
                var path = Path.Combine(
                    Windows.ApplicationModel.Package.Current.InstalledLocation.Path,
                    "Assets", "Extensions", ext.Id, "index.js");
                return File.Exists(path) ? File.ReadAllText(path) : "";
            }
            var userPath = Path.Combine(_jsExtDir, ext.Id, "index.js");
            return File.Exists(userPath) ? File.ReadAllText(userPath) : "";
        }

        // ── Private helpers ───────────────────────────────────────────────────

        private Dictionary<string, bool> LoadEnabledMap()
        {
            if (!File.Exists(_enabledFile)) return new Dictionary<string, bool>();
            try
            {
                var map = JsonConvert.DeserializeObject<Dictionary<string, bool>>(File.ReadAllText(_enabledFile))
                          ?? new Dictionary<string, bool>();
                // The bundled Scene Painter used to ship as "pt_scene_painter"; it now uses the Android id.
                if (map.TryGetValue("pt_scene_painter", out var legacy) && !map.ContainsKey("pt-scene-painter"))
                    map["pt-scene-painter"] = legacy;
                return map;
            }
            catch { return new Dictionary<string, bool>(); }
        }

        private void SaveEnabledMap(Dictionary<string, bool> map)
            => File.WriteAllText(_enabledFile, JsonConvert.SerializeObject(map));

        private JObject LoadManifest(string dir)
        {
            var f = Path.Combine(dir, "manifest.json");
            if (!File.Exists(f)) return new JObject();
            try { return JObject.Parse(File.ReadAllText(f)); }
            catch { return new JObject(); }
        }

        private void WriteManifest(string extDir, string id, string name, JObject source, string sourceUrl)
        {
            var obj = new JObject
            {
                ["id"]          = id,
                ["name"]        = name,
                ["version"]     = source?.Value<string>("version") ?? "1.0.0",
                ["description"] = source?.Value<string>("description") ?? "",
                ["author"]      = source?.Value<string>("author") ?? "",
                ["sourceUrl"]   = sourceUrl
            };
            File.WriteAllText(Path.Combine(extDir, "manifest.json"), obj.ToString());
        }
    }

    // Small helper — equivalent of Kotlin's takeIf/let
    internal static class StringExtensions
    {
        public static TResult If<T, TResult>(this T value, Func<T, bool> condition,
            Func<T, TResult> thenFn, Func<T, TResult> elseFn)
            => condition(value) ? thenFn(value) : elseFn(value);
    }
}
