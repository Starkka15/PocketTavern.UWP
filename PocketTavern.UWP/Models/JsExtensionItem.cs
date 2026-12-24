using System.Collections.Generic;
using Newtonsoft.Json;

namespace PocketTavern.UWP.Models
{
    public class JsExtensionItem
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Version { get; set; } = "1.0.0";
        public string Description { get; set; } = "";
        public string Author { get; set; } = "";
        public string SourceUrl { get; set; } = "";
        public bool Enabled { get; set; } = true;
        public bool Bundled { get; set; } = false;
        public List<string> ActiveHooks { get; set; } = new List<string>();
    }

    /// <summary>A header an extension attached to a message via PT.setMessageHeader().</summary>
    public class MessageHeaderEntry
    {
        [JsonProperty("text")]
        public string Text { get; set; } = "";

        [JsonProperty("extensionId")]
        public string ExtensionId { get; set; } = "";

        /// <summary>Optional text that is shown or hidden when the header is tapped.</summary>
        [JsonProperty("collapsibleText", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public string CollapsibleText { get; set; } = "";
    }

    /// <summary>A labeled action registered by an extension (header button, header menu or message action).</summary>
    public class ExtensionAction
    {
        public string ExtensionId { get; set; } = "";
        public string Label { get; set; } = "?";
        public string Action { get; set; } = "";
    }

    /// <summary>One field of a dialog requested through PT.showEditDialog().</summary>
    public class ExtensionEditField
    {
        public string Key { get; set; } = "";
        public string Label { get; set; } = "";
        public string Value { get; set; } = "";
        /// <summary>"text" or "select".</summary>
        public string Type { get; set; } = "text";
        public List<string> Options { get; set; } = new List<string>();
    }

    /// <summary>A per-character setting field registered through PtBridge.registerCharacterSettings().</summary>
    public class ExtensionCharSettingField
    {
        public string Key { get; set; } = "";
        public string Label { get; set; } = "";
        /// <summary>"text", "toggle" or "select".</summary>
        public string Type { get; set; } = "text";
        public string Default { get; set; } = "";
        public List<KeyValuePair<string, string>> Options { get; set; }  // label → value
        public string Source { get; set; }
    }

    /// <summary>A full-screen panel an extension offers (PT.registerPanel or a bundled .html entry point).</summary>
    public class ExtensionPanelRegistration
    {
        public string ExtensionId { get; set; } = "";
        public string Title { get; set; } = "";
        public string Html { get; set; } = "";
        public string Css { get; set; } = "";
        /// <summary>Set for file-based panels: folder the entry point is served from.</summary>
        public string ExtensionDir { get; set; }
        /// <summary>Relative path of the page to open inside <see cref="ExtensionDir"/>.</summary>
        public string EntryPoint { get; set; } = "browser.html";
        public string UrlParams { get; set; } = "";
        public bool Bundled { get; set; }
    }

    /// <summary>A character card that carries an embedded PocketTavern script.</summary>
    public class CardExtensionMeta
    {
        public string CharacterFile { get; set; } = "";
        public string CharacterName { get; set; } = "";
        public string ScriptName { get; set; } = "";
        public string ScriptVersion { get; set; } = "";
        public string ScriptDescription { get; set; } = "";
        public bool IsActive { get; set; }
    }
}
