using System;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.UI.Xaml;
using PocketTavern.UWP.Data;

namespace PocketTavern.UWP.Services
{
    /// <summary>
    /// Plays a theme's bundled music (music.mp3 / .ogg / .wav) on the main menu.
    /// Port of Android's ThemeAudioManager: one looping track, paused when the main menu
    /// is left or the app goes to the background, resumed when it comes back.
    /// </summary>
    public class ThemeMusicPlayer
    {
        private MediaPlayer _player;
        private string _currentPath;
        private bool _wasPlaying;       // playing when the app went to the background
        private bool _wantPlaying;      // the main menu asked for music and has not paused it
        private int _loadToken;         // guards against a slow file open finishing after a newer request
        private bool _lifecycleHooked;

        /// <summary>Volume used for theme music, 0..1.</summary>
        public double Volume { get; private set; } = 0.5;

        /// <summary>Path of the track that is loaded, or null.</summary>
        public string CurrentPath => _currentPath;

        /// <summary>
        /// Starts (or resumes) the given track. Does nothing when theme music is switched off
        /// in <see cref="AppPreferences.ThemeMusicEnabled"/>; stops when the path is empty.
        /// </summary>
        public async Task PlayAsync(string audioPath, bool loop)
        {
            try
            {
                HookLifecycle();

                if (string.IsNullOrEmpty(audioPath) || !AppPreferences.ThemeMusicEnabled)
                {
                    Stop();
                    return;
                }

                _wantPlaying = true;

                if (audioPath == _currentPath && _player != null)
                {
                    // Same track — just resume if paused
                    _player.IsLoopingEnabled = loop;
                    _player.Play();
                    return;
                }

                Stop();
                _wantPlaying = true;
                var token = ++_loadToken;

                var file = await StorageFile.GetFileFromPathAsync(audioPath);
                if (token != _loadToken) return;   // superseded while the file was opening

                var player = new MediaPlayer
                {
                    IsLoopingEnabled = loop,
                    Volume = Volume,
                    AudioCategory = MediaPlayerAudioCategory.Media
                };
                player.CommandManager.IsEnabled = false;   // no lock-screen transport controls for menu music
                player.MediaFailed += OnMediaFailed;
                player.Source = MediaSource.CreateFromStorageFile(file);
                _player = player;
                _currentPath = audioPath;

                if (_wantPlaying) player.Play();
                DebugLogger.Log("[ThemeAudio] Playing: " + audioPath + " (loop=" + loop + ")");
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[ThemeAudio] Play failed: " + ex.Message);
                Stop();
            }
        }

        /// <summary>Pauses playback (leaving the main menu). The track stays loaded.</summary>
        public void Pause()
        {
            _wantPlaying = false;
            _wasPlaying = false;
            try { _player?.Pause(); } catch { }
        }

        /// <summary>Stops playback and releases the player.</summary>
        public void Stop()
        {
            _loadToken++;
            _wantPlaying = false;
            _wasPlaying = false;
            var p = _player;
            _player = null;
            _currentPath = null;
            if (p == null) return;
            try
            {
                p.MediaFailed -= OnMediaFailed;
                p.Pause();
                p.Source = null;
                p.Dispose();
            }
            catch { }
        }

        public void SetVolume(double volume)
        {
            if (volume < 0) volume = 0;
            if (volume > 1) volume = 1;
            Volume = volume;
            try { if (_player != null) _player.Volume = volume; } catch { }
        }

        // ── App lifecycle ─────────────────────────────────────────────────────

        private void HookLifecycle()
        {
            if (_lifecycleHooked) return;
            _lifecycleHooked = true;
            try
            {
                Application.Current.EnteredBackground += OnEnteredBackground;
                Application.Current.LeavingBackground += OnLeavingBackground;
            }
            catch { }
        }

        private void OnEnteredBackground(object sender, EnteredBackgroundEventArgs e)
        {
            try
            {
                _wasPlaying = _wantPlaying && _player != null;
                if (_wasPlaying) _player.Pause();
            }
            catch { }
        }

        private void OnLeavingBackground(object sender, LeavingBackgroundEventArgs e)
        {
            try
            {
                if (_wasPlaying && _wantPlaying && _player != null) _player.Play();
                _wasPlaying = false;
            }
            catch { }
        }

        private void OnMediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
        {
            // Raised on a background thread; only log (no UI state is touched).
            DebugLogger.Log("[ThemeAudio] MediaPlayer error: " + args.Error + " " + args.ErrorMessage);
        }
    }
}
