using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Gamavas.Pass.Core
{
    /// <summary>Where a sign-in comes back to: a loopback address (desktop) or a deep link (mobile).</summary>
    public interface IRedirectReceiver : IDisposable
    {
        /// <summary>The redirect_uri sent to Gamavas. Registered for the app in the developer portal.</summary>
        string RedirectUri { get; }

        /// <summary>
        /// Whether the sign-in can finish after the game restarts. True for deep links: a phone
        /// may close the game while the browser is open, and the link then starts it again.
        /// </summary>
        bool SurvivesRestart { get; }

        /// <summary>Waits for the return with this sign-in's `state`, and returns the code.</summary>
        Task<string> WaitForCodeAsync(string state, TimeSpan timeout, CancellationToken cancel = default);
    }

    /// <summary>
    /// Catches the sign-in's return on a phone: Gamavas sends the browser to the app's own scheme
    /// (com.studio.game:/pass?code=…&amp;state=…), the system opens the game, and the Unity layer
    /// hands the link to <see cref="Deliver"/>.
    /// </summary>
    public sealed class DeepLinkReceiver : IRedirectReceiver
    {
        readonly object _lock = new object();
        TaskCompletionSource<string> _waiting;
        string _state;

        public string RedirectUri { get; }
        public bool SurvivesRestart => true;

        public DeepLinkReceiver(string redirectUri)
        {
            RedirectUri = redirectUri;
        }

        /// <summary>Whether a sign-in is waiting for its link.</summary>
        public bool IsWaiting
        {
            get { lock (_lock) return _waiting != null && !_waiting.Task.IsCompleted; }
        }

        public async Task<string> WaitForCodeAsync(string state, TimeSpan timeout, CancellationToken cancel = default)
        {
            var waiting = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_lock)
            {
                _waiting?.TrySetException(new GamavasPassException("cancelled", "Another sign-in started."));
                _waiting = waiting;
                _state = state;
            }
            using (var timer = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                timer.CancelAfter(timeout);
                using (timer.Token.Register(() => waiting.TrySetException(cancel.IsCancellationRequested
                           ? new GamavasPassException("cancelled", "The sign-in was cancelled.")
                           : new GamavasPassException("timeout", "The sign-in wasn't finished in time."))))
                {
                    return await waiting.Task;
                }
            }
        }

        /// <summary>
        /// Hands over a link the game was opened with. Returns true if it finished the waiting
        /// sign-in (with a code or an error); false if it's another link, or nothing was waiting.
        /// </summary>
        public bool Deliver(string url)
        {
            if (!PassUrls.TryParseRedirect(url, RedirectUri, out var query)) return false;
            lock (_lock)
            {
                if (_waiting == null || _waiting.Task.IsCompleted) return false;
                if (!query.TryGetValue("state", out var state) || state != _state) return false;
                if (query.TryGetValue("error", out var error))
                {
                    query.TryGetValue("error_description", out var description);
                    return _waiting.TrySetException(new GamavasPassException(error, description));
                }
                if (!query.TryGetValue("code", out var code) || string.IsNullOrEmpty(code))
                {
                    return _waiting.TrySetException(new GamavasPassException("no_code"));
                }
                return _waiting.TrySetResult(code);
            }
        }

        /// <summary>
        /// The player came back to the game. If no link arrives within `grace`, the waiting sign-in
        /// ends as "cancelled" (they closed the browser). A link that arrives later still signs
        /// them in, through <see cref="PassClient.HandleRedirectAsync"/>.
        /// </summary>
        public void PlayerReturned(TimeSpan grace)
        {
            TaskCompletionSource<string> waiting;
            lock (_lock) waiting = _waiting;
            if (waiting == null || waiting.Task.IsCompleted) return;
            _ = Task.Delay(grace).ContinueWith(_ =>
                waiting.TrySetException(new GamavasPassException("cancelled", "The player came back without signing in.")));
        }

        public void Dispose()
        {
            lock (_lock)
            {
                _waiting?.TrySetException(new GamavasPassException("cancelled", "The sign-in was cancelled."));
                _waiting = null;
            }
        }
    }
}
