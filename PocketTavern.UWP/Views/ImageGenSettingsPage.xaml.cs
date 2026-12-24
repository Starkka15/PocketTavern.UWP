using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.UI;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using PocketTavern.UWP.Controls;
using PocketTavern.UWP.Models;
using PocketTavern.UWP.Services;
using PocketTavern.UWP.ViewModels;

namespace PocketTavern.UWP.Views
{
    /// <summary>
    /// Image generation settings. Sections are shown per the selected backend's capability
    /// flags, the same way the Android screen does it.
    /// </summary>
    public sealed partial class ImageGenSettingsPage : Page
    {
        private readonly ImageGenSettingsViewModel _vm = new ImageGenSettingsViewModel();
        private bool _suppress;
        private bool _built;

        // The backend whose API key is currently in the key box.
        private ImageGenBackendType _shownBackend = ImageGenBackendType.SdWebui;

        private static readonly ImageGenBackendType[] BackendOrder =
        {
            ImageGenBackendType.SdWebui,
            ImageGenBackendType.ComfyUI,
            ImageGenBackendType.Dalle,
            ImageGenBackendType.Stability,
            ImageGenBackendType.Pollinations,
            ImageGenBackendType.HuggingFace,
            ImageGenBackendType.NanoGpt
        };

        private static readonly string[] DefaultSamplers =
            { "Euler", "Euler a", "DPM++ 2M Karras", "DPM++ SDE Karras", "DDIM", "UniPC" };

        private static readonly string[] DalleModels = { "dall-e-3", "dall-e-2" };

        private static readonly string[] PollinationsModels =
            { "flux", "flux-realism", "flux-anime", "flux-3d", "flux-cablyai", "turbo" };

        private sealed class ResolutionPreset
        {
            public string Label;
            public int W;
            public int H;
        }

        private static readonly ResolutionPreset[] ResolutionPresets =
        {
            new ResolutionPreset { Label = "Portrait (512x768)", W = 512, H = 768 },
            new ResolutionPreset { Label = "Landscape (768x512)", W = 768, H = 512 },
            new ResolutionPreset { Label = "Square (512x512)", W = 512, H = 512 },
            new ResolutionPreset { Label = "HD Portrait (768x1024)", W = 768, H = 1024 },
            new ResolutionPreset { Label = "HD Landscape (1024x768)", W = 1024, H = 768 },
            new ResolutionPreset { Label = "HD Square (1024x1024)", W = 1024, H = 1024 }
        };

        private SolidColorBrush _accent;
        private SolidColorBrush _textPri;
        private SolidColorBrush _textSec;
        private readonly SolidColorBrush _errorBrush = new SolidColorBrush(Color.FromArgb(255, 224, 85, 85));
        private readonly SolidColorBrush _transparent = new SolidColorBrush(Colors.Transparent);

        private ToggleSwitch _enabledToggle;
        private StackPanel _settingsBody;
        private ComboBox _backendCombo;

        // Connection
        private SpacedPanel _sdUrlRow;
        private TextBox _sdUrlBox;
        private SpacedPanel _comfyUrlRow;
        private TextBox _comfyUrlBox;
        private SpacedPanel _apiKeyRow;
        private TextBlock _apiKeyLabel;
        private PasswordBox _apiKeyBox;
        private SpacedPanel _dalleModelRow;
        private ComboBox _dalleModelCombo;
        private SpacedPanel _hfModelRow;
        private TextBox _hfModelBox;
        private TextBlock _pollinationsHint;
        private SpacedPanel _pollinationsModelRow;
        private ComboBox _pollinationsModelCombo;
        private SpacedPanel _nanoModelRow;
        private ComboBox _nanoGptModelCombo;
        private Button _nanoLoadModelsBtn;
        private Button _testBtn;
        private Button _fetchOptionsBtn;
        private TextBlock _testResultLabel;

        // Generation options
        private TextBlock _genOptionsLabel;
        private Border _genOptionsCard;
        private SpacedPanel _samplerSection;
        private ComboBox _samplerCombo;
        private SpacedPanel _sdModelSection;
        private ComboBox _sdModelCombo;

        // Parameters
        private TextBlock _paramLabel;
        private Border _paramCard;
        private SpacedPanel _stepsSection;
        private Slider _stepsSlider;
        private TextBlock _stepsLabel;
        private SpacedPanel _cfgSection;
        private Slider _cfgSlider;
        private TextBlock _cfgLabel;
        private SpacedPanel _seedSection;
        private TextBox _seedBox;

        // Resolution
        private TextBlock _resLabel;
        private Border _resCard;
        private TextBlock _resolutionLabel;
        private readonly List<Button> _resButtons = new List<Button>();

        // Negative prompt
        private TextBlock _negLabel;
        private Border _negCard;
        private TextBox _negativePromptBox;

        // Advanced
        private TextBlock _advLabel;
        private Border _advCard;
        private Slider _clipSkipSlider;
        private TextBlock _clipSkipLabel;

        public ImageGenSettingsPage() { this.InitializeComponent(); }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _vm.Load();
            BuildContent();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            // Hardware back does not always fire LostFocus on the focused box first.
            try { CommitFields(); } catch { }
        }

        private void OnBackClick(object sender, RoutedEventArgs e)
        {
            CommitFields();
            App.Navigation.GoBack();
        }

        private void OnSaveClick(object sender, RoutedEventArgs e)
        {
            CommitFields();
            App.Navigation.GoBack();
        }

        // ── Content builder ───────────────────────────────────────────────────

        private void BuildContent()
        {
            _built = false;
            ContentPanel.Children.Clear();
            _resButtons.Clear();

            _accent  = (SolidColorBrush)Application.Current.Resources["AccentPrimaryBrush"];
            _textPri = (SolidColorBrush)Application.Current.Resources["TextPrimaryBrush"];
            _textSec = (SolidColorBrush)Application.Current.Resources["TextSecondaryBrush"];
            var cardBg = (SolidColorBrush)Application.Current.Resources["BackgroundCardBrush"];

            var cfg = _vm.Config;
            _shownBackend = cfg.ActiveBackendType;

            // ── ENABLED TOGGLE ────────────────────────────────────────────────
            var enabledCard = new Border
            {
                Margin = new Thickness(12, 4, 12, 8),
                Padding = new Thickness(16, 12, 16, 12),
                CornerRadius = new CornerRadius(10),
                Background = cardBg
            };
            var enabledRow = new Grid();
            enabledRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            enabledRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var enabledInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            enabledInfo.Children.Add(new TextBlock { Text = "Enable Image Generation", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = _textPri, TextWrapping = TextWrapping.Wrap });
            enabledInfo.Children.Add(new TextBlock { Text = "Generate images from chat messages", FontSize = 12, Foreground = _textSec, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap });
            enabledRow.Children.Add(enabledInfo);
            _enabledToggle = new ToggleSwitch { IsOn = cfg.Enabled, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, -8, 0) };
            _enabledToggle.Toggled += (s, ev) =>
            {
                cfg.Enabled = _enabledToggle.IsOn;
                _vm.Save();
                if (_settingsBody != null)
                    _settingsBody.Visibility = _enabledToggle.IsOn ? Visibility.Visible : Visibility.Collapsed;
            };
            Grid.SetColumn(_enabledToggle, 1);
            enabledRow.Children.Add(_enabledToggle);
            enabledCard.Child = enabledRow;
            ContentPanel.Children.Add(enabledCard);

            // All settings below are hidden when disabled
            _settingsBody = new StackPanel();
            _settingsBody.Visibility = cfg.Enabled ? Visibility.Visible : Visibility.Collapsed;
            ContentPanel.Children.Add(_settingsBody);

            // ── BACKEND ──────────────────────────────────────────────────────
            _settingsBody.Children.Add(MakeSectionLabel("BACKEND"));
            var backendStack = new SpacedPanel { Spacing = 6 };
            _backendCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var b in BackendOrder)
                _backendCombo.Items.Add(b.DisplayName());
            int backendIdx = Array.IndexOf(BackendOrder, cfg.ActiveBackendType);
            _backendCombo.SelectedIndex = backendIdx >= 0 ? backendIdx : 0;
            _backendCombo.SelectionChanged += OnBackendChanged;
            backendStack.Children.Add(_backendCombo);
            _settingsBody.Children.Add(MakeCardWith(backendStack, cardBg));

            // ── CONNECTION ────────────────────────────────────────────────────
            _settingsBody.Children.Add(MakeSectionLabel("CONNECTION"));
            var conn = new SpacedPanel { Spacing = 8 };

            _sdUrlBox = MakeTextBox("http://192.168.1.100:7860", cfg.SdWebuiUrl);
            _sdUrlBox.InputScope = MakeUrlScope();
            _sdUrlBox.LostFocus += (s, ev) => { cfg.SdWebuiUrl = _sdUrlBox.Text.Trim(); _vm.Save(); };
            _sdUrlRow = MakeLabeledControl("SD WebUI / Forge URL", _sdUrlBox);
            conn.Children.Add(_sdUrlRow);

            _comfyUrlBox = MakeTextBox("http://192.168.1.100:8188", cfg.ComfyuiUrl);
            _comfyUrlBox.InputScope = MakeUrlScope();
            _comfyUrlBox.LostFocus += (s, ev) => { cfg.ComfyuiUrl = _comfyUrlBox.Text.Trim(); _vm.Save(); };
            _comfyUrlRow = MakeLabeledControl("ComfyUI URL", _comfyUrlBox);
            conn.Children.Add(_comfyUrlRow);

            // API key (label and placeholder follow the backend)
            _apiKeyLabel = new TextBlock { Text = "API Key", FontSize = 12, Foreground = _textSec };
            _apiKeyBox = new PasswordBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            _apiKeyBox.LostFocus += OnApiKeyLostFocus;
            _apiKeyRow = new SpacedPanel { Spacing = 4 };
            _apiKeyRow.Children.Add(_apiKeyLabel);
            _apiKeyRow.Children.Add(_apiKeyBox);
            conn.Children.Add(_apiKeyRow);

            // DALL-E model
            _dalleModelCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            FillCombo(_dalleModelCombo, DalleModels, string.IsNullOrWhiteSpace(cfg.DalleModel) ? "dall-e-3" : cfg.DalleModel);
            _dalleModelCombo.SelectionChanged += (s, ev) =>
            {
                if (!_suppress && _dalleModelCombo.SelectedItem is string m) { cfg.DalleModel = m; _vm.Save(); }
            };
            _dalleModelRow = MakeLabeledControl("Model", _dalleModelCombo);
            conn.Children.Add(_dalleModelRow);

            // HuggingFace model ID
            _hfModelBox = MakeTextBox("stabilityai/stable-diffusion-xl-base-1.0", cfg.HuggingfaceModel);
            _hfModelBox.LostFocus += (s, ev) => { cfg.HuggingfaceModel = _hfModelBox.Text.Trim(); _vm.Save(); };
            _hfModelRow = MakeLabeledControl("Model ID", _hfModelBox);
            conn.Children.Add(_hfModelRow);

            // Pollinations hint + model
            _pollinationsHint = new TextBlock
            {
                Text = "Get a key at pollinations.ai \u2014 required for image generation.",
                FontSize = 12,
                Foreground = _textSec,
                TextWrapping = TextWrapping.Wrap
            };
            conn.Children.Add(_pollinationsHint);

            _pollinationsModelCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            FillCombo(_pollinationsModelCombo, PollinationsModels, string.IsNullOrWhiteSpace(cfg.PollinationsModel) ? "flux" : cfg.PollinationsModel);
            _pollinationsModelCombo.SelectionChanged += (s, ev) =>
            {
                if (!_suppress && _pollinationsModelCombo.SelectedItem is string m) { cfg.PollinationsModel = m; _vm.Save(); }
            };
            _pollinationsModelRow = MakeLabeledControl("Model", _pollinationsModelCombo);
            conn.Children.Add(_pollinationsModelRow);

            // nano-gpt model: the list comes from the API, so it needs the key first
            _nanoGptModelCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            FillCombo(_nanoGptModelCombo, new string[0], string.IsNullOrWhiteSpace(cfg.NanoGptModel) ? "chroma" : cfg.NanoGptModel);
            _nanoGptModelCombo.SelectionChanged += (s, ev) =>
            {
                if (!_suppress && _nanoGptModelCombo.SelectedItem is string m) { cfg.NanoGptModel = m; _vm.Save(); }
            };
            _nanoLoadModelsBtn = new Button { Content = "Load Models", HorizontalAlignment = HorizontalAlignment.Stretch };
            _nanoLoadModelsBtn.Click += OnLoadNanoModelsClick;
            _nanoModelRow = MakeLabeledControl("Model", _nanoGptModelCombo);
            _nanoModelRow.Children.Add(_nanoLoadModelsBtn);
            conn.Children.Add(_nanoModelRow);

            // Test Connection / Fetch Options
            var testRow = new Grid { Margin = new Thickness(0, 4, 0, 0) };
            testRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            testRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            testRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _testBtn = new Button { Content = "Test Connection", HorizontalAlignment = HorizontalAlignment.Stretch };
            _testBtn.Click += OnTestConnectionClick;
            _fetchOptionsBtn = new Button { Content = "Fetch Options", HorizontalAlignment = HorizontalAlignment.Stretch };
            _fetchOptionsBtn.Click += OnFetchOptionsClick;
            Grid.SetColumn(_fetchOptionsBtn, 2);
            testRow.Children.Add(_testBtn);
            testRow.Children.Add(_fetchOptionsBtn);
            conn.Children.Add(testRow);

            _testResultLabel = new TextBlock
            {
                FontSize = 12,
                Foreground = _textSec,
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed
            };
            conn.Children.Add(_testResultLabel);

            _settingsBody.Children.Add(MakeCardWith(conn, cardBg));

            // ── GENERATION OPTIONS (sampler / checkpoint) ─────────────────────
            _genOptionsLabel = MakeSectionLabel("GENERATION OPTIONS");
            _settingsBody.Children.Add(_genOptionsLabel);
            var genStack = new SpacedPanel { Spacing = 8 };

            _samplerCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            FillCombo(_samplerCombo, DefaultSamplers, string.IsNullOrWhiteSpace(cfg.Sampler) ? "Euler" : cfg.Sampler);
            _samplerCombo.SelectionChanged += (s, ev) =>
            {
                if (!_suppress && _samplerCombo.SelectedItem is string sm) { cfg.Sampler = sm; _vm.Save(); }
            };
            _samplerSection = MakeLabeledControl("Sampler", _samplerCombo);
            genStack.Children.Add(_samplerSection);

            _sdModelCombo = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                PlaceholderText = "Default (tap Fetch Options to list)"
            };
            FillCombo(_sdModelCombo, new string[0], cfg.SdModel);
            _sdModelCombo.SelectionChanged += OnSdModelChanged;
            _sdModelSection = MakeLabeledControl("Model", _sdModelCombo);
            genStack.Children.Add(_sdModelSection);

            _genOptionsCard = MakeCardWith(genStack, cardBg);
            _settingsBody.Children.Add(_genOptionsCard);

            // ── PARAMETERS ────────────────────────────────────────────────────
            _paramLabel = MakeSectionLabel("PARAMETERS");
            _settingsBody.Children.Add(_paramLabel);
            var paramStack = new SpacedPanel { Spacing = 8 };

            // Steps
            _stepsSection = new SpacedPanel { Spacing = 2 };
            _stepsLabel = new TextBlock { Foreground = _textSec, FontSize = 12 };
            _stepsSlider = new Slider
            {
                Minimum = 1, Maximum = 150,
                StepFrequency = 1,
                Value = Clamp(cfg.Steps, 1, 150),
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            UpdateStepsLabel();
            _stepsSlider.ValueChanged += (s, ev) =>
            {
                if (_suppress) return;
                cfg.Steps = (int)_stepsSlider.Value;
                UpdateStepsLabel();
                _vm.Save();
            };
            _stepsSection.Children.Add(_stepsLabel);
            _stepsSection.Children.Add(_stepsSlider);
            paramStack.Children.Add(_stepsSection);

            // CFG Scale
            _cfgSection = new SpacedPanel { Spacing = 2 };
            _cfgLabel = new TextBlock { Foreground = _textSec, FontSize = 12 };
            _cfgSlider = new Slider
            {
                Minimum = 1, Maximum = 30,
                StepFrequency = 0.1,
                Value = Clamp(cfg.CfgScale, 1, 30),
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            UpdateCfgLabel();
            _cfgSlider.ValueChanged += (s, ev) =>
            {
                if (_suppress) return;
                cfg.CfgScale = (float)Math.Round(_cfgSlider.Value, 1);
                UpdateCfgLabel();
                _vm.Save();
            };
            _cfgSection.Children.Add(_cfgLabel);
            _cfgSection.Children.Add(_cfgSlider);
            paramStack.Children.Add(_cfgSection);

            // Seed (empty = -1 = random)
            _seedBox = MakeTextBox("-1", cfg.Seed == -1 ? "" : cfg.Seed.ToString(CultureInfo.InvariantCulture));
            _seedBox.InputScope = MakeNumberScope();
            _seedBox.LostFocus += (s, ev) => { cfg.Seed = ParseSeed(_seedBox.Text); _vm.Save(); };
            _seedSection = MakeLabeledControl("Seed (-1 = random)", _seedBox);
            paramStack.Children.Add(_seedSection);

            _paramCard = MakeCardWith(paramStack, cardBg);
            _settingsBody.Children.Add(_paramCard);

            // ── RESOLUTION ────────────────────────────────────────────────────
            _resLabel = MakeSectionLabel("RESOLUTION");
            _settingsBody.Children.Add(_resLabel);
            var resStack = new SpacedPanel { Spacing = 8 };

            _resolutionLabel = new TextBlock { Foreground = _textSec, FontSize = 12 };
            resStack.Children.Add(_resolutionLabel);

            // Two columns so the labels fit a phone-width card.
            var resGrid = new Grid();
            resGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            resGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            resGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int resRows = (ResolutionPresets.Length + 1) / 2;
            for (int r = 0; r < resRows; r++)
                resGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            for (int i = 0; i < ResolutionPresets.Length; i++)
            {
                var preset = ResolutionPresets[i];
                var btn = new Button
                {
                    Content = new TextBlock
                    {
                        Text = preset.Label,
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                        TextAlignment = TextAlignment.Center
                    },
                    Tag = preset,
                    Padding = new Thickness(6, 6, 6, 6),
                    Margin = new Thickness(0, 0, 0, 6),
                    BorderThickness = new Thickness(2),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center
                };
                btn.Click += (s, ev) =>
                {
                    cfg.Width = preset.W;
                    cfg.Height = preset.H;
                    UpdateResolutionUi();
                    _vm.Save();
                };
                Grid.SetRow(btn, i / 2);
                Grid.SetColumn(btn, (i % 2) * 2);
                resGrid.Children.Add(btn);
                _resButtons.Add(btn);
            }
            resStack.Children.Add(resGrid);
            _resCard = MakeCardWith(resStack, cardBg);
            _settingsBody.Children.Add(_resCard);

            // ── NEGATIVE PROMPT ───────────────────────────────────────────────
            _negLabel = MakeSectionLabel("NEGATIVE PROMPT");
            _settingsBody.Children.Add(_negLabel);
            var negStack = new SpacedPanel { Spacing = 4 };
            _negativePromptBox = new TextBox
            {
                PlaceholderText = "Negative prompt",
                Text = cfg.NegativePrompt ?? "",
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MinHeight = 80,
                MaxHeight = 140,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Style = (Style)Application.Current.Resources["DarkTextBoxStyle"]
            };
            _negativePromptBox.LostFocus += (s, ev) => { cfg.NegativePrompt = _negativePromptBox.Text; _vm.Save(); };
            negStack.Children.Add(_negativePromptBox);
            _negCard = MakeCardWith(negStack, cardBg);
            _settingsBody.Children.Add(_negCard);

            // ── ADVANCED (CLIP skip) ──────────────────────────────────────────
            _advLabel = MakeSectionLabel("ADVANCED");
            _settingsBody.Children.Add(_advLabel);
            var advStack = new SpacedPanel { Spacing = 2 };
            _clipSkipLabel = new TextBlock { Foreground = _textSec, FontSize = 12 };
            _clipSkipSlider = new Slider
            {
                Minimum = 1, Maximum = 12,
                StepFrequency = 1,
                Value = Clamp(cfg.ClipSkip, 1, 12),
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            UpdateClipSkipLabel();
            _clipSkipSlider.ValueChanged += (s, ev) =>
            {
                if (_suppress) return;
                cfg.ClipSkip = (int)_clipSkipSlider.Value;
                UpdateClipSkipLabel();
                _vm.Save();
            };
            advStack.Children.Add(_clipSkipLabel);
            advStack.Children.Add(_clipSkipSlider);
            _advCard = MakeCardWith(advStack, cardBg);
            _settingsBody.Children.Add(_advCard);

            // ── TEST GENERATION ───────────────────────────────────────────────
            _settingsBody.Children.Add(MakeSectionLabel("TEST GENERATION"));
            var testGenStack = new SpacedPanel { Spacing = 6 };

            var testGenBtn = new Button
            {
                Content = "Generate Test Image",
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            var testGenRing = new ProgressRing
            {
                Width = 32, Height = 32,
                Foreground = _accent,
                HorizontalAlignment = HorizontalAlignment.Center,
                Visibility = Visibility.Collapsed,
                IsActive = false
            };
            var testGenStatusLabel = new TextBlock
            {
                FontSize = 12,
                Foreground = _textSec,
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed
            };
            var testGenImage = new Image
            {
                Height = 200,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 0),
                Visibility = Visibility.Collapsed
            };

            testGenBtn.Click += async (s, ev) =>
            {
                testGenBtn.IsEnabled = false;
                testGenRing.IsActive = true;
                testGenRing.Visibility = Visibility.Visible;
                testGenImage.Visibility = Visibility.Collapsed;
                testGenStatusLabel.Visibility = Visibility.Collapsed;
                try
                {
                    CommitFields();
                    var imgSvc = _vm.Service;
                    var genParams = imgSvc.BuildParams("a beautiful fantasy landscape, detailed, high quality");
                    string resultBase64 = null;
                    string errorMessage = null;
                    var prog = new SyncProgress<GenerationState>(state =>
                    {
                        if (state is GenerationState.Complete c) resultBase64 = c.ImageBase64;
                        else if (state is GenerationState.Error err) errorMessage = err.Message;
                    });
                    using (var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(120)))
                    {
                        await imgSvc.GenerateAsync(genParams, prog, cts.Token);
                        if (cts.IsCancellationRequested && resultBase64 == null && errorMessage == null)
                            errorMessage = "Timed out after 120 seconds.";
                    }
                    if (!string.IsNullOrEmpty(resultBase64))
                    {
                        var bytes = Convert.FromBase64String(resultBase64);
                        var bmp = new BitmapImage();
                        using (var ras = new Windows.Storage.Streams.InMemoryRandomAccessStream())
                        {
                            await ras.WriteAsync(bytes.AsBuffer());
                            ras.Seek(0);
                            await bmp.SetSourceAsync(ras);
                        }
                        testGenImage.Source = bmp;
                        testGenImage.Visibility = Visibility.Visible;
                        testGenStatusLabel.Text = "Success!";
                        testGenStatusLabel.Foreground = _accent;
                    }
                    else
                    {
                        testGenStatusLabel.Text = errorMessage ?? "No image returned \u2014 check backend settings.";
                        testGenStatusLabel.Foreground = _errorBrush;
                    }
                }
                catch (Exception ex)
                {
                    testGenStatusLabel.Text = "Error: " + ex.Message;
                    testGenStatusLabel.Foreground = _errorBrush;
                }
                testGenRing.IsActive = false;
                testGenRing.Visibility = Visibility.Collapsed;
                testGenStatusLabel.Visibility = Visibility.Visible;
                testGenBtn.IsEnabled = true;
            };

            testGenStack.Children.Add(testGenBtn);
            testGenStack.Children.Add(testGenRing);
            testGenStack.Children.Add(testGenStatusLabel);
            testGenStack.Children.Add(testGenImage);
            _settingsBody.Children.Add(MakeCardWith(testGenStack, cardBg));

            _built = true;
            UpdateResolutionUi();
            ApplyBackendVisibility();
        }

        // ── Backend change ─────────────────────────────────────────────────────

        private void OnBackendChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppress || !_built) return;
            int idx = _backendCombo.SelectedIndex;
            if (idx < 0 || idx >= BackendOrder.Length) return;

            // Keep whatever was typed for the backend we are leaving.
            CommitFields();

            _vm.SetBackend(BackendOrder[idx].ToKey());

            // Fetched lists belong to the previous backend.
            _suppress = true;
            try
            {
                FillCombo(_samplerCombo, DefaultSamplers, string.IsNullOrWhiteSpace(_vm.Config.Sampler) ? "Euler" : _vm.Config.Sampler);
                FillCombo(_sdModelCombo, new string[0], _vm.Config.SdModel);
            }
            finally { _suppress = false; }

            ApplyBackendVisibility();
        }

        private void ApplyBackendVisibility()
        {
            if (!_built) return;
            var type = _vm.ActiveBackendType;
            var caps = _vm.Capabilities;
            var cfg = _vm.Config;

            // Connection rows
            SetVis(_sdUrlRow, type == ImageGenBackendType.SdWebui);
            SetVis(_comfyUrlRow, type == ImageGenBackendType.ComfyUI);
            SetVis(_apiKeyRow, caps.RequiresApiKey);
            SetVis(_dalleModelRow, type == ImageGenBackendType.Dalle);
            SetVis(_hfModelRow, type == ImageGenBackendType.HuggingFace);
            SetVis(_pollinationsHint, type == ImageGenBackendType.Pollinations);
            SetVis(_pollinationsModelRow, type == ImageGenBackendType.Pollinations);
            SetVis(_nanoModelRow, type == ImageGenBackendType.NanoGpt);

            // API key box shows the key of the selected backend
            _shownBackend = type;
            _suppress = true;
            try
            {
                _apiKeyBox.Password = GetApiKey(cfg, type) ?? "";
                switch (type)
                {
                    case ImageGenBackendType.Dalle:
                        _apiKeyLabel.Text = "OpenAI API Key"; _apiKeyBox.PlaceholderText = "sk-..."; break;
                    case ImageGenBackendType.Stability:
                        _apiKeyLabel.Text = "Stability AI API Key"; _apiKeyBox.PlaceholderText = "sk-..."; break;
                    case ImageGenBackendType.HuggingFace:
                        _apiKeyLabel.Text = "HuggingFace API Key"; _apiKeyBox.PlaceholderText = "hf_..."; break;
                    case ImageGenBackendType.Pollinations:
                        _apiKeyLabel.Text = "Pollinations API Key"; _apiKeyBox.PlaceholderText = "pollen-..."; break;
                    case ImageGenBackendType.NanoGpt:
                        _apiKeyLabel.Text = "nano-gpt API Key"; _apiKeyBox.PlaceholderText = "sk-nano-..."; break;
                    default:
                        _apiKeyLabel.Text = "API Key"; _apiKeyBox.PlaceholderText = ""; break;
                }
            }
            finally { _suppress = false; }

            ShowTestResult(null, false);

            // Sampler / checkpoint. The checkpoint picker is SD WebUI only: it is the one
            // backend where the saved SD model is sent anywhere.
            bool showSdModel = caps.SupportsModels && type == ImageGenBackendType.SdWebui;
            SetVis(_samplerSection, caps.SupportsSamplers);
            SetVis(_sdModelSection, showSdModel);
            bool showGen = caps.SupportsSamplers || showSdModel;
            SetVis(_genOptionsLabel, showGen);
            SetVis(_genOptionsCard, showGen);

            // Steps / CFG / seed
            SetVis(_stepsSection, caps.SupportsSteps);
            SetVis(_cfgSection, caps.SupportsCfgScale);
            SetVis(_seedSection, caps.SupportsSeed);
            bool showParams = caps.SupportsSteps || caps.SupportsCfgScale || caps.SupportsSeed;
            SetVis(_paramLabel, showParams);
            SetVis(_paramCard, showParams);

            SetVis(_resLabel, caps.SupportsResolutionPresets);
            SetVis(_resCard, caps.SupportsResolutionPresets);

            SetVis(_negLabel, caps.SupportsNegativePrompt);
            SetVis(_negCard, caps.SupportsNegativePrompt);

            SetVis(_advLabel, caps.SupportsClipSkip);
            SetVis(_advCard, caps.SupportsClipSkip);
        }

        // ── Field commit ───────────────────────────────────────────────────────

        /// <summary>Copies every free-text field into the config and saves it.</summary>
        private void CommitFields()
        {
            if (!_built || _vm.Config == null) return;
            var cfg = _vm.Config;
            cfg.SdWebuiUrl = _sdUrlBox.Text.Trim();
            cfg.ComfyuiUrl = _comfyUrlBox.Text.Trim();
            cfg.HuggingfaceModel = _hfModelBox.Text.Trim();
            cfg.Seed = ParseSeed(_seedBox.Text);
            cfg.NegativePrompt = _negativePromptBox.Text;
            SetApiKey(cfg, _shownBackend, _apiKeyBox.Password);
            _vm.Save();
        }

        private void OnApiKeyLostFocus(object sender, RoutedEventArgs e)
        {
            if (_suppress || !_built) return;
            SetApiKey(_vm.Config, _shownBackend, _apiKeyBox.Password);
            _vm.Save();
        }

        private static string GetApiKey(ImageGenConfig cfg, ImageGenBackendType type)
        {
            switch (type)
            {
                case ImageGenBackendType.Dalle:        return cfg.DalleApiKey;
                case ImageGenBackendType.Stability:    return cfg.StabilityApiKey;
                case ImageGenBackendType.HuggingFace:  return cfg.HuggingfaceApiKey;
                case ImageGenBackendType.Pollinations: return cfg.PollinationsApiKey;
                case ImageGenBackendType.NanoGpt:      return cfg.NanoGptApiKey;
                default:                               return "";
            }
        }

        private static void SetApiKey(ImageGenConfig cfg, ImageGenBackendType type, string key)
        {
            key = (key ?? "").Trim();
            switch (type)
            {
                case ImageGenBackendType.Dalle:        cfg.DalleApiKey = key; break;
                case ImageGenBackendType.Stability:    cfg.StabilityApiKey = key; break;
                case ImageGenBackendType.HuggingFace:  cfg.HuggingfaceApiKey = key; break;
                case ImageGenBackendType.Pollinations: cfg.PollinationsApiKey = key; break;
                case ImageGenBackendType.NanoGpt:      cfg.NanoGptApiKey = key; break;
            }
        }

        // ── Connection actions ─────────────────────────────────────────────────

        private async void OnTestConnectionClick(object sender, RoutedEventArgs e)
        {
            try
            {
                CommitFields();
                _testBtn.IsEnabled = false;
                ShowTestResult("Testing...", false, neutral: true);
                await _vm.TestConnectionAsync();
                ShowTestResult(_vm.TestResult, _vm.TestSucceeded);
            }
            catch (Exception ex)
            {
                ShowTestResult("Connection failed: " + ex.Message, false);
            }
            finally
            {
                if (_testBtn != null) _testBtn.IsEnabled = true;
            }
        }

        private async void OnFetchOptionsClick(object sender, RoutedEventArgs e)
        {
            try
            {
                CommitFields();
                _fetchOptionsBtn.IsEnabled = false;
                await FetchOptionsAsync();
            }
            catch (Exception ex)
            {
                ShowTestResult("Could not fetch options: " + ex.Message, false);
            }
            finally
            {
                if (_fetchOptionsBtn != null) _fetchOptionsBtn.IsEnabled = true;
            }
        }

        private async void OnLoadNanoModelsClick(object sender, RoutedEventArgs e)
        {
            try
            {
                CommitFields();
                if (string.IsNullOrWhiteSpace(_vm.Config.NanoGptApiKey))
                {
                    ShowTestResult("Enter your nano-gpt API key first.", false);
                    return;
                }
                _nanoLoadModelsBtn.IsEnabled = false;
                await FetchOptionsAsync();
            }
            catch (Exception ex)
            {
                ShowTestResult("Could not load models: " + ex.Message, false);
            }
            finally
            {
                if (_nanoLoadModelsBtn != null) _nanoLoadModelsBtn.IsEnabled = true;
            }
        }

        /// <summary>Fetches the sampler and model lists of the selected backend.</summary>
        private async Task FetchOptionsAsync()
        {
            var type = _vm.ActiveBackendType;
            var caps = _vm.Capabilities;
            var cfg = _vm.Config;

            var samplers = await _vm.FetchSamplersAsync();
            var models = await _vm.FetchModelsAsync();

            // The user may have switched backend while the requests were out.
            if (type != _vm.ActiveBackendType) return;

            _suppress = true;
            try
            {
                if (caps.SupportsSamplers && samplers.Count > 0)
                    FillCombo(_samplerCombo, samplers, string.IsNullOrWhiteSpace(cfg.Sampler) ? "Euler" : cfg.Sampler);

                if (type == ImageGenBackendType.SdWebui && models.Count > 0)
                    FillCombo(_sdModelCombo, models, cfg.SdModel);
                else if (type == ImageGenBackendType.NanoGpt && models.Count > 0)
                    FillCombo(_nanoGptModelCombo, models, string.IsNullOrWhiteSpace(cfg.NanoGptModel) ? "chroma" : cfg.NanoGptModel);
            }
            finally { _suppress = false; }

            bool listsModels = type == ImageGenBackendType.SdWebui || type == ImageGenBackendType.NanoGpt;
            if ((caps.SupportsSamplers && samplers.Count == 0) || (listsModels && models.Count == 0))
                ShowTestResult("No options returned \u2014 check the connection settings.", false);
            else if (caps.SupportsSamplers || listsModels)
                ShowTestResult("Options loaded.", true);
        }

        private async void OnSdModelChanged(object sender, SelectionChangedEventArgs e)
        {
            try
            {
                if (_suppress || !_built) return;
                if (_sdModelCombo.SelectedItem is string model && model != _vm.Config.SdModel)
                    await _vm.SetSdModelAsync(model);
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[ImageGen] Failed to set model: " + ex.Message);
            }
        }

        private void ShowTestResult(string text, bool success, bool neutral = false)
        {
            if (_testResultLabel == null) return;
            if (string.IsNullOrEmpty(text))
            {
                _testResultLabel.Text = "";
                _testResultLabel.Visibility = Visibility.Collapsed;
                return;
            }
            _testResultLabel.Text = text;
            _testResultLabel.Foreground = neutral ? _textSec : (success ? _accent : _errorBrush);
            _testResultLabel.Visibility = Visibility.Visible;
        }

        // ── Label updaters ─────────────────────────────────────────────────────

        private void UpdateStepsLabel()    => _stepsLabel.Text    = "Steps: " + ((int)_stepsSlider.Value).ToString(CultureInfo.InvariantCulture);
        private void UpdateCfgLabel()      => _cfgLabel.Text      = "CFG Scale: " + _cfgSlider.Value.ToString("F1", CultureInfo.InvariantCulture);
        private void UpdateClipSkipLabel() => _clipSkipLabel.Text = "CLIP Skip: " + ((int)_clipSkipSlider.Value).ToString(CultureInfo.InvariantCulture);

        private void UpdateResolutionUi()
        {
            var cfg = _vm.Config;
            if (cfg == null || _resolutionLabel == null) return;
            _resolutionLabel.Text = "Current: " + cfg.Width.ToString(CultureInfo.InvariantCulture)
                + " x " + cfg.Height.ToString(CultureInfo.InvariantCulture);
            foreach (var btn in _resButtons)
            {
                var preset = btn.Tag as ResolutionPreset;
                bool selected = preset != null && preset.W == cfg.Width && preset.H == cfg.Height;
                btn.BorderBrush = selected ? _accent : _transparent;
                btn.Foreground = selected ? _accent : _textPri;
            }
        }

        // ── UI helpers ─────────────────────────────────────────────────────────

        /// <summary>
        /// Replaces a combo's items and selects <paramref name="current"/>. A saved value that
        /// is not in the list is kept as an extra first item so it is never lost.
        /// </summary>
        private void FillCombo(ComboBox combo, IEnumerable<string> items, string current)
        {
            bool wasSuppressed = _suppress;
            _suppress = true;
            try
            {
                combo.Items.Clear();
                int selected = -1;
                foreach (var item in items)
                {
                    if (string.IsNullOrEmpty(item)) continue;
                    if (selected < 0 && item == current) selected = combo.Items.Count;
                    combo.Items.Add(item);
                }
                if (selected < 0 && !string.IsNullOrEmpty(current))
                {
                    combo.Items.Insert(0, current);
                    selected = 0;
                }
                combo.SelectedIndex = selected;
            }
            finally { _suppress = wasSuppressed; }
        }

        private static int ParseSeed(string text)
        {
            return int.TryParse((text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int seed)
                ? seed
                : -1;
        }

        private static double Clamp(double value, double min, double max) =>
            value < min ? min : (value > max ? max : value);

        private static Windows.UI.Xaml.Input.InputScope MakeUrlScope() => MakeScope(Windows.UI.Xaml.Input.InputScopeNameValue.Url);
        private static Windows.UI.Xaml.Input.InputScope MakeNumberScope() => MakeScope(Windows.UI.Xaml.Input.InputScopeNameValue.Number);

        private static Windows.UI.Xaml.Input.InputScope MakeScope(Windows.UI.Xaml.Input.InputScopeNameValue value)
        {
            var scope = new Windows.UI.Xaml.Input.InputScope();
            scope.Names.Add(new Windows.UI.Xaml.Input.InputScopeName { NameValue = value });
            return scope;
        }

        private static void SetVis(FrameworkElement el, bool visible)
        {
            if (el != null) el.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }

        private static Border MakeCardWith(Panel inner, Brush bg)
        {
            return new Border
            {
                Margin = new Thickness(12, 0, 12, 8),
                Padding = new Thickness(16, 12, 16, 12),
                CornerRadius = new CornerRadius(10),
                Background = bg,
                Child = inner
            };
        }

        private TextBlock MakeSectionLabel(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = _accent,
                Margin = new Thickness(16, 8, 16, 6)
            };
        }

        private static TextBox MakeTextBox(string placeholder, string value)
        {
            return new TextBox
            {
                PlaceholderText = placeholder,
                Text = value ?? "",
                IsSpellCheckEnabled = false,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Style = (Style)Application.Current.Resources["DarkTextBoxStyle"]
            };
        }

        private SpacedPanel MakeLabeledControl(string labelText, Control control)
        {
            var sp = new SpacedPanel { Spacing = 4 };
            sp.Children.Add(new TextBlock
            {
                Text = labelText,
                FontSize = 12,
                Foreground = _textSec
            });
            sp.Children.Add(control);
            return sp;
        }

        // Progress<T> posts callbacks asynchronously via SynchronizationContext.Post —
        // the result isn't set by the time await returns. Use this instead.
        private sealed class SyncProgress<T> : IProgress<T>
        {
            private readonly Action<T> _callback;
            public SyncProgress(Action<T> callback) => _callback = callback;
            void IProgress<T>.Report(T value) => _callback(value);
        }
    }
}
