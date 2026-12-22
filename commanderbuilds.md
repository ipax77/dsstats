# Commander builds for the Direct Strike Tutorial

Plan only. Extend the Windows MAUI DS Build feature to recreate a replay wave
for all 17 commanders listed below, on either side of the Tutorial map. Keep
Protoss, Terran and Zerg working. Exclude Zeratul, `None` and `Random` from
export, editing and execution. This work concerns the replay builder and
`/dsbuild`. The website's build statistics and build classification are separate.

## What we can do without running SC2

The repository and local Battle.net cache are enough to start. No manual
roster, key list or collection of screenshots is needed up front. The
[unit maps](src/common/dsstats.shared/Units/UnitMap.cs) supply replay aliases.
The cached Direct Strike mod supplies command cards, placement abilities,
research and Tutorial chat commands. Use the cache for development only.
Ship reviewed mappings with the app so users can open a build offline.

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
including `enemy horner`. The existing player-side switch in
[WindowsBuilderService](src/maui/dsstats.builder/WindowsBuilderService.cs)
only handles the three standard races. Adding catalog entries alone would
expose a Build button that throws on the player side.

## Implementation sequence

### 1. Match replay data to build actions

- [ ] For each commander, compare positioned replay waves and breakpoint
  snapshots with the worker's command cards. Follow each button's ability
  through `AbilData.xml`. Record the replay name and aliases, card, slot,
  required key or click sequence, default form, prerequisites, placement
  footprint and layer. Map research by replay upgrade ID and level.
- [ ] Separate directly placed units, transformations, targeted effects and
  automatic spawns. Check how many placements produce the observed unit
  count. Never issue a separate build command for an automatic spawn.
- [ ] Check which distinctions survive in [BuilderRequest](src/common/dsstats.shared/Builder/IBuilderService.cs).
  For example, [Horner's unit map](src/common/dsstats.shared/Units/UnitMap.Horner.cs)
  normalizes both Deimos Viking forms to one name. Their placement abilities
  use different layers. Resolve the raw form first. If only the merged name
  survives, report the ambiguity. Likewise, an aggregate Biomass or Guardian
  Shell count cannot identify individual targets.
- [ ] Keep a coverage list per commander with a sample wave, verified actions,
  automatic units and unresolved cases. Start with existing replay data.
  Document any missing information before proposing parser or storage changes.

### 2. Extend the shared catalog and Windows planner

- [ ] Give [BuilderUnitCatalog](src/common/dsstats.shared/Builder/BuilderUnitCatalog.cs)
  one reviewed set of definitions per commander. Keep draft entries out of
  `IsSupported` until selection, placement and research work on both sides.
  Use the destination team after mirroring to choose the selection method.
- [ ] Describe the full action sequence where a single build key and
  `IsAbility` flag are insufficient. Track toggles by card and slot, restore
  defaults between builds and respect prerequisites even when the planner
  sorts placements by screen region. Preserve the existing preparation
  options and Skip upgrades.
- [ ] Reuse the [placement planner](src/maui/dsstats.builder/PlacementPlanner.cs)
  and [formation checks](plan.md). Use the placement ability's footprint
  and layer. Combat size and movement type can differ from both.
- [ ] Validate every selected side before sending any input, including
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

- [ ] Keep [DSF1](src/common/dsstats.shared/Builder/SpawnBuilderFen.cs) and
  all existing symbols stable. Assign permanent, case-sensitive letters per
  commander, unique within units and within upgrades. Use separate symbols
  for distinct forms. Preserve upgrade order and the selected wave's cutoff.
- [ ] Check for data loss before export and on [editor import](src/common/dsstats.shared/Builder/SpawnBuildEditor.cs).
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

- [ ] Offline, cover all 17 commanders with representative waves and expected
  action sequences for both teams. Compare direct, decoded and mirrored
  builds for unit counts, forms, legal footprints and research. Include a
  mixed standard/commander pair and regression tests for all three races.
- [ ] Test excluded IDs with otherwise valid boards. The current malformed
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
