# The Wandering Merchant

**v0.2.2** · Slay the Spire 2 for Windows v0.115.0

By Will · [MIT License](LICENSE)

[简体中文](README.zh-CN.md) · [Installation](#installation) · [Map stops](#map-stops) · [At the stall](#at-the-stall) · [Rewards and saves](#rewards-and-saves) · [Build and test](#build-and-test)

> The Merchant is weird. And now he's found a map.

The Blitz Merchant has set up shop in single-player Standard runs of *Slay the Spire 2*. He marks up to three stops each act. **You can meet him only once per act, at the first stop you reach.** You start with three picks from six offers. None costs gold, but one adds a Curse to your deck.

This unofficial mod also works in custom Standard runs. It adds no stops in multiplayer, Daily Challenges, Dread or Blitz. The mod manifest lists `0.115.0` as the minimum game version.

## Installation

1. Quit the game. Open the game’s installation folder and create a `mods` folder if it’s missing.
2. Extract the entire `WanderingMerchant` folder from `WanderingMerchant-0.2.2.zip` into `mods`.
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

You don’t need any other mods or a separate PCK. The archive contains no game files. To uninstall, quit the game and move the `WanderingMerchant` folder out of `mods`.

The first time you open a map with a reachable stall, you can opt into a short tutorial. Accept to see the map markers explained, then learn how to pick wares on your first visit. Decline to skip both tips. The mod saves your choice locally for each profile and leaves the base game's tutorials unchanged.

## Map stops

Enter a marked combat or question mark room and you’ll go straight to the shop without a prompt. The game skips the fight or the roll that decides what’s in the room. You also skip the original room’s rewards.

To meet the merchant at the third stop, take a route that skips the first two. As soon as you enter any stop, the others disappear, even if you leave empty-handed. Those rooms play normally if you reach them later. Skip every stop and you’ll miss him for the act.

| Map marker | What it means |
| --- | --- |
| Money bag and dashed line | The bag shows where the merchant is. Only he can travel along the dashed line. |
| Lit number | You can still make this your first stop. Hover to see its status and how many floors away it is. |
| “Off-path move required” | You can’t make this your first stop by following ordinary connections alone. |

For your next move, the map checks which rooms the game lets you enter. To predict later moves, it counts your remaining Winged Boots charges and allows Flight on every floor. It takes movement effects from other mods into account only for the next step.

On a branching map, the merchant uses the seed to plan one, two or three stops, each equally likely. Each stop has a route that skips the others. You can also bypass them all. If there aren’t enough suitable rooms, you’ll see fewer stops than planned, sometimes none. The merchant plans a new route each act.

- The merchant avoids rows with treasure chests or rest sites that lead straight to the boss. His markers and dashed line also steer clear of those icons. If you bring Spoils Map into Act 2, the mandatory chest and its quest marker stay in place. You can still meet the merchant.
- Golden Compass replaces the map and clears the old stops. If the new path has any suitable rooms, the merchant picks one at random. There’s only one path, so you can’t skip that stop. Reloading keeps it in place. Changing the map won’t give you a second visit in the same act.

## At the stall

Click the merchant to browse. Close the shop and click **Proceed** in the lower right to keep climbing. You can also leave without browsing. The top bar and run history show a shop. Your run stays in Standard mode.

The merchant has five regular offers and one cursed offer. You can take each only once. If you close the shop and reopen it, the offers and your remaining picks stay the same.

Hover over the cursed offer to check the cost. For example, you might see an offer for two extra picks. You spend one pick to take it, so if you start with three, you’ll end up with four and a Curse in your deck.

- Canceling card removal costs no picks. Removing a card here won’t raise the price at regular shops. Hoarder disables card removal here.
- Targeted upgrades, random upgrades, transforms, card removal, Glam and enchantments dim when you have no eligible cards. Controller navigation skips them. If you gain a suitable card and still have picks, unused offers can become available again. If the shop couldn’t roll a valid enchantment when it opened, that slot stays disabled for the whole visit.
- Entering the room triggers shop effects such as Meal Ticket. `LordsParasol` won’t buy anything automatically here. Visiting the stall won’t force the regular shop tutorial to open or mark it complete. Regular shops keep their usual rules and prices.

## Rewards and saves

Browsing leaves the relic pools alone. Once you choose a relic offer, the game draws the candidates from your personal pool before showing them. It also removes matching relics from the shared pool. This can change what later shops sell.

**Skipping won’t put the relics back or refund your pick.** Even if you skip both relics in the cursed offer, you spend one pick and gain a Curse. Skipping a card reward can also affect later rewards. Each confirmed transform advances the game’s random number generator for transforms, so later results may change.

| When you reload | What to expect |
| --- | --- |
| From the save made on entering the shop | Purchases roll back. The offers and pick count return to their starting state. |
| After leaving the shop and entering the next floor | You keep what you bought. The other stops stay canceled for the rest of the act. |

The mod reconstructs visits from the seed, act, map and route you took. It keeps the offers and picks in memory. **Only the game’s own saves are supported.** Avoid using another mod to force a save inside the shop after a purchase. Reloading that save can keep the purchase while resetting the offers and picks.

In Acts 2 and 3 of a custom Standard run, the merchant uses the map seed that `StitchtheSpire2` confirms for that act to plan his route. The stock depends on both that seed and your character’s random number stream for the run. This works for full splices and map-only replacements. The mod falls back to the opening seed if Stitch is absent, the seed is blank, the interface is unavailable or the save can’t be matched.

## Build and test

Install the .NET 9 SDK on Windows and open PowerShell in the project root. Set `STS2_DIR` to the folder containing `sts2.dll`, `GodotSharp.dll` and `0Harmony.dll`.

```powershell
$env:STS2_DIR = 'E:\Steam\steamapps\common\Slay the Spire 2\data_sts2_windows_x86_64'
```

| Task | PowerShell command |
| --- | --- |
| Build into `dist/WanderingMerchant/` without creating a ZIP | `dotnet build WanderingMerchant.csproj -c Release` |
| Run the offline suite and check maps for 10 seeds | `dotnet run --project tests/Verify -c Release -- 10` |
| Reproduce seed `12`. Add `-SpoilsMap` to check only Act 2 with Spoils Map | `./scripts/verify-maps.ps1 -Seed '12' -Ascension 0` |
| Rebuild, verify, create `dist/WanderingMerchant-0.2.2.zip` and replay routes using the packaged DLL | `./scripts/package.ps1 -Seeds 10` |
| Test the ZIP in an isolated copy of the game. Add `-Render` to save screenshots | `./scripts/verify-client.ps1` |
| Decline the tutorial and verify it stays off after restarting the client | `./scripts/verify-client.ps1 -SkipTutorial -CheckRestart` |

A successful offline run prints `PASS` and exits with code 0. The client test needs PowerShell 7 and about 4 GB of temporary space. Check `passed` in `tmp/client-smoke-<id>/evidence/result.json` for the result. Keep the `MerchantQA` test driver out of your regular game installation.
