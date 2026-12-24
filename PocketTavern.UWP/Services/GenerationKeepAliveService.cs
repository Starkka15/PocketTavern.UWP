using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.Core;
using Windows.ApplicationModel.ExtendedExecution;

namespace PocketTavern.UWP.Services
{
    /// <summary>
    /// Keeps the app running while a reply is being generated, so the reply survives the app
    /// being backgrounded or the screen turning off. UWP counterpart of Android's
    /// GenerationService (foreground service + partial wake lock).
    ///
    /// Windows allows only one <see cref="ExtendedExecutionSession"/> per app, so every instance
    /// of this class shares a single session. Each instance holds at most one reference to it;
    /// the session is closed when the last holder releases. Chat and group chat can therefore
    /// each keep their own instance and call RequestAsync / Release independently.
    /// </summary>
    public class GenerationKeepAliveService : IDisposable
    {
        // ── Shared session state ─────────────────────────────────────────────

        private static readonly object _gate = new object();
        private static readonly SemaphoreSlim _requestLock = new SemaphoreSlim(1, 1);
        private static ExtendedExecutionSession _session;
        private static int _holders;
        private static bool _lifecycleHooked;

        /// <summary>
        /// Raised (on a thread-pool thread) when the system takes the shared session away while
        /// at least one generation still holds it. The app may be suspended soon after; handlers
        /// should save any partial reply and must marshal to the UI thread before touching UI state.
        /// </summary>
        public static event EventHandler<KeepAliveRevokedEventArgs> SessionRevoked;

        /// <summary>True while the system is honoring the keep-alive request.</summary>
        public static bool IsSessionActive
        {
            get { lock (_gate) return _session != null; }
        }

        // ── Per-instance state ───────────────────────────────────────────────

        private bool _holding;
        private bool _disposed;

        /// <summary>
        /// Raised when the system revokes the session while this instance holds it.
        /// Same threading rules as <see cref="SessionRevoked"/>.
        /// </summary>
        public event EventHandler<KeepAliveRevokedEventArgs> Revoked;

        /// <summary>True while this instance holds a keep-alive reference.</summary>
        public bool IsHeld
        {
            get { lock (_gate) return _holding; }
        }

        public GenerationKeepAliveService()
        {
            SessionRevoked += OnSharedSessionRevoked;
        }

        /// <summary>
        /// Ask the system to keep the app running. Safe to call repeatedly; a second call while
        /// this instance already holds a reference only re-requests the session if it was lost.
        /// Returns false when the system denied the request (generation still works, it just
        /// will not survive suspension). Never throws.
        /// </summary>
        public async Task<bool> RequestAsync()
        {
            lock (_gate)
            {
                if (_disposed) return false;
                if (!_holding)
                {
                    _holding = true;
                    _holders++;
                }
            }

            HookLifecycle();
            return await EnsureSessionAsync().ConfigureAwait(false);
        }

        /// <summary>Drop this instance's reference. Safe to call when nothing is held.</summary>
        public void Release()
        {
            ExtendedExecutionSession toClose = null;
            lock (_gate)
            {
                if (!_holding) return;
                _holding = false;
                if (_holders > 0) _holders--;
                if (_holders == 0)
                {
                    toClose = _session;
                    _session = null;
                }
            }
            CloseSession(toClose);
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
            }
            SessionRevoked -= OnSharedSessionRevoked;
            Release();
        }

        private void OnSharedSessionRevoked(object sender, KeepAliveRevokedEventArgs e)
        {
            bool holding;
            lock (_gate) holding = _holding;
            if (!holding) return;
            try { Revoked?.Invoke(this, e); }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[KeepAlive] Revoked handler failed: {ex.Message}");
            }
        }

        // ── Shared session management ────────────────────────────────────────

        /// <summary>Creates the shared session if someone holds a reference and none exists.</summary>
        private static async Task<bool> EnsureSessionAsync()
        {
            try
            {
                await _requestLock.WaitAsync().ConfigureAwait(false);
            }
            catch { return false; }

            try
            {
                lock (_gate)
                {
                    if (_holders == 0) return false;
                    if (_session != null) return true;
                }

                ExtendedExecutionSession session = null;
                try
                {
                    // Unspecified is the reason meant for "finish what the user started":
                    // it needs no manifest capability, and on a phone it keeps the app alive
                    // in the background (screen off or app switched) for as long as the
                    // system's energy and memory policy allows.
                    session = new ExtendedExecutionSession
                    {
                        Reason = ExtendedExecutionReason.Unspecified,
                        Description = "Generating response..."
                    };
                    session.Revoked += OnSessionRevoked;

                    var result = await session.RequestExtensionAsync();
                    if (result != ExtendedExecutionResult.Allowed)
                    {
                        CloseSession(session);
                        DebugLogger.Log("[KeepAlive] Extended execution denied");
                        return false;
                    }
                }
                catch (Exception ex)
                {
                    CloseSession(session);
                    DebugLogger.Log($"[KeepAlive] Extended execution request failed: {ex.Message}");
                    return false;
                }

                bool keep;
                lock (_gate)
                {
                    // Every holder may have released while the request was pending.
                    keep = _holders > 0 && _session == null;
                    if (keep) _session = session;
                }
                if (!keep)
                {
                    CloseSession(session);
                    lock (_gate) return _session != null;
                }
                return true;
            }
            finally
            {
                _requestLock.Release();
            }
        }

        private static void OnSessionRevoked(object sender, ExtendedExecutionRevokedEventArgs args)
        {
            ExtendedExecutionSession revoked = null;
            bool hadHolders;
            lock (_gate)
            {
                if (ReferenceEquals(sender, _session))
                {
                    revoked = _session;
                    _session = null;
                }
                hadHolders = _holders > 0;
            }
            CloseSession(revoked ?? sender as ExtendedExecutionSession);

            var reason = args != null ? args.Reason : ExtendedExecutionRevokedReason.SystemPolicy;
            DebugLogger.Log($"[KeepAlive] Extended execution revoked: {reason}");

            if (!hadHolders) return;
            try { SessionRevoked?.Invoke(null, new KeepAliveRevokedEventArgs(reason)); }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[KeepAlive] SessionRevoked handler failed: {ex.Message}");
            }
            // A session revoked by system policy cannot be re-requested from the background. It is
            // requested again when the app returns to the foreground (see OnAppForegrounded), so
            // a generation that is still running is covered the next time the user leaves.
            // "Resumed" means the app is already back in the foreground: request again right away.
            if (reason == ExtendedExecutionRevokedReason.Resumed)
                OnAppForegrounded();
        }

        private static void CloseSession(ExtendedExecutionSession session)
        {
            if (session == null) return;
            try { session.Revoked -= OnSessionRevoked; } catch { }
            try { session.Dispose(); } catch { }
        }

        // ── Re-request after the app comes back ──────────────────────────────

        private static void HookLifecycle()
        {
            lock (_gate)
            {
                if (_lifecycleHooked) return;
                _lifecycleHooked = true;
            }
            try
            {
                CoreApplication.Resuming += OnAppResuming;
                CoreApplication.LeavingBackground += OnAppLeavingBackground;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[KeepAlive] Could not hook lifecycle events: {ex.Message}");
            }
        }

        private static void OnAppResuming(object sender, object e) => OnAppForegrounded();

        private static void OnAppLeavingBackground(object sender,
            Windows.ApplicationModel.LeavingBackgroundEventArgs e) => OnAppForegrounded();

        private static async Task OnAppForegrounded()
        {
            try
            {
                bool needed;
                lock (_gate) needed = _holders > 0 && _session == null;
                if (needed) await EnsureSessionAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[KeepAlive] Re-request failed: {ex.Message}");
            }
        }
    }

    public class KeepAliveRevokedEventArgs : EventArgs
    {
        public KeepAliveRevokedEventArgs(ExtendedExecutionRevokedReason reason)
        {
            Reason = reason;
        }

        /// <summary>Resumed = the app came back to the foreground; SystemPolicy = the system needs the resources.</summary>
        public ExtendedExecutionRevokedReason Reason { get; }
    }
}
