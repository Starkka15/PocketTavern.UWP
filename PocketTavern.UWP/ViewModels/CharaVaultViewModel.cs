using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using PocketTavern.UWP.Services;

namespace PocketTavern.UWP.ViewModels
{
    /// <summary>A character card listed by a CharaVault server.</summary>
    public class CharaVaultCardItem : INotifyPropertyChanged
    {
        public string File { get; set; } = "";
        public string Folder { get; set; } = "";
        public string Name { get; set; } = "";
        public string Creator { get; set; } = "";
        public List<string> Tags { get; set; } = new List<string>();
        public bool Nsfw { get; set; }
        public string DescriptionPreview { get; set; } = "";
        public string FirstMesPreview { get; set; } = "";

        // Full details, loaded when the card is opened.
        public string FullDescription { get; set; }
        public string FullFirstMes { get; set; }
        public string Personality { get; set; }
        public string Scenario { get; set; }

        public string Id => Folder + "/" + File;
        public string Initial => !string.IsNullOrEmpty(Name) ? Name.Substring(0, 1).ToUpper() : "?";
        public string CreatorLine => string.IsNullOrEmpty(Creator) ? "" : "by " + Creator;
        public Visibility NsfwVisibility => Nsfw ? Visibility.Visible : Visibility.Collapsed;

        public event PropertyChangedEventHandler PropertyChanged;

        private ImageSource _avatarImage;
        public ImageSource AvatarImage
        {
            get => _avatarImage;
            set
            {
                if (_avatarImage == value) return;
                _avatarImage = value;
                OnPropertyChanged();
            }
        }

        private void OnPropertyChanged([CallerMemberName] string name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public class CharaVaultLorebookEntry
    {
        public string Name { get; set; } = "";
        public string Content { get; set; } = "";
        public List<string> Keys { get; set; } = new List<string>();
    }

    /// <summary>A lorebook listed by a CharaVault server.</summary>
    public class CharaVaultLorebookItem
    {
        public int Id { get; set; }
        public string File { get; set; } = "";
        public string Folder { get; set; } = "";
        public string Name { get; set; } = "";
        public string Creator { get; set; } = "";
        public string Description { get; set; } = "";
        public List<string> Topics { get; set; } = new List<string>();
        public int EntryCount { get; set; }
        public int TokenCount { get; set; }
        public string Keywords { get; set; } = "";
        public int StarCount { get; set; }
        public bool Nsfw { get; set; }

        // Loaded when the lorebook is opened.
        public List<CharaVaultLorebookEntry> Entries { get; set; }

        public string CreatorLine => string.IsNullOrEmpty(Creator) ? "" : "by " + Creator;
        public string StatsLine => StarCount > 0
            ? EntryCount + " entries  ·  ★ " + StarCount
            : EntryCount + " entries";
        public Visibility NsfwVisibility => Nsfw ? Visibility.Visible : Visibility.Collapsed;
    }

    public enum CharaVaultContentType { Characters, Lorebooks, MyUploads }

    public enum CharaVaultNsfwFilter { All, SfwOnly, NsfwOnly }

    /// <summary>
    /// State and actions of the CharaVault browser. Every method runs on the UI thread and
    /// reports failures through <see cref="Error"/>; the page redraws on <see cref="Changed"/>.
    /// </summary>
    public class CharaVaultViewModel : ViewModelBase
    {
        public const int PageSize = 50;

        /// <summary>Raised after any state change.</summary>
        public event EventHandler Changed;

        public ObservableCollection<CharaVaultCardItem> Cards { get; } = new ObservableCollection<CharaVaultCardItem>();
        public ObservableCollection<CharaVaultLorebookItem> Lorebooks { get; } = new ObservableCollection<CharaVaultLorebookItem>();

        public CharaVaultContentType ContentType { get; private set; } = CharaVaultContentType.Characters;
        public string SearchQuery { get; private set; } = "";
        public bool IsLoading { get; private set; }
        public bool IsLoadingMore { get; private set; }
        public int CurrentPage { get; private set; } = 1;
        public int TotalPages { get; private set; } = 1;
        public int TotalCount { get; private set; }
        public CharaVaultNsfwFilter NsfwFilter { get; private set; } = CharaVaultNsfwFilter.All;
        public List<string> SelectedTags { get; private set; } = new List<string>();
        public List<CharaVaultTagCount> AvailableTags { get; private set; } = new List<CharaVaultTagCount>();
        public string Error { get; private set; }

        public string ServerUrl { get; private set; } = "";
        public bool IsServerConfigured { get; private set; }
        public string Mode { get; private set; } = CharaVaultClient.ModeLocal;
        public bool IsNetMode => Mode == CharaVaultClient.ModeNet;
        public bool IsLoggedIn { get; private set; }
        public string Email { get; private set; }
        public bool NsfwVerified { get; private set; }

        public int? TotalCards { get; private set; }
        public int? TotalLorebooks { get; private set; }

        /// <summary>Set by a login that needs a second step.</summary>
        public string ChallengeToken { get; private set; }

        public bool HasMore => CurrentPage < TotalPages;
        public bool IsEmpty => ContentType == CharaVaultContentType.Lorebooks ? Lorebooks.Count == 0 : Cards.Count == 0;
        public bool CanShowMyUploads => IsNetMode && IsLoggedIn;

        // Bumped whenever the result list is replaced, so late answers are dropped.
        private int _generation;

        private void Notify() => Changed?.Invoke(this, EventArgs.Empty);

        public void ClearError() => Error = null;

        private bool? NsfwParam()
        {
            switch (NsfwFilter)
            {
                case CharaVaultNsfwFilter.SfwOnly: return false;
                case CharaVaultNsfwFilter.NsfwOnly: return true;
                default: return null;
            }
        }

        // ── Loading and server choice ───────────────────────────────────────────

        public async Task LoadAsync()
        {
            var url = App.Settings.GetCharaVaultUrl() ?? "";
            var mode = App.Settings.GetCharaVaultMode();

            // Earlier versions of this app used charavault.net whenever no URL was set and
            // kept no mode. A saved login with no URL is such a setup: keep it working.
            if (mode != CharaVaultClient.ModeNet && string.IsNullOrWhiteSpace(url) && CharaVaultClient.HasSession)
            {
                mode = CharaVaultClient.ModeNet;
                App.Settings.SaveCharaVaultMode(mode);
            }

            var hasSession = CharaVaultClient.HasSession;
            ServerUrl = url;
            Mode = mode;
            IsServerConfigured = mode == CharaVaultClient.ModeNet || !string.IsNullOrWhiteSpace(url);
            IsLoggedIn = mode == CharaVaultClient.ModeNet && hasSession;
            Email = hasSession ? App.Settings.GetCharaVaultEmail() : null;
            Notify();

            if (mode == CharaVaultClient.ModeNet && hasSession)
            {
                try
                {
                    NsfwVerified = await CharaVaultClient.GetMeNsfwVerifiedAsync();
                    IsLoggedIn = true;
                }
                catch (Exception)
                {
                    App.Settings.ClearCharaVaultSession();
                    IsLoggedIn = false;
                    Email = null;
                    NsfwVerified = false;
                }
                Notify();
            }

            if (IsServerConfigured)
            {
                var stats = LoadStatsAsync();
                var tags = LoadTagsAsync();
                await SearchAsync(SearchQuery);
                await stats;
                await tags;
            }
        }

        /// <summary>Stores the self-hosted server URL without loading anything.</summary>
        public void SaveServerUrl(string url)
        {
            App.Settings.SaveCharaVaultUrl((url ?? "").Trim());
            ServerUrl = App.Settings.GetCharaVaultUrl() ?? "";
            IsServerConfigured = Mode == CharaVaultClient.ModeNet || !string.IsNullOrWhiteSpace(ServerUrl);
            ClearResults();
            Error = null;
            Notify();
        }

        /// <summary>Stores the self-hosted server URL and loads from it.</summary>
        public async Task SetServerUrlAsync(string url)
        {
            SaveServerUrl(url);
            if (!string.IsNullOrWhiteSpace(ServerUrl))
            {
                var stats = LoadStatsAsync();
                await SearchAsync(SearchQuery);
                await stats;
            }
        }

        public async Task SetModeAsync(string mode)
        {
            App.Settings.SaveCharaVaultMode(mode);
            Mode = mode;
            ClearResults();
            Error = null;
            Notify();
            await LoadAsync();
        }

        private void ClearResults()
        {
            _generation++;
            Cards.Clear();
            Lorebooks.Clear();
            CurrentPage = 1;
            TotalPages = 1;
            TotalCount = 0;
        }

        private async Task LoadStatsAsync()
        {
            try
            {
                TotalCards = await CharaVaultClient.GetTotalCardsAsync();
                Notify();
            }
            catch (Exception) { /* the count is optional */ }
        }

        private async Task LoadLorebookStatsAsync()
        {
            try
            {
                TotalLorebooks = await CharaVaultClient.GetTotalLorebooksAsync();
                Notify();
            }
            catch (Exception) { /* the count is optional */ }
        }

        private async Task LoadTagsAsync()
        {
            try
            {
                AvailableTags = await CharaVaultClient.GetTagsAsync();
                Notify();
            }
            catch (Exception) { /* the tag list is optional */ }
        }

        // ── Account ─────────────────────────────────────────────────────────────

        /// <summary>
        /// Logs in. Returns null on success, "2fa" when a code is needed next
        /// (see <see cref="Verify2faAsync"/>), otherwise the error to show.
        /// </summary>
        public async Task<string> LoginAsync(string email, string password)
        {
            try
            {
                var result = await CharaVaultClient.LoginAsync(email, password);
                if (result.Requires2fa)
                {
                    ChallengeToken = result.ChallengeToken;
                    return "2fa";
                }
                if (result.Token != null && result.HasUser)
                {
                    await CompleteLoginAsync(result);
                    return null;
                }
                return "Login failed";
            }
            catch (Exception ex)
            {
                return string.IsNullOrEmpty(ex.Message) ? "Login failed" : ex.Message;
            }
        }

        /// <summary>Second login step. Returns null on success, otherwise the error to show.</summary>
        public async Task<string> Verify2faAsync(string code)
        {
            if (ChallengeToken == null) return "2FA verification failed";
            try
            {
                var result = await CharaVaultClient.Verify2faAsync(ChallengeToken, code);
                if (result.Token != null && result.HasUser)
                {
                    await CompleteLoginAsync(result);
                    return null;
                }
                return "2FA verification failed";
            }
            catch (Exception ex)
            {
                return string.IsNullOrEmpty(ex.Message) ? "2FA verification failed" : ex.Message;
            }
        }

        private async Task CompleteLoginAsync(CharaVaultLoginResult result)
        {
            App.Settings.SaveCharaVaultSession(result.Token, result.Email ?? "");
            ChallengeToken = null;
            IsLoggedIn = true;
            Email = result.Email;
            NsfwVerified = result.NsfwVerified;
            Notify();

            var stats = LoadStatsAsync();
            var tags = LoadTagsAsync();
            await SearchAsync(SearchQuery);
            await stats;
            await tags;
        }

        public async Task LogoutAsync()
        {
            App.Settings.ClearCharaVaultSession();
            IsLoggedIn = false;
            Email = null;
            NsfwVerified = false;
            if (ContentType == CharaVaultContentType.MyUploads)
                ContentType = CharaVaultContentType.Characters;
            ClearResults();
            Notify();
            await SearchAsync(SearchQuery);
        }

        public async Task VerifyAgeAsync()
        {
            try
            {
                var newToken = await CharaVaultClient.VerifyAgeAsync();
                if (!string.IsNullOrWhiteSpace(newToken))
                    App.Settings.SaveCharaVaultSession(newToken, Email ?? "");
                NsfwVerified = true;
                Notify();
                await SearchAsync(SearchQuery);
            }
            catch (Exception ex)
            {
                Error = "Age verification failed: " + ex.Message;
                Notify();
            }
        }

        // ── Browsing ────────────────────────────────────────────────────────────

        public async Task SetContentTypeAsync(CharaVaultContentType type)
        {
            ContentType = type;
            SearchQuery = "";
            ClearResults();
            Notify();

            if (type == CharaVaultContentType.Lorebooks)
            {
                var stats = LoadLorebookStatsAsync();
                await SearchAsync("");
                await stats;
            }
            else
            {
                await SearchAsync("");
            }
        }

        public Task SetNsfwFilterAsync(CharaVaultNsfwFilter filter)
        {
            NsfwFilter = filter;
            return SearchAsync(SearchQuery);
        }

        public Task SetTagsAsync(IEnumerable<string> tags)
        {
            SelectedTags = new List<string>(tags ?? new string[0]);
            return SearchAsync(SearchQuery);
        }

        /// <summary>Starts over at page 1 with the given query.</summary>
        public Task SearchAsync(string query)
        {
            SearchQuery = query ?? "";
            return LoadPageAsync(1, false);
        }

        public Task LoadMoreAsync()
        {
            if (IsLoading || IsLoadingMore || CurrentPage >= TotalPages) return Task.CompletedTask;
            return LoadPageAsync(CurrentPage + 1, true);
        }

        public Task GoToPageAsync(int page)
        {
            if (page < 1 || page > TotalPages || page == CurrentPage) return Task.CompletedTask;
            return LoadPageAsync(page, false);
        }

        private async Task LoadPageAsync(int page, bool append)
        {
            if (!IsServerConfigured) return;

            var type = ContentType;
            int generation;
            if (append)
            {
                generation = _generation;
                IsLoadingMore = true;
            }
            else
            {
                generation = ++_generation;
                Cards.Clear();
                Lorebooks.Clear();
                IsLoading = true;
                IsLoadingMore = false;
                Error = null;
            }
            Notify();

            try
            {
                var tags = SelectedTags.Count > 0 ? SelectedTags : null;
                if (type == CharaVaultContentType.Lorebooks)
                {
                    var result = await CharaVaultClient.SearchLorebooksAsync(SearchQuery, tags, NsfwParam(), page, PageSize);
                    if (generation != _generation) return;
                    foreach (var item in result.Items) Lorebooks.Add(item);
                    CurrentPage = page;
                    if (!append)
                    {
                        TotalPages = result.TotalPages;
                        TotalCount = result.TotalCount;
                    }
                }
                else
                {
                    var result = type == CharaVaultContentType.MyUploads
                        ? await CharaVaultClient.GetMyUploadsAsync(page, PageSize)
                        : await CharaVaultClient.SearchAsync(SearchQuery, tags, NsfwParam(), page, PageSize);
                    if (generation != _generation) return;
                    foreach (var item in result.Items) Cards.Add(item);
                    CurrentPage = page;
                    if (!append)
                    {
                        TotalPages = result.TotalPages;
                        TotalCount = result.TotalCount;
                    }
                    var thumbnails = LoadThumbnailsAsync(result.Items, generation);   // not awaited: it catches its own errors
                }
            }
            catch (Exception ex)
            {
                if (generation != _generation) return;
                DebugLogger.LogError("CharaVault", "Search failed", ex);
                Error = string.IsNullOrEmpty(ex.Message)
                    ? (type == CharaVaultContentType.MyUploads ? "Failed to load uploads" : "Search failed")
                    : ex.Message;
            }
            finally
            {
                if (generation == _generation)
                {
                    IsLoading = false;
                    IsLoadingMore = false;
                    Notify();
                }
            }
        }

        // Card pictures load one at a time and stop when the list is replaced.
        private async Task LoadThumbnailsAsync(List<CharaVaultCardItem> items, int generation)
        {
            try
            {
                foreach (var item in items)
                {
                    if (generation != _generation) return;
                    try
                    {
                        var bytes = await CharaVaultClient.GetImageBytesAsync(CharaVaultClient.BuildImageUrl(item));
                        if (bytes == null || bytes.Length == 0) continue;
                        if (generation != _generation) return;
                        item.AvatarImage = await DecodeAsync(bytes, 112);
                    }
                    catch (Exception)
                    {
                        // The initial letter stays in place of the picture.
                    }
                }
            }
            catch (Exception) { }
        }

        /// <summary>Decodes picture bytes on the UI thread, scaled down to the given width.</summary>
        public static async Task<ImageSource> DecodeAsync(byte[] bytes, int decodeWidth)
        {
            if (ImageConversionService.IsWebP(bytes))
                bytes = await ImageConversionService.DecodeWebPToPngAsync(bytes);
            if (bytes == null || bytes.Length == 0) return null;
            using (var ms = new MemoryStream(bytes))
            {
                var bmp = new BitmapImage();
                if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
                await bmp.SetSourceAsync(ms.AsRandomAccessStream());
                return bmp;
            }
        }

        // ── Preview and import ──────────────────────────────────────────────────

        /// <summary>The card with its full text; the list item itself when the server has no more.</summary>
        public async Task<CharaVaultCardItem> GetCardDetailsAsync(CharaVaultCardItem item)
        {
            try
            {
                var full = await CharaVaultClient.GetCardDetailsAsync(item.Folder, item.File);
                full.AvatarImage = item.AvatarImage;
                return full;
            }
            catch (Exception)
            {
                return item;
            }
        }

        /// <summary>Returns null on success, otherwise the error to show.</summary>
        public async Task<string> ImportCharacterAsync(CharaVaultCardItem item)
        {
            if (item == null) return "No item selected.";
            try
            {
                await CharaVaultClient.ImportCardAsync(item);
                return null;
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("CharaVault", "Import failed", ex);
                return string.IsNullOrEmpty(ex.Message) ? "Import failed" : ex.Message;
            }
        }

        /// <summary>The lorebook with its entries; the list item itself when that fails.</summary>
        public async Task<CharaVaultLorebookItem> GetLorebookDetailsAsync(CharaVaultLorebookItem item)
        {
            try
            {
                return await CharaVaultClient.GetLorebookDetailsAsync(item.Id);
            }
            catch (Exception)
            {
                return item;
            }
        }

        /// <summary>Returns null on success, otherwise the error to show.</summary>
        public async Task<string> ImportLorebookAsync(CharaVaultLorebookItem item)
        {
            if (item == null) return "No item selected.";
            try
            {
                await CharaVaultClient.ImportLorebookAsync(item);
                return null;
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("CharaVault", "Lorebook import failed", ex);
                return string.IsNullOrEmpty(ex.Message) ? "Import failed" : ex.Message;
            }
        }

        /// <summary>
        /// Uploads a local character to the CharaVault server in use.
        /// Returns the card name the server reports; throws with a message on failure.
        /// </summary>
        public static Task<string> UploadCharacterAsync(string characterFileName)
            => CharaVaultClient.UploadCharacterAsync(characterFileName);
    }
}
