using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using Windows.UI.Xaml.Shapes;
using PocketTavern.UWP.Models;
using PocketTavern.UWP.Services;

namespace PocketTavern.UWP.Views
{
    /// <summary>
    /// Theme builder: live previews pinned at the top, color pickers below.
    /// Port of Android's ThemeBuilderScreen + ThemeBuilderViewModel.
    /// </summary>
    public sealed partial class ThemeBuilderPage : Page
    {
        private const long MaxBackgroundBytes = 50L * 1024 * 1024;

        /// <summary>One editable color in the list.</summary>
        private sealed class ColorField
        {
            public string Key;
            public string Label;
            public bool ShowOpacity;
            public Border Swatch;
            public TextBlock HexLabel;
            public TextBlock Chevron;
            public Border PickerHost;
        }

        private PocketTavernTheme _c;                 // working copy of the colors being edited
        private bool _userBubbleTextOverridden;       // hand-picked → written to the theme
        private bool _aiBubbleTextOverridden;
        private StorageFile _backgroundFile;
        private double _backgroundOpacity = 0.3;
        private ThemeBackgroundScaleMode _scaleMode = ThemeBackgroundScaleMode.Fill;
        private BitmapImage _backgroundPreview;

        private readonly List<ColorField> _fields = new List<ColorField>();
        private ColorField _expanded;
        private bool _ready;
        private bool _saving;

        public ThemeBuilderPage() { this.InitializeComponent(); }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);

            // Start from the active theme's colors.
            _c = App.Theme.Current.Clone();
            // Treat the active theme's text colors as hand-picked only where they differ from
            // what derivation would produce — that is exactly the case where the theme set them
            // explicitly, and it stops a round trip through the builder from dropping them.
            _userBubbleTextOverridden =
                _c.UserBubbleText != StThemeParser.AutoBubbleTextColor(_c.UserBubble, _c.BackgroundDeep);
            _aiBubbleTextOverridden = _c.AiBubbleText != _c.TextPrimary;

            BuildColorRows();
            _ready = true;
            UpdateBackgroundUi();
            UpdateChoiceButtons();
            UpdatePreview();
        }

        private void OnBackClick(object sender, RoutedEventArgs e) => App.Navigation.GoBack();

        // ── Color fields ──────────────────────────────────────────────────────

        private Color GetFieldColor(string key)
        {
            switch (key)
            {
                case "background":     return _c.BackgroundDeep;
                case "surface":        return _c.BackgroundSurface;
                case "accent":         return _c.AccentPrimary;
                case "border":         return _c.BorderColor;
                case "textPrimary":    return _c.TextPrimary;
                case "textSecondary":  return _c.TextSecondary;
                case "quote":          return _c.QuoteText;
                case "italic":         return _c.ItalicText ?? _c.AiBubbleText;   // null = inherit
                case "code":           return _c.CodeBackground;
                case "userBubble":     return _c.UserBubble;
                case "userBubbleText": return _c.UserBubbleText;
                case "aiBubble":       return _c.AiBubble;
                case "aiBubbleText":   return _c.AiBubbleText;
                default:               return Colors.Transparent;
            }
        }

        private void SetFieldColor(string key, Color c)
        {
            switch (key)
            {
                case "background":     _c.BackgroundDeep = c; break;
                case "surface":
                    _c.BackgroundSurface = c;
                    _c.BackgroundCard    = StThemeParser.Lerp(c, Colors.White, 0.06f);
                    _c.InputBackground   = StThemeParser.Lerp(c, Colors.White, 0.10f);
                    break;
                case "accent":         _c.AccentPrimary = c; break;
                case "border":         _c.BorderColor = c; break;
                case "textPrimary":    _c.TextPrimary = c; break;
                case "textSecondary":  _c.TextSecondary = c; break;
                case "quote":          _c.QuoteText = c; break;
                case "italic":         _c.ItalicText = c; break;
                case "code":           _c.CodeBackground = c; break;
                case "userBubble":     _c.UserBubble = c; break;
                // Explicit bubble text picks — these are persisted with the theme.
                case "userBubbleText": _c.UserBubbleText = c; _userBubbleTextOverridden = true; break;
                case "aiBubble":       _c.AiBubble = c; break;
                case "aiBubbleText":   _c.AiBubbleText = c; _aiBubbleTextOverridden = true; break;
            }

            // Keep un-overridden text colors in step with the colors they follow, so the live
            // preview shows what the parser will actually produce after a save.
            if (!_userBubbleTextOverridden)
                _c.UserBubbleText = StThemeParser.AutoBubbleTextColor(_c.UserBubble, _c.BackgroundDeep);
            if (!_aiBubbleTextOverridden)
                _c.AiBubbleText = _c.TextPrimary;
        }

        private void BuildColorRows()
        {
            ColorRowsPanel.Children.Clear();
            _fields.Clear();
            _expanded = null;

            AddSection("LAYOUT");
            AddRow("background", "Background", false);
            AddRow("surface", "Surface / Cards", false);

            AddSection("ACCENT");
            AddRow("accent", "Accent / Primary", false);
            AddRow("border", "Border", false);

            AddSection("TEXT");
            AddRow("textPrimary", "Primary Text", false);
            AddRow("textSecondary", "Secondary Text", false);
            AddRow("quote", "Quote Text", false);
            AddRow("italic", "Italic Text", false);
            AddRow("code", "Code Background", false);

            AddSection("USER BUBBLE");
            AddRow("userBubble", "Bubble Color", true);
            AddRow("userBubbleText", "Bubble Text", false);

            AddSection("ASSISTANT BUBBLE");
            AddRow("aiBubble", "Bubble Color", true);
            AddRow("aiBubbleText", "Bubble Text", false);

            RefreshRows();
        }

        private void AddSection(string title)
        {
            ColorRowsPanel.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)Application.Current.Resources["AccentPrimaryBrush"],
                Margin = new Thickness(4, 14, 4, 4)
            });
        }

        private void AddRow(string key, string label, bool showOpacity)
        {
            var textPrimary   = (Brush)Application.Current.Resources["TextPrimaryBrush"];
            var textSecondary = (Brush)Application.Current.Resources["TextSecondaryBrush"];

            var field = new ColorField { Key = key, Label = label, ShowOpacity = showOpacity };

            field.Swatch = new Border
            {
                Width = 28, Height = 28,
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)),
                VerticalAlignment = VerticalAlignment.Center
            };
            var labelText = new TextBlock
            {
                Text = label, FontSize = 14, Foreground = textPrimary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 8, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            field.HexLabel = new TextBlock
            {
                FontSize = 12, Foreground = textSecondary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            field.Chevron = new TextBlock
            {
                Text = "\uE70D", FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 12, Foreground = textSecondary,
                VerticalAlignment = VerticalAlignment.Center
            };

            var headerGrid = new Grid();
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(labelText, 1);
            Grid.SetColumn(field.HexLabel, 2);
            Grid.SetColumn(field.Chevron, 3);
            headerGrid.Children.Add(field.Swatch);
            headerGrid.Children.Add(labelText);
            headerGrid.Children.Add(field.HexLabel);
            headerGrid.Children.Add(field.Chevron);

            var headerButton = new Button
            {
                Content = headerGrid,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(12, 9, 12, 9)
            };
            headerButton.Click += (s, e) => ToggleRow(field);

            field.PickerHost = new Border
            {
                Padding = new Thickness(12, 4, 12, 12),
                Visibility = Visibility.Collapsed
            };

            var stack = new StackPanel();
            stack.Children.Add(headerButton);
            stack.Children.Add(field.PickerHost);

            ColorRowsPanel.Children.Add(new Border
            {
                Background = (Brush)Application.Current.Resources["BackgroundCardBrush"],
                CornerRadius = new CornerRadius(8),
                Margin = new Thickness(0, 0, 0, 4),
                Child = stack
            });
            _fields.Add(field);
        }

        private void ToggleRow(ColorField field)
        {
            var wasExpanded = _expanded == field;
            if (_expanded != null)
            {
                _expanded.PickerHost.Child = null;
                _expanded.PickerHost.Visibility = Visibility.Collapsed;
                _expanded.Chevron.Text = "\uE70D";
                _expanded = null;
            }
            if (wasExpanded) return;

            var picker = new HsvColorPicker(GetFieldColor(field.Key), field.ShowOpacity);
            picker.ColorChanged += (s, color) =>
            {
                SetFieldColor(field.Key, color);
                RefreshRows();
                UpdatePreview();
            };
            field.PickerHost.Child = picker.Root;
            field.PickerHost.Visibility = Visibility.Visible;
            field.Chevron.Text = "\uE70E";
            _expanded = field;
        }

        private void RefreshRows()
        {
            foreach (var f in _fields)
            {
                var color = GetFieldColor(f.Key);
                f.Swatch.Background = new SolidColorBrush(color);
                f.HexLabel.Text = f.Key == "italic" && !_c.ItalicText.HasValue
                    ? "Inherit"
                    : StThemeParser.ToHexLabel(color);
            }
        }

        // ── Preview ───────────────────────────────────────────────────────────

        private static SolidColorBrush B(Color c) => new SolidColorBrush(c);

        private static Color WithAlpha(Color c, double alpha)
            => Color.FromArgb((byte)Math.Round(c.A * alpha), c.R, c.G, c.B);

        private void UpdatePreview()
        {
            if (!_ready || _c == null) return;

            // Main menu preview
            PreviewMenuBackground.Background = B(_c.BackgroundDeep);
            PreviewMenuLabel.Foreground      = B(_c.TextSecondary);
            PreviewCard.Background           = B(WithAlpha(_c.BackgroundSurface, 0.75));
            PreviewCard.BorderBrush          = B(WithAlpha(_c.AccentPrimary, 0.5));
            PreviewIconOuter.Fill            = B(WithAlpha(_c.AccentPrimary, 0.2));
            PreviewIconInner.Fill            = B(_c.AccentPrimary);
            PreviewCardTitle.Foreground      = B(_c.TextPrimary);
            PreviewCardSubtitle.Foreground   = B(_c.TextSecondary);

            if (_backgroundPreview != null)
            {
                PreviewBackgroundImage.Background = new ImageBrush
                {
                    ImageSource = _backgroundPreview,
                    Stretch = ThemeManager.ToStretch(_scaleMode)
                };
                PreviewBackgroundImage.Opacity = _backgroundOpacity;
                PreviewBackgroundImage.Visibility = Visibility.Visible;
            }
            else
            {
                PreviewBackgroundImage.Background = null;
                PreviewBackgroundImage.Visibility = Visibility.Collapsed;
            }

            // Chat preview
            PreviewChatBackground.Background  = B(_c.BackgroundDeep);
            PreviewChatBackground.BorderBrush = B(_c.BorderColor);
            PreviewChatBackground.BorderThickness = new Thickness(1);
            PreviewChatLabel.Foreground       = B(_c.TextSecondary);
            PreviewAiBubble.Background        = B(_c.AiBubble);
            PreviewAiName.Foreground          = B(_c.AccentPrimary);
            PreviewAiText.Foreground          = B(_c.AiBubbleText);
            PreviewItalicRun.Foreground       = B(_c.ItalicText ?? _c.AiBubbleText);
            PreviewQuoteRun.Foreground        = B(_c.QuoteText);
            PreviewUserBubble.Background      = B(_c.UserBubble);
            PreviewUserText.Foreground        = B(_c.UserBubbleText);
            PreviewCodeBlock.Background       = B(_c.CodeBackground);
            PreviewCodeText.Foreground        = B(_c.TextPrimary);

            // Avatar sample
            PreviewAvatar.Background = B(_c.AccentPrimary);
            switch (_c.AvatarShape)
            {
                case ThemeAvatarShape.RoundedSquare: PreviewAvatar.CornerRadius = new CornerRadius(6); break;
                case ThemeAvatarShape.Square:        PreviewAvatar.CornerRadius = new CornerRadius(0); break;
                default:                             PreviewAvatar.CornerRadius = new CornerRadius(11); break;
            }
        }

        // ── Avatar shape / scale mode chips ───────────────────────────────────

        private void StyleChoice(Button button, bool selected)
        {
            var accent = (Brush)Application.Current.Resources["AccentPrimaryBrush"];
            button.Background  = selected ? accent : new SolidColorBrush(Colors.Transparent);
            button.BorderBrush = accent;
            button.Foreground  = selected
                ? new SolidColorBrush(Colors.White)
                : (Brush)Application.Current.Resources["TextPrimaryBrush"];
        }

        private void UpdateChoiceButtons()
        {
            StyleChoice(AvatarCircleButton,  _c.AvatarShape == ThemeAvatarShape.Circle);
            StyleChoice(AvatarRoundedButton, _c.AvatarShape == ThemeAvatarShape.RoundedSquare);
            StyleChoice(AvatarSquareButton,  _c.AvatarShape == ThemeAvatarShape.Square);
            StyleChoice(ScaleFillButton,    _scaleMode == ThemeBackgroundScaleMode.Fill);
            StyleChoice(ScaleFitButton,     _scaleMode == ThemeBackgroundScaleMode.Fit);
            StyleChoice(ScaleStretchButton, _scaleMode == ThemeBackgroundScaleMode.Stretch);
        }

        private void OnAvatarShapeClick(object sender, RoutedEventArgs e)
        {
            if (_c == null) return;
            switch ((sender as FrameworkElement)?.Tag as string)
            {
                case "RoundedSquare": _c.AvatarShape = ThemeAvatarShape.RoundedSquare; break;
                case "Square":        _c.AvatarShape = ThemeAvatarShape.Square; break;
                default:              _c.AvatarShape = ThemeAvatarShape.Circle; break;
            }
            UpdateChoiceButtons();
            UpdatePreview();
        }

        private void OnScaleModeClick(object sender, RoutedEventArgs e)
        {
            if (_c == null) return;
            switch ((sender as FrameworkElement)?.Tag as string)
            {
                case "Fit":     _scaleMode = ThemeBackgroundScaleMode.Fit; break;
                case "Stretch": _scaleMode = ThemeBackgroundScaleMode.Stretch; break;
                default:        _scaleMode = ThemeBackgroundScaleMode.Fill; break;
            }
            UpdateChoiceButtons();
            UpdatePreview();
        }

        // ── Background image ──────────────────────────────────────────────────

        private void UpdateBackgroundUi()
        {
            var has = _backgroundFile != null;
            AddBackgroundButton.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
            BackgroundOptions.Visibility   = has ? Visibility.Visible : Visibility.Collapsed;
            BackgroundThumb.Source         = _backgroundPreview;
            BackgroundOpacityLabel.Text    = "Opacity: " + (int)Math.Round(_backgroundOpacity * 100) + "%";
        }

        private async void OnPickBackgroundClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var picker = new FileOpenPicker
                {
                    ViewMode = PickerViewMode.Thumbnail,
                    SuggestedStartLocation = PickerLocationId.PicturesLibrary
                };
                picker.FileTypeFilter.Add(".png");
                picker.FileTypeFilter.Add(".jpg");
                picker.FileTypeFilter.Add(".jpeg");
                picker.FileTypeFilter.Add(".gif");

                var file = await picker.PickSingleFileAsync();
                if (file == null) return;

                var bmp = new BitmapImage { DecodePixelWidth = 480 };
                using (var stream = await file.OpenAsync(FileAccessMode.Read))
                    await bmp.SetSourceAsync(stream);

                _backgroundFile = file;
                _backgroundPreview = bmp;
                UpdateBackgroundUi();
                UpdatePreview();
            }
            catch (Exception ex)
            {
                await ShowMessageAsync("Could not load image", ex.Message);
            }
        }

        private void OnClearBackgroundClick(object sender, RoutedEventArgs e)
        {
            _backgroundFile = null;
            _backgroundPreview = null;
            UpdateBackgroundUi();
            UpdatePreview();
        }

        private void OnBackgroundOpacityChanged(object sender,
            Windows.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if (!_ready) return;   // also fires while the XAML is still loading
            _backgroundOpacity = Math.Max(0.05, Math.Min(1.0, e.NewValue / 100.0));
            BackgroundOpacityLabel.Text = "Opacity: " + (int)Math.Round(_backgroundOpacity * 100) + "%";
            if (PreviewBackgroundImage.Visibility == Visibility.Visible)
                PreviewBackgroundImage.Opacity = _backgroundOpacity;
        }

        // ── Save ──────────────────────────────────────────────────────────────

        private async void OnSaveClick(object sender, RoutedEventArgs e)
        {
            if (_saving || _c == null) return;
            _saving = true;
            try
            {
                var nameBox = new TextBox
                {
                    Header = "Theme name",
                    MaxLength = 60,
                    Style = (Style)Application.Current.Resources["DarkTextBoxStyle"]
                };
                var dialog = new ContentDialog
                {
                    Title = "Name your theme",
                    Content = nameBox,
                    PrimaryButtonText = "Save",
                    SecondaryButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary,
                    IsPrimaryButtonEnabled = false
                };
                nameBox.TextChanged += (s, a) =>
                    dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(nameBox.Text);

                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

                var name = (nameBox.Text ?? "").Trim();
                if (name.Length == 0) name = "Custom Theme";

                byte[] backgroundBytes = null;
                string backgroundExt = null;
                if (_backgroundFile != null)
                {
                    switch ((_backgroundFile.FileType ?? "").ToLowerInvariant())
                    {
                        case ".gif":  backgroundExt = "gif"; break;
                        case ".webp": backgroundExt = "webp"; break;
                        case ".png":  backgroundExt = "png"; break;
                        default:      backgroundExt = "jpg"; break;
                    }
                    using (var stream = await _backgroundFile.OpenStreamForReadAsync())
                    using (var ms = new MemoryStream())
                    {
                        if (stream.CanSeek && stream.Length > MaxBackgroundBytes)
                            throw new InvalidDataException("The background image is larger than 50 MB.");
                        await stream.CopyToAsync(ms);
                        backgroundBytes = ms.ToArray();
                    }
                }

                SaveButton.IsEnabled = false;
                var json = BuildThemeJson(name, backgroundBytes != null);
                var id = await App.Theme.ImportThemeAsync(json, backgroundBytes, backgroundExt);
                App.Theme.Apply(id);
                App.Navigation.GoBack();
            }
            catch (Exception ex)
            {
                SaveButton.IsEnabled = true;
                await ShowMessageAsync("Could not save theme", ex.Message);
            }
            finally
            {
                _saving = false;
            }
        }

        /// <summary>
        /// Serializes the edited colors in the same SillyTavern-compatible layout Android writes.
        /// Alpha survives the round trip (StThemeParser.ToRgba), and numbers use the invariant culture.
        /// </summary>
        private string BuildThemeJson(string name, bool hasBackground)
        {
            var c = _c;
            var obj = new JObject
            {
                ["name"]                     = name,
                ["shadow_color"]             = StThemeParser.ToRgba(c.BackgroundDeep),
                ["blur_tint_color"]          = StThemeParser.ToRgba(c.BackgroundSurface),
                ["underline_text_color"]     = StThemeParser.ToRgba(c.AccentPrimary),
                ["main_text_color"]          = StThemeParser.ToRgba(c.TextPrimary),
                ["quote_text_color"]         = StThemeParser.ToRgba(c.QuoteText),
                ["border_color"]             = StThemeParser.ToRgba(c.BorderColor),
                ["user_mes_blur_tint_color"] = StThemeParser.ToRgba(c.UserBubble),
                ["bot_mes_blur_tint_color"]  = StThemeParser.ToRgba(c.AiBubble),
                ["code_background_color"]    = StThemeParser.ToRgba(c.CodeBackground),
                ["avatar_style"]             = (int)c.AvatarShape
            };

            // "Inherit" must not be written out: rgba(0,0,0,0) would read back as a genuinely
            // transparent color. Omit the field and let the parser fall back to inherit.
            if (c.ItalicText.HasValue)
                obj["italic_text_color"] = StThemeParser.ToRgba(c.ItalicText.Value);

            // Only hand-picked bubble text colors are written. Omitting them keeps the
            // derived-from-contrast behavior alive for themes that never set one.
            if (_userBubbleTextOverridden)
                obj["user_mes_text_color"] = StThemeParser.ToRgba(c.UserBubbleText);
            if (_aiBubbleTextOverridden)
                obj["bot_mes_text_color"] = StThemeParser.ToRgba(c.AiBubbleText);

            if (hasBackground)
            {
                obj["background_image"] = true;
                obj["background_image_mode"] =
                    _scaleMode == ThemeBackgroundScaleMode.Fit ? "fit" :
                    _scaleMode == ThemeBackgroundScaleMode.Stretch ? "stretch" : "fill";
                obj["background_opacity"] = Math.Round(_backgroundOpacity, 2);
            }
            return obj.ToString(Formatting.None);
        }

        private static async Task ShowMessageAsync(string title, string message)
        {
            try
            {
                var d = new ContentDialog { Title = title, Content = message ?? "", CloseButtonText = "OK" };
                await d.ShowAsync();
            }
            catch { }
        }

        // ── HSV color picker ──────────────────────────────────────────────────

        /// <summary>
        /// Hue/saturation wheel with a brightness slider and, for bubbles, an opacity slider.
        /// Every control edits one component of the same color and they all emit through
        /// <see cref="Emit"/>, so adjusting the hue never resets the opacity.
        /// </summary>
        private sealed class HsvColorPicker
        {
            private const double WheelSize = 180;
            private const int BitmapSize = 256;
            private static WriteableBitmap _wheelBitmap;

            private double _hue, _sat, _value, _alpha;
            private readonly Grid _wheel;
            private readonly Ellipse _darkness;
            private readonly Ellipse _indicator;
            private readonly TranslateTransform _indicatorPos = new TranslateTransform();
            private readonly TextBlock _valueLabel;
            private readonly TextBlock _alphaLabel;
            private readonly Border _swatch;
            private readonly TextBlock _hex;
            private bool _dragging;

            public StackPanel Root { get; }
            public event EventHandler<Color> ColorChanged;

            public HsvColorPicker(Color initial, bool showOpacity)
            {
                ColorToHsv(initial, out _hue, out _sat, out _value);
                _alpha = showOpacity ? Math.Max(0.1, initial.A / 255.0) : initial.A / 255.0;

                var textSecondary = (Brush)Application.Current.Resources["TextSecondaryBrush"];

                Root = new StackPanel { HorizontalAlignment = HorizontalAlignment.Stretch };

                // Wheel
                _wheel = new Grid
                {
                    Width = WheelSize, Height = WheelSize,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Background = new SolidColorBrush(Colors.Transparent),
                    // Keep touch drags on the wheel instead of scrolling the page
                    ManipulationMode = ManipulationModes.None
                };
                _wheel.Children.Add(new Image { Source = GetWheelBitmap(), Stretch = Stretch.Fill });
                _darkness = new Ellipse { Fill = new SolidColorBrush(Colors.Black), IsHitTestVisible = false };
                _wheel.Children.Add(_darkness);
                _indicator = new Ellipse
                {
                    Width = 18, Height = 18,
                    Fill = new SolidColorBrush(Colors.White),
                    Stroke = new SolidColorBrush(Colors.Black),
                    StrokeThickness = 1.5,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    IsHitTestVisible = false,
                    RenderTransform = _indicatorPos
                };
                _wheel.Children.Add(_indicator);
                _wheel.PointerPressed += OnWheelPressed;
                _wheel.PointerMoved += OnWheelMoved;
                _wheel.PointerReleased += OnWheelReleased;
                _wheel.PointerCanceled += OnWheelReleased;
                _wheel.PointerCaptureLost += OnWheelReleased;
                Root.Children.Add(_wheel);

                // Brightness
                var valueSlider = new Slider { Minimum = 0, Maximum = 100, StepFrequency = 1, Value = _value * 100 };
                valueSlider.ValueChanged += (s, e) => { _value = e.NewValue / 100.0; Emit(); };
                Root.Children.Add(BuildSliderRow("Brightness", valueSlider, out _valueLabel, textSecondary));

                // Opacity — only where translucency is meaningful (message bubbles).
                // Floored at 10% rather than 0: a fully invisible bubble reads as a bug,
                // and the parser treats alpha 0 as "unset" anyway.
                if (showOpacity)
                {
                    var alphaSlider = new Slider { Minimum = 10, Maximum = 100, StepFrequency = 1, Value = _alpha * 100 };
                    alphaSlider.ValueChanged += (s, e) => { _alpha = e.NewValue / 100.0; Emit(); };
                    Root.Children.Add(BuildSliderRow("Opacity", alphaSlider, out _alphaLabel, textSecondary));
                }

                // Swatch + hex
                _swatch = new Border
                {
                    Width = 36, Height = 36,
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(1),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF))
                };
                _hex = new TextBlock
                {
                    FontSize = 12, Foreground = textSecondary,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 0, 0)
                };
                var swatchRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
                swatchRow.Children.Add(_swatch);
                swatchRow.Children.Add(_hex);
                Root.Children.Add(swatchRow);

                UpdateVisuals();
            }

            private static FrameworkElement BuildSliderRow(string label, Slider slider, out TextBlock valueLabel, Brush labelBrush)
            {
                var grid = new Grid { Margin = new Thickness(0, 8, 0, 0) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
                var name = new TextBlock { Text = label, FontSize = 11, Foreground = labelBrush, VerticalAlignment = VerticalAlignment.Center };
                valueLabel = new TextBlock
                {
                    FontSize = 11, Foreground = labelBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Right
                };
                slider.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(slider, 1);
                Grid.SetColumn(valueLabel, 2);
                grid.Children.Add(name);
                grid.Children.Add(slider);
                grid.Children.Add(valueLabel);
                return grid;
            }

            private Color CurrentColor()
            {
                int a = (int)Math.Round(_alpha * 255);
                if (a < 0) a = 0;
                if (a > 255) a = 255;
                return HsvToColor(_hue, _sat, _value, (byte)a);
            }

            private void Emit()
            {
                UpdateVisuals();
                ColorChanged?.Invoke(this, CurrentColor());
            }

            private void UpdateVisuals()
            {
                _darkness.Opacity = 1 - _value;
                double r = WheelSize / 2;
                double angle = _hue * Math.PI / 180.0;
                _indicatorPos.X = r + _sat * r * Math.Cos(angle) - _indicator.Width / 2;
                _indicatorPos.Y = r + _sat * r * Math.Sin(angle) - _indicator.Height / 2;
                _valueLabel.Text = (int)Math.Round(_value * 100) + "%";
                if (_alphaLabel != null) _alphaLabel.Text = (int)Math.Round(_alpha * 100) + "%";
                var color = CurrentColor();
                _swatch.Background = new SolidColorBrush(color);
                _hex.Text = StThemeParser.ToHexLabel(color);
            }

            // Pointer handling: tap or drag anywhere on the wheel picks hue + saturation

            private void OnWheelPressed(object sender, PointerRoutedEventArgs e)
            {
                _dragging = _wheel.CapturePointer(e.Pointer);
                ProcessWheelTouch(e.GetCurrentPoint(_wheel).Position);
                e.Handled = true;
            }

            private void OnWheelMoved(object sender, PointerRoutedEventArgs e)
            {
                if (!_dragging) return;
                ProcessWheelTouch(e.GetCurrentPoint(_wheel).Position);
                e.Handled = true;
            }

            private void OnWheelReleased(object sender, PointerRoutedEventArgs e)
            {
                if (!_dragging) return;
                _dragging = false;
                _wheel.ReleasePointerCapture(e.Pointer);
            }

            private void ProcessWheelTouch(Point p)
            {
                double r = WheelSize / 2;
                double dx = p.X - r, dy = p.Y - r;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                _hue = (Math.Atan2(dy, dx) * 180.0 / Math.PI + 360.0) % 360.0;
                _sat = Math.Max(0, Math.Min(1, dist / r));
                Emit();
            }

            // Wheel bitmap: hue around the circle, saturation outward, full brightness

            private static WriteableBitmap GetWheelBitmap()
            {
                if (_wheelBitmap != null) return _wheelBitmap;
                int size = BitmapSize;
                var pixels = new byte[size * size * 4];   // BGRA, premultiplied (alpha is 0 or 255)
                double c = size / 2.0, r = c;
                for (int y = 0; y < size; y++)
                {
                    for (int x = 0; x < size; x++)
                    {
                        double dx = x + 0.5 - c, dy = y + 0.5 - c;
                        double dist = Math.Sqrt(dx * dx + dy * dy);
                        if (dist > r) continue;
                        double hue = (Math.Atan2(dy, dx) * 180.0 / Math.PI + 360.0) % 360.0;
                        var col = HsvToColor(hue, Math.Min(1, dist / r), 1, 255);
                        int i = (y * size + x) * 4;
                        pixels[i] = col.B;
                        pixels[i + 1] = col.G;
                        pixels[i + 2] = col.R;
                        pixels[i + 3] = 255;
                    }
                }
                var bmp = new WriteableBitmap(size, size);
                using (var stream = bmp.PixelBuffer.AsStream())
                    stream.Write(pixels, 0, pixels.Length);
                bmp.Invalidate();
                _wheelBitmap = bmp;
                return bmp;
            }

            private static Color HsvToColor(double h, double s, double v, byte a)
            {
                h = ((h % 360) + 360) % 360;
                double c = v * s;
                double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
                double m = v - c;
                double r, g, b;
                if (h < 60)       { r = c; g = x; b = 0; }
                else if (h < 120) { r = x; g = c; b = 0; }
                else if (h < 180) { r = 0; g = c; b = x; }
                else if (h < 240) { r = 0; g = x; b = c; }
                else if (h < 300) { r = x; g = 0; b = c; }
                else              { r = c; g = 0; b = x; }
                return Color.FromArgb(a,
                    (byte)Math.Round((r + m) * 255),
                    (byte)Math.Round((g + m) * 255),
                    (byte)Math.Round((b + m) * 255));
            }

            private static void ColorToHsv(Color color, out double h, out double s, out double v)
            {
                double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
                double max = Math.Max(r, Math.Max(g, b));
                double min = Math.Min(r, Math.Min(g, b));
                double delta = max - min;
                v = max;
                s = max <= 0 ? 0 : delta / max;
                if (delta <= 0) h = 0;
                else if (max == r) h = 60 * (((g - b) / delta) % 6);
                else if (max == g) h = 60 * ((b - r) / delta + 2);
                else h = 60 * ((r - g) / delta + 4);
                if (h < 0) h += 360;
            }
        }
    }
}
