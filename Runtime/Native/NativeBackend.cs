using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Gamavas.Pass.Core;
using UnityEngine;

namespace Gamavas.Pass
{
    /// <summary>Desktop (and the editor): the system browser and a loopback address, via PassClient.</summary>
    sealed class NativeBackend : IPassBackend
    {
        readonly PassClient _client;

        public NativeBackend(string clientId, GamavasPassOptions options)
        {
            var api = new PassApi(clientId, options.Issuer);
            _client = new PassClient(api, new PlayerPrefsStore(), url =>
            {
                Application.OpenURL(url);
                return true;
            });
            _client.PlayerChanged += player => PlayerChanged?.Invoke(player);
            if (options.Analytics) GamavasPassHeartbeat.Launch(_client);
        }

        public Player Player => _client.Player;
        public event Action<Player> PlayerChanged;
        public Task Ready => Task.CompletedTask;
        public Task<Player> SignInAsync(bool email) => _client.SignInAsync(email);
        public Task SignOutAsync() => _client.SignOutAsync();
        public Task<UnlockResult> UnlockAsync(string key, bool notify) => _client.UnlockAsync(key);
        public Task<List<Achievement>> AchievementsAsync() => _client.AchievementsAsync();
        public Task<Progress> ProgressAsync() => _client.ProgressAsync();
        public Task<bool> OwnsAsync() => _client.OwnsAsync();
        public Task<bool> PurchaseAsync() => _client.PurchaseAsync();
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
