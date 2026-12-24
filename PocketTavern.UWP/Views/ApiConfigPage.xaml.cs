using System;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using PocketTavern.UWP.Models;
using PocketTavern.UWP.ViewModels;

namespace PocketTavern.UWP.Views
{
    public sealed partial class ApiConfigPage : Page
    {
        private readonly SettingsViewModel _vm = new SettingsViewModel();
        private bool _apiKeyVisible = false;
        private bool _suppressModelComboChanged = false;
        private bool _populating = false;
        // The chat completions URL last derived from the Custom URL box. While the box below it
        // still shows this value the user has not overridden it, so it keeps following.
        private string _lastDefaultChatUrl = "";

        private static readonly string[] TextGenTypeValues =
        {
            "koboldcpp", "llamacpp", "ooba", "vllm", "aphrodite", "tabby",
            "ollama", "togetherai", "infermaticai", "openrouter",
            "featherless", "mancer", "dreamgen", "huggingface", "generic"
        };

        private static readonly string[] ProviderValues =
        {
            "openai", "claude", "openrouter", "nanogpt", "deepseek", "mistralai",
            "cohere", "perplexity", "groq", "makersuite", "vertexai", "ai21",
            "xai", "fireworks", "moonshot", "aimlapi", "pollinations", "chutes",
            "electronhub", "siliconflow", "zai", "azure_openai", "custom"
        };

        public ApiConfigPage()
        {
            this.InitializeComponent();
            foreach (var region in ApiConfiguration.VertexRegions)
                VertexRegionCombo.Items.Add(region);
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            try
            {
                _vm.Load();
                PopulateControls();
                await FetchAndDisplayModelsAsync();
            }
            catch (Exception ex)
            {
                ConnectionStatusLabel.Text = "Could not load the configuration: " + ex.Message;
            }
        }

        private void PopulateControls()
        {
            _populating = true;
            try
            {
                MainApiCombo.SelectedIndex = _vm.MainApi == "openai" ? 1 : 0;

                TextGenTypeCombo.SelectedIndex = IndexOf(TextGenTypeValues, _vm.TextGenType);
                ApiServerBox.Text = _vm.ApiServer ?? "";
                LocalModelBox.Text = _vm.CurrentModel ?? "";

                ProviderCombo.SelectedIndex = IndexOf(ProviderValues, _vm.ChatCompletionSource);
                CustomUrlBox.Text = _vm.CustomUrl ?? "";
                _lastDefaultChatUrl = DefaultChatUrlFor(CustomUrlBox.Text);
                CustomChatUrlBox.Text = string.IsNullOrWhiteSpace(_vm.CustomChatCompletionsUrl)
                    ? _lastDefaultChatUrl
                    : _vm.CustomChatCompletionsUrl;
                ModelBox.Text = _vm.CurrentModel ?? "";

                ShowThoughtsToggle.IsOn = _vm.ShowThoughts;

                VertexProjectBox.Text = _vm.VertexProjectId ?? "";
                VertexRegionBox.Text = _vm.VertexRegion ?? "";
                RefreshVertexKeyPanel();

                ApiKeyBox.Password = _vm.ApiKey ?? "";
                ApiKeyBoxVisible.Text = _vm.ApiKey ?? "";
            }
            finally
            {
                _populating = false;
            }
            ApplySectionVisibility();
        }

        private string SelectedMainApi =>
            MainApiCombo.SelectedIndex == 1 ? "openai" : "textgenerationwebui";

        private string SelectedProvider
        {
            get
            {
                int idx = ProviderCombo.SelectedIndex;
                return (idx >= 0 && idx < ProviderValues.Length) ? ProviderValues[idx] : "openai";
            }
        }

        /// <summary>Endpoint the Custom provider would call for a given Custom URL ("" when no URL is set).</summary>
        private static string DefaultChatUrlFor(string customUrl)
        {
            if (string.IsNullOrWhiteSpace(customUrl)) return "";
            return new ApiConfiguration
            {
                MainApi = "openai",
                ChatCompletionSource = "custom",
                CustomUrl = customUrl.Trim()
            }.DefaultChatCompletionsUrl;
        }

        private async System.Threading.Tasks.Task FetchAndDisplayModelsAsync()
        {
            SetModelsLoading(true);
            try
            {
                ReadControlsToVm();
                await _vm.FetchModelsAsync();
            }
            catch (Exception ex)
            {
                ConnectionStatusLabel.Text = "Could not fetch models: " + ex.Message;
            }
            finally
            {
                SetModelsLoading(false);
            }

            _suppressModelComboChanged = true;

            bool isLocal = _vm.MainApi != "openai";
            var models = _vm.AvailableModels;

            if (models.Count > 0)
            {
                var current = _vm.CurrentModel ?? "";

                if (isLocal)
                {
                    LocalModelCombo.Items.Clear();
                    foreach (var m in models) LocalModelCombo.Items.Add(m.Id);
                    LocalModelCombo.SelectedItem = current;
                    if (LocalModelCombo.SelectedIndex < 0 && LocalModelCombo.Items.Count > 0)
                        LocalModelCombo.SelectedIndex = 0;
                    LocalModelCombo.Visibility = Visibility.Visible;
                    LocalModelBox.Visibility = Visibility.Collapsed;
                    LocalModelCountLabel.Text = $"{models.Count} model{(models.Count == 1 ? "" : "s")} available";
                    LocalModelCountLabel.Visibility = Visibility.Visible;
                }
                else
                {
                    ModelCombo.Items.Clear();
                    foreach (var m in models) ModelCombo.Items.Add(m.Id);
                    ModelCombo.SelectedItem = current;
                    if (ModelCombo.SelectedIndex < 0 && ModelCombo.Items.Count > 0)
                        ModelCombo.SelectedIndex = 0;
                    ModelCombo.Visibility = Visibility.Visible;
                    ModelBox.Visibility = Visibility.Collapsed;
                    ModelCountLabel.Text = $"{models.Count} model{(models.Count == 1 ? "" : "s")} available";
                    ModelCountLabel.Visibility = Visibility.Visible;
                }
            }
            else
            {
                ShowModelTextFields();
            }

            _suppressModelComboChanged = false;
        }

        /// <summary>No model list — show the free-text model fields.</summary>
        private void ShowModelTextFields()
        {
            ModelCombo.Visibility      = Visibility.Collapsed;
            ModelBox.Visibility        = Visibility.Visible;
            ModelCountLabel.Visibility = Visibility.Collapsed;

            LocalModelCombo.Visibility      = Visibility.Collapsed;
            LocalModelBox.Visibility        = Visibility.Visible;
            LocalModelCountLabel.Visibility = Visibility.Collapsed;
        }

        private void SetModelsLoading(bool loading)
        {
            ModelsLoadingRing.IsActive      = loading;
            LocalModelsLoadingRing.IsActive = loading;
            RefreshIcon.Visibility      = loading ? Visibility.Collapsed : Visibility.Visible;
            LocalRefreshIcon.Visibility = loading ? Visibility.Collapsed : Visibility.Visible;
            RefreshModelsButton.IsEnabled      = !loading;
            LocalRefreshButton.IsEnabled       = !loading;
        }

        private void OnMainApiChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_populating) return;
            DropModelList();
            ApplySectionVisibility();
        }

        private void OnProviderChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_populating) return;
            // The model list belongs to the provider that was selected before
            DropModelList();
            ApplySectionVisibility();
        }

        /// <summary>Forget the fetched models (they belong to the previous backend) and show the text fields.</summary>
        private void DropModelList()
        {
            // A model picked from the old list stays in the text field as a starting point
            if (ModelCombo.Visibility == Visibility.Visible && ModelCombo.SelectedItem is string cloudModel)
                ModelBox.Text = cloudModel;
            if (LocalModelCombo.Visibility == Visibility.Visible && LocalModelCombo.SelectedItem is string localModel)
                LocalModelBox.Text = localModel;

            _suppressModelComboChanged = true;
            ModelCombo.Items.Clear();
            LocalModelCombo.Items.Clear();
            _suppressModelComboChanged = false;
            ShowModelTextFields();
        }

        /// <summary>
        /// Shows the sections that apply to the selected API and provider: the Custom URL fields
        /// only for Custom, Show Reasoning only for chat completion, and the service account
        /// section in place of the API key for Vertex AI.
        /// </summary>
        private void ApplySectionVisibility()
        {
            bool isChat = SelectedMainApi == "openai";
            string provider = SelectedProvider;
            bool isVertex = isChat && provider == "vertexai";

            TextGenSection.Visibility = isChat ? Visibility.Collapsed : Visibility.Visible;
            ChatSection.Visibility    = isChat ? Visibility.Visible   : Visibility.Collapsed;
            CustomUrlRow.Visibility   = provider == "custom" ? Visibility.Visible : Visibility.Collapsed;

            ShowThoughtsSection.Visibility = isChat ? Visibility.Visible : Visibility.Collapsed;
            VertexSection.Visibility  = isVertex ? Visibility.Visible   : Visibility.Collapsed;
            ApiKeySection.Visibility  = isVertex ? Visibility.Collapsed : Visibility.Visible;
        }

        private void OnCustomUrlTextChanged(object sender, TextChangedEventArgs e)
        {
            if (_populating) return;
            var newDefault = DefaultChatUrlFor(CustomUrlBox.Text);
            var shown = CustomChatUrlBox.Text.Trim();
            // Follow the Custom URL until the user types an endpoint of their own
            if (shown.Length == 0 || shown.TrimEnd('/') == _lastDefaultChatUrl.TrimEnd('/'))
                CustomChatUrlBox.Text = newDefault;
            _lastDefaultChatUrl = newDefault;
        }

        private void OnModelComboChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressModelComboChanged) return;
            if (ModelCombo.SelectedItem is string selected)
            {
                ModelBox.Text = selected;
                _vm.CurrentModel = selected;
            }
        }

        private void OnLocalModelComboChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressModelComboChanged) return;
            if (LocalModelCombo.SelectedItem is string selected)
            {
                LocalModelBox.Text = selected;
                _vm.CurrentModel = selected;
            }
        }

        private async void OnRefreshModelsClick(object sender, RoutedEventArgs e)
        {
            try
            {
                await FetchAndDisplayModelsAsync();
                if (_vm.AvailableModels.Count == 0)
                    ConnectionStatusLabel.Text = "No models found — check URL, API key, and Debug Log";
                else if (ConnectionStatusLabel.Text.StartsWith("No models found", StringComparison.Ordinal))
                    ConnectionStatusLabel.Text = "";
            }
            catch (Exception ex)
            {
                ConnectionStatusLabel.Text = "Could not fetch models: " + ex.Message;
            }
        }

        private void OnToggleApiKeyVisibility(object sender, RoutedEventArgs e)
        {
            _apiKeyVisible = !_apiKeyVisible;
            if (_apiKeyVisible)
            {
                ApiKeyBoxVisible.Text = ApiKeyBox.Password;
                ApiKeyBox.Visibility = Visibility.Collapsed;
                ApiKeyBoxVisible.Visibility = Visibility.Visible;
                EyeIcon.Text = "\uED1A";
            }
            else
            {
                ApiKeyBox.Password = ApiKeyBoxVisible.Text;
                ApiKeyBoxVisible.Visibility = Visibility.Collapsed;
                ApiKeyBox.Visibility = Visibility.Visible;
                EyeIcon.Text = "\uE7B3";
            }
        }

        // ── Vertex AI service account ────────────────────────────────────────────

        private void RefreshVertexKeyPanel()
        {
            var email = _vm.LoadedServiceAccountEmail;
            bool loaded = email != null;
            VertexEmailLabel.Text = email ?? "";
            VertexLoadedPanel.Visibility = loaded ? Visibility.Visible : Visibility.Collapsed;
            VertexEmptyPanel.Visibility  = loaded ? Visibility.Collapsed : Visibility.Visible;
        }

        private void ShowVertexError(string message)
        {
            VertexErrorLabel.Text = message ?? "";
            VertexErrorLabel.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void ApplyVertexKey(string json)
        {
            // Keep a project ID the user already typed if the key file has none
            _vm.VertexProjectId = VertexProjectBox.Text;
            var error = _vm.SetVertexServiceAccountJson(json);
            ShowVertexError(error);
            if (error != null) return;
            VertexProjectBox.Text = _vm.VertexProjectId ?? "";
            RefreshVertexKeyPanel();
        }

        private async void OnLoadVertexKeyFileClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var picker = new Windows.Storage.Pickers.FileOpenPicker
                {
                    ViewMode = Windows.Storage.Pickers.PickerViewMode.List,
                    SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Downloads
                };
                // Key files are .json, but a download may lose the extension — accept anything
                // rather than hiding the file the user is looking straight at.
                picker.FileTypeFilter.Add(".json");
                picker.FileTypeFilter.Add("*");

                var file = await picker.PickSingleFileAsync();
                if (file == null) return;

                var props = await file.GetBasicPropertiesAsync();
                if (props.Size > 1024 * 1024)
                {
                    ShowVertexError("That file is too large to be a service account key.");
                    return;
                }
                var text = await FileIO.ReadTextAsync(file);
                ApplyVertexKey(text);
            }
            catch (Exception ex)
            {
                ShowVertexError("Could not read the file: " + ex.Message);
            }
        }

        private async void OnPasteVertexKeyClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var jsonBox = new TextBox
                {
                    AcceptsReturn = true,
                    TextWrapping = TextWrapping.Wrap,
                    Height = 180,
                    IsSpellCheckEnabled = false,
                    PlaceholderText = "{ \"type\": \"service_account\", ... }"
                };
                ScrollViewer.SetVerticalScrollBarVisibility(jsonBox, ScrollBarVisibility.Auto);

                var dialog = new ContentDialog
                {
                    Title = "Service Account JSON",
                    Content = jsonBox,
                    PrimaryButtonText = "Use Key",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary,
                    RequestedTheme = ElementTheme.Dark
                };
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
                ApplyVertexKey(jsonBox.Text);
            }
            catch (Exception ex)
            {
                ShowVertexError("Could not use the key: " + ex.Message);
            }
        }

        private void OnRemoveVertexKeyClick(object sender, RoutedEventArgs e)
        {
            _vm.ClearVertexServiceAccount();
            VertexProjectBox.Text = "";
            ShowVertexError(null);
            RefreshVertexKeyPanel();
        }

        private void OnVertexRegionPicked(object sender, SelectionChangedEventArgs e)
        {
            if (VertexRegionCombo.SelectedItem is string region)
                VertexRegionBox.Text = region;
        }

        // ── Read / save ──────────────────────────────────────────────────────────

        private void ReadControlsToVm()
        {
            _vm.MainApi = SelectedMainApi;

            int tgIdx = TextGenTypeCombo.SelectedIndex;
            _vm.TextGenType = (tgIdx >= 0 && tgIdx < TextGenTypeValues.Length)
                ? TextGenTypeValues[tgIdx] : "koboldcpp";

            _vm.ApiServer = ApiServerBox.Text.Trim();
            _vm.ChatCompletionSource = SelectedProvider;

            _vm.CustomUrl = CustomUrlBox.Text.Trim();
            _vm.CustomChatCompletionsUrl = CustomChatUrlBox.Text.Trim();
            _vm.ApiKey = (_apiKeyVisible ? ApiKeyBoxVisible.Text : ApiKeyBox.Password).Trim();
            _vm.ShowThoughts = ShowThoughtsToggle.IsOn;

            _vm.VertexProjectId = VertexProjectBox.Text;
            _vm.VertexRegion = VertexRegionBox.Text;

            // Pick model from whichever control is visible
            if (_vm.MainApi == "openai")
                _vm.CurrentModel = ModelCombo.Visibility == Visibility.Visible
                    ? (ModelCombo.SelectedItem as string ?? ModelBox.Text.Trim())
                    : ModelBox.Text.Trim();
            else
                _vm.CurrentModel = LocalModelCombo.Visibility == Visibility.Visible
                    ? (LocalModelCombo.SelectedItem as string ?? LocalModelBox.Text.Trim())
                    : LocalModelBox.Text.Trim();
        }

        private void OnSaveClick(object sender, RoutedEventArgs e)
        {
            try
            {
                ReadControlsToVm();
                _vm.Save();
                App.Navigation.GoBack();
            }
            catch (Exception ex)
            {
                ConnectionStatusLabel.Text = "Could not save: " + ex.Message;
            }
        }

        private async void OnTestConnectionClick(object sender, RoutedEventArgs e)
        {
            TestButton.IsEnabled = false;
            try
            {
                ReadControlsToVm();
                ConnectionStatusLabel.Text = "Testing...";
                await _vm.TestConnectionAsync();
                ConnectionStatusLabel.Text = _vm.ConnectionStatusText;
            }
            catch (Exception ex)
            {
                ConnectionStatusLabel.Text = "Failed: " + ex.Message;
            }
            finally
            {
                TestButton.IsEnabled = true;
            }
        }

        private void OnBackClick(object sender, RoutedEventArgs e)
            => App.Navigation.GoBack();

        private static int IndexOf(string[] arr, string value)
        {
            if (value == null) return 0;
            for (int i = 0; i < arr.Length; i++)
                if (arr[i] == value) return i;
            return 0;
        }
    }
}
