using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace PocketTavern.UWP.Services
{
    /// <summary>
    /// An opened .charx file (a ZIP, optionally with a JPEG in front of it). Holds the card
    /// JSON; the icon and the sprites are read on demand so large files do not have to sit
    /// in memory twice.
    /// </summary>
    public sealed class CharxArchive : IDisposable
    {
        private readonly MemoryStream _stream;
        private readonly ZipArchive _zip;
        private readonly byte[] _source;
        private readonly int _zipOffset;

        public string CardJson { get; }

        internal CharxArchive(MemoryStream stream, ZipArchive zip, byte[] source, int zipOffset, string cardJson)
        {
            _stream = stream;
            _zip = zip;
            _source = source;
            _zipOffset = zipOffset;
            CardJson = cardJson;
        }

        /// <summary>
        /// Raw bytes of the card's icon in whatever image format the file used, or null.
        /// Looks at the conventional path first, then at the icon the card itself declares,
        /// then at anything in assets/icon, and last at an image stored in front of the ZIP.
        /// </summary>
        public byte[] ReadIcon()
        {
            // 1. Conventional path (what the Android parser reads)
            var entry = FindEntry("assets/icon/image/iconx.png");

            // 2. The icon declared in card.json: data.assets[] { type: "icon", uri: "embeded://path" }
            if (entry == null)
            {
                foreach (var path in DeclaredAssetPaths("icon"))
                {
                    entry = FindEntry(path);
                    if (entry != null) break;
                }
            }

            // 3. Any image under assets/icon/
            if (entry == null)
            {
                entry = _zip.Entries.FirstOrDefault(e =>
                    Normalize(e.FullName).StartsWith("assets/icon/", StringComparison.OrdinalIgnoreCase)
                    && CharxParser.IsImageName(e.FullName));
            }

            if (entry != null)
            {
                DebugLogger.Log("[Charx] icon entry: " + entry.FullName + " (" + entry.Length + " bytes)");
                return CharxParser.ReadEntry(entry);
            }

            // 4. charx-jpeg: the picture is the JPEG/PNG the ZIP was appended to
            if (_zipOffset > 16 && LooksLikeImage(_source))
            {
                DebugLogger.Log("[Charx] icon taken from the image in front of the ZIP (" + _zipOffset + " bytes)");
                var img = new byte[_zipOffset];
                Buffer.BlockCopy(_source, 0, img, 0, _zipOffset);
                return img;
            }

            DebugLogger.Log("[Charx] no icon found. Entries: " +
                string.Join(", ", _zip.Entries.Take(40).Select(e => e.FullName)));
            return null;
        }

        /// <summary>
        /// Writes every sprite (assets/other/image and assets/emotion/image) into
        /// <paramref name="outputDir"/> as "{key}.png" where key is the lower-case sprite name.
        /// charx stores them with a doubled extension (angry.png.png). Returns the files written.
        /// </summary>
        public List<string> ExtractSprites(string outputDir)
        {
            var written = new List<string>();
            foreach (var entry in _zip.Entries)
            {
                var name = Normalize(entry.FullName);
                if (name.EndsWith("/")) continue;
                bool isSprite =
                    name.StartsWith("assets/other/image/", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("assets/emotion/image/", StringComparison.OrdinalIgnoreCase);
                if (!isSprite || !CharxParser.IsImageName(name)) continue;

                var key = CharxParser.SpriteKey(name);
                if (key.Length == 0) continue;

                if (entry.Length > CharxParser.MaxEntryBytes)
                    throw new InvalidDataException("charx: entry '" + entry.Name + "' exceeds 64 MB limit");

                Directory.CreateDirectory(outputDir);
                var path = Path.Combine(outputDir, key + ".png");
                using (var src = entry.Open())
                using (var dst = new FileStream(path, FileMode.Create, FileAccess.Write))
                    CharxParser.CopyBounded(src, dst, entry.Name);
                written.Add(path);
            }
            DebugLogger.Log("[Charx] sprites written: " + written.Count);
            return written;
        }

        private IEnumerable<string> DeclaredAssetPaths(string type)
        {
            var result = new List<string>();
            try
            {
                var root = JObject.Parse(CardJson);
                var data = root["data"] as JObject ?? root;
                var assets = data["assets"] as JArray;
                if (assets == null) return result;

                // "main" first, then the rest in file order
                foreach (var pass in new[] { true, false })
                {
                    foreach (var a in assets.OfType<JObject>())
                    {
                        if (!string.Equals((string)a["type"], type, StringComparison.OrdinalIgnoreCase)) continue;
                        bool isMain = string.Equals((string)a["name"], "main", StringComparison.OrdinalIgnoreCase);
                        if (isMain != pass) continue;
                        var uri = (string)a["uri"] ?? "";
                        // The spec's scheme is misspelled "embeded://"; some tools write "embedded://"
                        foreach (var scheme in new[] { "embeded://", "embedded://" })
                        {
                            if (uri.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
                            {
                                result.Add(uri.Substring(scheme.Length));
                                break;
                            }
                        }
                    }
                }
            }
            catch { }
            return result;
        }

        private ZipArchiveEntry FindEntry(string path)
        {
            var want = Normalize(path);
            return _zip.Entries.FirstOrDefault(e =>
                string.Equals(Normalize(e.FullName), want, StringComparison.OrdinalIgnoreCase));
        }

        private static string Normalize(string name) => (name ?? "").Replace('\\', '/').TrimStart('/');

        private static bool LooksLikeImage(byte[] b)
        {
            if (b == null || b.Length < 12) return false;
            if (b[0] == 0xFF && b[1] == 0xD8) return true;                                  // JPEG
            if (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return true;  // PNG
            if (b[0] == 0x52 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x46) return true;  // RIFF (WebP)
            return false;
        }

        public void Dispose()
        {
            try { _zip.Dispose(); } catch { }
            try { _stream.Dispose(); } catch { }
        }
    }

    public static class CharxParser
    {
        /// <summary>No single entry larger than this is ever read into memory or written out. (V32)</summary>
        public const long MaxEntryBytes = 64L * 1024 * 1024;

        // ZIP local file header magic: PK\x03\x04
        private static readonly byte[] ZipMagic = { 0x50, 0x4B, 0x03, 0x04 };

        /// <summary>
        /// Offset of the first PK\x03\x04, or -1. Never assume the ZIP starts at 0 — charx-jpeg
        /// files put a JPEG in front of it.
        /// </summary>
        public static int FindZipOffset(byte[] bytes)
        {
            if (bytes == null) return -1;
            for (int i = 0; i <= bytes.Length - 4; i++)
            {
                if (bytes[i] == ZipMagic[0] && bytes[i + 1] == ZipMagic[1]
                    && bytes[i + 2] == ZipMagic[2] && bytes[i + 3] == ZipMagic[3])
                    return i;
            }
            return -1;
        }

        /// <summary>Opens a charx file. Throws with a readable message when it is not one.</summary>
        public static CharxArchive Open(byte[] bytes)
        {
            int zipOffset = FindZipOffset(bytes);
            if (zipOffset < 0)
                throw new InvalidDataException("No ZIP data in charx file");

            MemoryStream ms = null;
            ZipArchive zip = null;

            // The ZIP's internal offsets are normally relative to its own start, so read the
            // slice. A few writers fix them up to be relative to the whole file instead; fall
            // back to reading the file as it is.
            try
            {
                ms = new MemoryStream(bytes, zipOffset, bytes.Length - zipOffset, false);
                zip = new ZipArchive(ms, ZipArchiveMode.Read, true);
                if (FindCardEntry(zip) == null) throw new InvalidDataException("card.json not found in charx");
            }
            catch (Exception first)
            {
                try { zip?.Dispose(); } catch { }
                try { ms?.Dispose(); } catch { }
                zip = null;
                ms = null;
                if (zipOffset == 0) throw new InvalidDataException(first.Message);
                try
                {
                    ms = new MemoryStream(bytes, 0, bytes.Length, false);
                    zip = new ZipArchive(ms, ZipArchiveMode.Read, true);
                    if (FindCardEntry(zip) == null) throw new InvalidDataException("card.json not found in charx");
                }
                catch (Exception)
                {
                    try { zip?.Dispose(); } catch { }
                    try { ms?.Dispose(); } catch { }
                    throw new InvalidDataException(first.Message);
                }
            }

            try
            {
                var cardEntry = FindCardEntry(zip);
                var cardBytes = ReadEntry(cardEntry);
                var cardJson = Encoding.UTF8.GetString(cardBytes);
                if (cardJson.Length > 0 && cardJson[0] == '\uFEFF') cardJson = cardJson.Substring(1);
                if (string.IsNullOrWhiteSpace(cardJson))
                    throw new InvalidDataException("card.json in charx is empty");
                return new CharxArchive(ms, zip, bytes, zipOffset, cardJson);
            }
            catch
            {
                try { zip.Dispose(); } catch { }
                try { ms.Dispose(); } catch { }
                throw;
            }
        }

        private static ZipArchiveEntry FindCardEntry(ZipArchive zip)
        {
            foreach (var e in zip.Entries)
            {
                var name = (e.FullName ?? "").Replace('\\', '/').TrimStart('/');
                if (string.Equals(name, "card.json", StringComparison.OrdinalIgnoreCase)) return e;
            }
            return null;
        }

        /// <summary>Reads one entry fully, refusing anything over 64 MB before reading. (V32)</summary>
        internal static byte[] ReadEntry(ZipArchiveEntry entry)
        {
            if (entry.Length > MaxEntryBytes)
                throw new InvalidDataException("charx: entry '" + entry.Name + "' exceeds 64 MB limit");
            using (var s = entry.Open())
            using (var ms = new MemoryStream())
            {
                CopyBounded(s, ms, entry.Name);
                return ms.ToArray();
            }
        }

        /// <summary>
        /// Copies a ZIP entry stream, stopping with an error once it passes the 64 MB cap —
        /// the size in the ZIP directory is only a claim, so the real byte count is checked too.
        /// </summary>
        internal static void CopyBounded(Stream source, Stream destination, string entryName)
        {
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                total += read;
                if (total > MaxEntryBytes)
                    throw new InvalidDataException("charx: entry '" + entryName + "' exceeds 64 MB limit");
                destination.Write(buffer, 0, read);
            }
        }

        internal static bool IsImageName(string name)
        {
            var n = (name ?? "").ToLowerInvariant();
            return n.EndsWith(".png") || n.EndsWith(".webp") || n.EndsWith(".jpg")
                || n.EndsWith(".jpeg") || n.EndsWith(".gif");
        }

        /// <summary>"assets/other/image/Angry.png.png" → "angry".</summary>
        internal static string SpriteKey(string entryPath)
        {
            var slash = entryPath.LastIndexOf('/');
            var file = slash >= 0 ? entryPath.Substring(slash + 1) : entryPath;
            file = StripImageSuffix(StripImageSuffix(file));
            var invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder();
            foreach (var c in file)
                sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
            return sb.ToString().ToLowerInvariant().Trim().Trim('.');
        }

        private static string StripImageSuffix(string name)
        {
            foreach (var ext in new[] { ".png", ".webp", ".jpeg", ".jpg", ".gif" })
            {
                if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                    return name.Substring(0, name.Length - ext.Length);
            }
            return name;
        }
    }
}
