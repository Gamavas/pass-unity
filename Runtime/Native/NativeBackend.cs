using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Gamavas.Pass.Core;
using UnityEngine;

namespace Gamavas.Pass
{
    /// <summary>
    /// Desktop, Android, iOS (and the editor): the system browser, via PassClient. Sign-in comes
    /// back to a loopback address on desktop, and to the app's own scheme (a deep link) on mobile.
    /// </summary>
    sealed class NativeBackend : IPassBackend
    {
        readonly PassClient _client;

        public NativeBackend(string clientId, GamavasPassOptions options, bool mobile)
        {
            var api = new PassApi(clientId, options.Issuer, null, options.Test);
            Func<IRedirectReceiver> receivers;
            if (mobile)
            {
                var links = new DeepLinkReceiver(MobileRedirect(options));
                receivers = () => links;
            }
            else
            {
                var path = options.LoopbackPath;
                receivers = () => new LoopbackReceiver(path);
            }
            _client = new PassClient(api, new PlayerPrefsStore(), url =>
            {
                Application.OpenURL(url);
                return true;
            }, receivers);
            _client.PlayerChanged += player => PlayerChanged?.Invoke(player);
            if (mobile)
            {
                GamavasPassLinks.Launch(_client);
                // Started by the sign-in's link: the phone closed the game while the browser was open.
                var launchUrl = Application.absoluteURL;
                if (!string.IsNullOrEmpty(launchUrl)) Ready = _client.HandleRedirectAsync(launchUrl);
            }
            if (options.Analytics) GamavasPassHeartbeat.Launch(_client);
        }

        /// <summary>The app's own scheme: options.RedirectUri, or from the bundle ID (com.studio.game:/pass).</summary>
        internal static string MobileRedirect(GamavasPassOptions options)
        {
            var given = options.RedirectUri;
            if (string.IsNullOrEmpty(given))
            {
                return PassUrls.AppRedirect(Application.identifier)
                       ?? throw new ArgumentException("Your bundle ID \"" + Application.identifier + "\" can't be a link scheme (only letters, digits, dots and dashes work). Set GamavasPassOptions.RedirectUri, like com.studio.game:/pass.");
            }
            // Gamavas stores the scheme in lower case, and the address must match it exactly.
            var colon = given.IndexOf(':');
            var normalized = colon > 0 ? given.Substring(0, colon).ToLowerInvariant() + given.Substring(colon) : given;
            if (!PassUrls.IsAppRedirect(normalized))
            {
                throw new ArgumentException("GamavasPassOptions.RedirectUri must be your reverse domain name as the scheme, with one slash, like com.studio.game:/pass.");
            }
            return normalized;
        }

        public Player Player => _client.Player;
        public event Action<Player> PlayerChanged;
        /// <summary>Mobile: done once a sign-in that restarted the game has finished.</summary>
        public Task Ready { get; } = Task.CompletedTask;
        public Task<Player> SignInAsync(bool email) => _client.SignInAsync(email);
        public Task SignOutAsync() => _client.SignOutAsync();
        public Task<UnlockResult> UnlockAsync(string key, bool notify) => _client.UnlockAsync(key);
        public Task<List<Achievement>> AchievementsAsync() => _client.AchievementsAsync();
        public Task<Progress> ProgressAsync() => _client.ProgressAsync();
        public Task<bool> OwnsAsync() => _client.OwnsAsync();
        public Task<bool> PurchaseAsync() => _client.PurchaseAsync();
        public Task<List<Item>> ItemsAsync() => _client.ItemsAsync();
        public Task<bool> BuyAsync(string key, int quantity) => _client.BuyAsync(key, quantity);
        public Task<int> ConsumeAsync(string key, int quantity) => _client.ConsumeAsync(key, quantity);
        public Task<string> GetAccessTokenAsync() => _client.GetAccessTokenAsync();
    }

    /// <summary>Remembers the signed-in player in PlayerPrefs (per user, on this device).</summary>
    sealed class PlayerPrefsStore : ITokenStore
    {
        public string Load(string key) => PlayerPrefs.HasKey(key) ? PlayerPrefs.GetString(key) : null;

        public void Save(string key, string value)
        {
            PlayerPrefs.SetString(key, value);
            PlayerPrefs.Save();
        }

        public void Delete(string key)
        {
            PlayerPrefs.DeleteKey(key);
            PlayerPrefs.Save();
        }
    }
}
