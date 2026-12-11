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
    /// Sign in with Gamavas for desktop and mobile games: opens the system browser (never an
    /// embedded web view, so players can trust the page and use their saved passwords) and catches
    /// the return on a loopback address (desktop) or a deep link (mobile). Plain .NET; the Unity
    /// layer supplies the browser, the links and storage.
    /// </summary>
    public sealed class PassClient
    {
        readonly PassApi _api;
        readonly ITokenStore _store;
        readonly Func<string, bool> _openBrowser;
        readonly Func<IRedirectReceiver> _receivers;
        readonly string _storeKey;
        readonly string _pendingKey;
        readonly SemaphoreSlim _refreshLock = new SemaphoreSlim(1, 1);
        TokenSet _tokens;
        string _sessionId;
        IRedirectReceiver _active;

        public Player Player { get; private set; }
        public event Action<Player> PlayerChanged;

        /// <summary>How long to wait for the player to finish in the browser.</summary>
        public TimeSpan SignInTimeout = TimeSpan.FromMinutes(5);
        /// <summary>How long a sign-in started before a restart can still finish (its code lasts less).</summary>
        public TimeSpan PendingLifetime = TimeSpan.FromMinutes(10);

        /// <param name="receivers">Makes the receiver for each sign-in. Default: a loopback address (desktop).</param>
        public PassClient(PassApi api, ITokenStore store, Func<string, bool> openBrowser, Func<IRedirectReceiver> receivers = null)
        {
            _api = api;
            _store = store ?? new MemoryTokenStore();
            _openBrowser = openBrowser;
            _receivers = receivers ?? (() => new LoopbackReceiver());
            _storeKey = "gamavas-pass:" + api.ClientId;
            _pendingKey = "gamavas-pass:pending:" + api.ClientId;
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
            using (var receiver = _receivers())
            {
                var url = PassUrls.Authorize(_api.Issuer, _api.ClientId, receiver.RedirectUri, scopes, state, nonce, Pkce.Challenge(verifier));
                // Saved first: the phone may close the game while the browser is open.
                if (receiver.SurvivesRestart) SavePending(state, verifier, nonce, receiver.RedirectUri);
                _active = receiver;
                try
                {
                    if (_openBrowser != null && !_openBrowser(url)) throw new GamavasPassException("browser", "Couldn't open the browser.");
                    string code;
                    try
                    {
                        code = await receiver.WaitForCodeAsync(state, SignInTimeout, cancel);
                    }
                    catch (GamavasPassException e) when (e.Code != "cancelled" && e.Code != "timeout")
                    {
                        // Declined or failed at Gamavas: nothing left to finish. A cancelled or
                        // timed-out sign-in stays saved, so a link that comes late still works.
                        ClearPending();
                        throw;
                    }
                    ClearPending();
                    return await FinishAsync(code, verifier, receiver.RedirectUri, nonce);
                }
                finally
                {
                    if (_active == receiver) _active = null;
                }
            }
        }

        /// <summary>
        /// Mobile: a link the game was opened with (or started by). Hands it to the waiting
        /// sign-in; otherwise, if it's the return of a sign-in saved before the game restarted (or
        /// one that already gave up), finishes it and raises <see cref="PlayerChanged"/>.
        /// Returns the player it signed in, or null if the link wasn't a sign-in.
        /// </summary>
        public async Task<Player> HandleRedirectAsync(string url)
        {
            if (_active is DeepLinkReceiver live && live.Deliver(url)) return null;
            var pending = LoadPending();
            if (pending == null) return null;
            if (!PassUrls.TryParseRedirect(url, pending.RedirectUri, out var query)) return null;
            if (!query.TryGetValue("state", out var state) || state != pending.State) return null;
            ClearPending();
            if (DateTime.UtcNow - pending.CreatedUtc > PendingLifetime) return null;
            if (query.ContainsKey("error") || !query.TryGetValue("code", out var code) || string.IsNullOrEmpty(code)) return null;
            return await FinishAsync(code, pending.Verifier, pending.RedirectUri, pending.Nonce);
        }

        /// <summary>
        /// Mobile: the player switched back to the game. If the sign-in's link doesn't follow within
        /// `grace`, SignInAsync ends as "cancelled" instead of waiting out its timeout.
        /// </summary>
        public void PlayerReturned(TimeSpan grace)
        {
            if (_active is DeepLinkReceiver live) live.PlayerReturned(grace);
        }

        sealed class PendingSignIn
        {
            public string State, Verifier, Nonce, RedirectUri;
            public DateTime CreatedUtc;
        }

        void SavePending(string state, string verifier, string nonce, string redirectUri)
        {
            _store.Save(_pendingKey, Json.Write(new Dictionary<string, object>
            {
                ["state"] = state, ["verifier"] = verifier, ["nonce"] = nonce, ["redirectUri"] = redirectUri,
                ["created"] = DateTime.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
            }));
        }

        PendingSignIn LoadPending()
        {
            var saved = _store.Load(_pendingKey);
            if (string.IsNullOrEmpty(saved)) return null;
            try
            {
                var map = Json.ParseObject(saved);
                return new PendingSignIn
                {
                    State = Json.Str(map, "state"), Verifier = Json.Str(map, "verifier"), Nonce = Json.Str(map, "nonce"),
                    RedirectUri = Json.Str(map, "redirectUri"),
                    CreatedUtc = DateTime.Parse(Json.Str(map, "created"), System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.RoundtripKind),
                };
            }
            catch (Exception e) when (e is FormatException || e is ArgumentNullException)
            {
                ClearPending();
                return null;
            }
        }

        void ClearPending()
        {
            if (_store.Load(_pendingKey) != null) _store.Delete(_pendingKey);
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

        public Task<List<Item>> ItemsAsync() => Call(token => _api.ItemsAsync(token));

        /// <summary>How many of an item the player holds (0 if none).</summary>
        public async Task<int> QuantityAsync(string key)
        {
            var item = (await ItemsAsync()).Find(i => i.key == key);
            return item?.quantity ?? 0;
        }

        public Task<int> ConsumeAsync(string key, int quantity = 1) => Call(token => _api.ConsumeAsync(token, key, quantity));

        /// <summary>
        /// Opens Gamavas's checkout for an item in the player's browser and resolves true once they
        /// hold `quantity` more of it. Like PurchaseAsync it asks until then, the timeout passes
        /// (false) or `cancel` is triggered.
        /// </summary>
        public async Task<bool> BuyAsync(string key, int quantity = 1, CancellationToken cancel = default)
        {
            var before = await QuantityAsync(key);
            if (_openBrowser != null && !_openBrowser(_api.ItemCheckoutUrl(key, quantity))) throw new GamavasPassException("browser", "Couldn't open the browser.");
            var until = DateTime.UtcNow + PurchaseTimeout;
            while (DateTime.UtcNow < until && !cancel.IsCancellationRequested)
            {
                try { await Task.Delay(PurchasePollInterval, cancel); }
                catch (TaskCanceledException) { break; }
                try
                {
                    if (await QuantityAsync(key) > before) return true;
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
