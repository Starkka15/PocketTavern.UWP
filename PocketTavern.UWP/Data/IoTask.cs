using System;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;

namespace PocketTavern.UWP.Data
{
    /// <summary>
    /// Runs blocking file work off the UI thread. The background body always catches its own
    /// exception (V30) and the failure is re-thrown on the awaiting side, so callers handle
    /// errors with an ordinary try/catch.
    /// </summary>
    public static class IoTask
    {
        public static async Task<T> Run<T>(Func<T> work)
        {
            T result = default(T);
            Exception error = null;
            await Task.Run(() =>
            {
                try { result = work(); }
                catch (Exception ex) { error = ex; }
            });
            if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
            return result;
        }

        public static async Task Run(Action work)
        {
            Exception error = null;
            await Task.Run(() =>
            {
                try { work(); }
                catch (Exception ex) { error = ex; }
            });
            if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
        }
    }
}
