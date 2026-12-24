using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PocketTavern.UWP.Data;
using PocketTavern.UWP.Models;
using PocketTavern.UWP.Services;
using Windows.Storage;
using Windows.Storage.AccessCache;
using Windows.Storage.Pickers;

namespace PocketTavern.UWP.ViewModels
{
    /// <summary>One line of the import log.</summary>
    public class StImportLogLine
    {
        public string Text { get; set; } = "";
        public bool IsError => Text.StartsWith("ERROR", StringComparison.Ordinal);
        public bool IsDone => Text.StartsWith("Done.", StringComparison.Ordinal);
        public bool IsImported => Text.StartsWith("Imported", StringComparison.Ordinal);
        public override string ToString() => Text;
    }

    /// <summary>
    /// Mirrors Android StImportViewModel.
    /// Imports characters, lorebooks, and chats from either:
    ///  - A local SillyTavern data folder (picked via FolderPicker): characters/*.png,
    ///    worlds/*.json (or world_info/), chats/{character}/*.jsonl
    ///  - A running SillyTavern server over HTTP: characters and lorebooks
    /// On top of the Android behavior an interrupted import can be resumed (the phone
    /// suspends apps far more readily).
    /// </summary>
    public class StImportViewModel : ViewModelBase
    {
        // Cookies are replayed by hand, exactly as captured from Set-Cookie (like Android),
        // so the handler must not keep its own cookie jar.
        private static readonly HttpClient _http = new HttpClient(new HttpClientHandler { UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(300)
        };

        private readonly LoreBookStorage _lorebookStorage = new LoreBookStorage();

        // ── State ──────────────────────────────────────────────────────────────

        private string _serverUrl = "";
        private string _username = "";
        private string _password = "";
        private bool _isImporting = false;
        private bool _isComplete = false;
        private int _currentProgress = 0;
        private int _totalProgress = 0;
        private string _currentItem = "";
        private int _charactersImported = 0;
        private int _lorebooksImported = 0;
        private int _chatsImported = 0;
        private int _errors = 0;
        private bool _cancelRequested = false;

        public string ServerUrl { get => _serverUrl; set => Set(ref _serverUrl, value); }
        public string Username  { get => _username;  set => Set(ref _username,  value); }
        public string Password  { get => _password;  set => Set(ref _password,  value); }

        public bool IsImporting   { get => _isImporting;   set => Set(ref _isImporting,   value); }
        public bool IsComplete    { get => _isComplete;     set => Set(ref _isComplete,    value); }
        public int CurrentProgress { get => _currentProgress; set => Set(ref _currentProgress, value); }
        public int TotalProgress   { get => _totalProgress;   set => Set(ref _totalProgress,   value); }
        public string CurrentItem  { get => _currentItem;     set => Set(ref _currentItem,     value); }
        public int CharactersImported { get => _charactersImported; set => Set(ref _charactersImported, value); }
        public int LorebooksImported  { get => _lorebooksImported;  set => Set(ref _lorebooksImported,  value); }
        public int ChatsImported      { get => _chatsImported;      set => Set(ref _chatsImported,      value); }
        public int Errors             { get => _errors;              set => Set(ref _errors,             value); }

        public ObservableCollection<StImportLogLine> Log { get; } = new ObservableCollection<StImportLogLine>();

        /// <summary>Stop after the item in flight (called when the page is left).</summary>
        public void Cancel() => _cancelRequested = true;

        // ── Checkpoint ────────────────────────────────────────────────────────

        private static readonly string CheckpointPath =
            Path.Combine(ApplicationData.Current.LocalFolder.Path, "import_checkpoint.json");

        private const string VaultResource = "PocketTavernSTImport";

        private class ImportCheckpoint
        {
            [JsonProperty("sourceType")]  public string SourceType { get; set; } = ""; // "folder" or "server"
            [JsonProperty("serverUrl")]   public string ServerUrl { get; set; } = "";
            [JsonProperty("username")]    public string Username { get; set; } = "";
            [JsonProperty("folderToken")] public string FolderToken { get; set; } = "";
            [JsonProperty("chars")]       public HashSet<string> ImportedChars { get; set; } = new HashSet<string>();
            [JsonProperty("lorebooks")]   public HashSet<string> ImportedLorebooks { get; set; } = new HashSet<string>();
            [JsonProperty("chats")]       public HashSet<string> ImportedChats { get; set; } = new HashSet<string>();
        }

        private ImportCheckpoint _checkpoint;

        private bool _hasResumeCheckpoint;
        public bool HasResumeCheckpoint
        {
            get => _hasResumeCheckpoint;
            set => Set(ref _hasResumeCheckpoint, value);
        }

        public void CheckForCheckpoint()
        {
            try { HasResumeCheckpoint = File.Exists(CheckpointPath); }
            catch { HasResumeCheckpoint = false; }
        }

        private void LoadCheckpoint()
        {
            try
            {
                if (File.Exists(CheckpointPath))
                {
                    _checkpoint = JsonConvert.DeserializeObject<ImportCheckpoint>(File.ReadAllText(CheckpointPath))
                        ?? new ImportCheckpoint();
                }
                else _checkpoint = new ImportCheckpoint();
            }
            catch { _checkpoint = new ImportCheckpoint(); }
            if (_checkpoint.ImportedChars == null) _checkpoint.ImportedChars = new HashSet<string>();
            if (_checkpoint.ImportedLorebooks == null) _checkpoint.ImportedLorebooks = new HashSet<string>();
            if (_checkpoint.ImportedChats == null) _checkpoint.ImportedChats = new HashSet<string>();
        }

        private void SaveCheckpoint()
        {
            try { File.WriteAllText(CheckpointPath, JsonConvert.SerializeObject(_checkpoint)); }
            catch { }
        }

        public void ClearCheckpoint()
        {
            if (_checkpoint == null) LoadCheckpoint();
            if (!string.IsNullOrEmpty(_checkpoint.ServerUrl))
            {
                try
                {
                    var vault = new Windows.Security.Credentials.PasswordVault();
                    vault.Remove(vault.Retrieve(VaultResource, _checkpoint.ServerUrl));
                }
                catch { }
            }
            _checkpoint = new ImportCheckpoint();
            try { if (File.Exists(CheckpointPath)) File.Delete(CheckpointPath); }
            catch { }
            HasResumeCheckpoint = false;
        }

        // ── Reset ──────────────────────────────────────────────────────────────

        public void ResetState()
        {
            IsImporting = false;
            IsComplete = false;
            CurrentProgress = 0;
            TotalProgress = 0;
            CurrentItem = "";
            CharactersImported = 0;
            LorebooksImported = 0;
            ChatsImported = 0;
            Errors = 0;
            Log.Clear();
        }

        // ── Folder Import ──────────────────────────────────────────────────────

        /// <summary>
        /// Opens a folder picker and imports ST data from the selected folder.
        /// Looks for characters/, worlds/ (or world_info/), chats/ sub-folders.
        /// </summary>
        public async Task ImportFromFolderAsync(bool isResume = false)
        {
            if (IsImporting) return;

            StorageFolder folder;
            try
            {
                if (isResume && _checkpoint != null && !string.IsNullOrEmpty(_checkpoint.FolderToken)
                    && StorageApplicationPermissions.FutureAccessList.ContainsItem(_checkpoint.FolderToken))
                {
                    folder = await StorageApplicationPermissions.FutureAccessList
                        .GetFolderAsync(_checkpoint.FolderToken);
                }
                else
                {
                    isResume = false;
                    var picker = new FolderPicker();
                    picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
                    picker.FileTypeFilter.Add("*");
                    folder = await picker.PickSingleFolderAsync();
                    if (folder == null) return;
                    // Fresh import — clear any old checkpoint
                    ClearCheckpoint();
                    ResetState();
                }
            }
            catch (Exception)
            {
                AddLog("ERROR: Could not open folder");
                FinishImport(errors: 1);
                return;
            }

            _cancelRequested = false;
            IsImporting = true;
            IsComplete = false;
            if (!isResume) Log.Clear();
            else AddLog("Resuming from checkpoint...");

            // Save folder token for future resume
            LoadCheckpoint();
            try
            {
                var token = StorageApplicationPermissions.FutureAccessList.Add(folder, "import_folder");
                _checkpoint.SourceType = "folder";
                _checkpoint.FolderToken = token;
                SaveCheckpoint();
            }
            catch { }

            int chars = 0, lorebooks = 0, chats = 0, errors = 0;

            try
            {
                // Characters
                var charsFolder = await TryGetFolderAsync(folder, "characters");
                if (charsFolder != null)
                {
                    var pngs = (await charsFolder.GetFilesAsync())
                        .Where(f => f.Name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    AddLog($"Found {pngs.Count} character PNG(s)");
                    for (int i = 0; i < pngs.Count; i++)
                    {
                        if (_cancelRequested) break;
                        var file = pngs[i];
                        if (_checkpoint.ImportedChars.Contains(file.Name)) continue;
                        UpdateProgress(i + 1, pngs.Count, file.Name);
                        try
                        {
                            var bytes = await CharacterStorage.ReadStorageFileAsync(file);
                            // Same as Android's saveRawPng: keeps the file name, replaces a same-named card
                            await App.Characters.ImportCharacterFromBytesAsync(file.Name, bytes);
                            chars++;
                            _checkpoint.ImportedChars.Add(file.Name);
                            SaveCheckpoint();
                            AddLog("Imported character: " + file.Name);
                        }
                        catch (Exception ex)
                        {
                            errors++;
                            AddLog($"ERROR importing {file.Name}: {ex.Message}");
                        }
                    }
                }
                else
                {
                    AddLog("No characters/ folder found");
                }

                // Worlds / Lorebooks
                var worldsFolder = await TryGetFolderAsync(folder, "worlds")
                    ?? await TryGetFolderAsync(folder, "world_info");
                if (worldsFolder != null && !_cancelRequested)
                {
                    var books = (await worldsFolder.GetFilesAsync())
                        .Where(f => f.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    AddLog($"Found {books.Count} lorebook(s)");
                    foreach (var book in books)
                    {
                        if (_cancelRequested) break;
                        if (_checkpoint.ImportedLorebooks.Contains(book.Name)) continue;
                        try
                        {
                            var text = DecodeUtf8(await CharacterStorage.ReadStorageFileAsync(book));
                            var name = SafeLorebookName(Path.GetFileNameWithoutExtension(book.Name));
                            var entries = ParseWorldInfoJson(text);
                            await _lorebookStorage.SaveLorebookAsync(name, entries);
                            lorebooks++;
                            _checkpoint.ImportedLorebooks.Add(book.Name);
                            SaveCheckpoint();
                            AddLog($"Imported lorebook: {name} ({entries.Count} entries)");
                        }
                        catch (Exception ex)
                        {
                            errors++;
                            AddLog($"ERROR importing {book.Name}: {ex.Message}");
                        }
                    }
                }
                else if (worldsFolder == null)
                {
                    AddLog("No worlds/ folder found");
                }

                // Chats (copy JSONL files preserving directory structure)
                var chatsFolder = await TryGetFolderAsync(folder, "chats");
                if (chatsFolder != null && !_cancelRequested)
                {
                    var result = await ImportChatsFromFolderAsync(chatsFolder);
                    chats += result.Imported;
                    errors += result.Errors;
                }
                else if (chatsFolder == null)
                {
                    AddLog("No chats/ folder found");
                }
            }
            catch (Exception ex)
            {
                errors++;
                AddLog("ERROR: " + ex.Message);
            }
            finally
            {
                if (errors == 0 && !_cancelRequested) ClearCheckpoint();
                else CheckForCheckpoint();
                FinishImport(chars, lorebooks, chats, errors);
            }
        }

        private sealed class ChatImportResult
        {
            public int Imported;
            public int Errors;
        }

        private async Task<ChatImportResult> ImportChatsFromFolderAsync(StorageFolder chatsFolder)
        {
            var result = new ChatImportResult();
            // Each subdir is a character name
            var charDirs = await chatsFolder.GetFoldersAsync();
            foreach (var charDir in charDirs)
            {
                if (_cancelRequested) break;
                var charName = charDir.Name;
                var chatFiles = (await charDir.GetFilesAsync())
                    .Where(f => f.Name.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                foreach (var chatFile in chatFiles)
                {
                    if (_cancelRequested) break;
                    var chatKey = charName + "/" + chatFile.Name;
                    if (_checkpoint != null && _checkpoint.ImportedChats.Contains(chatKey)) continue;
                    try
                    {
                        var bytes = await CharacterStorage.ReadStorageFileAsync(chatFile);
                        var fileName = chatFile.Name;
                        // Write directly to local chat storage directory (the chat reader
                        // understands SillyTavern JSONL as it is)
                        await IoTask.Run(() =>
                        {
                            var destDir = App.Chats.GetChatDir(charName);
                            File.WriteAllBytes(Path.Combine(destDir, fileName), bytes);
                        });
                        result.Imported++;
                        if (_checkpoint != null)
                        {
                            _checkpoint.ImportedChats.Add(chatKey);
                            SaveCheckpoint();
                        }
                        AddLog("Imported chat: " + chatKey);
                    }
                    catch (Exception ex)
                    {
                        result.Errors++;
                        AddLog("ERROR importing chat: " + ex.Message);
                    }
                }
            }
            return result;
        }

        // ── Server Import ──────────────────────────────────────────────────────

        public async Task ImportFromServerAsync(bool isResume = false)
        {
            if (IsImporting) return;

            var baseUrl = (ServerUrl ?? "").Trim().TrimEnd('/');
            if (string.IsNullOrWhiteSpace(baseUrl))
            {
                AddLog("ERROR: Server URL is required");
                return;
            }

            if (!isResume) ClearCheckpoint();
            LoadCheckpoint();
            _checkpoint.SourceType = "server";
            _checkpoint.ServerUrl  = ServerUrl ?? "";
            _checkpoint.Username   = Username ?? "";
            SaveCheckpoint();

            // The password is kept only in the system credential vault, for a resume
            if (!string.IsNullOrEmpty(Password) && !string.IsNullOrEmpty(_checkpoint.ServerUrl))
            {
                try
                {
                    var vault = new Windows.Security.Credentials.PasswordVault();
                    try { vault.Remove(vault.Retrieve(VaultResource, _checkpoint.ServerUrl)); } catch { }
                    vault.Add(new Windows.Security.Credentials.PasswordCredential(
                        VaultResource, _checkpoint.ServerUrl, Password));
                }
                catch { }
            }

            _cancelRequested = false;
            IsImporting = true;
            IsComplete = false;
            if (!isResume) Log.Clear();
            else AddLog("Resuming from checkpoint...");

            int chars = 0, lorebooks = 0, errors = 0;
            bool connected = false;

            try
            {
                // 1. Fetch CSRF token and capture the session cookies from the response.
                //    They are replayed as a raw Cookie header on every later request.
                var csrf = await FetchCsrfTokenAndCookiesAsync(baseUrl);
                var csrfToken = csrf.Token;
                if (csrfToken == null)
                {
                    AddLog("ERROR: Could not fetch CSRF token from " + baseUrl);
                    errors = 1;
                    return;
                }
                connected = true;
                AddLog("Connected to ST server (cookie: " + (csrf.Cookie != null ? "yes" : "none") + ")");

                // 2. Log in if credentials provided (ST multi-user mode requires POST /api/users/login)
                var handle = (Username ?? "").Trim();
                var password = (Password ?? "").Trim();
                var activeCookie = csrf.Cookie;
                if (!string.IsNullOrWhiteSpace(handle))
                {
                    var login = await DoLoginAsync(baseUrl, csrfToken, activeCookie, handle, password);
                    if (!login.Ok)
                    {
                        // Login failed — might not be multi-user mode, warn and continue
                        AddLog("WARN: Login failed or not required — proceeding anyway");
                    }
                    else
                    {
                        activeCookie = login.Cookie;
                        AddLog("Logged in as " + handle);
                    }
                }

                // 3. Import characters
                AddLog("Fetching character list...");
                var characterList = await FetchCharacterListAsync(baseUrl, csrfToken, activeCookie);
                AddLog($"Found {characterList.Count} character(s)");

                for (int i = 0; i < characterList.Count; i++)
                {
                    if (_cancelRequested) break;
                    var name = characterList[i].Name;
                    var filename = characterList[i].Avatar;
                    var checkpointKey = string.IsNullOrEmpty(filename) ? name : filename;
                    if (_checkpoint.ImportedChars.Contains(checkpointKey)) continue;
                    UpdateProgress(i + 1, characterList.Count, name);
                    try
                    {
                        var pngBytes = await ExportCharacterAsync(baseUrl, csrfToken, activeCookie, name, filename);
                        if (pngBytes != null && pngBytes.Length > 0)
                        {
                            var safeName = string.IsNullOrWhiteSpace(filename) ? name + ".png" : filename;
                            await App.Characters.ImportCharacterFromBytesAsync(safeName, pngBytes);
                            chars++;
                            _checkpoint.ImportedChars.Add(checkpointKey);
                            SaveCheckpoint();
                            AddLog("Imported: " + name);
                        }
                        else
                        {
                            errors++;
                            AddLog("ERROR: Empty response for " + name);
                        }
                    }
                    catch (Exception ex)
                    {
                        errors++;
                        AddLog($"ERROR importing {name}: {ex.Message}");
                        DebugLogger.LogError("StImport", "Character import failed", ex);
                    }
                }

                // 4. Import lorebooks
                if (!_cancelRequested)
                {
                    AddLog("Fetching lorebook list...");
                    var lorebookNames = await FetchLorebookListAsync(baseUrl, csrfToken, activeCookie);
                    AddLog($"Found {lorebookNames.Count} lorebook(s)");

                    foreach (var lbName in lorebookNames)
                    {
                        if (_cancelRequested) break;
                        if (_checkpoint.ImportedLorebooks.Contains(lbName)) continue;
                        try
                        {
                            var entries = await FetchLorebookAsync(baseUrl, csrfToken, activeCookie, lbName);
                            await _lorebookStorage.SaveLorebookAsync(SafeLorebookName(lbName), entries);
                            lorebooks++;
                            _checkpoint.ImportedLorebooks.Add(lbName);
                            SaveCheckpoint();
                            AddLog($"Imported lorebook: {lbName} ({entries.Count} entries)");
                        }
                        catch (Exception ex)
                        {
                            errors++;
                            AddLog($"ERROR importing lorebook {lbName}: {ex.Message}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                errors++;
                AddLog("ERROR: " + ex.Message);
            }
            finally
            {
                // Nothing to resume when the server was never reached or everything went through
                if (!connected || (errors == 0 && !_cancelRequested)) ClearCheckpoint();
                else CheckForCheckpoint();
                FinishImport(chars: chars, lorebooks: lorebooks, errors: errors);
            }
        }

        public async Task ResumeImportAsync()
        {
            LoadCheckpoint();
            if (_checkpoint.SourceType == "server")
            {
                ServerUrl = _checkpoint.ServerUrl;
                Username  = _checkpoint.Username;
                try
                {
                    var vault = new Windows.Security.Credentials.PasswordVault();
                    var cred = vault.Retrieve(VaultResource, _checkpoint.ServerUrl);
                    cred.RetrievePassword();
                    Password = cred.Password;
                }
                catch { Password = ""; }
                await ImportFromServerAsync(isResume: true);
            }
            else
            {
                await ImportFromFolderAsync(isResume: true);
            }
        }

        // ── HTTP helpers ───────────────────────────────────────────────────────

        private sealed class CsrfResult
        {
            public string Token;
            public string Cookie;
        }

        private sealed class LoginResult
        {
            public bool Ok;
            public string Cookie;
        }

        private sealed class ServerCharacter
        {
            public string Name;
            public string Avatar;
        }

        /// <summary>GET /csrf-token. Returns the token and the raw cookie header to replay.</summary>
        private async Task<CsrfResult> FetchCsrfTokenAndCookiesAsync(string baseUrl)
        {
            var result = new CsrfResult();
            try
            {
                using (var resp = await _http.GetAsync(baseUrl + "/csrf-token"))
                {
                    var body = await resp.Content.ReadAsStringAsync();
                    if (!resp.IsSuccessStatusCode)
                    {
                        AddLog($"ERROR /csrf-token: HTTP {(int)resp.StatusCode} — {Take(body, 120)}");
                        return result;
                    }
                    result.Cookie = CookieHeaderFrom(resp);
                    var obj = JObject.Parse(body);
                    var token = obj["token"];
                    result.Token = token != null && token.Type == JTokenType.String ? (string)token : null;
                    return result;
                }
            }
            catch (Exception ex)
            {
                AddLog("ERROR /csrf-token: " + ex.Message);
                return new CsrfResult();
            }
        }

        /// <summary>
        /// POST /api/users/login — required for ST multi-user mode. On success the result
        /// carries the cookie string to use from now on; a 404 means single-user mode and is
        /// not a failure.
        /// </summary>
        private async Task<LoginResult> DoLoginAsync(string baseUrl, string csrf, string cookie,
            string handle, string password)
        {
            try
            {
                var bodyJson = new JObject { ["handle"] = handle, ["password"] = password }
                    .ToString(Formatting.None);
                using (var resp = await PostJsonAsync(baseUrl + "/api/users/login", bodyJson, csrf, cookie))
                {
                    var respBody = await resp.Content.ReadAsStringAsync();
                    int code = (int)resp.StatusCode;
                    if (resp.IsSuccessStatusCode)
                    {
                        // Capture updated session cookie from login response
                        var newCookies = CookieHeaderFrom(resp);
                        return new LoginResult { Ok = true, Cookie = newCookies ?? cookie };
                    }
                    if (code == 404)
                    {
                        AddLog("INFO: /api/users/login not found — ST single-user mode, no login needed");
                        return new LoginResult { Ok = true, Cookie = cookie };
                    }
                    if (code == 401 || code == 403)
                    {
                        AddLog($"ERROR: Login rejected ({code}) — check handle/password. Body: {Take(respBody, 80)}");
                        return new LoginResult { Ok = false, Cookie = cookie };
                    }
                    AddLog($"WARN: Login returned HTTP {code} — {Take(respBody, 80)}");
                    return new LoginResult { Ok = true, Cookie = cookie };
                }
            }
            catch (Exception ex)
            {
                AddLog("WARN: Login request failed: " + ex.Message);
                return new LoginResult { Ok = true, Cookie = cookie };
            }
        }

        private async Task<List<ServerCharacter>> FetchCharacterListAsync(
            string baseUrl, string csrf, string cookie)
        {
            var result = new List<ServerCharacter>();
            try
            {
                using (var resp = await PostJsonAsync(baseUrl + "/api/characters/all", "{}", csrf, cookie))
                {
                    var body = await resp.Content.ReadAsStringAsync();
                    if (!resp.IsSuccessStatusCode)
                    {
                        AddLog($"ERROR /api/characters/all: HTTP {(int)resp.StatusCode} — {Take(body, 120)}");
                        return result;
                    }
                    var arr = JArray.Parse(body);
                    foreach (var el in arr)
                    {
                        var obj = el as JObject;
                        if (obj == null) continue;
                        var name = Str(obj["name"]);
                        if (name == null) continue;
                        result.Add(new ServerCharacter { Name = name, Avatar = Str(obj["avatar"]) ?? name + ".png" });
                    }
                    return result;
                }
            }
            catch (Exception ex)
            {
                AddLog("ERROR parsing character list: " + ex.Message);
                return new List<ServerCharacter>();
            }
        }

        private async Task<byte[]> ExportCharacterAsync(string baseUrl, string csrf, string cookie,
            string name, string avatarUrl)
        {
            // ST export endpoint expects {"avatar_url": "<filename>", "format": "png"}
            var body = new JObject { ["avatar_url"] = avatarUrl, ["format"] = "png" }.ToString(Formatting.None);
            using (var resp = await PostJsonAsync(baseUrl + "/api/characters/export", body, csrf, cookie))
            {
                if (!resp.IsSuccessStatusCode)
                {
                    var err = await resp.Content.ReadAsStringAsync();
                    AddLog($"ERROR export {name}: HTTP {(int)resp.StatusCode} — {Take(err, 80)}");
                    return null;
                }
                return await resp.Content.ReadAsByteArrayAsync();
            }
        }

        private async Task<List<string>> FetchLorebookListAsync(string baseUrl, string csrf, string cookie)
        {
            var result = new List<string>();
            try
            {
                using (var resp = await PostJsonAsync(baseUrl + "/api/worldinfo/list", "{}", csrf, cookie))
                {
                    var body = await resp.Content.ReadAsStringAsync();
                    if (!resp.IsSuccessStatusCode)
                    {
                        AddLog($"ERROR /api/worldinfo/list: HTTP {(int)resp.StatusCode} — {Take(body, 120)}");
                        return result;
                    }
                    var arr = JArray.Parse(body);
                    foreach (var el in arr)
                    {
                        var name = el is JObject obj ? Str(obj["name"]) : null;
                        if (name != null) result.Add(name);
                    }
                    return result;
                }
            }
            catch (Exception ex)
            {
                AddLog("ERROR parsing lorebook list: " + ex.Message);
                return new List<string>();
            }
        }

        private async Task<List<WorldInfoEntry>> FetchLorebookAsync(string baseUrl, string csrf,
            string cookie, string name)
        {
            var body = new JObject { ["name"] = name }.ToString(Formatting.None);
            using (var resp = await PostJsonAsync(baseUrl + "/api/worldinfo/get", body, csrf, cookie))
            {
                var text = await resp.Content.ReadAsStringAsync();
                if (!resp.IsSuccessStatusCode)
                {
                    AddLog($"ERROR /api/worldinfo/get {name}: HTTP {(int)resp.StatusCode} — {Take(text, 80)}");
                    return new List<WorldInfoEntry>();
                }
                return ParseWorldInfoJson(text);
            }
        }

        /// <summary>POST a JSON body with the CSRF token and, when there is one, the session cookie. Nothing else is sent.</summary>
        private async Task<HttpResponseMessage> PostJsonAsync(string url, string json,
            string csrfToken, string cookie)
        {
            using (var req = new HttpRequestMessage(HttpMethod.Post, url))
            {
                req.Content = new StringContent(json, Encoding.UTF8, "application/json");
                req.Headers.TryAddWithoutValidation("X-CSRF-Token", csrfToken);
                if (cookie != null)
                    req.Headers.TryAddWithoutValidation("Cookie", cookie);
                return await _http.SendAsync(req);
            }
        }

        /// <summary>All Set-Cookie values with their attributes (;Path=...) stripped, joined as a Cookie header; null when none.</summary>
        private static string CookieHeaderFrom(HttpResponseMessage resp)
        {
            IEnumerable<string> setCookies;
            if (!resp.Headers.TryGetValues("Set-Cookie", out setCookies) || setCookies == null) return null;
            var parts = new List<string>();
            foreach (var c in setCookies)
            {
                if (c == null) continue;
                var semi = c.IndexOf(';');
                var pair = (semi >= 0 ? c.Substring(0, semi) : c).Trim();
                if (pair.Length > 0) parts.Add(pair);
            }
            var header = string.Join("; ", parts);
            return string.IsNullOrWhiteSpace(header) ? null : header;
        }

        // ── World info parser ──────────────────────────────────────────────────

        // Parse ST world info JSON into WorldInfoEntry list
        private static List<WorldInfoEntry> ParseWorldInfoJson(string text)
        {
            try
            {
                var obj = JObject.Parse(text);
                var entries = obj["entries"] as JObject;
                if (entries == null) return new List<WorldInfoEntry>();

                var result = new List<WorldInfoEntry>();
                foreach (var prop in entries.Properties())
                {
                    try
                    {
                        var e = prop.Value as JObject;
                        if (e == null) continue;
                        result.Add(new WorldInfoEntry
                        {
                            Uid           = Scalar(e["uid"]) ?? "",
                            Keys          = StrList(e["key"]),
                            SecondaryKeys = StrList(e["keysecondary"]),
                            Content       = Scalar(e["content"]) ?? "",
                            Comment       = Scalar(e["comment"]) ?? "",
                            Constant      = Bool(e["constant"]) ?? false,
                            Selective     = Bool(e["selective"]) ?? false,
                            Order         = Int(e["order"]) ?? 100,
                            Position      = Int(e["position"]) ?? 0,
                            Depth         = Int(e["depth"]) ?? 4,
                            Probability   = Int(e["probability"]) ?? 100,
                            Enabled       = !(Bool(e["disable"]) ?? false),
                            Group         = Scalar(e["group"]) ?? "",
                            ScanDepth     = Int(e["scanDepth"]) ?? Int(e["scan_depth"]),
                            CaseSensitive = Bool(e["caseSensitive"]) ?? Bool(e["case_sensitive"]) ?? false,
                            MatchWholeWords = Bool(e["matchWholeWords"]) ?? Bool(e["match_whole_words"]) ?? false
                        });
                    }
                    catch { }
                }
                return result;
            }
            catch { return new List<WorldInfoEntry>(); }
        }

        // ── JSON helpers ──────────────────────────────────────────────────────

        private static string Str(JToken t)
            => t != null && t.Type == JTokenType.String ? (string)t : null;

        /// <summary>String form of a string, number or boolean value; null otherwise.</summary>
        private static string Scalar(JToken t)
        {
            if (t == null) return null;
            switch (t.Type)
            {
                case JTokenType.String: return (string)t;
                case JTokenType.Integer: return ((long)t).ToString(System.Globalization.CultureInfo.InvariantCulture);
                case JTokenType.Float:
                case JTokenType.Boolean:
                    return ((JValue)t).ToString(System.Globalization.CultureInfo.InvariantCulture);
                default: return null;
            }
        }

        private static bool? Bool(JToken t)
        {
            if (t == null) return null;
            if (t.Type == JTokenType.Boolean) return (bool)t;
            if (t.Type == JTokenType.String)
            {
                bool b;
                if (bool.TryParse((string)t, out b)) return b;
            }
            return null;
        }

        private static int? Int(JToken t)
        {
            if (t == null) return null;
            if (t.Type == JTokenType.Integer)
            {
                var l = (long)t;
                if (l >= int.MinValue && l <= int.MaxValue) return (int)l;
                return null;
            }
            if (t.Type == JTokenType.String)
            {
                int i;
                if (int.TryParse((string)t, System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture, out i)) return i;
            }
            return null;
        }

        private static List<string> StrList(JToken t)
        {
            var list = new List<string>();
            var arr = t as JArray;
            if (arr == null) return list;
            foreach (var item in arr)
            {
                var s = Scalar(item);
                if (s != null) list.Add(s);
            }
            return list;
        }

        // ── Helpers ───────────────────────────────────────────────────────────

        private static string Take(string s, int count)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length <= count ? s : s.Substring(0, count);
        }

        private static string DecodeUtf8(byte[] bytes)
        {
            var s = Encoding.UTF8.GetString(bytes, 0, bytes.Length);
            return s.Length > 0 && s[0] == '\uFEFF' ? s.Substring(1) : s;
        }

        /// <summary>A lorebook name that is safe as a file name (server-supplied names are not trusted).</summary>
        private static string SafeLorebookName(string name)
        {
            var safe = LoreBookStorage.SanitizeLorebookName(name ?? "");
            return string.IsNullOrWhiteSpace(safe) ? "lorebook" : safe;
        }

        private static async Task<StorageFolder> TryGetFolderAsync(StorageFolder parent, string name)
        {
            try
            {
                var item = await parent.TryGetItemAsync(name);
                return item as StorageFolder;
            }
            catch { return null; }
        }

        private void AddLog(string message)
        {
            Log.Add(new StImportLogLine { Text = message ?? "" });
            DebugLogger.Log("[StImport] " + message);
        }

        private void UpdateProgress(int current, int total, string item)
        {
            CurrentProgress = current;
            TotalProgress = total;
            CurrentItem = item ?? "";
        }

        private void FinishImport(int chars = 0, int lorebooks = 0, int chats = 0, int errors = 0)
        {
            IsImporting = false;
            IsComplete = true;
            CharactersImported = chars;
            LorebooksImported = lorebooks;
            ChatsImported = chats;
            Errors = errors;
            AddLog($"Done. Characters: {chars}, Lorebooks: {lorebooks}, Chats: {chats}, Errors: {errors}");
        }
    }
}
