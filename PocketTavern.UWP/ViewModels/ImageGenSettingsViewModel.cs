using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using PocketTavern.UWP.Models;
using PocketTavern.UWP.Services;

namespace PocketTavern.UWP.ViewModels
{
    public class ImageGenSettingsViewModel : ViewModelBase
    {
        // The service reads the saved config on every call, so Save() before any network call.
        private readonly ImageGenService _service = new ImageGenService(App.Settings);

        private ImageGenConfig _config;
        public ImageGenConfig Config
        {
            get => _config;
            set => Set(ref _config, value);
        }

        private bool _isLoading;
        public bool IsLoading
        {
            get => _isLoading;
            set => Set(ref _isLoading, value);
        }

        private string _testResult;
        public string TestResult
        {
            get => _testResult;
            set => Set(ref _testResult, value);
        }

        private bool _testSucceeded;
        /// <summary>Whether the last connection test passed. Drives the result color.</summary>
        public bool TestSucceeded
        {
            get => _testSucceeded;
            set => Set(ref _testSucceeded, value);
        }

        public ImageGenService Service => _service;

        public ImageGenBackendType ActiveBackendType =>
            _config != null ? _config.ActiveBackendType : ImageGenBackendType.SdWebui;

        /// <summary>Capability flags of the backend selected on this screen.</summary>
        public ImageGenCapabilities Capabilities =>
            _service.GetBackend(ActiveBackendType).Capabilities;

        public List<ImageGenBackendType> AvailableBackends => _service.GetAvailableBackends();

        public void Load()
        {
            var config = App.Settings.GetImageGenConfig() ?? new ImageGenConfig();
            // Normalize the stored key (older builds wrote "NANOGPT"; Android writes "NANO_GPT").
            config.ActiveBackend = config.ActiveBackendType.ToKey();
            Config = config;
        }

        public void Save()
        {
            if (_config != null)
                App.Settings.SaveImageGenConfig(_config);
        }

        public void SetBackend(string backend)
        {
            if (_config == null) return;
            _config.ActiveBackend = ImageGenConfig.ParseBackendKey(backend).ToKey();
            TestResult = null;
            Save();
        }

        public async Task<List<string>> FetchSamplersAsync()
        {
            if (_config == null) return new List<string>();
            Save();
            try { return await _service.GetSamplersAsync() ?? new List<string>(); }
            catch { return new List<string>(); }
        }

        public async Task<List<string>> FetchModelsAsync()
        {
            if (_config == null) return new List<string>();
            Save();
            try { return await _service.GetModelsAsync() ?? new List<string>(); }
            catch { return new List<string>(); }
        }

        public async Task TestConnectionAsync()
        {
            if (_config == null) return;
            Save();
            IsLoading = true;
            TestSucceeded = false;
            TestResult = "Testing...";
            try
            {
                var result = await _service.TestConnectionDetailedAsync();
                TestSucceeded = result.Success;
                TestResult = result.Message;
            }
            catch (Exception ex)
            {
                TestSucceeded = false;
                TestResult = "Connection failed: " + ex.Message;
            }
            finally { IsLoading = false; }
        }

        /// <summary>Saves the chosen checkpoint and asks the backend to switch to it.</summary>
        public async Task SetSdModelAsync(string model)
        {
            if (_config == null || string.IsNullOrEmpty(model)) return;
            _config.SdModel = model;
            Save();
            try { await _service.SetModelAsync(model); }
            catch (Exception ex) { DebugLogger.Log("[ImageGen] Failed to set model: " + ex.Message); }
        }
    }
}
