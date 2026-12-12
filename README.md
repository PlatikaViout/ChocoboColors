# Plati's Chocobo Colors

> **Alpha.** This is an early test version. Feeding detection and auto feed have been tested on one full feeding (Bone White to Snow White, 9 fruits); the color change itself and other color pairs haven't been confirmed yet. Expect rough edges, and please report what you see.

A Dalamud plugin for recoloring your companion chocobo. It reads the chocobo's current plumage color from the game, works out the fruit needed for the color you pick, and can feed them for you in an order that never leaves the 0–255 range.

## Features

- Reads your chocobo's current color from the game (or set it by hand in the settings).
- Pick a target from the 85 plumage colors; hovering a color shows how many fruits it takes.
- Two recipe styles: **Close match** lands near the exact color, **Fewest fruits** is cheaper.
- Opens by itself when you use **Tend to Chocobo** at a stable.
- Always watching: every fruit the game confirms is added to the list, whether you feed by hand or with auto feed. Feeding a different fruit than planned is fine; the rest is worked out again.
- **Auto feed** feeds the rest of the list through the game's own windows, one fruit at a time.
- Shows when the new color applies (six hours after the first fruit) and notices when it arrives.
- Notices a feeding cycle it didn't see (one started while the plugin wasn't running) when you open Tend to Chocobo, and tells you to wait for that color first instead of planning from the wrong starting point.

## How to use

1. Put your chocobo in a Chocobo Stable and buy the fruit the plugin lists (Need / Have shows what you're missing).
2. Use **Tend to Chocobo** at the stable. The plugin window opens.
3. Pick the color you want from the dropdown at the top.
4. Press **Auto feed**, or feed the fruits by hand in the order shown under **Next**.
5. Leave your chocobo in the stable for six hours. Taking it out cancels the feeding.

Auto feed stops on anything unexpected (a Yes/No dialog, a fruit you've run out of, a window that doesn't open) and tells you why. Press **Stop** to stop it yourself.

## Commands

- `/chococolors` opens or closes the window.

## Installation

Add this URL in Dalamud settings:

`/xlsettings → Experimental → Custom Repositories`

```text
https://raw.githubusercontent.com/PlatikaViout/xiv-tools/main/pluginmaster.json
```

Then open `/xlplugins`, search for **Chocobo Colors**, and install.

## Development

Build the plugin with (needs the .NET 10 SDK; Dalamud.NET.Sdk finds Dalamud in `%APPDATA%\XIVLauncher\addon\Hooks\dev`):

```powershell
dotnet build ChocoboColors.sln --configuration Release
```

The packaged Release output is written to:

```text
ChocoboColors\bin\x64\Release\ChocoboColors\
```

## Model

This is the community model, not a formula from Square Enix: each fruit moves R, G and B by ±5, and after six hours the total snaps to the nearest color. If any channel goes below 0 or above 255 at any point while feeding, the change fails.

| Fruit | Item id | R | G | B |
|---|---|---|---|---|
| Xelphatol Apple | 8157 | +5 | −5 | −5 |
| Mamook Pear | 8159 | −5 | +5 | −5 |
| O'Ghomoro Berries | 8161 | −5 | −5 | +5 |
| Doman Plum | 8158 | −5 | +5 | +5 |
| Valfruit | 8160 | +5 | −5 | +5 |
| Cieldalaes Pineapple | 8162 | +5 | +5 | −5 |
| Han Lemon | 8163 | resets to Desert Yellow | | |

- The 85 plumage colors are rows 1–85 of the Stain sheet (the base dyes), so names are localized and the RGB values are exact. Desert Yellow is row 36 (219/180/87).
- *Close match* ends within 8 of the exact color. *Fewest fruits* assumes the game snaps to the nearest color by straight-line RGB distance, which isn't confirmed. Both still land on the same color if one channel is off by 3.

## How it works

- **Current color:** byte `0x45` of `UIState → Buddy → CompanionInfo` (a Stain row), or byte `0x40` when `0x45` is 0. After a color change, `0x45` held the new color while `0x40` (ClientStructs: `CurrentColorStainId`) still held the old one. On a character that hadn't had a change, `0x45` was 0 and `0x40` held the color.
- **Bug reports:** the settings (cog) have **Copy debug info**, which copies the color bytes, the feeding state and what Tend to Chocobo last showed.
- **Opening with Tend to Chocobo:** the stable's chocobo window is the `HousingMyChocobo` addon.
- **Running cycle:** `HousingMyChocobo` value 2 holds "Plumage change possible in <time>." (Addon row 6545) while a feeding cycle runs, and is empty otherwise. Value 4 isn't a cycle flag: it was 1 right after feeding, but 0 when the window was opened later in the same cycle. The plugin reads value 2 when the window opens. A cycle it didn't see makes it wait for the new color; a running cycle sets its timer; no cycle clears a list it still had. It acts on the window only once no fruit is on its way (10 seconds after a fruit leaves the inventory), so a fruit fed a moment ago doesn't look like an unseen cycle.
- **Feeding detection:** the game's log messages arrive about six seconds after a fruit is picked. LogMessage 4495 "devours the <fruit>" names the fruit; 4643 "ready for change in 6 hours" starts a new sequence and 4644 "ready for change in <time>" continues it. If a confirmed fruit isn't named, the plugin takes a fruit that left the inventory in the 15 seconds before, so selling or moving fruit isn't counted. 4668 "will no longer change" marks the sequence as failed, 4642 is a Han Lemon, and 4497 / 4499 end it, as does fetching the chocobo from the stable (`PlayerStateFlag.IsBuddyInStable`).
- **Auto feed** clicks what you would: **Feed** in `HousingMyChocobo`, then the fruit's item menu in the inventory's "Select an item to feed your chocobo" mode (`AgentInventoryContext.OpenForItemSlot`), then **Feed** in that `ContextMenu`. Before each click it checks the entry's text against the game's own "Feed" labels (Addon sheet) and the item in the slot, and it waits for the game to confirm each fruit before the next. If no confirmation comes within 20 seconds but the fruit left the inventory, it counts the fruit anyway (a confirmation that turns up within two minutes isn't counted again), so pressing Auto feed again can't feed it twice. It's off while the list is missing fruits the game confirmed. It logs its steps to the Dalamud log (`[autofeed]` lines).
- **Not readable:** which fruit is already in the current six-hour cycle and the color it will produce. The game doesn't seem to keep them on the client: companion bytes `0x3E–0x4F` stayed the same through nine feedings. 4496 "beginning to grow new feathers" follows every fruit, so it doesn't mark a color boundary either.

## License

GPL-3.0-or-later. See [LICENSE](LICENSE).
