// Tests for the Gamavas Passport Unity SDK's core, run outside Unity:
//   dotnet run                 unit tests (no network)
//   dotnet run -- live          also signs in against Gamavas, given GAMAVAS_* variables (see LiveTests)
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Gamavas.Pass.Core;

static class Program
{
    static int _failed;
    static int _passed;

    static void Check(string name, bool ok, string detail = "")
    {
        Console.WriteLine((ok ? "PASS  " : "FAIL  ") + name + (detail.Length > 0 ? "  " + detail : ""));
        if (ok) _passed++; else _failed++;
    }

    static async Task Expect<T>(string name, Func<Task> act, Func<T, bool> matches = null) where T : Exception
    {
        try
        {
            await act();
            Check(name, false, "no exception");
        }
        catch (T e)
        {
            Check(name, matches == null || matches(e), e.Message);
        }
        catch (Exception e)
        {
            Check(name, false, e.GetType().Name + ": " + e.Message);
        }
    }

    static async Task<int> Main(string[] args)
    {
        JsonTests();
        PkceTests();
        await LoopbackTests();
        await ClientTests();
        await MobileTests();
        if (args.Contains("live")) await LiveTests.Run(Check);
        Console.WriteLine($"{_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    static void JsonTests()
    {
        var map = Json.ParseObject("{\"a\":\"x\\\"y\\u00e9\",\"n\":12.5,\"t\":true,\"z\":null,\"list\":[1,{\"k\":\"v\"}],\"e\":{}}");
        Check("json: strings, escapes and unicode", Json.Str(map, "a") == "x\"yé");
        Check("json: numbers, booleans, null", (double)map["n"] == 12.5 && Json.Bool(map, "t") && map["z"] == null);
        Check("json: nested arrays and objects", map["list"] is List<object> l && l.Count == 2 && Json.Str((Dictionary<string, object>)l[1], "k") == "v");
        var round = Json.ParseObject(Json.Write(new Dictionary<string, object> { ["s"] = "a\"b\n", ["n"] = 3, ["b"] = false, ["x"] = null }));
        Check("json: writes what it reads", Json.Str(round, "s") == "a\"b\n" && Json.Int(round, "n") == 3 && round["x"] == null);
        var bad = 0;
        foreach (var text in new[] { "{", "{\"a\":}", "[1,]", "tru", "{\"a\":1} x", "\"open" })
        {
            try { Json.Parse(text); } catch (FormatException) { bad++; }
        }
        Check("json: rejects broken input", bad == 6, bad + "/6");
    }

    static void PkceTests()
    {
        Check("pkce: matches the RFC 7636 example", Pkce.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk") == "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM");
        var a = Pkce.RandomToken();
        Check("pkce: random tokens are url-safe and differ", a.Length >= 43 && a.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_') && a != Pkce.RandomToken());
        var url = new Uri(PassUrls.Authorize("https://g.example/api/auth", "c1", "http://127.0.0.1:5000/", new[] { "openid", "progress" }, "s", "n", "ch"));
        Check("urls: authorize asks for PKCE and escapes the redirect", url.AbsolutePath == "/api/auth/oauth2/authorize" && url.Query.Contains("code_challenge_method=S256") && url.Query.Contains("redirect_uri=http%3A%2F%2F127.0.0.1%3A5000%2F") && url.Query.Contains("scope=openid%20progress"));
        Check("urls: API sits next to the issuer", PassUrls.ApiBase("https://g.example/api/auth/") == "https://g.example/api/pass/v1");
    }

    static async Task LoopbackTests()
    {
        using (var http = new HttpClient())
        {
            using (var receiver = new LoopbackReceiver())
            {
                Check("loopback: listens on 127.0.0.1 with a port", receiver.RedirectUri.StartsWith("http://127.0.0.1:") && receiver.RedirectUri.EndsWith("/"));
                var waiting = receiver.WaitForCodeAsync("good", TimeSpan.FromSeconds(10));
                var wrong = await http.GetAsync(receiver.RedirectUri + "?state=other&code=evil");
                Check("loopback: another sign-in's state is turned away", wrong.StatusCode == HttpStatusCode.BadRequest && !waiting.IsCompleted);
                var right = await http.GetAsync(receiver.RedirectUri + "?state=good&code=abc123");
                var page = await right.Content.ReadAsStringAsync();
                Check("loopback: returns the code and tells the player to go back", await waiting == "abc123" && page.Contains("close this window"));
            }
            using (var receiver = new LoopbackReceiver())
            {
                var waiting = receiver.WaitForCodeAsync("s", TimeSpan.FromSeconds(10));
                await http.GetAsync(receiver.RedirectUri + "?state=s&error=access_denied");
                await Expect<GamavasPassException>("loopback: a declined sign-in is reported", () => waiting, e => e.Code == "access_denied");
            }
            using (var receiver = new LoopbackReceiver())
            {
                await Expect<GamavasPassException>("loopback: gives up after the timeout", () => receiver.WaitForCodeAsync("s", TimeSpan.FromMilliseconds(300)), e => e.Code == "timeout");
            }
        }
    }

    /// <summary>A fake Gamavas: answers token, userinfo and API calls, and records what was asked.</summary>
    sealed class FakeGamavas : HttpMessageHandler
    {
        public readonly List<string> Calls = new List<string>();
        public int RefreshCount;
        public bool Disconnected;
        public string Nonce = "n1";
        public int EntitlementChecks;
        /// <summary>The game counts as owned after this many entitlement checks.</summary>
        public int OwnedAfter = int.MaxValue;
        public int ItemChecks;
        /// <summary>Potions held; the sword counts as bought after this many item checks.</summary>
        public int Potions = 3;
        public int SwordAfter = int.MaxValue;
        public string LastBody;

        static string IdToken(string nonce) =>
            "x." + Pkce.Base64Url(Encoding.UTF8.GetBytes(Json.Write(new Dictionary<string, object> { ["iss"] = "https://g.example/api/auth", ["aud"] = "c1", ["nonce"] = nonce }))) + ".y";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            var path = request.RequestUri.AbsolutePath;
            Calls.Add(request.Method + " " + path);
            var body = request.Content != null ? await request.Content.ReadAsStringAsync() : "";
            string json;
            var status = HttpStatusCode.OK;
            if (path.EndsWith("/oauth2/token"))
            {
                if (body.Contains("grant_type=refresh_token"))
                {
                    RefreshCount++;
                    if (Disconnected) return Reply(HttpStatusCode.BadRequest, "{\"error\":\"invalid_grant\"}");
                    json = "{\"access_token\":\"at" + RefreshCount + "\",\"refresh_token\":\"rt" + RefreshCount + "\",\"expires_in\":3600}";
                }
                else json = "{\"access_token\":\"at0\",\"refresh_token\":\"rt0\",\"expires_in\":1,\"id_token\":\"" + IdToken(Nonce) + "\"}";
            }
            else if (path.EndsWith("/oauth2/userinfo")) json = "{\"sub\":\"u1\",\"preferred_username\":\"ace\",\"name\":\"Ace\",\"picture\":\"https://x/a.png\"}";
            else if (path.EndsWith("/achievements/boss/unlock")) { status = HttpStatusCode.Forbidden; json = "{\"error\":\"Only your server can unlock this achievement.\"}"; }
            else if (path.EndsWith("/unlock")) json = "{\"newlyUnlocked\":true,\"xpAwarded\":20,\"achievement\":{\"key\":\"win\",\"name\":\"Win\",\"iconUrl\":null}}";
            else if (path.EndsWith("/achievements")) json = "{\"achievements\":[{\"key\":\"win\",\"name\":\"Win\",\"xp\":20,\"unlocked\":true}]}";
            else if (path.EndsWith("/me")) json = "{\"id\":\"u1\",\"xp\":30,\"level\":1,\"title\":\"Rookie\",\"toNextLevel\":20}";
            else if (path.EndsWith("/sessions/beat")) json = "{\"sessionId\":\"s1\"}";
            else if (path.EndsWith("/items/potion/consume"))
            {
                LastBody = body + " " + request.RequestUri.Query;
                var n = (int)(double)Json.ParseObject(body)["quantity"];
                if (n > Potions) { status = HttpStatusCode.Conflict; json = "{\"error\":\"The player doesn't have that many.\"}"; }
                else { Potions -= n; json = "{\"key\":\"potion\",\"quantity\":" + Potions + "}"; }
            }
            else if (path.EndsWith("/items"))
            {
                ItemChecks++;
                var sword = ItemChecks > SwordAfter ? 1 : 0;
                json = "{\"items\":[{\"key\":\"gold-sword\",\"name\":\"Gold sword\",\"description\":\"\",\"iconUrl\":null,\"priceGams\":500,\"kind\":\"permanent\",\"onSale\":true,\"quantity\":" + sword + ",\"owned\":" + (sword > 0 ? "true" : "false") + "}," +
                    "{\"key\":\"potion\",\"name\":\"Potion\",\"description\":\"Heals\",\"iconUrl\":null,\"priceGams\":50,\"kind\":\"consumable\",\"onSale\":true,\"quantity\":" + Potions + ",\"owned\":" + (Potions > 0 ? "true" : "false") + "}],\"livemode\":true}";
            }
            else if (path.EndsWith("/entitlement")) { EntitlementChecks++; json = "{\"owned\":" + (EntitlementChecks > OwnedAfter ? "true" : "false") + ",\"free\":false,\"priceCents\":499}"; }
            else if (path.EndsWith("/oauth2/revoke")) json = "{}";
            else { status = HttpStatusCode.NotFound; json = "{}"; }
            return Reply(status, json);
        }

        static HttpResponseMessage Reply(HttpStatusCode status, string json) =>
            new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    static async Task ClientTests()
    {
        var fake = new FakeGamavas();
        var api = new PassApi("c1", "https://g.example/api/auth", new HttpClient(fake));
        var store = new MemoryTokenStore();
        var client = new PassClient(api, store, null);
        Player changed = null;
        client.PlayerChanged += p => changed = p;

        var player = await client.FinishAsync("code", "verifier", "http://127.0.0.1:1/", "n1");
        Check("client: sign-in gets the player", player.id == "u1" && player.handle == "ace" && player.email == null && changed == player);
        Check("client: remembers the player for next time", new PassClient(api, store, null).Player?.handle == "ace");

        await Expect<GamavasPassException>("client: an ID token for another sign-in is refused", () => client.FinishAsync("code", "v", "http://127.0.0.1:1/", "other-nonce"), e => e.Code == "bad_id_token");

        await Task.Delay(1100);
        var unlock = await client.UnlockAsync("win");
        Check("client: an expired token is refreshed before calling", fake.RefreshCount == 1 && unlock.newlyUnlocked && unlock.xpAwarded == 20 && unlock.name == "Win");
        var list = await client.AchievementsAsync();
        Check("client: achievements", list.Count == 1 && list[0].unlocked && list[0].xp == 20);
        Check("client: progress", (await client.ProgressAsync()).xp == 30);
        await Expect<GamavasPassException>("client: API errors keep Gamavas's message", () => client.UnlockAsync("boss"), e => e.Code == "forbidden" && e.Message.Contains("server"));
        await client.BeatAsync();
        Check("client: heartbeat", fake.Calls.Contains("POST /api/pass/v1/sessions/beat"));

        // Disconnected in Gamavas settings: refreshing fails, so the player is signed out.
        var fake2 = new FakeGamavas();
        var api2 = new PassApi("c1", "https://g.example/api/auth", new HttpClient(fake2));
        var client2 = new PassClient(api2, new MemoryTokenStore(), null);
        await client2.FinishAsync("code", "v", "http://127.0.0.1:1/", "n1");
        await Task.Delay(1100);
        fake2.Disconnected = true;
        await Expect<GamavasPassException>("client: disconnected game is signed out", () => client2.UnlockAsync("win"), e => e.Code == "signed_out");
        Check("client: and forgets the player", client2.Player == null);

        Check("client: the access token for your server is the current one", await client.GetAccessTokenAsync() == "at1");
        await client.SignOutAsync();
        Check("client: no access token once signed out", await client.GetAccessTokenAsync() == null);
        Check("client: sign out revokes and forgets", client.Player == null && store.Load("gamavas-pass:c1") == null && fake.Calls.Contains("POST /api/auth/oauth2/revoke"));

        // Buying on desktop: the checkout opens in the browser, then it asks until the game is owned.
        var fake4 = new FakeGamavas { OwnedAfter = 2 };
        var api4 = new PassApi("c1", "https://g.example/api/auth", new HttpClient(fake4));
        string checkoutOpened = null;
        var client4 = new PassClient(api4, new MemoryTokenStore(), url => { checkoutOpened = url; return true; });
        await client4.FinishAsync("code", "v", "http://127.0.0.1:1/", "n1");
        client4.PurchasePollInterval = TimeSpan.FromMilliseconds(50);
        Check("purchase: not owned first", !await client4.OwnsAsync());
        Check("purchase: opens the checkout and returns true once owned", await client4.PurchaseAsync() && checkoutOpened == "https://g.example/pass/checkout?client_id=c1");
        Check("purchase: test mode opens the test checkout", new PassApi("c1", "https://g.example/api/auth", null, true).CheckoutUrl == "https://g.example/pass/checkout?client_id=c1&mode=test");
        var fake5 = new FakeGamavas();
        var client5 = new PassClient(new PassApi("c1", "https://g.example/api/auth", new HttpClient(fake5)), new MemoryTokenStore(), url => true);
        await client5.FinishAsync("code", "v", "http://127.0.0.1:1/", "n1");
        client5.PurchasePollInterval = TimeSpan.FromMilliseconds(50);
        client5.PurchaseTimeout = TimeSpan.FromMilliseconds(300);
        Check("purchase: false if the player never buys", !await client5.PurchaseAsync());
        using (var cancel = new CancellationTokenSource(150))
        {
            client5.PurchaseTimeout = TimeSpan.FromMinutes(5);
            Check("purchase: false when the game cancels", !await client5.PurchaseAsync(cancel.Token));
        }

        // Items: the inventory, using up consumables, and buying through Gamavas's checkout.
        var fake6 = new FakeGamavas { SwordAfter = 2 };
        string itemCheckout = null;
        var client6 = new PassClient(new PassApi("c1", "https://g.example/api/auth", new HttpClient(fake6)), new MemoryTokenStore(), url => { itemCheckout = url; return true; });
        await client6.FinishAsync("code", "v", "http://127.0.0.1:1/", "n1");
        client6.PurchasePollInterval = TimeSpan.FromMilliseconds(50);
        var items = await client6.ItemsAsync();
        Check("items: the inventory", items.Count == 2 && items[1].key == "potion" && items[1].quantity == 3 && items[1].kind == "consumable" && items[0].priceGams == 500 && !items[0].owned);
        Check("items: consume returns what's left", await client6.ConsumeAsync("potion", 2) == 1 && fake6.LastBody.Contains("\"quantity\":2"));
        await Expect<GamavasPassException>("items: using more than they hold is a conflict", () => client6.ConsumeAsync("potion", 5), e => e.Code == "conflict");
        Check("items: buying opens the item checkout and returns true once held", await client6.BuyAsync("gold-sword") && itemCheckout == "https://g.example/pass/checkout?client_id=c1&item=gold-sword&quantity=1");
        Check("items: test mode uses the test checkout", new PassApi("c1", "https://g.example/api/auth", null, true).ItemCheckoutUrl("potion", 5) == "https://g.example/pass/checkout?client_id=c1&item=potion&quantity=5&mode=test");

        // The full desktop flow, with a fake browser that follows the authorize URL to the loopback.
        var fake3 = new FakeGamavas();
        var api3 = new PassApi("c1", "https://g.example/api/auth", new HttpClient(fake3));
        string opened = null;
        var browserHttp = new HttpClient();
        var client3 = new PassClient(api3, new MemoryTokenStore(), url =>
        {
            opened = url;
            var q = System.Web.HttpUtility.ParseQueryString(new Uri(url).Query);
            fake3.Nonce = q["nonce"];
            _ = Task.Run(async () => { await Task.Delay(200); await browserHttp.GetAsync(q["redirect_uri"] + "?state=" + q["state"] + "&code=xyz"); });
            return true;
        });
        var p3 = await client3.SignInAsync(email: true);
        Check("desktop flow: browser opens, the loopback catches the code, the player is signed in", p3.handle == "ace" && opened.Contains("scope=openid%20profile%20offline_access%20progress%20email"));

        using (var receiver = new LoopbackReceiver("game/cb"))
        {
            Check("loopback: uses the path it's given", receiver.RedirectUri.EndsWith("/game/cb/"));
        }
    }

    const string App = "com.studio.game:/pass";

    /// <summary>The query of the authorize URL a sign-in opened.</summary>
    static System.Collections.Specialized.NameValueCollection AuthorizeQuery(string url) =>
        System.Web.HttpUtility.ParseQueryString(new Uri(url).Query);

    static async Task MobileTests()
    {
        // Redirect addresses: the same rule as Gamavas's (RFC 8252 reverse-domain schemes).
        Check("mobile urls: redirect from the bundle ID, in lower case", PassUrls.AppRedirect("com.Studio.Game") == App);
        Check("mobile urls: a bundle ID that can't be a scheme gives none", PassUrls.AppRedirect("com.studio.my_game") == null && PassUrls.AppRedirect("game") == null);
        Check("mobile urls: what counts as an app redirect",
            PassUrls.IsAppRedirect(App) && !PassUrls.IsAppRedirect("com.studio.game://pass") && !PassUrls.IsAppRedirect("com.studio.game:pass")
            && !PassUrls.IsAppRedirect("mygame:/pass") && !PassUrls.IsAppRedirect("https://game.example/"));
        Check("mobile urls: reads a return's query",
            PassUrls.TryParseRedirect("COM.Studio.Game:/pass?state=a%20b&code=x+y&code=ignored", App, out var q) && q["state"] == "a b" && q["code"] == "x y");
        Check("mobile urls: another address isn't a return",
            !PassUrls.TryParseRedirect("com.studio.game:/other?code=x", App, out _) && !PassUrls.TryParseRedirect("com.evil.game:/pass?code=x", App, out _));

        // The options a game gives at Init.
        Check("mobile options: default from the bundle ID", NativeBackendRedirect(new Gamavas.Pass.GamavasPassOptions()) == "com.example.game:/pass");
        Check("mobile options: the scheme is lowered, the path kept", NativeBackendRedirect(new Gamavas.Pass.GamavasPassOptions { RedirectUri = "Com.Studio.Game:/Back" }) == "com.studio.game:/Back");
        await Expect<ArgumentException>("mobile options: a web address is refused", () => { NativeBackendRedirect(new Gamavas.Pass.GamavasPassOptions { RedirectUri = "https://game.example/" }); return Task.CompletedTask; });

        // The receiver on its own.
        using (var receiver = new DeepLinkReceiver(App))
        {
            var waiting = receiver.WaitForCodeAsync("good", TimeSpan.FromSeconds(10));
            Check("deep link: another sign-in's state is ignored", !receiver.Deliver(App + "?state=other&code=evil") && !waiting.IsCompleted);
            Check("deep link: another app's link is ignored", !receiver.Deliver("com.other.app:/pass?state=good&code=evil") && !waiting.IsCompleted);
            Check("deep link: the return gives the code", receiver.Deliver(App + "?state=good&code=abc") && await waiting == "abc");
            Check("deep link: nothing waiting, nothing taken", !receiver.Deliver(App + "?state=good&code=again"));
        }
        using (var receiver = new DeepLinkReceiver(App))
        {
            var waiting = receiver.WaitForCodeAsync("s", TimeSpan.FromSeconds(10));
            receiver.Deliver(App + "?state=s&error=access_denied");
            await Expect<GamavasPassException>("deep link: a declined sign-in is reported", () => waiting, e => e.Code == "access_denied");
        }
        using (var receiver = new DeepLinkReceiver(App))
        {
            await Expect<GamavasPassException>("deep link: gives up after the timeout", () => receiver.WaitForCodeAsync("s", TimeSpan.FromMilliseconds(200)), e => e.Code == "timeout");
            var waiting = receiver.WaitForCodeAsync("s", TimeSpan.FromSeconds(10));
            receiver.PlayerReturned(TimeSpan.FromMilliseconds(100));
            await Expect<GamavasPassException>("deep link: back in the game with no link ends the wait", () => waiting, e => e.Code == "cancelled");
            var again = receiver.WaitForCodeAsync("t", TimeSpan.FromSeconds(10));
            receiver.PlayerReturned(TimeSpan.FromMilliseconds(300));
            receiver.Deliver(App + "?state=t&code=fast");
            Check("deep link: a link inside the grace still signs in", await again == "fast");
        }

        // The whole mobile flow: the browser opens, the system brings the game back with the link.
        {
            var fake = new FakeGamavas();
            var store = new MemoryTokenStore();
            var receiver = new DeepLinkReceiver(App);
            PassClient client = null;
            string opened = null;
            client = new PassClient(new PassApi("c1", "https://g.example/api/auth", new HttpClient(fake)), store, url =>
            {
                opened = url;
                var q = AuthorizeQuery(url);
                fake.Nonce = q["nonce"];
                Check("mobile flow: the sign-in is saved before the browser opens", store.Load("gamavas-pass:pending:c1") != null);
                _ = Task.Run(async () => { await Task.Delay(100); await client.HandleRedirectAsync(App + "?state=" + q["state"] + "&code=xyz"); });
                return true;
            }, () => receiver);
            var player = await client.SignInAsync();
            Check("mobile flow: the link signs the player in", player.handle == "ace" && AuthorizeQuery(opened)["redirect_uri"] == App);
            Check("mobile flow: nothing left saved", store.Load("gamavas-pass:pending:c1") == null);
        }

        // The phone closed the game while the browser was open: the link starts it again.
        {
            var fake = new FakeGamavas();
            var store = new MemoryTokenStore();
            string state = null;
            var before = new PassClient(new PassApi("c1", "https://g.example/api/auth", new HttpClient(fake)), store, url =>
            {
                var q = AuthorizeQuery(url);
                state = q["state"];
                fake.Nonce = q["nonce"];
                return true;
            }, () => new DeepLinkReceiver(App));
            using (var killed = new CancellationTokenSource(100))
            {
                await Expect<GamavasPassException>("restart: the first run never sees the link", () => before.SignInAsync(cancel: killed.Token), e => e.Code == "cancelled");
            }
            var after = new PassClient(new PassApi("c1", "https://g.example/api/auth", new HttpClient(fake)), store, url => true, () => new DeepLinkReceiver(App));
            Player changed = null;
            after.PlayerChanged += p => changed = p;
            Check("restart: an unrelated link does nothing", await after.HandleRedirectAsync("com.studio.game:/shop?item=1") == null);
            Check("restart: a link with another state does nothing", await after.HandleRedirectAsync(App + "?state=forged&code=evil") == null);
            var link = App + "?state=" + state + "&code=xyz";
            var player = await after.HandleRedirectAsync(link);
            Check("restart: the next run finishes the sign-in", player?.handle == "ace" && changed == player && after.Player == player);
            var tokenCalls = fake.Calls.Count(c => c.EndsWith("/oauth2/token"));
            Check("restart: the same link twice signs in once", await after.HandleRedirectAsync(link) == null && fake.Calls.Count(c => c.EndsWith("/oauth2/token")) == tokenCalls);
        }

        // Back in the game, the sign-in gave up; then the player finished in the browser after all.
        {
            var fake = new FakeGamavas();
            var receiver = new DeepLinkReceiver(App);
            string state = null;
            var client = new PassClient(new PassApi("c1", "https://g.example/api/auth", new HttpClient(fake)), new MemoryTokenStore(), url =>
            {
                var q = AuthorizeQuery(url);
                state = q["state"];
                fake.Nonce = q["nonce"];
                _ = Task.Run(async () => { await Task.Delay(50); receiver.PlayerReturned(TimeSpan.FromMilliseconds(50)); });
                return true;
            }, () => receiver);
            await Expect<GamavasPassException>("late link: coming back without it ends SignInAsync", () => client.SignInAsync(), e => e.Code == "cancelled");
            var player = await client.HandleRedirectAsync(App + "?state=" + state + "&code=xyz");
            Check("late link: arriving afterwards still signs the player in", player?.handle == "ace" && client.Player == player);
        }

        // Declined: reported, and nothing is kept for later.
        {
            var store = new MemoryTokenStore();
            var receiver = new DeepLinkReceiver(App);
            PassClient client = null;
            client = new PassClient(new PassApi("c1", "https://g.example/api/auth", new HttpClient(new FakeGamavas())), store, url =>
            {
                var q = AuthorizeQuery(url);
                _ = Task.Run(async () => { await Task.Delay(50); await client.HandleRedirectAsync(App + "?state=" + q["state"] + "&error=access_denied"); });
                return true;
            }, () => receiver);
            await Expect<GamavasPassException>("declined: SignInAsync reports it", () => client.SignInAsync(), e => e.Code == "access_denied");
            Check("declined: nothing left saved", store.Load("gamavas-pass:pending:c1") == null);
        }

        // An old saved sign-in isn't finished (its code has expired anyway).
        {
            var fake = new FakeGamavas();
            var store = new MemoryTokenStore();
            string state = null;
            var client = new PassClient(new PassApi("c1", "https://g.example/api/auth", new HttpClient(fake)), store, url =>
            {
                state = AuthorizeQuery(url)["state"];
                return true;
            }, () => new DeepLinkReceiver(App));
            using (var killed = new CancellationTokenSource(50))
            {
                try { await client.SignInAsync(cancel: killed.Token); } catch (GamavasPassException) { }
            }
            client.PendingLifetime = TimeSpan.Zero;
            Check("expired: an old sign-in's link does nothing", await client.HandleRedirectAsync(App + "?state=" + state + "&code=xyz") == null && !fake.Calls.Any(c => c.EndsWith("/oauth2/token")));
        }

        // Through Unity: the backend hears the system's link and the game's focus.
        {
            UnityEngine.Application.identifier = "com.studio.game";
            UnityEngine.Application.absoluteURL = "";
            var backend = new Gamavas.Pass.NativeBackend("c-unity", new Gamavas.Pass.GamavasPassOptions { Analytics = false }, mobile: true);
            UnityEngine.Application.OpenedUrls.Clear();
            var signIn = backend.SignInAsync(false);
            var url = UnityEngine.Application.OpenedUrls.LastOrDefault() ?? "";
            Check("unity mobile: opens the browser with the app's redirect", AuthorizeQuery(url)["redirect_uri"] == App);
            UnityEngine.Application.ActivateDeepLink(App + "?state=" + AuthorizeQuery(url)["state"] + "&error=access_denied");
            await Expect<GamavasPassException>("unity mobile: the system's link reaches the sign-in", () => signIn, e => e.Code == "access_denied");
        }
    }

    static string NativeBackendRedirect(Gamavas.Pass.GamavasPassOptions options) => Gamavas.Pass.NativeBackend.MobileRedirect(options);
}

/// <summary>
/// Signs in against a real Gamavas. Needs a code from a browser sign-in with PKCE:
/// GAMAVAS_ISSUER, GAMAVAS_CLIENT_ID, GAMAVAS_CODE, GAMAVAS_VERIFIER, GAMAVAS_REDIRECT, GAMAVAS_NONCE,
/// and GAMAVAS_ACHIEVEMENT (a client achievement to unlock).
/// </summary>
static class LiveTests
{
    public static async Task Run(Action<string, bool, string> check)
    {
        string Env(string name) => Environment.GetEnvironmentVariable(name) ?? throw new InvalidOperationException(name + " not set");
        var api = new PassApi(Env("GAMAVAS_CLIENT_ID"), Env("GAMAVAS_ISSUER"));
        var client = new PassClient(api, new MemoryTokenStore(), null);
        var player = await client.FinishAsync(Env("GAMAVAS_CODE"), Env("GAMAVAS_VERIFIER"), Env("GAMAVAS_REDIRECT"), Env("GAMAVAS_NONCE"));
        check("live: code exchange, ID token and userinfo", player.id != null && player.handle != null, player.handle);
        var before = await client.ProgressAsync();
        var unlock = await client.UnlockAsync(Env("GAMAVAS_ACHIEVEMENT"));
        var after = await client.ProgressAsync();
        check("live: unlock adds XP to the profile", unlock.newlyUnlocked && after.xp == before.xp + unlock.xpAwarded && unlock.xpAwarded > 0, $"{before.xp} -> {after.xp}");
        var again = await client.UnlockAsync(Env("GAMAVAS_ACHIEVEMENT"));
        check("live: unlocking again changes nothing", !again.newlyUnlocked && again.xpAwarded == 0, "");
        var list = await client.AchievementsAsync();
        check("live: achievements list shows it unlocked", list.Any(a => a.key == Env("GAMAVAS_ACHIEVEMENT") && a.unlocked), list.Count + " listed");
        try { await client.UnlockAsync("server-only"); check("live: server-only refused", false, "unlocked"); }
        catch (GamavasPassException e) { check("live: server-only refused with Gamavas's message", e.Code == "forbidden", e.Message); }
        await client.BeatAsync();
        check("live: heartbeat accepted", true, "");
        var refreshed = await api.RefreshAsync(GetRefresh(client));
        check("live: refresh token rotates", refreshed.AccessToken != null && refreshed.RefreshToken != null, "");
    }

    static string GetRefresh(PassClient client)
    {
        var field = typeof(PassClient).GetField("_tokens", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        return ((TokenSet)field.GetValue(client)).RefreshToken;
    }
}
