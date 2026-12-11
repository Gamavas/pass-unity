# Gamavas Passport for Unity

Sign in with Gamavas for Unity games: player accounts, achievements and XP that carry across games.

- **WebGL**: the Gamavas popup, through the Gamavas script in your page.
- **Windows, macOS, Linux** (and the editor): the system browser, then back to the game.
- **Android, iOS**: the system browser, then a link back to the game.

Unity 2021.3 or later.

## Install

In Unity: **Window → Package Manager → + → Add package from git URL…**:

```
https://github.com/Gamavas/pass-unity.git#v0.5.0
```

Or add it to `Packages/manifest.json`: `"fun.gamavas.pass": "https://github.com/Gamavas/pass-unity.git#v0.5.0"`.

## 1. Connect your game

At [creators.gamavas.fun](https://creators.gamavas.fun), connect your game listing. You get a client ID; it's public, so it's fine in your game. Under **Where sign-in returns**, add:

- **WebGL**: the exact page your game runs on, e.g. `https://your-game.example/`.
- **Desktop**: `http://127.0.0.1/` (any port works, as the standard for desktop apps allows).
- **Android, iOS**: your bundle ID in lower case, then `:/pass`, e.g. `com.studio.game:/pass`. See [Mobile](#mobile).

## 2. Sign players in

```csharp
using Gamavas.Pass;
using Gamavas.Pass.Core;
using UnityEngine;

public class Login : MonoBehaviour
{
    void Awake()
    {
        GamavasPass.Init("YOUR_CLIENT_ID");
        GamavasPass.PlayerChanged += player => Debug.Log(player == null ? "Signed out" : "Hi @" + player.handle);
    }
}
```

For the button, add **GamavasSignInButton** to any UI element (it needs an EventSystem in the scene, like any UI button) and listen to its **On Signed In** event. It starts on press, so on WebGL the popup opens on that same click: browsers block popups that don't come from one.

Or call it yourself, from a click:

```csharp
try
{
    Player player = await GamavasPass.SignInAsync();
    Debug.Log($"{player.displayName} (@{player.handle}), Gamavas ID {player.id}");
}
catch (GamavasPassException e)
{
    // e.Code: popup_closed, access_denied, timeout, network, …
}
```

A returning player stays signed in: check `GamavasPass.Player` (WebGL: after `await GamavasPass.Ready`).

## 3. Achievements and XP

Add achievements to your app in Gamavas Creators, then:

```csharp
UnlockResult result = await GamavasPass.UnlockAsync("first-win");
if (result.newlyUnlocked) ShowToast($"{result.name}: +{result.xpAwarded} XP");

List<Achievement> all = await GamavasPass.AchievementsAsync();
Progress me = await GamavasPass.ProgressAsync(); // level, title, xp
```

Unlocking again changes nothing. On WebGL, Gamavas shows an "Achievement unlocked" notice (pass `notify: false` to show your own); on desktop, show your own.

Achievements marked "only your server" can't be unlocked from the game: unlock them from your server with an API key (see the docs).

## 4. Paid games

Set a price on your app's **Store** page in Gamavas Creators, then:

```csharp
if (!await GamavasPass.OwnsAsync())
{
    bool bought = await GamavasPass.PurchaseAsync(); // WebGL: popup (call from a click). Desktop, mobile: browser.
    if (!bought) return;                            // closed, or didn't buy
}
StartGame();
```

Players pay with Gams; you get 90% of the price. On desktop and mobile, `PurchaseAsync` checks every few seconds until the game is owned (up to 15 minutes).

**Mobile stores:** the App Store and Google Play have their own rules for selling digital content inside apps, and buying through Gamavas's checkout can break them. Check their rules before you call `PurchaseAsync` in a store build. `OwnsAsync` is fine everywhere, so a game bought on the web still unlocks.

## 5. Items

Sell items inside your game for Gams: skins, upgrades, potions. Define them on your app's **Items** page in [Gamavas Creators](https://creators.gamavas.fun). Gamavas shows the price and asks the player to confirm, so your game never takes Gams itself. You keep 90%.

```csharp
if (!await GamavasPass.OwnsAsync("gold-sword"))
{
    // From a button press: on WebGL the checkout is a popup.
    if (await GamavasPass.BuyAsync("gold-sword")) Equip("gold-sword");
}

await GamavasPass.BuyAsync("potion", 5);                 // consumables stack
int left = await GamavasPass.ConsumeAsync("potion");     // use one up
List<Item> items = await GamavasPass.ItemsAsync();       // every item, with what the player holds
```

**Permanent** items are owned once; **consumable** ones stack (up to 99 per purchase) and your game uses them up. In test mode, items are free for you and your testers, in a separate test inventory. See [Selling items](https://docs.gamavas.fun/pass/items).

## WebGL: add the script to your template

Add this to your WebGL template's `<head>` (or the built `index.html`):

```html
<script src="https://gamavas.fun/sdk/pass.js"></script>
```

The SDK loads it itself if it's missing, but in the `<head>` the sign-in popup closes before Unity starts loading in it.

## Desktop

Sign-in opens the player's browser (never a web view inside the game, so players can trust the page and use their saved passwords). Gamavas sends them back to `http://127.0.0.1:<port>/` on their own computer, the game picks up the result and the browser tab says they can close it. The player is remembered in `PlayerPrefs`.

## Mobile

Sign-in opens the player's browser. Gamavas sends them back to your app's own link, `com.studio.game:/pass?code=…`, which the system opens in your game, and the SDK finishes the sign-in. PKCE stops another app that claims the same link from using what it catches.

1. **Register the link** in Gamavas Creators under **Where sign-in returns**: your bundle ID (**Player Settings → Other Settings → Package Name / Bundle Identifier**) in lower case, then `:/pass`. A bundle ID with an underscore can't be a link: set your own with `new GamavasPassOptions { RedirectUri = "com.studio.game:/pass" }` (a reverse domain name you own, one slash).
2. **iOS:** in **Player Settings → Other Settings → Supported URL schemes**, add the scheme: `com.studio.game` (the part before the colon).
3. **Android:** add the scheme to your main activity in `Assets/Plugins/Android/AndroidManifest.xml` (turn on **Custom Main Manifest** in **Player Settings → Publishing Settings** to get one), inside the `<activity>` that has the `LAUNCHER` intent filter:

   ```xml
   <intent-filter>
     <action android:name="android.intent.action.VIEW" />
     <category android:name="android.intent.category.DEFAULT" />
     <category android:name="android.intent.category.BROWSABLE" />
     <data android:scheme="com.studio.game" />
   </intent-filter>
   ```

**When the player doesn't come straight back:**

- If they return to the game without finishing, `SignInAsync` fails with code `cancelled` after about 2 seconds, so your button doesn't stay stuck. If they then finish in the browser after all, the link still signs them in and `PlayerChanged` fires.
- Phones sometimes close a game while the browser is open. The sign-in is saved first, so when the link starts the game again, the SDK finishes it. `await GamavasPass.Ready` after `Init` if your first scene needs to know.

## Analytics

While a signed-in player plays, the SDK reports play time every 30 seconds for your app's **Analytics** page. It never earns players XP. Turn it off with `GamavasPass.Init(clientId, new GamavasPassOptions { Analytics = false })`.

## Testing against staging

```csharp
GamavasPass.Init("YOUR_STAGING_CLIENT_ID", new GamavasPassOptions { Issuer = "https://staging.gamavas.fun/api/auth" });
```

## Your server

If your game has a server, get the player's access token with `string token = await GamavasPass.GetAccessTokenAsync();` (null when signed out). Send it to your own server, which asks Gamavas who it belongs to with `@gamavas/pass-server`'s `verifyPlayer`. Never trust a player ID your game sends.

## License

MIT. See [LICENSE.md](LICENSE.md).

## Developing this package

The source lives in the Gamavas monorepo (`sdks/unity`); this repository receives each release.


`Tests~` compiles the sources against small UnityEngine stand-ins and runs the core's tests with the .NET SDK, no Unity needed:

```
cd Tests~ && dotnet run              # desktop build
cd Tests~ && dotnet build -p:WebGL=true   # checks the WebGL backend compiles
```
