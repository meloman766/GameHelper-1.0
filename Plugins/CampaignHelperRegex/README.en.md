🇬🇧 **English** · 🇷🇺 [Русская версия](README.md)

# CampaignHelperRegex — PoE2

[![release](https://img.shields.io/github/v/release/meloman766/poe2-campaign-helper-regex?label=release)](https://github.com/meloman766/poe2-campaign-helper-regex/releases/latest)
[![downloads](https://img.shields.io/github/downloads/meloman766/poe2-campaign-helper-regex/total?label=downloads)](https://github.com/meloman766/poe2-campaign-helper-regex/releases)
[![platform](https://img.shields.io/badge/platform-Windows%2010%2F11-blue)](#)

## ➡ [Download the latest release](https://github.com/meloman766/poe2-campaign-helper-regex/releases/latest) ⬅

The archive contains the `CampaignHelperRegex` folder — extract it into `<GameHelper>\Plugins\`.

A single [GameHelper](https://github.com/MordWraith/Gamehelper) plugin: **permanent bonuses of Acts 1–4** (what you already have, what you missed) and a **regex button** for vendor / stash search.

> Acts 1–4 only. Interludes and endgame are not tracked.

## Requirements

The plugin is not standalone: it runs inside the [GameHelper](https://github.com/MordWraith/Gamehelper) overlay, alongside the other plugins and the enable list.

## Screenshots

![Window](docs/screenshots/window.png)

![Settings](docs/screenshots/settings.png)

## Installation

Copy the `CampaignHelperRegex` folder into:

```
<GameHelper>\Plugins\
```

So that you end up with `<GameHelper>\Plugins\CampaignHelperRegex\CampaignHelperRegex.dll`.
That is all. Settings are created automatically in `config\settings.json` inside that folder.

To remove — delete the folder.

## What the window shows

```
Bonuses - Act 2      3/4   total 7/20          [regex]
───────────────────────────────────────────────────────
[x] +2 WSP
[ ] +1 charm slot
...
```

- Checkboxes are ticked **automatically** from the game's `Client.txt`; you can also toggle them by hand, and the automatic tracker never unticks anything.
- The row shows only the bonus. The zone and the boss are in a tooltip on hover, or can be enabled with the "zone" / "boss" / "bonus in row" checkboxes in the plugin settings.
- The act follows the current zone and switches by itself.
- "reset act" clears the marks of the current act.

## Level and pin

Above the death counter: `Level: 24 (-3)` — your character level and the difference with the area level. The bracket is green at -3 and above, orange at -4, red at -5 and below.

A small pin in the top right corner locks the window: only the pin and the `regex` button stay usable, checkboxes and dragging are disabled. Click it again to unlock.

## Deaths

The counter sits in the header, right of "total N/20". On start the plugin reads the tail of `Client.txt` (the last 32 MB), finds the character from `has been slain` / `has received` lines and rebuilds the death counters from history, then adds every new death. The per-character breakdown is stored in the settings.

The **"refresh deaths (/deaths)"** button in the settings sends `/deaths` to chat and picks the answer (`You have died N times.`) from the log. The chat is never touched automatically.

## Islands (Act 4)

In Act 4 a second panel appears to the right of the window — the island list in visit order:

```
Kedge Bay
Whakapanu Island
Abandoned Prison
Shrike Island
Eye of Hinekora
Isle of Kin
Arastas
Ngakanu
```

The checkbox is ticked automatically when the character reaches an island (by zone id from `WorldAreaNames.tsv`: `G4_2_1`, `G4_3_1`, `G4_5_1`, `G4_7`, `G4_4_1`, `G4_1_1`, `G4_8a/8b`, `G4_11_1a/1b`). Manual ticking and unticking work too; the automatic tracker never unticks. In pinned mode the panel is locked together with the main window.

## Interludes

When entering an interlude (`P*` zones) the island panel is hidden and the bonus list is replaced with `(no interludes in 1.0)`. The window title becomes "Bonuses - Interlude".

## Regex button

The button in the top right corner builds the search string from the plugin settings (classes, rarities, modifiers, spirit, resistances, movement speed, levels), then presses Ctrl+F itself and types it into the vendor or stash search field.

The generator is a port of the vendor page of [poe2.re](https://github.com/veiset/poe2.re).

## Auto ticking

Source is the game log `logs/Client.txt` (next to the game executable):

- `Generating level N area "G1_11"` — current zone;
- `<character> has received +10% to [Resistances|Cold Resistance]` — a reward was granted;
- boss and NPC voice lines for bosses that have no reward line.

The approach is taken from [Tazdraperm/Poe2AutoSplit](https://github.com/Tazdraperm/Poe2AutoSplit).

## Building (development)

```
dotnet build Plugins\CampaignHelperRegex\CampaignHelperRegex.csproj -c Release
dotnet run --project Plugins\CampaignHelperRegex\tests\RegexChecks.csproj -c Release
```

A ready-to-distribute folder: `powershell -File pack.ps1` → `dist\CampaignHelperRegex\`.