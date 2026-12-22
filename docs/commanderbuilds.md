# Commander builds for the Direct Strike Tutorial

Windows MAUI DS Build now has experimental support for all 17 commanders
listed below, alongside Protoss, Terran and Zerg. Zeratul, `None` and
`Random` remain unavailable. This covers the replay builder and `/dsbuild`.
The website's build statistics and build classification are separate.

## What to verify in SC2

Start with the [DSF1 examples for all 17 commanders](docs/commander-build-checks.md).
Check Artanis on both sides, then Stetmann and Mengsk to verify the two
different selection cards. Check Horner's Viking toggle and Drone Hangar,
Fenix's champions and suit change, Dehaka's skill menu and Tychus's
research. Try a two-sided build and repeat it with player and enemy reversed.
The replay checks below generated actions offline. A separate live Mengsk
check confirmed that Pilot Warhound (V) requires a free 2×2 destination.
The planner now stages the Trooper outside that footprint. Horner's live
Assault Galleon command card showed D for Drone Hangar. The builder selects
the hull above the placement cell before pressing D. The Fenix command
card shows V for Arbiter and C for Dragoon with the Praetor selected.
The [Fenix checks](docs/commander-build-checks.md#fenix) cover both suits.
These automated sequences still need a live retest.

## Offline results

I sampled 350 local Direct Strike replays. The checks use nonempty waves
from the 17 commanders. Each passing wave generated direct and mirrored
actions at 2560×1440, produced the same actions after DSF1 export and
decode, and retained its unit count during editor import.

| Mode | Waves checked | Passed all checks | Direct plan possible but DSF1 slot occupied |
| --- | ---: | ---: | ---: |
| Commanders | 916 | 892 | 24 |
| Commanders Heroic | 103 | 103 | 0 |
| Tutorial | 4 | 4 | 0 |
| Brawl Commanders | 11,415 | 10,248 | 78 |

The other Brawl waves had units outside the normal roster (906), conflicting
unique units (174), or formations that could not fit (9). The builder stops
before input for these cases. For DSF1 collisions, use **Start build**
directly on the replay. For example, two Vultures can both report (89, 85).
The direct planner can place both. DSF1 cannot store both in one ground slot.
The separate breakpoint check passed export, action comparison and editor
import for 2,102 of 2,430 nonempty snapshots across modes.

The following totals combine all sampled modes, mostly Brawl. Each link
opens a small synthetic formation for checking the corresponding controls.

| Commander | Waves passing all checks | In-game focus |
| --- | ---: | --- |
| [Abathur](docs/commander-build-checks.md#abathur) | 717 / 769 | Check placement before applying Biomass. |
| [Alarak](docs/commander-build-checks.md#alarak) | 457 / 535 | Check hero placement and the Wrathwalker layer. |
| [Artanis](docs/commander-build-checks.md#artanis) | 549 / 635 | Confirm the first worker slot and both placement layers. |
| [Dehaka](docs/commander-build-checks.md#dehaka) | 569 / 701 | Check hero placement, Tyrannozor and learned Jump. |
| [Fenix](docs/commander-build-checks.md#fenix) | 418 / 469 | Verify Arbiter form, Kaldalis and champion research. |
| [Horner](docs/commander-build-checks.md#horner) | 672 / 742 | Compare both Viking forms and both Galleon variants. |
| [Karax](docs/commander-build-checks.md#karax) | 590 / 696 | Check Purifier Colossus placement before setting beacons. |
| [Kerrigan](docs/commander-build-checks.md#kerrigan) | 574 / 584 | Verify Hydralisk and Lurker share a slot and toggle back. |
| [Mengsk](docs/commander-build-checks.md#mengsk) | 901 / 935 | Verify the upper picker, trooper morphs and Sky Fury forms. |
| [Nova](docs/commander-build-checks.md#nova) | 531 / 622 | Confirm a single purchase grants both weapon upgrades. |
| [Raynor](docs/commander-build-checks.md#raynor) | 883 / 940 | Check Hyperion and both Viking forms. |
| [Stetmann](docs/commander-build-checks.md#stetmann) | 558 / 611 | Verify the upper picker and Super Gary morph. |
| [Stukov](docs/commander-build-checks.md#stukov) | 753 / 781 | Check Aleksander and Infested Bunker placement. |
| [Swann](docs/commander-build-checks.md#swann) | 767 / 815 | Check Thor placement and combined weapons. |
| [Tychus](docs/commander-build-checks.md#tychus) | 1,093 / 1,288 | Check worker research and [gear on each outlaw](docs/commander-build-checks.md#outlaw-gear). |
| [Vorazun](docs/commander-build-checks.md#vorazun) | 538 / 572 | Check the Stalker and Corsair before assigning Dark Pylons. |
| [Zagara](docs/commander-build-checks.md#zagara) | 677 / 743 | Check the Aberration layer and combined attacks. |

### Coverage and limits

- [Commander mappings](src/common/dsstats.shared/Builder/BuilderUnitCatalog.Commanders.cs)
  cover wave units and worker research. Permanent defenses, Brawl-only units
  and temporary summons are outside the normal wave roster. Interceptors
  produced automatically do not receive separate placement commands.
- [Validation](src/common/dsstats.shared/Builder/BuilderValidation.cs) reports
  ambiguous forms, invalid positions and missing prerequisites. A Viking
  with only its merged display name needs an explicit fighter or assault
  form. Paired upgrades share one purchase. Replay state such as passive
  bonuses and hero experience does not trigger a research key.
- Per-unit effects and equipment cannot be inferred reliably from aggregate
  replay counts. Check Biomass, Guardian Shell, Power Overwhelming, Orbital
  Strike beacons, Dark Pylon targets, hero modes and power
  fields manually where applicable. DSF1 has no per-unit target IDs.
- Tychus gear is a unit behavior. Replay research does not specify these
  purchases. The editor supports Tychus (`nopq`), Crooked Sam (`rstu`),
  Sirius (`vwxy`), Blaze (`zAC`), Cannonball (`DEFG`), Rattlesnake
  (`HIJK`), Vega (`LMNO`), Nux (`PQRS`) and Nikara (`TUVW`).
  Symbols follow the top row from left to right, skipping Blaze's
  empty third slot. Rattlesnake's fourth button is clicked directly because
  F is shared. The builder rejects gear with a missing or ambiguous owner
  before sending input. The [gear checks](docs/commander-build-checks.md#outlaw-gear)
  cover the 35 visible items in three groups. The planner waits once per
  camera view for the outlaws to land before selecting them. The worker
  intercepted center clicks in the Tutorial. An edge click worked for
  Cannonball but missed Nux. The planner now reserves the formation, equips
  obstructed outlaws on separate free 2×2 squares and uses Reposition (T)
  to move each equipped unit into place. The worker stays fixed. Each move
  costs four charges. The live Tutorial test confirmed that Nux retained
  all four gear items after repositioning.
- Commander imports use the [shared formation planner](src/common/dsstats.shared/Builder/PlacementPlanner.cs).
  Aberrations and Tyrannozors have a separate collision layer. Their symbols
  can occupy either free DSF1 slot. Three observations at one cell still
  require a direct build. An even footprint can have several possible centers,
  so an edited formation may shift when reconstructed. Standard race editor
  exports keep the legacy lower-left convention.
- [Automated checks](src/tests/dsstats.tests/CommanderBuilder.Tests.cs) cover
  both pickers, excluded IDs, mirrored plans, research, forms and validation.
  Run `dotnet test src/tests/dsstats.tests/dsstats.tests.sln --filter "FullyQualifiedName~Builder"`
  and `dotnet build src/maui/dsstats.maui/dsstats.maui.csproj`.

## What we can do without running SC2

The repository and local Battle.net cache supply the mappings. The
[unit maps](src/common/dsstats.shared/Units/UnitMap.cs) supply replay aliases.
The cached Direct Strike mod supplies command cards, placement abilities,
research and Tutorial chat commands. The app ships with the mappings and
does not read the cache at runtime.

I checked three cached `.s2ma` archives with hash prefixes `2cf9848cb9d2`,
`fde6b61864fe` and `64d62114ba88`. All three agree on the following
`WorkerSelect` slots in `UnitData.xml`. Rows and columns start at zero.
These are candidate click targets after `Repick`. Their screen positions
and visibility still need a live check.

| Selection card | Row | Column 0 | Column 1 | Column 2 | Column 3 | Column 4 |
| --- | --- | --- | --- | --- | --- | --- |
| `DefaultSettingsWorker` | 0 | Artanis | Vorazun | Karax | Alarak | Fenix |
| `DefaultSettingsWorker` | 1 | Raynor | Swann | Nova | Horner | Tychus |
| `DefaultSettingsWorker` | 2 | Kerrigan | Zagara | Abathur | Stukov | Dehaka |
| `CommandCardTopRight` | 2 | Stetmann | Mengsk | Excluded | — | — |

All three versions register `enemy <name>` in `Lib6F4447A1.galaxy` for every
listed commander using the lowercased [enum name](src/common/dsstats.shared/Enums.cs),
including `enemy horner`. The player-side picker in
[WindowsBuilderService](src/maui/dsstats.builder/WindowsBuilderService.cs)
uses the corresponding card positions scaled from the 2560×1440 reference.

## Implementation checklist

### 1. Match replay data to build actions

- [x] For each commander, compare positioned replay waves and breakpoint
  snapshots with the worker's command cards. Follow each button's ability
  through `AbilData.xml`. Record the replay name and aliases, card, slot,
  required key or click sequence, default form, prerequisites, placement
  footprint and layer. Map research by replay upgrade ID and level.
- [x] Separate directly placed units, transformations, targeted effects and
  automatic spawns. Check how many placements produce the observed unit
  count. Never issue a separate build command for an automatic spawn.
- [x] Check which distinctions survive in [BuilderRequest](src/common/dsstats.shared/Builder/IBuilderService.cs).
  For example, [Horner's unit map](src/common/dsstats.shared/Units/UnitMap.Horner.cs)
  normalizes both Deimos Viking forms to one name. Their placement abilities
  use different layers. Resolve the raw form first. If only the merged name
  survives, report the ambiguity. Likewise, an aggregate Biomass or Guardian
  Shell count cannot identify individual targets.
- [x] Keep a coverage list per commander with a sample wave, verified actions,
  automatic units and unresolved cases. Start with existing replay data.
  Document any missing information before proposing parser or storage changes.

### 2. Extend the shared catalog and Windows planner

- [x] Give [BuilderUnitCatalog](src/common/dsstats.shared/Builder/BuilderUnitCatalog.cs)
  one reviewed set of definitions per commander. Keep draft entries out of
  `IsSupported` until selection, placement and research work on both sides.
  Use the destination team after mirroring to choose the selection method.
- [x] Describe the full action sequence where a single build key and
  `IsAbility` flag are insufficient. Track toggles by card and slot, restore
  defaults between builds and respect prerequisites even when the planner
  sorts placements by screen region. Preserve the existing preparation
  options and Skip upgrades.
- [x] Reuse the [placement planner](src/common/dsstats.shared/Builder/PlacementPlanner.cs)
  and [formation checks](plan.md). Use the placement ability's footprint
  and layer. Combat size and movement type can differ from both.
- [x] Validate every selected side before sending any input, including
  `Clear` or `Reset`. Identify missing mappings, unresolved forms, illegal
  combinations and unplaced units by name and count. Block an invalid build
  before either side changes. Explain any effects that cannot be reproduced.

Use these cases to exercise the planner early. The examples come from
`2cf9848cb9d2` and need verification against the installed Tutorial version.

| Case | What to verify |
| --- | --- |
| Horner | Place a 4×4 Assault Galleon and both 2×2 Deimos Viking forms sharing a command slot. |
| Raynor and Stukov | Place the 5×5 Hyperion and Aleksander near a legal edge and check their mirrors. |
| Fenix | Use the `Chmp` card for champions and their research, then return to the unit card. |
| Dehaka | Place the hero from the main card and check the `Lrn1` and `Lrn2` skill choices. |
| Tychus | Check outlaw selection, gear and five research levels. The worker has no separate `Upgr` card in this snapshot. |
| Stetmann and Mengsk | Check the second selection card independently of the main worker grid. |

### 3. Preserve builds across replay, editor and DS-FEN

- [x] Keep [DSF1](src/common/dsstats.shared/Builder/SpawnBuilderFen.cs) and
  all existing symbols stable. Assign permanent, case-sensitive letters per
  commander, unique within units and within upgrades. Use separate symbols
  for distinct forms. Preserve upgrade order and the selected wave's cutoff.
- [x] Check for data loss before export and on [editor import](src/common/dsstats.shared/Builder/SpawnBuildEditor.cs).
  DSF1 stores one symbol per layer per cell. It cannot distinguish an
  editor's lower-left cell from a replay's reported cell or encode arbitrary
  per-unit targets. Surface collisions and rejected placements. If required
  state cannot round-trip, document a concrete example and review a format
  extension separately.
- [ ] Test [replay export and direct build](src/common/dsstats.weblib/Replays/ReplayBuildComponent.razor),
  [DS Build](src/maui/dsstats.maui/Components/Pages/DsBuildPage.razor) and
  [editing](src/maui/dsstats.maui/Components/Builder/SpawnBuildEditorView.razor).
  Keep a supported player's build available when the opponent is Zeratul.
  Never substitute a standard race for an unsupported commander.

## Acceptance checks

- [x] Offline, cover all 17 commanders with representative waves and expected
  action sequences for both teams. Compare direct, decoded and mirrored
  builds for unit counts, forms, legal footprints and research. Include a
  mixed standard/commander pair and regression tests for all three races.
- [x] Test excluded IDs with otherwise valid boards. The current malformed
  example using ID `10` in [SpawnBuilderFen.Tests](src/tests/dsstats.tests/SpawnBuilderFen.Tests.cs)
  refers to Abathur. Add a valid Abathur round trip and a separate rejection
  for Zeratul (`180`).
- [ ] In a running Tutorial, check each commander as player and enemy at
  2560×1440 with workers bound to 1 and 2. Confirm picker positions, key
  bindings, tier and research state after repick, menu delays and default
  toggles. Compare the spawned wave with the source, then repeat with a
  mirrored build and both sides together to catch leftover state.
- [ ] Record the tested map version and any discrepancies. If a button or
  sequence differs from the cache, capture that specific card or a short
  recording of the failing action. This is the point where in-game evidence
  may be needed from the player.
