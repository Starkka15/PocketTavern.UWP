using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Windows.ApplicationModel;
using Windows.Storage;
using PocketTavern.UWP.Models;
using PocketTavern.UWP.Services;

namespace PocketTavern.UWP.ViewModels
{
    public class FormattingViewModel : ViewModelBase
    {
        private ObservableCollection<string> _instructPresets = new ObservableCollection<string>();
        private ObservableCollection<string> _contextPresets = new ObservableCollection<string>();
        private ObservableCollection<string> _syspromptPresets = new ObservableCollection<string>();
        private string _selectedInstruct = "";
        private string _selectedContext = "";
        private string _selectedSysprompt = "";
        private string _customSystemPrompt = "";
        private string _syspromptContent = "";
        private bool _syspromptIsUserPreset = false;

        public ObservableCollection<string> InstructPresets  { get => _instructPresets; set => Set(ref _instructPresets, value); }
        public ObservableCollection<string> ContextPresets   { get => _contextPresets; set => Set(ref _contextPresets, value); }
        public ObservableCollection<string> SyspromptPresets { get => _syspromptPresets; set => Set(ref _syspromptPresets, value); }
        public string SelectedInstruct  { get => _selectedInstruct; set => Set(ref _selectedInstruct, value); }
        public string SelectedContext   { get => _selectedContext; set => Set(ref _selectedContext, value); }
        public string SelectedSysprompt { get => _selectedSysprompt; set => Set(ref _selectedSysprompt, value); }

        /// <summary>Legacy setting, no longer shown or written (dead on Android too).</summary>
        public string CustomSystemPrompt { get => _customSystemPrompt; set => Set(ref _customSystemPrompt, value); }

        /// <summary>Editable content of the currently selected system prompt preset.</summary>
        public string SyspromptContent { get => _syspromptContent; set => Set(ref _syspromptContent, value); }

        /// <summary>False for an unmodified bundled preset: it cannot be deleted, only saved over.</summary>
        public bool SyspromptIsUserPreset { get => _syspromptIsUserPreset; set => Set(ref _syspromptIsUserPreset, value); }

        private static string SyspromptDir =>
            Path.Combine(ApplicationData.Current.LocalFolder.Path, "presets", "sysprompt");

        private static string BundledSyspromptPath(string name) =>
            Path.Combine(Package.Current.InstalledLocation.Path, "Assets", "Presets", "sysprompt", name + ".json");

        public async Task LoadAsync()
        {
            var instructs  = await App.Presets.GetAllInstructTemplatesAsync();
            var contexts   = await App.Presets.GetAllContextTemplatesAsync();

            InstructPresets.Clear();
            foreach (var i in instructs.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)) InstructPresets.Add(i.Name);

            ContextPresets.Clear();
            foreach (var c in contexts.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)) ContextPresets.Add(c.Name);

            await ReloadSyspromptListAsync();

            SelectedInstruct   = FindPreset(InstructPresets, App.Settings.GetSelectedInstructPreset());
            SelectedContext    = FindPreset(ContextPresets, App.Settings.GetSelectedContextPreset());
            SelectedSysprompt  = FindPreset(SyspromptPresets, App.Settings.GetSelectedSyspromptPreset());
            CustomSystemPrompt = App.Settings.GetCustomSystemPrompt();

            await SelectSyspromptAsync(SelectedSysprompt);
        }

        private async Task ReloadSyspromptListAsync()
        {
            var sysprompts = await App.Presets.GetAllSyspromptPresetsAsync();
            SyspromptPresets.Clear();
            foreach (var s in sysprompts.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)) SyspromptPresets.Add(s.Name);
        }

        private static string NormalizePresetName(string name)
        {
            var n = (name ?? "").Trim();
            if (n.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 5);
            return n.ToLowerInvariant();
        }

        /// <summary>Find the saved selection in the list, ignoring case and a ".json" suffix. "" when absent.</summary>
        private static string FindPreset(IEnumerable<string> presets, string selected)
        {
            var wanted = NormalizePresetName(selected);
            if (wanted.Length == 0) return "";
            return presets.FirstOrDefault(p => NormalizePresetName(p) == wanted) ?? "";
        }

        /// <summary>Load the content of a system prompt preset into the editor.</summary>
        public async Task SelectSyspromptAsync(string name)
        {
            SelectedSysprompt = name ?? "";
            if (string.IsNullOrWhiteSpace(name))
            {
                SyspromptContent = "";
                SyspromptIsUserPreset = false;
                return;
            }
            var content = await LoadSyspromptContentAsync(name);
            SyspromptContent = content;
            SyspromptIsUserPreset = await IsUserSyspromptAsync(name, content);
        }

        private static async Task<string> LoadSyspromptContentAsync(string name)
        {
            var preset = await App.Presets.GetSyspromptPresetAsync(name);
            if (preset == null)
            {
                // The file name can differ from the name stored inside the file
                var all = await App.Presets.GetAllSyspromptPresetsAsync();
                preset = all.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            }
            return preset?.Content ?? "";
        }

        /// <summary>A preset is the user's own when no bundled preset has that name, or its text was changed.</summary>
        private static Task<bool> IsUserSyspromptAsync(string name, string currentContent)
        {
            return Task.Run(() =>
            {
                try
                {
                    var bundled = BundledSyspromptPath(SafeFileName(name));
                    if (!File.Exists(bundled)) return true;
                    var obj = JObject.Parse(File.ReadAllText(bundled));
                    var bundledContent = (string)obj["content"] ?? "";
                    return !string.Equals(bundledContent, currentContent ?? "", StringComparison.Ordinal);
                }
                catch (Exception ex)
                {
                    DebugLogger.LogError("FormattingViewModel", "Bundled preset check failed", ex);
                    return true;
                }
            });
        }

        private static string SafeFileName(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var cleaned = new string((name ?? "").Where(ch => Array.IndexOf(invalid, ch) < 0).ToArray()).Trim();
            return cleaned.TrimEnd('.');
        }

        /// <summary>Writes the preset file. Returns an error message, or null.</summary>
        private static Task<string> WriteSyspromptAsync(string name, string content)
        {
            return Task.Run(() =>
            {
                try
                {
                    Directory.CreateDirectory(SyspromptDir);
                    var obj = new JObject { ["name"] = name, ["content"] = content ?? "" };
                    File.WriteAllText(Path.Combine(SyspromptDir, SafeFileName(name) + ".json"), obj.ToString());
                    return (string)null;
                }
                catch (Exception ex)
                {
                    DebugLogger.LogError("FormattingViewModel", "Failed to write system prompt", ex);
                    return ex.Message;
                }
            });
        }

        /// <summary>Save the editor text into the selected preset. Returns an error message, or null.</summary>
        public async Task<string> SaveSyspromptPresetAsync()
        {
            var name = SelectedSysprompt;
            if (string.IsNullOrWhiteSpace(name)) return "Select a preset first.";
            try
            {
                var error = await WriteSyspromptAsync(name, SyspromptContent);
                if (error != null) return error;
                SyspromptIsUserPreset = await IsUserSyspromptAsync(name, SyspromptContent);
                return null;
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("FormattingViewModel", "Failed to save system prompt", ex);
                return ex.Message;
            }
        }

        /// <summary>Create a new, empty system prompt preset and select it. Returns an error message, or null.</summary>
        public async Task<string> CreateSyspromptPresetAsync(string rawName)
        {
            var name = SafeFileName(rawName);
            if (string.IsNullOrWhiteSpace(name)) return "Preset name cannot be empty";
            if (SyspromptPresets.Any(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase)))
                return $"A preset named \"{name}\" already exists.";
            try
            {
                var error = await WriteSyspromptAsync(name, "");
                if (error != null) return error;
                await ReloadSyspromptListAsync();
                SelectedSysprompt = FindPreset(SyspromptPresets, name);
                SyspromptContent = "";
                SyspromptIsUserPreset = true;
                return null;
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("FormattingViewModel", "Failed to create system prompt", ex);
                return ex.Message;
            }
        }

        /// <summary>
        /// Delete the selected user preset. A changed bundled preset goes back to its bundled text.
        /// Returns an error message, or null.
        /// </summary>
        public async Task<string> DeleteSyspromptPresetAsync()
        {
            var name = SelectedSysprompt;
            if (string.IsNullOrWhiteSpace(name) || !SyspromptIsUserPreset) return null;
            try
            {
                string deleteError = null;
                var restored = await Task.Run(() =>
                {
                    try
                    {
                        var fileName = SafeFileName(name) + ".json";
                        var local = Path.Combine(SyspromptDir, fileName);
                        var bundled = BundledSyspromptPath(SafeFileName(name));
                        if (File.Exists(bundled))
                        {
                            File.Copy(bundled, local, true);
                            return true;
                        }
                        if (File.Exists(local)) File.Delete(local);
                        return false;
                    }
                    catch (Exception ex)
                    {
                        DebugLogger.LogError("FormattingViewModel", "Failed to delete system prompt", ex);
                        deleteError = ex.Message;
                        return false;
                    }
                });
                if (deleteError != null) return deleteError;

                await ReloadSyspromptListAsync();
                var next = restored ? FindPreset(SyspromptPresets, name) : (SyspromptPresets.FirstOrDefault() ?? "");
                await SelectSyspromptAsync(next);
                return null;
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("FormattingViewModel", "Failed to delete system prompt", ex);
                return ex.Message;
            }
        }

        public void Save()
        {
            App.Settings.SetSelectedInstructPreset(SelectedInstruct);
            App.Settings.SetSelectedContextPreset(SelectedContext);
            App.Settings.SetSelectedSyspromptPreset(SelectedSysprompt);
            App.Navigation.GoBack();
        }
    }
}
