using System;
using System.IO;
using System.Text;
using Windows.Security.Credentials;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.Core;
using Windows.Storage;

namespace PocketTavern.UWP.Data
{
    /// <summary>
    /// Holds the Vertex AI service account key file. It contains an RSA private key to the
    /// user's GCP project, so it is a secret like an API key — but at ~2.4 KB it is too large
    /// for a PasswordVault entry. So the file is AES-256 encrypted on disk, and only the random
    /// AES key lives in PasswordVault. Without the vault entry the file is unreadable.
    /// </summary>
    public class VertexCredentialStorage
    {
        private const string VaultResource = "PocketTavernSettings";
        private const string VaultUser = "vertex_sa_key";
        private const string FileName = "vertex_service_account.bin";

        // Single vault instance per storage class (V26)
        private readonly PasswordVault _vault = new PasswordVault();
        private readonly string _path =
            Path.Combine(ApplicationData.Current.LocalFolder.Path, FileName);

        // Decrypted once and kept: the LLM configuration is read on every request.
        private readonly object _lock = new object();
        private string _cached;

        /// <summary>Returns the stored service account JSON, or "" when none is stored or it cannot be read.</summary>
        public string Load()
        {
            lock (_lock)
            {
                if (_cached == null) _cached = LoadFromDisk();
                return _cached;
            }
        }

        private string LoadFromDisk()
        {
            try
            {
                if (!File.Exists(_path)) return "";
                var keyB64 = GetVaultKey();
                if (string.IsNullOrEmpty(keyB64)) return "";

                var blob = File.ReadAllBytes(_path);
                var provider = SymmetricKeyAlgorithmProvider.OpenAlgorithm(SymmetricAlgorithmNames.AesCbcPkcs7);
                int ivLen = (int)provider.BlockLength;
                if (blob.Length <= ivLen) return "";

                var iv = new byte[ivLen];
                var cipher = new byte[blob.Length - ivLen];
                Buffer.BlockCopy(blob, 0, iv, 0, ivLen);
                Buffer.BlockCopy(blob, ivLen, cipher, 0, cipher.Length);

                var key = provider.CreateSymmetricKey(
                    CryptographicBuffer.CreateFromByteArray(Convert.FromBase64String(keyB64)));
                var plain = CryptographicEngine.Decrypt(
                    key,
                    CryptographicBuffer.CreateFromByteArray(cipher),
                    CryptographicBuffer.CreateFromByteArray(iv));
                CryptographicBuffer.CopyToByteArray(plain, out byte[] bytes);
                return bytes == null ? "" : Encoding.UTF8.GetString(bytes, 0, bytes.Length);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[VertexCredentialStorage] load failed: {ex.Message}");
                return "";
            }
        }

        /// <summary>
        /// Stores the service account JSON (empty clears it). Throws if the key cannot be
        /// written, so the caller can tell the user instead of silently losing the credential.
        /// </summary>
        public void Save(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                Clear();
                return;
            }

            var provider = SymmetricKeyAlgorithmProvider.OpenAlgorithm(SymmetricAlgorithmNames.AesCbcPkcs7);
            CryptographicBuffer.CopyToByteArray(CryptographicBuffer.GenerateRandom(32), out byte[] keyBytes);
            CryptographicBuffer.CopyToByteArray(
                CryptographicBuffer.GenerateRandom(provider.BlockLength), out byte[] iv);

            var key = provider.CreateSymmetricKey(CryptographicBuffer.CreateFromByteArray(keyBytes));
            var cipherBuf = CryptographicEngine.Encrypt(
                key,
                CryptographicBuffer.CreateFromByteArray(Encoding.UTF8.GetBytes(json)),
                CryptographicBuffer.CreateFromByteArray(iv));
            CryptographicBuffer.CopyToByteArray(cipherBuf, out byte[] cipher);

            var blob = new byte[iv.Length + cipher.Length];
            Buffer.BlockCopy(iv, 0, blob, 0, iv.Length);
            Buffer.BlockCopy(cipher, 0, blob, iv.Length, cipher.Length);

            // Vault first: a file without its key is harmless, a key without its file is too.
            try { _vault.Remove(_vault.Retrieve(VaultResource, VaultUser)); } catch { }
            lock (_lock)
            {
                _cached = null;
                _vault.Add(new PasswordCredential(VaultResource, VaultUser, Convert.ToBase64String(keyBytes)));
                File.WriteAllBytes(_path, blob);
                _cached = json;
            }
        }

        public void Clear()
        {
            lock (_lock)
            {
                try { _vault.Remove(_vault.Retrieve(VaultResource, VaultUser)); } catch { }
                try { if (File.Exists(_path)) File.Delete(_path); } catch { }
                _cached = "";
            }
        }

        private string GetVaultKey()
        {
            try
            {
                var cred = _vault.Retrieve(VaultResource, VaultUser);
                cred.RetrievePassword();
                return cred.Password;
            }
            catch { return null; }
        }
    }
}
