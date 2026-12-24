using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Windows.Storage;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PocketTavern.UWP;
using PocketTavern.UWP.Models;
using PocketTavern.UWP.Services;

namespace PocketTavern.UWP.Data
{
    /// <summary>
    /// Stores character data as JSON files in LocalFolder\characters\{fileName}.json (a V2 card
    /// plus a few app-only fields). The picture is LocalFolder\characters\avatars\{fileName}.png.
    /// "fileName" is the file stem without extension and is the character's key everywhere.
    /// </summary>
    public class CharacterStorage
    {
        private readonly string _charsDir;
        private readonly string _avatarsDir;

        public CharacterStorage()
        {
            var localPath = ApplicationData.Current.LocalFolder.Path;
            _charsDir = Path.Combine(localPath, "characters");
            _avatarsDir = Path.Combine(localPath, "characters", "avatars");
            Directory.CreateDirectory(_charsDir);
            Directory.CreateDirectory(_avatarsDir);
        }

        // ── Read ─────────────────────────────────────────────────────────────────

        /// <summary>Returns all characters, favorites first, then by name.</summary>
        public async Task<List<Character>> GetAllCharactersAsync()
        {
            var list = await IoTask.Run(() =>
            {
                var result = new List<Character>();
                foreach (var file in Directory.GetFiles(_charsDir, "*.json"))
                {
                    try
                    {
                        var ch = ReadCharacterFile(file);
                        if (ch != null) result.Add(ch);
                    }
                    catch { }
                }
                return result;
            });
            return list
                .OrderByDescending(c => c.IsFavorite)
                .ThenBy(c => c.Name ?? "", StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public async Task<Character> GetCharacterAsync(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return null;
            var path = JsonPath(fileName);
            return await IoTask.Run(() =>
            {
                if (!File.Exists(path)) return null;
                try { return ReadCharacterFile(path); }
                catch (Exception ex)
                {
                    DebugLogger.LogError("CharacterStorage", "Failed to read " + fileName, ex);
                    return null;
                }
            });
        }

        /// <summary>Display name for a character file, read synchronously. Null when unknown.</summary>
        public string GetCharacterNameSync(string fileName)
        {
            try
            {
                if (string.IsNullOrEmpty(fileName)) return null;
                var path = JsonPath(fileName);
                if (!File.Exists(path)) return null;
                var obj = JObject.Parse(File.ReadAllText(path));
                var data = obj["data"] as JObject ?? obj;
                return Str(data, "name");
            }
            catch { return null; }
        }

        public bool CharacterExists(string fileName)
            => !string.IsNullOrEmpty(fileName) && File.Exists(JsonPath(fileName));

        private Character ReadCharacterFile(string path)
        {
            var ch = ParseCardJson(File.ReadAllText(path));
            if (ch == null) return null;
            // The file stem is the key — a copied or restored file may carry a stale "avatar"
            var stem = Path.GetFileNameWithoutExtension(path);
            ch.Avatar = stem;
            if (string.IsNullOrEmpty(ch.Name)) ch.Name = stem;
            var notesPath = Path.Combine(_charsDir, stem + ".notes.txt");
            ch.Notes = File.Exists(notesPath) ? File.ReadAllText(notesPath) : "";
            return ch;
        }

        // ── Write ────────────────────────────────────────────────────────────────

        /// <summary>
        /// Save a character. Fields the app does not edit (creator, version, other frontends'
        /// extensions, and an embedded lorebook the caller did not load) are carried over from
        /// the file already on disk, so an edit never strips them.
        /// </summary>
        public async Task SaveCharacterAsync(string fileName, Character character)
        {
            if (string.IsNullOrEmpty(fileName) || character == null) return;

            Character existing = null;
            try { existing = await GetCharacterAsync(fileName); } catch { }
            if (existing != null)
            {
                // A character object that was not loaded from disk (ExtensionsJson == null) does
                // not know these; one that was loaded keeps what the caller set, blank included.
                if (character.ExtensionsJson == null)
                {
                    character.ExtensionsJson = existing.ExtensionsJson;
                    if (string.IsNullOrEmpty(character.Creator)) character.Creator = existing.Creator;
                    if (string.IsNullOrEmpty(character.CharacterVersion)) character.CharacterVersion = existing.CharacterVersion;
                }
                if (string.IsNullOrEmpty(character.CharacterBookJson) && character.HasCharacterBook
                    && !string.IsNullOrEmpty(existing.CharacterBookJson))
                    character.CharacterBookJson = existing.CharacterBookJson;
            }

            await WriteCharacterAsync(fileName, character);
        }

        private async Task WriteCharacterAsync(string fileName, Character character)
        {
            character.Avatar = fileName;
            SyncBookFlags(character);
            var json = BuildStoredJson(character);
            var path = JsonPath(fileName);
            var notesPath = Path.Combine(_charsDir, fileName + ".notes.txt");
            var notes = character.Notes ?? "";
            await IoTask.Run(() =>
            {
                Directory.CreateDirectory(_charsDir);
                File.WriteAllText(path, json);
                if (notes.Length == 0)
                {
                    if (File.Exists(notesPath)) File.Delete(notesPath);
                }
                else
                {
                    File.WriteAllText(notesPath, notes);
                }
            });
            UpsertEntity(fileName, character);
        }

        /// <summary>
        /// Create a new character under a file name that does not collide with an existing
        /// one. <paramref name="avatarBytes"/> may be any image format, or null for none.
        /// Returns the file name.
        /// </summary>
        public async Task<string> CreateCharacterAsync(Character character, byte[] avatarBytes)
        {
            if (character == null) throw new ArgumentNullException(nameof(character));
            var baseName = SanitizeFileName(character.Name);
            if (baseName.Length == 0) baseName = "character";
            var fileName = UniqueCharacterFileName(baseName);
            if (avatarBytes != null && avatarBytes.Length > 0)
                await SetAvatarAsync(fileName, avatarBytes);
            if (character.ExtensionsJson == null) character.ExtensionsJson = "";
            await WriteCharacterAsync(fileName, character);
            return fileName;
        }

        /// <summary>Flip the favorite flag without touching anything else.</summary>
        public async Task SetFavoriteAsync(string fileName, bool favorite)
        {
            var ch = await GetCharacterAsync(fileName);
            if (ch == null) return;
            ch.IsFavorite = favorite;
            await WriteCharacterAsync(fileName, ch);
        }

        /// <summary>Delete a character, its notes, its picture and all of its chats.</summary>
        public async Task DeleteCharacterAsync(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return;

            // Resolve the display name before the file is gone — chats are filed under it
            var displayName = GetCharacterNameSync(fileName);
            if (string.IsNullOrEmpty(displayName)) displayName = fileName;

            await IoTask.Run(() =>
            {
                var jsonPath = JsonPath(fileName);
                if (File.Exists(jsonPath)) File.Delete(jsonPath);

                var notesPath = Path.Combine(_charsDir, fileName + ".notes.txt");
                if (File.Exists(notesPath)) File.Delete(notesPath);

                var avatarPath = GetAvatarPath(fileName);
                if (File.Exists(avatarPath)) File.Delete(avatarPath);

                try
                {
                    var chatDir = App.Chats?.GetChatDir(displayName);
                    if (!string.IsNullOrEmpty(chatDir) && Directory.Exists(chatDir))
                        Directory.Delete(chatDir, true);
                }
                catch (Exception ex)
                {
                    DebugLogger.LogError("CharacterStorage", "Could not delete chats for " + displayName, ex);
                }
            });

            try { DatabaseHelper.Db.Delete<CharacterEntity>(fileName); } catch { }
        }

        /// <summary>
        /// Detach a deleted lorebook from every character that referenced it. A character
        /// with no such link is simply unaffected.
        /// </summary>
        public async Task ClearAttachedWorldInfoAsync(string lorebookName)
        {
            if (string.IsNullOrEmpty(lorebookName)) return;
            var all = await GetAllCharactersAsync();
            foreach (var ch in all)
            {
                if (!string.Equals(ch.AttachedWorldInfo, lorebookName, StringComparison.OrdinalIgnoreCase)) continue;
                ch.AttachedWorldInfo = null;
                try { await WriteCharacterAsync(ch.Avatar, ch); }
                catch (Exception ex)
                {
                    DebugLogger.LogError("CharacterStorage", "Could not detach lorebook from " + ch.Avatar, ex);
                }
            }
        }

        // ── Notes ────────────────────────────────────────────────────────────────

        public async Task<string> GetNotesAsync(string fileName)
        {
            var path = Path.Combine(_charsDir, fileName + ".notes.txt");
            return await IoTask.Run(() => File.Exists(path) ? File.ReadAllText(path) : "");
        }

        public async Task SaveNotesAsync(string fileName, string notes)
        {
            var path = Path.Combine(_charsDir, fileName + ".notes.txt");
            await IoTask.Run(() =>
            {
                if (string.IsNullOrEmpty(notes))
                {
                    if (File.Exists(path)) File.Delete(path);
                }
                else
                {
                    File.WriteAllText(path, notes);
                }
            });
        }

        // ── Avatars ──────────────────────────────────────────────────────────────

        public string GetAvatarPath(string fileName) =>
            Path.Combine(_avatarsDir, StripImageExtension(fileName) + ".png");

        /// <summary>
        /// True when the character has a real picture. The tiny placeholder images older
        /// builds wrote when a card had no icon do not count.
        /// </summary>
        public bool AvatarExists(string fileName)
        {
            try
            {
                if (string.IsNullOrEmpty(fileName)) return false;
                var info = new FileInfo(GetAvatarPath(fileName));
                return info.Exists && info.Length > PlaceholderMaxBytes;
            }
            catch { return false; }
        }

        // A 1x1 PNG is about 70 bytes and the blank 100x100 one is 119; no real picture is this small.
        private const long PlaceholderMaxBytes = 160;

        /// <summary>
        /// Store a character's picture. Any image the device can decode (PNG, JPEG, GIF, BMP,
        /// WebP) is converted to PNG with its EXIF rotation applied.
        /// </summary>
        public async Task SetAvatarAsync(string fileName, byte[] imageBytes)
        {
            if (string.IsNullOrEmpty(fileName) || imageBytes == null || imageBytes.Length == 0) return;
            var png = await ImageUtil.NormalizeToPngAsync(imageBytes);
            if (png == null)
            {
                if (!PngCharacterCard.IsPng(imageBytes))
                    throw new Exception("This image could not be read.");
                png = imageBytes;
            }
            var path = GetAvatarPath(fileName);
            await IoTask.Run(() =>
            {
                Directory.CreateDirectory(_avatarsDir);
                File.WriteAllBytes(path, png);
            });
        }

        public async Task<byte[]> GetAvatarBytesAsync(string fileName)
        {
            var path = GetAvatarPath(fileName);
            return await IoTask.Run(() => File.Exists(path) ? File.ReadAllBytes(path) : null);
        }

        public async Task DeleteAvatarAsync(string fileName)
        {
            var path = GetAvatarPath(fileName);
            await IoTask.Run(() => { if (File.Exists(path)) File.Delete(path); });
        }

        /// <summary>
        /// Copies an image file picked by the user into the avatars folder. The stored file is
        /// always "{stem}.png" whatever extension <paramref name="destFileName"/> carries.
        /// </summary>
        public async Task CopyAvatarAsync(string sourcePath, string destFileName)
        {
            var sourceFile = await StorageFile.GetFileFromPathAsync(sourcePath);
            var bytes = await ReadStorageFileAsync(sourceFile);
            await SetAvatarAsync(StripImageExtension(destFileName), bytes);
        }

        /// <summary>Saves raw image bytes (e.g. from AI generation) as the picture for a character.</summary>
        public Task SaveAvatarFromBytesAsync(byte[] bytes, string destFileName)
            => SetAvatarAsync(StripImageExtension(destFileName), bytes);

        private static string StripImageExtension(string name)
        {
            if (string.IsNullOrEmpty(name)) return name ?? "";
            foreach (var ext in new[] { ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp" })
            {
                if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                    return name.Substring(0, name.Length - ext.Length);
            }
            return name;
        }

        // ── DB sync ──────────────────────────────────────────────────────────────

        private void UpsertEntity(string fileName, Character ch)
        {
            try
            {
                var entity = new CharacterEntity
                {
                    FileName = fileName,
                    Name = ch.Name,
                    Tags = JsonConvert.SerializeObject(ch.Tags),
                    IsFavorite = ch.IsFavorite,
                    LastChatDate = 0,
                    HasCharacterBook = ch.HasCharacterBook,
                    UseAvatarForImageGen = ch.UseAvatarForImageGen
                };
                DatabaseHelper.Db.InsertOrReplace(entity);
            }
            catch { }
        }

        // ── JSON — SillyTavern V2 card format ────────────────────────────────────

        /// <summary>
        /// Parse a card JSON string: a V2/V3 wrapper ({ spec, data }), bare V1 fields, or this
        /// app's stored form. Tolerates the wild variants (book entries as array or object,
        /// entry position as string or int, Author's Note in extensions.depth_prompt).
        /// Returns null when the text is not a JSON object.
        /// </summary>
        public static Character ParseCardJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            JObject obj;
            try { obj = JObject.Parse(json); }
            catch { return null; }

            // Support both flat and nested formats
            var data = obj["data"] as JObject ?? obj;
            var extensions = data["extensions"] as JObject;

            var book = BookFormat.NormalizeBook(data["character_book"]);
            var depthObj = extensions?["depth_prompt"] as JObject;

            var ch = new Character
            {
                Name = Str(data, "name") ?? Str(data, "char_name") ?? "",
                Avatar = Str(data, "avatar"),
                Description = Str(data, "description") ?? "",
                Personality = Str(data, "personality") ?? "",
                Scenario = Str(data, "scenario") ?? "",
                FirstMessage = Str(data, "first_mes") ?? Str(data, "firstMessage") ?? "",
                MessageExample = Str(data, "mes_example") ?? Str(data, "messageExample") ?? "",
                CreatorNotes = Str(data, "creator_notes") ?? Str(data, "creatorNotes") ?? Str(data, "creatorcomment") ?? "",
                SystemPrompt = Str(data, "system_prompt") ?? Str(data, "systemPrompt") ?? "",
                Tags = StrList(data["tags"]),
                AlternateGreetings = StrList(data["alternate_greetings"], false),
                PostHistoryInstructions = Str(data, "post_history_instructions") ?? Str(data, "postHistoryInstructions") ?? "",
                Creator = Str(data, "creator") ?? "",
                CharacterVersion = Str(data, "character_version") ?? "",
                // App-side fields (flat) win; otherwise the ST V2 extensions form
                DepthPrompt = Str(data, "depth_prompt") ?? Str(data, "depthPrompt") ?? Str(depthObj, "prompt") ?? "",
                DepthPromptDepth = Int(data?["depth_prompt_depth"]) ?? Int(depthObj?["depth"]) ?? 4,
                DepthPromptRole = NonBlank(Str(data, "depth_prompt_role")) ?? NonBlank(Str(depthObj, "role")) ?? "system",
                Talkativeness = Float(data["talkativeness"]) ?? Float(extensions?["talkativeness"]) ?? 0.5f,
                IsFavorite = Bool(data["fav"]) ?? false,
                UseAvatarForImageGen = Bool(data["use_avatar_for_image_gen"]) ?? true,
                AttachedWorldInfo = NonBlank(Str(data, "attached_world_info")),
                HasCharacterBook = book != null,
                CharacterBookJson = book?.ToString(Formatting.None) ?? "",
                CharacterBookEntryCount = (book?["entries"] as JArray)?.Count ?? 0,
                LoreHints = Str(extensions, "pockettavern_lore_hints") ?? "",
                ExtensionsJson = extensions?.ToString(Formatting.None) ?? ""
            };
            return ch;
        }

        /// <summary>The JSON this app keeps on disk: a V2 card plus app-only fields.</summary>
        private static string BuildStoredJson(Character ch)
        {
            var dataObj = BuildCardData(ch);

            // App-only fields. They sit next to the card fields so older builds still read them.
            dataObj["avatar"] = ch.Avatar;
            dataObj["depth_prompt"] = ch.DepthPrompt ?? "";
            dataObj["depth_prompt_depth"] = ch.DepthPromptDepth;
            dataObj["depth_prompt_role"] = string.IsNullOrWhiteSpace(ch.DepthPromptRole) ? "system" : ch.DepthPromptRole;
            dataObj["talkativeness"] = ch.Talkativeness;
            dataObj["fav"] = ch.IsFavorite;
            dataObj["use_avatar_for_image_gen"] = ch.UseAvatarForImageGen;
            if (!string.IsNullOrEmpty(ch.AttachedWorldInfo))
                dataObj["attached_world_info"] = ch.AttachedWorldInfo;

            var root = new JObject
            {
                ["spec"] = "chara_card_v2",
                ["spec_version"] = "2.0",
                ["data"] = dataObj
            };
            return root.ToString(Formatting.Indented);
        }

        /// <summary>
        /// A spec-shaped V2 card for this character, as SillyTavern and the Android app read
        /// it. Used for PNG export and backups.
        /// </summary>
        public static string BuildExportCardJson(Character ch, JObject extraExtensions = null)
        {
            var dataObj = BuildCardData(ch);
            if (extraExtensions != null)
            {
                var ext = dataObj["extensions"] as JObject;
                foreach (var p in extraExtensions.Properties())
                    ext[p.Name] = p.Value;
            }
            var root = new JObject
            {
                ["spec"] = "chara_card_v2",
                ["spec_version"] = "2.0",
                ["data"] = dataObj
            };
            return root.ToString(Formatting.None);
        }

        private static JObject BuildCardData(Character ch)
        {
            var dataObj = new JObject
            {
                ["name"] = ch.Name ?? "",
                ["description"] = ch.Description ?? "",
                ["personality"] = ch.Personality ?? "",
                ["scenario"] = ch.Scenario ?? "",
                ["first_mes"] = ch.FirstMessage ?? "",
                ["mes_example"] = ch.MessageExample ?? "",
                ["creator_notes"] = ch.CreatorNotes ?? "",
                ["system_prompt"] = ch.SystemPrompt ?? "",
                ["post_history_instructions"] = ch.PostHistoryInstructions ?? "",
                ["alternate_greetings"] = JArray.FromObject(ch.AlternateGreetings ?? new List<string>()),
                ["character_version"] = ch.CharacterVersion ?? "",
                ["tags"] = JArray.FromObject(ch.Tags ?? new List<string>()),
                ["creator"] = ch.Creator ?? ""
            };

            if (!string.IsNullOrEmpty(ch.CharacterBookJson))
            {
                try
                {
                    var book = BookFormat.NormalizeBook(JToken.Parse(ch.CharacterBookJson));
                    if (book != null) dataObj["character_book"] = book;
                }
                catch { }
            }

            // Start from whatever other frontends stored, then write the fields this app edits
            JObject ext = null;
            if (!string.IsNullOrEmpty(ch.ExtensionsJson))
            {
                try { ext = JObject.Parse(ch.ExtensionsJson); } catch { }
            }
            if (ext == null) ext = new JObject();

            if (!string.IsNullOrWhiteSpace(ch.LoreHints)) ext["pockettavern_lore_hints"] = ch.LoreHints;
            else ext.Remove("pockettavern_lore_hints");

            // Author's Note lives in extensions.depth_prompt (ST V2)
            if (!string.IsNullOrWhiteSpace(ch.DepthPrompt))
            {
                ext["depth_prompt"] = new JObject
                {
                    ["prompt"] = ch.DepthPrompt,
                    ["depth"] = ch.DepthPromptDepth,
                    ["role"] = string.IsNullOrWhiteSpace(ch.DepthPromptRole) ? "system" : ch.DepthPromptRole
                };
            }
            else ext.Remove("depth_prompt");

            ext["talkativeness"] = ch.Talkativeness.ToString(CultureInfo.InvariantCulture);

            dataObj["extensions"] = ext;
            return dataObj;
        }

        private static void SyncBookFlags(Character ch)
        {
            if (string.IsNullOrEmpty(ch.CharacterBookJson))
            {
                ch.HasCharacterBook = false;
                ch.CharacterBookEntryCount = 0;
                return;
            }
            try
            {
                var book = BookFormat.NormalizeBook(JToken.Parse(ch.CharacterBookJson));
                ch.HasCharacterBook = book != null;
                ch.CharacterBookEntryCount = (book?["entries"] as JArray)?.Count ?? 0;
            }
            catch
            {
                ch.HasCharacterBook = false;
                ch.CharacterBookEntryCount = 0;
            }
        }

        // ── Tolerant JSON readers ────────────────────────────────────────────────

        private static string Str(JObject obj, string key)
        {
            if (obj == null) return null;
            var t = obj[key];
            if (t == null) return null;
            switch (t.Type)
            {
                case JTokenType.Null:
                case JTokenType.Undefined:
                case JTokenType.Object:
                case JTokenType.Array:
                    return null;
                case JTokenType.String:
                    return (string)t;
                default:
                    return t.ToString();
            }
        }

        private static string NonBlank(string s) => string.IsNullOrWhiteSpace(s) ? null : s;

        private static int? Int(JToken t)
        {
            if (t == null) return null;
            try
            {
                if (t.Type == JTokenType.Integer) return (int)t;
                if (t.Type == JTokenType.Float) return (int)(double)t;
                if (t.Type == JTokenType.String &&
                    double.TryParse((string)t, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                    return (int)d;
            }
            catch { }
            return null;
        }

        private static float? Float(JToken t)
        {
            if (t == null) return null;
            try
            {
                if (t.Type == JTokenType.Integer || t.Type == JTokenType.Float) return (float)(double)t;
                if (t.Type == JTokenType.String &&
                    float.TryParse((string)t, NumberStyles.Float, CultureInfo.InvariantCulture, out var f))
                    return f;
            }
            catch { }
            return null;
        }

        private static bool? Bool(JToken t)
        {
            if (t == null) return null;
            try
            {
                if (t.Type == JTokenType.Boolean) return (bool)t;
                if (t.Type == JTokenType.Integer) return (long)t != 0;
                if (t.Type == JTokenType.String && bool.TryParse((string)t, out var b)) return b;
            }
            catch { }
            return null;
        }

        private static List<string> StrList(JToken t, bool splitCommas = true)
        {
            var list = new List<string>();
            if (t == null) return list;
            if (t is JArray arr)
            {
                foreach (var el in arr)
                {
                    if (el == null || el.Type == JTokenType.Null || el.Type == JTokenType.Object || el.Type == JTokenType.Array) continue;
                    list.Add(el.Type == JTokenType.String ? (string)el : el.ToString());
                }
            }
            else if (t.Type == JTokenType.String)
            {
                var s = (string)t;
                if (string.IsNullOrWhiteSpace(s)) return list;
                if (splitCommas)
                {
                    foreach (var part in s.Split(','))
                        if (!string.IsNullOrWhiteSpace(part)) list.Add(part.Trim());
                }
                else list.Add(s);
            }
            return list;
        }

        // ── Card import (PNG / charx / JSON) ─────────────────────────────────────

        /// <summary>
        /// Import a character card picked by the user (.png, .charx or .json). Never
        /// overwrites: a taken name gets _2, _3, ... Returns the new character's file name.
        /// Throws with a readable message when the file holds no card.
        /// </summary>
        public async Task<string> ImportCharacterCardAsync(StorageFile file)
        {
            var bytes = await ReadStorageFileAsync(file);
            return await ImportCharacterCardBytesAsync(bytes);
        }

        /// <summary>
        /// Import a character card from raw bytes (e.g. fetched from a card site): PNG with an
        /// embedded card, charx, or a card JSON file. Never overwrites an existing character.
        /// </summary>
        public async Task<string> ImportCharacterCardBytesAsync(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0)
                throw new Exception("Cannot read file");

            bool isPng = PngCharacterCard.IsPng(bytes);
            DebugLogger.Log("CharacterStorage: importBytes " + bytes.Length + " bytes, isPng=" + isPng);

            if (isPng)
            {
                var json = PngCharacterCard.ExtractCardJson(bytes);
                var ch = json != null ? ParseCardJson(json) : null;
                if (ch == null) throw new Exception("PNG has no embedded character data");
                return await StoreImportedAsync(ch, bytes, null);
            }

            if (CharxParser.FindZipOffset(bytes) >= 0)
                return await ImportCharxAsync(bytes, null);

            if (LooksLikeJson(bytes))
            {
                var ch = ParseCardJson(DecodeUtf8(bytes));
                if (ch == null || string.IsNullOrWhiteSpace(ch.Name))
                    throw new Exception("This file is not a character card.");
                return await StoreImportedAsync(ch, null, null);
            }

            throw new Exception("PNG has no embedded character data");
        }

        /// <summary>
        /// Save a downloaded card under a given name, replacing a character of the same file
        /// name (used by importers that re-download the same card). Accepts PNG, charx and
        /// JSON; a PNG without a card becomes a character with just the name and picture.
        /// Returns the file name, or null when there was nothing to save.
        /// </summary>
        public async Task<string> ImportCharacterFromBytesAsync(string displayName, byte[] pngBytes)
        {
            if (string.IsNullOrWhiteSpace(displayName) || pngBytes == null || pngBytes.Length == 0)
                return null;

            var fileName = SanitizeFileName(StripImageExtension(displayName));
            if (fileName.Length == 0) fileName = "imported_character";

            if (!PngCharacterCard.IsPng(pngBytes))
            {
                if (CharxParser.FindZipOffset(pngBytes) >= 0)
                    return await ImportCharxAsync(pngBytes, fileName);
                if (LooksLikeJson(pngBytes))
                {
                    var parsed = ParseCardJson(DecodeUtf8(pngBytes));
                    if (parsed == null) return null;
                    if (string.IsNullOrEmpty(parsed.Name)) parsed.Name = displayName;
                    return await StoreImportedAsync(parsed, null, fileName);
                }
            }

            Character character = null;
            try
            {
                var json = PngCharacterCard.ExtractCardJson(pngBytes);
                if (json != null) character = ParseCardJson(json);
            }
            catch { }

            if (character == null)
                character = new Character { Name = displayName };
            if (string.IsNullOrEmpty(character.Name))
                character.Name = displayName;

            return await StoreImportedAsync(character, pngBytes, fileName);
        }

        private async Task<string> ImportCharxAsync(byte[] bytes, string forcedFileName)
        {
            DebugLogger.Log("CharacterStorage: parsing charx (" + bytes.Length + " bytes)");

            var parsed = await IoTask.Run(() =>
            {
                using (var archive = CharxParser.Open(bytes))
                {
                    var ch = ParseCardJson(archive.CardJson);
                    if (ch == null) throw new InvalidDataException("card.json in charx is not a character card");
                    if (string.IsNullOrWhiteSpace(ch.Name)) ch.Name = "imported_character";
                    var result = new CharxImport { Character = ch, Icon = archive.ReadIcon() };
                    result.SpriteFiles = archive.ExtractSprites(App.Sprites.Dir(ch.Name));
                    return result;
                }
            });

            DebugLogger.Log("CharacterStorage: charx name='" + parsed.Character.Name + "' icon=" +
                (parsed.Icon?.Length ?? 0) + " sprites=" + parsed.SpriteFiles.Count);

            // Sprites were written as they were stored. WebP ones have to become real PNGs,
            // since the phone has no WebP codec.
            foreach (var spritePath in parsed.SpriteFiles)
            {
                try
                {
                    var head = await IoTask.Run(() => ReadHead(spritePath, 12));
                    if (!WebPDecoder.IsWebP(head)) continue;
                    var raw = await IoTask.Run(() => File.ReadAllBytes(spritePath));
                    var png = await ImageConversionService.DecodeWebPToPngAsync(raw);
                    if (png != null) await IoTask.Run(() => File.WriteAllBytes(spritePath, png));
                }
                catch (Exception ex)
                {
                    DebugLogger.LogError("CharacterStorage", "Sprite conversion failed: " + spritePath, ex);
                }
            }

            return await StoreImportedAsync(parsed.Character, parsed.Icon, forcedFileName);
        }

        private sealed class CharxImport
        {
            public Character Character;
            public byte[] Icon;
            public List<string> SpriteFiles = new List<string>();
        }

        /// <summary>
        /// Write an imported character: JSON, plus its picture when there is one. With no
        /// usable picture no avatar file is written, so the list shows the initial instead
        /// of a blank square.
        /// </summary>
        private async Task<string> StoreImportedAsync(Character ch, byte[] imageBytes, string forcedFileName)
        {
            if (string.IsNullOrWhiteSpace(ch.Name)) ch.Name = "imported_character";

            string fileName;
            if (forcedFileName != null) fileName = forcedFileName;
            else
            {
                var baseName = SanitizeFileName(ch.Name);
                if (baseName.Length == 0) baseName = "imported_character";
                fileName = UniqueCharacterFileName(baseName);
            }

            var avatarPath = GetAvatarPath(fileName);
            byte[] avatar = null;
            if (imageBytes != null && imageBytes.Length > 0)
            {
                if (PngCharacterCard.IsPng(imageBytes)) avatar = imageBytes;   // keep the original card image as it is
                else avatar = await ImageUtil.NormalizeToPngAsync(imageBytes);
                if (avatar == null)
                    DebugLogger.Log("CharacterStorage: picture for " + fileName + " could not be decoded; importing without it");
            }

            await IoTask.Run(() =>
            {
                Directory.CreateDirectory(_avatarsDir);
                if (avatar != null) File.WriteAllBytes(avatarPath, avatar);
                else if (File.Exists(avatarPath)) File.Delete(avatarPath);
            });

            // App-only state never comes from a card
            ch.IsFavorite = false;
            ch.AttachedWorldInfo = null;
            ch.Notes = "";
            if (ch.ExtensionsJson == null) ch.ExtensionsJson = "";

            await WriteCharacterAsync(fileName, ch);
            DebugLogger.Log("CharacterStorage: imported " + fileName);
            return fileName;
        }

        // ── Backup restore ───────────────────────────────────────────────────────

        /// <summary>
        /// Put a character back from a backup under a fixed file name, replacing what is there.
        /// Accepts a PNG card (Android layout), a card JSON file, or a bare picture (older
        /// backups of this app, which kept only the avatar). App-only state saved in the
        /// "pockettavern_uwp" extension block (favorite, notes, attached lorebook) is applied
        /// and taken back out of the card. Returns false when the data is not usable.
        /// </summary>
        public async Task<bool> RestoreCharacterCardAsync(string fileName, byte[] bytes)
        {
            fileName = StripImageExtension(fileName ?? "");
            if (fileName.Length == 0 || bytes == null || bytes.Length == 0) return false;

            string json = null;
            byte[] image = null;
            if (PngCharacterCard.IsPng(bytes))
            {
                image = bytes;
                try { json = PngCharacterCard.ExtractCardJson(bytes); } catch { }
            }
            else if (LooksLikeJson(bytes))
            {
                json = DecodeUtf8(bytes);
            }
            else
            {
                return false;
            }

            var ch = json != null ? ParseCardJson(json) : null;
            var avatarPath = GetAvatarPath(fileName);

            if (ch == null)
            {
                if (image == null) return false;
                // Picture only: keep it as the avatar, and make sure a character exists for it
                await IoTask.Run(() =>
                {
                    Directory.CreateDirectory(_avatarsDir);
                    File.WriteAllBytes(avatarPath, image);
                });
                if (!CharacterExists(fileName))
                    await WriteCharacterAsync(fileName, new Character { Name = fileName, ExtensionsJson = "" });
                return true;
            }

            if (string.IsNullOrWhiteSpace(ch.Name)) ch.Name = fileName;
            ch.Notes = "";
            if (ch.ExtensionsJson == null) ch.ExtensionsJson = "";

            if (ch.ExtensionsJson.Length > 0)
            {
                try
                {
                    var ext = JObject.Parse(ch.ExtensionsJson);
                    if (ext[BackupExtensionKey] is JObject state)
                    {
                        ch.IsFavorite = Bool(state["fav"]) ?? ch.IsFavorite;
                        ch.UseAvatarForImageGen = Bool(state["use_avatar_for_image_gen"]) ?? ch.UseAvatarForImageGen;
                        ch.Notes = Str(state, "notes") ?? "";
                        ch.AttachedWorldInfo = NonBlank(Str(state, "attached_world_info"));
                        ext.Remove(BackupExtensionKey);
                        ch.ExtensionsJson = ext.ToString(Formatting.None);
                    }
                }
                catch { }
            }

            if (image != null)
            {
                // A character without a picture is exported on a blank image; do not keep that
                bool realPicture = true;
                try { realPicture = PngCharacterCard.StripCardChunks(image).Length > PlaceholderMaxBytes; }
                catch { }
                await IoTask.Run(() =>
                {
                    Directory.CreateDirectory(_avatarsDir);
                    if (realPicture) File.WriteAllBytes(avatarPath, image);
                    else if (File.Exists(avatarPath)) File.Delete(avatarPath);
                });
            }

            await WriteCharacterAsync(fileName, ch);
            return true;
        }

        /// <summary>Card extension block that carries this app's own state through a backup.</summary>
        public const string BackupExtensionKey = "pockettavern_uwp";

        /// <summary>The app-only state of a character, for <see cref="ExportCharacterPngAsync"/> in a backup.</summary>
        public static JObject BuildBackupExtensions(Character ch)
        {
            var state = new JObject
            {
                ["fav"] = ch.IsFavorite,
                ["use_avatar_for_image_gen"] = ch.UseAvatarForImageGen,
                ["notes"] = ch.Notes ?? ""
            };
            if (!string.IsNullOrEmpty(ch.AttachedWorldInfo))
                state["attached_world_info"] = ch.AttachedWorldInfo;
            return new JObject { [BackupExtensionKey] = state };
        }

        // ── Card export ──────────────────────────────────────────────────────────

        /// <summary>
        /// The character as a PNG card with the V2 data embedded, readable by SillyTavern and
        /// the Android app. Uses the stored picture, or a blank one when there is none.
        /// Returns null when the character does not exist.
        /// </summary>
        public async Task<byte[]> ExportCharacterPngAsync(string fileName, JObject extraExtensions = null)
        {
            var ch = await GetCharacterAsync(fileName);
            if (ch == null) return null;

            byte[] png = await GetAvatarBytesAsync(fileName);
            if (png != null && !PngCharacterCard.IsPng(png))
                png = await ImageUtil.NormalizeToPngAsync(png);
            if (png == null || png.Length < 33)
                png = PngCharacterCard.DefaultAvatarPng();

            var json = BuildExportCardJson(ch, extraExtensions);
            return PngCharacterCard.EmbedCardJson(png, json);
        }

        // ── Names ────────────────────────────────────────────────────────────────

        /// <summary>
        /// File-name rule shared with the Android app: anything outside [A-Za-z0-9_-. ] becomes
        /// "_", trimmed, at most 64 characters.
        /// </summary>
        public static string SanitizeFileName(string name)
        {
            var sb = new StringBuilder();
            foreach (var c in name ?? "")
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')
                          || c == '_' || c == '-' || c == '.' || c == ' ';
                sb.Append(ok ? c : '_');
            }
            var s = sb.ToString().Trim();
            if (s.Length > 64) s = s.Substring(0, 64);
            // Windows drops trailing dots and spaces from file names
            return s.TrimEnd('.', ' ');
        }

        /// <summary>A file name not used by any character yet: base, then base_2, base_3, ...</summary>
        public string UniqueCharacterFileName(string baseName)
        {
            if (!File.Exists(JsonPath(baseName))) return baseName;
            int n = 2;
            while (File.Exists(JsonPath(baseName + "_" + n))) n++;
            return baseName + "_" + n;
        }

        private string JsonPath(string fileName) => Path.Combine(_charsDir, fileName + ".json");

        // ── File helpers ─────────────────────────────────────────────────────────

        private static bool LooksLikeJson(byte[] bytes)
        {
            int i = 0;
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) i = 3;
            for (; i < bytes.Length && i < 64; i++)
            {
                var b = bytes[i];
                if (b == ' ' || b == '\t' || b == '\r' || b == '\n') continue;
                return b == '{';
            }
            return false;
        }

        private static string DecodeUtf8(byte[] bytes)
        {
            var s = Encoding.UTF8.GetString(bytes, 0, bytes.Length);
            return s.Length > 0 && s[0] == '\uFEFF' ? s.Substring(1) : s;
        }

        private static byte[] ReadHead(string path, int count)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read))
            {
                var buf = new byte[count];
                int total = 0;
                while (total < count)
                {
                    int n = fs.Read(buf, total, count - total);
                    if (n <= 0) break;
                    total += n;
                }
                if (total == count) return buf;
                var cut = new byte[total];
                Buffer.BlockCopy(buf, 0, cut, 0, total);
                return cut;
            }
        }

        /// <summary>Read a picked file fully into memory.</summary>
        public static async Task<byte[]> ReadStorageFileAsync(StorageFile file)
        {
            var buffer = await FileIO.ReadBufferAsync(file);
            var bytes = new byte[buffer.Length];
            if (bytes.Length > 0)
            {
                using (var reader = Windows.Storage.Streams.DataReader.FromBuffer(buffer))
                    reader.ReadBytes(bytes);
            }
            return bytes;
        }
    }
}
