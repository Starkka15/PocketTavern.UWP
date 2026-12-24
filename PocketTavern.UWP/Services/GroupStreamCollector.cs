using System;
using Windows.UI.Core;
using PocketTavern.UWP.Models;

namespace PocketTavern.UWP.Services
{
    /// <summary>
    /// IProgress sink for one group-chat generation. Unlike Progress&lt;T&gt; it records the
    /// stream outcome synchronously (so the caller can read it right after the awaited call
    /// returns, with no posted callback still in flight) and marshals the visible text updates
    /// to the UI thread through the CoreDispatcher, coalescing bursts of tokens into one update.
    /// Safe to call from any thread.
    /// </summary>
    public sealed class GroupStreamCollector : IProgress<StreamEvent>
    {
        private readonly object _gate = new object();
        private readonly CoreDispatcher _dispatcher;
        private readonly Action<string> _onText;

        private string _latest = "";
        private string _fullText;
        private string _errorMessage;
        private bool _isComplete;
        private bool _pending;
        private bool _closed;

        /// <param name="dispatcher">UI dispatcher; null runs the text callback inline.</param>
        /// <param name="onText">Called on the UI thread with the accumulated text so far.</param>
        public GroupStreamCollector(CoreDispatcher dispatcher, Action<string> onText)
        {
            _dispatcher = dispatcher;
            _onText = onText;
        }

        /// <summary>True once the stream reported Complete.</summary>
        public bool IsComplete { get { lock (_gate) return _isComplete; } }

        /// <summary>Error text when the stream reported an error, otherwise null.</summary>
        public string ErrorMessage { get { lock (_gate) return _errorMessage; } }

        /// <summary>The full response (falls back to the last accumulated text).</summary>
        public string FullText { get { lock (_gate) return _fullText ?? _latest ?? ""; } }

        public void Report(StreamEvent value)
        {
            if (value == null) return;
            var schedule = false;
            lock (_gate)
            {
                if (_closed) return;
                if (value is StreamEvent.Token t)
                {
                    _latest = t.Accumulated ?? "";
                    if (!_pending)
                    {
                        _pending = true;
                        schedule = true;
                    }
                }
                else if (value is StreamEvent.Complete c)
                {
                    _fullText = c.FullText ?? _latest;
                    _isComplete = true;
                }
                else if (value is StreamEvent.Error e)
                {
                    _errorMessage = string.IsNullOrWhiteSpace(e.Message) ? "Unknown error" : e.Message;
                }
                // ThinkingToken: Android's group chat ignores reasoning, so it is dropped here too.
            }
            if (schedule) Post();
        }

        /// <summary>Stop delivering text updates. Results stay readable.</summary>
        public void Close()
        {
            lock (_gate) _closed = true;
        }

        private void Post()
        {
            try
            {
                if (_dispatcher == null)
                {
                    Flush();
                    return;
                }
                var ignored = _dispatcher.RunAsync(CoreDispatcherPriority.Normal, Flush);
            }
            catch (Exception)
            {
                lock (_gate) _pending = false;
            }
        }

        private void Flush()
        {
            string text;
            lock (_gate)
            {
                _pending = false;
                if (_closed) return;
                text = _latest;
            }
            try { _onText?.Invoke(text); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine("GroupStreamCollector: " + ex.Message); }
        }
    }

    /// <summary>
    /// IProgress that runs its callback inline on the reporting thread, so a value reported just
    /// before the awaited call returns is already recorded when the caller resumes.
    /// The callback must not touch UI state.
    /// </summary>
    public sealed class GroupSyncProgress<T> : IProgress<T>
    {
        private readonly Action<T> _handler;

        public GroupSyncProgress(Action<T> handler)
        {
            _handler = handler;
        }

        public void Report(T value)
        {
            try { _handler?.Invoke(value); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine("GroupSyncProgress: " + ex.Message); }
        }
    }
}
