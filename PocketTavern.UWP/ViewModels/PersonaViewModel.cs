using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.Storage;
using PocketTavern.UWP.Data;
using PocketTavern.UWP.Models;
using PocketTavern.UWP.Services;

namespace PocketTavern.UWP.ViewModels
{
    /// <summary>
    /// Persona roster: several saved personas, one of them selected. The selected one is
    /// mirrored into the SettingsStorage user-persona fields, which is what prompts read.
    /// Call every method from the UI thread.
    /// </summary>
    public class PersonaViewModel : ViewModelBase
    {
        private readonly PersonaStorage _storage = new PersonaStorage();
        private List<StoredPersona> _roster = new List<StoredPersona>();
        private string _selectedId;

        private List<Persona> _personas = new List<Persona>();
        private Persona _selectedPersona;
        private List<string> _lorebooks = new List<string>();
        private bool _isLoading;
        private bool _isSaving;

        public List<Persona> Personas { get => _personas; private set => Set(ref _personas, value); }
        public Persona SelectedPersona { get => _selectedPersona; private set => Set(ref _selectedPersona, value); }
        /// <summary>Names of the lorebooks that exist right now.</summary>
        public List<string> Lorebooks { get => _lorebooks; private set => Set(ref _lorebooks, value); }
        public bool IsLoading { get => _isLoading; private set => Set(ref _isLoading, value); }
        public bool IsSaving { get => _isSaving; private set => Set(ref _isSaving, value); }

        public PersonaStorage Storage => _storage;

        public async Task LoadAsync()
        {
            IsLoading = true;
            try
            {
                var loaded = await _storage.LoadAsync();
                if (loaded.Personas.Count == 0)
                {
                    // Migration: seed the roster from the old single-slot persona
                    var name = App.Settings.GetUserPersonaName();
                    var seed = new StoredPersona
                    {
                        Id = Guid.NewGuid().ToString(),
                        Name = string.IsNullOrWhiteSpace(name) ? "User" : name,
                        Description = App.Settings.GetUserPersonaDesc() ?? "",
                        Position = App.Settings.GetUserPersonaPosition(),
                        Depth = App.Settings.GetUserPersonaDepth(),
                        Role = App.Settings.GetUserPersonaRole(),
                        Lorebook = App.Settings.GetUserPersonaLorebook() ?? ""
                    };
                    seed.AvatarPath = await MigrateLegacyAvatarAsync(seed.Id);
                    _roster = new List<StoredPersona> { seed };
                    _selectedId = seed.Id;
                    await _storage.SaveAsync(_roster, _selectedId);
                }
                else
                {
                    _roster = loaded.Personas;
                    _selectedId = _roster.Any(p => p.Id == loaded.SelectedId) ? loaded.SelectedId : _roster[0].Id;
                }

                // A lorebook that was deleted is no longer attached to anything
                List<string> books = null;
                try { books = await new LoreBookStorage().ListLorebooksAsync(); }
                catch { }
                if (books != null)
                {
                    Lorebooks = books;
                    bool changed = false;
                    foreach (var p in _roster)
                    {
                        if (string.IsNullOrEmpty(p.Lorebook)) continue;
                        var match = books.FirstOrDefault(b => string.Equals(b, p.Lorebook, StringComparison.OrdinalIgnoreCase));
                        if (match == null) { p.Lorebook = ""; changed = true; }
                        else if (match != p.Lorebook) { p.Lorebook = match; changed = true; }
                    }
                    if (changed) await _storage.SaveAsync(_roster, _selectedId);
                }

                // Keep the keys only this screen owns in step with the selected entry
                var selected = _roster.FirstOrDefault(p => p.Id == _selectedId);
                if (selected != null)
                {
                    App.Settings.SaveUserPersonaAvatarPath(_storage.ResolveAvatarPath(selected.AvatarPath));
                    App.Settings.SaveUserPersonaLorebook(selected.Lorebook ?? "");
                }
            }
            finally
            {
                PublishRoster();
            }
        }

        /// <summary>The single avatar older builds kept at profile\avatar.png becomes the seed persona's avatar.</summary>
        private async Task<string> MigrateLegacyAvatarAsync(string id)
        {
            try
            {
                var legacy = Path.Combine(ApplicationData.Current.LocalFolder.Path, "profile", "avatar.png");
                var bytes = await IoTask.Run(() => File.Exists(legacy) ? File.ReadAllBytes(legacy) : null);
                if (bytes == null || bytes.Length == 0) return null;
                var png = await ImageUtil.NormalizeToPngAsync(bytes);
                if (png == null) return null;
                return await _storage.WriteAvatarAsync(id, png);
            }
            catch
            {
                return null;
            }
        }

        private void PublishRoster()
        {
            var list = _roster.Select(p => ToPersona(p, p.Id == _selectedId)).ToList();
            Personas = list;
            SelectedPersona = list.FirstOrDefault(p => p.IsSelected);
            IsLoading = false;
        }

        /// <summary>Mirror the selected roster entry into the settings slot the prompt path reads.</summary>
        private void Activate(StoredPersona p)
        {
            App.Settings.SaveUserPersonaName(p.Name ?? "");
            App.Settings.SaveUserPersonaDesc(p.Description ?? "");
            App.Settings.SaveUserPersonaPosition(p.Position);
            App.Settings.SaveUserPersonaDepth(p.Depth);
            App.Settings.SaveUserPersonaRole(p.Role);
            App.Settings.SaveUserPersonaAvatarPath(_storage.ResolveAvatarPath(p.AvatarPath));
            App.Settings.SaveUserPersonaLorebook(p.Lorebook ?? "");
        }

        public async Task SelectAsync(string id)
        {
            var target = _roster.FirstOrDefault(p => p.Id == id);
            if (target == null) return;
            _selectedId = target.Id;
            await _storage.SaveAsync(_roster, _selectedId);
            Activate(target);
            PublishRoster();
        }

        /// <summary>
        /// Create a persona and make it the active one. <paramref name="avatarPng"/> is PNG
        /// bytes or null for no avatar. Throws with a readable message on bad input.
        /// </summary>
        public async Task<Persona> CreateAsync(string name, string description, int position, int depth,
            int role, string lorebook, byte[] avatarPng)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Please enter a name");
            IsSaving = true;
            try
            {
                var id = Guid.NewGuid().ToString();
                string avatarPath = null;
                if (avatarPng != null && avatarPng.Length > 0)
                    avatarPath = await _storage.WriteAvatarAsync(id, avatarPng);
                var created = new StoredPersona
                {
                    Id = id,
                    Name = name.Trim(),
                    Description = description ?? "",
                    Position = ClampPosition(position),
                    Depth = ClampDepth(depth),
                    Role = ClampRole(role),
                    Lorebook = lorebook ?? "",
                    AvatarPath = avatarPath
                };
                _roster = new List<StoredPersona>(_roster) { created };
                _selectedId = id;
                await _storage.SaveAsync(_roster, _selectedId);
                Activate(created);
                PublishRoster();
                return Personas.FirstOrDefault(p => p.AvatarId == id);
            }
            finally
            {
                IsSaving = false;
            }
        }

        /// <summary>
        /// Save an edit. The avatar file is only touched when <paramref name="newAvatarPng"/>
        /// is not null — null means "leave it exactly as it was".
        /// </summary>
        public async Task SaveEditAsync(string id, string name, string description, int position, int depth,
            int role, string lorebook, byte[] newAvatarPng)
        {
            IsSaving = true;
            try
            {
                var idx = _roster.FindIndex(p => p.Id == id);
                if (idx < 0) throw new Exception("Persona not found");
                var current = _roster[idx];

                string newAvatarPath = null;
                if (newAvatarPng != null && newAvatarPng.Length > 0)
                    newAvatarPath = await _storage.WriteAvatarAsync(current.Id, newAvatarPng);

                var updated = new StoredPersona
                {
                    Id = current.Id,
                    Name = string.IsNullOrWhiteSpace(name) ? current.Name : name.Trim(),
                    Description = description ?? "",
                    Position = ClampPosition(position),
                    Depth = ClampDepth(depth),
                    Role = ClampRole(role),
                    Lorebook = lorebook ?? "",
                    AvatarPath = newAvatarPath ?? current.AvatarPath
                };
                var copy = new List<StoredPersona>(_roster);
                copy[idx] = updated;
                _roster = copy;
                await _storage.SaveAsync(_roster, _selectedId);
                if (updated.Id == _selectedId) Activate(updated);
                PublishRoster();
            }
            finally
            {
                IsSaving = false;
            }
        }

        /// <summary>Delete a persona. The last one cannot be deleted.</summary>
        public async Task DeleteAsync(string id)
        {
            if (_roster.Count <= 1) throw new InvalidOperationException("Cannot delete the last persona");
            var removed = _roster.FirstOrDefault(p => p.Id == id);
            if (removed == null) return;
            _roster = _roster.Where(p => p.Id != removed.Id).ToList();
            await _storage.DeleteAvatarAsync(removed.AvatarPath);
            if (_selectedId == removed.Id)
            {
                _selectedId = _roster[0].Id;
                Activate(_roster[0]);
            }
            await _storage.SaveAsync(_roster, _selectedId);
            PublishRoster();
        }

        public Task<byte[]> ReadAvatarAsync(Persona persona)
        {
            var stored = _roster.FirstOrDefault(p => p.Id == persona?.AvatarId);
            return _storage.ReadAvatarAsync(stored?.AvatarPath);
        }

        private static int ClampDepth(int depth) => depth < 0 ? 0 : (depth > 100 ? 100 : depth);
        private static int ClampPosition(int position) => position < 0 || position > 3 ? 0 : position;
        private static int ClampRole(int role) => role < 0 || role > 2 ? 0 : role;

        // Convert a roster record to the UI model. The record id rides in AvatarId.
        private Persona ToPersona(StoredPersona p, bool selected) => new Persona
        {
            AvatarId = p.Id,
            Name = p.Name ?? "",
            Description = p.Description ?? "",
            Position = (PersonaPosition)ClampPosition(p.Position),
            Role = (PersonaRole)ClampRole(p.Role),
            Depth = p.Depth,
            Lorebook = p.Lorebook ?? "",
            IsSelected = selected,
            AvatarPath = _storage.ResolveAvatarPath(p.AvatarPath)
        };
    }
}
