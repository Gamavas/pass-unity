using System;
using System.Collections.Generic;
using System.Linq;

namespace Gamavas.Pass.Core
{
    /// <summary>A player signed in with Gamavas.</summary>
    [Serializable]
    public class Player
    {
        /// <summary>The Gamavas ID: the same for this player in every game.</summary>
        public string id;
        public string handle;
        public string displayName;
        public string avatarUrl;
        /// <summary>Only when the game asked for email and the player agreed to share it.</summary>
        public string email;

        internal static Player FromUserInfo(Dictionary<string, object> info)
        {
            return new Player
            {
                id = Json.Str(info, "sub") ?? Json.Str(info, "id"),
                handle = Empty(Json.Str(info, "preferred_username") ?? Json.Str(info, "handle")),
                displayName = Empty(Json.Str(info, "name") ?? Json.Str(info, "displayName")),
                avatarUrl = Empty(Json.Str(info, "picture") ?? Json.Str(info, "avatarUrl")),
                email = Empty(Json.Str(info, "email")),
            };
        }

        internal Dictionary<string, object> ToMap()
        {
            return new Dictionary<string, object>
            {
                ["id"] = id, ["handle"] = handle, ["displayName"] = displayName, ["avatarUrl"] = avatarUrl, ["email"] = email,
            };
        }

        static string Empty(string s) => string.IsNullOrEmpty(s) ? null : s;
    }

    [Serializable]
    public class Achievement
    {
        public string key;
        public string name;
        public string description;
        public string iconUrl;
        public int xp;
        public bool unlocked;
        public string unlockedAt;

        internal static Achievement From(Dictionary<string, object> m)
        {
            return new Achievement
            {
                key = Json.Str(m, "key"), name = Json.Str(m, "name"), description = Json.Str(m, "description"),
                iconUrl = Json.Str(m, "iconUrl"), xp = Json.Int(m, "xp"), unlocked = Json.Bool(m, "unlocked"),
                unlockedAt = Json.Str(m, "unlockedAt"),
            };
        }
    }

    [Serializable]
    public class UnlockResult
    {
        /// <summary>False if the player already had it: unlocking again changes nothing.</summary>
        public bool newlyUnlocked;
        /// <summary>XP added to the player's Gamavas profile, after Gamavas's limits.</summary>
        public int xpAwarded;
        public string key;
        public string name;
        public string iconUrl;

        internal static UnlockResult From(Dictionary<string, object> m)
        {
            var a = m.TryGetValue("achievement", out var v) ? v as Dictionary<string, object> : null;
            return new UnlockResult
            {
                newlyUnlocked = Json.Bool(m, "newlyUnlocked"), xpAwarded = Json.Int(m, "xpAwarded"),
                key = Json.Str(a, "key"), name = Json.Str(a, "name"), iconUrl = Json.Str(a, "iconUrl"),
            };
        }
    }

    /// <summary>One of your game's items, with what the player holds (see Gamavas Creators → Items).</summary>
    [Serializable]
    public class Item
    {
        public string key;
        public string name;
        public string description;
        public string iconUrl;
        /// <summary>The price in Gams (100 Gams = $1).</summary>
        public int priceGams;
        /// <summary>"permanent" (owned once) or "consumable" (stacks, used up).</summary>
        public string kind;
        /// <summary>False once you stop selling it (players keep what they bought).</summary>
        public bool onSale;
        /// <summary>1 for an owned permanent item; the count for a consumable.</summary>
        public int quantity;
        public bool owned;

        internal static Item From(Dictionary<string, object> m)
        {
            return new Item
            {
                key = Json.Str(m, "key"), name = Json.Str(m, "name"), description = Json.Str(m, "description"),
                iconUrl = Json.Str(m, "iconUrl"), priceGams = Json.Int(m, "priceGams"), kind = Json.Str(m, "kind"),
                onSale = Json.Bool(m, "onSale"), quantity = Json.Int(m, "quantity"), owned = Json.Bool(m, "owned"),
            };
        }

        internal static List<Item> FromList(object value) =>
            (value as List<object> ?? new List<object>()).OfType<Dictionary<string, object>>().Select(From).ToList();
    }

    [Serializable]
    public class Progress
    {
        public string id;
        public string handle;
        public int xp;
        public int level;
        public string title;
        public int toNextLevel;

        internal static Progress From(Dictionary<string, object> m)
        {
            return new Progress
            {
                id = Json.Str(m, "id"), handle = Json.Str(m, "handle"), xp = Json.Int(m, "xp"), level = Json.Int(m, "level"),
                title = Json.Str(m, "title"), toNextLevel = Json.Int(m, "toNextLevel"),
            };
        }
    }

    /// <summary>
    /// Why something failed. <see cref="Code"/> is one of: popup_closed, access_denied, timeout,
    /// signed_out, forbidden, not_found, conflict, rate_limited, bad_request, network, or what Gamavas
    /// returned.
    /// </summary>
    public class GamavasPassException : Exception
    {
        public string Code { get; }

        public GamavasPassException(string code, string message = null)
            : base(message ?? (code == "access_denied" ? "The player declined." : "Gamavas Passport: " + code))
        {
            Code = code;
        }
    }
}
