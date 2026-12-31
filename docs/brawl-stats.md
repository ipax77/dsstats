# Brawl stats implementation plan

**Status — proposal.** All tasks are open. Production coverage, development database contents and sample sizes are unverified. Thresholds below are starting points to validate with data.

Players should be able to answer two questions before starting a game.

1. **Which commanders perform best with this modifier or combination of modifiers?**
2. **For my commander, which Auras are worth picking, mixing or stacking?**

Use **average Brawl rating gain per player appearance** as the unit of strength throughout. Lobbies have no skill-based matchmaking. A win against a much weaker team earns less than an upset. The existing [rating calculation](../src/server/dsstats.ratings/RatingService.Calc.cs) already accounts for team expectations and player confidence and consistency. Show raw win rate, player rating and popularity as context only. A positive association can reflect player specialisation, teammates or the rest of the Brawl rules.

## Delivery sequence

| Phase | Deliverable | Ready when |
| --- | --- | --- |
| 0 | Development sample and coverage report | A repeatable local dataset exercises real modifier and Aura shapes, with rating provenance documented |
| 1A | Brawl history and modifier matrix | A player can rank commanders for a modifier and see who improves most |
| 1B | Commander and Aura matrix | A player can compare recorded choices at a fixed slot count and see how much evidence supports each result |
| 2A | Stacks, builds and uncertainty | A player can compare mixes and repeated picks, with support for each comparison visible |
| 2B | Current Brawl and manual selector | Exact combinations have a shareable page and sparse or ambiguous results have an honest fallback |
| 3 | Modifier, Aura and bonus analysis | Offline estimates survive checks across players and rotations |
| 4 | Predictions for unfamiliar combinations | Held-out Brawls show a repeatable improvement over simpler baselines |

Ship 1A and 1B independently. Both use the same observations and scoring rules. Start 2B once 1B works, then add builds when 2A is ready. Keep phases 3 and 4 optional. Observed results must remain useful without a model.

## Phase 0 — Get representative games into development

### 0.1 Measure what exists

- [ ] Check the local database first. Check an approved read-only production snapshot or replica next if local coverage is poor. Verify the [MySQL BrawlDetails migration](../src/server/dsstats.migrations.mysql/Migrations/20261221074112_BrawlDetails.cs) and confirm that the source rating job has actually published `RatingType.Brawl`. These are separate prerequisites.
- [ ] For a bounded UTC game-time window, report distinct six-player Brawl Commanders replays, replays with modifier rows, final Brawl ratings, preliminary ratings, missing Brawl ratings, and the intersection of known modifiers with final ratings and no leavers. Count games before joining to picks.
- [ ] Break coverage down by week, region, exact modifier combination and Aura slot count. Report complete, partial, missing, excess and unknown selections per player, unique players and the most prolific player's share. Check how often each modifier occurs with different companions.
- [ ] Record the window, snapshot date, source schema version and aggregate counts. Older replays may gain metadata through backfill. Sampling only recent imports would miss those games.

**Decision.** If the local data is adequate, use it. If production has metadata but no published Brawl ratings, use those games for catalog, pick and layout tests. Use deterministic synthetic rating fixtures for scoring tests until a rated snapshot is available. If desired, run the normal rating pipeline against a separate local copy with full relevant history. Label any ratings computed from a slice as synthetic. Never substitute `RatingType.All` or infer a delta from a win.

### 0.2 Sample and transfer

**Recommended target** — a separate local MySQL development schema such as `dsstats_brawl_dev`, using the normal migrations and a dedicated development connection profile. This preserves existing dev history, avoids conflicting replay and player IDs, and makes a refresh reversible. No new production endpoint is needed.

- [ ] Prefer a recent backup or replica. For a live source use a read-only account, a bounded consistent snapshot and a reviewed query plan. Avoid rating table publication during capture. Keep credentials, raw data and identity mappings outside the repository.
- [ ] Start with all metadata-bearing games in the last 90 days by `Gametime`, capped initially at 5,000 replays. If above the cap, sample deterministically by replay within weeks in proportion to volume. Keep whole rosters. Record selection rules, counts and seed. Expand the window for sparse coverage.
- [ ] Keep a separate edge-case set for rare combinations, duplicate slots, leavers, incomplete picks, missing metadata and preliminary ratings. Use synthetic cases where necessary. Keep deliberately oversampled cases out of prevalence and ranking checks.
- [ ] Export a minimal relational snapshot in bounded batches using a fixed set of replay IDs. Use one consistent mapping per entity throughout the export. Preserve repeated appearances of the same player across games.

| Source | Fields and relationships to preserve |
| --- | --- |
| `Players` | One synthetic player per distinct source player, with a unique synthetic ToonId tuple and alias |
| `Replays` | Local replay key, game time, mode, player count, TE, region, version/build, duration, winner and unique local replay hash |
| `ReplayPlayers` | Local replay and player keys, local appearance key, actual and selected commander, opponent, team, position, duration and result |
| `ReplayBrawlModifiers` | Replay key, ordinal, modifier ID and unknown name, including repeats |
| `ReplayPlayerAuras` | Appearance key, ordinal, Aura ID, unknown name and game loop |
| `ReplayRatings` | Brawl rows only, local rating and replay keys, leaver type, preliminary flag, average rating and expected win probability |
| `ReplayPlayerRatings` | Matching Brawl rating, appearance and player keys, rating type, rating before, delta, expected delta and games |

- [ ] Populate remaining required fields with valid local defaults. Replace names, clans, real ToonIds and identifying hashes before transfer. Omit file paths, replay files, playback, uploads, shares, unrelated account data and live player rating state. Treat even pseudonymised samples as private.
- [ ] Verify the destination host and schema before writing. Load parents before children with constraints enabled, in a fresh schema. Use the published rating tables, never `*_tmp`. Keep import, matching and rating jobs off the sample. Use the development API against this schema and point the web app at that API.
- [ ] Compare source and destination counts, slot and stack histograms, distinct players and sums of rating deltas by combination for the selected IDs. Verify six roster members per game, one matching rating per rated appearance, no orphan keys and intact ordinal sequences. Spot-check a repeated pick and a non-Aura game end to end.
- [ ] Refresh by validating a replacement schema and switching the development profile. Switch back to roll back. Retire private samples when no longer needed. Record the procedure and aggregate validation results alongside the future tooling.

If the regular dev database already contains the games and only lacks metadata, consider a smaller enrichment pass instead. Dry-run an exact replay hash and unique full-roster identity match, map players by ToonId, and follow [the existing merge rules](../src/server/dsstats.dbServices/ImportService.Brawl.cs). Skip and report conflicts. Preserve existing picks and ratings, verify an idempotent second pass and retain a restorable backup before modifying existing data. The isolated snapshot is preferable when rated games are missing.

**Exit check** — document which data is real, which is synthetic and which combinations are still missing. A developer can reproduce the sample without production writes. Automated tests remain independent of it.

## Shared rules for phases 1 and 2

### Define the observation once

- Follow [ReplayRules](../src/common/dsstats.shared/ReplayRules.cs). Include `GameMode.BrawlCommanders`, six players and either TE value. Use `ReplayPlayer.Race` for the actual commander. Keep unresolved Random, unknown and standard races out of commander rankings and report exclusions.
- Join replay to `ReplayRating` by replay ID and Brawl rating type. Join `ReplayPlayerRating` by **both** replay rating ID and replay player ID. Verify Brawl type and matching player. Exclude preliminary ratings and leaver games from rankings by default. Report their counts separately. Flag inconsistent or incomplete rating rosters.
- Each eligible appearance contributes its signed `RatingDelta` once per relevant cell. Avoid multiplying gains by joining all modifier rows to all pick rows. Group modifiers by replay and picks by appearance first. Preserve per-appearance weighting for the mean and count distinct replays separately for uncertainty.
- Derive the exact modifier key from sorted names with counts. Keep unknown names distinct. Preserve raw ordinals for diagnostics. A missing modifier list means unavailable metadata. Exclude it from both sides of any modifier comparison. A known list without Aura means zero Aura slots.
- Count literal Aura modifier occurrences to determine available slots. For strength comparisons require a positive slot count and a complete, recognised pick list for that player. Keep incomplete, excess and unknown picks in coverage diagnostics. Their games can still contribute to modifier stats.
- Apply date, region, rating and other selected common filters identically to both sides of a comparison. Use game time with an inclusive start and exclusive end. Preserve the unfiltered comparison population when selecting a target modifier or Aura.

### Scoring and sparse data

| Display | Calculation | Use |
| --- | --- | --- |
| Avg gain | Sum of Brawl rating deltas divided by eligible appearances | Observed performance in rating points per game |
| Difference | Target avg gain minus reference avg gain | How much better this commander performed in the selected context |
| Adjusted gain | Baseline + weight × (observed gain − baseline) | Rank commanders in a context |
| Adjusted difference | Weight × observed difference | Rank relative benefits with small samples discounted |
| Pick rate | Eligible appearances containing the choice divided by all eligible appearances in that context | Observed usage. Available alternatives are unknown |

- [ ] Start with `weight = n / (n + k)`. Use distinct target replays for absolute rankings and the smaller of the two distinct replay counts for differences as a conservative first approximation. Try `k = 100` for the pilot. Evaluate several values on later rotations before settling on a default. This is a ranking heuristic, not a confidence interval.
- [ ] For absolute strength use the commander's overall eligible Brawl mean in the same period and common filters as baseline. For relative strength shrink towards zero. Show raw values alongside adjusted values. Never add win rate, player rating or pick rate to the score.
- [ ] Initially leave cells with fewer than 10 distinct replays or 3 distinct players unranked. Require support on both sides for differences. Label 10–49 replays as very sparse and 50–199 as preliminary. Treat these as sample labels only. Show player concentration even for large samples.
- [ ] Distinguish no data, insufficient support, no comparable alternative and measured zero. Allow counts and descriptive values in sparse details. Withhold recommendations when all choices are sparse. Sort by unrounded adjusted values, then replay count and name for stable ties.
- [ ] Return appearances, wins, distinct replays and players, average pre-game rating, average gain, comparison counts, baseline, adjusted value and support status. Include the denominator of every percentage. Keep individual identities out of aggregate responses.

**Scoring fixture.** A commander averages +2 overall and +8 across 50 distinct target replays. With the pilot weight of 1/3, adjusted gain is +4. If games without the modifier average +1 across 150 replays, the observed difference is +7 and the adjusted difference is +2.33. These two rankings answer different questions.

### Shared implementation path

- [ ] Add a new `StatsType.Brawl` without renumbering existing values, a Brawl options object on [StatsRequest](../src/common/dsstats.shared/StatsRequest.cs) and a typed `BrawlStatsResponse : IStatsResponse`. Define views for history, modifiers, Auras, stacks, builds and current combinations as they ship. Accept commander, modifier counts, Aura, slot count, region and existing common filters. Distinguish “contains” from “exact combination”.
- [ ] Validate bounded dates, known views, counts, combinations and rating type server-side. Reject incompatible filters and unsupported comparison modes. Keep the public view global. Leave `api10/Stats/user` unsupported for Brawl until a personal view is specified. Implement the provider's required user method with an explicit unsupported result or exception and test the controller boundary.
- [ ] Add `BrawlStatsProvider : StatsProviderBase<BrawlStatsResponse>` in [dbServices/Stats](../src/server/dsstats.dbServices/Stats/). Separate observation queries, scoring and view aggregation. Register through [AddStats](../src/server/dsstats.dbServices/Stats/StatsServiceExtensions.cs) and add typed dispatch to [StatsController](../src/server/dsstats.api/Controllers/StatsController.cs).
- [ ] Exercise both [database dispatch](../src/server/dsstats.dbServices/Stats/StatsService.cs) and the [HTTP proxy](../src/server/dsstats.apiServices/StatsService.cs) through `IStatsService.GetStatsAsync<T>` and `POST api10/Stats`. The current generic proxy already serialises the request and response. Mirror any new interface operations in both services.
- [ ] Use cancellable, no-tracking projections with bounded batches. Aggregate in SQL where practical. Check MySQL query plans against existing indexes before proposing migrations. Test that increasing replay count does not introduce per-replay queries.
- [ ] Extend the cache key with canonical Brawl options, resolved time range and scoring version. Equivalent permutations must share a key. Different counts and filters must never collide. Start with the existing three-hour historical TTL and a shorter current-view TTL. Expose data freshness and refresh after rating publication or metadata backfill, via invalidation or expiry.
- [ ] Add a dedicated `/brawl` page in `dsstats.web`, linked from navigation and Brawl-filtered Winrate. Put reusable tables, heatmaps and details in `dsstats.weblib/Stats`. Follow [WinratePage](../src/server/dsstats.web/Components/Pages/WinratePage.razor) for shareable query state. Keep database access in the API.
- [ ] Ship tabs as they become available. Final order is **Current Brawl**, **Modifiers**, **Auras**, **Aura Builds**. Use a zero-centred colour scale, signed values, accessible support labels, keyboard selection and a sortable table on narrow screens. Expose loading, error, empty and stale states. Cancel superseded filter requests.

## Phase 1A — History and commander strength by modifier

- [ ] Start with a coverage summary and history of exact combinations, showing first and last observed dates, distinct games, share of known games, available slots, rated coverage and player counts. A combination can recur after a gap. Keep separate observed runs when displaying history.
- [ ] Build a commander × modifier heatmap. Default to adjusted gain. Selecting a column ranks commanders. Selecting a row shows that commander's best and worst contexts. Include an overall baseline column.
- [ ] Offer **Strongest with** and **Improves most**. The second compares the same commander with the modifier present versus absent in known Brawls. Count repeated modifiers once for presence and expose multiplicity as a filter.
- [ ] Show frequent companion modifiers and the number of distinct combinations behind each cell. Label this as an observed association. When two modifiers always occur together their individual effects cannot be separated.
- [ ] Open a detail table with both sample sizes, gain, difference, adjusted score, player concentration, wins and links to matching replay examples. Use a bounded, paged detail request with the same eligibility rules. Avoid returning all replay IDs in the matrix.

**Exit check** — a replay with Aura ×4, Synergy and Bastion contributes once to each presence column per eligible appearance and once to history. An older replay without metadata cannot enter the “without Bastion” group. A commander can lead on adjusted gain while another leads on improvement.

## Phase 1B — Best Auras for each commander

- [ ] Show a commander × Aura matrix, with a commander detail table sorted by adjusted difference. Default to one-slot games when available. Otherwise open the most represented positive slot count and display that selection prominently. Never silently pool slot counts.
- [ ] For one slot compare each Aura with all other recorded choices for that commander. For multiple slots compare builds containing at least one copy with builds containing none. Use complete selections on both sides. A multi-slot presence rate can sum to more than 100% across Auras.
- [ ] Compare within the same commander, slot count and exact companion modifier combination. For a pooled view compute differences only where both groups occur, then average the within-combination differences weighted by the smaller appearance count in each pair. Show matched coverage, excluded contexts and both sample counts. Use the same weights for displayed matched means. Keep the unadjusted overall mean separately labelled.
- [ ] If no context overlaps, show descriptive usage and gain only. When the matched contexts vary across choices, let players select a single combination for a direct comparison. Explain that opponents, teammates, player preferences and offered alternatives remain uncontrolled.
- [ ] Reuse [AuraEffects](../src/common/dsstats.shared/Brawl.cs) for bonus descriptions and [ReplayBrawl](../src/common/dsstats.weblib/Replays/ReplayBrawl.razor) for pick timing and order on drill-down. Include a selected commander's most popular choices alongside the strongest supported ones.

**Exit check** — Ice, Force, Water, Ice in a four-slot game contributes one Ice presence, two Ice stacks and one complete build. A three-pick record in the same game contributes to neither side of the Aura comparison. Test a case where pooling across companion modifiers reverses the within-combination ranking.

## Phase 2A — Stacking, builds and uncertainty

- [ ] For a selected commander, Aura and slot count, plot gain for zero through all available stacks. Show differences from the previous stack using comparable contexts. Each additional stack replaces another pick. Show what the remaining slots contained.
- [ ] Group complete builds by sorted Aura names and counts. Keep timing and original order for replay inspection. At four slots, 11 known Auras allow 1,001 unordered combinations with repetition. Show popular builds even when strength rankings are unavailable. Paginate the long tail.
- [ ] Compare builds within commander and exact Brawl combination. Use the commander mean in that combination as the build baseline. Display total bonuses, usage, distinct replays, players, gain, adjusted gain and replay examples.
- [ ] Estimate 95% intervals for raw gains and differences by resampling whole replays and recomputing the full comparison. Keep all appearances from a sampled replay together. Use a fixed test seed, cache expensive estimates and suppress intervals when too many resamples lack a comparison group. Check sensitivity to repeat players separately.
- [ ] Compare appearance-weighted results with equally weighted player means and results after removing the most frequent player. Flag unstable rankings. Avoid declaring one choice superior when uncertainty remains large.
- [ ] Inspect first and last pick times and completion rates. Compare early selections with later selections as a sensitivity check. Later decisions may respond to a losing game. Avoid ranking by selection order until the timing evidence supports it.

**Exit check** — permutations share one build, identical picks retain multiplicity, stack buckets partition eligible appearances and build shares sum to 100% before rounding. Replay-level uncertainty tests include mirrors, teammates sharing a commander and one high-volume player.

## Phase 2B — Current Brawl and manual combinations

- [ ] Detect recent combinations from distinct metadata-bearing games by game time, independently of rating publication. Ignore old games newly backfilled. Start by testing a rolling 24-hour window per region, at least 10 games and a leading combination accounting for at least 80% of known games. Tune against observed transitions and sparse regions.
- [ ] Show the region, window, last game time, coverage and competing combinations. If evidence is stale, split or too sparse, show “Current Brawl uncertain” and offer recent choices. Check regional agreement before showing a global default.
- [ ] Provide a manual selector with repeated modifiers and a shareable exact key. Distinguish the latest observed run from all historical games with the same combination. Show which period supplied the rankings.
- [ ] Rank commanders using exact-match adjusted gain. For a selected commander show supported Aura and build choices from the same combination. If the combination has no Aura slots, hide those sections. If evidence is insufficient, link to individual modifier and same-slot Aura results with their broader scope clearly labelled.
- [ ] Poll or cache detection separately from historical results. Try a 15-minute detection TTL. Keep the rated sample size and timestamp visible when games arrive faster than final ratings.

**Exit check** — test a rotation change, delayed uploads, a regional split, no recent games, recent games with no final ratings, a never-seen combination and an exact historical repeat. None should silently fall back to an unrelated ranking.

## Phase 3 — Offline analysis of individual effects

- [ ] Freeze a reproducible dataset and split chronologically by observed Brawl runs. Track the balance version or patch window where available. Measure modifier co-occurrence, sample concentration and which effects can be distinguished.
- [ ] Fit a regularised model of player rating delta. Start with commander baselines and commander-by-modifier terms including multiplicity. Add Aura counts within slot count, diminishing returns and only well-supported pair interactions. Use contrasts or a reference choice for fixed-slot comparisons.
- [ ] Compare against a model using summed [Aura bonuses](../src/common/dsstats.shared/Brawl.cs). Group inseparable attributes such as range and movement where their proportions are fixed. Avoid fitting both full Aura counts and their derived bonuses as independent evidence.
- [ ] Check players who use different choices on the same commander, account for player specialisation and repeat the analysis excluding dominant players. Check sensitivity to patch, rating experience, late picks and upload coverage. Use only information available at decision time for prospective recommendations.
- [ ] Produce a research report with supported effects, indistinguishable modifiers, sample requirements and failures on held-out rotations. Keep exploratory findings separate from public rankings.

**Exit check** — repeatable evaluation with documented data and model versions. Unidentifiable effects stay grouped or unpublished. A failed model leaves phases 1 and 2 intact.

## Phase 4 — Predictions for new combinations

- [ ] Simulate the start of past Brawls using only information available before each start. Hold out entire combinations across all occurrences for the unseen-combination test. Evaluate returning combinations separately.
- [ ] Compare predictions with commander-only baselines, simple historical modifier averages and exact-history estimates where available. Measure error in average gain, ranking quality and how often the recommended commanders perform well. Report performance across rotations as well as by game volume.
- [ ] Agree on release criteria before evaluating the final holdout. Require consistent gains over the simpler baselines across multiple rotations, useful uncertainty estimates and a way to abstain for unknown modifiers or unsupported choices.
- [ ] If validated, display **Estimated** and **Observed** results separately with model version, training cutoff, sample size and uncertainty. Keep an independent switch to disable predictions. Recheck after balance changes and retain the observed-only fallback.

**Exit check** — a held-out combination can be scored without seeing its results. Disabling estimates leaves all observed pages functional.

## Verification and release checklist

- [ ] Add MSTest cases with SQLite in memory for eligibility, filters, aggregation, comparisons and caching. Start from [SynergyStatsProvider tests](../src/tests/dsstats.tests/SynergyStatsProvider.Tests.cs). Seed different `All` and Brawl deltas for the same appearances to catch accidental joins. Include both TE values, wrong player counts, Brawl Standard, preliminary ratings, missing rows, leavers and unknown catalog names.
- [ ] Reuse the [parser fixtures](../src/tests/dsstats.parser.tests/BrawlTests.cs) for mixed and non-Aura games and [reimport tests](../src/tests/dsstats.tests/ImportServiceDuplicates.Tests.cs) for multiplicity. Add hand-calculated totals and check that metadata enrichment changes only the intended sample after cache refresh.
- [ ] Test request validation, typed API responses, HTTP round trips, cancellation, cache isolation and existing stats routes. Add rendered component tests following [ReplayBrawl tests](../src/tests/dsstats.tests/ReplayBrawl.Tests.cs). Exercise deep links, mobile layout, keyboard access and rapid filter changes.
- [ ] For each implementation phase run `dotnet build src/server/server.sln` and `dotnet test src/tests/dsstats.tests/dsstats.tests.sln`. During iteration use `--filter "FullyQualifiedName~Brawl"` on the test command.
- [ ] On local MySQL compare selected cells against independent aggregates. Record cold and cached latency, query count, rows examined, payload and memory for default and widest supported filters. Review the query plans before increasing limits. A small sample cannot establish production-scale performance.
- [ ] Release one view at a time. Monitor coverage, sparse cells, cache freshness, errors and latency. Verify the first rating publication and metadata backfill after release. Keep a way to disable an expensive view and its requests independently. No change to the rating algorithm or existing persisted IDs is planned.
