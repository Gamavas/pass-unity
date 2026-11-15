using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Gamavas.Pass.Core;
using UnityEngine;

namespace Gamavas.Pass
{
    public class GamavasPassOptions
    {
        /// <summary>Gamavas's address. Change only for testing against staging.</summary>
        public string Issuer = PassApi.DefaultIssuer;
        /// <summary>Send play time for your analytics while a signed-in player plays. Never earns XP.</summary>
        public bool Analytics = true;
        /// <summary>Desktop: the path on http://127.0.0.1/ that sign-in returns to. Register http://127.0.0.1/ for your app.</summary>
        public string LoopbackPath = "/";
    }

    /// <summary>
    /// Sign in with Gamavas: player accounts, achievements and XP that carry across games.
    /// Call <see cref="Init"/> once (e.g. in your first scene), then use the async methods.
    /// WebGL builds use the Gamavas script in the page; desktop builds use the system browser.
    /// </summary>
    public static class GamavasPass
    {
        static IPassBackend _backend;

        /// <summary>The signed-in player, remembered between sessions. Null when signed out.</summary>
        public static Player Player => _backend?.Player;

        /// <summary>Raised on the main thread when the player signs in or out.</summary>
        public static event Action<Player> PlayerChanged;

        /// <summary>Done once Gamavas is ready (WebGL: the script loaded and any sign-in finished).</summary>
        public static Task Ready => Backend.Ready;

        public static void Init(string clientId, GamavasPassOptions options = null)
        {
            if (_backend != null) return;
            options = options ?? new GamavasPassOptions();
#if UNITY_WEBGL && !UNITY_EDITOR
            _backend = new WebGLBackend(clientId, options);
#else
            _backend = new NativeBackend(clientId, options);
#endif
            _backend.PlayerChanged += player => PlayerChanged?.Invoke(player);
        }

        static IPassBackend Backend => _backend ?? throw new InvalidOperationException("Call GamavasPass.Init(clientId) first.");

        /// <summary>
        /// Signs the player in. WebGL: a small Gamavas popup (call it from a click, or use
        /// GamavasSignInButton). Desktop: the system browser, then back to the game.
        /// </summary>
        public static Task<Player> SignInAsync(bool askForEmail = false) => Backend.SignInAsync(askForEmail);

        /// <summary>Signs the player out of your game. Their Gamavas account stays signed in.</summary>
        public static Task SignOutAsync() => Backend.SignOutAsync();

        /// <summary>
        /// Unlocks an achievement for the signed-in player. Calling it again is harmless. On WebGL,
        /// `notify` shows Gamavas's "Achievement unlocked" notice; elsewhere show your own.
        /// </summary>
        public static Task<UnlockResult> UnlockAsync(string key, bool notify = true) => Backend.UnlockAsync(key, notify);

        /// <summary>Whether the player owns your game: bought it, or it's free.</summary>
        public static Task<bool> OwnsAsync() => Backend.OwnsAsync();

        /// <summary>
        /// Opens Gamavas's checkout (card or purchased coins) and returns true once the player owns
        /// the game. WebGL: a popup, so call it from a click (or on press). Desktop: the browser.
        /// </summary>
        public static Task<bool> PurchaseAsync() => Backend.PurchaseAsync();

        /// <summary>Your game's achievements, with which the player has unlocked.</summary>
        public static Task<List<Achievement>> AchievementsAsync() => Backend.AchievementsAsync();

        /// <summary>The player's Gamavas level and XP.</summary>
        public static Task<Progress> ProgressAsync() => Backend.ProgressAsync();
    }

    interface IPassBackend
    {
        Player Player { get; }
        event Action<Player> PlayerChanged;
        Task Ready { get; }
        Task<Player> SignInAsync(bool email);
        Task SignOutAsync();
        Task<UnlockResult> UnlockAsync(string key, bool notify);
        Task<List<Achievement>> AchievementsAsync();
        Task<Progress> ProgressAsync();
        Task<bool> OwnsAsync();
        Task<bool> PurchaseAsync();
    }
}
