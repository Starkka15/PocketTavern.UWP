using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading.Tasks;
using Windows.Storage;
using Newtonsoft.Json.Linq;
using PocketTavern.UWP.Data;

namespace PocketTavern.UWP.ViewModels
{
    public class WorldInfoItem
    {
        public string Name { get; set; }
        public string FilePath { get; set; }
        public string EntryCount { get; set; }
    }

    /// <summary>Lorebook list: create from scratch, import (never overwrites), delete.</summary>
    public class WorldInfoViewModel : ViewModelBase
    {
        private readonly LoreBookStorage _storage = new LoreBookStorage();
        private ObservableCollection<WorldInfoItem> _items = new ObservableCollection<WorldInfoItem>();
        public ObservableCollection<WorldInfoItem> Items { get => _items; set => Set(ref _items, value); }

        /// <summary>Reload the list. Call from the UI thread.</summary>
        public async Task LoadAsync()
        {
            var dir = Path.Combine(ApplicationData.Current.LocalFolder.Path, "worlds");
            var loaded = await IoTask.Run(() =>
            {
                Directory.CreateDirectory(dir);
                var result = new List<WorldInfoItem>();
                var files = new List<string>(Directory.GetFiles(dir, "*.json"));
                files.Sort(StringComparer.OrdinalIgnoreCase);
                foreach (var f in files)
                {
                    int entryCount = 0;
                    try
                    {
                        var obj = JObject.Parse(File.ReadAllText(f));
                        entryCount = (obj["entries"] as JArray)?.Count
                                  ?? (obj["entries"] as JObject)?.Count
                                  ?? 0;
                    }
                    catch { }
                    result.Add(new WorldInfoItem
                    {
                        Name       = Path.GetFileNameWithoutExtension(f),
                        FilePath   = f,
                        EntryCount = entryCount == 1 ? "1 entry"
                                   : entryCount > 0 ? entryCount + " entries" : "No entries"
                    });
                }
                return result;
            });

            Items.Clear();
            foreach (var item in loaded) Items.Add(item);
        }

        /// <summary>
        /// Create a new, empty lorebook. Throws ArgumentException with a readable message when
        /// the name is blank or already taken. Returns the name it was saved under.
        /// </summary>
        public Task<string> CreateLorebookAsync(string name) => _storage.CreateLorebookAsync(name);

        /// <summary>
        /// Import a lorebook file as a NEW lorebook ("Name (2)" when the name is taken).
        /// The name comes from the file's display name, then the JSON "name" field, then a
        /// generic one. Returns the name it was saved under; throws when the file is not JSON.
        /// </summary>
        public async Task<string> ImportAsync(string fileDisplayName, byte[] bytes)
        {
            string name = fileDisplayName ?? "";
            if (name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - 5);
            if (string.IsNullOrWhiteSpace(name))
            {
                name = null;
                try
                {
                    var text = System.Text.Encoding.UTF8.GetString(bytes ?? new byte[0]);
                    if (text.Length > 0 && text[0] == '\uFEFF') text = text.Substring(1);
                    var fromJson = (string)JObject.Parse(text)["name"];
                    if (!string.IsNullOrWhiteSpace(fromJson)) name = fromJson;
                }
                catch { }
            }
            return await _storage.ImportLorebookJsonAsync(name ?? "Imported Lorebook", bytes);
        }

        /// <summary>Delete a lorebook; characters that had it attached are detached by storage.</summary>
        public Task DeleteLorebookAsync(string name) => _storage.DeleteLorebookAsync(name);
    }
}
