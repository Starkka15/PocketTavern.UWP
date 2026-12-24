using System;
using Windows.Security.Credentials;
using Windows.Storage;
using PocketTavern.UWP.Models;
using Newtonsoft.Json;

namespace PocketTavern.UWP.Data
{
    /// <summary>
    /// Persists app settings to ApplicationData.LocalSettings — equivalent of Android DataStore.
    /// Sensitive credentials (API keys, auth tokens) are stored in PasswordVault (Windows Credential
    /// Manager / DPAPI) and never written to LocalSettings.
    /// </summary>
    public class SettingsStorage
    {
        private readonly ApplicationDataContainer _settings =
            ApplicationData.Current.LocalSettings;

        // Single vault instance — PasswordVault is per-process, no benefit to re-instantiating (V26)
        private readonly PasswordVault _vault = new PasswordVault();

        // PasswordVault resource name — username distinguishes each secret
        private const string VaultResource = "PocketTavernSettings";

        // Vertex AI service account key file (too large for a vault entry; see VertexCredentialStorage)
        private readonly VertexCredentialStorage _vertexCredentials = new VertexCredentialStorage();

        private string GetVaultSecret(string username)
        {
            try
            {
                var cred = _vault.Retrieve(VaultResource, username);
                cred.RetrievePassword();
                return cred.Password;
            }
            catch { return null; }
        }

        private void SetVaultSecret(string username, string value)
        {
            try { _vault.Remove(_vault.Retrieve(VaultResource, username)); } catch { }
            if (!string.IsNullOrEmpty(value))
                _vault.Add(new PasswordCredential(VaultResource, username, value));
        }

        private void RemoveVaultSecret(string username)
        {
            try { _vault.Remove(_vault.Retrieve(VaultResource, username)); } catch { }
        }

        // ── LLM Config ──────────────────────────────────────────────────────────

        public ApiConfiguration GetLlmConfig()
        {
            // Read from PasswordVault; fall back to plaintext for migration
            var apiKey = GetVaultSecret("llm_api_key") ?? Get("llm_api_key", "");
            return new ApiConfiguration
            {
                MainApi = Get("llm_main_api", "textgenerationwebui"),
                TextGenType = Get("llm_text_gen_type", "koboldcpp"),
                ApiServer = Get("llm_api_server", "http://127.0.0.1:5001"),
                ChatCompletionSource = Get("llm_chat_completion_source", "openai"),
                CustomUrl = GetOrNull("llm_custom_url"),
                CustomChatCompletionsUrl = GetOrNull("llm_custom_chat_completions_url"),
                ApiKey = apiKey,
                VertexServiceAccountJson = _vertexCredentials.Load(),
                VertexProjectId = Get("llm_vertex_project_id", ""),
                VertexRegion = Get("llm_vertex_region", ApiConfiguration.DefaultVertexRegion),
                ShowThoughts = GetBool("show_thoughts", false),
                CurrentModel = Get("llm_current_model", "")
            };
        }

        public void SaveLlmConfig(ApiConfiguration config)
        {
            try
            {
                SetVaultSecret("llm_api_key", config.ApiKey ?? "");
                Remove("llm_api_key"); // only after vault write confirmed (V27)
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SettingsStorage] llm_api_key vault write failed: {ex.Message}");
            }
            Set("llm_main_api", config.MainApi);
            Set("llm_text_gen_type", config.TextGenType);
            Set("llm_api_server", config.ApiServer?.TrimEnd('/') ?? "");
            Set("llm_chat_completion_source", config.ChatCompletionSource);
            if (config.CustomUrl != null) Set("llm_custom_url", config.CustomUrl);
            else Remove("llm_custom_url");
            if (!string.IsNullOrWhiteSpace(config.CustomChatCompletionsUrl)) Set("llm_custom_chat_completions_url", config.CustomChatCompletionsUrl);
            else Remove("llm_custom_chat_completions_url");
            Set("llm_current_model", config.CurrentModel ?? "");
        }

        // Vertex AI and Show Reasoning are saved apart from SaveLlmConfig, so that applying a
        // connection profile (which only carries the fields above) does not wipe them.

        /// <summary>
        /// Stores the Vertex AI service account key, project and region. Pass an empty JSON to
        /// remove the key. Throws if the key cannot be stored.
        /// </summary>
        public void SaveVertexConfig(string serviceAccountJson, string projectId, string region)
        {
            _vertexCredentials.Save(serviceAccountJson ?? "");
            Set("llm_vertex_project_id", (projectId ?? "").Trim());
            Set("llm_vertex_region", string.IsNullOrWhiteSpace(region) ? ApiConfiguration.DefaultVertexRegion : region.Trim());
        }

        /// <summary>Show reasoning/thinking tokens from reasoning models (chat completion backends).</summary>
        public bool GetShowThoughts() => GetBool("show_thoughts", false);
        public void SetShowThoughts(bool v) => SetBool("show_thoughts", v);

        // ── Preset Selections ────────────────────────────────────────────────────

        public string GetSelectedTextGenPreset() => GetOrNull("selected_textgen_preset");
        public void SetSelectedTextGenPreset(string name) { if (name != null) Set("selected_textgen_preset", name); else Remove("selected_textgen_preset"); }

        public string GetSelectedOaiPreset() => GetOrNull("selected_oai_preset");
        public void SetSelectedOaiPreset(string name) { if (name != null) Set("selected_oai_preset", name); else Remove("selected_oai_preset"); }

        public string GetSelectedInstructPreset() => GetOrNull("selected_instruct_preset");
        public void SetSelectedInstructPreset(string name) { if (name != null) Set("selected_instruct_preset", name); else Remove("selected_instruct_preset"); }

        public string GetSelectedSyspromptPreset() => GetOrNull("selected_sysprompt_preset");
        public void SetSelectedSyspromptPreset(string name) { if (name != null) Set("selected_sysprompt_preset", name); else Remove("selected_sysprompt_preset"); }

        public string GetSelectedContextPreset() => GetOrNull("selected_context_preset");
        public void SetSelectedContextPreset(string name) { if (name != null) Set("selected_context_preset", name); else Remove("selected_context_preset"); }

        // ── CharaVault ───────────────────────────────────────────────────────────

        public string GetCharaVaultUrl() => Get("cardvault_url", "");
        public void SaveCharaVaultUrl(string url) => Set("cardvault_url", url?.TrimEnd('/') ?? "");

        public string GetCharaVaultToken() =>
            GetVaultSecret("charavault_token") ?? GetOrNull("charavault_token");
        public string GetCharaVaultEmail() => GetOrNull("charavault_email");
        public void SaveCharaVaultSession(string token, string email)
        {
            try
            {
                SetVaultSecret("charavault_token", token);
                Remove("charavault_token"); // only after vault write confirmed (V27)
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SettingsStorage] charavault_token vault write failed: {ex.Message}");
            }
            Set("charavault_email", email);
        }
        public void ClearCharaVaultSession()
        {
            RemoveVaultSecret("charavault_token");
            Remove("charavault_token");
            Remove("charavault_email");
        }

        public string GetCharaVaultMode() => Get("charavault_mode", "local");
        public void SaveCharaVaultMode(string mode) => Set("charavault_mode", mode);

        // ── External URLs ────────────────────────────────────────────────────────

        public string GetForgeUrl() => Get("sillytavern_forge", "");
        public void SaveForgeUrl(string url) => Set("sillytavern_forge", url?.TrimEnd('/') ?? "");

        public string GetProxyUrl() => Get("sillytavern_proxy", "");
        public void SaveProxyUrl(string url) => Set("sillytavern_proxy", url?.TrimEnd('/') ?? "");

        // ── User Persona ─────────────────────────────────────────────────────────

        public string GetUserPersonaName() => Get("user_persona_name", "User");
        public void SaveUserPersonaName(string name) => Set("user_persona_name", name);

        public string GetUserPersonaDesc() => Get("user_persona_desc", "");
        public void SaveUserPersonaDesc(string desc) => Set("user_persona_desc", desc);

        public int GetUserPersonaPosition() => GetInt("user_persona_position", 0);
        public void SaveUserPersonaPosition(int pos) => SetInt("user_persona_position", pos);

        public int GetUserPersonaDepth() => GetInt("user_persona_depth", 2);
        public void SaveUserPersonaDepth(int depth) => SetInt("user_persona_depth", depth);

        public int GetUserPersonaRole() => GetInt("user_persona_role", 0);
        public void SaveUserPersonaRole(int role) => SetInt("user_persona_role", role);

        /// <summary>Absolute path of the active persona's avatar image, or null when it has none.</summary>
        public string GetUserPersonaAvatarPath() => GetOrNull("user_persona_avatar_path");
        public void SaveUserPersonaAvatarPath(string path) { if (!string.IsNullOrEmpty(path)) Set("user_persona_avatar_path", path); else Remove("user_persona_avatar_path"); }

        /// <summary>Lorebook attached to the active persona ("" = none). Pass it to ChatContextLoader.LoadAsync.</summary>
        public string GetUserPersonaLorebook() => Get("user_persona_lorebook", "");
        public void SaveUserPersonaLorebook(string name) => Set("user_persona_lorebook", name ?? "");

        public string GetCustomSystemPrompt() => Get("custom_system_prompt", "");
        public void SaveCustomSystemPrompt(string prompt) => Set("custom_system_prompt", prompt);

        // ── Auto-Continue ─────────────────────────────────────────────────────────

        public bool GetAutoContinueEnabled() => GetBool("auto_continue_enabled", false);
        public int GetAutoContinueMinLength() => GetInt("auto_continue_min_length", 200);
        public void SaveAutoContinueConfig(bool enabled, int minLength) { SetBool("auto_continue_enabled", enabled); SetInt("auto_continue_min_length", minLength); }

        // ── Connection Profile ────────────────────────────────────────────────────

        public string GetLastActivatedProfileId() => GetOrNull("last_activated_profile_id");
        public void SetLastActivatedProfileId(string id) { if (id != null) Set("last_activated_profile_id", id); else Remove("last_activated_profile_id"); }

        // ── Global Author's Note ──────────────────────────────────────────────────

        public string GetGlobalAuthorsNoteContent() => Get("global_authors_note_content", "");
        public int GetGlobalAuthorsNoteDepth() => GetInt("global_authors_note_depth", 4);
        public int GetGlobalAuthorsNoteInterval() => GetInt("global_authors_note_interval", 1);
        public int GetGlobalAuthorsNotePosition() => GetInt("global_authors_note_position", 0);
        public int GetGlobalAuthorsNoteRole() => GetInt("global_authors_note_role", 0);

        public void SaveGlobalAuthorsNote(string content, int depth, int interval, int position, int role)
        {
            Set("global_authors_note_content", content);
            SetInt("global_authors_note_depth", depth);
            SetInt("global_authors_note_interval", interval);
            SetInt("global_authors_note_position", position);
            SetInt("global_authors_note_role", role);
        }

        // ── TTS ──────────────────────────────────────────────────────────────────

        public TtsConfig GetTtsConfig() => new TtsConfig
        {
            Enabled = GetBool("tts_enabled", false),
            Provider = Get("tts_provider", "system"),
            AutoPlay = GetBool("tts_auto_play", true),
            OpenAiUrl = Get("tts_openai_url", ""),
            OpenAiKey = GetVaultSecret("tts_openai_key") ?? Get("tts_openai_key", ""),
            OpenAiVoice = Get("tts_openai_voice", "alloy"),
            OpenAiModel = Get("tts_openai_model", "tts-1"),
            Speed = GetFloat("tts_speed", 1.0f),
            FilterMode = Get("tts_filter_mode", "all"),
            SystemEngine = Get("tts_system_engine", "") ?? "",
            SystemVoice = Get("tts_system_voice", "") ?? ""
        };

        public void SaveTtsConfig(TtsConfig c)
        {
            SetBool("tts_enabled", c.Enabled);
            Set("tts_provider", c.Provider);
            SetBool("tts_auto_play", c.AutoPlay);
            Set("tts_openai_url", c.OpenAiUrl);
            try
            {
                SetVaultSecret("tts_openai_key", c.OpenAiKey);
                Remove("tts_openai_key"); // only after vault write confirmed (V27)
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SettingsStorage] tts_openai_key vault write failed: {ex.Message}");
            }
            Set("tts_openai_voice", c.OpenAiVoice);
            Set("tts_openai_model", c.OpenAiModel);
            SetFloat("tts_speed", c.Speed);
            Set("tts_filter_mode", c.FilterMode);
            Set("tts_system_engine", c.SystemEngine ?? "");
            Set("tts_system_voice", c.SystemVoice ?? "");
        }

        // ── Image Generation ─────────────────────────────────────────────────────

        public ImageGenConfig GetImageGenConfig()
        {
            var raw = GetOrNull("image_gen_config");
            if (raw != null)
            {
                try { return JsonConvert.DeserializeObject<ImageGenConfig>(raw) ?? new ImageGenConfig(); }
                catch { }
            }
            return new ImageGenConfig { SdWebuiUrl = GetForgeUrl() };
        }

        public void SaveImageGenConfig(ImageGenConfig c)
        {
            Set("image_gen_config", JsonConvert.SerializeObject(c));
            Set("sillytavern_forge", c.SdWebuiUrl?.TrimEnd('/') ?? "");
        }

        // ── Native Extensions ─────────────────────────────────────────────────────

        public bool GetExtQuickReplyEnabled() => GetBool("ext_quick_reply_enabled", true);
        public void SetExtQuickReplyEnabled(bool v) => SetBool("ext_quick_reply_enabled", v);

        public bool GetExtRegexEnabled() => GetBool("ext_regex_enabled", true);
        public void SetExtRegexEnabled(bool v) => SetBool("ext_regex_enabled", v);

        public bool GetExtTokenCounterEnabled() => GetBool("ext_token_counter_enabled", false);
        public void SetExtTokenCounterEnabled(bool v) => SetBool("ext_token_counter_enabled", v);

        public bool GetQuickReplyBarVisible() => GetBool("quick_reply_bar_visible", true);
        public void SetQuickReplyBarVisible(bool v) => SetBool("quick_reply_bar_visible", v);

        // ── Long-Term Memory ──────────────────────────────────────────────────────

        public bool GetMemoryEnabled() => GetBool("memory_enabled", true);
        public void SetMemoryEnabled(bool v) => SetBool("memory_enabled", v);

        // ── Roleplay behavior / chat input / response language ────────────────────

        /// <summary>"Don't speak or act for user" (Android key user_persona_no_speak).</summary>
        public bool GetNoSpeakForUser() => GetBool("user_persona_no_speak", false);
        public void SaveNoSpeakForUser(bool v) => SetBool("user_persona_no_speak", v);

        /// <summary>Enter key sends the message (true) or starts a new line (false).</summary>
        public bool GetEnterSends() => GetBool("enter_sends", true);
        public void SaveEnterSends(bool v) => SetBool("enter_sends", v);

        /// <summary>
        /// Language the AI should respond in: "" = English (no directive), "system" = follow the
        /// system language, otherwise a BCP-47 tag. See ResponseLanguageHelper.
        /// </summary>
        public string GetResponseLanguage() => Get("response_language", "");
        public void SaveResponseLanguage(string tag) => Set("response_language", tag ?? "");

        // ── Theme ─────────────────────────────────────────────────────────────────

        public string GetThemeKey() => Get("app_theme_key", "default");
        public void SaveThemeKey(string key) => Set("app_theme_key", key);

        public void ClearAll()
        {
            _settings.Values.Clear();
            RemoveVaultSecret("llm_api_key");
            RemoveVaultSecret("charavault_token");
            RemoveVaultSecret("tts_openai_key");
            _vertexCredentials.Clear();
        }

        // ── Helpers ──────────────────────────────────────────────────────────────

        private string Get(string key, string defaultValue) =>
            _settings.Values.ContainsKey(key) ? (string)_settings.Values[key] : defaultValue;

        private string GetOrNull(string key) =>
            _settings.Values.ContainsKey(key) ? (string)_settings.Values[key] : null;

        private void Set(string key, string value) => _settings.Values[key] = value;
        private void Remove(string key) { if (_settings.Values.ContainsKey(key)) _settings.Values.Remove(key); }

        private bool GetBool(string key, bool def) =>
            _settings.Values.ContainsKey(key) ? (bool)_settings.Values[key] : def;
        private void SetBool(string key, bool value) => _settings.Values[key] = value;

        private int GetInt(string key, int def) =>
            _settings.Values.ContainsKey(key) ? (int)_settings.Values[key] : def;
        private void SetInt(string key, int value) => _settings.Values[key] = value;

        private float GetFloat(string key, float def) =>
            _settings.Values.ContainsKey(key) ? (float)_settings.Values[key] : def;
        private void SetFloat(string key, float value) => _settings.Values[key] = value;
    }
}
