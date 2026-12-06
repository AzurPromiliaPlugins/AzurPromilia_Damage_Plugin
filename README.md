# Azur Promilia Damage Plugin

**English (US)** · [简体中文](README.zh-CN.md)

[Build screenshot](docs/images/build-overview.png) · [Timeline screenshot](docs/images/combat-timeline.png)

## Install and build

Requires the Azur Promilia Packet Parser and its managed plugin manifest ABI version 1. Compare the plugin Windows ZIP with its `SHA256SUMS`. For a trusted download, run `Unblock-File -LiteralPath .\AzurPromilia_Damage_Plugin-<version>-win-x64.zip` before extraction so .NET can load the installed DLL. Copy `AzurPromilia_Damage_Plugin.dll` into the parser's `plugins` directory, or select it with **Add DLL…** in the parser. Enable it before opening a replay or starting capture.

To build on Windows x64 with the .NET Framework 4.x compiler, run the following from the repository root.

```powershell
.\build_plugin.ps1
python -B .\release\package.py
```

The first command writes the DLL to `dist/`. Use `-DistributionDirectory` to choose the actual output folder. The second creates matching source and Windows ZIPs and their checksums under `dist/releases/<version>/`. Press **Stop** and close any plugin windows that hold the installed DLL before replacing it.

The build uses the in-tree snapshots of the AGPL plugin manifest and localization code. The parser repo owns the manifest contract. Update the snapshot for new SDK features and test the DLL against a compatible parser. The plugin and its build require no sibling checkout.

## Test with the parser

Clone the Parser repo beside this repository, or set `AZUR_PARSER_SOURCE` to its source directory containing `analyze_capture.py`. Use the pinned Protobuf version in that source directory's `requirements.txt`.

```powershell
$env:AZUR_PARSER_SOURCE = (Resolve-Path ..\AzurPromilia_PacketParser).Path
python -m pip install -r (Join-Path $env:AZUR_PARSER_SOURCE 'requirements.txt')
python -B -m unittest discover -s .\tests
```

## Usage

`AzurPromilia_Damage_Plugin.dll` contains the overlay, encounter model, name catalog and
directional packet declarations. Command-line
replays emit JSON summaries by default. Close the overlay to dismiss it and
uncheck and recheck the plugin to open a new window.

The meter closes encounters on combat exits and map transitions. It uses a
12-second damage gap when combat-state coverage is unavailable. It groups
characters, Kibos and identified summons by player account. The overlay ranks
players and totals their damage. Select a row and click **Details** to see
sources, actions and targets, including enemies. The arrow buttons show
up to 32 encounters from the current session. **History** opens the saved archive
and starts on the selected encounter when it is available.

## Saved encounters

- **Build** opens with a collapsed card for each player. Click a player to view
  their character and Kibo totals. Portrait badges show each unit's elements.
  Kibo factors appear under the Kibo name in a four-row, two-column grid with
  rarity-colored frames. Empty cells represent unfilled factor slots in the
  captured snapshot.
  Teammate cards have six equipment slots,
  starting with the Soul Essence portrait. Click a slot for item details.
  Attribute totals use a captured stat snapshot or the game's calculation for
  a complete set of attribute modules. Open **Build details** for attribute
  contributions, diagnostics and earlier snapshots in the selected time range.
  Attributes use in-game labels and display units. Contributions from equipment,
  Soul Essence and other sources appear in their own groups when recorded.
  The five regular equipment slots display their attributes. Click a slot to see
  the full list. When a captured item ID is available, the embedded catalog can
  supply the base attributes. Run `python build_damage_catalog.py --build-equipment`
  to refresh the catalog from the pinned client tables.
  Expand **Diagnostics** for the original packet fields and identifiers.

  ![Build view showing character and Kibo stats, Kibo factors, and equipment attributes](docs/images/build-overview.png)

- To install the portrait element sprites in a local build, run
  `python build_damage_catalog.py --install-element-icons "<parser install>/plugins/icons"`
  from the Damage Counter directory. [Artwork mirror](https://ap-cbt3.csxylic.com/hero/)
- Enable Damage Counter before signing in to capture the local player's
  equipment inventory. The live **History** window shows when it arrives.
  Teammate entries can display recorded stats by equipment slot and active set
  bonuses even when the encounter lacks their item names. The Soul Essence can
  identify its level from recorded attributes and its grade from the equipped
  passive skill. Its portrait displays both values when available.
- **Timeline** groups each player's three characters and paired Kibo into six
  action rows. Temporary buffs are grouped below those rows by recipient, with
  names and available effect descriptions in the bars. Hover an action to see the
  buffs active at execution. Change **Time scale**
  to adjust the spacing and use the horizontal scrollbar to move through the fight.
  Drag across the chart to select a time range,
  or click an action to open its entry in **Event log**. **Event log** preserves
  the text timeline. **Timeline**, **Event log**, **Actions**, and **Buffs** each
  have their own player filter. The text tables show the player associated with
  each row. When a row involves two players, the arrow points from the source
  to the recipient. Filter the timelines by target, name or ID. **Actions** groups the
  selected events by source and action
  and separates fielded, off-field and unresolved damage. Linked damage per
  execution uses only hits that share an action reference with an observed start.

  ![Combat timeline showing character and Kibo action rows above labeled buff bars](docs/images/combat-timeline.png)

- **Buffs** shows the union of observed intervals per buff, recipient and source.
  The percentage uses the selected encounter time as its denominator. An open
  boundary marks an effect already present at the start, still present at the end,
  or cut off by a capture gap. Damage in a buff interval measures timing.
- **Compare** opens two encounters with a shared time selection. Align them at
  their start, first break or recorded clear. An encounter with no matching marker
  starts at zero. **Totals** puts captured and game-reported damage on the same
  player row. Select a player to see any official character and Kibo totals.

For optional local game artwork, place PNG files in the `icons` directory
beside the plugin DLL. The filename uses a catalog ID, for example
`hero-101010.png`, `kibo-500185.png`, `essence-10122.png`, or `skill-10101012.png`.
Soul Essence filenames use their catalog IDs. Character, Kibo, and action tiles
have built-in glyphs for missing images.

The archive is stored in `%LOCALAPPDATA%\AzurPromilia\DamageCounter\History`.
Set `AZUR_DAMAGE_HISTORY` in the launch environment to use another directory.
Both live sessions and packet replays create entries. The archive retains earlier
encounters until deleted in **History**. Use **Refresh** to see newly written
events. Interrupted captures are readable from their partial journals.
Earlier archives may contain packed effect indexes. Replay the original packet
capture to recover the buff IDs and hit-to-action links.

When a target has server damage notices, the meter counts those hits. Its report
keeps the battle-batch observations as estimates for that target. Targets without
server notices use the battle-batch damage. Replay older mixed-feed recordings to
rebuild their totals.

To open History offline, use a standard-user PowerShell window in the parser's
`dist` directory.

```powershell
'show' | .\AzurPacketPluginHost.exe .\plugins\AzurPromilia_Damage_Plugin.dll replay | Out-Null
```

**Export** writes an `.azurfight` ZIP with a UTF-8 `manifest.json`, `builds.jsonl`
and `events.jsonl`. Use **Open file** to view an exported encounter in the
same desktop window. The export contains player names and observed build details.
Field and actor IDs that use 64 bits are retained as decimal strings where needed.
The manifest stores schema version 1, the capture range, catalog revision, and
the observed damage summary. Event rows carry packet timestamps, sequences,
directions and IDs. Build rows store the changed player snapshots at each
timestamp. Capture completeness depends on the packets present in each recording.

The model resolves names from captured player data, the embedded mainland and
Japanese catalogs, and published regional names. `build_damage_catalog.py`
regenerates the catalogs from the pinned client table export. See
[Interface languages and game terminology](Localization/README.md).
Use `python -B build_damage_catalog.py --build-labels` to refresh the Build
page’s attribute, gear, Soul Essence and Star Gift labels alone.
The overlay uses the compact damage bars of
[Kagerou](https://github.com/hibiyasleep/kagerou) as a design reference.
