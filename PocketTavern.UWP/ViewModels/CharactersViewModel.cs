using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using PocketTavern.UWP.Models;
using PocketTavern.UWP.Services;
using Windows.Storage;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;

namespace PocketTavern.UWP.ViewModels
{
    /// <summary>Binding wrapper for a character in the list. Create on the UI thread.</summary>
    public class CharacterListItem
    {
        public Character Character { get; }

        public string Name        => Character.Name;
        public bool   IsFavorite  => Character.IsFavorite;
        public string Avatar      => Character.Avatar;
        public string Initial     => !string.IsNullOrEmpty(Name) ? Name.Substring(0, 1).ToUpper() : "?";

        /// <summary>The character's file name, the key every storage call takes.</summary>
        public string FileName    => Character.Avatar ?? Character.Name;

        /// <summary>First 100 characters of the description, like the Android list.</summary>
        public string Description { get; }
        public bool HasDescription => !string.IsNullOrWhiteSpace(Description);

        /// <summary>True when a lorebook is attached or the card carries its own book.</summary>
        public bool HasLorebook => !string.IsNullOrEmpty(Character.AttachedWorldInfo) || Character.HasCharacterBook;
        public bool HasAttachedLorebook => !string.IsNullOrEmpty(Character.AttachedWorldInfo);
        public string LorebookLabel => "Lorebook: " + (Character.AttachedWorldInfo ?? "");

        public string AvatarLocalPath { get; }
        public bool   HasAvatar       { get; }
        public ImageSource AvatarSource { get; }

        public CharacterListItem(Character character)
        {
            Character = character;
            var description = character.Description ?? "";
            Description = description.Length > 100 ? description.Substring(0, 100) : description;

            AvatarLocalPath = App.Characters.GetAvatarPath(FileName);
            HasAvatar = App.Characters.AvatarExists(FileName);
            if (HasAvatar)
            {
                try
                {
                    // The file can be replaced from the editor, so never serve a cached decode
                    AvatarSource = new BitmapImage
                    {
                        CreateOptions = BitmapCreateOptions.IgnoreImageCache,
                        DecodePixelWidth = 96,
                        UriSource = new Uri(AvatarLocalPath)
                    };
                }
                catch
                {
                    HasAvatar = false;
                }
            }
        }
    }

    public class CharactersViewModel : ViewModelBase
    {
        private ObservableCollection<CharacterListItem> _characters = new ObservableCollection<CharacterListItem>();
        private string _searchQuery = "";
        private bool _isLoading;
        private string _error;

        private List<Character> _allCharacters = new List<Character>();

        // Translation that is waiting for the user's choice of fields
        private string _pendingTranslateFileName;

        public ObservableCollection<CharacterListItem> Characters
        {
            get => _characters;
            set => Set(ref _characters, value);
        }

        public string SearchQuery
        {
            get => _searchQuery;
            set { if (Set(ref _searchQuery, value)) FilterCharacters(); }
        }

        public bool IsLoading
        {
            get => _isLoading;
            set => Set(ref _isLoading, value);
        }

        /// <summary>Message of the last failed action, or null.</summary>
        public string Error
        {
            get => _error;
            set => Set(ref _error, value);
        }

        /// <summary>Fields that look like they need translating, for the dialog's initial checks.</summary>
        public IList<TranslateCardService.Field> PendingTranslateFields { get; private set; }
            = new List<TranslateCardService.Field>();

        public bool HasPendingTranslation => _pendingTranslateFileName != null;

        /// <summary>Favorites first, then by name (the Android list order).</summary>
        public async Task LoadAsync()
        {
            IsLoading = true;
            try
            {
                _allCharacters = await App.Characters.GetAllCharactersAsync();
                FilterCharacters();
            }
            catch (Exception ex)
            {
                Error = ex.Message;
            }
            finally
            {
                IsLoading = false;
            }
        }

        /// <summary>
        /// Import a character card (PNG, .charx or JSON). When fields of the new card do not read
        /// as the app's language, a translation is left pending for the dialog. Returns false
        /// and sets <see cref="Error"/> on failure.
        /// </summary>
        public async Task<bool> ImportLocalCharacterAsync(StorageFile file)
        {
            Error = null;
            ClearPendingTranslation();
            try
            {
                var fileName = await App.Characters.ImportCharacterCardAsync(file);
                await LoadAsync();

                var fields = await DetectFieldsAsync(fileName);
                if (fields.Count > 0)
                {
                    _pendingTranslateFileName = fileName;
                    PendingTranslateFields = fields;
                }
                return true;
            }
            catch (Exception ex)
            {
                Error = "Import failed: " + ex.Message;
                return false;
            }
        }

        /// <summary>Offer translation for a character that is already in the list.</summary>
        public async Task RequestTranslateExistingAsync(CharacterListItem item)
        {
            if (item == null) return;
            var fields = await DetectFieldsAsync(item.FileName);
            _pendingTranslateFileName = item.FileName;
            PendingTranslateFields = fields;
        }

        public void ClearPendingTranslation()
        {
            _pendingTranslateFileName = null;
            PendingTranslateFields = new List<TranslateCardService.Field>();
        }

        /// <summary>
        /// Translate the chosen fields of the pending character and save it. Nothing is saved
        /// unless every field translated. Returns null on success, otherwise the error text
        /// (the translation stays pending so the user can try again).
        /// </summary>
        public async Task<string> TranslatePendingAsync(IList<TranslateCardService.Field> fields)
        {
            var fileName = _pendingTranslateFileName;
            if (fileName == null) return null;
            try
            {
                var config = App.Settings.GetLlmConfig();
                var character = await App.Characters.GetCharacterAsync(fileName);
                if (character == null) return "Character not found";

                var translated = await TranslateCardService.TranslateAsync(character, fields, config);
                await App.Characters.SaveCharacterAsync(fileName, translated);
                ClearPendingTranslation();
                await LoadAsync();
                return null;
            }
            catch (Exception ex)
            {
                return string.IsNullOrEmpty(ex.Message) ? "Translation failed" : ex.Message;
            }
        }

        private static async Task<List<TranslateCardService.Field>> DetectFieldsAsync(string fileName)
        {
            try
            {
                var character = await App.Characters.GetCharacterAsync(fileName);
                return TranslateCardService.DetectFields(character);
            }
            catch
            {
                return new List<TranslateCardService.Field>();
            }
        }

        /// <summary>Delete a character and its chats. Returns false and sets <see cref="Error"/> on failure.</summary>
        public async Task<bool> DeleteAsync(CharacterListItem item)
        {
            if (item == null) return false;
            try
            {
                await App.Characters.DeleteCharacterAsync(item.FileName);
                await LoadAsync();
                return true;
            }
            catch (Exception ex)
            {
                Error = ex.Message;
                return false;
            }
        }

        public async Task ToggleFavoriteAsync(CharacterListItem item)
        {
            if (item == null) return;
            try
            {
                await App.Characters.SetFavoriteAsync(item.FileName, !item.IsFavorite);
                await LoadAsync();
            }
            catch (Exception ex)
            {
                Error = ex.Message;
            }
        }

        /// <summary>
        /// Upload the character's card to the CharaVault server in use. Returns the success
        /// line, or null with <see cref="Error"/> set.
        /// </summary>
        public async Task<string> UploadToCharaVaultAsync(CharacterListItem item)
        {
            if (item == null) return null;
            Error = null;
            try
            {
                await CharaVaultClient.UploadCharacterAsync(item.FileName);
                return "Uploaded \"" + item.Name + "\" to CharaVault";
            }
            catch (Exception ex)
            {
                var message = ex.Message ?? "";
                Error = message.StartsWith("Upload failed", StringComparison.OrdinalIgnoreCase)
                    ? message : "Upload failed: " + message;
                return null;
            }
        }

        private void FilterCharacters()
        {
            Characters.Clear();
            var q = (SearchQuery ?? "").Trim().ToLowerInvariant();
            foreach (var ch in _allCharacters)
            {
                if (q.Length == 0 || Matches(ch, q))
                    Characters.Add(new CharacterListItem(ch));
            }
        }

        // Name or any tag
        private static bool Matches(Character ch, string query)
        {
            if ((ch.Name ?? "").ToLowerInvariant().Contains(query)) return true;
            if (ch.Tags != null)
            {
                foreach (var tag in ch.Tags)
                {
                    if ((tag ?? "").ToLowerInvariant().Contains(query)) return true;
                }
            }
            return false;
        }
    }
}
