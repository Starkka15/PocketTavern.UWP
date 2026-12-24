using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using PocketTavern.UWP.Models;
using PocketTavern.UWP.Services;

namespace PocketTavern.UWP.ViewModels
{
    public class SettingsViewModel : ViewModelBase
    {

        private string _mainApi = "textgenerationwebui";
        private string _apiServer = "http://127.0.0.1:5001";
        private string _textGenType = "koboldcpp";
        private string _chatCompletionSource = "openai";
        private string _customUrl = "";
        private string _customChatCompletionsUrl = "";
        private string _apiKey = "";
        private string _currentModel = "";
        private bool _showThoughts = false;
        private string _vertexServiceAccountJson = "";
        private string _vertexProjectId = "";
        private string _vertexRegion = ApiConfiguration.DefaultVertexRegion;
        private bool _vertexDirty = false;
        private bool _isConnecting = false;
        private string _connectionStatusText = "";
        private bool _isConnected = false;
        private bool _isLoadingModels = false;

        private readonly LlmService _llm = new LlmService();

        public ObservableCollection<AvailableModel> AvailableModels { get; } = new ObservableCollection<AvailableModel>();
        public bool IsLoadingModels { get => _isLoadingModels; set => Set(ref _isLoadingModels, value); }

        public string MainApi         { get => _mainApi; set => Set(ref _mainApi, value); }
        public string ApiServer       { get => _apiServer; set => Set(ref _apiServer, value); }
        public string TextGenType     { get => _textGenType; set => Set(ref _textGenType, value); }
        public string ChatCompletionSource { get => _chatCompletionSource; set => Set(ref _chatCompletionSource, value); }
        public string CustomUrl       { get => _customUrl; set => Set(ref _customUrl, value); }
        /// <summary>Full chat completions endpoint override for the Custom provider ("" = derived from Custom URL).</summary>
        public string CustomChatCompletionsUrl { get => _customChatCompletionsUrl; set => Set(ref _customChatCompletionsUrl, value ?? ""); }
        public string ApiKey          { get => _apiKey; set => Set(ref _apiKey, value); }
        public string CurrentModel    { get => _currentModel; set => Set(ref _currentModel, value); }
        /// <summary>Show reasoning/thinking tokens from reasoning models.</summary>
        public bool ShowThoughts      { get => _showThoughts; set => Set(ref _showThoughts, value); }
        public bool IsConnecting      { get => _isConnecting; set => Set(ref _isConnecting, value); }
        public string ConnectionStatusText { get => _connectionStatusText; set => Set(ref _connectionStatusText, value); }
        public bool IsConnected       { get => _isConnected; set => Set(ref _isConnected, value); }

        public bool UsesChatCompletion => string.Equals(MainApi, "openai", System.StringComparison.OrdinalIgnoreCase);

        // ── Vertex AI ────────────────────────────────────────────────────────────

        public string VertexProjectId
        {
            get => _vertexProjectId;
            set { if (Set(ref _vertexProjectId, (value ?? "").Trim())) _vertexDirty = true; }
        }

        public string VertexRegion
        {
            get => _vertexRegion;
            set { if (Set(ref _vertexRegion, (value ?? "").Trim())) _vertexDirty = true; }
        }

        public bool HasVertexServiceAccount => ServiceAccount.Parse(_vertexServiceAccountJson) != null;

        /// <summary>Email of the loaded service account, for display. Null when none is loaded.</summary>
        public string LoadedServiceAccountEmail => ServiceAccount.Parse(_vertexServiceAccountJson)?.ClientEmail;

        /// <summary>
        /// Load a Google service account key (pasted or read from a file). The project ID comes
        /// from the key so the user need not copy it by hand, but stays editable — one key can
        /// serve a different project where permissions allow. Returns an error message, or null.
        /// </summary>
        public string SetVertexServiceAccountJson(string json)
        {
            var account = ServiceAccount.Parse(json);
            if (account == null)
                return "That is not a Google service account key — no client_email or private_key found.";

            _vertexServiceAccountJson = json.Trim();
            _vertexDirty = true;
            if (!string.IsNullOrWhiteSpace(account.ProjectId))
                VertexProjectId = account.ProjectId;
            OnPropertyChanged(nameof(HasVertexServiceAccount));
            OnPropertyChanged(nameof(LoadedServiceAccountEmail));
            // Any cached token belongs to the key that was just replaced.
            var _ = VertexAuthProvider.Instance.InvalidateAsync();
            return null;
        }

        public void ClearVertexServiceAccount()
        {
            _vertexServiceAccountJson = "";
            VertexProjectId = "";
            _vertexDirty = true;
            OnPropertyChanged(nameof(HasVertexServiceAccount));
            OnPropertyChanged(nameof(LoadedServiceAccountEmail));
            var _ = VertexAuthProvider.Instance.InvalidateAsync();
        }

        // ── Load / save ──────────────────────────────────────────────────────────

        public void Load()
        {
            var cfg = App.Settings.GetLlmConfig();
            MainApi = cfg.MainApi;
            ApiServer = cfg.ApiServer;
            TextGenType = cfg.TextGenType;
            ChatCompletionSource = cfg.ChatCompletionSource;
            CustomUrl = cfg.CustomUrl ?? "";
            CustomChatCompletionsUrl = cfg.CustomChatCompletionsUrl ?? "";
            ApiKey = cfg.ApiKey;
            CurrentModel = cfg.CurrentModel;
            ShowThoughts = cfg.ShowThoughts;
            _vertexServiceAccountJson = cfg.VertexServiceAccountJson ?? "";
            VertexProjectId = cfg.VertexProjectId ?? "";
            VertexRegion = string.IsNullOrWhiteSpace(cfg.VertexRegion) ? ApiConfiguration.DefaultVertexRegion : cfg.VertexRegion;
            _vertexDirty = false;
            OnPropertyChanged(nameof(HasVertexServiceAccount));
            OnPropertyChanged(nameof(LoadedServiceAccountEmail));
        }

        /// <summary>The configuration as currently edited on screen (not yet saved).</summary>
        public ApiConfiguration BuildConfig()
        {
            var cfg = new ApiConfiguration
            {
                MainApi = MainApi,
                ApiServer = ApiServer,
                TextGenType = TextGenType,
                ChatCompletionSource = ChatCompletionSource,
                CustomUrl = string.IsNullOrWhiteSpace(CustomUrl) ? null : CustomUrl.Trim(),
                ApiKey = ApiKey,
                CurrentModel = CurrentModel,
                ShowThoughts = ShowThoughts,
                VertexServiceAccountJson = _vertexServiceAccountJson,
                VertexProjectId = VertexProjectId,
                VertexRegion = string.IsNullOrWhiteSpace(VertexRegion) ? ApiConfiguration.DefaultVertexRegion : VertexRegion
            };

            // The override only applies to the Custom provider, and only when it differs from
            // the endpoint that would be derived from the Custom URL anyway.
            var over = (CustomChatCompletionsUrl ?? "").Trim();
            if (over.Length > 0 &&
                string.Equals(ChatCompletionSource, "custom", StringComparison.OrdinalIgnoreCase) &&
                over.TrimEnd('/') != cfg.DefaultChatCompletionsUrl.TrimEnd('/'))
                cfg.CustomChatCompletionsUrl = over;
            return cfg;
        }

        public void Save()
        {
            var cfg = BuildConfig();
            App.Settings.SaveLlmConfig(cfg);
            App.Settings.SetShowThoughts(cfg.ShowThoughts);
            if (_vertexDirty)
            {
                // Throws when the key cannot be stored — callers show the message
                App.Settings.SaveVertexConfig(cfg.VertexServiceAccountJson, cfg.VertexProjectId, cfg.VertexRegion);
                _vertexDirty = false;
            }
        }

        public async Task FetchModelsAsync()
        {
            IsLoadingModels = true;
            try
            {
                var models = await _llm.GetAvailableModelsAsync(BuildConfig());
                AvailableModels.Clear();
                foreach (var m in models) AvailableModels.Add(m);
            }
            finally
            {
                IsLoadingModels = false;
            }
        }

        public async Task TestConnectionAsync()
        {
            IsConnecting = true;
            ConnectionStatusText = "Testing...";
            try
            {
                Save();
                var cfg = App.Settings.GetLlmConfig();
                var result = await _llm.TestConnectionAsync(cfg);

                IsConnected = result.Connected;
                ConnectionStatusText = result.Connected
                    ? $"Connected — {(string.IsNullOrEmpty(result.Model) ? "OK" : result.Model)}"
                    : $"Failed: {result.Error}";
            }
            catch (Exception ex)
            {
                IsConnected = false;
                ConnectionStatusText = "Failed: " + ex.Message;
            }
            finally
            {
                IsConnecting = false;
            }
        }

        public void NavigateToConnectionProfiles() => App.Navigation.NavigateToConnectionProfiles();
        public void NavigateToTextGen()            => App.Navigation.NavigateToTextGen();
        public void NavigateToOaiPreset()          => App.Navigation.NavigateToOaiPreset();
        public void NavigateToFormatting()         => App.Navigation.NavigateToFormatting();
        public void NavigateToPersona()            => App.Navigation.NavigateToPersona();
        public void NavigateToWorldInfo()          => App.Navigation.NavigateToWorldInfo();
        public void NavigateToExtensions()         => App.Navigation.NavigateToExtensions();
    }
}
