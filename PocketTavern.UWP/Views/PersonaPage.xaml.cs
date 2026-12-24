using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.UI;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;
using Windows.UI.Xaml.Shapes;
using PocketTavern.UWP.Data;
using PocketTavern.UWP.Models;
using PocketTavern.UWP.Services;
using PocketTavern.UWP.ViewModels;

namespace PocketTavern.UWP.Views
{
    public sealed partial class PersonaPage : Page
    {
        private const int MaxPickedImageBytes = 20 * 1024 * 1024;

        private readonly PersonaViewModel _vm = new PersonaViewModel();

        // Editor state
        private bool _editorOpen;
        private Persona _editing;          // null while creating
        private byte[] _pickedPng;         // a freshly picked / generated image, not yet saved
        private bool _busy;
        private CancellationTokenSource _genCts;
        private int _listVersion;

        public PersonaPage() { this.InitializeComponent(); }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            try
            {
                ShowList();
                await ReloadAsync();
                await LoadStatsAsync();
            }
            catch (Exception ex)
            {
                ShowMessage("Failed to load personas: " + ex.Message);
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            try { _genCts?.Cancel(); } catch { }
        }

        // ── Roster ───────────────────────────────────────────────────────────────

        private async Task ReloadAsync()
        {
            LoadingBar.Visibility = Visibility.Visible;
            try { await _vm.LoadAsync(); }
            finally { LoadingBar.Visibility = Visibility.Collapsed; }
            await RebuildListAsync();
        }

        private async Task RebuildListAsync()
        {
            int version = ++_listVersion;
            PersonaList.Children.Clear();
            var personas = _vm.Personas;
            EmptyState.Visibility = personas.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (personas.Count == 0) return;

            var pending = new System.Collections.Generic.List<Ellipse>();
            var pendingFor = new System.Collections.Generic.List<Persona>();

            var selected = _vm.SelectedPersona;
            if (selected != null)
            {
                Ellipse avatar;
                PersonaList.Children.Add(BuildCurrentCard(selected, out avatar));
                pending.Add(avatar);
                pendingFor.Add(selected);
            }

            PersonaList.Children.Add(new TextBlock
            {
                Text = "All Personas",
                Foreground = (Brush)Application.Current.Resources["TextSecondaryBrush"],
                FontSize = 13,
                Margin = new Thickness(0, 16, 0, 8)
            });

            foreach (var p in personas)
            {
                Ellipse avatar;
                PersonaList.Children.Add(BuildRow(p, out avatar));
                pending.Add(avatar);
                pendingFor.Add(p);
            }

            // Avatars load after the rows are on screen
            for (int i = 0; i < pending.Count; i++)
            {
                if (pendingFor[i].AvatarPath == null) continue;
                try
                {
                    var bytes = await _vm.ReadAvatarAsync(pendingFor[i]);
                    if (version != _listVersion) return;
                    var bmp = await LoadBitmapAsync(bytes);
                    if (version != _listVersion) return;
                    if (bmp != null)
                    {
                        pending[i].Fill = new ImageBrush { ImageSource = bmp, Stretch = Stretch.UniformToFill };
                        pending[i].Visibility = Visibility.Visible;
                    }
                }
                catch { }
            }
        }

        private static Brush Res(string key) => (Brush)Application.Current.Resources[key];

        private Grid BuildAvatar(Persona p, double size, out Ellipse image)
        {
            var grid = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
            grid.Children.Add(new Ellipse { Width = size, Height = size, Fill = Res("BackgroundSurfaceBrush") });
            grid.Children.Add(new TextBlock
            {
                Text = !string.IsNullOrEmpty(p.Name) ? p.Name.Substring(0, 1).ToUpper() : "U",
                FontSize = size * 0.4,
                FontWeight = FontWeights.Bold,
                Foreground = Res("AccentPrimaryBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
            image = new Ellipse { Width = size, Height = size, Visibility = Visibility.Collapsed };
            grid.Children.Add(image);
            return grid;
        }

        private Button BuildEditButton(Persona p)
        {
            var btn = new Button
            {
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                Foreground = Res("TextSecondaryBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(10),
                Tag = p,
                Content = new TextBlock { Text = "\uE70F", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 16 }
            };
            btn.Click += OnEditClick;
            return btn;
        }

        private UIElement BuildCurrentCard(Persona p, out Ellipse avatar)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var av = BuildAvatar(p, 64, out avatar);
            grid.Children.Add(av);

            var text = new StackPanel { Margin = new Thickness(14, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = "Current Persona", FontSize = 12, Foreground = Res("AccentPrimaryBrush") });
            text.Children.Add(new TextBlock
            {
                Text = p.Name,
                FontSize = 20,
                FontWeight = FontWeights.Bold,
                Foreground = Res("TextPrimaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (!string.IsNullOrWhiteSpace(p.Description))
            {
                text.Children.Add(new TextBlock
                {
                    Text = p.Description,
                    FontSize = 12,
                    Foreground = Res("TextSecondaryBrush"),
                    TextWrapping = TextWrapping.Wrap,
                    MaxLines = 2,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);

            var edit = BuildEditButton(p);
            Grid.SetColumn(edit, 2);
            grid.Children.Add(edit);

            return new Border
            {
                Background = Res("BackgroundCardBrush"),
                BorderBrush = Res("AccentPrimaryBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 12, 6, 12),
                Child = grid
            };
        }

        private UIElement BuildRow(Persona p, out Ellipse avatar)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var av = BuildAvatar(p, 44, out avatar);
            grid.Children.Add(av);

            var text = new StackPanel { Margin = new Thickness(12, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
            var nameRow = new StackPanel { Orientation = Orientation.Horizontal };
            nameRow.Children.Add(new TextBlock
            {
                Text = p.Name,
                FontSize = 16,
                FontWeight = p.IsSelected ? FontWeights.Bold : FontWeights.Normal,
                Foreground = Res("TextPrimaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (p.IsSelected)
            {
                nameRow.Children.Add(new TextBlock
                {
                    Text = "\uE73E",
                    FontFamily = new FontFamily("Segoe MDL2 Assets"),
                    FontSize = 14,
                    Foreground = Res("AccentPrimaryBrush"),
                    Margin = new Thickness(8, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            text.Children.Add(nameRow);
            if (!string.IsNullOrWhiteSpace(p.Description))
            {
                text.Children.Add(new TextBlock
                {
                    Text = p.Description,
                    FontSize = 12,
                    Foreground = Res("TextSecondaryBrush"),
                    TextWrapping = TextWrapping.NoWrap,
                    MaxLines = 1,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);

            var edit = BuildEditButton(p);
            Grid.SetColumn(edit, 2);
            grid.Children.Add(edit);

            var border = new Border
            {
                Background = Res("BackgroundCardBrush"),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 8, 4, 8),
                Margin = new Thickness(0, 0, 0, 8),
                Tag = p,
                Child = grid
            };
            border.Tapped += OnRowTapped;
            return border;
        }

        private async void OnRowTapped(object sender, TappedRoutedEventArgs e)
        {
            try
            {
                var p = (sender as FrameworkElement)?.Tag as Persona;
                if (p == null || p.IsSelected || _busy) return;
                await _vm.SelectAsync(p.AvatarId);
                HideMessage();
                await RebuildListAsync();
            }
            catch (Exception ex)
            {
                ShowMessage("Failed to select persona: " + ex.Message);
            }
        }

        private async void OnRefreshClick(object sender, RoutedEventArgs e)
        {
            try
            {
                HideMessage();
                await ReloadAsync();
                await LoadStatsAsync();
            }
            catch (Exception ex)
            {
                ShowMessage("Failed to load personas: " + ex.Message);
            }
        }

        private void ShowMessage(string text)
        {
            MessageText.Text = text ?? "";
            MessageBorder.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void HideMessage() => MessageBorder.Visibility = Visibility.Collapsed;

        // ── Mode switching ───────────────────────────────────────────────────────

        private void ShowList()
        {
            try { _genCts?.Cancel(); } catch { }
            _editorOpen = false;
            _editing = null;
            _pickedPng = null;
            TitleText.Text = "Personas";
            EditorPanel.Visibility = Visibility.Collapsed;
            ListPanel.Visibility = Visibility.Visible;
            SaveButton.Visibility = Visibility.Collapsed;
            RefreshButton.Visibility = Visibility.Visible;
            NewButton.Visibility = Visibility.Visible;
        }

        private async Task ShowEditorAsync(Persona persona)
        {
            _editorOpen = true;
            _editing = persona;
            _pickedPng = null;
            bool creating = persona == null;

            TitleText.Text = creating ? "Create Persona" : "Edit " + persona.Name;
            SaveButtonText.Text = creating ? "Create" : "Save";
            DescLabel.Text = creating ? "Description (optional)" : "Description";

            NameBox.Text = creating ? "" : persona.Name;
            DescBox.Text = creating ? "" : persona.Description;
            int position = creating ? 0 : (int)persona.Position;
            PositionCombo.SelectedIndex = position;
            DepthBox.Text = (creating ? 2 : persona.Depth).ToString();
            RoleCombo.SelectedIndex = creating ? 0 : (int)persona.Role;
            DepthRow.Visibility = position == 1 ? Visibility.Visible : Visibility.Collapsed;

            LorebookCombo.Items.Clear();
            LorebookCombo.Items.Add("None");
            int lorebookIndex = 0;
            foreach (var name in _vm.Lorebooks)
            {
                LorebookCombo.Items.Add(name);
                if (!creating && string.Equals(name, persona.Lorebook, StringComparison.OrdinalIgnoreCase))
                    lorebookIndex = LorebookCombo.Items.Count - 1;
            }
            LorebookCombo.SelectedIndex = lorebookIndex;

            DeleteButton.Visibility = creating ? Visibility.Collapsed : Visibility.Visible;
            RotateButton.Visibility = Visibility.Collapsed;
            EditorError.Visibility = Visibility.Collapsed;
            SavingBar.Visibility = Visibility.Collapsed;
            GenPromptBox.Text = "";
            SetGenerating(false);

            bool canGenerate = false;
            if (creating)
            {
                try { canGenerate = new ImageGenService(App.Settings).IsActiveBackendConfigured(); }
                catch { }
            }
            GeneratePanel.Visibility = canGenerate ? Visibility.Visible : Visibility.Collapsed;

            ListPanel.Visibility = Visibility.Collapsed;
            EditorPanel.Visibility = Visibility.Visible;
            RefreshButton.Visibility = Visibility.Collapsed;
            NewButton.Visibility = Visibility.Collapsed;
            SaveButton.Visibility = Visibility.Visible;
            EditorPanel.ChangeView(null, 0, null, true);

            // The avatar on disk, if this persona has one
            await ShowEditorAvatarAsync(null);
            if (!creating && persona.AvatarPath != null)
            {
                var bytes = await _vm.ReadAvatarAsync(persona);
                if (_editorOpen && _editing == persona && _pickedPng == null)
                    await ShowEditorAvatarAsync(bytes);
            }
        }

        private async Task ShowEditorAvatarAsync(byte[] bytes)
        {
            var bmp = await LoadBitmapAsync(bytes);
            if (bmp != null)
            {
                EditAvatarEllipse.Fill = new ImageBrush { ImageSource = bmp, Stretch = Stretch.UniformToFill };
                EditAvatarEllipse.Visibility = Visibility.Visible;
                EditAvatarPlaceholder.Visibility = Visibility.Collapsed;
            }
            else
            {
                EditAvatarEllipse.Fill = null;
                EditAvatarEllipse.Visibility = Visibility.Collapsed;
                EditAvatarPlaceholder.Visibility = Visibility.Visible;
            }
        }

        private static async Task<BitmapImage> LoadBitmapAsync(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return null;
            try
            {
                using (var stream = new InMemoryRandomAccessStream())
                {
                    await stream.WriteAsync(bytes.AsBuffer());
                    stream.Seek(0);
                    var bmp = new BitmapImage();
                    await bmp.SetSourceAsync(stream);
                    return bmp;
                }
            }
            catch
            {
                return null;
            }
        }

        private void ShowEditorError(string text)
        {
            EditorError.Text = text ?? "";
            EditorError.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void OnBackClick(object sender, RoutedEventArgs e)
        {
            if (_editorOpen)
            {
                if (_busy) return;
                ShowList();
            }
            else
            {
                App.Navigation.GoBack();
            }
        }

        private async void OnNewClick(object sender, RoutedEventArgs e)
        {
            try
            {
                HideMessage();
                await ShowEditorAsync(null);
            }
            catch (Exception ex)
            {
                ShowMessage(ex.Message);
            }
        }

        private async void OnEditClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var p = (sender as FrameworkElement)?.Tag as Persona;
                if (p == null) return;
                HideMessage();
                await ShowEditorAsync(p);
            }
            catch (Exception ex)
            {
                ShowMessage(ex.Message);
            }
        }

        private void OnPositionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (DepthRow == null) return;
            DepthRow.Visibility = PositionCombo.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        }

        // ── Avatar ───────────────────────────────────────────────────────────────

        private async void OnAvatarTapped(object sender, TappedRoutedEventArgs e)
        {
            try { await PickImageAsync(); }
            catch (Exception ex) { ShowEditorError("Failed to load image: " + ex.Message); }
        }

        private async void OnSelectImageClick(object sender, RoutedEventArgs e)
        {
            try { await PickImageAsync(); }
            catch (Exception ex) { ShowEditorError("Failed to load image: " + ex.Message); }
        }

        private async Task PickImageAsync()
        {
            if (_busy) return;
            var picker = new FileOpenPicker
            {
                ViewMode = PickerViewMode.Thumbnail,
                SuggestedStartLocation = PickerLocationId.PicturesLibrary
            };
            picker.FileTypeFilter.Add(".png");
            picker.FileTypeFilter.Add(".jpg");
            picker.FileTypeFilter.Add(".jpeg");
            picker.FileTypeFilter.Add(".webp");

            var file = await picker.PickSingleFileAsync();
            if (file == null || !_editorOpen) return;

            var props = await file.GetBasicPropertiesAsync();
            if (props.Size > (ulong)MaxPickedImageBytes)
            {
                ShowEditorError("That image is too large");
                return;
            }
            var buffer = await FileIO.ReadBufferAsync(file);
            var raw = buffer.ToArray();

            // Phone photos carry their rotation in EXIF; bake it in so the avatar is upright
            var png = await ImageUtil.NormalizeToPngAsync(raw);
            if (png == null)
            {
                ShowEditorError("Could not read that image");
                return;
            }
            if (!_editorOpen) return;
            _pickedPng = png;
            ShowEditorError(null);
            RotateButton.Visibility = Visibility.Visible;
            await ShowEditorAvatarAsync(png);
        }

        private async void OnRotateClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_pickedPng == null || _busy) return;
                var rotated = await ImageUtil.RotateAsync(_pickedPng, 90);
                if (rotated == null || !_editorOpen) return;
                _pickedPng = rotated;
                await ShowEditorAvatarAsync(rotated);
            }
            catch (Exception ex)
            {
                ShowEditorError("Failed to rotate image: " + ex.Message);
            }
        }

        // ── Avatar generation ────────────────────────────────────────────────────

        private void SetGenerating(bool generating)
        {
            GenProgress.IsIndeterminate = generating;
            GenProgress.Visibility = generating ? Visibility.Visible : Visibility.Collapsed;
            GenerateButton.IsEnabled = !generating;
            CancelGenButton.Visibility = generating ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void OnGenerateClick(object sender, RoutedEventArgs e)
        {
            if (_genCts != null) return;
            var cts = new CancellationTokenSource();
            try
            {
                var prompt = (GenPromptBox.Text ?? "").Trim();
                if (prompt.Length == 0)
                {
                    ShowEditorError("Please enter a prompt");
                    return;
                }
                ShowEditorError(null);
                _genCts = cts;
                SetGenerating(true);

                var imgSvc = new ImageGenService(App.Settings);
                var genParams = imgSvc.BuildParams(prompt);
                string resultBase64 = null;
                string error = null;
                var progress = new SyncProgress<GenerationState>(s =>
                {
                    var done = s as GenerationState.Complete;
                    if (done != null) resultBase64 = done.ImageBase64;
                    var failed = s as GenerationState.Error;
                    if (failed != null) error = failed.Message;
                });
                await imgSvc.GenerateAsync(genParams, progress, cts.Token);

                if (cts.IsCancellationRequested || !_editorOpen) return;
                if (string.IsNullOrEmpty(resultBase64))
                {
                    ShowEditorError(string.IsNullOrEmpty(error) ? "Image generation failed" : error);
                    return;
                }
                var comma = resultBase64.StartsWith("data:", StringComparison.Ordinal) ? resultBase64.IndexOf(',') : -1;
                var raw = Convert.FromBase64String(comma >= 0 ? resultBase64.Substring(comma + 1) : resultBase64);
                var png = await ImageUtil.NormalizeToPngAsync(raw);
                if (png == null)
                {
                    ShowEditorError("Could not read the generated image");
                    return;
                }
                if (cts.IsCancellationRequested || !_editorOpen) return;
                _pickedPng = png;
                RotateButton.Visibility = Visibility.Visible;
                await ShowEditorAvatarAsync(png);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!cts.IsCancellationRequested) ShowEditorError("Image generation failed: " + ex.Message);
            }
            finally
            {
                if (_genCts == cts) _genCts = null;
                cts.Dispose();
                SetGenerating(false);
            }
        }

        private async void OnCancelGenerateClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var cts = _genCts;
                if (cts == null) return;
                cts.Cancel();
                await new ImageGenService(App.Settings).InterruptAsync();
            }
            catch { }
        }

        private sealed class SyncProgress<T> : IProgress<T>
        {
            private readonly Action<T> _callback;
            public SyncProgress(Action<T> callback) { _callback = callback; }
            void IProgress<T>.Report(T value) => _callback(value);
        }

        // ── Save / delete ────────────────────────────────────────────────────────

        private async void OnSaveClick(object sender, RoutedEventArgs e)
        {
            if (_busy || !_editorOpen) return;
            _busy = true;
            SavingBar.Visibility = Visibility.Visible;
            try
            {
                var name = (NameBox.Text ?? "").Trim();
                if (name.Length == 0)
                {
                    ShowEditorError("Please enter a name");
                    return;
                }
                int position = PositionCombo.SelectedIndex < 0 ? 0 : PositionCombo.SelectedIndex;
                int role = RoleCombo.SelectedIndex < 0 ? 0 : RoleCombo.SelectedIndex;
                int depth;
                if (!int.TryParse((DepthBox.Text ?? "").Trim(), out depth))
                    depth = _editing != null ? _editing.Depth : 2;
                string lorebook = LorebookCombo.SelectedIndex > 0 ? LorebookCombo.SelectedItem as string : "";

                string message;
                if (_editing == null)
                {
                    await _vm.CreateAsync(name, DescBox.Text, position, depth, role, lorebook, _pickedPng);
                    message = "Persona \"" + name + "\" created";
                }
                else
                {
                    // _pickedPng stays null unless a new image was chosen, which leaves the avatar as it is
                    await _vm.SaveEditAsync(_editing.AvatarId, name, DescBox.Text, position, depth, role, lorebook, _pickedPng);
                    message = "Persona updated";
                }
                ShowList();
                ShowMessage(message);
                await RebuildListAsync();
            }
            catch (Exception ex)
            {
                ShowEditorError(_editing == null ? "Failed to create persona: " + ex.Message
                                                 : "Failed to update persona: " + ex.Message);
            }
            finally
            {
                _busy = false;
                SavingBar.Visibility = Visibility.Collapsed;
            }
        }

        private async void OnDeleteClick(object sender, RoutedEventArgs e)
        {
            if (_busy || _editing == null) return;
            try
            {
                var target = _editing;
                if (_vm.Personas.Count <= 1)
                {
                    ShowEditorError("Cannot delete the last persona");
                    return;
                }
                var dlg = new ContentDialog
                {
                    Title = "Delete Persona",
                    Content = "Delete \"" + target.Name + "\"? This cannot be undone.",
                    PrimaryButtonText = "Delete",
                    CloseButtonText = "Cancel",
                    RequestedTheme = ElementTheme.Dark
                };
                if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;

                _busy = true;
                try { await _vm.DeleteAsync(target.AvatarId); }
                finally { _busy = false; }
                ShowList();
                ShowMessage("Persona deleted");
                await RebuildListAsync();
            }
            catch (Exception ex)
            {
                ShowEditorError("Failed to delete persona: " + ex.Message);
            }
        }

        // ── Stats ────────────────────────────────────────────────────────────────

        private async Task LoadStatsAsync()
        {
            try
            {
                var chars = await App.Characters.GetAllCharactersAsync();
                CharCountText.Text = chars.Count.ToString();

                var chatDir = System.IO.Path.Combine(ApplicationData.Current.LocalFolder.Path, "chats");
                var counts = await IoTask.Run(() =>
                {
                    int totalChats = 0;
                    int totalMessages = 0;
                    if (Directory.Exists(chatDir))
                    {
                        foreach (var charDir in Directory.GetDirectories(chatDir))
                        {
                            var files = Directory.GetFiles(charDir, "*.jsonl")
                                .Concat(Directory.GetFiles(charDir, "*.json")).ToList();
                            totalChats += files.Count;
                            foreach (var f in files)
                            {
                                try
                                {
                                    totalMessages += File.ReadLines(f).Count(l => !string.IsNullOrWhiteSpace(l)
                                        && l.IndexOf("\"user_name\"", StringComparison.Ordinal) < 0
                                        && l.IndexOf("\"character_name\"", StringComparison.Ordinal) < 0);
                                }
                                catch { }
                            }
                        }
                    }
                    return new[] { totalChats, totalMessages };
                });

                ChatCountText.Text = counts[0].ToString();
                MsgCountText.Text = counts[1].ToString();
            }
            catch { }
        }
    }
}
