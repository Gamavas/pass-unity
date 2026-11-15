# Gamavas Pass for Unity

Sign in with Gamavas for Unity games: player accounts, achievements and XP that carry across games.

- **WebGL**: the Gamavas popup, through the Gamavas script in your page.
- **Windows, macOS, Linux** (and the editor): the system browser, then back to the game.
- Mobile isn't supported yet.

Unity 2021.3 or later.

## Install

In Unity: **Window → Package Manager → + → Add package from git URL…**:

```
https://github.com/Gamavas/pass-unity.git#v0.2.0
```

Or add it to `Packages/manifest.json`: `"fun.gamavas.pass": "https://github.com/Gamavas/pass-unity.git#v0.2.0"`.

## 1. Connect your game

At [developer.gamavas.fun](https://developer.gamavas.fun), connect your game listing. You get a client ID; it's public, so it's fine in your game. Under **Where sign-in returns**, add:

- **WebGL**: the exact page your game runs on, e.g. `https://your-game.example/`.
- **Desktop**: `http://127.0.0.1/` (any port works, as the standard for desktop apps allows).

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

Add achievements to your app in the developer portal, then:

```csharp
UnlockResult result = await GamavasPass.UnlockAsync("first-win");
if (result.newlyUnlocked) ShowToast($"{result.name}: +{result.xpAwarded} XP");

List<Achievement> all = await GamavasPass.AchievementsAsync();
Progress me = await GamavasPass.ProgressAsync(); // level, title, xp
```

Unlocking again changes nothing. On WebGL, Gamavas shows an "Achievement unlocked" notice (pass `notify: false` to show your own); on desktop, show your own.

Achievements marked "only your server" can't be unlocked from the game: unlock them from your server with an API key (see the docs).

## 4. Paid games

Set a price on your app's **Store** page in the developer portal, then:

```csharp
if (!await GamavasPass.OwnsAsync())
{
    bool bought = await GamavasPass.PurchaseAsync(); // WebGL: popup (call from a click). Desktop: browser.
    if (!bought) return;                            // closed, or didn't buy
}
StartGame();
```

Players pay by card or with purchased Gamavas coins; you get 90% of the price. On desktop, `PurchaseAsync` checks every few seconds until the game is owned (up to 15 minutes).

## WebGL: add the script to your template

Add this to your WebGL template's `<head>` (or the built `index.html`):

```html
<script src="https://gamavas.fun/sdk/pass.js"></script>
```

The SDK loads it itself if it's missing, but in the `<head>` the sign-in popup closes before Unity starts loading in it.

## Desktop

Sign-in opens the player's browser (never a web view inside the game, so players can trust the page and use their saved passwords). Gamavas sends them back to `http://127.0.0.1:<port>/` on their own computer, the game picks up the result and the browser tab says they can close it. The player is remembered in `PlayerPrefs`.

## Analytics

While a signed-in player plays, the SDK reports play time every 30 seconds for your app's **Analytics** page. It never earns players XP. Turn it off with `GamavasPass.Init(clientId, new GamavasPassOptions { Analytics = false })`.

## Testing against staging

```csharp
GamavasPass.Init("YOUR_STAGING_CLIENT_ID", new GamavasPassOptions { Issuer = "https://staging.gamavas.fun/api/auth" });
```

## License

MIT. See [LICENSE.md](LICENSE.md).

## Developing this package

The source lives in the Gamavas monorepo (`sdks/unity`); this repository receives each release.


`Tests~` compiles the sources against small UnityEngine stand-ins and runs the core's tests with the .NET SDK, no Unity needed:

```
cd Tests~ && dotnet run              # desktop build
cd Tests~ && dotnet build -p:WebGL=true   # checks the WebGL backend compiles
```
