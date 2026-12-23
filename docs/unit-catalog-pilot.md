# Unit catalog pilot review

22 December 2026 · Local development database · Baseline fe87c05d

The [comparison tool](../src/tools/dsstats.unitgen/README.md) read all 13
cache references from [the pilot replay](https://dsstats.pax77.org/replays?Replay=9EACFF8F4A795EDABF0A0F82B2259FD831961E8F250E51D3CBF92F38CAF8E41E).
Six are archives, including Direct Strike `2cf9848cb9d2…`. Seven point at
external standard game data. Missing inherited fields and localization
strings remain unresolved. The [manifest](../src/common/dsstats.shared/Units/Data/manifest.json)
records the archive and export hashes. The main mod has 1,175 unit IDs.
The combined archives expose 1,341 definitions. The comparison flagged
289 unresolved inheritance chains across these archives.

| Commander | Catalog names including aliases | Direct XML matches | Builder entries | Matched historical pairs | Unmatched historical pairs |
| --- | ---: | ---: | ---: | ---: | ---: |
| Nova | 29 | 15 | 11 | 16 | 280 |
| Kerrigan | 22 | 17 | 9 | 17 | 267 |
| Horner | 33 | 17 | 12 | 24 | 265 |
| Tychus | 27 | 9 | 9 | 18 | 279 |

These are distinct names, not frequencies. The local all-mode history
contains 6,149 commander/name pairs, including workers, effects, Brawl and
the same names across many commanders. The snapshot recognizes 403 pairs.
Retain the other 5,746 under their raw names and list each in the comparison
output. Never borrow another commander's cost on the strength of a name.
All 237 builder definitions resolve. Keep all existing aliases.

## Review decisions

- **Nova** — Resolve both hero names to the wave unit's hero visual. The
  parent supplies 250 life. Holo Decoy stays normal despite its Heroic flag.
  Collapse two identical Railgun Turret stat projections and map
  `RailgunTurret` explicitly. Defensive Drone and the weapon dummy lack
  profiles. Leave their stats unknown.
- **Kerrigan** — Keep 600 life and 350 minerals. Use the lightweight
  Raptorling visual. Generic Brood Lord, Hydralisk and Queen identifiers can
  match standard data. Use the commander profile. Preserve the reviewed
  Lurker values and full Brood Lord price despite differing XML and partial
  morph charges. The weapon dummy has no profile.
- **Horner** — Both Viking forms share 350 life and 360 minerals. Keep
  distinct movement, colors, build actions and weapons. Legacy Deimos Viking
  cannot establish a form. Keep both Galleons at 440 for now despite the
  upgraded XML value of 515. Generic Hellion, Reaper and Widow Mine prices
  belong to other definitions. Reaper charge effects have no profile.
- **Tychus** — Use the hero visual for all nine outlaws, including legacy
  names. Map the existing Nikara builder spelling to the spaced profile name.
- **Remaining commanders** — Keep the server projection for life, shields
  and cost. Preserve form-specific visuals, otherwise prefer the current
  replay ID over older spellings. Match Zeratul's eight additional replay
  IDs using the commander, mod attributes and life/cost pairs. Preserve
  missing values for unprofiled entities.

The 298 exported rows contain 285 distinct commander profiles, one identical
duplicate and 12 unscoped profiles. Exclude the unscoped profiles. The
snapshot covers 299 identities, 14 without reviewed stats. Keep the existing
Brawl handling. Review new mod differences before updating the snapshot.

## Compatibility and verification

All 390 old visual entries still resolve. Consolidating aliases changes the
size or color for 134 entries. Twelve change size, including the eight
legacy outlaw names, Raptorling, the two Marine names for Terran and Raynor,
and Swann's Thor. Each now uses the current replay ID's visual. The four
unqualified Viking names have both possible movement types until the form
is known. The DSF1 symbols for Terran's Viking and Horner's base Galleon
continue to select explicit actions. The same unqualified text in a replay
does not establish the form.

- The pilot replay retained its original hash. The Chart.js datasets matched
  all 423 projected positions. Nova and Kerrigan had radius 20 at Min5,
  Min10 and All. Playback produced 1,482 units and 43 render kinds with the
  same hero radii.
- Both teams round-tripped all 403 valid cells. The builder tests cover
  mirroring, collision handling, DSF1 and all 237 explicit actions.
- The Horner tests cover both Viking modes, both Galleons, mixed Reaper
  aliases, missing profiles and recalculation after a balance edit. The
  build cache retains raw counts and divides after grouping. The API keeps
  numeric totals for compatibility and marks missing profiles with
  `HasProfile = false`. Builds shows a dash for missing values and keeps
  the observation in the count.
- All 286 commander-scoped database rows matched the offline projection of
  life, shields and cost. The MAUI and mydsstats debug builds used the
  same shared assembly as the tests. It grew from 781,824 to 790,528 bytes.
  The mydsstats debug WebAssembly module occupied 272,193 bytes gzipped.
  These measurements cover the shared module only.
- Validation used the .NET solution and playback tests, TypeScript checks,
  generator tests and local replay data. Client checks covered builds and
  offline service data. Interactive client sessions and production rollout
  remain separate.
