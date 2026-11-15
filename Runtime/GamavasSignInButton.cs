using System;
using Gamavas.Pass.Core;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;

namespace Gamavas.Pass
{
    /// <summary>
    /// Put on any UI element to make it a Sign in with Gamavas button. It starts signing in when the
    /// player presses it, so on WebGL the popup opens on that same click (browsers block popups
    /// that don't come from a click).
    /// </summary>
    public class GamavasSignInButton : MonoBehaviour, IPointerDownHandler
    {
        [Tooltip("Also ask for the player's email. They can decline.")]
        public bool askForEmail;

        [Serializable] public class PlayerEvent : UnityEvent<Player> { }
        [Serializable] public class ErrorEvent : UnityEvent<string> { }

        public PlayerEvent onSignedIn = new PlayerEvent();
        /// <summary>The error's code: popup_closed, access_denied, timeout, network…</summary>
        public ErrorEvent onError = new ErrorEvent();

        bool _busy;

        public async void OnPointerDown(PointerEventData eventData)
        {
            if (_busy) return;
            if (GamavasPass.Player != null) { onSignedIn.Invoke(GamavasPass.Player); return; }
            _busy = true;
            try
            {
                onSignedIn.Invoke(await GamavasPass.SignInAsync(askForEmail));
            }
            catch (GamavasPassException e)
            {
                onError.Invoke(e.Code);
            }
            finally
            {
                _busy = false;
            }
        }
    }
}
