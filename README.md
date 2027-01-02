# The Wandering Merchant

**v0.3.0-beta.1** · Merchant combat beta · Slay the Spire 2 for Windows v0.115.0

By Will · [MIT License](LICENSE)

[简体中文](README.zh-CN.md) · [Installation](#installation) · [Map stops](#map-stops) · [At the stall](#at-the-stall) · [Challenge the merchant](#challenge-the-merchant) · [Rewards and saves](#rewards-and-saves) · [Build and test](#build-and-test)

> The Merchant is weird. And now he's found a map.

The Blitz Merchant has set up shop in single-player Standard and Dread runs of *Slay the Spire 2*. He marks up to three stops each act. **You can meet him only once per act, at the first stop you reach.** You start with three picks from six offers. None costs gold, but one adds a Curse to your deck.

**You can now throw a Foul Potion at the merchant to challenge him.** Win and you can take the remaining goods, but you’ll lose his shop for the rest of the run. Want to see him next act? Shop as usual, close the shelf and click **Proceed**.

This unofficial mod also works in custom runs of both modes. It adds no stops in multiplayer, Daily Challenges or Blitz. The mod manifest lists `0.115.0` as the minimum game version.

## Installation

Download the versioned mod ZIP from [GitHub Releases](https://github.com/jweixiang/WanderingMerchant/releases). **The beta and stable release share a mod ID. Keep only one copy installed.**

1. Quit the game. Open the `mods` folder in your game’s installation directory, creating it if needed. Move any existing `WanderingMerchant` folder out of `mods`.
2. Extract the entire `WanderingMerchant` folder from `WanderingMerchant-0.3.0-beta.1.zip` into `mods`.
3. Check that the DLL and JSON files sit together as shown below. Start the game and enable The Wandering Merchant in the mod list.

```text
Slay the Spire 2/
  mods/
    WanderingMerchant/
      WanderingMerchant.dll
      WanderingMerchant.json
      README.md
      README.zh-CN.md
      LICENSE
```

You don’t need any other mods or a separate PCK. The archive contains no game files. If you’ve challenged the merchant, we recommend finishing the run before disabling or downgrading the mod. Your save may still refer to the encounter. To uninstall, quit the game and move the `WanderingMerchant` folder out of `mods`.

The first time you open a map with a reachable stall, you can opt into a short tutorial. Accept to see the map markers explained, then learn how to pick wares on your first visit. Decline to skip both tips. The mod saves your choice locally for each profile and leaves the base game's tutorials unchanged.

## Map stops

Enter a marked combat or question mark room and you’ll go straight to the shop without a prompt. The game skips the fight or the roll that decides what’s in the room. You also skip the original room’s rewards.

To meet the merchant at the third stop, take a route that skips the first two. As soon as you enter any stop, the others disappear, even if you leave empty-handed. Those rooms play normally if you reach them later. Skip every stop and you’ll miss him for the act.

| Map marker | What it means |
| --- | --- |
| Portrait and dashed line | The portrait shows where the merchant is. Only he can travel along the dashed line. |
| Lit number | You can still make this your first stop. Hover to see its status and how many floors away it is. |
| “Off-path move required” | You can’t make this your first stop by following ordinary connections alone. |

For your next move, the map checks which rooms the game lets you enter. To predict later moves, it counts your remaining Winged Boots charges and allows Flight on every floor. It takes movement effects from other mods into account only for the next step.

On a branching map, the merchant uses the seed to plan one, two or three stops, each equally likely. Each stop has a route that skips the others. You can also bypass them all. If there aren’t enough suitable rooms, you’ll see fewer stops than planned, sometimes none. The merchant plans a new route each act until you defeat him.

- The merchant avoids rows with treasure chests or rest sites that lead straight to the boss. His markers and dashed line also steer clear of those icons. If you bring Spoils Map into Act 2, the mandatory chest and its quest marker stay in place. You can still meet the merchant.
- Golden Compass replaces the map and clears the old stops. If the new path has any suitable rooms, the merchant picks one at random. There’s only one path, so you can’t skip that stop. Reloading keeps it in place. Changing the map won’t give you a second visit in the same act.

## At the stall

Click the merchant to browse. Close the shop and click **Proceed** in the lower right to keep climbing. You can also leave without browsing. The top bar and run history show a shop. Visiting the merchant preserves your game mode and, in Dread, the act’s Dominion.

The merchant has five regular offers and one cursed offer. You can take each only once. If you close the shop and reopen it, the offers and your remaining picks stay the same.

Hover over the cursed offer to check the cost. For example, you might see an offer for two extra picks. You spend one pick to take it, so if you start with three, you’ll end up with four and a Curse in your deck.

- Canceling card removal costs no picks. Removing a card here won’t raise the price at regular shops. Hoarder disables card removal here.
- Targeted upgrades, random upgrades, transforms, card removal, Glam and enchantments dim when you have no eligible cards. Controller navigation skips them. If you gain a suitable card and still have picks, unused offers can become available again. If the shop couldn’t roll a valid enchantment when it opened, that slot stays disabled for the whole visit.
- Entering the room triggers shop effects such as Meal Ticket. `LordsParasol` won’t buy anything automatically here. Visiting the stall won’t force the regular shop tutorial to open or mark it complete. Regular shops keep their usual rules and prices.

## Challenge the merchant

Close the shelf, select a **Foul Potion** in the potion bar, choose **Throw** and target the wandering merchant. Right-click to cancel. A hit consumes one potion and starts a fight on the same floor without paying out gold. **Losing ends your run.** The potion tooltip now mentions the challenge. Regular merchants still pay 100 gold for the potion, and the original fake merchant event works as usual.

### First Three Free

The merchant opens with **Keep the Change**, showing both an attack and a debuff intent. He hits three times, then gives you **First Three Free** for your next turn. After the sale attack, he uses **Restock** to gain Block and 1 Strength. The cycle then repeats.

**Cards still cost their usual Energy.** On a sale turn you get extra Energy and draw extra cards. The gold tag below your health bar counts down from 3 to 0. Each additional card grants the merchant temporary Strength, up to three times. Hover over the tag to see how much temporary Strength he gains per card and the cap. The Strength icon below his health bar shows his total. At the end of his turn he loses the temporary Strength and keeps any Strength from Restock.

For example, in Act 1 at Ascension 0 he opens with three hits of 4 damage each. On turn two you get 1 extra Energy and draw 2 extra cards. His attack intent stays at 10 damage for three plays. Cards four through six grant him 3 temporary Strength each, raising his attack to 13, 16 and 19 damage. Further plays grant no more Strength.

| Act | HP (Ascension 8+) | Keep the Change | Base sale damage | Temporary Strength per card (cap) | Extra Energy / cards | Restock Block |
| --- | --- | --- | --- | --- | --- | --- |
| 1 | 96 (106) | 4 × 3 | 10 | 3 (9) | 1 / 2 | 6 |
| 2 | 145 (160) | 6 × 3 | 14 | 4 (12) | 1 / 3 | 10 |
| 3 | 230 (250) | 8 × 3 | 18 | 4 (12) | 2 / 3 | 14 |

At Ascension 9 and above, each hit of Keep the Change deals 1 more damage, the base sale attack deals 2 more, and each surcharge grants 4 temporary Strength in every act, up to 12. With no other modifiers, playing a 5-Block Defend as your fourth card still saves at least 1 HP. Extra turns share the same card count and grant no additional sale Energy or draws.

Stunning the merchant during the sale delays his attack. The tag and the temporary Strength expire at the end of his stunned turn. The delayed attack doesn't start a new sale.

### Loot

**Claim or skip any extra rewards from your cards, then click Proceed on the battlefield to return to the stall.** The goods replace the usual combat drops. Royalties, Forbidden Grimoire and The Hunt still grant their rewards without spending any picks. If you earned no extra rewards, you can proceed immediately.

The merchant is gone, but the remaining goods are still in place. Click the table to browse or click **Proceed** again to open the map.

Even if you spent all three picks before the fight, you can claim each remaining offer once, in any order, for no gold. **A cursed offer still adds a Curse to your deck.** You can take Two More Choices if it’s still there, but it won’t restock the table. Removal, upgrades and enchantments still need eligible cards. Click the table again to reopen the shelf.

**Once defeated, the merchant stays gone for the rest of the run.** His portrait, stops and dashed route disappear as soon as you win. Skipping the loot, replacing the map or reloading a save won’t bring him back. He can appear again in a new run.

## Rewards and saves

Browsing leaves the relic pools alone. Once you choose a relic offer, the game draws the candidates from your personal pool before showing them. It also removes matching relics from the shared pool. This can change what later shops sell.

**Opening a reward and skipping everything still uses up that offer. Relics stay out of the pool.** If you select the two-relic offer before combat, skipping both relics still costs one pick and gives you a Curse. Skipping a card reward can also affect later rewards. Each confirmed transform advances the game’s random number generator for transforms, so later results may change.

| When you reload | What to expect |
| --- | --- |
| After quitting in the shop or during the fight | The shop entry save restores your original offers and picks. Purchases and the potion throw roll back, so you can challenge him again. |
| From the victory save | You can choose any earned extra rewards again before returning to the stall. The potion stays spent, earlier picks stay claimed, and the offers keep their enchantments and curses. |
| After leaving the shop and entering the next floor | You keep what you took. A normal visit cancels the remaining stops for this act. A victory cancels them for the entire run. |

The mod reconstructs visits from the seed, act, map and route you took. The victory save includes the shelf from the start of combat. Individual claims do not trigger a save. **Only the game’s own saves are supported.** Avoid using another mod to force a save inside the shop after a purchase. Reloading that save can keep the purchase while resetting the offers and picks.

## Build and test

Install the .NET 9 SDK on Windows and open PowerShell 7 in the project root. Set `STS2_DIR` to the game folder containing `sts2.dll`, `GodotSharp.dll` and `0Harmony.dll`.

```powershell
$env:STS2_DIR = 'E:\Steam\steamapps\common\Slay the Spire 2\data_sts2_windows_x86_64'
```

**Run `./scripts/package.ps1 -Seeds 10` before testing the client.** Both scripts select the version from the mod manifest. Beta builds go to `dist/preview/` and stable builds go to `dist/`. Pass `-Package` to the client script to test another ZIP.

| Task | PowerShell command |
| --- | --- |
| Build the beta into `dist/preview/WanderingMerchant/` without creating a ZIP | `dotnet build WanderingMerchant.csproj -c Release` |
| Run the offline suite and check maps for 10 seeds | `dotnet run --project tests/Verify -c Release -- 10` |
| Reproduce seed `12`. Add `-SpoilsMap` to check only Act 2 with Spoils Map | `./scripts/verify-maps.ps1 -Seed '12' -Ascension 0` |
| Build, verify, create `dist/preview/WanderingMerchant-0.3.0-beta.1.zip` and replay routes using the packaged DLL | `./scripts/package.ps1 -Seeds 10` |
| Test the ZIP in an isolated copy of the game. Add `-Render` to save screenshots | `./scripts/verify-client.ps1` |
| Check the throw, sale, loot, later acts, map changes, reloading, a new run and defeat. Add `-Dread` to check targeting cancellation and reloading at victory | `./scripts/verify-client.ps1 -Challenge` |
| Fight in Act 1 with the Ironclad starter deck. See turns and damage taken in `evidence/starter.json` | `./scripts/verify-client.ps1 -Scenario Starter -Render` |
| Check the Act 2 and 3 fights and extra turns during a sale | `./scripts/verify-client.ps1 -Scenario LaterActs -Render` |
| Stun the merchant, skip and claim earned rewards, and reload at victory and on the next floor | `./scripts/verify-client.ps1 -Scenario CombatExtras` |
| Throw a Foul Potion in a regular shop and at the original fake merchant | `./scripts/verify-client.ps1 -Scenario NativeMerchant -Render` |
| Simulate controller input to aim, cancel, throw and claim loot. Keep the test window focused | `./scripts/verify-client.ps1 -Scenario Gamepad -Render` |
| Test shop entry, purchases and reloads in single-player Dread at Ascension 10 | `./scripts/verify-client.ps1 -Dread` |
| Decline the tutorial and verify it stays off after restarting the client | `./scripts/verify-client.ps1 -SkipTutorial -CheckRestart` |

A successful offline run prints `PASS` and exits with code 0. The client test needs PowerShell 7 and about 4 GB of temporary space. Check `passed` in `tmp/client-smoke-<id>/evidence/result.json` for the result. Keep the `MerchantQA` test driver out of your regular game installation.
