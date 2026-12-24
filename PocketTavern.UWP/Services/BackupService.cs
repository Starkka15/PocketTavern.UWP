using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PocketTavern.UWP.Data;
using PocketTavern.UWP.Models;
using Windows.Storage;

namespace PocketTavern.UWP.Services
{
    /// <summary>What a backup or restore run handled, for the result line.</summary>
    public sealed class BackupCounts
    {
        public int Characters;
        public int Chats;
        public int Groups;
        public int Lorebooks;
        public int Backgrounds;
        public int Extensions;
        public int Skipped;

        public string Describe()
            => Characters + " characters, " + Chats + " chats, " + Groups + " groups, " +
               Lorebooks + " lorebooks, " + Backgrounds + " backgrounds";
    }

    /// <summary>
    /// Backup and restore in the Android app's archive layout, so a ZIP made on one platform
    /// restores on the other:
    ///   backup.json                      {"version":2} — entry times are real file times
    ///   characters/{file}.png            PNG card with the V2 data embedded
    ///   characters/sprites/{name}/*.png
    ///   chats/{character}/{chat}.jsonl   header line + SillyTavern message lines
    ///   groups/groups.json               all groups
    ///   groups/{id}/chats/{chat}.jsonl   group chat messages
    ///   worlds/{name}.json               lorebooks
    ///   backgrounds/{key}.png
    ///   extensions/*.json                quick replies, regex rules
    /// This app keeps the same data in its own shape on disk (card JSON + avatar, one file
    /// per group, group chats next to the other chats), so both directions convert.
    /// </summary>
    public static class BackupService
    {
        public const string ManifestName = "backup.json";

        // (V32) declared size is checked before reading, and the copy itself is bounded
        private const long MaxEntryBytes = 64L * 1024 * 1024;

        private const string MemorySuffix = ".memory.json";

        // ── Export ───────────────────────────────────────────────────────────────

        /// <summary>Write a full backup to <paramref name="zipPath"/> (a path this app can write to).</summary>
        public static async Task<BackupCounts> ExportAsync(string zipPath, string userName)
        {
            var counts = new BackupCounts();
            var local = ApplicationData.Current.LocalFolder.Path;
            if (string.IsNullOrWhiteSpace(userName)) userName = "User";

            var characters = await App.Characters.GetAllCharactersAsync();

            using (var fs = new FileStream(zipPath, FileMode.Create, FileAccess.ReadWrite))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                // Marks the entry times below as real file times
                AddBytes(zip, ManifestName, Encoding.UTF8.GetBytes("{\"version\":2}"), DateTime.Now);

                // Characters — PNG cards, the app-only state rides in an extension block
                var charsDir = Path.Combine(local, "characters");
                foreach (var ch in characters)
                {
                    var key = ch.Avatar;
                    if (string.IsNullOrEmpty(key)) continue;
                    try
                    {
                        var png = await App.Characters.ExportCharacterPngAsync(
                            key, CharacterStorage.BuildBackupExtensions(ch));
                        if (png == null) continue;
                        AddBytes(zip, "characters/" + key + ".png", png,
                            SafeWriteTime(Path.Combine(charsDir, key + ".json")));
                        counts.Characters++;
                    }
                    catch (Exception ex)
                    {
                        counts.Skipped++;
                        DebugLogger.LogError("Backup", "Character skipped: " + key, ex);
                    }
                }

                // Sprites — same folder layout on both platforms
                AddTree(zip, Path.Combine(charsDir, "sprites"), "characters/sprites", null);

                ExportChats(zip, Path.Combine(local, "chats"), characters, userName, counts);
                ExportChatVars(zip, Path.Combine(local, VarsFolder));
                await ExportGroupsAsync(zip, Path.Combine(local, "chats"), counts);

                counts.Lorebooks = AddTree(zip, Path.Combine(local, "worlds"), "worlds", null);
                ExportBackgrounds(zip, Path.Combine(local, "backgrounds"), characters, counts);
                counts.Extensions = AddTree(zip, Path.Combine(local, "extensions"), "extensions", CamelCaseJson);
            }
            return counts;
        }

        // Extension variables (pt-variables). This app keeps them in LocalFolder\chat_vars\{character}\;
        // Android keeps them beside the chats, so in a backup they are chats/{character}/{chat}.vars.json.
        // Both platforms name the character folder the same way (file-name-unsafe characters → '_').
        private const string VarsFolder = "chat_vars";
        private const string VarsSuffix = ".vars.json";

        private static void ExportChatVars(ZipArchive zip, string varsRoot)
        {
            try
            {
                if (!Directory.Exists(varsRoot)) return;
                foreach (var dir in Directory.GetDirectories(varsRoot))
                {
                    var dirName = Path.GetFileName(dir);
                    if (string.IsNullOrEmpty(dirName)) continue;
                    foreach (var file in Directory.GetFiles(dir))
                    {
                        var name = Path.GetFileName(file);
                        if (!name.EndsWith(VarsSuffix, StringComparison.OrdinalIgnoreCase)) continue;
                        try { AddFile(zip, "chats/" + dirName + "/" + name, file); }
                        catch (Exception ex) { DebugLogger.LogError("Backup", "Vars skipped: " + file, ex); }
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("Backup", "Extension variables not exported", ex);
            }
        }

        private static void ExportChats(ZipArchive zip, string chatsRoot, List<Character> characters,
            string userName, BackupCounts counts)
        {
            if (!Directory.Exists(chatsRoot)) return;

            // This app's chat folder name → the Android folder name and the real character name
            var androidDir = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var realName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var ch in characters)
            {
                var dir = LocalChatDirName(ch.Name);
                if (dir.Length == 0 || androidDir.ContainsKey(dir)) continue;
                androidDir[dir] = AndroidSanitize(ch.Name);
                realName[dir] = ch.Name;
            }

            foreach (var dir in Directory.GetDirectories(chatsRoot))
            {
                var dirName = Path.GetFileName(dir);
                if (dirName.StartsWith(GroupStorage.ChatFolderPrefix, StringComparison.Ordinal)) continue;

                string target;
                if (!androidDir.TryGetValue(dirName, out target)) target = AndroidSanitize(dirName);
                if (string.IsNullOrEmpty(target)) target = "_";
                string charName;
                if (!realName.TryGetValue(dirName, out charName)) charName = dirName;

                var files = Directory.GetFiles(dir);
                var jsonlStems = new HashSet<string>(
                    files.Where(f => f.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
                         .Select(f => Path.GetFileNameWithoutExtension(f)),
                    StringComparer.OrdinalIgnoreCase);

                foreach (var file in files)
                {
                    var name = Path.GetFileName(file);
                    try
                    {
                        if (name.EndsWith(MemorySuffix, StringComparison.OrdinalIgnoreCase))
                        {
                            AddFile(zip, "chats/" + target + "/" + name, file);
                            continue;
                        }
                        bool isJsonl = name.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase);
                        bool isLegacyJson = !isJsonl && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
                        if (!isJsonl && !isLegacyJson)
                        {
                            AddFile(zip, "chats/" + target + "/" + name, file);
                            continue;
                        }
                        var stem = Path.GetFileNameWithoutExtension(name);
                        // An old ".json" chat with a ".jsonl" twin would collide; the twin wins
                        if (isLegacyJson && jsonlStems.Contains(stem)) continue;

                        var text = ToAndroidChat(File.ReadAllLines(file), userName, charName);
                        AddBytes(zip, "chats/" + target + "/" + stem + ".jsonl",
                            Encoding.UTF8.GetBytes(text), SafeWriteTime(file));
                        counts.Chats++;
                    }
                    catch (Exception ex)
                    {
                        counts.Skipped++;
                        DebugLogger.LogError("Backup", "Chat skipped: " + file, ex);
                    }
                }
            }
        }

        private static async Task ExportGroupsAsync(ZipArchive zip, string chatsRoot, BackupCounts counts)
        {
            var groups = await App.Groups.GetAllGroupsAsync();
            if (groups.Count == 0) return;

            var all = new JArray();
            var chatFiles = new List<KeyValuePair<string, string>>();   // entry name → file path
            foreach (var g in groups)
            {
                var dir = Path.Combine(chatsRoot, App.Groups.ChatFolderName(g.Id));
                var stems = new List<string>();
                string newest = null;
                if (Directory.Exists(dir))
                {
                    var files = Directory.GetFiles(dir)
                        .OrderByDescending(f => SafeWriteTime(f))
                        .ToList();
                    foreach (var file in files)
                    {
                        var name = Path.GetFileName(file);
                        if (name.EndsWith(MemorySuffix, StringComparison.OrdinalIgnoreCase))
                        {
                            chatFiles.Add(new KeyValuePair<string, string>(
                                "groups/" + g.Id + "/chats/" + name, file));
                            continue;
                        }
                        if (!name.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)
                            && !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
                        var stem = Path.GetFileNameWithoutExtension(name);
                        if (stems.Contains(stem)) continue;
                        stems.Add(stem);
                        if (newest == null) newest = stem;
                        chatFiles.Add(new KeyValuePair<string, string>(
                            "groups/" + g.Id + "/chats/" + stem + ".jsonl", file));
                    }
                }
                all.Add(GroupStorage.ToAndroidJson(g, newest, stems));
                counts.Groups++;
            }

            AddBytes(zip, "groups/groups.json",
                Encoding.UTF8.GetBytes(all.ToString(Formatting.None)), DateTime.Now);

            foreach (var pair in chatFiles)
            {
                try
                {
                    if (pair.Key.EndsWith(MemorySuffix, StringComparison.OrdinalIgnoreCase))
                    {
                        AddFile(zip, pair.Key, pair.Value);
                        continue;
                    }
                    var text = ToAndroidGroupChat(File.ReadAllLines(pair.Value));
                    AddBytes(zip, pair.Key, Encoding.UTF8.GetBytes(text), SafeWriteTime(pair.Value));
                    counts.Chats++;
                }
                catch (Exception ex)
                {
                    counts.Skipped++;
                    DebugLogger.LogError("Backup", "Group chat skipped: " + pair.Value, ex);
                }
            }
        }

        private static void ExportBackgrounds(ZipArchive zip, string dir, List<Character> characters,
            BackupCounts counts)
        {
            if (!Directory.Exists(dir)) return;
            var androidStem = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var ch in characters)
            {
                if (string.IsNullOrEmpty(ch.Avatar)) continue;
                var stem = BackgroundStorage.FileStem(ch.Avatar);
                if (!androidStem.ContainsKey(stem))
                    androidStem[stem] = BackgroundStorage.AndroidFileStem(ch.Avatar);
            }
            foreach (var file in Directory.GetFiles(dir))
            {
                try
                {
                    var stem = Path.GetFileNameWithoutExtension(file);
                    string target;
                    if (!androidStem.TryGetValue(stem, out target))
                        target = BackgroundStorage.AndroidFileStem(stem);
                    AddFile(zip, "backgrounds/" + target + Path.GetExtension(file), file);
                    counts.Backgrounds++;
                }
                catch (Exception ex)
                {
                    counts.Skipped++;
                    DebugLogger.LogError("Backup", "Background skipped: " + file, ex);
                }
            }
        }

        // ── Restore ──────────────────────────────────────────────────────────────

        /// <summary>
        /// Restore a backup ZIP made by this app or by the Android app. Existing data with the
        /// same names is overwritten; nothing else is removed.
        /// </summary>
        public static async Task<BackupCounts> RestoreAsync(string zipPath)
        {
            var counts = new BackupCounts();
            var local = ApplicationData.Current.LocalFolder.Path;

            using (var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                bool hasFileTimes = zip.Entries.Any(e => e.FullName == ManifestName);

                // Pass 1: characters, so chats and backgrounds can be matched to them
                foreach (var entry in zip.Entries)
                {
                    var parts = SafeParts(entry.FullName);
                    if (parts == null || parts.Length != 2 || parts[0] != "characters") continue;
                    var name = parts[1];
                    try
                    {
                        if (name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                            || (name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
                        {
                            var bytes = ReadEntry(entry);
                            if (bytes == null) { counts.Skipped++; continue; }
                            var stem = Path.GetFileNameWithoutExtension(name);
                            if (await App.Characters.RestoreCharacterCardAsync(stem, bytes))
                                counts.Characters++;
                            else
                                counts.Skipped++;
                        }
                        else
                        {
                            // e.g. "{name}.notes.txt" from an older backup of this app
                            ExtractTo(entry, Path.Combine(local, "characters", name), hasFileTimes);
                        }
                    }
                    catch (Exception ex)
                    {
                        counts.Skipped++;
                        DebugLogger.LogError("Backup", "Character not restored: " + entry.FullName, ex);
                    }
                }

                var characters = await App.Characters.GetAllCharactersAsync();

                // Android chat folder → this app's chat folder
                var chatDir = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                // Android background file → this app's background file
                var backgroundStem = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var ch in characters)
                {
                    var android = AndroidSanitize(ch.Name);
                    var mine = LocalChatDirName(ch.Name);
                    if (android.Length > 0 && mine.Length > 0 && !chatDir.ContainsKey(android))
                        chatDir[android] = mine;
                    if (!string.IsNullOrEmpty(ch.Avatar))
                    {
                        var a = BackgroundStorage.AndroidFileStem(ch.Avatar);
                        if (!backgroundStem.ContainsKey(a))
                            backgroundStem[a] = BackgroundStorage.FileStem(ch.Avatar);
                    }
                }

                // Pass 2: everything else
                foreach (var entry in zip.Entries)
                {
                    var parts = SafeParts(entry.FullName);
                    if (parts == null || parts.Length < 2) continue;
                    try
                    {
                        switch (parts[0])
                        {
                            case "characters":
                                if (parts.Length > 2)   // sprites and other sub-folders
                                    ExtractTo(entry, Combine(local, parts), hasFileTimes);
                                break;

                            case "chats":
                                RestoreChat(entry, parts, local, chatDir, hasFileTimes, counts);
                                break;

                            case "groups":
                                RestoreGroupEntry(entry, parts, local, hasFileTimes, counts);
                                break;

                            case "worlds":
                                ExtractTo(entry, Combine(local, parts), hasFileTimes);
                                if (parts.Length == 2 && parts[1].EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                                    counts.Lorebooks++;
                                break;

                            case "backgrounds":
                                if (parts.Length == 2)
                                {
                                    var stem = Path.GetFileNameWithoutExtension(parts[1]);
                                    string mine;
                                    if (!backgroundStem.TryGetValue(stem, out mine))
                                    {
                                        // Android names end in "_png" (from the "X.png" key)
                                        mine = stem.EndsWith("_png", StringComparison.OrdinalIgnoreCase)
                                            ? stem.Substring(0, stem.Length - 4) : stem;
                                        if (mine.Length == 0) mine = stem;
                                    }
                                    ExtractTo(entry, Path.Combine(local, "backgrounds",
                                        mine + Path.GetExtension(parts[1])), hasFileTimes);
                                    counts.Backgrounds++;
                                }
                                else
                                {
                                    ExtractTo(entry, Combine(local, parts), hasFileTimes);
                                }
                                break;

                            case "extensions":
                                ExtractTo(entry, Combine(local, parts), hasFileTimes);
                                counts.Extensions++;
                                break;

                            default:
                                break;   // not part of a backup
                        }
                    }
                    catch (Exception ex)
                    {
                        counts.Skipped++;
                        DebugLogger.LogError("Backup", "Entry not restored: " + entry.FullName, ex);
                    }
                }
            }
            return counts;
        }

        private static void RestoreChat(ZipArchiveEntry entry, string[] parts, string local,
            Dictionary<string, string> chatDir, bool hasFileTimes, BackupCounts counts)
        {
            if (parts.Length < 3) return;

            // Extension variables sit beside the chats in a backup; this app keeps them in chat_vars
            if (parts.Length == 3 && parts[2].EndsWith(VarsSuffix, StringComparison.OrdinalIgnoreCase))
            {
                ExtractTo(entry, Path.Combine(local, VarsFolder, parts[1], parts[2]), hasFileTimes);
                return;
            }

            string folder;
            if (!chatDir.TryGetValue(parts[1], out folder)) folder = parts[1];
            // A character folder must never land on the reserved group-chat names
            if (folder.StartsWith(GroupStorage.ChatFolderPrefix, StringComparison.Ordinal))
                folder = "_" + folder;

            var rest = new string[parts.Length - 2];
            Array.Copy(parts, 2, rest, 0, rest.Length);
            var dest = Path.Combine(Path.Combine(local, "chats", folder), Path.Combine(rest));
            ExtractTo(entry, dest, hasFileTimes);

            var name = parts[parts.Length - 1];
            if (name.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
            {
                counts.Chats++;
                // Without real entry times the newest chat is found by its last message
                if (!hasFileTimes) SetTimeFromLastMessage(dest);
            }
        }

        private static void RestoreGroupEntry(ZipArchiveEntry entry, string[] parts, string local,
            bool hasFileTimes, BackupCounts counts)
        {
            var groupsDir = Path.Combine(local, "groups");

            // groups/groups.json — Android keeps every group in one file
            if (parts.Length == 2 && string.Equals(parts[1], "groups.json", StringComparison.OrdinalIgnoreCase))
            {
                var bytes = ReadEntry(entry);
                if (bytes == null) { counts.Skipped++; return; }
                var token = JToken.Parse(DecodeUtf8(bytes));
                if (!(token is JArray arr)) return;
                Directory.CreateDirectory(groupsDir);
                foreach (var item in arr)
                {
                    var g = GroupStorage.FromAndroidJson(item as JObject);
                    if (g == null) { counts.Skipped++; continue; }
                    File.WriteAllText(Path.Combine(groupsDir, g.Id + ".json"),
                        JsonConvert.SerializeObject(g, Formatting.Indented));
                    counts.Groups++;
                }
                return;
            }

            // groups/{id}.json — one group in this app's own shape
            if (parts.Length == 2)
            {
                if (parts[1].EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    ExtractTo(entry, Path.Combine(groupsDir, parts[1]), hasFileTimes);
                    counts.Groups++;
                }
                return;
            }

            var id = parts[1];
            if (!GroupStorage.IsSafeId(id)) { counts.Skipped++; return; }
            var chatFolder = Path.Combine(local, "chats", GroupStorage.ChatFolderPrefix + id);

            string fileName = null;
            if (parts.Length == 4 && parts[2] == "chats") fileName = parts[3];
            // Android's oldest layout: one messages.jsonl per group
            else if (parts.Length == 3 && string.Equals(parts[2], "messages.jsonl", StringComparison.OrdinalIgnoreCase))
                fileName = "chat_imported.jsonl";
            if (fileName == null) return;

            var dest = Path.Combine(chatFolder, fileName);
            if (!fileName.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
            {
                ExtractTo(entry, dest, hasFileTimes);
                return;
            }

            var raw = ReadEntry(entry);
            if (raw == null) { counts.Skipped++; return; }
            var text = FromAndroidGroupChat(SplitLines(DecodeUtf8(raw)));
            Directory.CreateDirectory(chatFolder);
            File.WriteAllText(dest, text);
            counts.Chats++;
            if (hasFileTimes) SetWriteTime(dest, EntryTime(entry));
            else SetTimeFromLastMessage(dest);
        }

        // ── Chat line conversion ─────────────────────────────────────────────────

        /// <summary>
        /// A 1-on-1 chat as Android reads it: a header line, then one line per message with
        /// the SillyTavern fields (name, is_user, is_system, send_date, mes, extra). The fields
        /// this app writes stay on each line too, so restoring here loses nothing.
        /// </summary>
        private static string ToAndroidChat(string[] lines, string userName, string characterName)
        {
            var sb = new StringBuilder();
            bool headerWritten = false;
            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                JObject obj;
                try { obj = ParseLine(line); }
                catch { continue; }
                if (obj == null) continue;

                if (obj["user_name"] != null || obj["character_name"] != null)
                {
                    if (!headerWritten)
                    {
                        sb.Append(obj.ToString(Formatting.None)).Append('\n');
                        headerWritten = true;
                    }
                    continue;
                }

                var time = MessageTime(obj) ?? DateTimeOffset.Now;
                if (!headerWritten)
                {
                    sb.Append(Header(userName, characterName, time)).Append('\n');
                    headerWritten = true;
                }

                bool isUser = Flag(obj["is_user"]);
                bool isNarrator = obj["is_narrator"] != null ? Flag(obj["is_narrator"]) : Flag(obj["is_system"]);
                if (obj["mes"] == null) obj["mes"] = Text(obj["content"]) ?? "";
                if (obj["name"] == null)
                    obj["name"] = Text(obj["sender_name"]) ?? (isUser ? userName : characterName);
                obj["is_user"] = isUser;
                obj["is_system"] = isNarrator;
                if (obj["send_date"] == null) obj["send_date"] = FormatStDate(time);
                if (!(obj["extra"] is JObject))
                {
                    var extra = new JObject();
                    foreach (var key in new[] { "slug", "raw_content", "image_path", "reasoning" })
                    {
                        var value = Text(obj[key]);
                        if (value != null) extra[key] = value;
                    }
                    if (obj["extension_headers"] is JArray headers) extra["extension_headers"] = headers.DeepClone();
                    obj["extra"] = extra;
                }
                sb.Append(obj.ToString(Formatting.None)).Append('\n');
            }
            if (!headerWritten)
                sb.Append(Header(userName, characterName, DateTimeOffset.Now)).Append('\n');
            return sb.ToString();
        }

        private static string Header(string userName, string characterName, DateTimeOffset created)
        {
            var header = new JObject
            {
                ["user_name"] = userName,
                ["character_name"] = characterName,
                ["create_date"] = FormatStDate(created)
            };
            return header.ToString(Formatting.None);
        }

        /// <summary>
        /// A group chat as Android reads it: one GroupChatMessage per line (id, content, isUser,
        /// isSystem, senderName, senderAvatar, timestamp in milliseconds, imagePath). This app's
        /// own fields stay on the line; its ISO timestamp moves to "timestamp_iso".
        /// </summary>
        private static string ToAndroidGroupChat(string[] lines)
        {
            var sb = new StringBuilder();
            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                JObject obj;
                try { obj = ParseLine(line); }
                catch { continue; }
                if (obj == null) continue;
                if (obj["user_name"] != null || obj["character_name"] != null) continue;   // header

                var time = MessageTime(obj) ?? DateTimeOffset.Now;
                var ts = obj["timestamp"];
                if (ts != null && ts.Type == JTokenType.String) obj["timestamp_iso"] = (string)ts;
                obj["timestamp"] = time.ToUnixTimeMilliseconds();

                bool isUser = obj["is_user"] != null ? Flag(obj["is_user"]) : Flag(obj["isUser"]);
                bool isNarrator = obj["is_narrator"] != null ? Flag(obj["is_narrator"])
                    : (obj["is_system"] != null ? Flag(obj["is_system"]) : Flag(obj["isSystem"]));

                if (Text(obj["id"]) == null) obj["id"] = Guid.NewGuid().ToString();
                if (Text(obj["content"]) == null) obj["content"] = Text(obj["mes"]) ?? "";
                obj["isUser"] = isUser;
                obj["isSystem"] = isNarrator;

                var sender = Text(obj["sender_name"]) ?? Text(obj["senderName"])
                             ?? (!isUser && !isNarrator ? Text(obj["name"]) : null);
                if (sender != null) obj["senderName"] = sender;
                else obj.Remove("senderName");

                var avatar = Text(obj["sender_avatar"]) ?? Text(obj["senderAvatar"]);
                if (!string.IsNullOrEmpty(avatar)) obj["senderAvatar"] = GroupStorage.WithPng(avatar);
                else obj.Remove("senderAvatar");

                var image = Text(obj["image_path"]) ?? Text(obj["imagePath"]);
                if (image != null) obj["imagePath"] = image;
                else obj.Remove("imagePath");

                sb.Append(obj.ToString(Formatting.None)).Append('\n');
            }
            return sb.ToString();
        }

        /// <summary>Android group chat lines → the lines this app's chat reader expects.</summary>
        private static string FromAndroidGroupChat(string[] lines)
        {
            var sb = new StringBuilder();
            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                JObject obj;
                try { obj = ParseLine(line); }
                catch { continue; }
                if (obj == null) continue;

                var ts = obj["timestamp"];
                if (ts != null && (ts.Type == JTokenType.Integer || ts.Type == JTokenType.Float))
                {
                    var iso = Text(obj["timestamp_iso"]);
                    if (iso == null)
                    {
                        try
                        {
                            iso = DateTimeOffset.FromUnixTimeMilliseconds((long)ts)
                                .ToLocalTime().ToString("o", CultureInfo.InvariantCulture);
                        }
                        catch { iso = DateTimeOffset.Now.ToString("o", CultureInfo.InvariantCulture); }
                    }
                    obj["timestamp"] = iso;
                }
                obj.Remove("timestamp_iso");

                if (obj["is_user"] == null) obj["is_user"] = Flag(obj["isUser"]);
                if (obj["is_narrator"] == null && Flag(obj["isSystem"])) obj["is_narrator"] = true;
                if (Text(obj["sender_name"]) == null && Text(obj["senderName"]) != null)
                    obj["sender_name"] = Text(obj["senderName"]);
                if (Text(obj["sender_avatar"]) == null && !string.IsNullOrEmpty(Text(obj["senderAvatar"])))
                    obj["sender_avatar"] = GroupStorage.WithoutPng(Text(obj["senderAvatar"]));
                if (Text(obj["image_path"]) == null && Text(obj["imagePath"]) != null)
                    obj["image_path"] = Text(obj["imagePath"]);

                obj.Remove("isUser");
                obj.Remove("isSystem");
                obj.Remove("senderName");
                obj.Remove("senderAvatar");
                obj.Remove("imagePath");

                sb.Append(obj.ToString(Formatting.None)).Append('\n');
            }
            return sb.ToString();
        }

        // Dates stay strings: the default reader would turn ISO timestamps into dates and
        // write them back in another format.
        private static JObject ParseLine(string line)
        {
            using (var sr = new StringReader(line))
            using (var reader = new JsonTextReader(sr) { DateParseHandling = DateParseHandling.None })
            {
                return JToken.ReadFrom(reader) as JObject;
            }
        }

        private static DateTimeOffset? MessageTime(JObject obj)
        {
            var ts = obj["timestamp"];
            if (ts != null)
            {
                if (ts.Type == JTokenType.Integer)
                {
                    try { return DateTimeOffset.FromUnixTimeMilliseconds((long)ts); } catch { }
                }
                else if (ts.Type == JTokenType.String)
                {
                    DateTimeOffset parsed;
                    if (DateTimeOffset.TryParse((string)ts, CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeLocal, out parsed))
                        return parsed;
                }
            }
            var iso = Text(obj["timestamp_iso"]);
            if (iso != null)
            {
                DateTimeOffset parsed;
                if (DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out parsed))
                    return parsed;
            }
            var sendDate = Text(obj["send_date"]);
            if (sendDate != null)
            {
                DateTime local;
                if (DateTime.TryParseExact(sendDate, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeLocal, out local))
                    return new DateTimeOffset(local);
                DateTimeOffset parsed;
                if (DateTimeOffset.TryParse(sendDate, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out parsed))
                    return parsed;
            }
            return null;
        }

        private static string FormatStDate(DateTimeOffset time)
            => time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        private static void SetTimeFromLastMessage(string chatPath)
        {
            try
            {
                var lines = File.ReadAllLines(chatPath);
                for (int i = lines.Length - 1; i >= 0; i--)
                {
                    if (string.IsNullOrWhiteSpace(lines[i])) continue;
                    JObject obj;
                    try { obj = ParseLine(lines[i]); }
                    catch { continue; }
                    if (obj == null || obj["user_name"] != null || obj["character_name"] != null) continue;
                    var time = MessageTime(obj);
                    if (time == null) continue;
                    SetWriteTime(chatPath, time.Value.LocalDateTime);
                    return;
                }
            }
            catch { }
        }

        // ── JSON helpers ─────────────────────────────────────────────────────────

        private static bool Flag(JToken token)
            => token != null && token.Type == JTokenType.Boolean && (bool)token;

        private static string Text(JToken token)
            => token != null && token.Type == JTokenType.String ? (string)token : null;

        /// <summary>
        /// Extension files here are written with PascalCase keys ("AutoTriggers"); Android
        /// reads camelCase ("autoTriggers"). Reading is case-insensitive on this side, so only
        /// the export needs converting.
        /// </summary>
        private static byte[] CamelCaseJson(string path, byte[] bytes)
        {
            if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return bytes;
            try
            {
                JToken token;
                using (var sr = new StringReader(DecodeUtf8(bytes)))
                using (var reader = new JsonTextReader(sr) { DateParseHandling = DateParseHandling.None })
                    token = JToken.ReadFrom(reader);
                return Encoding.UTF8.GetBytes(CamelCase(token).ToString(Formatting.None));
            }
            catch { return bytes; }
        }

        private static JToken CamelCase(JToken token)
        {
            if (token is JObject obj)
            {
                var result = new JObject();
                foreach (var p in obj.Properties())
                {
                    var name = p.Name;
                    if (name.Length > 0 && char.IsUpper(name[0]))
                        name = char.ToLowerInvariant(name[0]) + name.Substring(1);
                    result[name] = CamelCase(p.Value);
                }
                return result;
            }
            if (token is JArray arr)
            {
                var result = new JArray();
                foreach (var item in arr) result.Add(CamelCase(item));
                return result;
            }
            return token.DeepClone();
        }

        private static string DecodeUtf8(byte[] bytes)
        {
            var s = Encoding.UTF8.GetString(bytes, 0, bytes.Length);
            return s.Length > 0 && s[0] == '\uFEFF' ? s.Substring(1) : s;
        }

        private static string[] SplitLines(string text)
            => (text ?? "").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.TrimEnd('\r')).ToArray();

        // ── Names ────────────────────────────────────────────────────────────────

        /// <summary>Android's chat folder rule: outside [A-Za-z0-9_-. ] → "_", trim, 64 max.</summary>
        public static string AndroidSanitize(string name)
        {
            var sb = new StringBuilder();
            foreach (var c in name ?? "")
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')
                          || c == '_' || c == '-' || c == '.' || c == ' ';
                sb.Append(ok ? c : '_');
            }
            var s = sb.ToString().Trim();
            return s.Length > 64 ? s.Substring(0, 64) : s;
        }

        /// <summary>The folder ChatStorage keeps a character's chats in (invalid file-name characters → "_").</summary>
        public static string LocalChatDirName(string characterName)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder();
            foreach (var c in characterName ?? "")
                sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
            return sb.ToString();
        }

        /// <summary>
        /// Entry name → path segments that are safe to create under the app folder, or null
        /// when the entry is a directory, has no folder, or tries to leave the folder.
        /// </summary>
        private static string[] SafeParts(string entryName)
        {
            if (string.IsNullOrEmpty(entryName)) return null;
            var normalized = entryName.Replace('\\', '/');
            if (normalized.EndsWith("/", StringComparison.Ordinal)) return null;   // directory
            if (normalized.IndexOf('/') < 0) return null;                          // manifest and the like
            var raw = normalized.Split('/');
            var invalid = Path.GetInvalidFileNameChars();
            var parts = new string[raw.Length];
            for (int i = 0; i < raw.Length; i++)
            {
                var seg = raw[i];
                if (seg.Length == 0 || seg == "." || seg == "..") return null;
                var sb = new StringBuilder();
                foreach (var c in seg) sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
                // Windows drops trailing dots and spaces
                seg = sb.ToString().TrimEnd('.', ' ');
                if (seg.Length == 0) return null;
                parts[i] = seg;
            }
            return parts;
        }

        private static string Combine(string root, string[] parts)
        {
            var path = root;
            foreach (var p in parts) path = Path.Combine(path, p);
            return path;
        }

        // ── ZIP helpers ──────────────────────────────────────────────────────────

        private static void AddBytes(ZipArchive zip, string entryName, byte[] bytes, DateTime localTime)
        {
            var entry = zip.CreateEntry(entryName, CompressionLevel.Fastest);
            SetEntryTime(entry, localTime);
            using (var stream = entry.Open())
                stream.Write(bytes, 0, bytes.Length);
        }

        private static void AddFile(ZipArchive zip, string entryName, string path)
        {
            var entry = zip.CreateEntry(entryName, CompressionLevel.Fastest);
            // Chats are ordered by file time, so it has to survive the round trip
            SetEntryTime(entry, SafeWriteTime(path));
            using (var stream = entry.Open())
            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                input.CopyTo(stream);
        }

        /// <summary>Add every file under <paramref name="dir"/>; returns how many were added.</summary>
        private static int AddTree(ZipArchive zip, string dir, string prefix, Func<string, byte[], byte[]> transform)
        {
            if (!Directory.Exists(dir)) return 0;
            int count = 0;
            foreach (var file in Directory.GetFiles(dir))
            {
                try
                {
                    var entryName = prefix + "/" + Path.GetFileName(file);
                    if (transform != null)
                        AddBytes(zip, entryName, transform(file, File.ReadAllBytes(file)), SafeWriteTime(file));
                    else
                        AddFile(zip, entryName, file);
                    count++;
                }
                catch (Exception ex)
                {
                    DebugLogger.LogError("Backup", "File skipped: " + file, ex);
                }
            }
            foreach (var sub in Directory.GetDirectories(dir))
                count += AddTree(zip, sub, prefix + "/" + Path.GetFileName(sub), transform);
            return count;
        }

        private static void SetEntryTime(ZipArchiveEntry entry, DateTime localTime)
        {
            // ZIP times start in 1980 and are local wall-clock time
            if (localTime.Year < 1980 || localTime.Year > 2107) localTime = DateTime.Now;
            try { entry.LastWriteTime = new DateTimeOffset(DateTime.SpecifyKind(localTime, DateTimeKind.Local)); }
            catch { }
        }

        private static DateTime SafeWriteTime(string path)
        {
            try
            {
                if (File.Exists(path)) return File.GetLastWriteTime(path);
            }
            catch { }
            return DateTime.Now;
        }

        private static DateTime? EntryTime(ZipArchiveEntry entry)
        {
            try
            {
                var t = entry.LastWriteTime;
                // 1980-01-01 is what an entry without a time reads as
                if (t.Year <= 1980) return null;
                return t.DateTime;
            }
            catch { return null; }
        }

        private static void SetWriteTime(string path, DateTime? localTime)
        {
            if (localTime == null) return;
            try { File.SetLastWriteTime(path, DateTime.SpecifyKind(localTime.Value, DateTimeKind.Local)); }
            catch { }
        }

        /// <summary>Entry content, or null when the entry is over the size limit. (V32)</summary>
        private static byte[] ReadEntry(ZipArchiveEntry entry)
        {
            if (entry.Length > MaxEntryBytes) return null;
            using (var ms = new MemoryStream())
            {
                using (var stream = entry.Open())
                {
                    if (!CopyBounded(stream, ms)) return null;
                }
                return ms.ToArray();
            }
        }

        private static void ExtractTo(ZipArchiveEntry entry, string destPath, bool hasFileTimes)
        {
            if (entry.Length > MaxEntryBytes)
                throw new InvalidDataException("Entry is larger than 64 MB");
            Directory.CreateDirectory(Path.GetDirectoryName(destPath));
            bool complete;
            using (var stream = entry.Open())
            using (var output = new FileStream(destPath, FileMode.Create, FileAccess.Write))
                complete = CopyBounded(stream, output);
            if (!complete)
            {
                try { File.Delete(destPath); } catch { }
                throw new InvalidDataException("Entry is larger than 64 MB");
            }
            if (hasFileTimes) SetWriteTime(destPath, EntryTime(entry));
        }

        // Declared sizes can lie, so the copy stops at the limit too
        private static bool CopyBounded(Stream input, Stream output)
        {
            var buffer = new byte[81920];
            long total = 0;
            int n;
            while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                total += n;
                if (total > MaxEntryBytes) return false;
                output.Write(buffer, 0, n);
            }
            return true;
        }
    }
}
