using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.Storage;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PocketTavern.UWP.Models;

namespace PocketTavern.UWP.Data
{
    /// <summary>
    /// Stores OAI presets, TextGen presets, instruct/context/sysprompt templates as JSON files.
    /// Layout mirrors SillyTavern's preset folder structure.
    /// </summary>
    public class PresetStorage
    {
        private readonly string _oaiPresetsDir;
        private readonly string _textgenPresetsDir;
        private readonly string _instructDir;
        private readonly string _contextDir;
        private readonly string _syspromptDir;

        public PresetStorage()
        {
            var local = ApplicationData.Current.LocalFolder.Path;
            _oaiPresetsDir   = Path.Combine(local, "presets", "oai");
            _textgenPresetsDir = Path.Combine(local, "presets", "textgen");
            _instructDir     = Path.Combine(local, "presets", "instruct");
            _contextDir      = Path.Combine(local, "presets", "context");
            _syspromptDir    = Path.Combine(local, "presets", "sysprompt");
            foreach (var dir in new[] { _oaiPresetsDir, _textgenPresetsDir, _instructDir, _contextDir, _syspromptDir })
                Directory.CreateDirectory(dir);
        }

        // ── OAI Presets ──────────────────────────────────────────────────────────

        public async Task<List<OaiPreset>> GetAllOaiPresetsAsync()
            => await LoadAllAsync<OaiPreset>(_oaiPresetsDir);

        public async Task<OaiPreset> GetOaiPresetAsync(string name)
            => await LoadAsync<OaiPreset>(_oaiPresetsDir, name);

        public async Task SaveOaiPresetAsync(OaiPreset preset)
            => await SaveAsync(_oaiPresetsDir, preset.Name, preset);

        public async Task DeleteOaiPresetAsync(string name)
            => await DeleteAsync(_oaiPresetsDir, name);

        // ── TextGen Presets ──────────────────────────────────────────────────────

        public async Task<List<TextGenPreset>> GetAllTextGenPresetsAsync()
            => await LoadAllAsync<TextGenPreset>(_textgenPresetsDir);

        public async Task<TextGenPreset> GetTextGenPresetAsync(string name)
            => await LoadAsync<TextGenPreset>(_textgenPresetsDir, name);

        public async Task SaveTextGenPresetAsync(TextGenPreset preset)
            => await SaveAsync(_textgenPresetsDir, preset.Name, preset);

        public async Task DeleteTextGenPresetAsync(string name)
            => await DeleteAsync(_textgenPresetsDir, name);

        // ── Active preset resolution (what generation should use) ────────────────

        /// <summary>
        /// The selected OAI preset, falling back to the first one on disk when nothing is selected
        /// (or the selection points at a preset that no longer exists). The fallback is persisted so
        /// the request path and the settings screen agree on which preset is actually in use.
        /// Returns null only when there are no OAI presets at all.
        /// </summary>
        public async Task<OaiPreset> GetActiveOaiPresetAsync()
        {
            var selectedName = App.Settings.GetSelectedOaiPreset();
            if (!string.IsNullOrWhiteSpace(selectedName))
            {
                var selected = await GetOaiPresetAsync(selectedName);
                if (selected != null)
                {
                    if (string.IsNullOrEmpty(selected.Name)) selected.Name = selectedName;
                    return selected;
                }
            }

            string fallbackName = null;
            try
            {
                var files = Directory.GetFiles(_oaiPresetsDir, "*.json");
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                if (files.Length > 0) fallbackName = Path.GetFileNameWithoutExtension(files[0]);
            }
            catch { }
            if (fallbackName == null) return null;

            var fallback = await GetOaiPresetAsync(fallbackName);
            if (fallback == null) return null;
            if (string.IsNullOrEmpty(fallback.Name)) fallback.Name = fallbackName;
            App.Settings.SetSelectedOaiPreset(fallbackName);
            return fallback;
        }

        /// <summary>The selected TextGen preset, or null when none is selected or it no longer exists.</summary>
        public async Task<TextGenPreset> GetActiveTextGenPresetAsync()
        {
            var name = App.Settings.GetSelectedTextGenPreset();
            if (string.IsNullOrWhiteSpace(name)) return null;
            var preset = await GetTextGenPresetAsync(name);
            if (preset != null && string.IsNullOrEmpty(preset.Name)) preset.Name = name;
            return preset;
        }

        // ── Instruct Templates ───────────────────────────────────────────────────

        public async Task<List<InstructTemplate>> GetAllInstructTemplatesAsync()
            => await LoadAllAsync<InstructTemplate>(_instructDir);

        public async Task<InstructTemplate> GetInstructTemplateAsync(string name)
            => await LoadAsync<InstructTemplate>(_instructDir, name);

        public async Task SaveInstructTemplateAsync(InstructTemplate t)
            => await SaveAsync(_instructDir, t.Name, t);

        // ── Context Templates ────────────────────────────────────────────────────

        public async Task<List<ContextTemplate>> GetAllContextTemplatesAsync()
            => await LoadAllAsync<ContextTemplate>(_contextDir);

        public async Task<ContextTemplate> GetContextTemplateAsync(string name)
            => await LoadAsync<ContextTemplate>(_contextDir, name);

        // ── System Prompt Presets ────────────────────────────────────────────────

        public async Task<List<SystemPromptPreset>> GetAllSyspromptPresetsAsync()
            => await LoadAllAsync<SystemPromptPreset>(_syspromptDir);

        public async Task<SystemPromptPreset> GetSyspromptPresetAsync(string name)
            => await LoadAsync<SystemPromptPreset>(_syspromptDir, name);

        // ── Seeder: copy bundled Assets\Presets to local storage on first launch ──

        public async Task SeedBundledPresetsAsync()
        {
            string[] assetPaths = { @"Assets\Presets\instruct", @"Assets\Presets\context", @"Assets\Presets\textgen", @"Assets\Presets\oai", @"Assets\Presets\sysprompt" };
            string[] localDirs  = { _instructDir, _contextDir, _textgenPresetsDir, _oaiPresetsDir, _syspromptDir };

            for (int i = 0; i < assetPaths.Length; i++)
            {
                try
                {
                    string assetRelPath = assetPaths[i];
                    string localDir = localDirs[i];
                    var assetFolder = await Package.Current.InstalledLocation.GetFolderAsync(assetRelPath);
                    var localFolder = await StorageFolder.GetFolderFromPathAsync(localDir);
                    var files = await assetFolder.GetFilesAsync();

                    foreach (var file in files)
                    {
                        try
                        {
                            var destPath = Path.Combine(localDir, file.Name);
                            if (!File.Exists(destPath))
                                await file.CopyAsync(localFolder, file.Name, NameCollisionOption.FailIfExists);
                        }
                        catch { /* skip file if copy fails */ }
                    }
                }
                catch { continue; }
            }
        }

        // ── Import from file ─────────────────────────────────────────────────────

        /// <summary>Name the last imported chat completion or TextGen preset was saved under (null if none).</summary>
        public string LastImportedName { get; private set; }

        /// <summary>
        /// Imports a preset JSON file (OAI, TextGen, Instruct, Context, or SysPrompt)
        /// by auto-detecting its type from JSON fields and saving to the correct directory.
        /// </summary>
        public async Task<string> ImportPresetFromFileAsync(StorageFile file)
        {
            LastImportedName = null;
            var json = await FileIO.ReadTextAsync(file);
            if (string.IsNullOrWhiteSpace(json)) return null;

            JObject obj;
            try { obj = JObject.Parse(json); }
            catch (JsonException) { return null; }

            // SillyTavern chat completion preset ("prompts" array + ST-shaped "prompt_order")
            if (IsStOaiPreset(obj))
            {
                var stName = Path.GetFileNameWithoutExtension(file.Name);
                foreach (var c in Path.GetInvalidFileNameChars()) stName = stName.Replace(c.ToString(), "");
                if (string.IsNullOrWhiteSpace(stName)) stName = "Imported";
                await ImportStOaiPresetAsync(stName, json);
                LastImportedName = stName;
                return "oai";
            }

            // Detect type by checking for discriminating fields
            if (obj["temperature"] != null && obj["prompt_order"] != null)
            {
                var preset = JsonConvert.DeserializeObject<OaiPreset>(json);
                if (preset == null) return null;
                Normalize(preset, json, Path.GetFileNameWithoutExtension(file.Name));
                if (string.IsNullOrWhiteSpace(preset.Name))
                    preset.Name = Path.GetFileNameWithoutExtension(file.Name);
                await SaveOaiPresetAsync(preset);
                LastImportedName = preset.Name;
                return "oai";
            }

            if (obj["truncation_length"] != null || obj["rep_pen"] != null || obj["temp"] != null)
            {
                var preset = JsonConvert.DeserializeObject<TextGenPreset>(json);
                if (preset == null) return null;
                Normalize(preset, json, Path.GetFileNameWithoutExtension(file.Name));
                if (string.IsNullOrWhiteSpace(preset.Name))
                    preset.Name = Path.GetFileNameWithoutExtension(file.Name);
                await SaveTextGenPresetAsync(preset);
                LastImportedName = preset.Name;
                return "textgen";
            }

            if (obj["input_sequence"] != null)
            {
                var template = JsonConvert.DeserializeObject<InstructTemplate>(json);
                if (template == null) return null;
                if (string.IsNullOrWhiteSpace(template.Name))
                    template.Name = Path.GetFileNameWithoutExtension(file.Name);
                await SaveInstructTemplateAsync(template);
                return "instruct";
            }

            if (obj["story_string"] != null)
            {
                var template = JsonConvert.DeserializeObject<ContextTemplate>(json);
                if (template == null) return null;
                if (string.IsNullOrWhiteSpace(template.Name))
                    template.Name = Path.GetFileNameWithoutExtension(file.Name);
                var folder = await StorageFolder.GetFolderFromPathAsync(_contextDir);
                var outFile = await folder.CreateFileAsync(template.Name + ".json", CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(outFile, json);
                return "context";
            }

            if (obj["content"] is JValue val && val.Type == JTokenType.String)
            {
                var preset = JsonConvert.DeserializeObject<SystemPromptPreset>(json);
                if (preset == null) return null;
                if (string.IsNullOrWhiteSpace(preset.Name))
                    preset.Name = Path.GetFileNameWithoutExtension(file.Name);
                var folder = await StorageFolder.GetFolderFromPathAsync(_syspromptDir);
                var outFile = await folder.CreateFileAsync(preset.Name + ".json", CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(outFile, json);
                return "sysprompt";
            }

            return null;
        }

        // ── SillyTavern chat completion preset import ────────────────────────────

        private static bool IsStOaiPreset(JObject obj)
        {
            if (obj["prompts"] is JArray) return true;
            if (obj["openai_max_tokens"] != null || obj["openai_max_context"] != null) return true;
            var first = (obj["prompt_order"] as JArray)?.FirstOrDefault() as JObject;
            return first != null &&
                   (first["identifier"] != null || first["order"] != null || first["character_id"] != null);
        }

        /// <summary>Map ST identifier strings to our internal IDs.</summary>
        private static string StIdentifierToId(string stId)
        {
            switch (stId)
            {
                case "main":               return "main_prompt";
                case "nsfw":               return "auxiliary_prompt";
                case "jailbreak":          return "post_history_instructions";
                case "dialogueExamples":   return "chat_examples";
                case "chatHistory":        return "chat_history";
                case "worldInfoBefore":    return "world_info_before";
                case "worldInfoAfter":     return "world_info_after";
                case "charDescription":    return "char_description";
                case "charPersonality":    return "char_personality";
                case "scenario":           return "scenario";
                case "personaDescription": return "persona_description";
                case "enhanceDefinitions": return "enhance_definitions";
                default:                   return stId;
            }
        }

        private class StPromptData
        {
            public string Name;
            public string Content;
            public bool IsMarker;
            public string Role;
            public int InjectionPosition;
            public int InjectionDepth;
        }

        private static string JStr(JToken t) => t != null && t.Type == JTokenType.String ? (string)t : null;

        private static int JInt(JToken t, int fallback)
        {
            try
            {
                if (t != null && (t.Type == JTokenType.Integer || t.Type == JTokenType.Float)) return (int)t;
            }
            catch { }
            return fallback;
        }

        private static float JFloat(JToken t, float fallback)
        {
            try
            {
                if (t != null && (t.Type == JTokenType.Integer || t.Type == JTokenType.Float)) return (float)t;
            }
            catch { }
            return fallback;
        }

        private static bool JBool(JToken t, bool fallback) =>
            t != null && t.Type == JTokenType.Boolean ? (bool)t : fallback;

        /// <summary>
        /// Parses a SillyTavern OAI preset JSON (the Default.json format with a `prompts` array and
        /// a `prompt_order` array) into a PocketTavern OaiPreset, saves it under
        /// <paramref name="name"/> and returns it. Sampling params are mapped directly; prompt
        /// content is mapped from the prompts array.
        /// </summary>
        public async Task<OaiPreset> ImportStOaiPresetAsync(string name, string jsonText)
        {
            var obj = JObject.Parse(jsonText);
            var defaultIds = new HashSet<string>(OaiPromptOrderItem.DefaultOrder().Select(i => i.Id));
            var markerIds = new HashSet<string>(
                OaiPromptOrderItem.DefaultOrder().Where(i => i.IsMarker).Select(i => i.Id));

            // Step 1: Build a lookup from ST identifier to prompt data. This covers both built-in
            // (e.g. "main", "jailbreak") and UUID custom prompts.
            var stPromptMap = new Dictionary<string, StPromptData>();
            var stPromptOrderOfAppearance = new List<string>();
            if (obj["prompts"] is JArray stPrompts)
            {
                foreach (var el in stPrompts)
                {
                    var p = el as JObject;
                    var stId = JStr(p?["identifier"]);
                    if (stId == null) continue;
                    if (!stPromptMap.ContainsKey(stId)) stPromptOrderOfAppearance.Add(stId);
                    stPromptMap[stId] = new StPromptData
                    {
                        Name = JStr(p["name"]) ?? stId,
                        Content = JStr(p["content"]) ?? "",
                        IsMarker = JBool(p["marker"], false),
                        Role = JStr(p["role"]) ?? "system",
                        InjectionPosition = JInt(p["injection_position"], 0),
                        InjectionDepth = JInt(p["injection_depth"], 4)
                    };
                }
            }

            // Step 2: Resolve the best prompt_order to use. prompt_order can be:
            //   A) Array of {character_id, order:[...]} objects — pick the entry with the most items
            //   B) Flat array of {identifier, enabled} objects — use directly (exported prompt list)
            JArray orderArray = null;
            if (obj["prompt_order"] is JArray promptOrderArray)
            {
                var first = promptOrderArray.FirstOrDefault() as JObject;
                if (first != null && (first["character_id"] != null || first["order"] != null))
                {
                    int best = -1;
                    foreach (var el in promptOrderArray)
                    {
                        var candidate = (el as JObject)?["order"] as JArray;
                        int size = candidate?.Count ?? 0;
                        if (size > best)
                        {
                            best = size;
                            orderArray = candidate;
                        }
                    }
                }
                else
                {
                    orderArray = promptOrderArray;
                }
            }

            var orderedItems = new List<OaiPromptOrderItem>();
            var seenOurIds = new HashSet<string>();
            var usedStIds = new HashSet<string>(); // which stIds were placed via the order

            if (orderArray != null)
            {
                foreach (var el in orderArray)
                {
                    var o = el as JObject;
                    var stId = JStr(o?["identifier"]);
                    if (stId == null) continue;
                    bool orderEnabled = JBool(o["enabled"], true);

                    var ourId = StIdentifierToId(stId);
                    stPromptMap.TryGetValue(stId, out StPromptData stData);
                    bool isMarkerBlock = stData != null ? stData.IsMarker : markerIds.Contains(ourId);
                    var role = stData?.Role ?? "system";
                    int injPos = stData?.InjectionPosition ?? 0;
                    int injDepth = stData?.InjectionDepth ?? 4;

                    OaiPromptOrderItem item;
                    if (markerIds.Contains(ourId))
                        item = new OaiPromptOrderItem { Id = ourId, Enabled = orderEnabled };
                    else if (defaultIds.Contains(ourId))
                        item = new OaiPromptOrderItem
                        {
                            Id = ourId, Enabled = orderEnabled, Content = stData?.Content ?? "",
                            Role = role, InjectionPosition = injPos, InjectionDepth = injDepth
                        };
                    else if (stData != null && !isMarkerBlock)
                        item = new OaiPromptOrderItem
                        {
                            Id = "custom_" + stId, Enabled = orderEnabled, CustomLabel = stData.Name,
                            Content = stData.Content, Role = role, InjectionPosition = injPos, InjectionDepth = injDepth
                        };
                    else
                        continue;

                    if (seenOurIds.Add(item.Id))
                    {
                        orderedItems.Add(item);
                        usedStIds.Add(stId);
                    }
                }
            }

            // Step 3: Add any prompts from the prompts array that weren't placed by the order.
            // These get appended as disabled blocks so the user can see and enable them.
            foreach (var stId in stPromptOrderOfAppearance)
            {
                if (usedStIds.Contains(stId)) continue;
                var stData = stPromptMap[stId];
                if (stData.IsMarker) continue;
                var ourId = StIdentifierToId(stId);
                if (markerIds.Contains(ourId)) continue;

                var item = defaultIds.Contains(ourId)
                    ? new OaiPromptOrderItem
                    {
                        Id = ourId, Enabled = false, Content = stData.Content,
                        Role = stData.Role, InjectionPosition = stData.InjectionPosition, InjectionDepth = stData.InjectionDepth
                    }
                    : new OaiPromptOrderItem
                    {
                        Id = "custom_" + stId, Enabled = false, CustomLabel = stData.Name, Content = stData.Content,
                        Role = stData.Role, InjectionPosition = stData.InjectionPosition, InjectionDepth = stData.InjectionDepth
                    };
                if (seenOurIds.Add(item.Id)) orderedItems.Add(item);
            }

            // Step 4: Append any built-in defaults not yet present (all built-ins always exist)
            foreach (var def in OaiPromptOrderItem.DefaultOrder())
                if (seenOurIds.Add(def.Id)) orderedItems.Add(def);

            var preset = new OaiPreset
            {
                Name = name,
                Temperature = JFloat(obj["temperature"], 1.0f),
                TemperatureEnabled = true,
                TopP = JFloat(obj["top_p"], 1.0f),
                TopPEnabled = false,
                TopK = JInt(obj["top_k"], 0),
                TopKEnabled = false,
                MaxTokens = Math.Max(1, Math.Min(32768, JInt(obj["openai_max_tokens"], 300))),
                MaxTokensEnabled = true,
                FrequencyPenalty = JFloat(obj["frequency_penalty"], 0f),
                FrequencyPenaltyEnabled = false,
                PresencePenalty = JFloat(obj["presence_penalty"], 0f),
                PresencePenaltyEnabled = false,
                RepetitionPenalty = JFloat(obj["repetition_penalty"], 1.0f),
                RepetitionPenaltyEnabled = false,
                MinP = JFloat(obj["min_p"], 0f),
                MinPEnabled = false,
                TopA = JFloat(obj["top_a"], 0f),
                TopAEnabled = false,
                ContextSize = Math.Max(512, Math.Min(131072, JInt(obj["openai_max_context"], 4095))),
                // ST always applies openai_max_context — imported presets get trimming on
                ContextSizeEnabled = true,
                Seed = JInt(obj["seed"], -1),
                SeedEnabled = false,
                PromptOrder = orderedItems
            };
            await SaveOaiPresetAsync(preset);
            return preset;
        }

        // ── Load-time fixes ──────────────────────────────────────────────────────

        /// <summary>
        /// Fills in what a preset file may leave out, the way the Android loader does: the name
        /// (from the file name), TextGen defaults for absent keys, the legacy top-level
        /// main_prompt, and any built-in prompt blocks missing from a stored prompt order.
        /// </summary>
        private static void Normalize(object obj, string json, string fileName)
        {
            if (obj is TextGenPreset tg)
            {
                if (string.IsNullOrWhiteSpace(tg.Name)) tg.Name = fileName;
                JObject raw = null;
                try { raw = JObject.Parse(json); } catch { }
                if (raw != null)
                {
                    if (raw["max_new_tokens"] == null) tg.MaxNewTokens = 300;
                    if (raw["truncation_length"] == null) tg.TruncationLength = 4096;
                    if (raw["rep_pen"] == null) tg.RepPen = 1.0f;
                }
            }
            else if (obj is OaiPreset oai)
            {
                if (string.IsNullOrWhiteSpace(oai.Name)) oai.Name = fileName;
                var order = oai.PromptOrder ?? new List<OaiPromptOrderItem>();
                order.RemoveAll(i => i == null || string.IsNullOrEmpty(i.Id));

                // Migration: the old format stored the main prompt as a top-level "main_prompt" string
                try
                {
                    var raw = JObject.Parse(json);
                    var legacy = raw["main_prompt"];
                    if (legacy != null && legacy.Type == JTokenType.String)
                    {
                        var legacyEnabled = raw["main_prompt_enabled"];
                        foreach (var item in order)
                        {
                            if (item.Id == "main_prompt" && string.IsNullOrEmpty(item.Content))
                            {
                                item.Content = (string)legacy;
                                item.Enabled = legacyEnabled == null || legacyEnabled.Type != JTokenType.Boolean || (bool)legacyEnabled;
                            }
                        }
                    }
                }
                catch { }

                // Merge with the canonical default — adds any missing built-in items
                var seen = new HashSet<string>(order.Select(i => i.Id));
                foreach (var def in OaiPromptOrderItem.DefaultOrder())
                    if (seen.Add(def.Id)) order.Add(def);
                oai.PromptOrder = order;
            }
        }

        // ── Generic helpers ──────────────────────────────────────────────────────

        private async Task<List<T>> LoadAllAsync<T>(string dir)
        {
            var result = new List<T>();
            foreach (var file in Directory.GetFiles(dir, "*.json"))
            {
                try
                {
                    var storageFile = await StorageFile.GetFileFromPathAsync(file);
                    var json = await FileIO.ReadTextAsync(storageFile);
                    var obj = JsonConvert.DeserializeObject<T>(json);
                    if (obj == null) continue;
                    Normalize(obj, json, Path.GetFileNameWithoutExtension(file));

                    // If the JSON had no "name" field, derive it from the filename
                    var nameProp = typeof(T).GetProperty("Name");
                    if (nameProp != null && string.IsNullOrEmpty(nameProp.GetValue(obj) as string))
                        nameProp.SetValue(obj, Path.GetFileNameWithoutExtension(file));

                    result.Add(obj);
                }
                catch { }
            }
            return result;
        }

        private async Task<T> LoadAsync<T>(string dir, string name) where T : class
        {
            var path = Path.Combine(dir, name + ".json");
            if (!File.Exists(path)) return null;
            try
            {
                var file = await StorageFile.GetFileFromPathAsync(path);
                var json = await FileIO.ReadTextAsync(file);
                var obj = JsonConvert.DeserializeObject<T>(json);
                if (obj != null) Normalize(obj, json, name);
                return obj;
            }
            catch { return null; }
        }

        private async Task SaveAsync<T>(string dir, string name, T obj)
        {
            var json = JsonConvert.SerializeObject(obj, Formatting.Indented);
            var folder = await StorageFolder.GetFolderFromPathAsync(dir);
            var file = await folder.CreateFileAsync(name + ".json", CreationCollisionOption.ReplaceExisting);
            await FileIO.WriteTextAsync(file, json);
        }

        private Task DeleteAsync(string dir, string name)
        {
            var path = Path.Combine(dir, name + ".json");
            if (File.Exists(path)) File.Delete(path);
            return Task.CompletedTask;
        }
    }
}
