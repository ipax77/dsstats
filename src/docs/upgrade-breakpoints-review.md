# Horner vs Nova breakpoint review

Reviewed 17 December 2026 and updated for the [23 December weapon audit](commander-weapon-audit.md).
The [pilot publication](../server/dsstats.dbServices/Builds/horner-nova-v1.json)
contains the development database profiles, patch-note fingerprint and separate mineral prices.
[Combat rules](../server/dsstats.dbServices/Builds/PilotMatchups.cs) restrict that data to reviewed attacks.
The [original proposal](upgrade-breakpoints-PLAN.md) includes estimates that differ from the game catalog.

## Sources and scope

The review compared the development unit tables with the Direct Strike dependency referenced
by recent local replay headers. The game catalog references are `WeaponData`, `EffectData`,
`UpgradeData`, `UnitData` and `AbilData` in the following packages.

| First observed locally | Direct Strike package ID |
|---|---|
| 2026-04-05 | `e45eae7e7488bdaca296770ae75278428c83ce9c7b43d24f6135216c062b3b8d` |
| 2026-06-23 | `ad522e2993ddefe8861146e241a0ed3784fb6633f04d11c3f613d1bd46a7a071` |
| 2026-08-27 | `fde6b61864feafe45684383bc37e8ec3803186d3c2f88b570aeca0b61c888568` |
| 2026-10-09 | `2cf9848cb9d2d99f6429b759a5449052705769555927fda7c78bd35b7c58ad03` |

The relevant catalog entries agreed across these packages. The pilot uses 6 April,
the first full day after the earliest observation, as a conservative coverage boundary.
Actual patch activation dates remain unknown. Requests starting earlier show current
calculations without priority. Direct-hit verification means agreement with catalog
values and regression tests. No controlled live combat trial was performed.

- **Mini Yamato** has 200 base damage and gains 20 per level. The ATX battery uses
  18 and gains 2. Overcharged Reactor is a separate 100-mineral purchase that enables
  the alternate weapon. Recorded research does not establish that it was active.
- **Autocannon** uses 27 plus 3 per vehicle weapon level against ground units.
  The Reaper must be grounded and the mine detectable. Armor is deducted per hit.
- **Fighter Viking** fires twice. Base damage 20 plus 15 against armored targets
  increases by 2 plus another 2 against armored targets. The stored 35 and 4 are
  totals per hit. Legacy Viking names without a form are excluded.
- **Assault Viking** remains unranked. The catalog describes a single direct hit
  at 18 plus 2 per level. The piercing search excludes the primary target. The
  original two-hit prediction gave 5/4/4/4 against Elite Marines. The corrected
  single-hit profile gives 9/8/7/7. Verify the primary target in a controlled match.
- **Precision Strike** remains unranked. Both heroic and regular damage effects
  list 175 spell damage and zero armor reduction. Horner weapon levels have no
  entry for the strike. The catalog estimate uses fixed damage without armor,
  Napalm Payload or splash. The original 175 plus 18 prediction and the exact
  450 example remain isolated in [tests](../tests/dsstats.tests/VolleyCalculator.Tests.cs).
  Verify direct damage at each level, armor bypass and secondary targets in a match.
- **Nova herself** lacks an established infantry armor upgrade link. Only the base
  armor prediction is shown, without priority. Both Galleon IDs remain separate
  in composition and have no ranked attack in this pilot.

Mineral prices come from the research effects in `HornerUpgrades`, `NovaUpgrades`
and `HornerResearch`. The September 2025 weapon patch agrees with the Horner prices.
The August 2022 Precision Strike note conflicts with the stored structure bonus.
No structure matchups are included.

## Recheck and publication

1. Compare both commanders, shared Terran rules and general patch notes with the
   active publication. A changed note or profile removes priority and reviewed
   prices on the next request, including a warm cache. To place a manual hold,
   publish a new review ID and nonempty `Revision.ReviewReason`.
2. Read the candidate snapshot with `PilotBalance.ReadAsync(context, token)`.
   Check the source package used by current replays and all affected forms,
   research effects, targets, costs and exceptions. Compare every level with
   the previous publication. Record remaining uncertainty on the corresponding mode.
3. Save a new versioned publication alongside the existing JSON. Update the embedded
   resource and the active resource name in `PilotBalance.Current`. Change
   `VolleyCalculator.Rules` separately if the calculation changes. Keep unknown
   effective dates null. Set validation coverage only for the period supported
   by the evidence. Run the server build and tests before deploying.
4. Roll back by redeploying the previous publication and matching rules. Mismatched
   live data still triggers review. No database migration or cache flush is required.

The API reads optional `UpgradeBreakpoints:Thresholds` settings. Exposure and
improvement are fractions from 0 to 1. Defaults are 10 distinct games, 0.20
exposure and 0.25 improvement for High, and 0.10 for both Medium thresholds.
Ranked rows are sorted by exposure times relative improvement, with combined
mineral share breaking ties. Rows are never summed. A low priority can still
matter for a particular army.
