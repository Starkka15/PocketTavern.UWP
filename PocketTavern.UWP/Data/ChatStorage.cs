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
    /// Stores chats as JSONL files in LocalFolder\chats\{characterName}\.
    /// Each line is one ChatMessage object. The long-term memory block of a chat lives in a
    /// companion "{fileName}.memory.json" file next to it.
    /// </summary>
    public class ChatStorage
    {
        private const string MemorySuffix = ".memory.json";

        private readonly string _chatsDir;

        public ChatStorage()
        {
            _chatsDir = Path.Combine(ApplicationData.Current.LocalFolder.Path, "chats");
            Directory.CreateDirectory(_chatsDir);
        }

        public string GetChatDir(string characterName)
        {
            var dir = Path.Combine(_chatsDir, SanitizeName(characterName));
            Directory.CreateDirectory(dir);
            return dir;
        }

        /// <summary>Full path of a chat file on disk, or null if it does not exist (used by chat export).</summary>
        public string GetChatFilePath(string characterName, string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return null;
            return FindChatFile(GetChatDir(characterName), fileName);
        }

        public async Task<List<ChatInfo>> GetChatInfosAsync(string characterName)
        {
            var dir = GetChatDir(characterName);
            var result = new List<ChatInfo>();
            var files = Directory.GetFiles(dir, "*.jsonl")
                .Concat(Directory.GetFiles(dir, "*.json"))
                // "*.json" also matches the companion memory files — those are not chats
                .Where(f => !f.EndsWith(MemorySuffix, StringComparison.OrdinalIgnoreCase));
            foreach (var file in files)
            {
                try
                {
                    var info = new FileInfo(file);
                    var fileName = Path.GetFileNameWithoutExtension(file);
                    var messages = await LoadMessagesAsync(file);
                    // Android: preview is the last message line, whoever wrote it
                    var last = messages.LastOrDefault()?.Content?.Trim();
                    result.Add(new ChatInfo
                    {
                        FileName = fileName,
                        MessageCount = messages.Count,
                        LastMessage = string.IsNullOrEmpty(last) ? null : last,
                        LastModified = info.LastWriteTimeUtc.ToFileTimeUtc()
                    });
                }
                catch { }
            }
            return result.OrderByDescending(c => c.LastModified).ToList();
        }

        public async Task<Chat> LoadChatAsync(string characterName, string fileName)
        {
            var dir = GetChatDir(characterName);
            var path = FindChatFile(dir, fileName);
            if (path == null) return null;

            var messages = await LoadMessagesAsync(path);
            var chat = new Chat
            {
                FileName = fileName,
                CharacterName = characterName,
                Messages = messages,
                CreateDate = DateTimeOffset.FromFileTime(new FileInfo(path).CreationTimeUtc.ToFileTimeUtc())
            };

            // Load companion memory file if present
            var memPath = Path.Combine(dir, fileName + MemorySuffix);
            if (File.Exists(memPath))
            {
                try
                {
                    var memFile = await StorageFile.GetFileFromPathAsync(memPath);
                    var json = await FileIO.ReadTextAsync(memFile);
                    var obj = JObject.Parse(json);
                    chat.MemoryBlock = (string)obj["memory_block"] ?? "";
                    chat.SummarizedTurnCount = (int?)obj["summarized_turn_count"] ?? 0;
                }
                catch { }
            }

            return chat;
        }

        /// <summary>Persist the memory summary for a chat without rewriting the JSONL file.</summary>
        public async Task SaveChatMemoryAsync(string characterName, string fileName, string memoryBlock, int summarizedTurnCount)
        {
            var dir = GetChatDir(characterName);
            var memPath = Path.Combine(dir, fileName + MemorySuffix);
            var obj = new JObject
            {
                ["memory_block"] = memoryBlock ?? "",
                ["summarized_turn_count"] = summarizedTurnCount
            };
            var folder = await StorageFolder.GetFolderFromPathAsync(dir);
            var file = await folder.CreateFileAsync(Path.GetFileName(memPath), CreationCollisionOption.ReplaceExisting);
            await FileIO.WriteTextAsync(file, obj.ToString());
        }

        public async Task SaveChatAsync(string characterName, string fileName, List<ChatMessage> messages)
        {
            var dir = GetChatDir(characterName);
            // Keep writing to the file the chat was loaded from (legacy .json chats stay .json)
            var existing = FindChatFile(dir, fileName);
            var path = existing ?? Path.Combine(dir, fileName + ".jsonl");
            var lines = messages.Select(m => JsonConvert.SerializeObject(MessageToJObject(m)));
            var folder = await StorageFolder.GetFolderFromPathAsync(dir);
            var file = await folder.CreateFileAsync(Path.GetFileName(path), CreationCollisionOption.ReplaceExisting);
            await FileIO.WriteLinesAsync(file, lines);

            // Update DB record
            try
            {
                var now = DateTimeOffset.Now.ToUnixTimeSeconds();
                long created = now;
                try
                {
                    var prior = DatabaseHelper.Db.Find<ChatEntity>(fileName);
                    if (prior != null && prior.CreateDate > 0) created = prior.CreateDate;
                }
                catch { }
                DatabaseHelper.Db.InsertOrReplace(new ChatEntity
                {
                    FileName = fileName,
                    CharacterName = characterName,
                    CreateDate = created,
                    ModifyDate = now,
                    MessageCount = messages.Count
                });
            }
            catch { }
        }

        public async Task AppendMessageAsync(string characterName, string fileName, ChatMessage message)
        {
            var dir = GetChatDir(characterName);
            var path = FindChatFile(dir, fileName);
            if (path == null)
                path = Path.Combine(dir, fileName + ".jsonl");

            var line = JsonConvert.SerializeObject(MessageToJObject(message));
            var isNew = !File.Exists(path);

            if (isNew)
            {
                var folder = await StorageFolder.GetFolderFromPathAsync(dir);
                var file = await folder.CreateFileAsync(fileName + ".jsonl", CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(file, line + "\n");
            }
            else
            {
                var folder = await StorageFolder.GetFolderFromPathAsync(dir);
                var file = await folder.GetFileAsync(Path.GetFileName(path));
                await FileIO.AppendTextAsync(file, line + "\n");
            }

            try
            {
                var existing = DatabaseHelper.Db.Find<ChatEntity>(fileName);
                if (existing != null)
                {
                    existing.MessageCount++;
                    existing.ModifyDate = DateTimeOffset.Now.ToUnixTimeSeconds();
                    DatabaseHelper.Db.Update(existing);
                }
                else if (isNew)
                {
                    DatabaseHelper.Db.InsertOrReplace(new ChatEntity
                    {
                        FileName = fileName,
                        CharacterName = characterName,
                        CreateDate = DateTimeOffset.Now.ToUnixTimeSeconds(),
                        ModifyDate = DateTimeOffset.Now.ToUnixTimeSeconds(),
                        MessageCount = 1
                    });
                }
            }
            catch { }
        }

        public Task DeleteChatAsync(string characterName, string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return Task.CompletedTask;
            var dir = GetChatDir(characterName);
            var path = FindChatFile(dir, fileName);
            try { if (path != null && File.Exists(path)) File.Delete(path); } catch { }
            // The memory block belongs to the chat — remove it with the chat
            try
            {
                var memPath = Path.Combine(dir, fileName + MemorySuffix);
                if (File.Exists(memPath)) File.Delete(memPath);
            }
            catch { }
            try { DatabaseHelper.Db.Delete<ChatEntity>(fileName); } catch { }
            return Task.CompletedTask;
        }

        public string CreateChatFileName(string characterName) =>
            SanitizeName(characterName) + " - " + DateTime.UtcNow.ToString("yyyy-MM-ddTHH.mm.ss");

        /// <summary>
        /// Rename a chat file (and its memory companion + DB row). Returns the new file name
        /// (without extension), or the old one when nothing was renamed: missing file, blank
        /// name, or a chat with the new name already exists (collision — bail, like Android).
        /// </summary>
        public Task<string> RenameChatAsync(string characterName, string oldFileName, string newDisplayName)
        {
            try
            {
                var dir = GetChatDir(characterName);
                var oldPath = FindChatFile(dir, oldFileName);
                if (oldPath == null) return Task.FromResult(oldFileName);

                var safe = SanitizeName((newDisplayName ?? "").Trim()).Trim();
                // A user typing the extension should not end up with "name.jsonl.jsonl"
                if (safe.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
                    safe = safe.Substring(0, safe.Length - 6).Trim();
                if (safe.Length > 64) safe = safe.Substring(0, 64).Trim();
                if (string.IsNullOrWhiteSpace(safe) || safe == oldFileName)
                    return Task.FromResult(oldFileName);

                var ext = Path.GetExtension(oldPath);
                var newPath = Path.Combine(dir, safe + ext);
                if (File.Exists(newPath) || FindChatFile(dir, safe) != null)
                    return Task.FromResult(oldFileName);

                File.Move(oldPath, newPath);

                try
                {
                    var oldMem = Path.Combine(dir, oldFileName + MemorySuffix);
                    var newMem = Path.Combine(dir, safe + MemorySuffix);
                    if (File.Exists(oldMem) && !File.Exists(newMem)) File.Move(oldMem, newMem);
                }
                catch { }

                try
                {
                    var entity = DatabaseHelper.Db.Find<ChatEntity>(oldFileName);
                    if (entity != null)
                    {
                        DatabaseHelper.Db.Delete<ChatEntity>(oldFileName);
                        entity.FileName = safe;
                        DatabaseHelper.Db.InsertOrReplace(entity);
                    }
                }
                catch { }

                return Task.FromResult(safe);
            }
            catch
            {
                return Task.FromResult(oldFileName);
            }
        }

        /// <summary>
        /// Fork a chat: creates a new chat file holding the given messages (0..upToIndex of the
        /// source chat) and returns its file name. The source chat is left untouched.
        /// </summary>
        public async Task<string> ForkChatAsync(string characterName, List<ChatMessage> messages)
        {
            var dir = GetChatDir(characterName);
            var baseName = CreateChatFileName(characterName);
            var newFileName = baseName;
            // Two forks inside the same second must not overwrite each other
            var n = 2;
            while (FindChatFile(dir, newFileName) != null)
                newFileName = baseName + " (" + (n++) + ")";

            // Fresh ids so the fork never shares message identity with its source
            var copies = (messages ?? new List<ChatMessage>()).Select(m =>
            {
                var c = m.Clone();
                c.Id = Guid.NewGuid().ToString();
                return c;
            }).ToList();

            await SaveChatAsync(characterName, newFileName, copies);
            return newFileName;
        }

        // ── Serialization ────────────────────────────────────────────────────────

        private async Task<List<ChatMessage>> LoadMessagesAsync(string path)
        {
            var messages = new List<ChatMessage>();
            var file = await StorageFile.GetFileFromPathAsync(path);
            var lines = await FileIO.ReadLinesAsync(file);
            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var obj = JObject.Parse(line);
                    // Skip ST-format header line (has user_name/character_name, no message content)
                    if (obj["user_name"] != null || obj["character_name"] != null) continue;
                    messages.Add(ParseMessageJObject(obj));
                }
                catch { }
            }
            return messages;
        }

        /// <summary>Android's senderAvatar is the card file name with ".png"; this app stores it without.</summary>
        private static string AndroidSenderAvatar(JObject obj)
        {
            var avatar = (string)obj["senderAvatar"];
            if (string.IsNullOrEmpty(avatar)) return null;
            return avatar.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                ? avatar.Substring(0, avatar.Length - 4)
                : avatar;
        }

        private ChatMessage ParseMessageJObject(JObject obj)
        {
            // ST compat: "mes" is the Android/SillyTavern field; "content" is native UWP
            var content = (string)obj["content"] ?? (string)obj["mes"] ?? "";

            // ST compat: "send_date" is Android format ("yyyy-MM-dd HH:mm:ss"); "timestamp" is native ISO 8601
            DateTimeOffset timestamp;
            var tsToken = obj["timestamp"];
            if (tsToken != null && (tsToken.Type == JTokenType.Integer || tsToken.Type == JTokenType.Float))
            {
                // Android group chats: milliseconds since 1970
                try { timestamp = DateTimeOffset.FromUnixTimeMilliseconds((long)tsToken).ToLocalTime(); }
                catch { timestamp = DateTimeOffset.Now; }
            }
            else if (tsToken != null && tsToken.Type == JTokenType.Date)
            {
                try { timestamp = tsToken.ToObject<DateTimeOffset>(); }
                catch { timestamp = DateTimeOffset.Now; }
            }
            else if (tsToken != null && DateTimeOffset.TryParse((string)tsToken, out var ts))
                timestamp = ts;
            else if (obj["send_date"] != null && DateTimeOffset.TryParse((string)obj["send_date"], out var sd))
                timestamp = sd;
            else
                timestamp = DateTimeOffset.Now;

            // Android group chats (GroupChatMessage) use camelCase: isUser, isSystem, senderName,
            // senderAvatar (with .png), imagePath. Read them when the native fields are absent.
            var isUser = (bool?)obj["is_user"] ?? (bool?)obj["isUser"] ?? false;
            // ST compat: Android writes "is_system" for narrator lines
            var isNarrator = (bool?)obj["is_narrator"] ?? (bool?)obj["is_system"] ?? (bool?)obj["isSystem"] ?? false;

            // Android/ST keep per-message extras under "extra"; native UWP writes them top-level
            var extra = obj["extra"] as JObject;
            string Extra(string key) => (string)obj[key] ?? (extra != null ? (string)extra[key] : null);

            // ST compat: "name" is the Android sender field; only use for AI (non-narrator) messages
            var sender = (string)obj["sender_name"] ?? (string)obj["senderName"];
            if (sender == null && !isUser && !isNarrator) sender = (string)obj["name"];

            var msg = new ChatMessage
            {
                Id = (string)obj["id"] ?? Guid.NewGuid().ToString(),
                Content = content,
                IsUser = isUser,
                IsNarrator = isNarrator,
                Timestamp = timestamp,
                SenderName = sender,
                SenderAvatar = (string)obj["sender_avatar"] ?? AndroidSenderAvatar(obj),
                ImagePath = Extra("image_path") ?? (string)obj["imagePath"],
                RawContent = Extra("raw_content"),
                Reasoning = Extra("reasoning"),
                IntegritySlug = (string)obj["slug"] ?? (extra != null ? (string)extra["slug"] : null),
                ExtensionHeaders = ParseExtensionHeaders(obj, extra)
            };

            // Swipes (alternate responses). Native field first, then SillyTavern's "swipes"/"swipe_id".
            try
            {
                var swipes = (obj["alternates"] as JArray) ?? (obj["swipes"] as JArray);
                if (swipes != null && swipes.Count > 1)
                {
                    msg.Alternates = swipes.Select(s => (string)s ?? "").ToList();
                    var idx = (int?)obj["swipe_index"] ?? (int?)obj["swipe_id"] ?? (msg.Alternates.Count - 1);
                    if (idx < 0 || idx >= msg.Alternates.Count) idx = msg.Alternates.Count - 1;
                    msg.CurrentSwipeIndex = idx;
                }
            }
            catch { }

            // Per-chat Author's Note (only ever present on the first message)
            try
            {
                if (obj["chat_metadata"] is JObject meta)
                {
                    msg.ChatMetadata = new ChatMessageMetadata
                    {
                        NotePrompt = (string)meta["note_prompt"],
                        NoteInterval = (int?)meta["note_interval"],
                        NoteDepth = (int?)meta["note_depth"],
                        NotePosition = (int?)meta["note_position"],
                        NoteRole = (int?)meta["note_role"]
                    };
                }
            }
            catch { }

            return msg;
        }

        /// <summary>Parse extension headers, with backwards compat for the old single-header format.</summary>
        private static List<MessageHeaderEntry> ParseExtensionHeaders(JObject obj, JObject extra)
        {
            var result = new List<MessageHeaderEntry>();
            try
            {
                var arr = (obj["extension_headers"] as JArray)
                          ?? (extra != null ? extra["extension_headers"] as JArray : null);
                if (arr != null)
                {
                    foreach (var elem in arr)
                    {
                        if (!(elem is JObject h)) continue;
                        var text = (string)h["text"];
                        if (text == null) continue;
                        result.Add(new MessageHeaderEntry
                        {
                            Text = text,
                            ExtensionId = (string)h["ext"] ?? "",
                            CollapsibleText = (string)h["collapsible"] ?? ""
                        });
                    }
                    return result;
                }

                var oldHeader = extra != null ? (string)extra["extension_header"] : null;
                if (!string.IsNullOrWhiteSpace(oldHeader))
                {
                    result.Add(new MessageHeaderEntry
                    {
                        Text = oldHeader,
                        ExtensionId = (string)extra["extension_header_owner"] ?? ""
                    });
                }
            }
            catch { }
            return result;
        }

        private JObject MessageToJObject(ChatMessage m)
        {
            var obj = new JObject
            {
                ["id"] = m.Id,
                ["content"] = m.Content ?? "",
                ["is_user"] = m.IsUser,
                ["timestamp"] = m.Timestamp.ToString("o")
            };
            if (m.IsNarrator) obj["is_narrator"] = true;
            if (m.SenderName != null) obj["sender_name"] = m.SenderName;
            if (m.SenderAvatar != null) obj["sender_avatar"] = m.SenderAvatar;
            if (m.ImagePath != null) obj["image_path"] = m.ImagePath;
            if (m.IntegritySlug != null) obj["slug"] = m.IntegritySlug;
            if (m.RawContent != null) obj["raw_content"] = m.RawContent;
            if (!string.IsNullOrEmpty(m.Reasoning)) obj["reasoning"] = m.Reasoning;

            if (m.ExtensionHeaders != null && m.ExtensionHeaders.Count > 0)
            {
                var arr = new JArray();
                foreach (var entry in m.ExtensionHeaders)
                {
                    var h = new JObject
                    {
                        ["text"] = entry.Text ?? "",
                        ["ext"] = entry.ExtensionId ?? ""
                    };
                    if (!string.IsNullOrWhiteSpace(entry.CollapsibleText))
                        h["collapsible"] = entry.CollapsibleText;
                    arr.Add(h);
                }
                obj["extension_headers"] = arr;
            }

            if (m.Alternates != null && m.Alternates.Count > 1)
            {
                // Keep the visible swipe in sync with the content before writing
                var alts = new List<string>(m.Alternates);
                if (m.CurrentSwipeIndex >= 0 && m.CurrentSwipeIndex < alts.Count)
                    alts[m.CurrentSwipeIndex] = m.Content ?? "";
                obj["alternates"] = new JArray(alts);
                obj["swipe_index"] = m.CurrentSwipeIndex;
            }

            var meta = m.ChatMetadata;
            if (meta != null && (meta.NotePrompt != null || meta.NoteInterval != null || meta.NoteDepth != null
                                 || meta.NotePosition != null || meta.NoteRole != null))
            {
                var mo = new JObject();
                if (meta.NotePrompt != null) mo["note_prompt"] = meta.NotePrompt;
                if (meta.NoteInterval != null) mo["note_interval"] = meta.NoteInterval.Value;
                if (meta.NoteDepth != null) mo["note_depth"] = meta.NoteDepth.Value;
                if (meta.NotePosition != null) mo["note_position"] = meta.NotePosition.Value;
                if (meta.NoteRole != null) mo["note_role"] = meta.NoteRole.Value;
                obj["chat_metadata"] = mo;
            }
            return obj;
        }

        // ── Helpers ──────────────────────────────────────────────────────────────

        private string FindChatFile(string dir, string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return null;
            var jsonl = Path.Combine(dir, fileName + ".jsonl");
            if (File.Exists(jsonl)) return jsonl;
            var json = Path.Combine(dir, fileName + ".json");
            if (File.Exists(json)) return json;
            return null;
        }

        private static string SanitizeName(string name) =>
            string.Concat((name ?? "").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
    }
}
