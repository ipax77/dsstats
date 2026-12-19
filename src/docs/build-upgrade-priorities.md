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

## General query periods

The six periods of up to a year use the existing Builds date boundaries and score replay snapshots on demand. These include both 90-day periods, both 12-month periods, This Year and Last Year. The API caches each result for 15 minutes. A different matchup direction, rating type, date range or balance revision gets its own result.

**All Time** merges stored scores for completed UTC calendar months with a live query for the current month. Each month starts at midnight UTC on the first day and ends just before the next month starts. At the start of January, for example, the live query includes December until the December totals are ready. Each snapshot counts once. Merge the sums, counts, pair contributions and volley conditions before calculating percentages.

All Time can fill up to 12 missing or outdated **completed** months from replays, in addition to the current month. It combines adjacent gaps and skips months that are ready. A completed month with no matching pairs contributes zero. If more than 12 months are missing, the panel shows a waiting or refresh message with a Retry button. The shorter periods, Composition and standalone calculator stay available.

The API caches combat tables by balance revision and keeps paired composition samples for three hours. It checks roster data every 15 minutes and during a refresh. Bump `Rules` in [LoadBalance](../server/dsstats.dbServices/Builds/BuildsService.Priorities.cs) after changes to mappings or calculation logic. Scores use roster indices and research masks that are valid only for the same balance revision.

## Deployment and first calculation

1. Stop the old API and apply the matching [server migration bundle](../../DEPLOY.md#ef-migration-and-downgrade-policy). The `UpgradeImpactMonthly` migration drops `UpgradeImpactTotals` and `UpgradeImpactDays` immediately. It creates `UpgradeImpactMonths`, `UpgradeImpactMonthlyTotals` and `UpgradeImpactActivations`. Replay and rating data stay intact. A downgrade recreates empty daily tables. Recover their contents from a backup or run the old daily job again.
2. Start the new API and web release. Verify a recent General matchup. On a database with years of history, All Time will be waiting for activation. Neither startup nor the nightly job starts the first rebuild.
3. After ratings are available, send the authenticated POST below once. Use the existing admin key in the `Authorization` header. The example expects an HTTPS server origin in `DSSTATS_ORIGIN` and the key in `DSSTATS_ADMIN_AUTH`.

```powershell
Invoke-RestMethod -Method Post `
    -Uri "$env:DSSTATS_ORIGIN/api10/Admin/trigger-upgrade-impact" `
    -Headers @{ Authorization = $env:DSSTATS_ADMIN_AUTH }
```

A successful response with `started = true` confirms that the job was accepted. Check API logs for completion and errors. The route uses the existing admin rate limit. An overlapping start returns HTTP 409. The trigger can be repeated to retry unfinished or changed months. It skips months that are already current.

## Nightly updates and recovery

The first manual start persists activation before the calculation begins. After a successful 03:30 UTC ratings job, [TimedHostedService](../server/dsstats.api/Services/TimedHostedService.cs) requests another refresh. A skipped or failed ratings job leaves the monthly results alone. A running refresh can continue alongside hourly work. Run the scheduler on a single API instance because the job lock is local to that process.

[The refresh](../server/dsstats.dbServices/Builds/BuildsService.PriorityRefresh.cs) compares ordered non-leaver replay IDs and rating types by UTC game month. A late upload, deletion or change to rating eligibility affects the month of the game. Renumbering rating rows alone leaves the scores valid. A balance or scoring revision change requires rebuilding history. The job starts with the most recent completed month and commits one month at a time, including empty months. On interruption, retry manually or wait for the next successful nightly ratings run.

Corrections to units or upgrades that retain the same eligible replay IDs need explicit invalidation. With the refresh idle, set `Revision` to NULL on the affected `UpgradeImpactMonths` row, then trigger a refresh. Avoid editing individual score payloads.

### Check the result on MySQL

The first query reports published checkpoints by revision. A month that has never been published has no row yet. Compare the range and counts with the expected history and the job's progress log. The second query reports MySQL's estimated allocation, including indexes.

```sql
SELECT Revision, COUNT(*) AS Months, MIN(Month) AS Oldest,
       MAX(Month) AS Newest, MAX(RefreshedUtc) AS LastUpdate
FROM UpgradeImpactMonths
GROUP BY Revision;

SELECT TABLE_NAME, ROUND((DATA_LENGTH + INDEX_LENGTH) / 1073741824, 3) AS GiB
FROM information_schema.TABLES
WHERE TABLE_SCHEMA = DATABASE()
  AND TABLE_NAME IN ('UpgradeImpactMonths', 'UpgradeImpactMonthlyTotals', 'UpgradeImpactActivations');
```

For validation, compare General against direct scoring over identical dates and rating types. Check paired snapshots, eligibility, rankings, pair contributions and volley details. Small floating-point differences can result from grouping sums by month. Verify that a repeat refresh with unchanged inputs publishes zero months and an isolated correction publishes only the affected month.

### Local MySQL benchmark

On 19 December 2026, rebuilding 70 completed months from local replays (February 2021 through November 2026) took 19 min 38 s. The monthly totals table held 52,795 rows and used 4.55 GiB including indexes. This is about 85% below the 30.950 GiB reported for the production daily table. The databases differ in MySQL version and replay coverage, so verify production size after the first run. An unchanged refresh took 1.24 s. Invalidating and rebuilding November alone took 6.59 s.

These are individual service calls with balance data loaded. The first three columns of timings start with an empty result cache for the selected period. All Time includes live December results.

| Matchup | Last 90 days | Last 12 months | All Time | All Time cached |
| --- | ---: | ---: | ---: | ---: |
| Horner vs Nova | 96 ms | 1,083 ms | 486 ms | 4.69 ms |
| Raynor vs Kerrigan | 113 ms | 801 ms | 354 ms | 2.23 ms |
| Terran vs Protoss | 609 ms | 4,274 ms | 973 ms | 2.38 ms |

Across these matchups, direct and merged scores agreed within rounding error for 28,290 paired snapshots from 2026. With 12 completed months missing, All Time returned the same snapshot counts as with full coverage in 1.59–4.91 s. With 13 missing, it reported that activation was pending and returned no partial results.
