using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Windows.Storage;
using Newtonsoft.Json;

namespace PocketTavern.UWP.Data
{
    /// <summary>
    /// One saved user persona. The ACTIVE persona is still mirrored into SettingsStorage's
    /// user-persona fields on selection, so the entire prompt path (ChatContextLoader, group
    /// chats, {{user}} macros) is untouched — this store only owns the roster and which
    /// entry is selected. Same JSON shape as the Android app's personas.json.
    /// </summary>
    public class StoredPersona
    {
        [JsonProperty("id")]
        public string Id { get; set; } = "";

        [JsonProperty("name")]
        public string Name { get; set; } = "";

        [JsonProperty("description")]
        public string Description { get; set; } = "";

        [JsonProperty("position")]
        public int Position { get; set; } = 0;

        [JsonProperty("depth")]
        public int Depth { get; set; } = 2;

        [JsonProperty("role")]
        public int Role { get; set; } = 0;

        /// <summary>
        /// Avatar file. This app writes the bare file name ("persona_avatar_{id}.png", kept in
        /// LocalFolder); an absolute path written by another device is also understood — see
        /// <see cref="PersonaStorage.ResolveAvatarPath"/>.
        /// </summary>
        [JsonProperty("avatarPath")]
        public string AvatarPath { get; set; }

        /// <summary>Attached lorebook name, or "" for none. Not present in Android files.</summary>
        [JsonProperty("lorebook", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public string Lorebook { get; set; } = "";
    }

    public class PersonaRoster
    {
        [JsonProperty("personas")]
        public List<StoredPersona> Personas { get; set; } = new List<StoredPersona>();

        [JsonProperty("selectedId")]
        public string SelectedId { get; set; }
    }

    public class PersonaStorage
    {
        private const string AvatarPrefix = "persona_avatar_";

        private readonly string _root;
        private readonly string _file;

        public PersonaStorage()
        {
            _root = ApplicationData.Current.LocalFolder.Path;
            _file = Path.Combine(_root, "personas.json");
        }

        /// <summary>The saved roster. Never null; empty when there is no file or it cannot be read.</summary>
        public async Task<PersonaRoster> LoadAsync()
        {
            try
            {
                var text = await IoTask.Run(() => File.Exists(_file) ? File.ReadAllText(_file) : null);
                if (string.IsNullOrWhiteSpace(text)) return new PersonaRoster();
                var roster = JsonConvert.DeserializeObject<PersonaRoster>(text) ?? new PersonaRoster();
                if (roster.Personas == null) roster.Personas = new List<StoredPersona>();
                roster.Personas.RemoveAll(p => p == null || string.IsNullOrEmpty(p.Id));
                return roster;
            }
            catch
            {
                return new PersonaRoster();
            }
        }

        public async Task SaveAsync(List<StoredPersona> personas, string selectedId)
        {
            var roster = new PersonaRoster
            {
                Personas = personas ?? new List<StoredPersona>(),
                SelectedId = selectedId
            };
            var json = JsonConvert.SerializeObject(roster, Formatting.None);
            await IoTask.Run(() => File.WriteAllText(_file, json));
        }

        /// <summary>File name of the per-persona avatar (the old single-slot code shared one file for all).</summary>
        public static string AvatarFileName(string id)
        {
            var sb = new StringBuilder();
            foreach (var c in id ?? "")
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
                sb.Append(ok ? c : '_');
            }
            return AvatarPrefix + sb + ".png";
        }

        /// <summary>Full path of the per-persona avatar file on this device.</summary>
        public string AvatarFilePath(string id) => Path.Combine(_root, AvatarFileName(id));

        /// <summary>
        /// Turn a stored avatarPath into a file that exists on this device, or null. Accepts
        /// the bare file name this app writes, and an absolute path from another device
        /// (after a restore the file sits in LocalFolder under the same name).
        /// </summary>
        public string ResolveAvatarPath(string stored)
        {
            if (string.IsNullOrWhiteSpace(stored)) return null;
            try
            {
                var normalized = stored.Replace('/', '\\');
                var slash = normalized.LastIndexOf('\\');
                var name = slash >= 0 ? normalized.Substring(slash + 1) : normalized;
                if (name.Length > 0)
                {
                    var local = Path.Combine(_root, name);
                    if (File.Exists(local)) return local;
                }
                if (slash >= 0 && File.Exists(stored)) return stored;
            }
            catch { }
            return null;
        }

        /// <summary>Write a persona's avatar (PNG bytes). Returns the value to keep in avatarPath.</summary>
        public async Task<string> WriteAvatarAsync(string id, byte[] pngBytes)
        {
            var path = AvatarFilePath(id);
            await IoTask.Run(() => File.WriteAllBytes(path, pngBytes));
            return AvatarFileName(id);
        }

        /// <summary>Bytes of a stored avatar, or null when there is none.</summary>
        public async Task<byte[]> ReadAvatarAsync(string stored)
        {
            var path = ResolveAvatarPath(stored);
            if (path == null) return null;
            try { return await IoTask.Run(() => File.ReadAllBytes(path)); }
            catch { return null; }
        }

        /// <summary>Remove a persona's avatar file if it lives in this app's folder.</summary>
        public async Task DeleteAvatarAsync(string stored)
        {
            var path = ResolveAvatarPath(stored);
            if (path == null) return;
            try
            {
                await IoTask.Run(() =>
                {
                    // Only ever delete inside LocalFolder
                    if (path.StartsWith(_root, StringComparison.OrdinalIgnoreCase) && File.Exists(path))
                        File.Delete(path);
                });
            }
            catch { }
        }
    }
}
