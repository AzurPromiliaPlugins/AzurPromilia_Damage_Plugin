# Azur Promilia Damage Plugin

[简体中文](README.md) · **English (US)**

[![Total downloads](https://img.shields.io/github/downloads/AzurPromiliaPlugins/AzurPromilia_Damage_Plugin/total.svg)](https://github.com/AzurPromiliaPlugins/AzurPromilia_Damage_Plugin/releases)

## Description

Damage Counter is a plugin for the [Azur Promilia Plugin Platform](https://github.com/AzurPromiliaPlugins/AzurPromilia_PacketParser). The overlay ranks players by damage and groups each player's characters, Kibos and identified summons into one row. Saved encounters let you review builds, action timing and buff coverage.

[Build screenshot](docs/images/build-overview.png) · [Timeline screenshot](docs/images/combat-timeline.png)

The meter closes encounters on combat exits and map transitions. It uses a
12-second damage gap when combat-state coverage is unavailable. When a target
has server damage notices, the meter counts those hits and keeps the battle-batch
observations as estimates. Targets without server notices use the battle-batch
damage.

### Saved encounters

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
  supply the base attributes. Expand **Diagnostics** for the original packet
  fields and identifiers.

  ![Build view showing character and Kibo stats, Kibo factors, and equipment attributes](docs/images/build-overview.png)

- Teammate entries can display recorded stats by equipment slot and active set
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

### History files

**Export** writes an `.azurfight` ZIP with a UTF-8 `manifest.json`, `builds.jsonl`
and `events.jsonl`. The export contains player names and observed build details.
Field and actor IDs that use 64 bits are retained as decimal strings where needed.
The manifest stores schema version 1, the capture range, catalog revision, and
the observed damage summary. Event rows carry packet timestamps, sequences,
directions and IDs. Build rows store the changed player snapshots at each
timestamp. Capture completeness depends on the packets present in each recording.

## Installation

1. Install the [Azur Promilia Plugin Platform](https://github.com/AzurPromiliaPlugins/AzurPromilia_PacketParser). Damage Counter requires managed plugin manifest ABI version 1.
2. Download the plugin's Windows ZIP and verify it against the release's `SHA256SUMS`. For a trusted ZIP, run `Unblock-File -LiteralPath .\AzurPromilia_Damage_Plugin-<version>-win-x64.zip` before extracting it. Substitute the downloaded version for `<version>`.
3. Copy `AzurPromilia_Damage_Plugin.dll` into the platform's `plugins` directory or select it with **Add DLL…**. Stop the session and close the plugin windows before replacing an installed DLL.

## Usage

- Enable the plugin, then select **Start** for live capture or **Open replay…** for a saved capture. For live equipment data, enable the plugin before signing in. The live **History** window shows when it receives the local player's equipment inventory.
- Select a player row and click **Details** to see sources, actions and targets, including enemies.
- Use the arrow buttons to browse up to 32 encounters from the current session. Click **History** to open the saved archive. It starts on the selected encounter when that encounter is available.
- Close the overlay to hide it. Uncheck and recheck the plugin to reopen it.

For command-line replay, run this from the platform's installation directory.
Replay outputs JSON summaries by default. Include `--plugin-windows` to open the overlay.

```powershell
.\AzurPromilia_PacketParser.exe --plugin AzurPromilia_Damage_Plugin --replay .\session.capture --plugin-windows
```

Replay older mixed-feed recordings to rebuild their totals.

### Manage history

The archive is stored in `%LOCALAPPDATA%\AzurPromilia\DamageCounter\History`.
Set `AZUR_DAMAGE_HISTORY` in the launch environment to use another directory.
Both live sessions and packet replays create entries. The archive retains earlier
encounters until deleted in **History**. Use **Refresh** to see newly written
events. Interrupted captures are readable from their partial journals.
Earlier archives may contain packed effect indexes. Replay the original packet
capture to recover the buff IDs and hit-to-action links.

To open **History** offline, run the following from the platform's installation
directory in a standard-user PowerShell window.

```powershell
'show' | .\AzurPacketPluginHost.exe .\plugins\AzurPromilia_Damage_Plugin.dll replay | Out-Null
```

Use **Export** to save an encounter as an `.azurfight` file and **Open file** to view it.

### Custom artwork

Character, Kibo, skill, equipment, and element portraits are embedded in the
plugin DLL, so the release displays them without any extra files. To override an
image, place a PNG with the same catalog-ID filename in an `icons` directory
beside the DLL, for example `hero-101010.png`, `kibo-500185.png`,
`essence-10122.png`, or `skill-10101012.png`. Local files take precedence over
the embedded artwork, and built-in glyphs still cover any missing image.

## Build

Use Windows x64, PowerShell, and the .NET Framework 4.x x64 compiler. Run these commands from the Damage Plugin repository root.

```powershell
.\build_plugin.ps1
python -B .\release\package.py
```

The first command builds the DLL into `dist/`. Use `-DistributionDirectory` to specify a different destination. The second creates the Windows ZIP, matching source ZIP, and checksums in `dist/releases/<version>/`. The plugin builds independently using its included SDK and localization source. The platform repository owns the manifest contract. Update the included SDK snapshot for new manifest features and test the DLL against a compatible platform.

### Tests

Clone the platform repository beside the Damage Plugin, or set `AZUR_PARSER_SOURCE` to the directory that contains `analyze_capture.py`. Install the platform's pinned Protobuf dependency with the interpreter used for tests.

```powershell
$env:AZUR_PARSER_SOURCE = (Resolve-Path ..\AzurPromilia_PacketParser).Path
python -m pip install -r (Join-Path $env:AZUR_PARSER_SOURCE 'requirements.txt')
python -B -m unittest discover -s .\tests
```

The DLL includes the overlay, encounter model, name catalog and directional packet declarations.
The model resolves names from captured player data, the embedded mainland and
Japanese catalogs, and published regional names. `build_damage_catalog.py`
regenerates the catalogs from the pinned client table export. Run
`python -B build_damage_catalog.py --build-equipment` to refresh the equipment
catalog or `python -B build_damage_catalog.py --build-labels` to refresh the Build
page's attribute, gear, Soul Essence and Star Gift labels.
[Interface languages and game terminology](Localization/README.md)

The overlay uses the compact damage bars of
[Kagerou](https://github.com/hibiyasleep/kagerou) as a design reference.
