using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Gamavas.Pass.Core
{
    /// <summary>Where a signed-in player is remembered between runs (PlayerPrefs in Unity).</summary>
    public interface ITokenStore
    {
        string Load(string key);
        void Save(string key, string value);
        void Delete(string key);
    }

    public sealed class MemoryTokenStore : ITokenStore
    {
        readonly Dictionary<string, string> _values = new Dictionary<string, string>();
        public string Load(string key) => _values.TryGetValue(key, out var v) ? v : null;
        public void Save(string key, string value) => _values[key] = value;
        public void Delete(string key) => _values.Remove(key);
    }

    /// <summary>
    /// Sign in with Gamavas for desktop games: opens the system browser (never an embedded web view,
    /// so players can trust the page and use their saved passwords) and catches the return on a
    /// loopback address. Plain .NET; the Unity layer supplies the browser and storage.
    /// </summary>
    public sealed class PassClient
    {
        readonly PassApi _api;
        readonly ITokenStore _store;
        readonly Func<string, bool> _openBrowser;
        readonly string _storeKey;
        readonly SemaphoreSlim _refreshLock = new SemaphoreSlim(1, 1);
        TokenSet _tokens;
        string _sessionId;

        public Player Player { get; private set; }
        public event Action<Player> PlayerChanged;

        /// <summary>How long to wait for the player to finish in the browser.</summary>
        public TimeSpan SignInTimeout = TimeSpan.FromMinutes(5);

        public PassClient(PassApi api, ITokenStore store, Func<string, bool> openBrowser)
        {
            _api = api;
            _store = store ?? new MemoryTokenStore();
            _openBrowser = openBrowser;
            _storeKey = "gamavas-pass:" + api.ClientId;
            var saved = _store.Load(_storeKey);
            if (saved == null) return;
            try
            {
                var map = Json.ParseObject(saved);
                _tokens = new TokenSet { RefreshToken = Json.Str(map, "refreshToken") };
                Player = Player.FromUserInfo(map.TryGetValue("player", out var p) ? p as Dictionary<string, object> : null);
            }
            catch (FormatException)
            {
                _store.Delete(_storeKey);
            }
        }

        void Remember()
        {
            if (Player == null || _tokens?.RefreshToken == null) { _store.Delete(_storeKey); return; }
            _store.Save(_storeKey, Json.Write(new Dictionary<string, object> { ["refreshToken"] = _tokens.RefreshToken, ["player"] = Player.ToMap() }));
        }

        void SetPlayer(Player player)
        {
            Player = player;
            Remember();
            PlayerChanged?.Invoke(player);
        }

        /// <summary>Opens the browser to sign in and returns the player once they're back.</summary>
        public async Task<Player> SignInAsync(bool email = false, CancellationToken cancel = default)
        {
            var verifier = Pkce.RandomToken();
            var state = Pkce.RandomToken();
            var nonce = Pkce.RandomToken();
            var scopes = new List<string> { "openid", "profile", "offline_access", "progress" };
            if (email) scopes.Add("email");
            using (var receiver = new LoopbackReceiver())
            {
                var url = PassUrls.Authorize(_api.Issuer, _api.ClientId, receiver.RedirectUri, scopes, state, nonce, Pkce.Challenge(verifier));
                if (_openBrowser != null && !_openBrowser(url)) throw new GamavasPassException("browser", "Couldn't open the browser.");
                var code = await receiver.WaitForCodeAsync(state, SignInTimeout, cancel);
                return await FinishAsync(code, verifier, receiver.RedirectUri, nonce);
            }
        }

        /// <summary>The last steps of a sign-in, once a code is back. Public for tests and custom flows.</summary>
        public async Task<Player> FinishAsync(string code, string verifier, string redirectUri, string nonce)
        {
            var tokens = await _api.ExchangeCodeAsync(code, verifier, redirectUri);
            _api.CheckIdToken(tokens.IdToken, nonce);
            _tokens = tokens;
            var player = await _api.UserInfoAsync(tokens.AccessToken);
            SetPlayer(player);
            return player;
        }

        /// <summary>A valid access token, refreshed when needed. Null when signed out.</summary>
        public async Task<string> GetAccessTokenAsync()
        {
            if (_tokens?.AccessToken != null && DateTime.UtcNow < _tokens.ExpiresAtUtc.AddMinutes(-1)) return _tokens.AccessToken;
            await _refreshLock.WaitAsync();
            try
            {
                if (_tokens?.AccessToken != null && DateTime.UtcNow < _tokens.ExpiresAtUtc.AddMinutes(-1)) return _tokens.AccessToken;
                if (_tokens?.RefreshToken == null) return null;
                try
                {
                    var fresh = await _api.RefreshAsync(_tokens.RefreshToken);
                    if (fresh.RefreshToken == null) fresh.RefreshToken = _tokens.RefreshToken;
                    _tokens = fresh;
                    Remember();
                    return _tokens.AccessToken;
                }
                catch (GamavasPassException e) when (e.Code != "network")
                {
                    // Disconnected in Gamavas settings, or expired. A network failure keeps the player.
                    SignOutLocal();
                    return null;
                }
            }
            finally
            {
                _refreshLock.Release();
            }
        }

        async Task<string> Token()
        {
            return await GetAccessTokenAsync() ?? throw new GamavasPassException("signed_out", "Sign the player in first.");
        }

        async Task<T> Call<T>(Func<string, Task<T>> call)
        {
            try
            {
                return await call(await Token());
            }
            catch (GamavasPassException e) when (e.Code == "signed_out")
            {
                SignOutLocal();
                throw;
            }
        }

        public Task<Progress> ProgressAsync() => Call(token => _api.ProgressAsync(token));
        public Task<List<Achievement>> AchievementsAsync() => Call(token => _api.AchievementsAsync(token));
        public Task<UnlockResult> UnlockAsync(string key) => Call(token => _api.UnlockAsync(token, key));

        public Task<bool> OwnsAsync() => Call(token => _api.OwnsAsync(token));

        /// <summary>How often PurchaseAsync asks whether the game is owned yet.</summary>
        public TimeSpan PurchasePollInterval = TimeSpan.FromSeconds(3);
        /// <summary>How long PurchaseAsync waits for the player to buy.</summary>
        public TimeSpan PurchaseTimeout = TimeSpan.FromMinutes(15);

        /// <summary>
        /// Opens Gamavas's checkout in the player's browser and resolves true once they own the game.
        /// A game can't see the browser tab close, so it asks until the game is owned, the
        /// timeout passes (false) or `cancel` is triggered (e.g. the player pressed Back in your game).
        /// </summary>
        public async Task<bool> PurchaseAsync(CancellationToken cancel = default)
        {
            if (await OwnsAsync()) return true;
            if (_openBrowser != null && !_openBrowser(_api.CheckoutUrl)) throw new GamavasPassException("browser", "Couldn't open the browser.");
            var until = DateTime.UtcNow + PurchaseTimeout;
            while (DateTime.UtcNow < until && !cancel.IsCancellationRequested)
            {
                try { await Task.Delay(PurchasePollInterval, cancel); }
                catch (TaskCanceledException) { break; }
                try
                {
                    if (await OwnsAsync()) return true;
                }
                catch (GamavasPassException e) when (e.Code == "network") { }
            }
            return false;
        }

        /// <summary>Records play time for the developer's analytics. Call every 30 seconds while playing.</summary>
        public async Task BeatAsync()
        {
            if (Player == null) return;
            var token = await GetAccessTokenAsync();
            if (token == null) return;
            try { _sessionId = await _api.BeatAsync(token, _sessionId); }
            catch (GamavasPassException) { }
        }

        /// <summary>Signs the player out of this game. Their Gamavas account stays signed in.</summary>
        public async Task SignOutAsync()
        {
            var refresh = _tokens?.RefreshToken;
            SignOutLocal();
            if (refresh != null) await _api.RevokeAsync(refresh);
        }

        void SignOutLocal()
        {
            _tokens = null;
            _sessionId = null;
            if (Player == null && _store.Load(_storeKey) == null) return;
            SetPlayer(null);
        }
    }
}
