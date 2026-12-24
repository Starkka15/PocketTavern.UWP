using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Windows.Storage;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;
using PocketTavern.UWP.Data;
using PocketTavern.UWP.Services;

namespace PocketTavern.UWP.Views
{
    public class StorageItemViewModel
    {
        public string Name { get; set; }
        public string FullPath { get; set; }
        public string Icon { get; set; }
        public string Detail { get; set; }
        public string Size { get; set; }
        public bool IsDirectory { get; set; }
    }

    /// <summary>
    /// One character, cross-referenced between the files on disk and the database index.
    /// Mirrors Android's CharacterStorage.CharacterFileInfo.
    /// </summary>
    public class CharacterFileInfoViewModel
    {
        /// <summary>File stem, e.g. "aria" for characters/aria.json.</summary>
        public string FileName { get; set; }
        public string DisplayName { get; set; }
        public long SizeBytes { get; set; }
        public bool ExistsOnDisk { get; set; }
        public bool InDatabase { get; set; }
        public string Icon { get; set; }
        public string Subtitle { get; set; }
        public Brush IconBrush { get; set; }
        public Brush SubtitleBrush { get; set; }
    }

    public sealed partial class StorageBrowserPage : Page
    {
        private static readonly Color ErrorColor = Color.FromArgb(255, 207, 102, 121);

        // File browser state
        private string _currentPath;
        private readonly ObservableCollection<StorageItemViewModel> _items
            = new ObservableCollection<StorageItemViewModel>();
        private string _localRoot;

        // Character storage state
        private readonly ObservableCollection<CharacterFileInfoViewModel> _characters
            = new ObservableCollection<CharacterFileInfoViewModel>();
        private string _charsDir;
        private string _avatarsDir;
        private bool _showFiles;
        private bool _busy;

        public StorageBrowserPage() { this.InitializeComponent(); }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            try
            {
                _localRoot = ApplicationData.Current.LocalFolder.Path;
                _currentPath = _localRoot;
                _charsDir = Path.Combine(_localRoot, "characters");
                _avatarsDir = Path.Combine(_charsDir, "avatars");

                FileList.ItemsSource = _items;
                CharacterList.ItemsSource = _characters;

                ApplyMode();
                await LoadCharactersAsync();
            }
            catch (Exception ex)
            {
                ShowMessage(ex.Message, isError: true);
            }
        }

        // ── View switch ──────────────────────────────────────────────────────

        private void ApplyMode()
        {
            var accent = (Brush)Application.Current.Resources["AccentPrimaryBrush"];
            var secondary = (Brush)Application.Current.Resources["TextSecondaryBrush"];
            var none = new SolidColorBrush(Colors.Transparent);

            CharactersTab.Foreground  = _showFiles ? secondary : accent;
            CharactersTab.BorderBrush = _showFiles ? none : accent;
            FilesTab.Foreground       = _showFiles ? accent : secondary;
            FilesTab.BorderBrush      = _showFiles ? accent : none;

            TitleLabel.Text = _showFiles ? "Storage Browser" : "Character Storage";
            ToolTipService.SetToolTip(RefreshButton, _showFiles ? "Refresh" : "Rescan");

            FileList.Visibility = _showFiles ? Visibility.Visible : Visibility.Collapsed;
            CharacterList.Visibility = _showFiles ? Visibility.Collapsed : Visibility.Visible;
            if (_showFiles) EmptyState.Visibility = Visibility.Collapsed;

            PathLabel.FontFamily = new FontFamily(_showFiles ? "Consolas" : "Segoe UI");
            if (_showFiles)
            {
                PathLabel.Text = DisplayPath(_currentPath);
                UpdateUpButton();
            }
            else
            {
                UpButton.Visibility = Visibility.Collapsed;
                UpdateCharacterSummary();
            }
        }

        private async void OnCharactersTabClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!_showFiles) return;
                _showFiles = false;
                HideMessage();
                ApplyMode();
                await LoadCharactersAsync();
            }
            catch (Exception ex)
            {
                ShowMessage(ex.Message, isError: true);
            }
        }

        private void OnFilesTabClick(object sender, RoutedEventArgs e)
        {
            if (_showFiles) return;
            _showFiles = true;
            HideMessage();
            ApplyMode();
            LoadDirectory(_currentPath);
        }

        // ── Character storage (Android StorageBrowserScreen parity) ──────────

        private void SetBusy(bool busy)
        {
            _busy = busy;
            BusyRing.IsActive = busy;
            BusyRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            RefreshButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>Lists every character known to the database or present on disk.</summary>
        private List<CharacterFileInfoViewModel> ListCharacterFileInfo()
        {
            var dbEntries = new Dictionary<string, CharacterEntity>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var entity in DatabaseHelper.Db.Table<CharacterEntity>().ToList())
                    if (!string.IsNullOrEmpty(entity.FileName))
                        dbEntries[entity.FileName] = entity;
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("StorageBrowser", "Could not read the character index", ex);
            }

            var diskFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(_charsDir))
                foreach (var file in Directory.GetFiles(_charsDir, "*.json"))
                    diskFiles[Path.GetFileNameWithoutExtension(file)] = file;

            var keys = new HashSet<string>(dbEntries.Keys, StringComparer.OrdinalIgnoreCase);
            foreach (var k in diskFiles.Keys) keys.Add(k);

            var accent = (Brush)Application.Current.Resources["AccentPrimaryBrush"];
            var secondary = (Brush)Application.Current.Resources["TextSecondaryBrush"];
            var error = new SolidColorBrush(ErrorColor);

            var result = new List<CharacterFileInfoViewModel>();
            foreach (var key in keys)
            {
                dbEntries.TryGetValue(key, out var entity);
                var onDisk = diskFiles.TryGetValue(key, out var jsonPath);

                long size = 0;
                if (onDisk)
                {
                    try
                    {
                        size = new FileInfo(jsonPath).Length;
                        var avatar = Path.Combine(_avatarsDir, key + ".png");
                        if (File.Exists(avatar)) size += new FileInfo(avatar).Length;
                    }
                    catch { }
                }

                var inDb = entity != null;
                string subtitle;
                if (!onDisk)
                    subtitle = "Missing from disk" + (inDb ? " · DB orphan" : "");
                else
                    subtitle = FormatCharacterBytes(size) + (inDb ? "" : " · Not indexed");

                result.Add(new CharacterFileInfoViewModel
                {
                    FileName      = key,
                    DisplayName   = !string.IsNullOrEmpty(entity?.Name) ? entity.Name : key,
                    SizeBytes     = size,
                    ExistsOnDisk  = onDisk,
                    InDatabase    = inDb,
                    Icon          = onDisk ? "\uE77B" : "\uE783",
                    Subtitle      = subtitle,
                    IconBrush     = onDisk ? accent : error,
                    SubtitleBrush = onDisk ? secondary : error
                });
            }

            return result.OrderBy(c => c.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private Task LoadCharactersAsync()
        {
            List<CharacterFileInfoViewModel> files;
            try
            {
                files = ListCharacterFileInfo();
            }
            catch (Exception ex)
            {
                files = new List<CharacterFileInfoViewModel>();
                ShowMessage(ex.Message, isError: true);
            }

            _characters.Clear();
            foreach (var f in files) _characters.Add(f);

            if (!_showFiles)
            {
                EmptyState.Visibility = _characters.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                CharacterList.Visibility = _characters.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
                UpdateCharacterSummary();
            }
            return Task.CompletedTask;
        }

        private void UpdateCharacterSummary()
        {
            if (_showFiles) return;
            var onDisk = _characters.Count(c => c.ExistsOnDisk);
            var total = _characters.Count;
            PathLabel.Text = total == 0 ? "" : $"{onDisk} on disk · {total} in index";
        }

        /// <summary>
        /// Rebuilds the database index from the character files on disk: every file is
        /// (re)indexed and rows whose file is gone are dropped. Mirrors Android rebuildIndex().
        /// </summary>
        private async Task RescanAsync()
        {
            if (_busy) return;
            SetBusy(true);
            HideMessage();
            try
            {
                var stems = Directory.Exists(_charsDir)
                    ? Directory.GetFiles(_charsDir, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)).ToList()
                    : new List<string>();

                var existing = new Dictionary<string, CharacterEntity>(StringComparer.OrdinalIgnoreCase);
                foreach (var entity in DatabaseHelper.Db.Table<CharacterEntity>().ToList())
                    if (!string.IsNullOrEmpty(entity.FileName))
                        existing[entity.FileName] = entity;

                var rebuilt = new List<CharacterEntity>();
                foreach (var stem in stems)
                {
                    try
                    {
                        var ch = await App.Characters.GetCharacterAsync(stem);
                        if (ch == null) continue;
                        existing.TryGetValue(stem, out var prev);
                        rebuilt.Add(new CharacterEntity
                        {
                            FileName             = stem,
                            Name                 = string.IsNullOrEmpty(ch.Name) ? stem : ch.Name,
                            Tags                 = JsonConvert.SerializeObject(ch.Tags ?? new List<string>()),
                            IsFavorite           = ch.IsFavorite,
                            LastChatDate         = prev?.LastChatDate ?? 0,
                            HasCharacterBook     = ch.HasCharacterBook,
                            UseAvatarForImageGen = ch.UseAvatarForImageGen
                        });
                    }
                    catch (Exception ex)
                    {
                        // An unreadable card stays on disk and shows up as "Not indexed".
                        DebugLogger.LogError("StorageBrowser", "Could not index " + stem, ex);
                    }
                }

                DatabaseHelper.Db.RunInTransaction(() =>
                {
                    DatabaseHelper.Db.DeleteAll<CharacterEntity>();
                    foreach (var entity in rebuilt)
                        DatabaseHelper.Db.InsertOrReplace(entity);
                });
                DebugLogger.Log($"CharacterStorage: rebuilt index with {rebuilt.Count} characters");

                await LoadCharactersAsync();
                var onDisk = _characters.Count(c => c.ExistsOnDisk);
                ShowMessage($"Index rebuilt — {onDisk} character{(onDisk == 1 ? "" : "s")} on disk", isError: false);
            }
            catch (Exception ex)
            {
                ShowMessage(ex.Message, isError: true);
            }
            finally
            {
                SetBusy(false);
            }
        }

        private async void OnDeleteCharacterClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_busy) return;
                if (!(sender is Button btn) || !(btn.CommandParameter is string fileName) || string.IsNullOrEmpty(fileName))
                    return;

                var info = _characters.FirstOrDefault(c => c.FileName == fileName);
                var dlg = new ContentDialog
                {
                    Title = "Delete Character?",
                    Content = new TextBlock
                    {
                        Text = info != null
                            ? $"\"{info.DisplayName}\" will be permanently removed from storage."
                            : "This character will be permanently removed from storage.",
                        TextWrapping = TextWrapping.Wrap
                    },
                    PrimaryButtonText = "Delete",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close
                };

                if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;

                SetBusy(true);
                try
                {
                    await App.Characters.DeleteCharacterAsync(fileName);
                    HideMessage();
                }
                catch (Exception ex)
                {
                    ShowMessage(ex.Message, isError: true);
                }
                finally
                {
                    SetBusy(false);
                }
                await LoadCharactersAsync();
            }
            catch (Exception ex)
            {
                ShowMessage(ex.Message, isError: true);
            }
        }

        private static string FormatCharacterBytes(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024) + " KB";
            return $"{bytes / (1024.0 * 1024.0):F1} MB";
        }

        // ── Message bar ──────────────────────────────────────────────────────

        private void ShowMessage(string text, bool isError)
        {
            MessageLabel.Text = string.IsNullOrEmpty(text) ? "Something went wrong" : text;
            MessageLabel.Foreground = isError
                ? new SolidColorBrush(ErrorColor)
                : (Brush)Application.Current.Resources["TextPrimaryBrush"];
            MessageBar.Visibility = Visibility.Visible;
        }

        private void HideMessage() => MessageBar.Visibility = Visibility.Collapsed;

        // ── File browser ─────────────────────────────────────────────────────

        private string DisplayPath(string path)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(_localRoot)) return "LocalFolder";
            if (path.Length <= _localRoot.Length) return "LocalFolder";
            return "LocalFolder" + path.Substring(_localRoot.Length);
        }

        private void LoadDirectory(string path)
        {
            _items.Clear();

            try
            {
                long total = 0;
                foreach (var dir in Directory.GetDirectories(path).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    var di = new DirectoryInfo(dir);
                    _items.Add(new StorageItemViewModel
                    {
                        Name = di.Name,
                        FullPath = di.FullName,
                        Icon = "\uE8B7",
                        Detail = $"Folder  |  modified {di.LastWriteTime:yyyy-MM-dd HH:mm}",
                        Size = "",
                        IsDirectory = true
                    });
                }

                foreach (var file in Directory.GetFiles(path).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    var fi = new FileInfo(file);
                    total += fi.Length;
                    _items.Add(new StorageItemViewModel
                    {
                        Name = fi.Name,
                        FullPath = fi.FullName,
                        Icon = "\uE8A5",
                        Detail = $"modified {fi.LastWriteTime:yyyy-MM-dd HH:mm}",
                        Size = FormatBytes(fi.Length),
                        IsDirectory = false
                    });
                }

                if (_showFiles)
                {
                    var suffix = total > 0 ? "  (" + FormatBytes(total) + ")" : "";
                    PathLabel.Text = DisplayPath(path) + suffix;
                }
            }
            catch (Exception ex)
            {
                _items.Add(new StorageItemViewModel
                {
                    Name = "Error: " + ex.Message,
                    FullPath = "",
                    Icon = "\uE783",
                    Detail = "Could not read directory",
                    Size = ""
                });
            }
        }

        private void UpdateUpButton()
        {
            var parent = Path.GetDirectoryName(_currentPath);
            UpButton.Visibility = (parent != null && _currentPath != _localRoot
                && parent.StartsWith(_localRoot, StringComparison.OrdinalIgnoreCase))
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnFileItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is StorageItemViewModel item && item.IsDirectory)
            {
                _currentPath = item.FullPath;
                UpdateUpButton();
                LoadDirectory(_currentPath);
            }
        }

        private async void OnDeleteItemClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!(sender is Button btn) || !(btn.CommandParameter is string path) || string.IsNullOrEmpty(path))
                    return;

                var name = Path.GetFileName(path);
                var dlg = new ContentDialog
                {
                    Title = "Delete?",
                    Content = $"Delete \"{name}\"?",
                    PrimaryButtonText = "Delete",
                    CloseButtonText = "Cancel"
                };

                if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;

                try
                {
                    if (Directory.Exists(path))
                        Directory.Delete(path, recursive: true);
                    else if (File.Exists(path))
                        File.Delete(path);

                    HideMessage();
                    LoadDirectory(_currentPath);
                }
                catch (Exception ex)
                {
                    ShowMessage("Delete failed: " + ex.Message, isError: true);
                }
            }
            catch (Exception ex)
            {
                ShowMessage(ex.Message, isError: true);
            }
        }

        private void OnBackClick(object sender, RoutedEventArgs e) => App.Navigation.GoBack();

        private async void OnRefreshClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_showFiles)
                    LoadDirectory(_currentPath);
                else
                    await RescanAsync();
            }
            catch (Exception ex)
            {
                ShowMessage(ex.Message, isError: true);
            }
        }

        private void OnUpClick(object sender, RoutedEventArgs e)
        {
            var parent = Path.GetDirectoryName(_currentPath);
            if (parent != null && parent.StartsWith(_localRoot, StringComparison.OrdinalIgnoreCase))
            {
                _currentPath = parent;
                UpdateUpButton();
                LoadDirectory(_currentPath);
            }
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
            if (bytes < 1024 * 1024 * 1024) return $"{bytes / (1024.0 * 1024):F1} MB";
            return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
        }
    }
}
