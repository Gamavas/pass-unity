using System.Collections;
using Gamavas.Pass.Core;
using UnityEngine;

namespace Gamavas.Pass
{
    /// <summary>Play time for the developer's analytics: a beat every 30 s while the game has focus.</summary>
    sealed class GamavasPassHeartbeat : MonoBehaviour
    {
        PassClient _client;

        // Not named Start: Unity calls any Start() as its own message and rejects one with parameters.
        public static void Launch(PassClient client)
        {
            var go = new GameObject("GamavasPassHeartbeat");
            DontDestroyOnLoad(go);
            go.AddComponent<GamavasPassHeartbeat>()._client = client;
        }

        IEnumerator Beat()
        {
            var wait = new WaitForSecondsRealtime(30);
            while (true)
            {
                if (_client != null && Application.isFocused && _client.Player != null) _ = _client.BeatAsync();
                yield return wait;
            }
        }

        // Start, not OnEnable: AddComponent runs OnEnable before Launch has set the client.
        void Start() => StartCoroutine(Beat());
    }
}
