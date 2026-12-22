# MAUI Tutorial formation reconstruction

Improve the formation the Windows builder places in the Tutorial map using the
coordinates already available in `BuilderRequest.Spawn`. Keep the parser, replay
DTOs, database, playback sidecars and DSF1 format unchanged. Existing replays
must work without reprocessing.

## What the replays show

The previous placement planner
snaps even-sized units to globally aligned blocks before checking collisions.
Legal builds can straddle those blocks. The subsequent nearest-free search can
preserve the unit count while changing the formation.

| Replay check | Result |
| --- | --- |
| 2×2 units across 1,981 standard waves | The current planner retained all 23,843 recognized units. |
| 721 placements matched to build commands | The current planner recovered 187 centers (25.9%). An experimental candidate search recovered 608 (84.3%). |
| 598 matched 4×4 placements across 79 commander games | All 358 Assault Galleons and 240 Sovereign Battlecruisers reported one of the four inner cells. All four offsets occurred. |

These are sample results. The 4×4 check excluded uncertain matches and intervening
reposition commands. In replay `Direct Strike (11102)`, two Sovereign Battlecruisers
built at different times at (94, 38) and (93, 37) both spawned at (87, 79).
The coordinate alone cannot identify the original center in every case.

The [builder catalog](src/common/dsstats.shared/Builder/BuilderUnitCatalog.cs)
currently covers 1×1 through 3×3. The three inspected Direct Strike mod versions
define spawner footprints through 5×5. No 6×6 spawner was found. Test larger
footprints with synthetic definitions and keep commander support out of scope.

## Implementation

### 1. Capture the baseline

- [x] Save small, anonymized test cases with team, unit type, layer, reported
  coordinate and expected occupied cells. Include the six Stalkers in the first
  wave of player 3 in `Direct Strike (10060)` and the ambiguous 4×4 example above.
- [x] Run the existing planner on the fixtures before replacing it. Record exact
  center matches, displaced units and unplaced units separately. Use staging
  positions and build commands only to label evaluation data. Production
  placement must work from the existing spawn coordinates alone.

### 2. Replace global snapping with candidate footprints

- [x] Isolate the grid calculation from Windows input and screen projection so
  MSTest can exercise it without launching StarCraft. Validate the original
  coordinate against the team's build diamond before generating candidates.
- [x] In grid coordinates where integer points are cell centers, use the reported
  point `(x, y)` as the sole center for odd sizes. For even sizes, try the four
  centers `(x ± 0.5, y ± 0.5)`, combining the signs independently. This gives
  four possibilities for both 2×2 and 4×4.
- [x] Use integer arithmetic internally. For size `2k`, the lower-left cell on
  each axis is either `p - k` or `p - k + 1`, where `p` is the reported coordinate
  on that axis. Expand each candidate to its full square. Reject it if any cell
  falls outside the diamond. Keep ground and air occupancy independent.
- [x] Convert the chosen square to the existing planner anchor once. Odd units
  use the center cell. Even units use the bottom-right cell. Verify that
  `ScreenTransform.Map` applies its existing half-cell adjustment exactly once.
  Leave camera calibration, scrolling and input timing unchanged.

### 3. Resolve the formation before moving units

- [x] Reserve legal odd-sized footprints first. Keep conflicting units pending
  for fallback. Recompute legal choices after each placement and process the
  unit with the fewest remaining choices first.
- [x] For ties, prefer candidates that leave neighbors viable. Rank remaining
  choices using observed rounding relative to the team grid center. Start by
  favoring the center farther from the grid midpoint on each axis, since the
  recorded cell often falls inward. Validate any location-specific corrections
  on separate replays. Use stable coordinate and unit-type tie-breakers.
- [x] When a choice blocks a neighbor, retry alternatives within that connected
  group of overlapping candidates. Bound the number of attempts so dense waves
  finish predictably. Retain the best legal arrangement found.
- [x] Run the existing breadth-first nearest-free search only for unresolved
  units, starting from the original observation or nearest valid candidate.
  Keep the full footprint and layer checks. Count any unit that still cannot
  fit so failures are visible in tests.

### 4. Verify replay, FEN and mirrored builds

- [x] Exercise direct replay requests and the same spawns passed through
  [DSF1](src/common/dsstats.shared/Builder/SpawnBuilderFen.cs). For mirrored
  requests, resolve on the source side and reflect the chosen footprints once
  so ambiguous ties cannot change the mirrored formation. Preserve upgrades
  and preparation options.
- [x] Check the [editor](src/common/dsstats.shared/Builder/SpawnBuildEditor.cs)
  separately. It stores a lower-left cell, while replay input supplies a
  reported cell. DSF1 does not distinguish their origins. Preserve existing
  serialization and document any remaining ambiguity for edited builds.

## Acceptance checks

- [x] Cover both teams, all four inner offsets for 2×2 and 4×4, odd sizes
  1×1, 3×3 and 5×5, diamond edges, mixed sizes, overlapping air and ground,
  crowded waves and impossible placements. Verify deterministic results when
  the order of unit groups changes.
- [x] Require every placed footprint to be in bounds and collision-free on its
  layer. Preserve legal odd-sized positions and avoid losing units relative to
  the baseline. Verify that an impossible placement terminates cleanly.
- [x] Compare old and new results on the same labeled waves. Hold out entire
  replays when tuning rounding preferences. Aim to reproduce the experimental
  2×2 improvement and report exact matches, fallback usage and omissions by
  team. The 4×4 inner-cell observation measures candidate coverage, and cannot establish
  exact center recovery.
- [x] Run the builder tests and Windows builder build. Check the planned clicks
  for both teams and their mirrors at 2560×1440.
- [ ] Spot-check a dense wave and its mirror in a running Tutorial map.

```powershell
dotnet test src/tests/dsstats.tests/dsstats.tests.sln --filter "FullyQualifiedName~Builder"
dotnet build src/maui/dsstats.builder/dsstats.builder.csproj
```

## Implementation results

The [planner](src/common/dsstats.shared/Builder/PlacementPlanner.cs) searches each group of
overlapping candidate squares independently, with up to 1,024 search nodes per
group. It maximizes the number of placements consistent with the observations,
then minimizes rounding cost. The rounding preferences came from non-TE
repository fixtures. The 30 additional local standard replays were held out.

| Sample | Team | Waves | Exact 2×2 centers before | Exact 2×2 centers after | Nearest-free moves before → after | Unplaced after |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| 28 repository replays | 1 | 996 | 97 / 335 | 287 / 335 | 2,881 → 10 | 0 |
| 28 repository replays | 2 | 985 | 90 / 386 | 325 / 386 | 2,646 → 7 | 0 |
| 30 held-out replays | 1 | 1,283 | 148 / 515 | 437 / 515 | 2,025 → 11 | 0 |
| 30 held-out replays | 2 | 1,273 | 231 / 537 | 464 / 537 | 1,730 → 0 | 0 |

Exact matches measure whether a unit of the same type occupied the expected
center in its first wave after construction. The comparison used staging births
with matching command targets and consistent unit counts and ordering. These
labels cover a subset of placements. Nearest-free counts cover all recognized
units and measure moves after the old grid snap or the new candidate search.

- All 145,226 recognized units fit in direct builds, with no overlapping squares
  on the same placement layer. All odd-sized units retained their reported centers.
- The four candidates included the expected square for 598 of 598 labeled 4×4
  observations. The builder still supports the three standard races.
- Every resolved square reflected correctly. All 290,452 planned unit clicks
  for direct and mirrored builds fell within the reference screen. This offline
  check cannot verify in-game placement or camera calibration.
- DSF1 round trips reproduced the direct plan for 4,532 of 4,537 waves. In five
  waves of Direct Strike TE (4545), two Stalkers share (96, 79). DSF1 has only
  one slot per layer per cell. Direct builds retain both units.
- ColossusPlace uses the air placement layer in the map. The encoder keeps the
  legacy ground slot when free and uses the air slot when a ground unit shares
  the coordinate. Older readers cannot read an air-slot Colossus.
- The editor continues to store lower-left cells. A DSF1 string carries no
  indication of whether its coordinates came from the editor or a replay.
  Ambiguous edited builds can still differ from the editor preview.
