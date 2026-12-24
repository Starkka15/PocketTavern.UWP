using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PocketTavern.UWP.Models
{
    /// <summary>
    /// Character Card V2 format for PNG embedding.
    /// Full spec: https://github.com/malfoyslastname/character-card-spec-v2
    /// </summary>
    public class CharacterCardV2
    {
        [JsonProperty("spec")]
        public string Spec { get; set; } = "chara_card_v2";

        [JsonProperty("spec_version")]
        public string SpecVersion { get; set; } = "2.0";

        [JsonProperty("data")]
        public CharacterCardData Data { get; set; } = new CharacterCardData();
    }

    public class CharacterCardData
    {
        [JsonProperty("name")]
        public string Name { get; set; } = "";

        [JsonProperty("description")]
        public string Description { get; set; } = "";

        [JsonProperty("personality")]
        public string Personality { get; set; } = "";

        [JsonProperty("scenario")]
        public string Scenario { get; set; } = "";

        [JsonProperty("first_mes")]
        public string FirstMes { get; set; } = "";

        [JsonProperty("mes_example")]
        public string MesExample { get; set; } = "";

        [JsonProperty("creator_notes")]
        public string CreatorNotes { get; set; } = "";

        [JsonProperty("system_prompt")]
        public string SystemPrompt { get; set; } = "";

        [JsonProperty("post_history_instructions")]
        public string PostHistoryInstructions { get; set; } = "";

        [JsonProperty("alternate_greetings")]
        public List<string> AlternateGreetings { get; set; } = new List<string>();

        [JsonProperty("character_version")]
        public string CharacterVersion { get; set; } = "";

        [JsonProperty("tags")]
        public List<string> Tags { get; set; } = new List<string>();

        [JsonProperty("creator")]
        public string Creator { get; set; } = "";

        [JsonProperty("character_book")]
        public CharacterBook CharacterBook { get; set; }

        /// <summary>Extensions for custom data (other frontends, PocketTavern lore hints, depth prompt).</summary>
        [JsonProperty("extensions")]
        public Dictionary<string, JToken> Extensions { get; set; } = new Dictionary<string, JToken>();
    }

    public class CharacterBook
    {
        [JsonProperty("name")]
        public string Name { get; set; } = "";

        [JsonProperty("description")]
        public string Description { get; set; } = "";

        [JsonProperty("entries")]
        [JsonConverter(typeof(BookEntriesConverter))]
        public List<CharacterBookEntry> Entries { get; set; } = new List<CharacterBookEntry>();

        [JsonProperty("scan_depth")]
        public int? ScanDepth { get; set; }

        [JsonProperty("token_budget")]
        public int? TokenBudget { get; set; }

        [JsonProperty("recursive_scanning")]
        public bool RecursiveScanning { get; set; } = false;

        [JsonProperty("extensions")]
        public Dictionary<string, JToken> Extensions { get; set; } = new Dictionary<string, JToken>();
    }

    public class CharacterBookEntry
    {
        [JsonProperty("id")]
        public int? Id { get; set; }

        [JsonProperty("keys")]
        public List<string> Keys { get; set; } = new List<string>();

        [JsonProperty("secondary_keys")]
        public List<string> SecondaryKeys { get; set; } = new List<string>();

        [JsonProperty("content")]
        public string Content { get; set; } = "";

        [JsonProperty("comment")]
        public string Comment { get; set; } = "";

        [JsonProperty("name")]
        public string Name { get; set; } = "";

        [JsonProperty("enabled")]
        public bool Enabled { get; set; } = true;

        [JsonProperty("constant")]
        public bool Constant { get; set; } = false;

        [JsonProperty("selective")]
        public bool Selective { get; set; } = false;

        [JsonProperty("insertion_order")]
        public int InsertionOrder { get; set; } = 100;

        [JsonProperty("priority")]
        public int? Priority { get; set; }

        /// <summary>before_char or after_char (an ST world-info int 0/1 is also accepted on read).</summary>
        [JsonProperty("position")]
        [JsonConverter(typeof(BookPositionConverter))]
        public string Position { get; set; } = "before_char";

        [JsonProperty("case_sensitive")]
        public bool CaseSensitive { get; set; } = false;

        [JsonProperty("extensions")]
        public Dictionary<string, JToken> Extensions { get; set; } = new Dictionary<string, JToken>();
    }

    /// <summary>
    /// character_book.entries appears in the wild BOTH as the spec's array and as an
    /// ST-style object keyed by uid (some card generators emit the latter). Accept both;
    /// always serialize back out as the spec array.
    /// </summary>
    public class BookEntriesConverter : JsonConverter
    {
        public override bool CanWrite => false;

        public override bool CanConvert(Type objectType) => objectType == typeof(List<CharacterBookEntry>);

        public override object ReadJson(JsonReader reader, Type objectType, object existingValue, JsonSerializer serializer)
        {
            var result = new List<CharacterBookEntry>();
            if (reader.TokenType == JsonToken.Null) return result;
            var token = JToken.Load(reader);
            foreach (var el in BookFormat.EntryObjects(token))
            {
                try
                {
                    var entry = el.ToObject<CharacterBookEntry>(serializer);
                    if (entry != null) result.Add(entry);
                }
                catch { }
            }
            return result;
        }

        public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
        {
            throw new NotSupportedException();
        }
    }

    /// <summary>
    /// Entry position appears both as the spec's string ("before_char"/"after_char") and
    /// as an ST world-info int (0/1). Accept both; serialize as the spec string.
    /// </summary>
    public class BookPositionConverter : JsonConverter
    {
        public override bool CanWrite => false;

        public override bool CanConvert(Type objectType) => objectType == typeof(string);

        public override object ReadJson(JsonReader reader, Type objectType, object existingValue, JsonSerializer serializer)
        {
            if (reader.TokenType == JsonToken.Null) return "before_char";
            var token = JToken.Load(reader);
            return BookFormat.PositionString(token);
        }

        public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
        {
            throw new NotSupportedException();
        }
    }

    /// <summary>Shared helpers for the two wild character-book encodings.</summary>
    public static class BookFormat
    {
        /// <summary>
        /// The entry objects of an "entries" token, whether it is the spec array or an
        /// ST-style object keyed by uid (sorted by numeric key).
        /// </summary>
        public static List<JObject> EntryObjects(JToken entries)
        {
            var list = new List<JObject>();
            if (entries is JArray arr)
            {
                foreach (var el in arr)
                    if (el is JObject o) list.Add(o);
            }
            else if (entries is JObject obj)
            {
                foreach (var prop in obj.Properties()
                    .OrderBy(p => int.TryParse(p.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : int.MaxValue))
                {
                    if (prop.Value is JObject o) list.Add(o);
                }
            }
            return list;
        }

        public static string PositionString(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return "before_char";
            if (token.Type == JTokenType.Integer)
                return (int)token == 1 ? "after_char" : "before_char";
            if (token.Type == JTokenType.Float)
                return (int)(double)token == 1 ? "after_char" : "before_char";
            var s = token.ToString();
            if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
                return n == 1 ? "after_char" : "before_char";
            return s;
        }

        /// <summary>
        /// Returns a spec-shaped copy of a character_book object: entries as an array and
        /// each entry's position as a string. Null when the token is not an object.
        /// </summary>
        public static JObject NormalizeBook(JToken book)
        {
            var src = book as JObject;
            if (src == null) return null;
            var copy = (JObject)src.DeepClone();
            var entries = new JArray();
            foreach (var e in EntryObjects(copy["entries"]))
            {
                var entry = (JObject)e.DeepClone();
                if (entry["position"] != null)
                    entry["position"] = PositionString(entry["position"]);
                entries.Add(entry);
            }
            copy["entries"] = entries;
            return copy;
        }
    }
}
