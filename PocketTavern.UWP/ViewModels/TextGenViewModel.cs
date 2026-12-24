using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using PocketTavern.UWP.Models;

namespace PocketTavern.UWP.ViewModels
{
    public class TextGenViewModel : ViewModelBase
    {
        private ObservableCollection<string> _presetNames = new ObservableCollection<string>();
        private string _selectedPreset = "";
        private TextGenPreset _current = new TextGenPreset { Name = "Default" };
        private bool _isLoading = false;

        public ObservableCollection<string> PresetNames { get => _presetNames; set => Set(ref _presetNames, value); }
        /// <summary>Name of the preset shown on screen. Use <see cref="SelectPresetAsync"/> to switch presets.</summary>
        public string SelectedPreset { get => _selectedPreset; set => Set(ref _selectedPreset, value); }
        public TextGenPreset Current { get => _current; set => Set(ref _current, value); }
        public bool IsLoading { get => _isLoading; set => Set(ref _isLoading, value); }

        // Expose individual fields for two-way binding
        public float Temperature { get => Current.Temperature; set { Current.Temperature = value; OnPropertyChanged(); } }
        public float TopP        { get => Current.TopP; set { Current.TopP = value; OnPropertyChanged(); } }
        public int TopK          { get => Current.TopK; set { Current.TopK = value; OnPropertyChanged(); } }
        public float RepPen      { get => Current.RepPen; set { Current.RepPen = value; OnPropertyChanged(); } }
        public int? MaxNewTokens { get => Current.MaxNewTokens; set { Current.MaxNewTokens = value; OnPropertyChanged(); } }

        private static string NormalizePresetName(string name)
        {
            name = (name ?? "").Trim();
            if (name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - 5);
            return name.ToLowerInvariant();
        }

        /// <summary>
        /// Loads the preset list and shows the selected preset. When nothing is selected (or the
        /// selection no longer exists) the first preset is shown, as on Android.
        /// </summary>
        public async Task LoadAsync()
        {
            IsLoading = true;
            try
            {
                await ReloadNamesAsync();

                var sel = NormalizePresetName(App.Settings.GetSelectedTextGenPreset());
                string name = null;
                if (sel.Length > 0)
                    name = PresetNames.FirstOrDefault(n => NormalizePresetName(n) == sel);
                if (name == null && PresetNames.Count > 0)
                    name = PresetNames[0];

                if (name != null)
                {
                    SelectedPreset = name;
                    await LoadPresetAsync(name);
                }
                else
                {
                    SelectedPreset = "";
                    Current = new TextGenPreset { Name = "Default" };
                    RaiseFieldChanges();
                }
            }
            finally
            {
                IsLoading = false;
            }
        }

        private async Task ReloadNamesAsync()
        {
            var presets = await App.Presets.GetAllTextGenPresetsAsync();
            PresetNames.Clear();
            foreach (var p in presets.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
                if (!string.IsNullOrEmpty(p.Name)) PresetNames.Add(p.Name);
        }

        /// <summary>Switches to another preset. The choice is stored at once, so generation uses it.</summary>
        public async Task SelectPresetAsync(string name)
        {
            if (string.IsNullOrEmpty(name)) return;
            SelectedPreset = name;
            App.Settings.SetSelectedTextGenPreset(name);
            await LoadPresetAsync(name);
        }

        private async Task LoadPresetAsync(string name)
        {
            if (string.IsNullOrEmpty(name)) return;
            var preset = await App.Presets.GetTextGenPresetAsync(name);
            if (preset != null)
            {
                // The file name is the preset's identity; a "name" field inside the JSON may differ
                preset.Name = name;
                Current = preset;
                RaiseFieldChanges();
            }
        }

        private void RaiseFieldChanges()
        {
            OnPropertyChanged(nameof(Temperature));
            OnPropertyChanged(nameof(TopP));
            OnPropertyChanged(nameof(TopK));
            OnPropertyChanged(nameof(RepPen));
            OnPropertyChanged(nameof(MaxNewTokens));
        }

        private static void Clamp(TextGenPreset p)
        {
            if (p.MaxNewTokens.HasValue)
                p.MaxNewTokens = Math.Max(1, Math.Min(8192, p.MaxNewTokens.Value));
            p.MinTokens = Math.Max(0, Math.Min(8192, p.MinTokens));
            p.TruncationLength = Math.Max(512, Math.Min(131072, p.TruncationLength));
            p.MirostatMode = Math.Max(0, Math.Min(2, p.MirostatMode));
        }

        /// <summary>
        /// Writes the current values into the selected preset's file and selects it — generation
        /// reads the preset file, so without this write the edits would be lost.
        /// </summary>
        public async Task ApplyAsync()
        {
            if (string.IsNullOrWhiteSpace(Current.Name)) Current.Name = "Default";
            Clamp(Current);
            await App.Presets.SaveTextGenPresetAsync(Current);
            App.Settings.SetSelectedTextGenPreset(Current.Name);
            SelectedPreset = Current.Name;
            if (!PresetNames.Contains(Current.Name)) await ReloadNamesAsync();
        }

        /// <summary>Saves the current values and leaves the screen.</summary>
        public async Task SaveAsync()
        {
            await ApplyAsync();
            App.Navigation.GoBack();
        }

        /// <summary>
        /// Saves the current values under a (possibly new) name. Saving under a new name also
        /// selects it, or generation would keep using the previously selected preset.
        /// </summary>
        public async Task SaveAsAsync(string name)
        {
            name = SanitizeName(name);
            if (name.Length == 0) throw new ArgumentException("Preset name cannot be empty");
            Current.Name = name;
            Clamp(Current);
            await App.Presets.SaveTextGenPresetAsync(Current);
            App.Settings.SetSelectedTextGenPreset(name);
            await ReloadNamesAsync();
            SelectedPreset = name;
        }

        /// <summary>Deletes the preset on screen, then shows the first remaining one.</summary>
        public async Task DeleteCurrentAsync()
        {
            var name = SelectedPreset;
            if (string.IsNullOrEmpty(name)) return;
            await App.Presets.DeleteTextGenPresetAsync(name);
            await ReloadNamesAsync();
            if (PresetNames.Count > 0)
            {
                await SelectPresetAsync(PresetNames[0]);
            }
            else
            {
                App.Settings.SetSelectedTextGenPreset(null);
                SelectedPreset = "";
                Current = new TextGenPreset { Name = "Default" };
                RaiseFieldChanges();
            }
        }

        /// <summary>Preset names become file names, so characters a file name cannot hold are dropped.</summary>
        public static string SanitizeName(string name)
        {
            name = (name ?? "").Trim();
            foreach (var c in System.IO.Path.GetInvalidFileNameChars())
                name = name.Replace(c.ToString(), "");
            return name.Trim().TrimEnd('.');
        }
    }
}
