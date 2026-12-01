using System;
using Gamavas.Pass.Core;
using UnityEngine;

namespace Gamavas.Pass
{
    /// <summary>
    /// Android and iOS: passes the links that open the game (sign-in returns) to the client, and
    /// tells it when the player comes back without one, so a closed browser doesn't leave the
    /// sign-in waiting.
    /// </summary>
    sealed class GamavasPassLinks : MonoBehaviour
    {
        /// <summary>How long after the player returns to wait for the sign-in's link.</summary>
        static readonly TimeSpan ReturnGrace = TimeSpan.FromSeconds(2);

        PassClient _client;
        bool _away;

        public static void Launch(PassClient client)
        {
            var go = new GameObject("GamavasPassLinks");
            DontDestroyOnLoad(go);
            go.AddComponent<GamavasPassLinks>()._client = client;
            Application.deepLinkActivated += url => _ = client.HandleRedirectAsync(url);
        }

        void OnApplicationFocus(bool focused) => Changed(focused);

        void OnApplicationPause(bool paused) => Changed(!paused);

        void Changed(bool inFront)
        {
            if (!inFront) { _away = true; return; }
            if (!_away) return;
            _away = false;
            _client?.PlayerReturned(ReturnGrace);
        }
    }
}
