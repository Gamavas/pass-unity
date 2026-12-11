using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;

namespace Gamavas.Pass.Core
{
    /// <summary>Tokens from Gamavas. Access tokens last about an hour; refresh tokens rotate on use.</summary>
    public class TokenSet
    {
        public string AccessToken;
        public string RefreshToken;
        public string IdToken;
        public DateTime ExpiresAtUtc;
    }

    /// <summary>
    /// The Gamavas sign-in and Passport API over HTTP. Plain .NET (HttpClient), so it works in Unity on
    /// desktop and mobile, and in tests without Unity.
    /// </summary>
    public class PassApi
    {
        public const string DefaultIssuer = "https://gamavas.fun/api/auth";

        readonly HttpClient _http;
        public string Issuer { get; }
        public string ClientId { get; }
        public string ApiBase { get; }
        /// <summary>Test mode: ownership and checkout use test purchases.</summary>
        public bool Test { get; }

        public PassApi(string clientId, string issuer = DefaultIssuer, HttpClient http = null, bool test = false)
        {
            ClientId = clientId ?? throw new ArgumentNullException(nameof(clientId));
            Test = test;
            Issuer = (issuer ?? DefaultIssuer).TrimEnd('/');
            ApiBase = PassUrls.ApiBase(Issuer);
            _http = http ?? new HttpClient();
        }

        public Task<TokenSet> ExchangeCodeAsync(string code, string verifier, string redirectUri)
        {
            return TokenAsync(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code", ["code"] = code, ["code_verifier"] = verifier,
                ["redirect_uri"] = redirectUri, ["client_id"] = ClientId,
            });
        }

        public Task<TokenSet> RefreshAsync(string refreshToken)
        {
            return TokenAsync(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken, ["client_id"] = ClientId,
            });
        }

        async Task<TokenSet> TokenAsync(Dictionary<string, string> form)
        {
            var res = await Send(HttpMethod.Post, Issuer + "/oauth2/token", null, new FormUrlEncodedContent(form));
            var body = await ReadObject(res);
            if (!res.IsSuccessStatusCode) throw new GamavasPassException(Json.Str(body, "error") ?? "token_" + (int)res.StatusCode, Json.Str(body, "error_description"));
            var expiresIn = body.TryGetValue("expires_in", out var e) && e is double d ? d : 3600;
            return new TokenSet
            {
                AccessToken = Json.Str(body, "access_token"),
                RefreshToken = Json.Str(body, "refresh_token"),
                IdToken = Json.Str(body, "id_token"),
                ExpiresAtUtc = DateTime.UtcNow.AddSeconds(expiresIn),
            };
        }

        /// <summary>Checks an ID token is for this game and this sign-in (it came straight from Gamavas over TLS).</summary>
        public void CheckIdToken(string idToken, string nonce)
        {
            var parts = (idToken ?? "").Split('.');
            if (parts.Length < 2) throw new GamavasPassException("bad_id_token");
            var claims = Json.ParseObject(Encoding.UTF8.GetString(Pkce.FromBase64Url(parts[1])));
            if (Json.Str(claims, "iss") != Issuer) throw new GamavasPassException("bad_id_token", "Wrong token issuer");
            var audience = claims.TryGetValue("aud", out var aud) ? aud : null;
            var forUs = audience is string s ? s == ClientId : audience is List<object> list && list.Contains(ClientId);
            if (!forUs) throw new GamavasPassException("bad_id_token", "Token is for another game");
            if (Json.Str(claims, "nonce") != nonce) throw new GamavasPassException("bad_id_token", "Token is for another sign-in");
        }

        public async Task<Player> UserInfoAsync(string accessToken)
        {
            var res = await Send(HttpMethod.Get, Issuer + "/oauth2/userinfo", accessToken);
            var body = await ReadObject(res);
            if (!res.IsSuccessStatusCode) throw ApiError(res, body);
            return Player.FromUserInfo(body);
        }

        public async Task<Progress> ProgressAsync(string accessToken)
        {
            return Progress.From(await ApiAsync(HttpMethod.Get, "/me", accessToken));
        }

        public async Task<List<Achievement>> AchievementsAsync(string accessToken)
        {
            var body = await ApiAsync(HttpMethod.Get, "/achievements", accessToken);
            var list = body.TryGetValue("achievements", out var v) ? v as List<object> : null;
            return (list ?? new List<object>()).OfType<Dictionary<string, object>>().Select(Achievement.From).ToList();
        }

        public async Task<UnlockResult> UnlockAsync(string accessToken, string key)
        {
            return UnlockResult.From(await ApiAsync(HttpMethod.Post, "/achievements/" + Uri.EscapeDataString(key) + "/unlock", accessToken));
        }

        /// <summary>Whether the player owns your game (bought it, or it's free). In test mode, test purchases only.</summary>
        public async Task<bool> OwnsAsync(string accessToken)
        {
            return Json.Bool(await ApiAsync(HttpMethod.Get, Test ? "/entitlement?mode=test" : "/entitlement", accessToken), "owned");
        }

        /// <summary>The page where a player buys your game with Gams (a test purchase in test mode).</summary>
        public string CheckoutUrl => PassUrls.Site(Issuer) + "/pass/checkout?client_id=" + Uri.EscapeDataString(ClientId) + (Test ? "&mode=test" : "");

        /// <summary>The page where a player buys one of your items: Gamavas shows it and asks them to confirm.</summary>
        public string ItemCheckoutUrl(string key, int quantity) =>
            PassUrls.Site(Issuer) + "/pass/checkout?client_id=" + Uri.EscapeDataString(ClientId) +
            "&item=" + Uri.EscapeDataString(key) + "&quantity=" + quantity + (Test ? "&mode=test" : "");

        /// <summary>Your game's items, with what the player holds. In test mode, the test inventory.</summary>
        public async Task<List<Item>> ItemsAsync(string accessToken)
        {
            var body = await ApiAsync(HttpMethod.Get, Test ? "/items?mode=test" : "/items", accessToken);
            return Item.FromList(body.TryGetValue("items", out var v) ? v : null);
        }

        /// <summary>Uses up some of a consumable the player holds; returns how many are left.</summary>
        public async Task<int> ConsumeAsync(string accessToken, string key, int quantity)
        {
            var json = Json.Write(new Dictionary<string, object> { ["quantity"] = quantity });
            var path = "/items/" + Uri.EscapeDataString(key) + "/consume" + (Test ? "?mode=test" : "");
            var body = await ApiAsync(HttpMethod.Post, path, accessToken, new StringContent(json, Encoding.UTF8, "application/json"));
            return Json.Int(body, "quantity");
        }

        public async Task<string> BeatAsync(string accessToken, string sessionId)
        {
            var json = Json.Write(new Dictionary<string, object> { ["sessionId"] = sessionId });
            var body = await ApiAsync(HttpMethod.Post, "/sessions/beat", accessToken, new StringContent(json, Encoding.UTF8, "application/json"));
            return Json.Str(body, "sessionId");
        }

        public async Task RevokeAsync(string refreshToken)
        {
            try
            {
                await Send(HttpMethod.Post, Issuer + "/oauth2/revoke", null, new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = ClientId, ["token"] = refreshToken, ["token_type_hint"] = "refresh_token",
                }));
            }
            catch (GamavasPassException) { }
        }

        async Task<Dictionary<string, object>> ApiAsync(HttpMethod method, string path, string accessToken, HttpContent content = null)
        {
            var res = await Send(method, ApiBase + path, accessToken, content);
            var body = await ReadObject(res);
            if (!res.IsSuccessStatusCode) throw ApiError(res, body);
            return body;
        }

        static readonly Dictionary<int, string> ApiErrors = new Dictionary<int, string>
        {
            [400] = "bad_request", [401] = "signed_out", [403] = "forbidden", [404] = "not_found", [409] = "conflict", [429] = "rate_limited",
        };

        static GamavasPassException ApiError(HttpResponseMessage res, Dictionary<string, object> body)
        {
            var status = (int)res.StatusCode;
            return new GamavasPassException(ApiErrors.TryGetValue(status, out var code) ? code : "api_" + status, Json.Str(body, "error"));
        }

        async Task<HttpResponseMessage> Send(HttpMethod method, string url, string accessToken, HttpContent content = null)
        {
            var req = new HttpRequestMessage(method, url) { Content = content };
            if (accessToken != null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            try
            {
                return await _http.SendAsync(req);
            }
            catch (HttpRequestException e)
            {
                throw new GamavasPassException("network", e.Message);
            }
        }

        static async Task<Dictionary<string, object>> ReadObject(HttpResponseMessage res)
        {
            var text = await res.Content.ReadAsStringAsync();
            try { return Json.ParseObject(text); }
            catch (FormatException) { return new Dictionary<string, object>(); }
        }
    }

    public static class PassUrls
    {
        /// <summary>The Gamavas Passport API next to the issuer: …/api/auth → …/api/pass/v1.</summary>
        public static string ApiBase(string issuer)
        {
            var trimmed = issuer.TrimEnd('/');
            if (trimmed.EndsWith("/api/auth", StringComparison.Ordinal)) trimmed = trimmed.Substring(0, trimmed.Length - "/api/auth".Length);
            return trimmed + "/api/pass/v1";
        }

        /// <summary>Gamavas's site, from the issuer: …/api/auth → the site.</summary>
        public static string Site(string issuer)
        {
            var trimmed = issuer.TrimEnd('/');
            return trimmed.EndsWith("/api/auth", StringComparison.Ordinal) ? trimmed.Substring(0, trimmed.Length - "/api/auth".Length) : trimmed;
        }

        static readonly System.Text.RegularExpressions.Regex AppScheme =
            new System.Text.RegularExpressions.Regex("^[a-z](?:[a-z0-9-]*[a-z0-9])?(?:\\.[a-z0-9](?:[a-z0-9-]*[a-z0-9])?)+$");

        /// <summary>
        /// A mobile app's redirect from its bundle ID: com.Studio.Game → com.studio.game:/pass
        /// (lower case, as Gamavas stores it). Null if the ID can't be a scheme (e.g. it has an underscore).
        /// </summary>
        public static string AppRedirect(string bundleId, string path = "/pass")
        {
            var scheme = (bundleId ?? "").Trim().ToLowerInvariant();
            if (!AppScheme.IsMatch(scheme)) return null;
            if (!path.StartsWith("/")) path = "/" + path;
            return scheme + ":" + path;
        }

        /// <summary>Whether `uri` is a mobile app redirect Gamavas accepts: com.studio.game:/pass.</summary>
        public static bool IsAppRedirect(string uri)
        {
            var colon = (uri ?? "").IndexOf(':');
            if (colon <= 0) return false;
            var rest = uri.Substring(colon + 1);
            return AppScheme.IsMatch(uri.Substring(0, colon)) && rest.StartsWith("/") && !rest.StartsWith("//") && !uri.Contains("#");
        }

        /// <summary>
        /// If `url` is a return to `redirectUri` (same address, any query), its query parameters.
        /// The scheme is compared without case, as the system does when it opens the app.
        /// </summary>
        public static bool TryParseRedirect(string url, string redirectUri, out Dictionary<string, string> query)
        {
            query = null;
            if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(redirectUri)) return false;
            var mark = url.IndexOf('?');
            var address = mark < 0 ? url : url.Substring(0, mark);
            var hash = address.IndexOf('#');
            if (hash >= 0) address = address.Substring(0, hash);
            if (!string.Equals(address, redirectUri, StringComparison.OrdinalIgnoreCase)) return false;
            query = new Dictionary<string, string>();
            if (mark < 0) return true;
            var text = url.Substring(mark + 1);
            var end = text.IndexOf('#');
            if (end >= 0) text = text.Substring(0, end);
            foreach (var pair in text.Split('&'))
            {
                if (pair.Length == 0) continue;
                var eq = pair.IndexOf('=');
                var key = Decode(eq < 0 ? pair : pair.Substring(0, eq));
                if (!query.ContainsKey(key)) query[key] = eq < 0 ? "" : Decode(pair.Substring(eq + 1));
            }
            return true;
        }

        static string Decode(string value) => Uri.UnescapeDataString(value.Replace('+', ' '));

        public static string Authorize(string issuer, string clientId, string redirectUri, IEnumerable<string> scopes, string state, string nonce, string challenge)
        {
            var query = new Dictionary<string, string>
            {
                ["response_type"] = "code", ["client_id"] = clientId, ["redirect_uri"] = redirectUri,
                ["scope"] = string.Join(" ", scopes), ["state"] = state, ["nonce"] = nonce,
                ["code_challenge"] = challenge, ["code_challenge_method"] = "S256",
            };
            return issuer.TrimEnd('/') + "/oauth2/authorize?" + string.Join("&", query.Select(p => p.Key + "=" + Uri.EscapeDataString(p.Value)));
        }
    }
}
