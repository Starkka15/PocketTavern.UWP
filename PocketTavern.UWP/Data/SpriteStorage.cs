using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Windows.Storage;

namespace PocketTavern.UWP.Data
{
    /// <summary>
    /// Stores expression sprites at LocalFolder\characters\sprites\{characterName}\{spriteName}.png.
    /// The folder is keyed by the character's NAME (same rule as Android, so sprites survive a
    /// backup made on either platform). Lookups also accept the character's file name and
    /// resolve it to the name. Sprite keys are lower-case without the .png suffix. (V7)
    /// </summary>
    public class SpriteStorage
    {
        private readonly string _spritesRoot;

        public SpriteStorage()
        {
            _spritesRoot = Path.Combine(ApplicationData.Current.LocalFolder.Path, "characters", "sprites");
            Directory.CreateDirectory(_spritesRoot);
        }

        /// <summary>The folder sprites for this character name are written to.</summary>
        public string Dir(string characterName)
            => Path.Combine(_spritesRoot, Sanitize(characterName));

        /// <summary>Saves all sprites for a character, overwriting any existing files.</summary>
        public async Task SaveAsync(string characterName, Dictionary<string, byte[]> sprites)
        {
            if (string.IsNullOrWhiteSpace(characterName) || sprites == null || sprites.Count == 0)
                return;

            var dir = Dir(characterName);
            Directory.CreateDirectory(dir);

            var folder = await StorageFolder.GetFolderFromPathAsync(dir);
            foreach (var kv in sprites)
            {
                var fileName = NormalizeKey(kv.Key) + ".png";
                var file = await folder.CreateFileAsync(fileName, CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteBytesAsync(file, kv.Value);
            }
        }

        /// <summary>
        /// Full path of the sprite file, or null if the character has no matching sprite.
        /// Exact match first, then fuzzy: handles the model inventing names like
        /// "pouting indignantly" when the stored sprite is just "pouting".
        /// </summary>
        public string GetPath(string characterKey, string spriteName)
        {
            if (string.IsNullOrWhiteSpace(characterKey) || string.IsNullOrWhiteSpace(spriteName))
                return null;

            var dir = ResolveDir(characterKey);
            if (dir == null) return null;

            var key = NormalizeKey(spriteName);
            string[] files;
            try { files = Directory.GetFiles(dir, "*.png"); }
            catch { return null; }

            foreach (var path in files)
            {
                if (string.Equals(Path.GetFileNameWithoutExtension(path), key, StringComparison.OrdinalIgnoreCase))
                    return path;
            }

            var queryNorm = key.Replace('_', ' ');
            var queryWords = queryNorm.Split(' ').Where(w => w.Length >= 4).ToList();

            foreach (var path in files)
            {
                var storedNorm = Path.GetFileNameWithoutExtension(path).ToLowerInvariant().Replace('_', ' ');
                if (storedNorm.Length == 0) continue;
                // "pouting indignantly" contains "pouting"
                if (queryNorm.Contains(storedNorm)) return path;
                // "angrily_shrugging" starts with "angry"
                if (queryWords.Any(w => w.StartsWith(storedNorm) || storedNorm.StartsWith(w))) return path;
            }

            return null;
        }

        /// <summary>
        /// Returns the StorageFile for a sprite, or null if not found. Kept for existing
        /// synchronous callers; new code should use <see cref="GetPath"/>.
        /// </summary>
        public StorageFile GetFile(string characterName, string spriteName)
        {
            var path = GetPath(characterName, spriteName);
            if (path == null) return null;
            try { return StorageFile.GetFileFromPathAsync(path).AsTask().Result; }
            catch { return null; }
        }

        /// <summary>Returns the list of sprite names (without .png extension) for a character.</summary>
        public IList<string> List(string characterKey)
        {
            if (string.IsNullOrWhiteSpace(characterKey)) return new List<string>();
            var dir = ResolveDir(characterKey);
            if (dir == null) return new List<string>();
            try
            {
                return Directory.GetFiles(dir, "*.png")
                    .Select(p => Path.GetFileNameWithoutExtension(p))
                    .OrderBy(n => n)
                    .ToList();
            }
            catch { return new List<string>(); }
        }

        public bool HasSprites(string characterKey) => List(characterKey).Count > 0;

        /// <summary>
        /// The existing sprite folder for a character given either its name or its file name
        /// (avatar key), or null when there is none.
        /// </summary>
        private string ResolveDir(string characterKey)
        {
            // 1. Keyed by character name (how imports store them)
            var byName = Dir(characterKey);
            if (HasPngs(byName)) return byName;

            // 2. Older builds wrote the folder under the unsanitized key
            try
            {
                var raw = Path.Combine(_spritesRoot, characterKey);
                if (!string.Equals(raw, byName, StringComparison.OrdinalIgnoreCase) && HasPngs(raw)) return raw;
            }
            catch { }

            // 3. The key is a character file name — look up the name it belongs to
            try
            {
                var name = App.Characters?.GetCharacterNameSync(characterKey);
                if (!string.IsNullOrWhiteSpace(name))
                {
                    var dir = Dir(name);
                    if (HasPngs(dir)) return dir;
                }
            }
            catch { }

            return null;
        }

        private static bool HasPngs(string dir)
        {
            try { return Directory.Exists(dir) && Directory.GetFiles(dir, "*.png").Length > 0; }
            catch { return false; }
        }

        private static string NormalizeKey(string key)
        {
            var k = (key ?? "").ToLowerInvariant();
            if (k.EndsWith(".png")) k = k.Substring(0, k.Length - 4);
            return k;
        }

        /// <summary>Same folder-name rule as the Android app: anything outside [A-Za-z0-9_-. ] becomes "_".</summary>
        public static string Sanitize(string name)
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
            // Windows drops trailing dots and spaces from folder names
            s = s.TrimEnd('.', ' ');
            return s.Length == 0 ? "_" : s;
        }
    }
}
