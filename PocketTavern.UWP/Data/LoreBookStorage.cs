using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.Storage;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PocketTavern.UWP.Models;
using PocketTavern.UWP.Services;

namespace PocketTavern.UWP.Data
{
    /// <summary>
    /// Stores world info / lorebooks as ST-compatible JSON files in LocalFolder\worlds\.
    /// Mirrors Android LoreBookStorage.
    /// </summary>
    public class LoreBookStorage
    {
        private readonly string _worldsDir;

        public LoreBookStorage()
        {
            _worldsDir = Path.Combine(ApplicationData.Current.LocalFolder.Path, "worlds");
            Directory.CreateDirectory(_worldsDir);
        }

        /// <summary>List all lorebook names (filenames without extension).</summary>
        public Task<List<string>> ListLorebooksAsync()
        {
            var names = Directory.GetFiles(_worldsDir, "*.json")
                .Select(f => Path.GetFileNameWithoutExtension(f))
                .OrderBy(n => n)
                .ToList();
            return Task.FromResult(names);
        }

        /// <summary>
        /// Load a lorebook and return its entries. Accepts both wild formats:
        /// - ST world info: "entries" is an OBJECT keyed by uid
        /// - V2 character-book export: "entries" is an ARRAY (chub/agnai/card tools)
        /// </summary>
        public async Task<List<WorldInfoEntry>> LoadLorebookAsync(string name)
        {
            if (string.IsNullOrEmpty(name)) return new List<WorldInfoEntry>();
            var path = Path.Combine(_worldsDir, name + ".json");
            try
            {
                var text = await IoTask.Run(() => File.Exists(path) ? File.ReadAllText(path) : null);
                if (text == null) return new List<WorldInfoEntry>();
                return ParseLorebookJson(text, name);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("LoreBookStorage", $"Failed to load {name}", ex);
                return new List<WorldInfoEntry>();
            }
        }

        /// <summary>Parse lorebook JSON text in either wild format. Throws when it is not a JSON object.</summary>
        public static List<WorldInfoEntry> ParseLorebookJson(string text, string nameForLog = "")
        {
            var result = new List<WorldInfoEntry>();
            var root = JObject.Parse(text);
            var entriesEl = root["entries"];

            if (entriesEl is JObject map)
            {
                foreach (var prop in map.Properties())
                {
                    if (!(prop.Value is JObject)) continue;
                    WorldInfoFileEntry e;
                    try { e = prop.Value.ToObject<WorldInfoFileEntry>(); }
                    catch { continue; }
                    if (e == null) continue;
                    result.Add(new WorldInfoEntry
                    {
                        Uid = e.Uid.ToString(),
                        Keys = e.Key ?? new List<string>(),
                        SecondaryKeys = e.KeySecondary ?? new List<string>(),
                        Content = e.Content ?? "",
                        Comment = e.Comment ?? "",
                        Constant = e.Constant,
                        Selective = e.Selective,
                        Order = e.Order,
                        Position = e.Position,
                        Depth = e.Depth,
                        Probability = e.Probability,
                        Enabled = e.Enabled,
                        Group = e.Group ?? "",
                        ScanDepth = e.ScanDepth,
                        CaseSensitive = e.CaseSensitive,
                        MatchWholeWords = e.MatchWholeWords
                    });
                }
            }
            else if (entriesEl is JArray arr)
            {
                int idx = 0;
                foreach (var el in arr)
                {
                    var i = idx++;
                    if (!(el is JObject)) continue;
                    BookArrayEntry e;
                    try { e = el.ToObject<BookArrayEntry>(); }
                    catch { continue; }
                    if (e == null) continue;
                    result.Add(new WorldInfoEntry
                    {
                        Uid = (e.Id ?? i).ToString(),
                        Keys = e.Keys ?? new List<string>(),
                        SecondaryKeys = e.SecondaryKeys ?? new List<string>(),
                        Content = e.Content ?? "",
                        Comment = string.IsNullOrWhiteSpace(e.Comment) ? (e.Name ?? "") : e.Comment,
                        Constant = e.Constant,
                        Selective = e.Selective,
                        Order = e.InsertionOrder,
                        Position = e.Position == "after_char" ? 1 : 0,
                        Depth = 4,
                        Probability = e.Probability,
                        Enabled = e.Enabled,
                        ScanDepth = e.ScanDepth,
                        CaseSensitive = e.CaseSensitive
                    });
                }
            }
            else
            {
                DebugLogger.Log("LoreBookStorage: " + nameForLog + " has no usable entries field");
            }
            return result;
        }

        /// <summary>Save a lorebook from a WorldInfoEntry list.</summary>
        public async Task SaveLorebookAsync(string name, List<WorldInfoEntry> entries)
        {
            var fileEntries = new Dictionary<string, WorldInfoFileEntry>();
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                fileEntries[i.ToString()] = new WorldInfoFileEntry
                {
                    Uid = int.TryParse(e.Uid, out var uid) ? uid : i,
                    Key = e.Keys,
                    KeySecondary = e.SecondaryKeys,
                    Comment = e.Comment,
                    Content = e.Content,
                    Constant = e.Constant,
                    Selective = e.Selective,
                    Order = e.Order,
                    Position = e.Position,
                    Depth = e.Depth,
                    Probability = e.Probability,
                    Enabled = e.Enabled,
                    Group = e.Group,
                    ScanDepth = e.ScanDepth,
                    CaseSensitive = e.CaseSensitive,
                    MatchWholeWords = e.MatchWholeWords
                };
            }

            var wif = new WorldInfoFile { Name = name, Entries = fileEntries };
            var json = JsonConvert.SerializeObject(wif, Formatting.None);
            var path = Path.Combine(_worldsDir, name + ".json");
            await IoTask.Run(() => File.WriteAllText(path, json));
        }

        /// <summary>
        /// Delete a lorebook by name. The attachment lives on the character, not in the
        /// lorebook file, so every character that pointed at this lorebook is detached too —
        /// otherwise the link outlives the file it points at.
        /// </summary>
        public async Task DeleteLorebookAsync(string name)
        {
            if (string.IsNullOrEmpty(name)) return;
            var path = Path.Combine(_worldsDir, name + ".json");
            await IoTask.Run(() => { if (File.Exists(path)) File.Delete(path); });
            try
            {
                if (App.Characters != null)
                    await App.Characters.ClearAttachedWorldInfoAsync(name);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("LoreBookStorage", "Failed to clear character links for " + name, ex);
            }
        }

        /// <summary>
        /// Save raw JSON bytes as a lorebook file under exactly this name, replacing any
        /// lorebook already there. Importers should use <see cref="ImportLorebookJsonAsync"/>.
        /// </summary>
        public Task SaveRawLorebookAsync(string name, byte[] bytes)
        {
            var path = Path.Combine(_worldsDir, name + ".json");
            return IoTask.Run(() => File.WriteAllBytes(path, bytes));
        }

        /// <summary>Whether a lorebook with this name already exists (case-insensitive).</summary>
        public async Task<bool> LorebookExistsAsync(string name)
        {
            var names = await ListLorebooksAsync();
            return names.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// A name that is safe to use as a file name and does not collide with an existing
        /// lorebook: "Name", then "Name (2)", "Name (3)", ... Importing must never overwrite.
        /// </summary>
        public async Task<string> UniqueLorebookNameAsync(string baseName)
        {
            var clean = SanitizeLorebookName(baseName);
            if (string.IsNullOrWhiteSpace(clean)) clean = "Lorebook";
            var taken = new HashSet<string>(await ListLorebooksAsync(), StringComparer.OrdinalIgnoreCase);
            if (!taken.Contains(clean)) return clean;
            int n = 2;
            while (taken.Contains(clean + " (" + n + ")")) n++;
            return clean + " (" + n + ")";
        }

        /// <summary>
        /// Import a lorebook file as a NEW lorebook. Never overwrites: if the name is taken,
        /// the import gets "Name (2)" etc. Returns the name it was saved under.
        /// Rejects files that are not a JSON object, so a stray file cannot become a lorebook.
        /// </summary>
        public async Task<string> ImportLorebookJsonAsync(string name, byte[] bytes)
        {
            try
            {
                var text = System.Text.Encoding.UTF8.GetString(bytes ?? new byte[0]);
                if (text.Length > 0 && text[0] == '\uFEFF') text = text.Substring(1);
                JObject.Parse(text);
            }
            catch (Exception)
            {
                throw new ArgumentException("This file is not a lorebook (JSON) file.");
            }
            var finalName = await UniqueLorebookNameAsync(name);
            await SaveRawLorebookAsync(finalName, bytes);
            return finalName;
        }

        /// <summary>Create a new, empty lorebook. Fails if one with the same name exists. Returns the saved name.</summary>
        public async Task<string> CreateLorebookAsync(string name)
        {
            var clean = SanitizeLorebookName(name);
            if (string.IsNullOrWhiteSpace(clean))
                throw new ArgumentException("Enter a name for the lorebook.");
            if (await LorebookExistsAsync(clean))
                throw new ArgumentException("A lorebook named \"" + clean + "\" already exists.");
            await SaveLorebookAsync(clean, new List<WorldInfoEntry>());
            return clean;
        }

        /// <summary>Strip characters that are not allowed in file names, and surrounding whitespace/dots.</summary>
        public static string SanitizeLorebookName(string name)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var c in name ?? "")
            {
                bool bad = c == '\\' || c == '/' || c == ':' || c == '*' || c == '?' || c == '"'
                           || c == '<' || c == '>' || c == '|' || char.IsControl(c);
                sb.Append(bad ? '_' : c);
            }
            var s = sb.ToString().Trim().Trim('.');
            if (s.Length > 100) s = s.Substring(0, 100);
            return s.Trim().TrimEnd('.');
        }

        // ── ST-compatible JSON schema ─────────────────────────────────────────────

        private class WorldInfoFile
        {
            [JsonProperty("name")]
            public string Name { get; set; } = "";

            [JsonProperty("description")]
            public string Description { get; set; } = "";

            [JsonProperty("entries")]
            public Dictionary<string, WorldInfoFileEntry> Entries { get; set; } = new Dictionary<string, WorldInfoFileEntry>();
        }

        /// <summary>
        /// V2 character-book style lorebook entry — used when a lorebook file's "entries"
        /// is a JSON ARRAY (chub/agnai/card-book exports) instead of ST's object-map.
        /// </summary>
        private class BookArrayEntry
        {
            [JsonProperty("id")] public int? Id { get; set; }
            [JsonProperty("keys")] public List<string> Keys { get; set; } = new List<string>();
            [JsonProperty("secondary_keys")] public List<string> SecondaryKeys { get; set; } = new List<string>();
            [JsonProperty("comment")] public string Comment { get; set; } = "";
            [JsonProperty("name")] public string Name { get; set; } = "";
            [JsonProperty("content")] public string Content { get; set; } = "";
            [JsonProperty("constant")] public bool Constant { get; set; } = false;
            [JsonProperty("selective")] public bool Selective { get; set; } = false;
            [JsonProperty("insertion_order")] public int InsertionOrder { get; set; } = 100;
            [JsonProperty("enabled")] public bool Enabled { get; set; } = true;
            [JsonProperty("position")]
            [JsonConverter(typeof(BookPositionConverter))]
            public string Position { get; set; } = "";
            [JsonProperty("probability")] public int Probability { get; set; } = 100;
            [JsonProperty("scan_depth")] public int? ScanDepth { get; set; }
            [JsonProperty("case_sensitive")] public bool CaseSensitive { get; set; } = false;
        }

        private class WorldInfoFileEntry
        {
            [JsonProperty("uid")]
            public int Uid { get; set; } = 0;

            [JsonProperty("key")]
            public List<string> Key { get; set; } = new List<string>();

            [JsonProperty("keysecondary")]
            public List<string> KeySecondary { get; set; } = new List<string>();

            [JsonProperty("comment")]
            public string Comment { get; set; } = "";

            [JsonProperty("content")]
            public string Content { get; set; } = "";

            [JsonProperty("constant")]
            public bool Constant { get; set; } = false;

            [JsonProperty("selective")]
            public bool Selective { get; set; } = false;

            [JsonProperty("order")]
            public int Order { get; set; } = 100;

            [JsonProperty("position")]
            public int Position { get; set; } = 0;

            [JsonProperty("depth")]
            public int Depth { get; set; } = 4;

            [JsonProperty("probability")]
            public int Probability { get; set; } = 100;

            [JsonProperty("enabled")]
            public bool Enabled { get; set; } = true;

            [JsonProperty("group")]
            public string Group { get; set; } = "";

            [JsonProperty("scan_depth")]
            public int? ScanDepth { get; set; }

            [JsonProperty("case_sensitive")]
            public bool CaseSensitive { get; set; } = false;

            [JsonProperty("match_whole_words")]
            public bool MatchWholeWords { get; set; } = false;
        }
    }
}
