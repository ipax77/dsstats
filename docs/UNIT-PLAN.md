# Shared Direct Strike unit catalog and build formations

**Option D · Implemented locally · Catalog 2026.12.22.1**

See the [pilot review and verification results](docs/unit-catalog-pilot.md)
and [regeneration guide](src/tools/dsstats.unitgen/README.md).
The shared runtime consists of [UnitCatalog](src/common/dsstats.shared/Units/UnitCatalog.cs),
[BuildGrid](src/common/dsstats.shared/Builder/BuildGrid.cs) and
[BuildFormation](src/common/dsstats.shared/Builder/BuildFormation.cs).

Give the server, MAUI and mydsstats one way to resolve a replay unit. Ship a
versioned catalog in `dsstats.shared` so clients can show names, chart symbols,
life and cost offline. Build the catalog from Direct Strike mod data, a reviewed
export of `DsUnits` and small, explicit overrides.

Share the build grid and formation model across the replay chart, editor and
MAUI builder. Replay playback shares the unit catalog and keeps its own
battlefield coordinates and timeline. Keep the existing Chart.js bubble
chart and playback canvas for this release.

The read-only comparison covered Nova, Kerrigan, Horner and Tychus first.
The reviewed snapshot covers all commanders and standard races.

## Why change the mapping?

[UnitMap](src/common/dsstats.shared/Units/UnitMap.cs) previously normalized names by
commander. [UnitMapNg](src/common/dsstats.shared/Units/UnitMapNg.cs) assigned
visuals to individual raw names. That allowed `Nova` and `HeroNovaWaveUnit`
to render at different sizes even though they describe the same hero.

After the hero fix, 390 visual mappings resolve to 249 commander and name
pairs. Of the 133 pairs with multiple raw names, 132 have multiple colors,
12 have multiple sizes and four have multiple movement types. Review these
differences individually. A Viking changing from air to ground is meaningful.

The server stores combat profiles in [DsUnits](src/server/dsstats.db/UnitModels/DsUnit.cs).
[MAUI](src/maui/dsstats.maui/MauiProgram.cs) and
[mydsstats](src/mydsstats/dsstats.pwa/Program.cs) now register
[CatalogUnitLifeCostService](src/common/dsstats.shared/CatalogUnitLifeCostService.cs)
to show life and cost offline. The server continues to use live profiles.

## What belongs in the catalog?

| Data | Source and review policy |
| --- | --- |
| Stable unit ID, commander, display name | Maintain a reviewed identity for each unit. Use localized strings as label candidates. |
| Current replay IDs and forms | Match observed replay IDs to mod definitions. Keep form-specific movement and attributes. |
| Base life, shields, attributes and movement | Resolve mod inheritance and dependencies. Compare with the corresponding `DsUnits` profile. |
| Purchase cost | Compare placement abilities, unit mineral values and `DsUnits`. Review multi-unit purchases, morphs and automatic spawns before assigning a per-unit cost. |
| Chart size and color | Curate once per unit. Allow a documented form override. Derive pixel radius in one shared place. |
| Historical names | Maintain a separate alias list pointing to a unit and, when known, a form. |
| Weapons, abilities, upgrades and detailed combat profiles | Keep in `DsUnits` for the first release. Link profiles to catalog identities. |
| Hotkeys, symbols, placement and build actions | Keep in [BuilderUnitCatalog](src/common/dsstats.shared/Builder/BuilderUnitCatalog.cs) and reference unit and form IDs. |

Use the reviewed server values as the initial baseline for life and cost.
Report disagreements with the mod before accepting a new value. Record the
reason and source version for every override. Preserve missing values as
unknown so a missing price cannot turn into a free unit.

### Replay storage stays unchanged

Keep the [Units](src/server/dsstats.db/Unit.cs) table as the database-local
lookup for raw replay names. Its unique `Name` has no commander. Each
[SpawnUnit](src/server/dsstats.db/SpawnUnit.cs) references it by `UnitId`.
Preserve the schema, existing names, IDs and foreign keys in every database.
Imports must continue to register previously unseen names even when the
bundled catalog has no match.

Resolve `Units.Name` with the replay player's commander when reading a build.
For example, `Nova` and `HeroNovaWaveUnit` can remain separate rows and
share a catalog identity. Use the same approach when auditing coverage.
The inventory needs distinct commander and raw name pairs from observed
spawns. A list of `Units` rows alone cannot supply that context.

### Identity and forms

Use `(Commander, CatalogUnitId)` as the stable key. Add `FormId` when the replay
identifies a specific form. Keep the original replay name alongside the result.
Display labels, database row IDs and palette positions can change independently.

| Commander | Input | Catalog unit ID | Form | Expected behavior |
| --- | --- | --- | --- | --- |
| Nova | `HeroNovaWaveUnit` or `Nova` | `nova` | Default | Same hero size, color and stats |
| Horner | `HornerDeimosVikingFighter` | `deimos-viking` | Fighter | Air placement |
| Horner | `HornerDeimosVikingAssault` | `deimos-viking` | Assault | Ground placement |
| Horner | `DeimosViking` | `deimos-viking` | Unknown | Count toward the unit total. Flag ambiguous placement. |
| Tychus | `TychusBlaze` or `Blaze` | `blaze` | Default | Same outlaw identity and hero visuals |

Resolve exact current replay IDs first, then explicitly registered canonical
names, then legacy aliases. Provide a separate lookup by stable key. Reject
conflicting aliases during generation. For unknown names, preserve the raw
label, show a neutral chart marker and report the gap. A missing form must
never silently select a build action.

### Compatibility boundaries

- Preserve raw names in replay DTOs, stored spawns and playback sidecars.
  The [replay mapper](src/common/dsstats.parser/DirectStrikeReplayDtoMapper.cs)
  includes raw names in compatibility hashes. Existing replay links must
  continue to work without reprocessing.
- Keep existing DSF1 symbols, encoding and builder behavior. Resolve forms
  before grouping units for statistics or chart legends.
- Keep the server's current profile editing workflow. For the first release,
  offline stats reflect the bundled snapshot. Live server edits may differ
  until the next catalog release.
- Apply the current reviewed snapshot to historical replays. Historical
  balance reconstruction and automatic client downloads are separate work.

## Shared build geometry and formations

### Level 1 — BuildGrid

[BuildChart](src/common/dsstats.weblib/Replays/BuildChart.razor) previously
rotated map coordinates by −45° and applied hand-tuned offsets for each team.
[SpawnBuilderFen](src/common/dsstats.shared/Builder/SpawnBuilderFen.cs)
and the chart now share the same 29×29 grid through `BuildGrid` in `dsstats.shared`.

- Own team origins, diamond boundaries, cell validation and the reversible
  conversion between replay coordinates and team-local cells.
- Derive the chart's rectangular coordinates from local cells using a shared
  projection. Preserve orientation, scale and two-decimal rounding on both
  teams. Keep Chart.js datasets, styling and interactions in the Razor component.
- Keep DSF1 serialization in `SpawnBuilderFen`. Keep camera calibration and
  screen-pixel projection in [WindowsBuilderService](src/maui/dsstats.builder/WindowsBuilderService.cs).

### Level 2 — BuildFormation

Build a read-only `BuildFormation` from a spawn, commander and team. Resolve
each raw name through `UnitCatalog` and each reported position through
`BuildGrid`. Retain the raw name, reported coordinates, normalized cell,
unit and form identity, visuals, life and cost. Where a builder definition
exists, expose its footprint and placement layer (ground, air or Colossus).
Keep chart radius independent of placement footprint.

| Consumer | How it uses the formation |
| --- | --- |
| Replay chart | Plot each reported position, including overlapping observations. Keep unknown units visible with the fallback marker. |
| MAUI builder | Pass supported observations to [PlacementPlanner](src/common/dsstats.shared/Builder/PlacementPlanner.cs) to reconstruct legal footprints, handle collisions and mirror placements. |
| Build editor | Use the formation on import. Keep edits and lower-left footprint origins in [SpawnBuildEditor](src/common/dsstats.shared/Builder/SpawnBuildEditor.cs). |

An even-sized footprint can have several possible centers for one reported
cell. Keep reconstructed placements separate from the observations, as
described in the [MAUI formation plan](docs/maui-builds-plan.md). A planner
fallback must never move a replay marker. Preserve counts when positions are
missing and flag invalid coordinates or ambiguous forms without inventing
placements.

## Replay playback

[SpawnPlaybackFactoryNg](src/play/dsstats.play/SpawnPlaybackFactoryNg.cs)
previously grouped unit kinds by commander and display name, merging both
Deimos Viking forms before rendering. [SpawnPlaybackCanvas](src/play/dsstats.play/SpawnPlaybackCanvas.razor.cs)
now uses the resolved profile to look up life and cost.

- Resolve each distinct commander and raw sidecar name once when preparing
  playback. Key renderable unit kinds by commander, catalog unit ID and form.
  Keep the raw name as the fallback key for unknown units. Preserve each
  individual unit's existing index, path and events.
- Pass the resolved identity, label, base radius, color and icon reference
  through the in-memory unit-kind metadata. Let playback retain its zoom,
  team styling and fallback markers. Keep icon artwork in the existing
  [TypeScript icon catalog](src/play/dsstats.play/TypeScript/unitIcons.ts).
- Use the resolved identity for life and cost. Preserve existing grouping
  in the [alive-unit list](src/play/dsstats.play/SpawnPlaybackAliveUnits.cs)
  by team and commander, and in [kill summaries](src/play/dsstats.play/SpawnPlaybackFactoryNg.Summary.cs)
  by player. Aggregate forms by catalog unit ID for these totals. A grouped
  row should highlight all its forms on the correct team.
- Keep battlefield movement, death positions, interpolation and timing on the
  existing playback path. The build diamond only describes the formation
  area. Playback must work without `BuildGrid`, `BuildFormation` or placement
  reconstruction, including for units outside that area.

## Builds composition and upgrade analysis

[BuildsService](src/server/dsstats.dbServices/Builds/BuildsService.cs) groups
observations by raw database unit ID and name at the selected breakpoint.
[BuildUnit.Form](src/common/dsstats.shared/BuildsRequest.cs) now comes from the catalog.
The [Builds page](src/common/dsstats.weblib/Builds/BuildsComponent.razor)
uses the same label in Build Composition, Cost Distribution and Life Pool
Distribution.

- Keep the raw observations and `RawName` available. Resolve by commander
  and raw name before grouping for display. Combine aliases only when the
  unit and form agree. Keep ambiguous legacy observations separate.
- Use catalog form labels consistently across the table and both distribution
  panels. Preserve separate Fighter and Assault rows for Deimos Viking and
  Base and Upgraded rows for Assault Galleon, even with one shared profile.
- Preserve the matching commander sample count as the denominator. Combine
  raw counts before rounding averages. Keep the distinction between the
  count bar relative to the most common unit and the percentage of total cost.
- Keep cached observations independent of balance edits. Preserve the current
  shared cost lookup for both Assault Galleon forms in this release. The
  upgraded form costs more (515 versus 440 minerals in the pilot mod).
  Defer accounting for the Drone Hangar cost difference to a later change.
- `HybridBehemothStarlight` appears in the `ALL` sample because it includes
  Brawl games. Leave its existing handling unchanged. No Horner-specific
  mapping, pricing or filtering is needed.
- Preserve form-specific weapon and target selection in
  [PilotMatchups](src/server/dsstats.dbServices/Builds/PilotMatchups.cs) and
  [PriorityRoster](src/server/dsstats.dbServices/Builds/PriorityRoster.cs).
  A shared Viking profile must still distinguish air and ground matchups.

## Delivery plan

### 1. Inventory and compare

- [x] Create a development-only `src/tools/dsstats.unitgen` CLI. Accept an
  explicit replay or mod archive, a read-only `DsUnits` export and observed
  names grouped by commander. Keep local cache paths and raw archives out of Git.
- [x] Select the mod through the replay's cache handles and record the archive
  hash. Start with [the Nova versus Kerrigan replay](https://dsstats.pax77.org/replays?Replay=9EACFF8F4A795EDABF0A0F82B2259FD831961E8F250E51D3CBF92F38CAF8E41E)
  and its Direct Strike archive beginning `2cf9848cb9d2`.
- [x] Read `UnitData.xml`, `AbilData.xml` and localized `GameStrings.txt`.
  Follow parent definitions and referenced dependencies. Flag missing sources
  and unresolved fields. Compare against the [builder findings](docs/commanderbuilds.md).
- [x] Compare current mappings, builder entries, server profiles and replay
  observations. List unmatched names, duplicate profiles, ambiguous forms,
  conflicting stats and intentional visual differences per commander.
- [x] Classify each pilot entry as resolved, explicitly overridden or unknown.
  Review all differences before enabling the new resolver.

The pilot archive contains 1,175 distinct unit IDs. Of the 390 existing visual
entries, 317 have a direct ID match in that archive. This is a starting point
for investigation. It does not measure coverage across all map versions.
Nova and Kerrigan inherit `DefaultSettingsHero`. Holo Decoy also carries the
`Heroic` attribute, so that flag alone cannot determine chart size.

### 2. Generate and ship the shared catalog

- [x] Keep reviewed identities, forms, visuals, legacy aliases and overrides
  in separate JSON files under `src/common/dsstats.shared/Units/Data/`.
  Include schema version, catalog version, source hashes and export revision
  in a manifest.
- [x] Generate deterministic C# lookup tables for `dsstats.shared`. Commit
  the generated result so normal builds and tests require neither SC2 nor a
  database. Check that regeneration produces a clean diff.
- [x] Introduce one resolver and a chart-specific size classification.
  Keep the existing mapping APIs as adapters while migrating callers.
- [x] Expand from the four pilots to all commanders and standard races.
  Audit distinct historical database names before removing any legacy alias.

### 3. Share the grid and formation model

- [x] Capture the existing chart projection for both teams before extracting
  `BuildGrid`. Route the DSF1 helpers and chart projection through the shared
  geometry, keeping existing callers compatible.
- [x] Introduce `BuildFormation` and verify it preserves observations before
  using it in the chart, builder and editor. Keep the model independent of
  Chart.js, Windows input and database access.
- [x] Compare the chart and planner independently with their previous outputs.
  Keep the existing placement algorithm and mirroring rules.

### 4. Migrate consumers incrementally

- [x] Implement the existing [IUnitLifeCostService](src/common/dsstats.shared/Interfaces/IUnitLifeCostService.cs)
  over the bundled data for MAUI and mydsstats. Preserve the server's EF and
  HTTP implementations. Map existing server names to stable keys explicitly.
- [x] Move build charts to shared visuals. Preserve form identity until
  grouping for the legend.
- [x] Migrate playback unit kinds, icons, stats, summaries and highlights
  together. Keep C# and TypeScript highlight keys consistent. Preserve the
  stored sidecar format and binary unit-row layout.
- [x] Migrate build detection, statistics, upgrade calculations and builder
  lookups. Compare each consumer with the previous output and document any
  expected differences.
- [x] Retire duplicated maps and the no-op service once all callers and
  compatibility tests pass. Leave database schema changes out of this phase.

### 5. Validate and maintain

- [x] Test current and legacy aliases, commander isolation, unknown names,
  ambiguous forms, inheritance, missing dependencies and conflicting overrides.
- [x] Round-trip current, legacy and unknown names through import and replay
  retrieval. Verify raw-name filters still work and catalog updates leave
  existing `Units` rows and `SpawnUnits.UnitId` references intact.
- [x] Verify Nova and Kerrigan retain a 20-pixel radius at every available
  breakpoint. Cover Zagara, Tychus outlaws, Holo Decoy and both Viking forms.
- [x] Extend the [Horner composition tests](src/tests/dsstats.tests/BuildsService.Breakpoints.Tests.cs)
  to cover both Galleons, mixed aliases, missing stats and balance edits
  with a warm cache. Verify separate Galleon labels with the existing shared
  price, totals, cost shares and Viking weapon selection against a fixed sample.
- [x] Round-trip all 403 valid cells per team through map coordinates and
  compare projected points with the original chart to two decimal places.
  Cover diamond edges, invalid teams and out-of-bounds positions.
- [x] Check the pilot replay's 423 reported positions across all breakpoints.
  Include Nova at team 1 map (175, 160), cell (21, 14), and Kerrigan at
  team 2 map (90, 84), cell (17, 19).
- [x] Test overlapping layers, ambiguous even-sized footprints, missing
  positions and unknown units. Verify that planner fallbacks, mirroring and
  editor changes leave the original formation intact.
- [x] Play an existing sidecar without reprocessing. Verify hero and legacy
  visuals, unknown-unit fallbacks, offline stats and both Viking forms in
  either input order. Check that grouped highlights select the right units,
  alive counts and kill totals agree, and paths and event times survive seeking.
- [x] Compare replay hashes, spawn positions, playback, DSF1 round trips and
  aggregate counts against existing fixtures. Use small reviewed fixtures for
  CI so personal replay files and Battle.net caches are optional.
- [x] Verify MAUI and mydsstats offline against the same snapshot used for
  server comparison. Check life, shields, costs, missing values and bundle size.

### Recurring maintenance

- For each mod update, regenerate a diff of added, removed and changed
  units. Review balance changes and stale overrides, run the server build
  and test suite, then publish the catalog with the applications. Retain the
  previous version for rollback.

**Completion criteria** — All supported clients resolve the same identity,
form and visuals for the same input. Offline clients can show reviewed life
and cost without a server call. Every observed name is covered or explicitly
reported. Existing replay hashes, chart positions, builder strings and
reconstructed placements remain unchanged.

## Future option — Level 3 renderer redesign

After Levels 1 and 2, evaluate an SVG or Canvas renderer using the same
formation model. Possible views include unit icons, placement footprints and
layer filters. Any reconstructed view should be clearly distinguished from
recorded positions. Renderer selection and UI changes are outside this plan's
completion criteria.
