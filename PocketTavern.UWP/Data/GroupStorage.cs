using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.Storage;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PocketTavern.UWP.Models;

namespace PocketTavern.UWP.Data
{
    /// <summary>
    /// Groups, one JSON file each in LocalFolder\groups\{id}.json. A group's chats live in
    /// ChatStorage under the reserved folder name from <see cref="ChatFolderName"/>.
    /// </summary>
    public class GroupStorage
    {
        public const string ChatFolderPrefix = "__group__";

        private readonly string _dir;

        public GroupStorage()
        {
            _dir = Path.Combine(ApplicationData.Current.LocalFolder.Path, "groups");
            Directory.CreateDirectory(_dir);
        }

        /// <summary>All groups, oldest first (the order they were created in, like Android).</summary>
        public async Task<List<Group>> GetAllGroupsAsync()
        {
            return await IoTask.Run(() =>
            {
                var result = new List<Group>();
                if (!Directory.Exists(_dir)) return result;
                var files = Directory.GetFiles(_dir, "*.json")
                    .OrderBy(f => SafeCreationTime(f))
                    .ThenBy(f => f, StringComparer.OrdinalIgnoreCase);
                foreach (var file in files)
                {
                    try
                    {
                        var g = JsonConvert.DeserializeObject<Group>(File.ReadAllText(file));
                        if (g == null || string.IsNullOrEmpty(g.Id)) continue;
                        Normalize(g);
                        result.Add(g);
                    }
                    catch { }
                }
                return result;
            });
        }

        public Group GetGroup(string id)
        {
            if (!IsSafeId(id)) return null;
            var path = Path.Combine(_dir, id + ".json");
            if (!File.Exists(path)) return null;
            try
            {
                var g = JsonConvert.DeserializeObject<Group>(File.ReadAllText(path));
                if (g != null) Normalize(g);
                return g;
            }
            catch { return null; }
        }

        public Group CreateGroup(string name, List<string> members)
        {
            var id = Guid.NewGuid().ToString();
            var group = new Group { Id = id, Name = name, Members = members ?? new List<string>() };
            Directory.CreateDirectory(_dir);
            File.WriteAllText(Path.Combine(_dir, id + ".json"),
                JsonConvert.SerializeObject(group, Formatting.Indented));
            return group;
        }

        public async Task SaveGroupAsync(Group group)
        {
            if (group == null || !IsSafeId(group.Id)) return;
            var json = JsonConvert.SerializeObject(group, Formatting.Indented);
            var path = Path.Combine(_dir, group.Id + ".json");
            await IoTask.Run(() =>
            {
                Directory.CreateDirectory(_dir);
                File.WriteAllText(path, json);
            });
        }

        /// <summary>Delete a group together with all of its chats.</summary>
        public void DeleteGroup(string id)
        {
            if (!IsSafeId(id)) return;
            try
            {
                var path = Path.Combine(_dir, id + ".json");
                if (File.Exists(path)) File.Delete(path);
            }
            catch { }
            try
            {
                var chatDir = Path.Combine(ApplicationData.Current.LocalFolder.Path, "chats", ChatFolderName(id));
                if (Directory.Exists(chatDir)) Directory.Delete(chatDir, true);
            }
            catch { }
        }

        // Reserved character-folder prefix for group chats in ChatStorage
        public string ChatFolderName(string groupId) => ChatFolderPrefix + groupId;

        // ── Android layout (groups/groups.json) — used by backup and restore ─────

        /// <summary>A group as the Android app stores it: camelCase keys, members as "X.png".</summary>
        public static JObject ToAndroidJson(Group g, string chatId, IEnumerable<string> chatNames)
        {
            var obj = new JObject
            {
                ["id"] = g.Id ?? "",
                ["name"] = g.Name ?? "",
                ["members"] = new JArray((g.Members ?? new List<string>()).Select(WithPng)),
                ["favorite"] = g.Favorite,
                ["activationStrategy"] = g.ActivationStrategyValue,
                ["generationMode"] = g.GenerationModeValue,
                ["chatStyle"] = g.ChatStyleValue,
                ["systemPrompt"] = g.SystemPrompt ?? "",
                ["worldBook"] = g.WorldBook ?? "",
                ["disabledMembers"] = new JArray((g.DisabledMembers ?? new List<string>()).Select(WithPng)),
                ["allowSelfResponses"] = g.AllowSelfResponses,
                ["chats"] = new JArray((chatNames ?? g.Chats ?? new List<string>()).ToArray())
            };
            var current = !string.IsNullOrEmpty(g.ChatId) ? g.ChatId : chatId;
            if (!string.IsNullOrEmpty(current)) obj["chatId"] = current;
            if (!string.IsNullOrEmpty(g.Avatar)) obj["avatar"] = g.Avatar;
            return obj;
        }

        /// <summary>Read one entry of Android's groups.json. Returns null when it has no usable id.</summary>
        public static Group FromAndroidJson(JObject obj)
        {
            if (obj == null) return null;
            var id = (string)obj["id"];
            if (!IsSafeId(id)) return null;
            var g = new Group
            {
                Id = id,
                Name = (string)obj["name"] ?? "",
                Members = Strings(obj["members"]).Select(WithoutPng).ToList(),
                ChatId = NullIfEmpty((string)obj["chatId"]),
                Avatar = NullIfEmpty((string)obj["avatar"]),
                Favorite = Flag(obj["favorite"]),
                ActivationStrategyValue = Number(obj["activationStrategy"], ActivationStrategy.Natural),
                GenerationModeValue = Number(obj["generationMode"], GenerationMode.Swap),
                ChatStyleValue = Number(obj["chatStyle"], ChatStyle.Dialogue),
                SystemPrompt = (string)obj["systemPrompt"] ?? "",
                WorldBook = (string)obj["worldBook"] ?? "",
                DisabledMembers = Strings(obj["disabledMembers"]).Select(WithoutPng).ToList(),
                AllowSelfResponses = Flag(obj["allowSelfResponses"]),
                Chats = Strings(obj["chats"])
            };
            return g;
        }

        /// <summary>Character file name as Android keys it ("X.png").</summary>
        public static string WithPng(string member)
        {
            if (string.IsNullOrEmpty(member)) return member ?? "";
            return member.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? member : member + ".png";
        }

        /// <summary>Character file name as this app keys it (no extension).</summary>
        public static string WithoutPng(string member)
        {
            if (string.IsNullOrEmpty(member)) return member ?? "";
            return member.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                ? member.Substring(0, member.Length - 4) : member;
        }

        /// <summary>True when the id can be used as a file name as it is.</summary>
        public static bool IsSafeId(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || id.Length > 128) return false;
            if (id == "." || id == "..") return false;
            return id.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
        }

        // ── Helpers ──────────────────────────────────────────────────────────────

        private static void Normalize(Group g)
        {
            if (g.Name == null) g.Name = "";
            if (g.Members == null) g.Members = new List<string>();
            if (g.DisabledMembers == null) g.DisabledMembers = new List<string>();
            if (g.Chats == null) g.Chats = new List<string>();
            if (g.SystemPrompt == null) g.SystemPrompt = "";
            if (g.WorldBook == null) g.WorldBook = "";
        }

        private static DateTime SafeCreationTime(string path)
        {
            try { return File.GetCreationTimeUtc(path); }
            catch { return DateTime.MinValue; }
        }

        private static List<string> Strings(JToken token)
        {
            var result = new List<string>();
            if (!(token is JArray arr)) return result;
            foreach (var item in arr)
            {
                if (item == null || item.Type != JTokenType.String) continue;
                var s = (string)item;
                if (!string.IsNullOrEmpty(s)) result.Add(s);
            }
            return result;
        }

        private static bool Flag(JToken token)
            => token != null && token.Type == JTokenType.Boolean && (bool)token;

        private static int Number(JToken token, int fallback)
            => token != null && token.Type == JTokenType.Integer ? (int)token : fallback;

        private static string NullIfEmpty(string s) => string.IsNullOrEmpty(s) ? null : s;
    }
}
