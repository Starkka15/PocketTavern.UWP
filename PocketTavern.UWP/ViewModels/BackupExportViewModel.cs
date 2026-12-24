using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Pickers;
using PocketTavern.UWP.Services;

namespace PocketTavern.UWP.ViewModels
{
    /// <summary>
    /// Backup and restore of all app data as a ZIP in the Android app's archive layout
    /// (see <see cref="BackupService"/>).
    /// </summary>
    public class BackupExportViewModel : ViewModelBase
    {
        private bool _isExporting;
        private bool _isImporting;
        private string _message;
        private string _error;
        private string _details = "";

        public bool IsExporting { get => _isExporting; set => Set(ref _isExporting, value); }
        public bool IsImporting { get => _isImporting; set => Set(ref _isImporting, value); }
        /// <summary>Success line, or null.</summary>
        public string Message { get => _message; set => Set(ref _message, value); }
        /// <summary>Failure line, or null.</summary>
        public string Error { get => _error; set => Set(ref _error, value); }
        /// <summary>What the last run handled ("3 characters, 12 chats, ...").</summary>
        public string Details { get => _details; set => Set(ref _details, value); }

        public bool IsBusy => IsExporting || IsImporting;

        public async Task ExportAsync()
        {
            if (IsBusy) return;
            Error = null;
            Message = null;
            Details = "";

            string tempPath = null;
            try
            {
                var picker = new FileSavePicker
                {
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                    SuggestedFileName = "pockettavern_backup_" + DateTime.Now.ToString("yyyyMMdd_HHmmss")
                };
                picker.FileTypeChoices.Add("ZIP archive", new List<string> { ".zip" });

                var outFile = await picker.PickSaveFileAsync();
                if (outFile == null) return;

                IsExporting = true;

                // Build the archive in the app's temp folder, then hand it to the picked file
                tempPath = Path.Combine(ApplicationData.Current.TemporaryFolder.Path, "backup_export.zip");
                var userName = App.Settings.GetUserPersonaName();
                var zipPath = tempPath;

                BackupCounts counts = null;
                Exception failure = null;
                await Task.Run(async () =>
                {
                    try { counts = await BackupService.ExportAsync(zipPath, userName); }
                    catch (Exception ex) { failure = ex; }
                });
                if (failure != null) throw failure;

                var tempFile = await StorageFile.GetFileFromPathAsync(tempPath);
                await tempFile.CopyAndReplaceAsync(outFile);

                Details = counts != null ? counts.Describe() : "";
                Message = "Backup exported successfully";
            }
            catch (Exception ex)
            {
                Error = "Export failed: " + ex.Message;
            }
            finally
            {
                DeleteQuietly(tempPath);
                IsExporting = false;
            }
        }

        public async Task ImportAsync()
        {
            if (IsBusy) return;
            Error = null;
            Message = null;
            Details = "";

            string tempPath = null;
            try
            {
                var picker = new FileOpenPicker
                {
                    ViewMode = PickerViewMode.List,
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary
                };
                picker.FileTypeFilter.Add(".zip");

                var file = await picker.PickSingleFileAsync();
                if (file == null) return;

                IsImporting = true;

                var copy = await file.CopyAsync(ApplicationData.Current.TemporaryFolder,
                    "backup_restore.zip", NameCollisionOption.ReplaceExisting);
                tempPath = copy.Path;
                var zipPath = tempPath;

                BackupCounts counts = null;
                Exception failure = null;
                await Task.Run(async () =>
                {
                    try { counts = await BackupService.RestoreAsync(zipPath); }
                    catch (Exception ex) { failure = ex; }
                });
                if (failure != null) throw failure;

                Details = counts != null ? counts.Describe() : "";
                Message = "Backup restored. Restart the app to see changes.";
            }
            catch (Exception ex)
            {
                Error = "Import failed: " + ex.Message;
            }
            finally
            {
                DeleteQuietly(tempPath);
                IsImporting = false;
            }
        }

        public void ClearMessage()
        {
            Message = null;
            Error = null;
            Details = "";
        }

        private static void DeleteQuietly(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}
