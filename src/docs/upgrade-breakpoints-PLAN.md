# Upgrade breakpoints in Builds

**17 December 2026 · Horner vs Nova pilot**

See the [implementation review](upgrade-breakpoints-review.md) for checked
upgrade prices, coverage dates and corrections to the two disputed attacks.
The tables below preserve the original regression inputs.

Help a player answer **“Which upgrade changes how many attacks it takes to
kill this unit or keep mine alive?”** Show the change, the opposing upgrade
level and the evidence behind the priority. Keep recommendations tied to the
selected build and the balance data used to calculate them.

## What the player sees

Add **Upgrade breakpoints** below Build Composition when a specific opponent
is selected. Keep the existing 5 / 10 / 15 minute and All controls. Those
choose the army snapshot. A combat breakpoint is the upgrade level at which
the number of volleys changes.

1. **Weapons** shows fewer volleys needed to kill an enemy. Choose the
   enemy's armor level. **Armor** shows more enemy volleys needed to kill
   your unit. Choose the enemy's weapon level. Start at +0 and always show
   the assumption. Allow +0 through +3 for this matchup.
2. Lead with the most relevant changes, grouped by the upgrade to buy.
   Selecting a unit in Build Composition narrows the rows to that unit.
   Offer **All matchups** to inspect small changes and unchanged levels.
3. Expand a row to see the weapon, form, prerequisite, target HP and armor,
   hits per volley, damage per hit, volley counts at every level, and the
   number of opposing builds containing the pair. Show the incremental
   mineral cost and cumulative cost separately when verified.
4. On mobile keep priority, upgrade, unit pair and before/after counts in the
   summary. Put calculations and evidence in the expansion. Show the balance
   revision and review status above the results.

Example summary for Horner. These are **editorial candidates** from the two
screenshots, pending paired replay counts and balance verification.

| Priority | Buy | Horner unit | Nova unit | Enemy level | Volleys to kill |
|---|---|---|---|---|---|
| 🔴 High | Weapons +2 | SBC · Mini Yamato | Strike Goliath | Armor +0 | 3 → 2 |
| 🔴 High | Armor +1 | Hellion | Strike Goliath · Autocannon | Weapons +1 | 3 → 4 |
| 🟠 Medium | Weapons +1 | SBC · Mini Yamato | Heavy Siege Tank | Armor +0 | 3 → 2 |
| ⚪ Needs review | Weapons +3 | Strike Fighter | Strike Goliath | Armor +0 | 3 → 2 predicted |

Use a colored badge with a visible text label and accessible name. Reserve
red for **High**, orange for **Medium**, yellow for **Situational** and
neutral gray for unranked rows. Check contrast in both themes. Label the
direction explicitly as **your volleys** or **enemy volleys**. A larger
number is desirable on defense. Keep evidence status separate from priority.

## Evidence from the pilot

### Production composition

The supplied All screenshots show 31 games for Horner and 23 for Nova.
The [parser](../common/dsstats.parser/DirectStrikeReplayDtoMapper.cs) uses
the final recorded spawn for All. [Builds](../server/dsstats.dbServices/Builds/BuildsService.cs)
counts distinct replays for Games and averages units over qualifying
commander observations. A count of 1.8 SBCs does not establish how often
two SBCs fired at the same target.

| Horner unit | Avg. count | Avg. cost | Nova unit | Avg. count | Avg. cost |
|---|---:|---:|---|---:|---:|
| Hellbat | 4.7 | 563 | Strike Goliath | 12.4 | 3,048 |
| Hellion | 3.9 | 469 | Elite Marine | 3.8 | 419 |
| Theia Raven | 2.8 | 304 | Hellbat Ranger | 1.3 | 365 |
| Strike Fighter | 2.7 | 567 | Nova | 1.0 | 200 |
| Reaper | 2.7 | 147 | Heavy Siege Tank | 0.9 | 286 |
| Sovereign Battlecruiser (SBC) | 1.8 | 1,760 | Raven Type-II | 0.9 | 430 |
| Assault Galleon, both rows | 1.3 + 0.7 | 554 + 317 | Raid Liberator | 0.8 | 404 |
| Widow Mine | 1.0 | 160 | Spec Ops Ghost | 0.7 | 231 |
| Deimos Viking, both forms | 0.8 + 0.7 | 292 + 266 | Marauder Commando | 0.3 | 53 |
| Asteria Wraith | 0.3 | 82 | Covert Banshee | 0.1 | 48 |
| | | | Holo Decoy | 0.1 | 83 |
| **Displayed total** | **23.3** | **5,481** | **Displayed total** | **22.3** | **5,567** |

- SBCs and Strike Fighters account for about 42% of Horner's investment.
  Strike Goliaths alone account for 54% on the Nova display. Start there.
- Deimos Vikings can be built landed to leave air space for SBCs. Preserve
  **Fighter** and **Assault** independently. The screenshot does not identify
  which count belongs to which form. Verify the Galleon variants by raw ID too.
- These are separate directional samples. Their filters and overlap are
  unknown. Never multiply their averages to estimate encounters or infer the
  effect of an upgrade on win rate.

### Weapons against Nova

The following are regression examples from the dev database. Assume full
base HP, base armor, no healing or temporary effects, and every hit landing
on the same unit. One volley means one weapon attack cycle. For Precision
Strike, count individual strikes. Bold values mark a new breakpoint.

| Horner weapon | Nova target | +0 | +1 | +2 | +3 |
|---|---|---:|---:|---:|---:|
| Mini Yamato | Heavy Siege Tank | 3 | **2** | 2 | 2 |
| Mini Yamato | Strike Goliath or Raid Liberator | 3 | 3 | **2** | 2 |
| Mini Yamato | Nova or Spec Ops Ghost | 2 | 2 | 2 | **1** |
| Deimos Viking · Assault | Elite Marine | 5 | **4** | 4 | 4 |
| Deimos Viking · Fighter † | Raid Liberator | 7 | **6** | 6 | **5** |
| Precision Strike ‡ | Marauder Commando | 3 | **2** | 2 | 2 |
| Precision Strike ‡ | Hellbat Ranger | 4 | **3** | 3 | 3 |
| Precision Strike ‡ | Heavy Siege Tank | 3 | 3 | **2** | 2 |
| Precision Strike ‡ | Strike Goliath | 3 | 3 | 3 | **2** |

**SBC example.** Overcharged Reactor (100 minerals in the dev data) enables
Mini Yamato. Keep it separate from the ATX Laser Battery. Mini Yamato deals
200 damage plus 20 per weapon level. Against a Strike Goliath with 450 HP
and 1 armor, two +1 shots deal 438, leaving 12 HP. Two +2 shots deal 478.
Even against +3 additional armor they deal 472. For this target alone,
weapons +3 buys no further reduction in Mini Yamato shots.

The 6 September 2025 Horner patch note lists weapon costs of 125 / 200 / 250
minerals, or 125 / 325 / 575 cumulatively. Verify the current costs before
displaying them. The case for the last 250 minerals depends partly on
Precision Strike and the presence of Nova or Ghosts.

† Confirm that tagged damage and per-level scaling are **totals** for each
applicable weapon. The working estimate for Fighter mode is two hits of
35 + 4 per level against armored targets. At +1 weapons, six volleys deal
468 against a base Raid Liberator but only 444 against +2 armor. The latter
requires seven volleys. Keep the estimate unranked until confirmed.

‡ Precision Strike is listed at 175 + 18 per level. At +3 versus a Goliath
with +3 armor, two strikes would deal exactly 450 after armor. Verify weapon
scaling, armor interaction and splash in-game before assigning priority.
Exclude Napalm Payload from the direct hit. The August 2022 patch note
removing structure bonus damage conflicts with stored structure bonus data.
This is a concrete reason to track review status.

### Armor against Nova

The Strike Goliath's ground Autocannon deals 27 + 3 per weapon level.
At **Nova weapons +1**, a hit falls from 30 to 29 with **Horner armor +1**.

| Horner target | HP | Enemy volleys at armor +0 | At armor +1 | HP left after the old lethal volley count |
|---|---:|---:|---:|---:|
| Hellbat | 235 | 8 | **9** | 3 |
| Hellion | 90 | 3 | **4** | 3 |
| Reaper on the ground | 60 | 2 | **3** | 2 |
| Widow Mine | 90 | 3 | **4** | 3 |

Together these units average 12.3 per final build. This is potential coverage
only. Reapers may be airborne and mines may be undetected. Against the
unupgraded Autocannon, only the Hellbat gains a volley from +1 armor.
Nine hits of 26 leave it with 1 HP. At Nova weapons +2, Horner armor +1
changes none of these four volley counts. The enemy level selector
materially changes the advice.

## Calculation and ranking

1. **Resolve the attack.** Use [unit and weapon data](../server/dsstats.db/UnitModels/DsUnit.cs)
   from `DsUnits`, `DsWeapons`, `BonusDamages`, `DsUpgrades` and `DsAbilities`.
   Match commander, raw unit variant, active weapon, target movement and
   attributes. Require compatible air/ground targeting. Separate alternate
   weapons and research prerequisites. A unit's starting form may change
   during combat, so label the assumed combat form.
2. **Apply the selected scenario.** Resolve the correct upgrade line for
   each unit, including Nova infantry versus vehicles/ships. For the pilot,
   model +1 armor per applicable level. Use the verified damage profile for
   the target's attributes. Deduct armor from each hit before multiplying
   by hits per volley. Round HP divided by volley damage up to a whole
   volley. Compare adjacent levels with all other assumptions fixed.
3. **Handle exceptions explicitly.** Require verified rules for minimum
   damage, rounding, armor bypass, shields, multiple bonuses and abilities.
   Exclude unsupported pairs from ranking. Avoid treating a missing weapon,
   unknown target mask or missing scaling as evidence an upgrade is useless.
   Preserve unchanged results in the detailed view.
4. **Separate special effects.** Start with direct damage. Later add
   independently verified scenarios for Theia Raven's Analyze Weakness
   (listed +3 damage), My Significant Other HP, WILD Missiles, healing,
   burns and temporary armor. Keep attack speed, range and crowd control
   outside volley counts. No automatic stacking of every possible effect.
5. **Measure exposure.** For each valid opposing player pair at the chosen
   snapshot, count a unit pair once when both units appear. Divide by all
   eligible opposing player pairs with usable snapshots. Show numerator,
   denominator and distinct replay count. This measures co-presence, not
   observed combat. Separate potential prerequisites from observed research.
6. **Assign priority.** Use relative change in volley count from the prior
   level, with the favorable direction determined by Weapons or Armor.
   A change from 3 to 2 saves 33%, while 27 to 26 saves 3.7%. Rank within
   each upgrade by exposure × relative change. Use combined mineral share
   as a tie-breaker. Do not sum overlapping unit pairs as independent gains.

Proposed initial badge rules, to calibrate against paired replays before
release. Apply the first matching rule. Keep thresholds configurable.

| Badge | Condition |
|---|---|
| ⚪ Needs review | Unverified mechanics, conflicting data or an outdated balance revision |
| ⚪ Limited data | Fewer than 10 distinct replays containing this pair, or no usable denominator |
| 🔴 High | At least 20% exposure and at least 25% relative improvement |
| 🟠 Medium | At least 10% exposure and at least 10% relative improvement |
| 🟡 Situational | Any other verified improvement with sufficient data |

Show the strongest eligible pair on the upgrade summary and explain why it
qualified. Hide unchanged rows from highlights. Avoid implying that a lower
priority means an upgrade has no value for an individual build.

## Keeping recommendations current

Treat **a player's researched upgrades** and **a Direct Strike balance patch**
as separate inputs. Changing the first recalculates a scenario. Changing
the second can invalidate the rules themselves.

- Publish an immutable balance revision with effective dates where known,
  source references, review date and the unit, weapon, ability, upgrade and
  cost values used. Track calculation-rule revisions separately. The current
  unit tables alone cannot reproduce a historical patch.
- Use [patch notes](../server/dsstats.db/PatchNote.cs) as review signals.
  Flag affected commanders, shared upgrades and opponents when notes change.
  Compare the underlying combat data as well, so silent edits trigger
  review. A publication timestamp alone cannot establish when a patch took
  effect. Never turn prose directly into a combat rule.
- On a suspected change, mark affected results **Needs review** and remove
  their priority immediately. If the scope is uncertain, flag the wider
  matchup. Review the source, validate examples in-game, compare old and new
  breakpoint tables, then publish the updated revision. Keep a rollback path.
- Default to current verified rules. Label the replay period separately.
  For mixed or historical periods, show historical results only where
  revisions can be matched reliably. Otherwise label the calculation
  **Current balance applied to historical builds** and avoid historical
  priority claims. Never silently combine incompatible revisions.
- Include balance, rule and review revisions in cache keys. Invalidate
  affected results on review or publication, including dependent life/cost
  and composition caches. Existing Builds and life/cost caches last 24 hours.
  A stale entry must not keep an obsolete High badge visible.

## Implementation sequence

### 1. Validate data and isolate the calculation

- [x] Reproduce the pilot tables with fixed inputs. Check disputed weapon
      profiles and upgrades against the game catalog. Record unresolved cases.
      Keep Precision Strike and Assault Viking unranked pending controlled
      combat tests, as described in the [review](upgrade-breakpoints-review.md).
- [x] Define shared request/result DTOs and a deterministic calculator
      independent of EF and Blazor. Return per-level values, prerequisites,
      evidence status, assumptions, revision and reasons for exclusions.
- [x] Decide where to persist balance revisions and validation records.
      If schema changes are needed, cover MySQL, PostgreSQL and SQLite.

### 2. Build the paired sample and API

- [x] Extend [IBuildsService](../common/dsstats.shared/Interfaces/IBuildsService.cs)
      and both implementations in `dsstats.dbServices` and `dsstats.apiServices`.
      Add a proposed `POST api10/Builds/upgrade-breakpoints` action in
      [BuildsController](../server/dsstats.api/Controllers/BuildsController.cs).
      Load results on demand, independently of average upgrade timings.
- [x] Reuse the Builds time, commander, player, rating, leaver and snapshot
      filters. Check rating boundaries and rating-type joins against the
      composition and timing queries before relying on their denominators.
      Apply player filters to the selected side. Pair by replay and opposing
      [game positions](../common/dsstats.shared/ReplayV2Dto.cs) (1↔4, 2↔5,
      3↔6), verify the opponent, and exclude missing or ambiguous snapshots.
- [x] Preserve raw IDs through aggregation. [Name normalization](../server/dsstats.dbServices/Builds/BuildsService.Units.cs)
      currently maps different forms to the same display name. Resolve
      variant-specific weapons before grouping for display. Fetch both
      rosters and their profiles in batches with async queries and cancellation.
- [x] Cache the filtered composition separately from the small scenario
      calculation. Key results by normalized filters, scenario and revisions.
      Confirm identical results through the DB service and HTTP proxy.

### 3. Add the Builds view and release checks

- [x] Add a shared Blazor component in
      [BuildsComponent](../common/dsstats.weblib/Builds/BuildsComponent.razor).
      Include the color legend, accessible expansions, loading and empty
      states. Cancel obsolete requests when filters change.
- [x] Use MSTest for every pilot row, exact lethal damage, one HP remaining,
      per-hit armor, fixed weapons, invalid targets, alternate forms and
      upgrades that change damage without changing volleys.
- [x] Use SQLite in-memory tests for duplicate commanders, reversed sides,
      multiple pairs in one replay, different snapshots, missing data,
      sample thresholds and variant identity. Test a balance change and a
      review flag with warm caches. Neither may return the old priority.
- [x] Check the UI at narrow widths, with keyboard navigation and without
      color. Confirm a player can explain the SBC +2 and conditional armor +1
      recommendations from the displayed evidence alone.
- [x] Pilot Horner vs Nova first. Expand to other matchups only as their
      mechanics gain verified coverage. Keep the rest of Builds usable when
      no reliable recommendations exist.
