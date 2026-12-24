using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.Core;

namespace PocketTavern.UWP.Services
{
    /// <summary>
    /// Fields we need out of a Google service account key file. The file holds more than
    /// this (private_key_id, client_id, cert URLs); none of it is needed to mint a token.
    /// </summary>
    public class ServiceAccount
    {
        public const string DefaultTokenUri = "https://oauth2.googleapis.com/token";

        public string ClientEmail { get; private set; } = "";
        public string PrivateKeyPem { get; private set; } = "";
        public string ProjectId { get; private set; } = "";
        public string TokenUri { get; private set; } = DefaultTokenUri;

        /// <summary>
        /// Parses a service account JSON key file.
        /// Returns null if it is not one, or is missing the fields required to sign.
        /// </summary>
        public static ServiceAccount Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                var o = JObject.Parse(json);
                var email = Str(o["client_email"]);
                var key = Str(o["private_key"]);
                if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(key)) return null;
                var tokenUri = Str(o["token_uri"]);
                return new ServiceAccount
                {
                    ClientEmail = email,
                    PrivateKeyPem = key,
                    ProjectId = Str(o["project_id"]),
                    TokenUri = string.IsNullOrWhiteSpace(tokenUri) ? DefaultTokenUri : tokenUri
                };
            }
            catch
            {
                return null;
            }
        }

        private static string Str(JToken t) =>
            t != null && t.Type == JTokenType.String ? (string)t : "";
    }

    /// <summary>
    /// Mints Google OAuth2 access tokens from a service account key, for Vertex AI.
    ///
    /// Vertex does not accept a static API key the way the other providers do — it wants a
    /// short-lived bearer token. The standard flow is to self-sign a JWT with the service
    /// account's private key and trade it for an access token, which is what this does, using
    /// only the platform crypto (Windows.Security.Cryptography.Core).
    ///
    /// Tokens last an hour, so they are cached and reused until shortly before expiry.
    /// </summary>
    public class VertexAuthProvider
    {
        private const string CloudPlatformScope = "https://www.googleapis.com/auth/cloud-platform";

        /// <summary>Shared instance, so the token cache survives across LlmService instances.</summary>
        public static VertexAuthProvider Instance { get; } = new VertexAuthProvider();

        private static readonly HttpClient _http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(60)
        };

        private readonly SemaphoreSlim _mutex = new SemaphoreSlim(1, 1);
        private string _cachedToken;
        private DateTimeOffset _expiresAt;
        private string _cacheKey;

        /// <summary>
        /// Returns a usable access token, minting one if the cache is empty or stale.
        /// Throws on failure so the caller can surface a real error rather than sending an
        /// unauthenticated request that fails later with a confusing 401.
        /// </summary>
        public async Task<string> AccessTokenAsync(ServiceAccount account, CancellationToken ct = default)
        {
            if (account == null) throw new ArgumentNullException(nameof(account));
            await _mutex.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                // Re-mint if the account changed, so switching key files takes effect at once.
                if (_cachedToken != null && _cacheKey == account.ClientEmail &&
                    DateTimeOffset.UtcNow < _expiresAt)
                    return _cachedToken;

                var fresh = await RequestTokenAsync(account, ct).ConfigureAwait(false);
                _cachedToken = fresh.Item1;
                _expiresAt = fresh.Item2;
                _cacheKey = account.ClientEmail;
                return _cachedToken;
            }
            finally
            {
                _mutex.Release();
            }
        }

        /// <summary>Drop any cached token, e.g. when the user replaces the key file.</summary>
        public async Task InvalidateAsync()
        {
            await _mutex.WaitAsync().ConfigureAwait(false);
            try
            {
                _cachedToken = null;
                _cacheKey = null;
            }
            finally
            {
                _mutex.Release();
            }
        }

        private static async Task<Tuple<string, DateTimeOffset>> RequestTokenAsync(
            ServiceAccount account, CancellationToken ct)
        {
            var assertion = SignJwt(account);
            var form = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("grant_type", "urn:ietf:params:oauth:grant-type:jwt-bearer"),
                new KeyValuePair<string, string>("assertion", assertion)
            });

            using (var req = new HttpRequestMessage(HttpMethod.Post, account.TokenUri) { Content = form })
            using (var resp = await _http.SendAsync(req, ct).ConfigureAwait(false))
            {
                string text = "";
                try { text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false); } catch { }

                if (!resp.IsSuccessStatusCode)
                {
                    // Google returns {"error":"...","error_description":"..."} — the
                    // description is the only part that tells the user what to fix.
                    string detail;
                    try
                    {
                        var eo = JObject.Parse(text);
                        detail = StrOrEmpty(eo["error_description"]);
                        if (string.IsNullOrWhiteSpace(detail)) detail = StrOrEmpty(eo["error"]);
                    }
                    catch
                    {
                        detail = text.Length > 200 ? text.Substring(0, 200) : text;
                    }
                    if (string.IsNullOrWhiteSpace(detail)) detail = "HTTP " + (int)resp.StatusCode;
                    DebugLogger.LogError("VertexAuth", $"Token exchange failed ({(int)resp.StatusCode}): {detail}");
                    throw new InvalidOperationException("Vertex AI sign-in failed: " + detail);
                }

                JObject o;
                try { o = JObject.Parse(text); }
                catch { throw new InvalidOperationException("Vertex AI returned no access token"); }

                var token = StrOrEmpty(o["access_token"]);
                if (string.IsNullOrWhiteSpace(token))
                    throw new InvalidOperationException("Vertex AI returned no access token");

                // Refresh a minute early so a token cannot expire mid-request.
                long ttlSeconds = 3600;
                var ttlTok = o["expires_in"];
                if (ttlTok != null && (ttlTok.Type == JTokenType.Integer || ttlTok.Type == JTokenType.Float))
                    ttlSeconds = (long)ttlTok;
                var expiresAt = DateTimeOffset.UtcNow.AddSeconds(Math.Max(0, ttlSeconds - 60));
                DebugLogger.Log($"[VertexAuth] Minted access token, valid {ttlSeconds}s");
                return Tuple.Create(token, expiresAt);
            }
        }

        private static string StrOrEmpty(JToken t) =>
            t != null && t.Type == JTokenType.String ? (string)t : "";

        /// <summary>Builds and RS256-signs the JWT assertion Google exchanges for an access token.</summary>
        private static string SignJwt(ServiceAccount account)
        {
            long nowSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            const string header = "{\"alg\":\"RS256\",\"typ\":\"JWT\"}";
            var claims = new JObject
            {
                ["iss"] = account.ClientEmail,
                ["scope"] = CloudPlatformScope,
                ["aud"] = account.TokenUri,
                ["iat"] = nowSeconds,
                ["exp"] = nowSeconds + 3600
            }.ToString(Formatting.None);

            var signingInput = B64Url(Encoding.UTF8.GetBytes(header)) + "." +
                               B64Url(Encoding.UTF8.GetBytes(claims));

            var key = ImportPrivateKey(account.PrivateKeyPem);
            var signed = CryptographicEngine.Sign(
                key, CryptographicBuffer.CreateFromByteArray(Encoding.ASCII.GetBytes(signingInput)));
            CryptographicBuffer.CopyToByteArray(signed, out byte[] signature);
            return signingInput + "." + B64Url(signature);
        }

        /// <summary>PEM private key from the key file into a key the platform signer can use.</summary>
        private static CryptographicKey ImportPrivateKey(string pem)
        {
            try
            {
                bool isPkcs1 = pem.IndexOf("BEGIN RSA PRIVATE KEY", StringComparison.Ordinal) >= 0;

                // Drop the -----BEGIN/END----- armor lines and all whitespace.
                var b64 = new StringBuilder(pem.Length);
                foreach (var rawLine in pem.Replace("\\n", "\n").Split('\n'))
                {
                    var line = rawLine.Trim();
                    if (line.Length == 0 || line.StartsWith("-----", StringComparison.Ordinal)) continue;
                    foreach (var ch in line)
                        if (!char.IsWhiteSpace(ch)) b64.Append(ch);
                }
                var der = Convert.FromBase64String(b64.ToString());

                var provider = AsymmetricKeyAlgorithmProvider.OpenAlgorithm(
                    AsymmetricAlgorithmNames.RsaSignPkcs1Sha256);

                if (isPkcs1)
                    return provider.ImportKeyPair(CryptographicBuffer.CreateFromByteArray(der),
                        CryptographicPrivateKeyBlobType.Pkcs1RsaPrivateKey);

                try
                {
                    return provider.ImportKeyPair(CryptographicBuffer.CreateFromByteArray(der),
                        CryptographicPrivateKeyBlobType.Pkcs8RawPrivateKeyInfo);
                }
                catch
                {
                    // Some OS builds refuse the PKCS#8 wrapper; the RSA key inside it is plain
                    // PKCS#1, which every build accepts.
                    var inner = ExtractPkcs1FromPkcs8(der);
                    return provider.ImportKeyPair(CryptographicBuffer.CreateFromByteArray(inner),
                        CryptographicPrivateKeyBlobType.Pkcs1RsaPrivateKey);
                }
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Service account private key could not be read", ex);
            }
        }

        /// <summary>
        /// PrivateKeyInfo ::= SEQUENCE { version INTEGER, algorithm SEQUENCE, privateKey OCTET STRING }.
        /// Returns the contents of the OCTET STRING (the PKCS#1 RSAPrivateKey).
        /// </summary>
        private static byte[] ExtractPkcs1FromPkcs8(byte[] der)
        {
            int pos = 0;
            if (der[pos++] != 0x30) throw new FormatException("Not a PKCS#8 key");
            ReadDerLength(der, ref pos);

            if (der[pos++] != 0x02) throw new FormatException("Not a PKCS#8 key");
            pos += ReadDerLength(der, ref pos);

            if (der[pos++] != 0x30) throw new FormatException("Not a PKCS#8 key");
            pos += ReadDerLength(der, ref pos);

            if (der[pos++] != 0x04) throw new FormatException("Not a PKCS#8 key");
            int len = ReadDerLength(der, ref pos);
            if (len <= 0 || pos + len > der.Length) throw new FormatException("Not a PKCS#8 key");

            var inner = new byte[len];
            Buffer.BlockCopy(der, pos, inner, 0, len);
            return inner;
        }

        private static int ReadDerLength(byte[] der, ref int pos)
        {
            int first = der[pos++];
            if ((first & 0x80) == 0) return first;
            int count = first & 0x7F;
            if (count == 0 || count > 4) throw new FormatException("Bad DER length");
            int len = 0;
            for (int i = 0; i < count; i++)
                len = (len << 8) | der[pos++];
            return len;
        }

        private static string B64Url(byte[] data) =>
            Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
