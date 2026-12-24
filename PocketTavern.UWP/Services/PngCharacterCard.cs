using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using Newtonsoft.Json;
using PocketTavern.UWP.Models;

namespace PocketTavern.UWP.Services
{
    /// <summary>
    /// Embeds and extracts Character Card V2 data from PNG tEXt chunks.
    /// Full spec: https://github.com/malfoyslastname/character-card-spec-v2
    /// </summary>
    public static class PngCharacterCard
    {
        private static readonly JsonSerializerSettings _jsonSettings = new JsonSerializerSettings
        {
            NullValueHandling = NullValueHandling.Ignore,
            DefaultValueHandling = DefaultValueHandling.Include
        };

        // PNG signature: 8 bytes
        private static readonly byte[] PngSignature = { 137, 80, 78, 71, 13, 10, 26, 10 };

        // 100x100 fully transparent PNG, used when a card has no picture (Android defaultAvatarPng).
        private const string DefaultAvatarBase64 =
            "iVBORw0KGgoAAAANSUhEUgAAAGQAAABkCAYAAABw4pVUAAAAPklEQVR42u3BMQEAAADCoPVPbQsvoAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAgKcBnKQAAdh7HF4AAAAASUVORK5CYII=";

        /// <summary>A blank 100x100 transparent PNG.</summary>
        public static byte[] DefaultAvatarPng() => Convert.FromBase64String(DefaultAvatarBase64);

        public static bool IsPng(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 8) return false;
            for (int i = 0; i < PngSignature.Length; i++)
                if (bytes[i] != PngSignature[i]) return false;
            return true;
        }

        /// <summary>
        /// Embed character data into PNG bytes by inserting a tEXt chunk after IHDR.
        /// </summary>
        public static byte[] EmbedCharacterData(byte[] pngBytes, CharacterCardV2 cardData)
        {
            var jsonStr = JsonConvert.SerializeObject(cardData, _jsonSettings);
            return EmbedCardJson(pngBytes, jsonStr);
        }

        /// <summary>
        /// Embed a card JSON string into PNG bytes as a tEXt "chara" chunk placed right after IHDR.
        /// Any card chunk already in the image ("chara" or "ccv3") is dropped first, so the
        /// result carries exactly one card. Returns the input unchanged if it is not a PNG.
        /// </summary>
        public static byte[] EmbedCardJson(byte[] pngBytes, string cardJson)
        {
            if (!IsPng(pngBytes) || pngBytes.Length < 33) return pngBytes;

            var clean = StripCardChunks(pngBytes);

            var base64Data = Convert.ToBase64String(Encoding.UTF8.GetBytes(cardJson ?? ""));

            // tEXt chunk content: "chara" + null byte + base64 data
            var keywordBytes = AsciiBytes("chara");
            var textContent = new byte[keywordBytes.Length + 1 + base64Data.Length];
            Buffer.BlockCopy(keywordBytes, 0, textContent, 0, keywordBytes.Length);
            textContent[keywordBytes.Length] = 0; // null separator
            for (int i = 0; i < base64Data.Length; i++)
                textContent[keywordBytes.Length + 1 + i] = (byte)base64Data[i];

            var textChunk = BuildPngChunk(AsciiBytes("tEXt"), textContent);

            // Find insert position: after PNG signature (8) + IHDR chunk (4 len + 4 type + data + 4 crc)
            var ihdrLength = ReadInt32BigEndian(clean, 8);
            var insertPos = 8 + 4 + 4 + ihdrLength + 4;
            if (ihdrLength < 0 || insertPos > clean.Length) return pngBytes;

            var result = new byte[clean.Length + textChunk.Length];
            Buffer.BlockCopy(clean, 0, result, 0, insertPos);
            Buffer.BlockCopy(textChunk, 0, result, insertPos, textChunk.Length);
            Buffer.BlockCopy(clean, insertPos, result, insertPos + textChunk.Length, clean.Length - insertPos);
            return result;
        }

        /// <summary>
        /// Extract character data from PNG bytes, returns null if no card found.
        /// </summary>
        public static CharacterCardV2 ExtractCharacterData(byte[] pngBytes)
        {
            try
            {
                var jsonStr = ExtractCardJson(pngBytes);
                if (string.IsNullOrEmpty(jsonStr)) return null;
                return ParseCard(jsonStr);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Parse a card JSON string (V2/V3 wrapper or bare V1 fields). Null when unreadable.</summary>
        public static CharacterCardV2 ParseCard(string jsonStr)
        {
            if (string.IsNullOrWhiteSpace(jsonStr)) return null;

            // Try the wrapped format first
            try
            {
                var obj = Newtonsoft.Json.Linq.JObject.Parse(jsonStr);
                if (obj["data"] is Newtonsoft.Json.Linq.JObject)
                {
                    var v2 = obj.ToObject<CharacterCardV2>(JsonSerializer.Create(_jsonSettings));
                    if (v2?.Data != null) return v2;
                }

                // Fall back to V1 (direct CharacterCardData without wrapper)
                var v1Data = obj.ToObject<CharacterCardData>(JsonSerializer.Create(_jsonSettings));
                if (v1Data != null)
                    return new CharacterCardV2 { Data = v1Data };
            }
            catch { }

            return null;
        }

        /// <summary>
        /// The card JSON embedded in a PNG, or null. Reads the "chara" keyword from tEXt or
        /// iTXt chunks, then "ccv3"; falls back to a raw "tEXtchara" marker search for files
        /// whose chunk structure is damaged.
        /// </summary>
        public static string ExtractCardJson(byte[] png)
        {
            if (!IsPng(png)) return null;

            string chara = null, ccv3 = null;
            try
            {
                int pos = 8;
                while (pos + 12 <= png.Length)
                {
                    int length = ReadInt32BigEndian(png, pos);
                    if (length < 0 || pos + 12 + (long)length > png.Length) break;
                    var type = AsciiString(png, pos + 4, 4);

                    if (type == "tEXt" || type == "iTXt")
                    {
                        string keyword;
                        var text = ReadTextChunk(png, pos + 8, length, type == "iTXt", out keyword);
                        if (text != null)
                        {
                            if (keyword == "chara" && chara == null) chara = text;
                            else if (keyword == "ccv3" && ccv3 == null) ccv3 = text;
                        }
                    }
                    else if (type == "IEND")
                    {
                        break;
                    }

                    pos += 12 + length; // length(4) + type(4) + data + crc(4)
                }
            }
            catch { }

            var json = DecodeBase64Json(chara) ?? DecodeBase64Json(ccv3);
            if (json != null) return json;

            // Marker search — more forgiving than chunk iteration (Android parity)
            try
            {
                var marker = AsciiBytes("tEXtchara");
                int markerPos = IndexOf(png, marker, 8);
                if (markerPos < 4) return null;
                var length = ReadInt32BigEndian(png, markerPos - 4);
                var dataStart = markerPos + 10;   // "tEXtchara\0"
                var dataLength = length - 6;      // minus "chara\0"
                if (dataLength <= 0 || dataStart + (long)dataLength > png.Length) return null;
                return DecodeBase64Json(AsciiString(png, dataStart, dataLength));
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Returns the PNG without any "chara"/"ccv3" text chunks.</summary>
        public static byte[] StripCardChunks(byte[] png)
        {
            if (!IsPng(png)) return png;
            try
            {
                using (var ms = new MemoryStream(png.Length))
                {
                    ms.Write(png, 0, 8);
                    int pos = 8;
                    bool removed = false;
                    while (pos + 12 <= png.Length)
                    {
                        int length = ReadInt32BigEndian(png, pos);
                        if (length < 0 || pos + 12 + (long)length > png.Length) break;
                        var type = AsciiString(png, pos + 4, 4);
                        bool drop = false;
                        if (type == "tEXt" || type == "iTXt")
                        {
                            var kwEnd = Array.IndexOf(png, (byte)0, pos + 8, length);
                            if (kwEnd > 0)
                            {
                                var kw = AsciiString(png, pos + 8, kwEnd - (pos + 8));
                                drop = kw == "chara" || kw == "ccv3";
                            }
                        }
                        if (drop) removed = true;
                        else ms.Write(png, pos, 12 + length);
                        pos += 12 + length;
                    }
                    // Trailing bytes after the last readable chunk are kept as they are
                    if (pos < png.Length) ms.Write(png, pos, png.Length - pos);
                    return removed ? ms.ToArray() : png;
                }
            }
            catch
            {
                return png;
            }
        }

        /// <summary>Create a CharacterCardV2 from basic character info.</summary>
        public static CharacterCardV2 CreateCard(
            string name,
            string description = "",
            string personality = "",
            string scenario = "",
            string firstMessage = "",
            string messageExample = "")
        {
            return new CharacterCardV2
            {
                Data = new CharacterCardData
                {
                    Name = name,
                    Description = description,
                    Personality = personality,
                    Scenario = scenario,
                    FirstMes = firstMessage,
                    MesExample = messageExample
                }
            };
        }

        // ── Chunk helpers ────────────────────────────────────────────────────────

        private static string ReadTextChunk(byte[] png, int start, int length, bool international, out string keyword)
        {
            keyword = null;
            var end = start + length;
            var kwEnd = Array.IndexOf(png, (byte)0, start, length);
            if (kwEnd < 0) return null;
            keyword = AsciiString(png, start, kwEnd - start);
            if (keyword != "chara" && keyword != "ccv3") return null;

            var cursor = kwEnd + 1;
            if (!international)
                return AsciiString(png, cursor, end - cursor);

            // iTXt: keyword\0 compression_flag(1) compression_method(1) language\0 translated_keyword\0 text
            if (cursor + 2 > end) return null;
            var compressionFlag = png[cursor];
            var compressionMethod = png[cursor + 1];
            cursor += 2;

            var langEnd = Array.IndexOf(png, (byte)0, cursor, end - cursor);
            if (langEnd < 0) return null;
            cursor = langEnd + 1;

            var tkEnd = Array.IndexOf(png, (byte)0, cursor, end - cursor);
            if (tkEnd < 0) return null;
            cursor = tkEnd + 1;

            var textLen = end - cursor;
            if (textLen <= 0) return null;

            if (compressionFlag == 1 && compressionMethod == 0)
            {
                if (textLen <= 2) return null;
                // zlib-compressed — inflate with DeflateStream (skip the 2-byte zlib header)
                using (var ms = new MemoryStream(png, cursor + 2, textLen - 2))
                using (var ds = new DeflateStream(ms, CompressionMode.Decompress))
                using (var sr = new StreamReader(ds, Encoding.UTF8))
                    return sr.ReadToEnd();
            }
            return Encoding.UTF8.GetString(png, cursor, textLen);
        }

        private static string DecodeBase64Json(string b64)
        {
            if (string.IsNullOrWhiteSpace(b64)) return null;
            try
            {
                var trimmed = b64.Trim().Trim('\0');
                // Some tools write the JSON raw instead of base64
                if (trimmed.StartsWith("{")) return trimmed;
                var bytes = Convert.FromBase64String(trimmed);
                var json = Encoding.UTF8.GetString(bytes);
                return string.IsNullOrWhiteSpace(json) ? null : json;
            }
            catch
            {
                return null;
            }
        }

        private static int IndexOf(byte[] haystack, byte[] needle, int from)
        {
            for (int i = from; i <= haystack.Length - needle.Length; i++)
            {
                bool found = true;
                for (int j = 0; j < needle.Length; j++)
                {
                    if (haystack[i + j] != needle[j]) { found = false; break; }
                }
                if (found) return i;
            }
            return -1;
        }

        private static byte[] AsciiBytes(string s)
        {
            var b = new byte[s.Length];
            for (int i = 0; i < s.Length; i++) b[i] = (byte)s[i];
            return b;
        }

        // Latin-1 decode without depending on a code page provider
        private static string AsciiString(byte[] data, int offset, int count)
        {
            if (count <= 0) return "";
            var chars = new char[count];
            for (int i = 0; i < count; i++) chars[i] = (char)data[offset + i];
            return new string(chars);
        }

        private static byte[] BuildPngChunk(byte[] type, byte[] data)
        {
            var length = ToBigEndianBytes(data.Length);

            // CRC is computed over type + data
            uint crcValue = 0xFFFFFFFF;
            foreach (var b in type) crcValue = _crcTable[(crcValue ^ b) & 0xFF] ^ (crcValue >> 8);
            foreach (var b in data) crcValue = _crcTable[(crcValue ^ b) & 0xFF] ^ (crcValue >> 8);
            crcValue ^= 0xFFFFFFFF;
            var crc = ToBigEndianBytes(unchecked((int)crcValue));

            var chunk = new byte[4 + type.Length + data.Length + 4];
            Buffer.BlockCopy(length, 0, chunk, 0, 4);
            Buffer.BlockCopy(type, 0, chunk, 4, type.Length);
            Buffer.BlockCopy(data, 0, chunk, 4 + type.Length, data.Length);
            Buffer.BlockCopy(crc, 0, chunk, 4 + type.Length + data.Length, 4);
            return chunk;
        }

        private static int ReadInt32BigEndian(byte[] buffer, int offset)
        {
            return (buffer[offset] << 24)
                 | (buffer[offset + 1] << 16)
                 | (buffer[offset + 2] << 8)
                 | buffer[offset + 3];
        }

        private static byte[] ToBigEndianBytes(int value)
        {
            return new byte[]
            {
                (byte)((value >> 24) & 0xFF),
                (byte)((value >> 16) & 0xFF),
                (byte)((value >> 8) & 0xFF),
                (byte)(value & 0xFF)
            };
        }

        private static readonly uint[] _crcTable = BuildCrcTable();

        private static uint[] BuildCrcTable()
        {
            var table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++)
                    c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                table[i] = c;
            }
            return table;
        }
    }
}
