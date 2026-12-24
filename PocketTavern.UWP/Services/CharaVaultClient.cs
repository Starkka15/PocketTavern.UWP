using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using PocketTavern.UWP.Data;
using PocketTavern.UWP.ViewModels;

namespace PocketTavern.UWP.Services
{
    public sealed class CharaVaultCardPage
    {
        public List<CharaVaultCardItem> Items = new List<CharaVaultCardItem>();
        public int TotalCount;
        public int CurrentPage = 1;
        public int TotalPages = 1;
    }

    public sealed class CharaVaultLorebookPage
    {
        public List<CharaVaultLorebookItem> Items = new List<CharaVaultLorebookItem>();
        public int TotalCount;
        public int CurrentPage = 1;
        public int TotalPages = 1;
    }

    public sealed class CharaVaultTagCount
    {
        public string Tag;
        public int Count;
    }

    public sealed class CharaVaultLoginResult
    {
        public string Token;
        public string Email;
        public bool HasUser;
        public bool NsfwVerified;
        public bool Requires2fa;
        public string ChallengeToken;
    }

    /// <summary>
    /// HTTP client for a CharaVault card server: the public one at charavault.net or a
    /// self-hosted one. Same routes, parameters and bodies as the Android client.
    /// </summary>
    public static class CharaVaultClient
    {
        public const string NetUrl = "https://charavault.net";
        public const string ModeLocal = "local";
        public const string ModeNet = "charavault";

        // The Android client sets no user agent of its own, so its requests carry the
        // default one of its HTTP library. The server's user agent rule expects it.
        private const string AgentHeader = "okhttp/4.12.0";

        private static readonly HttpClient _http = CreateHttpClient();

        private static HttpClient CreateHttpClient()
        {
            var handler = new HttpClientHandler();
            try { handler.AutomaticDecompression = DecompressionMethods.GZip; } catch { }
            return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(90) };
        }

        // ── Session and base URL ────────────────────────────────────────────────

        public static bool IsNetMode => App.Settings.GetCharaVaultMode() == ModeNet;

        public static bool HasSession =>
            !string.IsNullOrEmpty(App.Settings.GetCharaVaultToken()) &&
            App.Settings.GetCharaVaultEmail() != null;

        public static string BaseUrl()
        {
            if (IsNetMode) return NetUrl;
            var url = (App.Settings.GetCharaVaultUrl() ?? "").Trim().TrimEnd('/');
            return url.Length == 0 ? "http://localhost" : url;
        }

        private static string Enc(string value) => Uri.EscapeDataString(value ?? "");

        private static HttpRequestMessage NewRequest(HttpMethod method, string path)
        {
            var request = new HttpRequestMessage(method, BaseUrl() + "/" + path);
            request.Headers.TryAddWithoutValidation("User-Agent", AgentHeader);
            if (IsNetMode && HasSession)
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + App.Settings.GetCharaVaultToken());
            return request;
        }

        private static string Reason(HttpResponseMessage response)
            => ((int)response.StatusCode + " " + (response.ReasonPhrase ?? "")).Trim();

        private static JObject ParseObject(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try { return JToken.Parse(json) as JObject; }
            catch { return null; }
        }

        // ── JSON helpers (the server is loose about numbers and booleans) ──────────

        private static string Str(JToken t)
        {
            if (t == null || t.Type == JTokenType.Null) return "";
            if (t.Type == JTokenType.Object || t.Type == JTokenType.Array) return "";
            return t.ToString();
        }

        private static string StrOrNull(JToken t)
        {
            if (t == null || t.Type == JTokenType.Null) return null;
            if (t.Type == JTokenType.Object || t.Type == JTokenType.Array) return null;
            return t.ToString();
        }

        private static int Int(JToken t, int fallback = 0)
        {
            if (t == null) return fallback;
            try
            {
                if (t.Type == JTokenType.Integer) return (int)t.Value<long>();
                if (t.Type == JTokenType.Float) return (int)t.Value<double>();
                if (t.Type == JTokenType.Boolean) return t.Value<bool>() ? 1 : 0;
                if (t.Type == JTokenType.String && int.TryParse(t.ToString(), out var n)) return n;
            }
            catch { }
            return fallback;
        }

        private static bool Bool(JToken t, bool fallback = false)
        {
            if (t == null) return fallback;
            try
            {
                if (t.Type == JTokenType.Boolean) return t.Value<bool>();
                if (t.Type == JTokenType.Integer) return t.Value<long>() != 0;
                if (t.Type == JTokenType.String)
                {
                    var s = t.ToString();
                    return string.Equals(s, "true", StringComparison.OrdinalIgnoreCase) || s == "1";
                }
            }
            catch { }
            return fallback;
        }

        private static List<string> StrList(JToken t)
        {
            var list = new List<string>();
            if (t is JArray arr)
            {
                foreach (var x in arr)
                {
                    var s = Str(x);
                    if (s.Length > 0) list.Add(s);
                }
            }
            return list;
        }

        private static CharaVaultCardItem ParseCard(JToken n)
        {
            return new CharaVaultCardItem
            {
                File = Str(n["file"]),
                Folder = Str(n["folder"]),
                Name = Str(n["name"]),
                Creator = Str(n["creator"]),
                Tags = StrList(n["tags"]),
                Nsfw = Bool(n["nsfw"]),
                DescriptionPreview = Str(n["description_preview"]),
                FirstMesPreview = Str(n["first_mes_preview"])
            };
        }

        private static CharaVaultLorebookItem ParseLorebook(JToken n)
        {
            return new CharaVaultLorebookItem
            {
                Id = Int(n["id"]),
                File = Str(n["file"]),
                Folder = Str(n["folder"]),
                Name = Str(n["name"]),
                Creator = Str(n["creator"]),
                Description = Str(n["description"]),
                Topics = StrList(n["topics"]),
                EntryCount = Int(n["entry_count"]),
                TokenCount = Int(n["token_count"]),
                Keywords = Str(n["keywords"]),
                StarCount = Int(n["star_count"]),
                Nsfw = Bool(n["nsfw"])
            };
        }

        private static int PageCount(int total, int limit)
        {
            if (limit <= 0) return 1;
            var pages = (total + limit - 1) / limit;
            return pages < 1 ? 1 : pages;
        }

        // ── Cards ───────────────────────────────────────────────────────────────

        /// <summary>GET api/cards. nsfw: null = all, false = SFW only, true = NSFW only.</summary>
        public static async Task<CharaVaultCardPage> SearchAsync(
            string query, IList<string> tags, bool? nsfw, int page, int limit)
        {
            var offset = (page - 1) * limit;
            var sb = new StringBuilder("api/cards?");
            if (!string.IsNullOrWhiteSpace(query)) sb.Append("q=").Append(Enc(query)).Append('&');
            if (tags != null && tags.Count > 0) sb.Append("tags=").Append(Enc(string.Join(",", tags))).Append('&');
            if (nsfw.HasValue) sb.Append("nsfw=").Append(nsfw.Value ? "true" : "false").Append('&');
            sb.Append("limit=").Append(limit).Append("&offset=").Append(offset);

            using (var request = NewRequest(HttpMethod.Get, sb.ToString()))
            using (var response = await _http.SendAsync(request).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode)
                    throw new Exception("Search failed: " + Reason(response));
                var root = ParseObject(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                if (root == null) throw new Exception("Empty response from server");
                return ParseCardPage(root, page, limit);
            }
        }

        /// <summary>GET api/cards/my-uploads (needs a charavault.net login).</summary>
        public static async Task<CharaVaultCardPage> GetMyUploadsAsync(int page, int limit)
        {
            var offset = (page - 1) * limit;
            using (var request = NewRequest(HttpMethod.Get, "api/cards/my-uploads?limit=" + limit + "&offset=" + offset))
            using (var response = await _http.SendAsync(request).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode)
                    throw new Exception("My uploads failed: " + (int)response.StatusCode);
                var root = ParseObject(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                if (root == null) throw new Exception("Empty response");
                return ParseCardPage(root, page, limit);
            }
        }

        private static CharaVaultCardPage ParseCardPage(JObject root, int page, int limit)
        {
            var result = new CharaVaultCardPage { CurrentPage = page };
            if (root["results"] is JArray arr)
                foreach (var n in arr)
                    if (n is JObject) result.Items.Add(ParseCard(n));
            result.TotalCount = Int(root["total"]);
            result.TotalPages = PageCount(result.TotalCount, limit);
            return result;
        }

        /// <summary>GET api/cards/{folder}/{filename}: fills the full text fields of a card.</summary>
        public static async Task<CharaVaultCardItem> GetCardDetailsAsync(string folder, string file)
        {
            using (var request = NewRequest(HttpMethod.Get, "api/cards/" + Enc(folder) + "/" + Enc(file)))
            using (var response = await _http.SendAsync(request).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode)
                    throw new Exception("Failed to get details: " + Reason(response));
                var root = ParseObject(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                if (root == null || !(root["entry"] is JObject)) throw new Exception("Empty response from server");

                var item = ParseCard(root["entry"]);
                var data = root["full_metadata"] is JObject meta ? meta["data"] as JObject : null;
                if (data != null)
                {
                    item.FullDescription = Str(data["description"]);
                    item.FullFirstMes = Str(data["first_mes"]);
                    item.Personality = Str(data["personality"]);
                    item.Scenario = Str(data["scenario"]);
                }
                return item;
            }
        }

        /// <summary>GET cards/{folder}/{filename}: the card PNG.</summary>
        public static async Task<byte[]> DownloadCardAsync(string folder, string file)
        {
            using (var request = NewRequest(HttpMethod.Get, "cards/" + Enc(folder) + "/" + Enc(file)))
            using (var response = await _http.SendAsync(request).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode)
                    throw new Exception("Failed to download card: " + (int)response.StatusCode);
                var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                if (bytes == null || bytes.Length == 0) throw new Exception("Downloaded file is empty");
                return bytes;
            }
        }

        /// <summary>
        /// Downloads a card and stores it under its server file name (a second download of
        /// the same card replaces the first, as on Android). Returns the stored file stem.
        /// </summary>
        public static async Task<string> ImportCardAsync(CharaVaultCardItem card)
        {
            var bytes = await DownloadCardAsync(card.Folder, card.File);
            var safe = Regex.Replace(card.File ?? "", "[^a-zA-Z0-9._-]", "_", RegexOptions.None, TimeSpan.FromMilliseconds(2000));
            if (safe.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                safe = safe.Substring(0, safe.Length - 4);
            if (safe.Length == 0) safe = "imported_character";
            var stem = await App.Characters.ImportCharacterFromBytesAsync(safe, bytes);
            if (stem == null) throw new Exception("Cannot read file");
            return stem;
        }

        /// <summary>Card image address (the card PNG itself, as the Android grid shows).</summary>
        public static string BuildImageUrl(CharaVaultCardItem card)
        {
            var baseUrl = IsNetMode ? NetUrl : (App.Settings.GetCharaVaultUrl() ?? "").Trim().TrimEnd('/');
            return baseUrl + "/cards/" + Enc(card.Folder) + "/" + Enc(card.File);
        }

        /// <summary>Fetches a card image. The login token goes only to charavault.net.</summary>
        public static async Task<byte[]> GetImageBytesAsync(string url)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                request.Headers.TryAddWithoutValidation("User-Agent", AgentHeader);
                if (request.RequestUri != null && request.RequestUri.Host == "charavault.net" && IsNetMode && HasSession)
                    request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + App.Settings.GetCharaVaultToken());
                using (var response = await _http.SendAsync(request).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode) return null;
                    return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                }
            }
        }

        /// <summary>GET api/stats: total card count, or null when unknown.</summary>
        public static async Task<int?> GetTotalCardsAsync()
        {
            using (var request = NewRequest(HttpMethod.Get, "api/stats"))
            using (var response = await _http.SendAsync(request).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode)
                    throw new Exception("Failed to get stats: " + (int)response.StatusCode);
                var root = ParseObject(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                if (root == null || root["total_cards"] == null) return null;
                return Int(root["total_cards"]);
            }
        }

        /// <summary>GET api/tags: [[tag, count], ...].</summary>
        public static async Task<List<CharaVaultTagCount>> GetTagsAsync()
        {
            using (var request = NewRequest(HttpMethod.Get, "api/tags"))
            using (var response = await _http.SendAsync(request).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode)
                    throw new Exception("Failed to get tags: " + (int)response.StatusCode);
                var root = ParseObject(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                if (root == null) throw new Exception("Empty response");
                var list = new List<CharaVaultTagCount>();
                if (root["tags"] is JArray arr)
                {
                    foreach (var pair in arr)
                    {
                        if (pair is JArray p && p.Count >= 2)
                            list.Add(new CharaVaultTagCount { Tag = Str(p[0]), Count = Int(p[1]) });
                    }
                }
                return list;
            }
        }

        // ── Upload ──────────────────────────────────────────────────────────────

        /// <summary>
        /// POST api/cards/upload (multipart: "file" = the card PNG, "folder").
        /// Returns the card name the server reports.
        /// </summary>
        public static async Task<string> UploadCardAsync(byte[] pngBytes, string fileName, string folder = "Uploads")
        {
            using (var form = new MultipartFormDataContent())
            {
                var filePart = new ByteArrayContent(pngBytes);
                filePart.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                form.Add(filePart, "\"file\"", "\"" + fileName + "\"");

                var folderPart = new StringContent(folder, Encoding.UTF8, "text/plain");
                folderPart.Headers.TryAddWithoutValidation("Content-Transfer-Encoding", "binary");
                form.Add(folderPart, "\"folder\"");

                using (var request = NewRequest(HttpMethod.Post, "api/cards/upload"))
                {
                    request.Content = form;
                    using (var response = await _http.SendAsync(request).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode)
                            throw new Exception("Upload failed: " + Reason(response));
                        var root = ParseObject(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                        if (root == null) throw new Exception("Empty response from server");
                        if (Bool(root["success"])) return Str(root["name"]);
                        throw new Exception(StrOrNull(root["detail"]) ?? "Upload rejected");
                    }
                }
            }
        }

        /// <summary>
        /// Uploads a local character to the CharaVault server in use (folder "Uploads").
        /// characterFileName is the character's file name as CharacterStorage knows it.
        /// Returns the card name the server reports; throws with a message on failure.
        /// </summary>
        public static async Task<string> UploadCharacterAsync(string characterFileName)
        {
            if (string.IsNullOrEmpty(characterFileName)) throw new Exception("No character selected");
            var png = await App.Characters.ExportCharacterPngAsync(characterFileName);
            if (png == null || png.Length == 0) throw new Exception("Failed to export character card");

            string name = null;
            try { name = App.Characters.GetCharacterNameSync(characterFileName); } catch { }
            if (string.IsNullOrEmpty(name)) name = characterFileName;
            var uploadName = Regex.Replace(name, "[^a-zA-Z0-9._-]", "_", RegexOptions.None, TimeSpan.FromMilliseconds(2000)) + ".png";
            return await UploadCardAsync(png, uploadName);
        }

        // ── charavault.net account ──────────────────────────────────────────────

        private static async Task<CharaVaultLoginResult> PostLoginAsync(string path, JObject body, string failure)
        {
            using (var request = NewRequest(HttpMethod.Post, path))
            {
                request.Content = new StringContent(body.ToString(Newtonsoft.Json.Formatting.None), Encoding.UTF8, "application/json");
                using (var response = await _http.SendAsync(request).ConfigureAwait(false))
                {
                    var root = ParseObject(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                    if (!response.IsSuccessStatusCode)
                    {
                        var detail = root != null ? StrOrNull(root["detail"]) : null;
                        throw new Exception(detail ?? failure + ": " + (int)response.StatusCode);
                    }
                    if (root == null) throw new Exception("Empty response from server");

                    var user = root["user"] as JObject;
                    return new CharaVaultLoginResult
                    {
                        Token = StrOrNull(root["token"]),
                        HasUser = user != null,
                        Email = user != null ? Str(user["email"]) : null,
                        NsfwVerified = user != null && Bool(user["nsfw_verified"]),
                        Requires2fa = Bool(root["requires_2fa"]),
                        ChallengeToken = StrOrNull(root["challenge_token"])
                    };
                }
            }
        }

        /// <summary>POST api/auth/login {email, password}.</summary>
        public static Task<CharaVaultLoginResult> LoginAsync(string email, string password)
            => PostLoginAsync("api/auth/login",
                new JObject { ["email"] = email, ["password"] = password }, "Login failed");

        /// <summary>POST api/auth/verify-2fa {challenge_token, code}.</summary>
        public static Task<CharaVaultLoginResult> Verify2faAsync(string challengeToken, string code)
            => PostLoginAsync("api/auth/verify-2fa",
                new JObject { ["challenge_token"] = challengeToken, ["code"] = code }, "2FA verification failed");

        /// <summary>GET api/auth/me: whether the account has NSFW unlocked. Throws when not logged in.</summary>
        public static async Task<bool> GetMeNsfwVerifiedAsync()
        {
            using (var request = NewRequest(HttpMethod.Get, "api/auth/me"))
            using (var response = await _http.SendAsync(request).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode)
                    throw new Exception("Not authenticated: " + (int)response.StatusCode);
                var root = ParseObject(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                if (root == null) throw new Exception("Empty response");
                return Bool(root["nsfw_verified"]);
            }
        }

        /// <summary>POST api/auth/verify-age (no body). Returns the replacement token, or "".</summary>
        public static async Task<string> VerifyAgeAsync()
        {
            using (var request = NewRequest(HttpMethod.Post, "api/auth/verify-age"))
            {
                request.Content = new ByteArrayContent(new byte[0]);
                using (var response = await _http.SendAsync(request).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode)
                        throw new Exception("Age verification failed: " + (int)response.StatusCode);
                    var root = ParseObject(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                    return (root != null ? StrOrNull(root["token"]) : null) ?? "";
                }
            }
        }

        // ── Lorebooks ───────────────────────────────────────────────────────────

        /// <summary>GET api/lorebooks.</summary>
        public static async Task<CharaVaultLorebookPage> SearchLorebooksAsync(
            string query, IList<string> topics, bool? nsfw, int page, int limit)
        {
            var offset = (page - 1) * limit;
            var sb = new StringBuilder("api/lorebooks?");
            if (!string.IsNullOrWhiteSpace(query)) sb.Append("q=").Append(Enc(query)).Append('&');
            if (topics != null && topics.Count > 0) sb.Append("topics=").Append(Enc(string.Join(",", topics))).Append('&');
            if (nsfw.HasValue) sb.Append("nsfw=").Append(nsfw.Value ? "true" : "false").Append('&');
            sb.Append("limit=").Append(limit).Append("&offset=").Append(offset);

            using (var request = NewRequest(HttpMethod.Get, sb.ToString()))
            using (var response = await _http.SendAsync(request).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode)
                    throw new Exception("Lorebook search failed: " + Reason(response));
                var root = ParseObject(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                if (root == null) throw new Exception("Empty response from server");

                var result = new CharaVaultLorebookPage { CurrentPage = page };
                if (root["lorebooks"] is JArray arr)
                    foreach (var n in arr)
                        if (n is JObject) result.Items.Add(ParseLorebook(n));
                result.TotalCount = Int(root["count"]);
                result.TotalPages = PageCount(result.TotalCount, limit);
                return result;
            }
        }

        /// <summary>GET api/lorebooks/{id}: the lorebook with its entries.</summary>
        public static async Task<CharaVaultLorebookItem> GetLorebookDetailsAsync(int id)
        {
            using (var request = NewRequest(HttpMethod.Get, "api/lorebooks/" + id))
            using (var response = await _http.SendAsync(request).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode)
                    throw new Exception("Failed to get lorebook: " + Reason(response));
                var root = ParseObject(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                if (root == null) throw new Exception("Empty response from server");

                var item = ParseLorebook(root);
                if (root["content"] is JObject content && content["entries"] is JObject entries)
                {
                    item.Entries = new List<CharaVaultLorebookEntry>();
                    foreach (var prop in entries.Properties())
                    {
                        if (!(prop.Value is JObject e)) continue;
                        item.Entries.Add(new CharaVaultLorebookEntry
                        {
                            Name = Str(e["name"]),
                            Content = Str(e["content"]),
                            Keys = StrList(e["keys"])
                        });
                    }
                }
                return item;
            }
        }

        /// <summary>GET api/lorebooks/stats: total lorebook count, or null when unknown.</summary>
        public static async Task<int?> GetTotalLorebooksAsync()
        {
            using (var request = NewRequest(HttpMethod.Get, "api/lorebooks/stats"))
            using (var response = await _http.SendAsync(request).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode)
                    throw new Exception("Failed to get lorebook stats: " + (int)response.StatusCode);
                var root = ParseObject(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                if (root == null || root["total_lorebooks"] == null) return null;
                return Int(root["total_lorebooks"]);
            }
        }

        /// <summary>
        /// GET lorebooks/{folder}/{filename} and store it under a name that replaces no
        /// existing lorebook. Returns the name it was stored under.
        /// </summary>
        public static async Task<string> ImportLorebookAsync(CharaVaultLorebookItem lorebook)
        {
            byte[] bytes;
            using (var request = NewRequest(HttpMethod.Get, "lorebooks/" + Enc(lorebook.Folder) + "/" + Enc(lorebook.File)))
            using (var response = await _http.SendAsync(request))
            {
                if (!response.IsSuccessStatusCode)
                    throw new Exception("Failed to download lorebook: " + (int)response.StatusCode);
                bytes = await response.Content.ReadAsByteArrayAsync();
            }
            if (bytes == null || bytes.Length == 0) throw new Exception("Downloaded file is empty");

            var safeName = Regex.Replace(lorebook.Name ?? "", "[^a-zA-Z0-9._\\- ]", "_", RegexOptions.None, TimeSpan.FromMilliseconds(2000));
            if (safeName.Trim().Length == 0) safeName = "lorebook";
            return await new LoreBookStorage().ImportLorebookJsonAsync(safeName, bytes);
        }
    }
}
