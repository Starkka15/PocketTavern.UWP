using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Windows.UI;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;
using PocketTavern.UWP.Controls;
using PocketTavern.UWP.Services;
using PocketTavern.UWP.ViewModels;

namespace PocketTavern.UWP.Views
{
    public sealed partial class TtsSettingsPage : Page
    {
        private const string DefaultVoiceLabel = "Default (engine default)";

        /// <summary>A voice drop-down with its refresh button and "no voices" hint.</summary>
        private sealed class VoicePicker
        {
            public ComboBox Combo;
            public Button RefreshButton;
            public TextBlock Hint;
            public FrameworkElement Root;
            public readonly List<string> Ids = new List<string>();
        }

        private readonly TtsSettingsViewModel _vm = new TtsSettingsViewModel();
        private bool _suppress;
        private bool _active;
        private int _testRun;

        // Dynamic sections (label + card wrappers)
        private ToggleSwitch _enableToggle;
        private FrameworkElement _providerWrap;
        private FrameworkElement _systemWrap;
        private FrameworkElement _openAiWrap;
        private FrameworkElement _playbackWrap;
        private FrameworkElement _filterWrap;
        private FrameworkElement _testWrap;

        private Button _systemBtn;
        private Button _openAiBtn;
        private VoicePicker _systemVoicePicker;
        private VoicePicker _openAiVoicePicker;
        private TextBox _apiUrlBox;
        private PasswordBox _apiKeyBox;
        private TextBox _modelBox;
        private Button _testVoiceBtn;
        private Button _stopVoiceBtn;
        private ToggleSwitch _autoPlayToggle;
        private Slider _speedSlider;
        private TextBlock _speedLabel;
        private RadioButton _filterAll;
        private RadioButton _filterQuotes;
        private RadioButton _filterNoAsterisks;

        public TtsSettingsPage() { this.InitializeComponent(); }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _active = true;
            _vm.Load();
            BuildContent();
            var _ = LoadVoicesAsync(_vm.Config.Provider);
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            _active = false;
            try
            {
                CommitTextFields();
                _vm.StopVoice();
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[TtsSettings] Leave failed: {ex.Message}");
            }
        }

        private void OnBackClick(object sender, RoutedEventArgs e) => App.Navigation.GoBack();

        // ── Content builder ───────────────────────────────────────────────────

        private void BuildContent()
        {
            ContentPanel.Children.Clear();

            var accent    = (SolidColorBrush)Application.Current.Resources["AccentPrimaryBrush"];
            var textPri   = (SolidColorBrush)Application.Current.Resources["TextPrimaryBrush"];
            var textSec   = (SolidColorBrush)Application.Current.Resources["TextSecondaryBrush"];
            var cardBg    = (SolidColorBrush)Application.Current.Resources["BackgroundCardBrush"];
            var surfaceBg = (SolidColorBrush)Application.Current.Resources["BackgroundSurfaceBrush"];

            var cfg = _vm.Config;

            // ── ENABLE ────────────────────────────────────────────────────────
            var enableCard = MakeCard(cardBg);
            var enableStack = (Panel)enableCard.Child;

            var enableRow = new Grid();
            enableRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            enableRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var enableInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            enableInfo.Children.Add(new TextBlock { Text = "Enable TTS", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = textPri });
            enableInfo.Children.Add(new TextBlock { Text = "Speak chat messages aloud", FontSize = 12, Foreground = textSec, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            enableRow.Children.Add(enableInfo);

            _enableToggle = new ToggleSwitch
            {
                IsOn = cfg.Enabled,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, -8, 0)
            };
            _enableToggle.Toggled += OnEnabledToggled;
            Grid.SetColumn(_enableToggle, 1);
            enableRow.Children.Add(_enableToggle);

            enableStack.Children.Add(enableRow);
            ContentPanel.Children.Add(enableCard);

            // ── PROVIDER ──────────────────────────────────────────────────────
            var providerSection = new StackPanel();
            var providerRow = new Grid();
            providerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            providerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            providerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _systemBtn = new Button { Content = "System TTS", Padding = new Thickness(8, 8, 8, 8), HorizontalAlignment = HorizontalAlignment.Stretch };
            _systemBtn.Click += (s, ev) => SetProvider("system");
            providerRow.Children.Add(_systemBtn);

            _openAiBtn = new Button { Content = "OpenAI-Compatible", Padding = new Thickness(8, 8, 8, 8), HorizontalAlignment = HorizontalAlignment.Stretch };
            _openAiBtn.Click += (s, ev) => SetProvider("openai");
            Grid.SetColumn(_openAiBtn, 2);
            providerRow.Children.Add(_openAiBtn);

            providerSection.Children.Add(providerRow);
            _providerWrap = AddSection("PROVIDER", providerSection, accent, cardBg);

            // ── SYSTEM TTS ENGINE & VOICE ─────────────────────────────────────
            var systemSection = new SpacedPanel { Spacing = 8 };
            var engines = _vm.GetSystemEngines();
            var engineLabel = engines.Count > 0 ? engines[0].Label : "Windows Speech";
            systemSection.Children.Add(new TextBlock
            {
                Text = "Engine: " + engineLabel,
                FontSize = 14,
                Foreground = textPri,
                TextWrapping = TextWrapping.Wrap
            });
            systemSection.Children.Add(new TextBlock
            {
                Text = "Windows has one speech engine. More voices can be added in Settings > Time & language > Speech.",
                FontSize = 12,
                Foreground = textSec,
                TextWrapping = TextWrapping.Wrap
            });
            _systemVoicePicker = MakeVoicePicker("Default voice", "No voices installed", textSec);
            _systemVoicePicker.Combo.SelectionChanged += OnSystemVoiceChanged;
            _systemVoicePicker.RefreshButton.Click += OnRefreshSystemVoicesClick;
            systemSection.Children.Add(_systemVoicePicker.Root);
            PopulateVoicePicker(_systemVoicePicker, new List<TtsVoice>(), cfg.SystemVoice, false);
            _systemWrap = AddSection("SYSTEM TTS ENGINE", systemSection, accent, cardBg);

            // ── OPENAI SETTINGS ───────────────────────────────────────────────
            var openAiSection = new SpacedPanel { Spacing = 10 };

            openAiSection.Children.Add(new TextBlock
            {
                Text = "Works with OpenAI, AllTalk, XTTS, Kokoro, and other compatible endpoints",
                FontSize = 12,
                Foreground = textSec,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 4)
            });

            _apiUrlBox = new TextBox
            {
                PlaceholderText = "http://192.168.1.100:8000",
                Text = cfg.OpenAiUrl ?? "",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                IsSpellCheckEnabled = false,
                Style = (Style)Application.Current.Resources["DarkTextBoxStyle"]
            };
            _apiUrlBox.LostFocus += (s, ev) => { CommitTextFields(); };
            openAiSection.Children.Add(MakeLabeledControl("API URL", _apiUrlBox, textSec));

            _apiKeyBox = new PasswordBox
            {
                PlaceholderText = "API Key (optional)",
                Password = cfg.OpenAiKey ?? "",
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            _apiKeyBox.LostFocus += (s, ev) => { CommitTextFields(); };
            openAiSection.Children.Add(MakeLabeledControl("API Key (optional)", _apiKeyBox, textSec));

            _modelBox = new TextBox
            {
                PlaceholderText = "tts-1",
                Text = cfg.OpenAiModel ?? "",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                IsSpellCheckEnabled = false,
                Style = (Style)Application.Current.Resources["DarkTextBoxStyle"]
            };
            _modelBox.LostFocus += (s, ev) => { CommitTextFields(); };
            openAiSection.Children.Add(MakeLabeledControl("Model", _modelBox, textSec));

            // Voice selector — fetched from the server, standard OpenAI voices otherwise
            _openAiVoicePicker = MakeVoicePicker("Default voice", "No voices available \u2014 check API URL", textSec);
            _openAiVoicePicker.Combo.SelectionChanged += OnOpenAiVoiceChanged;
            _openAiVoicePicker.RefreshButton.Click += OnRefreshOpenAiVoicesClick;
            openAiSection.Children.Add(_openAiVoicePicker.Root);
            PopulateVoicePicker(_openAiVoicePicker, TtsSettingsViewModel.GetDefaultVoiceList(), cfg.OpenAiVoice, true);

            _openAiWrap = AddSection("OPENAI-COMPATIBLE API", openAiSection, accent, cardBg);

            // ── PLAYBACK ──────────────────────────────────────────────────────
            var playbackSection = new SpacedPanel { Spacing = 6 };

            var autoPlayRow = new Grid();
            autoPlayRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            autoPlayRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var autoPlayInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            autoPlayInfo.Children.Add(new TextBlock { Text = "Auto-play", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = textPri });
            autoPlayInfo.Children.Add(new TextBlock { Text = "Automatically speak new AI messages", FontSize = 12, Foreground = textSec, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            autoPlayRow.Children.Add(autoPlayInfo);

            _autoPlayToggle = new ToggleSwitch
            {
                IsOn = cfg.AutoPlay,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, -8, 0)
            };
            _autoPlayToggle.Toggled += (s, ev) =>
            {
                if (_suppress) return;
                cfg.AutoPlay = _autoPlayToggle.IsOn;
                _vm.Save();
            };
            Grid.SetColumn(_autoPlayToggle, 1);
            autoPlayRow.Children.Add(_autoPlayToggle);
            playbackSection.Children.Add(autoPlayRow);

            // Speed slider: 0.5x to 2.0x in 0.25 steps, as on Android
            var speedContainer = new SpacedPanel { Spacing = 2, Margin = new Thickness(0, 8, 0, 0) };
            _speedLabel = new TextBlock { Foreground = textSec, FontSize = 12 };
            _suppress = true;
            _speedSlider = new Slider
            {
                Minimum = 0.5,
                Maximum = 2.0,
                StepFrequency = 0.25,
                SmallChange = 0.25,
                LargeChange = 0.25,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            _speedSlider.Value = Math.Max(0.5, Math.Min(2.0, cfg.Speed));
            _suppress = false;
            UpdateSpeedLabel();
            _speedSlider.ValueChanged += (s, ev) =>
            {
                if (_suppress) return;
                cfg.Speed = (float)_speedSlider.Value;
                UpdateSpeedLabel();
                _vm.Save();
            };
            speedContainer.Children.Add(_speedLabel);
            speedContainer.Children.Add(_speedSlider);
            playbackSection.Children.Add(speedContainer);

            _playbackWrap = AddSection("PLAYBACK", playbackSection, accent, cardBg);

            // ── TEXT FILTER ───────────────────────────────────────────────────
            var filterSection = new SpacedPanel { Spacing = 0 };
            filterSection.Children.Add(new TextBlock
            {
                Text = "Choose what text to speak",
                FontSize = 12,
                Foreground = textSec,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 4)
            });

            _filterAll = new RadioButton
            {
                Content = "All text",
                GroupName = "FilterMode",
                IsChecked = cfg.FilterMode != "quotes_only" && cfg.FilterMode != "no_asterisks",
                Margin = new Thickness(0, 4, 0, 4),
                Foreground = textPri
            };
            _filterAll.Checked += (s, ev) => { cfg.FilterMode = "all"; _vm.Save(); };
            filterSection.Children.Add(_filterAll);

            filterSection.Children.Add(MakeSeparator(surfaceBg));

            var quotesContent = new StackPanel();
            quotesContent.Children.Add(new TextBlock { Text = "Quotes only", FontSize = 14, Foreground = textPri });
            quotesContent.Children.Add(new TextBlock { Text = "(\"dialogue\")", FontSize = 12, Foreground = textSec, Margin = new Thickness(0, 1, 0, 0) });
            _filterQuotes = new RadioButton
            {
                Content = quotesContent,
                GroupName = "FilterMode",
                IsChecked = cfg.FilterMode == "quotes_only",
                Margin = new Thickness(0, 4, 0, 4),
                Foreground = textPri
            };
            _filterQuotes.Checked += (s, ev) => { cfg.FilterMode = "quotes_only"; _vm.Save(); };
            filterSection.Children.Add(_filterQuotes);

            filterSection.Children.Add(MakeSeparator(surfaceBg));

            var noAstContent = new StackPanel();
            noAstContent.Children.Add(new TextBlock { Text = "No action text", FontSize = 14, Foreground = textPri });
            noAstContent.Children.Add(new TextBlock { Text = "(*actions* removed)", FontSize = 12, Foreground = textSec, Margin = new Thickness(0, 1, 0, 0) });
            _filterNoAsterisks = new RadioButton
            {
                Content = noAstContent,
                GroupName = "FilterMode",
                IsChecked = cfg.FilterMode == "no_asterisks",
                Margin = new Thickness(0, 4, 0, 4),
                Foreground = textPri
            };
            _filterNoAsterisks.Checked += (s, ev) => { cfg.FilterMode = "no_asterisks"; _vm.Save(); };
            filterSection.Children.Add(_filterNoAsterisks);

            _filterWrap = AddSection("TEXT FILTER", filterSection, accent, cardBg);

            // ── TEST ──────────────────────────────────────────────────────────
            var testSection = new SpacedPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            _testVoiceBtn = new Button { Content = "Test Voice", Padding = new Thickness(14, 8, 14, 8) };
            _testVoiceBtn.Click += OnTestVoiceClick;
            _stopVoiceBtn = new Button { Content = "Stop", Padding = new Thickness(14, 8, 14, 8), Visibility = Visibility.Collapsed };
            _stopVoiceBtn.Click += OnStopVoiceClick;
            testSection.Children.Add(_testVoiceBtn);
            testSection.Children.Add(_stopVoiceBtn);
            _testWrap = AddSection("TEST", testSection, accent, cardBg);

            // Apply current state (show/hide conditional sections)
            ApplyVisibility();
            ApplyProviderStyle(cfg.Provider);
        }

        // ── Voice helpers ──────────────────────────────────────────────────────

        private async Task LoadVoicesAsync(string provider)
        {
            try
            {
                if (provider == "openai")
                {
                    CommitTextFields();
                    var voices = await _vm.GetVoicesForProviderAsync("openai");
                    if (!_active || _openAiVoicePicker == null) return;
                    PopulateVoicePicker(_openAiVoicePicker, voices, _vm.Config.OpenAiVoice, true);
                }
                else
                {
                    var voices = await _vm.GetSystemVoicesAsync();
                    if (!_active || _systemVoicePicker == null) return;
                    PopulateVoicePicker(_systemVoicePicker, voices, _vm.Config.SystemVoice, false);
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[TtsSettings] Voice load failed: {ex.Message}");
            }
        }

        private void PopulateVoicePicker(VoicePicker picker, List<TtsVoice> voices, string selectedId, bool showIds)
        {
            if (picker == null) return;
            if (voices == null) voices = new List<TtsVoice>();
            if (selectedId == null) selectedId = "";

            _suppress = true;
            try
            {
                picker.Ids.Clear();
                picker.Combo.Items.Clear();

                picker.Ids.Add("");
                picker.Combo.Items.Add(DefaultVoiceLabel);

                foreach (var v in voices)
                {
                    if (v == null || string.IsNullOrEmpty(v.Id)) continue;
                    var label = string.IsNullOrEmpty(v.Name) ? v.Id : v.Name;
                    if (!string.IsNullOrEmpty(v.Language))
                        label += " \u2014 " + v.Language;
                    else if (showIds && label != v.Id)
                        label += " (" + v.Id + ")";
                    picker.Ids.Add(v.Id);
                    picker.Combo.Items.Add(label);
                }

                // A saved voice the list does not hold stays selectable, shown by its id
                int selIdx = picker.Ids.IndexOf(selectedId);
                if (selIdx < 0)
                {
                    picker.Ids.Add(selectedId);
                    picker.Combo.Items.Add(selectedId);
                    selIdx = picker.Ids.Count - 1;
                }
                picker.Combo.SelectedIndex = selIdx;
                picker.Hint.Visibility = voices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            finally
            {
                _suppress = false;
            }
        }

        private static string SelectedVoiceId(VoicePicker picker)
        {
            if (picker == null) return null;
            int idx = picker.Combo.SelectedIndex;
            if (idx < 0 || idx >= picker.Ids.Count) return null;
            return picker.Ids[idx];
        }

        private void OnSystemVoiceChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppress) return;
            var id = SelectedVoiceId(_systemVoicePicker);
            if (id == null) return;
            _vm.Config.SystemVoice = id;
            _vm.Save();
        }

        private void OnOpenAiVoiceChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppress) return;
            var id = SelectedVoiceId(_openAiVoicePicker);
            if (id == null) return;
            _vm.Config.OpenAiVoice = id;
            _vm.Save();
        }

        private async void OnRefreshSystemVoicesClick(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            try
            {
                if (btn != null) btn.IsEnabled = false;
                await LoadVoicesAsync("system");
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[TtsSettings] Refresh failed: {ex.Message}");
            }
            finally
            {
                if (btn != null) btn.IsEnabled = true;
            }
        }

        private async void OnRefreshOpenAiVoicesClick(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            try
            {
                if (btn != null) btn.IsEnabled = false;
                await LoadVoicesAsync("openai");
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[TtsSettings] Refresh failed: {ex.Message}");
            }
            finally
            {
                if (btn != null) btn.IsEnabled = true;
            }
        }

        // ── Test ───────────────────────────────────────────────────────────────

        private async void OnTestVoiceClick(object sender, RoutedEventArgs e)
        {
            var run = ++_testRun;
            try
            {
                CommitTextFields();
                _testVoiceBtn.IsEnabled = false;
                _stopVoiceBtn.Visibility = Visibility.Visible;
                await _vm.TestVoiceAsync();
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[TtsSettings] Test failed: {ex.Message}");
            }
            finally
            {
                // Leave the buttons alone when a newer test or Stop already set them.
                if (run == _testRun)
                {
                    _testVoiceBtn.IsEnabled = true;
                    _stopVoiceBtn.Visibility = Visibility.Collapsed;
                }
            }
        }

        private void OnStopVoiceClick(object sender, RoutedEventArgs e)
        {
            _testRun++;
            _vm.StopVoice();
            _testVoiceBtn.IsEnabled = true;
            _stopVoiceBtn.Visibility = Visibility.Collapsed;
        }

        // ── Toggle handlers ────────────────────────────────────────────────────

        private void OnEnabledToggled(object sender, RoutedEventArgs e)
        {
            if (_suppress) return;
            _vm.Config.Enabled = _enableToggle.IsOn;
            _vm.Save();
            if (!_enableToggle.IsOn)
            {
                _testRun++;
                _vm.StopVoice();
                if (_testVoiceBtn != null) _testVoiceBtn.IsEnabled = true;
                if (_stopVoiceBtn != null) _stopVoiceBtn.Visibility = Visibility.Collapsed;
            }
            ApplyVisibility();
        }

        private void SetProvider(string provider)
        {
            CommitTextFields();
            _vm.Config.Provider = provider;
            _vm.Save();
            ApplyProviderStyle(provider);
            ApplyVisibility();
            // Reload voices for the new provider
            var _ = LoadVoicesAsync(provider);
        }

        /// <summary>Stores the text boxes into the config (they otherwise save on focus loss).</summary>
        private void CommitTextFields()
        {
            var cfg = _vm.Config;
            if (cfg == null || _apiUrlBox == null || _apiKeyBox == null || _modelBox == null) return;

            var url = _apiUrlBox.Text.Trim();
            var key = _apiKeyBox.Password ?? "";
            var model = _modelBox.Text.Trim();
            if (url == (cfg.OpenAiUrl ?? "") && key == (cfg.OpenAiKey ?? "") && model == (cfg.OpenAiModel ?? ""))
                return;

            cfg.OpenAiUrl = url;
            cfg.OpenAiKey = key;
            cfg.OpenAiModel = model;
            _vm.Save();
        }

        private void ApplyVisibility()
        {
            bool enabled = _vm.Config.Enabled;
            bool openAi = _vm.Config.Provider == "openai";
            SetVis(_providerWrap, enabled);
            SetVis(_systemWrap, enabled && !openAi);
            SetVis(_openAiWrap, enabled && openAi);
            SetVis(_playbackWrap, enabled);
            SetVis(_filterWrap, enabled);
            SetVis(_testWrap, enabled);
        }

        private void ApplyProviderStyle(string provider)
        {
            var accent   = (SolidColorBrush)Application.Current.Resources["AccentPrimaryBrush"];
            var cardBg   = (SolidColorBrush)Application.Current.Resources["BackgroundCardBrush"];
            var textPri  = (SolidColorBrush)Application.Current.Resources["TextPrimaryBrush"];

            if (_systemBtn != null)
            {
                bool isSystem = provider != "openai";
                _systemBtn.BorderBrush     = isSystem ? accent : cardBg;
                _systemBtn.BorderThickness = new Thickness(isSystem ? 2 : 1);
                _systemBtn.Foreground      = isSystem ? accent : textPri;
            }
            if (_openAiBtn != null)
            {
                bool isOai = provider == "openai";
                _openAiBtn.BorderBrush     = isOai ? accent : cardBg;
                _openAiBtn.BorderThickness = new Thickness(isOai ? 2 : 1);
                _openAiBtn.Foreground      = isOai ? accent : textPri;
            }
        }

        // ── Label updaters ─────────────────────────────────────────────────────

        private void UpdateSpeedLabel()
        {
            if (_speedLabel != null && _speedSlider != null)
                _speedLabel.Text = $"Speed: {_speedSlider.Value:0.0#}x";
        }

        // ── UI helpers ─────────────────────────────────────────────────────────

        private static void SetVis(FrameworkElement el, bool visible)
        {
            if (el != null) el.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>Adds a section label and its card to the page; returns the wrapper to show or hide.</summary>
        private FrameworkElement AddSection(string label, Panel inner, SolidColorBrush accent, Brush cardBg)
        {
            var wrap = new StackPanel();
            wrap.Children.Add(MakeSectionLabel(label, accent));
            wrap.Children.Add(MakeCardWith(inner, cardBg));
            ContentPanel.Children.Add(wrap);
            return wrap;
        }

        private static VoicePicker MakeVoicePicker(string labelText, string emptyHint, SolidColorBrush textSec)
        {
            var picker = new VoicePicker();

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            picker.Combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(picker.Combo);

            picker.RefreshButton = new Button
            {
                Content = "\uE72C",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(8, 0, 0, 0),
                FontSize = 16,
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(picker.RefreshButton, "Refresh voices");
            Grid.SetColumn(picker.RefreshButton, 1);
            row.Children.Add(picker.RefreshButton);

            picker.Hint = new TextBlock
            {
                Text = emptyHint,
                FontSize = 12,
                Foreground = textSec,
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed
            };

            var container = new SpacedPanel { Spacing = 4 };
            container.Children.Add(new TextBlock { Text = labelText, FontSize = 12, Foreground = textSec });
            container.Children.Add(row);
            container.Children.Add(picker.Hint);
            picker.Root = container;
            return picker;
        }

        private static Windows.UI.Xaml.Shapes.Rectangle MakeSeparator(Brush fill)
        {
            return new Windows.UI.Xaml.Shapes.Rectangle
            {
                Height = 1,
                Fill = fill,
                Margin = new Thickness(0, 2, 0, 2)
            };
        }

        private static Border MakeCard(Brush bg)
        {
            return new Border
            {
                Margin = new Thickness(12, 0, 12, 8),
                Padding = new Thickness(16, 12, 16, 12),
                CornerRadius = new CornerRadius(10),
                Background = bg,
                Child = new SpacedPanel { Spacing = 6 }
            };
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

        private static TextBlock MakeSectionLabel(string text, SolidColorBrush accent)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = accent,
                Margin = new Thickness(16, 8, 16, 6)
            };
        }

        private static SpacedPanel MakeLabeledControl(string labelText, Control control, SolidColorBrush textSec)
        {
            var sp = new SpacedPanel { Spacing = 4 };
            sp.Children.Add(new TextBlock
            {
                Text = labelText,
                FontSize = 12,
                Foreground = textSec
            });
            sp.Children.Add(control);
            return sp;
        }
    }
}
