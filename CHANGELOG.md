# Changelog

## 0.5.0 (2026-12-06)

- Items sold for Gams: `GamavasPass.ItemsAsync()`, `GamavasPass.OwnsAsync(itemKey)`, `GamavasPass.BuyAsync(itemKey, quantity)` (Gamavas's checkout: a popup on WebGL, the browser elsewhere) and `GamavasPass.ConsumeAsync(itemKey, quantity)`. Define items on your app's **Items** page in Gamavas Creators.
- A new `Item` model, and the `conflict` error code (not enough of a consumable, or already owned).
- Games are now bought with Gams.

## 0.4.0 (2026-12-01)

- `GamavasPass.GetAccessTokenAsync()`: the player's access token (refreshed when needed; null when signed out) for your own server to verify with `@gamavas/pass-server`.

## 0.3.0 (2026-11-30)

- Android and iOS: sign in through the system browser and a link back to the game (`com.studio.game:/pass`, from your bundle ID; set `RedirectUri` to change it). The sign-in finishes even if the phone closed the game meanwhile, and coming back without finishing ends `SignInAsync` as `cancelled` instead of leaving it waiting. See "Mobile" in the README.
- Desktop: `LoopbackPath` is now used (it was ignored).
- Test mode: set `Test = true` in `GamavasPassOptions`. `PurchaseAsync` opens a free test checkout (only for you and the testers you add in Gamavas Creators) and `OwnsAsync` checks test purchases only. Turn it off before you ship.

## 0.2.0 (2026-11-15)

- Paid games: `OwnsAsync` and `PurchaseAsync`. The checkout is a Gamavas popup on WebGL and the player's browser on desktop (card or purchased coins).

## 0.1.0 (2026-11-15)

First release.

- Sign in with Gamavas: a popup on WebGL, the system browser on Windows, macOS and Linux.
- Achievements and XP: `UnlockAsync`, `AchievementsAsync`, `ProgressAsync`.
- `GamavasSignInButton` component.
- Play time for your app's analytics (turn off with `Analytics = false`).
