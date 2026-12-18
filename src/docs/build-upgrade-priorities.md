# Upgrade Impact in Builds

Choose a commander or standard race and a specific opponent. Upgrade Impact appears below Build Composition. The standalone [unit comparison](../common/dsstats.weblib/UpgradeImpact/UpgradeComparison.razor) and the older Horner vs Nova API remain available. The Builds page uses `POST api10/Builds/upgrade-impact/priorities` for both views.

## Reading the estimates

**General** uses the matchup, rating type and period. It excludes leavers and includes all players and ratings. Each eligible opposing pair at 5, 10, 15 minutes and the final spawn is one observation. Longer games can contribute more observations.

**Composition** uses all Builds filters. Pair players by opposing slots within the same replay and require both spawns at the selected breakpoint. Apply rating and player filters to the selected side. The paired sample can be smaller than the sample for Build Composition.

Average each army’s unit counts over those pairs, keeping fractional counts. Reuse the observed combinations of both players’ upgrades and their frequencies. A manual selection replaces just that level across observations. Reset returns to the observed distribution.

Builds ranks and offers settings only for **weapon, armor and shield levels**. Recorded unit research still affects the underlying combat profiles. The standalone calculator retains the full research controls.

**Breakpoint frequency** is Effective divided by Eligible. Hover over the heading for the definition or over a percentage for the underlying counts. **Eligible** means the player can still research the next level. **Relevant** counts eligible snapshots with affected units. **Effective** counts relevant snapshots where the purchase changes the volleys to kill for at least one supported pair in either direction. A snapshot counts once even if several pairs change.

General checks the actual units in each snapshot. Composition uses the same average armies for every observed combination of upgrade levels, so its relevant and eligible counts often match.

## Reading the matchup details

Open an upgrade to see the impact of each level and the four unit pairs that contribute the most percentage points (pp) to the family average. **Other matchups** combines the remaining pairs. Select a level to see the contributions to that step alone. **All levels** restores the family average. The displayed values are rounded independently.

Expand a pair for its individual breakpoints, opposing upgrade levels, sample counts and calculator links. For instance, Ground Armor 0 → +1 can make a Marine need 5 → 6 volleys against a Zergling at weapons +1 or 6 → 7 at weapons +0. Both belong to one Marine → Zergling row. A volley is one attack, even for weapons that fire several projectiles. Defensive upgrades show the enemy firing at the selected side.

Both views require the units to appear in opposing armies at the same time in the same replay. Their presence does not prove they fought each other. General uses recorded upgrade combinations. Composition counts each observed pair within its recorded combination, then applies the selected overrides. The headline estimate still uses average armies, which can include a pairing that never occurred.

For example, an Adept with Ground Weapons 0 → +1 takes 3 → 2 volleys to kill a Marine with base armor, no Combat Shield and inactive Stim. With Combat Shield, it takes 3 volleys either way. Suppose the change occurred in 150 of 200 comparable snapshots containing both units, out of 1,000 eligible for this step.

- **Frequency** is 75% (150/200). The 50 comparable snapshots with no change count toward the denominator.
- **Overall** is 15% (150/1,000). Expand the pair to see both fractions and the conditions behind the change.

Count a unit pair once per snapshot regardless of army size. Show frequencies for each volley change at a given set of weapon, armor and shield levels. Combine the sample counts when several research settings produce that change. Several pairs can benefit together, so their frequencies can overlap. Missing or unsupported comparisons are omitted.

The heading opens the calculator for the selected matchup with saved research settings. **View in calculator** opens the most common settings for that breakpoint temporarily and checks both volley counts against current balance. An invalid or outdated condition falls back to the matchup with an explanation.

## Scoring

For each attacker, include each supported target once. Its destruction rate against that target is the target's individual mineral cost divided by the product of volleys to kill and seconds per volley. The interval after the last volley matters for continuous fire. Weight targets by count within the attacker's valid target pool, multiply by attacker count and sum across attackers.

Calculate the outgoing and incoming rates before and after the next purchase. The percentage is `100 × ((outgoingAfter / outgoingBefore) × (incomingBefore / incomingAfter) − 1)`. For example, increasing incoming volleys from 15 to 18 gives a 20% gain with outgoing fire fixed. This is a theoretical exchange rate. It does not predict win rate, unit positioning, ability uptime or upgrade payback.

Average gains over eligible observations. A maxed family contributes no sample. A purchase with no relevant units in one otherwise eligible army contributes zero, so rare units cannot dominate the ranking. Omit lines that never affect any unit in the sample. Show a dash for levels with no eligible observations. The family average weights each level by its sample count.

### Contribution to impact

Each pair contributes its change in destruction rate, including attacker count and target weights. For an attack upgrade, multiply the pair’s rate increase by 100 and divide by the entire outgoing rate before the upgrade. For a defensive upgrade, multiply the pair’s incoming rate reduction by 100 and divide by the entire incoming rate after the upgrade. A frequent change against a rare target can have little impact.

Sum contributions before dividing by all eligible snapshots for the family or level. Composition uses the same average armies and upgrade state weights as its headline score. Only show contributions for pairs present in that state’s replay sample. **Other modeled effects** covers impact that cannot be assigned to an observed pair with known conditions.

[Replay mappings](../server/dsstats.dbServices/Builds/PriorityRoster.cs) connect recorded purchases to upgrade families and the [research catalog](upgrade-impact-research.md). Use the highest mapped level by the breakpoint. With a recorded upgrade history, an absent mapped purchase starts at base. A missing history or unlinked purchase is unknown. Unmapped research effects are omitted. Zeratul artifact levels have no verified historical mapping.

The [scorer](../server/dsstats.dbServices/Builds/PriorityScoring.cs) uses current balance for all periods. Exact Viking forms take precedence. When several direct weapons fit, prefer a research unlock, then siege mode, then the first supported weapon by ID. The panel flags assumptions and omissions. A missing rate on either side makes the ratio unavailable.

## Refresh and deployment

Apply the provider's `UpgradeImpactDaily` EF migration before deploying the API. It creates `UpgradeImpactDays` and `UpgradeImpactTotals`. In production, [TimedHostedService](../server/dsstats.api/Services/TimedHostedService.cs) starts the refresh after the 03:30 UTC arcade job successfully publishes ratings. It skips the refresh if the job fails, is skipped, or a previous refresh is still running. A long backfill can continue alongside hourly work.

The refresh aggregates by UTC game day, matchup and rating type, storing sums and sample counts so period averages remain weighted. Checkpoints use non-leaver rating counts and the sum of their IDs. New or late ratings trigger a rebuild of the affected game day. Each day is saved atomically, newest first.

Scoring revision 4 adds summed pair contributions alongside counts and grouped conditions in the existing `Scores` JSON. Rebuild historical days through the normal refresh. Include days with zero changes when merging comparable counts. Calculate percentages and mean contributions after merging. Roster indices and research masks are valid only within one balance revision.

The API caches efficiency tables by balance revision and paired distribution samples for three hours. It checks roster data every 15 minutes and at daily refresh. Changes to unit data or available research invalidate the revision. Bump `Rules` in [GetBalance](../server/dsstats.dbServices/Builds/BuildsService.Priorities.cs) after changes to mappings or calculation logic. An in-place replay correction that leaves the rating signature unchanged requires invalidating the affected day's revision.

Before the first refresh, during a balance rebuild or in development without the scheduled refresh, the API can compute General directly for the requested matchup. It caches that fallback for 15 minutes. An initial request over a long history can therefore cost more than a request against published totals.
