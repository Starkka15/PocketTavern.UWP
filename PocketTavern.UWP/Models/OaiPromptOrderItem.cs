using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace PocketTavern.UWP.Models
{
    public class OaiPromptOrderItem
    {
        // JSON names match the Android app's preset files, so presets move between the two.
        [JsonProperty("id")]      public string Id { get; set; } = "";
        [JsonProperty("enabled")] public bool Enabled { get; set; } = true;
        /// <summary>Non-null only for user-created custom prompt blocks.</summary>
        [JsonProperty("label", NullValueHandling = NullValueHandling.Ignore)]
        public string CustomLabel { get; set; }
        /// <summary>Editable prompt text for content blocks (built-in and custom). Null for marker blocks.</summary>
        [JsonProperty("content", NullValueHandling = NullValueHandling.Ignore)]
        public string Content { get; set; }
        [JsonProperty("role")]    public string Role { get; set; } = "system";
        /// <summary>ST injection_position: 0 = normal prompt order, 1 = depth-injected into chat history.</summary>
        [JsonProperty("injection_position")] public int InjectionPosition { get; set; } = 0;
        /// <summary>ST injection_depth: how many messages from the bottom to inject at. 0 = after last message.</summary>
        [JsonProperty("injection_depth")]    public int InjectionDepth { get; set; } = 4;

        // Names earlier versions of this app wrote. Accepted on load; never written.
        [JsonProperty("CustomLabel")]       public string LegacyCustomLabel    { set { if (value != null) CustomLabel = value; } }
        [JsonProperty("InjectionPosition")] public int    LegacyInjectionPosition { set { InjectionPosition = value; } }
        [JsonProperty("InjectionDepth")]    public int    LegacyInjectionDepth    { set { InjectionDepth = value; } }

        private static readonly HashSet<string> MarkerIds = new HashSet<string>
        {
            "world_info_before", "world_info_after", "persona_description",
            "char_description", "char_personality", "scenario",
            "chat_examples", "chat_history"
        };

        [JsonIgnore] public bool IsMarker => MarkerIds.Contains(Id);
        [JsonIgnore] public bool IsCustom => Id.StartsWith("custom_");
        [JsonIgnore] public string Label => CustomLabel ?? IdToLabel(Id);

        public static OaiPromptOrderItem Custom(string label, string content) => new OaiPromptOrderItem
        {
            Id = "custom_" + Guid.NewGuid(),
            Enabled = true,
            CustomLabel = label,
            Content = content
        };

        public static List<OaiPromptOrderItem> DefaultOrder() => new List<OaiPromptOrderItem>
        {
            new OaiPromptOrderItem { Id = "main_prompt", Content = "" },
            new OaiPromptOrderItem { Id = "world_info_before" },
            new OaiPromptOrderItem { Id = "persona_description" },
            new OaiPromptOrderItem { Id = "char_description" },
            new OaiPromptOrderItem { Id = "char_personality" },
            new OaiPromptOrderItem { Id = "scenario" },
            new OaiPromptOrderItem { Id = "auxiliary_prompt", Content = "" },
            new OaiPromptOrderItem { Id = "world_info_after" },
            new OaiPromptOrderItem { Id = "chat_examples" },
            new OaiPromptOrderItem { Id = "chat_history" },
            new OaiPromptOrderItem { Id = "post_history_instructions", Content = "" },
        };

        private static string IdToLabel(string id)
        {
            switch (id)
            {
                case "main_prompt":              return "Main Prompt";
                case "world_info_before":        return "World Info (before)";
                case "persona_description":      return "Persona Description";
                case "char_description":         return "Char Description";
                case "char_personality":         return "Char Personality";
                case "scenario":                 return "Scenario";
                case "auxiliary_prompt":         return "Auxiliary Prompt";
                case "world_info_after":         return "World Info (after)";
                case "chat_examples":            return "Chat Examples";
                case "chat_history":             return "Chat History";
                case "post_history_instructions":return "Post-History Instructions";
                default:                         return id;
            }
        }
    }
}
