using System;
using System.Threading.Tasks;
using PocketTavern.UWP.Data;
using PocketTavern.UWP.ViewModels;
using Windows.Storage.Pickers;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;

namespace PocketTavern.UWP.Views
{
    public sealed partial class WorldInfoPage : Page
    {
        private readonly WorldInfoViewModel _vm = new WorldInfoViewModel();
        private bool _busy;

        public WorldInfoPage() { this.InitializeComponent(); }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            try { await ReloadAsync(); }
            catch (Exception ex) { await ShowErrorAsync(ex.Message); }
        }

        private async Task ReloadAsync()
        {
            await _vm.LoadAsync();
            WorldsList.ItemsSource = null;
            WorldsList.ItemsSource = _vm.Items;
            EmptyState.Visibility = _vm.Items.Count == 0
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnBackClick(object sender, RoutedEventArgs e) => App.Navigation.GoBack();

        private async void OnRefreshClick(object sender, RoutedEventArgs e)
        {
            try { await ReloadAsync(); }
            catch (Exception ex) { await ShowErrorAsync(ex.Message); }
        }

        private void OnOpenLorebookClick(object sender, RoutedEventArgs e)
        {
            var item = (sender as Button)?.Tag as WorldInfoItem;
            if (item == null) return;
            App.Navigation.NavigateToLorebookEntries(item.Name);
        }

        private void OnLorebookClicked(object sender, ItemClickEventArgs e)
        {
            var item = e.ClickedItem as WorldInfoItem;
            if (item == null) return;
            App.Navigation.NavigateToLorebookEntries(item.Name);
        }

        /// <summary>
        /// "New lorebook": name dialog that stays open and shows the reason when the name is
        /// blank or already taken. The new lorebook opens afterwards.
        /// </summary>
        private async void OnNewLorebookClick(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            _busy = true;
            try
            {
                var nameBox = new TextBox
                {
                    PlaceholderText = "Lorebook name",
                    Header = "Name"
                };
                var errorText = new TextBlock
                {
                    Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xE0, 0x52, 0x52)),
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 12,
                    Margin = new Thickness(0, 6, 0, 0),
                    Visibility = Visibility.Collapsed
                };
                var panel = new StackPanel();
                panel.Children.Add(nameBox);
                panel.Children.Add(errorText);

                var dialog = new ContentDialog
                {
                    Title = "New Lorebook",
                    Content = panel,
                    PrimaryButtonText = "Create",
                    CloseButtonText = "Cancel",
                    IsPrimaryButtonEnabled = false,
                    RequestedTheme = ElementTheme.Dark
                };
                nameBox.TextChanged += (s, a) =>
                    dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(nameBox.Text);

                string created = null;
                dialog.PrimaryButtonClick += async (s, a) =>
                {
                    var deferral = a.GetDeferral();
                    try
                    {
                        created = await _vm.CreateLorebookAsync(nameBox.Text);
                    }
                    catch (Exception ex)
                    {
                        // Keep the dialog open and say why
                        a.Cancel = true;
                        errorText.Text = ex.Message;
                        errorText.Visibility = Visibility.Visible;
                    }
                    finally
                    {
                        deferral.Complete();
                    }
                };

                if (await dialog.ShowAsync() != ContentDialogResult.Primary || created == null) return;

                await ReloadAsync();
                App.Navigation.NavigateToLorebookEntries(created);
            }
            catch (Exception ex)
            {
                await ShowErrorAsync(ex.Message);
            }
            finally
            {
                _busy = false;
            }
        }

        /// <summary>
        /// Import a lorebook file. It always lands as a new lorebook (renamed if the name is
        /// taken) and is opened, so the user sees what was imported and under which name.
        /// </summary>
        private async void OnImportLorebookClick(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            _busy = true;
            try
            {
                var picker = new FileOpenPicker
                {
                    ViewMode = PickerViewMode.List,
                    SuggestedStartLocation = PickerLocationId.Downloads
                };
                picker.FileTypeFilter.Add(".json");
                picker.FileTypeFilter.Add("*");

                var file = await picker.PickSingleFileAsync();
                if (file == null) return;

                string saved;
                try
                {
                    var bytes = await CharacterStorage.ReadStorageFileAsync(file);
                    saved = await _vm.ImportAsync(file.Name, bytes);
                }
                catch (Exception ex)
                {
                    await ShowErrorAsync("Import failed: " + ex.Message);
                    return;
                }

                await ReloadAsync();
                App.Navigation.NavigateToLorebookEntries(saved);
            }
            catch (Exception ex)
            {
                await ShowErrorAsync(ex.Message);
            }
            finally
            {
                _busy = false;
            }
        }

        private async void OnDeleteLorebookClick(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            var item = (sender as Button)?.Tag as WorldInfoItem;
            if (item == null) return;
            _busy = true;
            try
            {
                var dialog = new ContentDialog
                {
                    Title = "Delete Lorebook",
                    Content = new TextBlock
                    {
                        Text = "Delete \"" + item.Name + "\"? This cannot be undone.",
                        TextWrapping = TextWrapping.Wrap
                    },
                    PrimaryButtonText = "Delete",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close,
                    RequestedTheme = ElementTheme.Dark
                };
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
                await _vm.DeleteLorebookAsync(item.Name);
                await ReloadAsync();
            }
            catch (Exception ex)
            {
                await ShowErrorAsync(ex.Message);
            }
            finally
            {
                _busy = false;
            }
        }

        private static async Task ShowErrorAsync(string message)
        {
            try
            {
                var dialog = new ContentDialog
                {
                    Title = "Error",
                    Content = new TextBlock { Text = message ?? "", TextWrapping = TextWrapping.Wrap },
                    CloseButtonText = "OK",
                    RequestedTheme = ElementTheme.Dark
                };
                await dialog.ShowAsync();
            }
            catch { }
        }
    }
}
