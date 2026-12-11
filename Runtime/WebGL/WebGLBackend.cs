using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Gamavas.Pass.Core;
using UnityEngine;

namespace Gamavas.Pass
{
    /// <summary>
    /// WebGL: calls the Gamavas script (sdk/pass.js) in the page through GamavasPass.jslib. Results
    /// come back as JSON through SendMessage to the GamavasPassBridge object.
    /// </summary>
    sealed class WebGLBackend : IPassBackend
    {
        [DllImport("__Internal")] static extern void GamavasPass_Init(string clientId, string issuer, int analytics, int test);
        [DllImport("__Internal")] static extern void GamavasPass_SignIn(int id, int email);
        [DllImport("__Internal")] static extern void GamavasPass_SignOut(int id);
        [DllImport("__Internal")] static extern void GamavasPass_Unlock(int id, string key, int notify);
        [DllImport("__Internal")] static extern void GamavasPass_Achievements(int id);
        [DllImport("__Internal")] static extern void GamavasPass_Progress(int id);
        [DllImport("__Internal")] static extern void GamavasPass_Owns(int id);
        [DllImport("__Internal")] static extern void GamavasPass_Purchase(int id);
        [DllImport("__Internal")] static extern void GamavasPass_AccessToken(int id);
        [DllImport("__Internal")] static extern void GamavasPass_Items(int id);
        [DllImport("__Internal")] static extern void GamavasPass_Buy(int id, string key, int quantity);
        [DllImport("__Internal")] static extern void GamavasPass_Consume(int id, string key, int quantity);

        readonly TaskCompletionSource<bool> _ready = new TaskCompletionSource<bool>();
        readonly Dictionary<int, TaskCompletionSource<object>> _pending = new Dictionary<int, TaskCompletionSource<object>>();
        int _nextId;

        public Player Player { get; private set; }
        public event Action<Player> PlayerChanged;
        public Task Ready => _ready.Task;

        public WebGLBackend(string clientId, GamavasPassOptions options)
        {
            GamavasPassBridge.Create(this);
            GamavasPass_Init(clientId, options.Issuer, options.Analytics ? 1 : 0, options.Test ? 1 : 0);
        }

        Task<object> Request(Action<int> call)
        {
            var id = ++_nextId;
            var tcs = new TaskCompletionSource<object>();
            _pending[id] = tcs;
            call(id);
            return tcs.Task;
        }

        static Dictionary<string, object> Map(object value) => value as Dictionary<string, object>;

        public async Task<Player> SignInAsync(bool email)
        {
            var result = await Request(id => GamavasPass_SignIn(id, email ? 1 : 0));
            return Player.FromUserInfo(Map(result));
        }

        public async Task SignOutAsync() => await Request(GamavasPass_SignOut);

        public async Task<UnlockResult> UnlockAsync(string key, bool notify) =>
            UnlockResult.From(Map(await Request(id => GamavasPass_Unlock(id, key, notify ? 1 : 0))));

        public async Task<List<Achievement>> AchievementsAsync()
        {
            var list = await Request(GamavasPass_Achievements) as List<object> ?? new List<object>();
            return list.OfType<Dictionary<string, object>>().Select(Achievement.From).ToList();
        }

        public async Task<Progress> ProgressAsync() => Progress.From(Map(await Request(GamavasPass_Progress)));

        public async Task<bool> OwnsAsync() => await Request(GamavasPass_Owns) is bool owned && owned;

        public async Task<bool> PurchaseAsync() => await Request(GamavasPass_Purchase) is bool owned && owned;

        public async Task<string> GetAccessTokenAsync() => await Request(GamavasPass_AccessToken) as string;

        public async Task<List<Item>> ItemsAsync() => Item.FromList(await Request(GamavasPass_Items));

        public async Task<bool> BuyAsync(string key, int quantity) =>
            await Request(id => GamavasPass_Buy(id, key, quantity)) is bool bought && bought;

        public async Task<int> ConsumeAsync(string key, int quantity) =>
            await Request(id => GamavasPass_Consume(id, key, quantity)) is double left ? (int)left : 0;

        internal void OnReady(string json)
        {
            var map = Json.ParseObject(json);
            if (map.ContainsKey("error")) { _ready.TrySetException(new GamavasPassException("script", "Couldn't load the Gamavas script.")); return; }
            SetPlayer(Map(map.TryGetValue("player", out var p) ? p : null));
            _ready.TrySetResult(true);
        }

        internal void OnPlayerChanged(string json)
        {
            var map = Json.ParseObject(json);
            SetPlayer(Map(map.TryGetValue("player", out var p) ? p : null));
        }

        void SetPlayer(Dictionary<string, object> map)
        {
            Player = map == null ? null : Player.FromUserInfo(map);
            PlayerChanged?.Invoke(Player);
        }

        internal void OnResult(string json)
        {
            var map = Json.ParseObject(json);
            var id = Json.Int(map, "id");
            if (!_pending.TryGetValue(id, out var tcs)) return;
            _pending.Remove(id);
            if (Json.Bool(map, "ok")) tcs.TrySetResult(map.TryGetValue("data", out var data) ? data : null);
            else tcs.TrySetException(new GamavasPassException(Json.Str(map, "code") ?? "error", Json.Str(map, "message")));
        }
    }
}
