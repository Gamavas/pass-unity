using UnityEngine;

namespace Gamavas.Pass
{
    /// <summary>Receives the page's replies. Its name is what GamavasPass.jslib sends to.</summary>
    sealed class GamavasPassBridge : MonoBehaviour
    {
        internal const string ObjectName = "GamavasPassBridge";
        WebGLBackend _backend;

        internal static void Create(WebGLBackend backend)
        {
            var go = new GameObject(ObjectName);
            DontDestroyOnLoad(go);
            go.AddComponent<GamavasPassBridge>()._backend = backend;
        }

        // Called by SendMessage from the page.
        void OnReady(string json) => _backend.OnReady(json);
        void OnPlayerChanged(string json) => _backend.OnPlayerChanged(json);
        void OnResult(string json) => _backend.OnResult(json);
    }
}
