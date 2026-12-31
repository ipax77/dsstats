# Brawl stats implementation plan

**Status — Phases 0, 0.5, 1A, 1B, 2A and 2B completed on 31 December 2026.** The dashboards have been verified against local MySQL. Scoring, timing and detection thresholds are provisional.

Players should be able to answer two questions before starting a game.

1. **Which commanders perform best with this modifier or combination of modifiers?**
2. **For my commander, which Auras are worth picking, mixing or stacking?**

Use **average Brawl rating gain per player appearance** as the unit of strength throughout. Lobbies have no skill-based matchmaking. A win against a much weaker team earns less than an upset. The existing [rating calculation](../src/server/dsstats.ratings/RatingService.Calc.cs) already accounts for team expectations and player confidence and consistency. Show raw win rate, player rating and popularity as context only. A positive association can reflect player specialisation, teammates or the rest of the Brawl rules.

## Delivery sequence

| Phase | Deliverable | Ready when |
| --- | --- | --- |
| 0 | Development sample and coverage report | A repeatable local dataset exercises real modifier and Aura shapes, with rating provenance documented |
| 0.5 | Dynamic schedule fallback for 2025 and 2026 | Missing weekly modifiers can be inferred separately from decoded evidence |
| 1A | Brawl history and modifier matrix | A player can rank commanders for a modifier and see who improves most |
| 1B | Commander and Aura matrix | A player can compare recorded choices at a fixed slot count and see how much evidence supports each result |
| 2A | Stacks, builds and uncertainty | A player can compare mixes and repeated picks, with support for each comparison visible |
| 2B | Current Brawl and manual selector | Exact combinations have a shareable page and sparse or ambiguous results have an honest fallback |
| 3 | Modifier, Aura and bonus analysis | Offline estimates survive checks across players and rotations |
| 4 | Predictions for unfamiliar combinations | Held-out Brawls show a repeatable improvement over simpler baselines |

Ship 1A and 1B independently. Both use the same observations and scoring rules. Start 2B once 1B works, then add builds when 2A is ready. Keep phases 3 and 4 optional. Observed results must remain useful without a model.

## Phase 0 — Get representative games into development

Use the existing local `dsstats10` database. Its replay history and player identities provide the context for a full rating recalculation. Production supplies Brawl replay data. Development computes its own ratings. Keep the two environments separate by verifying the server identities as well as the database names.

### 0.1 Refill procedure

- [x] Check [BrawlDetails](../src/server/dsstats.migrations.mysql/Migrations/20261221074112_BrawlDetails.cs) and migration parity. Read production through an encrypted, read-only transaction. Fix the list of replay IDs from `ReplayBrawlModifiers` across all game dates. Backfills include older games.
- [x] Dry-run exact hash and alias checks, then compare nearby games with the same roster. Check players by ToonId, teams, positions, commanders, game times, seeds, winner and middle changes. Review alternate recordings and duplicates within the source before applying changes.
- [x] For existing games preserve local IDs and replay contents. Append missing modifiers and compatible pick suffixes following [the merge rules](../src/server/dsstats.dbServices/ImportService.Brawl.cs). Check that picks fit the local recording. Skip conflicts.
- [x] For missing games allocate local keys, resolve players by ToonId and units and upgrades by name. Carry over roster, spawns, upgrades, recording history, available playback, modifiers and ordered Aura picks. Set a fresh local import time so the combined replay job sees historical games. Keep credentials, raw data and identity mappings out of version control.
- [x] Apply the additions in a local transaction under the replay identity lock. Check the inserted replay and child counts before commit. Retain a private journal of added keys. Repeat the read-only comparison and check ordinal continuity and pick times.
- [x] Run [CreateRatings](../src/server/dsstats.ratings/RatingService.cs) over the complete development history. Verify both local connection strings before starting. Use the normal staging tables and atomic publication in the same schema. Keep MySQL redo logging enabled throughout. The development run used a temporary loader that left redo logging enabled and checked row counts before publication. The standard [CSV loader](../src/server/dsstats.ratings/RatingService.Csv.cs) now also leaves the instance's redo logging setting unchanged.
- [x] Verify final Brawl ratings, six matching player deltas per rated game, leaver exclusions, player count publication, staging cleanup and redo status. Report actual sample sizes for the first two views.

### 0.2 Refill record — 31 December 2026 UTC

Both databases were on `20261223020000_UnitBaseStatCorrections`. Production had 2,149 metadata-bearing games and 15,469 picks, with no Brawl ratings published. Development started with 141,922 Brawl Commanders games, including 109 with metadata and 2,289 picks.

| Source disposition | Games |
| --- | ---: |
| New games imported | 2,037 |
| Existing dev games enriched | 85 |
| Already covered in dev | 25 |
| Duplicate production recording with identical Aura picks | 1 |
| Conflict left unchanged | 1 |
| Total source games reviewed | 2,149 |

The conflict was a 300-second local recording of a game whose production recording lasted 1,075 seconds. A pick occurred at 818 seconds. Keep the local game unchanged unless a separate recording upgrade is reviewed. Repeating the comparison found no remaining safe inserts or enrichments.

The transaction created 51 players and added 38,206 spawns, 164,704 spawn unit rows, 181,609 upgrades and 1,980 playback records. Dev now has 143,959 Brawl Commanders games. Of these, 2,231 have metadata spanning 15 February 2020 through 31 December 2026, with 8,371 modifier rows, 96 distinct combinations and 17,052 picks. All picks had known Aura IDs, consecutive ordinals and valid game times.

Games with metadata span 137 calendar weeks. Region 1 accounts for 728 games and region 2 for 1,503. Before rating and leaver filters, 35 of the 96 combinations have fewer than ten games.

**Modifier catalog check** — 374 games included at least one modifier outside the current enum. Group `ModifierId = 0` by `UnknownName` to preserve `ExpandedArmaments` (322 games), `Overtime` (52) and `Shroud` (8). These counts overlap. Treat the three names as separate choices in filters and exact combinations.

### 0.3 Verified development baseline

The full calculation processed 9,819,619 combined records in 11.61 minutes. The staged CSV counts matched the loaded tables. Publication completed at 09:36 UTC with 503,520 player summaries, no leftover staging tables and redo logging enabled. Across all Brawl history the job published 121,893 final ratings and 731,358 matching player deltas for 62,336 players.

The table covers only games with Brawl metadata. Every eligible game received a final Brawl rating and each rated game had six matching player deltas. The last column counts player appearances with a resolved commander and a complete set of known picks in rated games without leavers.

| Aura slots | Games | Combinations | Rated | Rated without leavers | Usable Aura appearances |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 0 | 1,031 | 55 | 943 | 675 | — |
| 1 | 622 | 26 | 597 | 443 | 2,585 |
| 2 | 93 | 2 | 92 | 60 | 356 |
| 3 | 183 | 6 | 178 | 131 | 769 |
| 4 | 116 | 5 | 109 | 82 | 489 |
| 6 | 186 | 2 | 167 | 132 | 784 |
| **Total** | **2,231** | **96** | **2,086** | **1,523** | **4,983** |

- The 1,523 rated games without leavers span 74 combinations and 4,740 players. One player accounts for 896 of the 9,138 appearances (9.8%). Show concentration alongside sample sizes.
- The 848 games with Aura slots in that population yield 4,983 usable selections across 2,916 players, counting each complete build once. Exclusions were 93 missing selections, 10 partial builds and two unresolved commanders.
- Among 193 observed commander × Aura pairs in single-slot games, 116 meet the proposed minimum of ten distinct games and three players before matching companion modifiers or testing support for the alternatives. The largest cell has 52 games. Expect fewer rankable comparisons after matching.

**Remaining analysis** — check frequent companion modifiers and player concentration within individual cells before tuning thresholds. Keep automated tests independent of the private development data.

## Phase 0.5 — Resolve missing modifiers from the 2025 and 2026 schedules

The [shared resolver](../src/common/dsstats.shared/BrawlSchedule.cs) returns modifier names, their source and the number of Aura slots. Call it when reading Brawl Commanders games. Keep `ReplayDto.BrawlModifiers`, the parser, imports, metadata backfills, database rows and player picks unchanged. No migration or rating recalculation is needed.

### Resolution rules

1. **Decoded** — always take a nonempty recorded list in its original order, including repeated slots, unknown names and extras such as Superscan. Never fill gaps in a decoded list from the calendar.
2. **Scheduled** — if the list is absent or empty and `includeScheduled` is enabled, use the game start. Prefer the stored start, then a valid recording length via `ReplayTiming.HeaderStart`, then `ReplayTiming.LegacyStart`. Some old games have only an estimated start. Avoid using the replay end date directly for games crossing a reset.
3. **Unavailable** — leave missing data unresolved for unsupported modes, regions, years, absent timing or decoded-only requests. Exclude unresolved games from both sides of modifier comparisons.

Use the 53 rows from the supplied 2025 calendar, checked against the map's `WeeklyBrawlMutations` slot order. Week 1 begins on January 1. Week 2 starts on Friday, January 3 in 2025 and Friday, January 2 in 2026. Advance every seven days through week 53 and restart on January 1. These are calendar rotations, not ISO week numbers.

| Region | Assumed reset | Evidence and limitations |
| --- | --- | --- |
| EU (2) | Friday 00:00 UTC | Consistent with decoded samples in both years |
| NA (1) | Friday 08:00 UTC | Ten games on 25 December 2026 still had six Aura slots through 07:59 UTC. The 2025 validation sample covers EU only |

Use the same regional offset at the January boundary. Both UTC and regional start dates must be in 2025–2026. For example, NA at 07:59 UTC on 1 January 2026 is still in the last rotation of 2025. The offsets are provisional. The sample does not establish exact reset minutes or daylight-saving behaviour. Recheck boundary games when more decoded evidence arrives.

### Implemented surfaces and checks

- [x] [Replay details](../src/common/dsstats.weblib/Replays/ReplayBrawl.razor) labels scheduled modifiers and shows the available slots. It never infers selected Auras, bonuses or extra settings.
- [x] The global [Brawl Count view](../src/common/dsstats.weblib/Stats/CountComponent.razor) shows modifier coverage and games with Aura slots. **Include scheduled modifiers** defaults on and only changes that summary. The [provider](../src/server/dsstats.dbServices/Stats/CountStatsProvider.cs) returns separate decoded and scheduled totals in the same cached response. Each replay contributes once, including games with repeated slots. A game with only an All rating is unrated for Brawl.
- [x] Test both years, regions, cutoffs, missing data, repeated modifiers, decoded precedence, rendering and cache refresh after metadata enrichment. See [calendar tests](../src/tests/dsstats.tests/BrawlSchedule.Tests.cs) and [coverage tests](../src/tests/dsstats.tests/SynergyStatsProvider.Tests.cs).
- [x] Validate against local MySQL in read-only mode. The calendar matched all 361 decoded games in 2025 and all 1,423 in 2026 across the observed regions, including every rotation in 2026. Compare names with multiplicity and ignore the extra Superscan setting for this check only.

| Dev sample | Decoded | Additional scheduled | Combined |
| --- | ---: | ---: | ---: |
| Six-player games with modifiers, all dates | 2,212 | 26,241 | 28,453 |
| Of those, games with Aura slots | 1,191 | 13,599 | 14,790 |
| Final Brawl rating and no leavers | 1,523 | 18,502 | 20,025 |
| Usable Aura appearances | 4,983 | 0 | 4,983 |

The earlier estimate of 17,822 additional rated games without leavers excluded broad windows around resets. The implemented offsets include those windows and leave uncertainty near the boundaries. The validation checks agreement on available evidence and cannot establish the true modifiers of every missing game.

## SC2Arcade ratings integration before Phase 1B — 31 December 2026

The [nightly crawler](../src/server/sc2arcade.crawler/CrawlerService.cs) already requests these lobbies on both maps. Before this change the [converter](../src/server/sc2arcade.crawler/ArcadeReplayConverter.cs) dropped them and the local development database contained zero Arcade Brawls. Collection needs no additional API requests, S2GS files or schema change.

### How much rating history could this add?

Replayed the [saved v2 sample](../src/tools/sc2arcade.v2test/README.md) from 10 December 2026 00:00 through 15 December 09:40 UTC. The dry run passed `Weekly Brawl Cmdrs` through the same six-human, roster and winner checks as 3v3 Commanders. The final column uses the [combined replay procedure](../src/server/dsstats.migrations.mysql/Migrations/20250827151815_CombinedReplays.cs) duration measured from lobby close to match end.

| Region | Concluded lobbies | Importable | Over 300 seconds |
| --- | ---: | ---: | ---: |
| NA | 6,703 | 5,826 | 5,799 |
| EU | 5,868 | 4,996 | 4,975 |
| **Total** | **12,571** | **10,822** | **10,774** |

All 10,774 had distinct match hashes. A read-only development check found 90 with a possible upload counterpart using the same six ToonIds within 12 hours. One had two candidates. All 25 pairs with seeds on both sides agreed. Setting aside all 90, the [rating engine](../src/server/dsstats.ratings/RatingService.Calc.cs) processed 10,684 games for 8,010 players in memory under both `All` and `Brawl`. In 98 of 99 eligible local Brawl uploads ending in the sample window, at least one player had finished an earlier game in that set (450 of 594 appearances). This measures coverage in one window. Rating accuracy still needs validation, particularly because Arcade lacks reliable leaver information.

### Integration and rollout

- The live v2 converter maps `Weekly Brawl Cmdrs` to `GameMode.BrawlCommanders` and skips `Weekly Brawl` (Standard). Replaying the saved API pages through the updated converter confirmed the table above and left the other 18,663 accepted games unchanged. Before matching against uploads, the 10,774 eligible games updated both player rating types for 8,032 players in memory.
- Use [the v2 Brawl backfill](../src/tools/sc2arcade.backfill/README.md#seeded-brawl-commanders-v2) for older games. It requires a valid API seed and uses 13 December 2026 UTC as the starting date for the first collection. The seed requirement applies only to the backfill. Legacy v1 archives retain their original eligibility.
- [Seed matching and fallback](../src/server/dsstats.ratings/RatingService.Arcade.Selection.cs) require the same mode and region for Brawl Commanders. Direct Strike TE is a separate map with mostly private lobbies and supports only Standard and Commanders. Reject inconsistent TE-tagged Brawl uploads as Arcade matches regardless of lobby visibility.
- After deployment the [nightly job](../src/server/dsstats.api/Services/ArcadeJobService.cs) crawls from UTC midnight five days earlier, matches uploads and runs the [full rebuild](../src/server/dsstats.ratings/RatingService.cs). Older coverage requires a separate backfill.
- Across all modes the rebuild keeps the identity link for coverage counts. An upload takes precedence only if it appears in `CombinedReplays` within the rebuild window and has players on both the winning and losing sides. Otherwise the eligible Arcade result updates player ratings. Each rebuild rechecks existing links so a corrected upload can take precedence later. Arcade Brawls update both `All` and `Brawl` player ratings. Only `All` is stored per Arcade game, including for linked games that contribute through the upload.
- Keep [commander and Aura observations](../src/server/dsstats.dbServices/Stats/BrawlStatsProvider.cs) upload-only. The response gives SC2 race, teams and results. It lacks Direct Strike commander, modifiers and Aura picks. If showing separate Arcade volume by rotation, label modifiers **Scheduled** and use [BrawlSchedule](../src/common/dsstats.shared/BrawlSchedule.cs) for supported dates and regions only. Estimate game start from match end minus simulation duration where available, with lobby close as a fallback. Using lobby creation instead changed the inferred rotation for three games in this sample.

### Seeded v2 backfill on development — 31 December 2026

The development run covered lobby creation times from 13 December 00:00 through 31 December 11:09 UTC. Both regions reached the cutoff. The local archive stays outside version control. The import added 51,187 games and 677 new players to development `dsstats10`. A second read-only preview found all games present with no summary changes.

| Region | Pages | Seeded Brawls for import | Over 300 seconds before matching |
| --- | ---: | ---: | ---: |
| NA | 1,329 | 27,074 | 26,403 |
| EU | 1,672 | 24,113 | 23,605 |
| **Total** | **3,001** | **51,187** | **50,008** |

All 51,187 match hashes were distinct. Only 51,185 seeds were distinct, so keep using lobby keys for deduplication. Of the 50,008 games above the rating cutoff, 49,749 had no matching upload. The other 259 each had one match. Seeds agreed for 253 and six uploads lacked a seed. Among the 253 confirmed pairs, eight uploads lasted at most 300 seconds, two had no winner and seven failed both checks. Those 17 games use the Arcade result. The other 242 linked games count through their uploads.

The full development rebuild published at 17:07 UTC with MySQL redo logging enabled. It processed 9,869,627 records. Brawl ratings now cover **171,659 games** (121,893 uploads and 49,766 Arcade results) and **65,552 players** (up from 62,336). The Arcade results reached 12,713 players, including 3,216 with no rated Brawl upload. An independent tally of each player's games by source and wins matched every published Brawl rating. Across all modes, the `All` rating gained 65,890 games, including 16,124 previously linked Arcade results with ineligible uploads outside this backfill.

### S2GS follow-up — lobby commander coverage

[Sc2Depot](https://github.com/ipax77/Sc2Depot.NET) can read **explicit lobby selections** from Direct Strike summaries. For the 25 Brawl pairs with matching seeds and six matching ToonIds above, we downloaded the S2GS files from Blizzard's depot and verified each SHA-256 against its SC2Arcade match hash. We checked variant 7 and the seed in each file, resolved labels from the map's hash-verified English S2ML table, then compared by ToonId against `ReplayPlayer.Race`.

| Map | Games | Named pick | Select | Random |
| --- | ---: | ---: | ---: | ---: |
| NA 208271 v2.96 | 16 | 33 | 40 | 23 |
| EU 140436 v2.82 | 9 | 21 | 24 | 9 |
| **Total** | **25** | **54** | **64** | **32** |

All 54 named choices agreed with the replay across 44 players and 16 commanders. That covers **36% of appearances** in this small paired sample. No game had six named picks. For the remaining 96 appearances the lobby records `Select` or `Random`. The standard `m_game.gameSC2.m_commander` field was empty for all 150 players. We found no build orders or populated map-specific score statistics that revealed later choices. Even players who picked Raynor had all three SC2 race codes across the sample.

To reproduce with `GameSummaryParser.Parse`, join root 0's `m_definitionList` to `m_workingSet.m_instances` by namespace and ID. The Commander attribute was ID 3 in namespace 246347 (NA) or 172033 (EU). Use the player's original `m_scope` to read `m_data.slot[scope].m_index`, then resolve that entry in the definition's `m_table`. Validate the attribute and option labels against the map version. Codes `0005` and `0014` meant Select and Random respectively. Table indices are local to the definition, independent of the dsstats commander enum.

Keep S2GS fetching optional and separate from the rating import. A future study could compare explicit picks against replay results over more rotations and versions. Preserve lobby choice provenance, prefer replay evidence, and leave unresolved slots unknown. Mixing only preselected commanders into the matrix could bias comparisons. The current Arcade ratings table also stores only `All` deltas, and Arcade lacks the leaver evidence used by the dashboard.

## Shared rules for phases 1 and 2

### Define the observation once

- Follow [ReplayRules](../src/common/dsstats.shared/ReplayRules.cs). Include `GameMode.BrawlCommanders`, six players and either TE value. Use `ReplayPlayer.Race` for the actual commander. Keep unresolved Random, unknown and standard races out of commander rankings and report exclusions.
- Join replay to `ReplayRating` by replay ID and Brawl rating type. Join `ReplayPlayerRating` by **both** replay rating ID and replay player ID. Verify Brawl type and matching player. Exclude preliminary ratings and leaver games from rankings by default. Report their counts separately. Flag inconsistent or incomplete rating rosters.
- Each eligible appearance contributes its signed `RatingDelta` once per relevant cell. Avoid multiplying gains by joining all modifier rows to all pick rows. Group modifiers by replay and picks by appearance first. Preserve per-appearance weighting for the mean and count distinct replays separately for uncertainty.
- Resolve each game through Phase 0.5 before grouping. Derive the modifier key from sorted names with counts. Keep unknown names distinct and preserve raw ordinals for diagnostics. A resolved list without Aura means zero Aura slots. Only decoded games can contribute to player Aura analyses.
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

- [x] Start with `weight = n / (n + k)`. Use distinct target replays for absolute rankings and the smaller of the two distinct replay counts for differences as a conservative first approximation. Try `k = 100` for the pilot. Evaluate several values on later rotations before settling on a default. This is a ranking heuristic, not a confidence interval.
- [x] For absolute strength use the commander's overall eligible Brawl mean in the same period and common filters as baseline. For relative strength shrink towards zero. Show raw values alongside adjusted values. Never add win rate, player rating or pick rate to the score.
- [x] Initially leave cells with fewer than 10 distinct replays or 3 distinct players unranked. Require support on both sides for differences. Label 10–49 replays as very sparse and 50–199 as preliminary. Treat these as sample labels only. Show player concentration even for large samples.
- [x] Distinguish no data, insufficient support, no comparable alternative and measured zero. Allow counts and descriptive values in sparse details. Withhold recommendations when all choices are sparse. Sort by unrounded adjusted values, then replay count and name for stable ties.
- [x] Return appearances, wins, distinct replays and players, average pre-game rating, average gain, comparison counts, baseline, adjusted value and support status. Include the denominator of every percentage. Keep individual identities out of aggregate responses.

**Scoring fixture.** A commander averages +2 overall and +8 across 50 distinct target replays. With the pilot weight of 1/3, adjusted gain is +4. If games without the modifier average +1 across 150 replays, the observed difference is +7 and the adjusted difference is +2.33. These two rankings answer different questions.

### Shared implementation path

- [x] Add `StatsType.Brawl` without renumbering existing values, a Brawl options object on [StatsRequest](../src/common/dsstats.shared/StatsRequest.cs) and a typed [BrawlStatsResponse](../src/common/dsstats.shared/BrawlStats.cs). The matrix includes history. Examples take a commander and page. Both support modifier counts, exact combinations, region and common filters. Aura views also accept a fixed slot count and an optional exact combination.
- [x] Validate bounded dates, known views, counts, combinations and rating type server-side. Reject incompatible filters and unsupported comparison modes. Keep the public view global. Leave `api10/Stats/user` unsupported for Brawl until a personal view is specified. Implement the provider's required user method with an explicit unsupported result or exception and test the controller boundary.
- [x] Add `BrawlStatsProvider : StatsProviderBase<BrawlStatsResponse>` in [dbServices/Stats](../src/server/dsstats.dbServices/Stats/). Separate observation queries, scoring and view aggregation. Register through [AddStats](../src/server/dsstats.dbServices/Stats/StatsServiceExtensions.cs) and add typed dispatch to [StatsController](../src/server/dsstats.api/Controllers/StatsController.cs).
- [x] Exercise both [database dispatch](../src/server/dsstats.dbServices/Stats/StatsService.cs) and the [HTTP proxy](../src/server/dsstats.apiServices/StatsService.cs) through `IStatsService.GetStatsAsync<T>` and `POST api10/Stats`. The current generic proxy already serialises the request and response. Mirror any new interface operations in both services.
- [x] Use cancellable, no-tracking projections with bounded batches. Aggregate in SQL where practical. Check MySQL query plans against existing indexes before proposing migrations. Test that increasing replay count does not introduce per-replay queries.
- [x] Extend the cache key with canonical Brawl options, including the scheduled modifier flag for server-filtered rankings, resolved time range and scoring version. Equivalent permutations must share a key. Different counts and filters must never collide. Use the three-hour historical TTL. Use a separate 15-minute TTL for recent observations. Expose data freshness and refresh after rating publication or metadata backfill, via invalidation or expiry.
- [x] Add a dedicated `/brawl` page in `dsstats.web`, linked from navigation and Brawl-filtered Winrate. Put reusable tables, heatmaps and details in `dsstats.weblib/Stats`. Follow [WinratePage](../src/server/dsstats.web/Components/Pages/WinratePage.razor) for shareable query state. Keep database access in the API.
- [x] Ship tabs as they become available. Final order is **Current Brawl**, **Modifiers**, **Auras**, **Aura Builds**. Use a zero-centred colour scale, signed values, accessible support labels, keyboard selection and a sortable table on narrow screens. Expose loading, error, empty and stale states. Cancel superseded filter requests.

## Phase 1A — History and commander strength by modifier

- [x] Start with a coverage summary and history of exact combinations, showing first and last observed dates, distinct games, share of known games, available slots, rated coverage and player counts. A combination can recur after a gap. Keep separate observed runs when displaying history.
- [x] Build a commander × modifier heatmap. Default to adjusted gain. Selecting a column ranks commanders. Selecting a row shows that commander's best and worst contexts. Include an overall baseline column.
- [x] Offer **Strongest with** and **Improves most**. The second compares the same commander with the modifier present versus absent in known Brawls. Count repeated modifiers once for presence and expose multiplicity as a filter.
- [x] Select **Overall** from the metric buttons, heatmap header or **Rank by** menu (`/brawl?metric=overall`). Rank commanders by average gain across all eligible appearances under the current filters. Keep samples below 10 games or 3 players visible and unranked. Modifier columns retain their adjusted gains.
- [x] Show frequent companion modifiers and the number of distinct combinations behind each cell. Label this as an observed association. When two modifiers always occur together their individual effects cannot be separated.
- [x] Open a detail table with both sample sizes, gain, difference, adjusted score, player concentration, wins and links to matching replay examples. Use a bounded, paged detail request with the same eligibility rules. Avoid returning all replay IDs in the matrix.

**Exit check** — a replay with Aura ×4, Synergy and Bastion contributes once to each presence column per eligible appearance and once to history. An unresolved replay cannot enter the “without Bastion” group. Switching to decoded-only removes scheduled games from both groups. A commander can lead on adjusted gain while another leads on improvement.

### Phase 1A implementation and dev checks

Open `/brawl` from the navigation or Brawl Winrate. The [dashboard](../src/common/dsstats.weblib/Stats/BrawlDashboard.razor) defaults to all dates, both modifier sources, no leavers and the most frequent eligible modifier. The **Through** date is inclusive in the browser. The API receives the following midnight as its exclusive UTC end. A link such as `/brawl?mod=Aura&cmdr=Raynor&metric=difference&decoded=1&detail=1` restores the selection and comparison. History groups the same exact combination into separate runs after more than seven days without an observation. Concurrent variants can overlap. Selecting a run compares its exact combination across all runs in the filtered period.

The [provider](../src/server/dsstats.dbServices/Stats/BrawlStatsProvider.cs) uses a three-hour snapshot and caches up to 32 matrices per snapshot. [Aggregation](../src/server/dsstats.dbServices/Stats/BrawlAggregation.cs) groups appearances in memory. A minimum of four copies includes four or more and compares against zero copies. One to three copies stay in the overall baseline. Exact combinations compare against all other known combinations. History counts all observed players and final ratings, including leavers. Individual rating limits restrict eligible appearances. Examples use five distinct games per page, newest first.

**Local MySQL verification on 31 December 2026** used the existing dev refill. There were 140,287 six-player commander Brawls, 28,453 with known modifiers across 169 observed runs and 20,025 eligible games. Decoded-only left 1,523 eligible games. Independent SQL grouped slots before joining players. The following checks matched the API.

| Raynor sample | Appearances | Distinct games | Wins | Mean Brawl gain |
| --- | ---: | ---: | ---: | ---: |
| With Aura, both sources | 6,453 | 5,009 | 3,702 | +4.938 |
| Without Aura, both sources | 5,384 | 4,281 | 2,969 | +3.839 |
| At least four Aura slots, both sources | 1,885 | 1,401 | 1,111 | +5.970 |
| With Aura, decoded only | 499 | 380 | 300 | +6.954 |
| Without Aura, decoded only | 358 | 290 | 204 | +5.816 |

Raynor led **Strongest with** Aura at +4.93 adjusted gain. Abathur led **Improves most** at +3.80 adjusted difference. The exact decoded Aura ×4, Bountiful and Synergy combination had 54 eligible games. These results concern available slots. See Phase 1B for individual picks.

| All-time request | First response | Cached repeat | JSON bytes | API working set after first response |
| --- | ---: | ---: | ---: | ---: |
| Default, cold process | 6.10 s | 20 ms | 345,854 | 250 MiB |
| Include leavers, warm snapshot, 26,895 eligible | 871 ms | 19 ms | 347,322 | 262 MiB |

Local debug measurements include serialization. The API started at 140 MiB. EF logged 29 batches of up to 5,000 replays plus 17 appearance queries for batches with known modifiers. Further filters and example pages reused the snapshot. MySQL `EXPLAIN ANALYZE` read 99,797 replay index entries for the first 5,000 qualifying rows. The joins used existing replay, modifier and rating indexes. The dev account cannot read statement digests, so total rows examined across batches were unavailable. Recheck cold scan costs and memory at production volume.

[Phase 1A tests](../src/tests/dsstats.tests/BrawlStats.Tests.cs) cover scoring, eligibility, query counts, refresh after enrichment, paging, API validation, the HTTP proxy and a rendered deep link. The server built successfully and the full test suite passed with 1,184 passed and 20 skipped. Browser checks included keyboard selection, mobile sorting, history, decoded-only mode and opening matching replay details.

## Phase 1B — Best Auras for each commander

- [x] Show a commander × Aura matrix, with a commander detail table sorted by adjusted difference. Default to one-slot games when available. Otherwise open the most represented positive slot count and display that selection prominently. Never silently pool slot counts.
- [x] For one slot compare each Aura with all other recorded choices for that commander. For multiple slots compare builds containing at least one copy with builds containing none. Use complete selections on both sides. A multi-slot presence rate can sum to more than 100% across Auras.
- [x] Compare within the same commander, slot count and exact companion modifier combination. For a pooled view compute differences only where both groups occur, then average the within-combination differences weighted by the smaller appearance count in each pair. Show matched coverage, excluded contexts and both sample counts. Use the same weights for displayed matched means. Keep the unadjusted overall mean separately labelled.
- [x] If no context overlaps, show descriptive usage and gain only. When the matched contexts vary across choices, let players select a single combination for a direct comparison. Explain that opponents, teammates, player preferences and offered alternatives remain uncontrolled.
- [x] Reuse [AuraEffects](../src/common/dsstats.shared/Brawl.cs) for bonus descriptions and [ReplayBrawl](../src/common/dsstats.weblib/Replays/ReplayBrawl.razor) for pick timing and order on drill-down. Include a selected commander's most popular choices alongside the strongest supported ones.

**Exit check** — Ice, Force, Water, Ice in a four-slot game contributes one Ice presence, two Ice stacks and one complete build. A three-pick record in the same game contributes to neither side of the Aura comparison. Test a case where pooling across companion modifiers reverses the within-combination ranking.

### Phase 1B implementation and dev checks

Open **Auras** at `/brawl?view=auras`. [The dashboard](../src/common/dsstats.weblib/Stats/BrawlAuras.razor) starts with one slot if there are complete selections. Otherwise it chooses the slot count with the most complete appearances, preferring fewer slots on ties. An explicit selection stays fixed even when a filter leaves it empty. The dropdown counts cover all commanders. Select a commander to rank Auras, or open a cell such as `/brawl?view=auras&slots=1&cmdr=Raynor&aura=Ice&detail=1`. Select a matched or excluded combination to inspect it directly. Replay links cover all complete uses in the selection, including unmatched contexts.

The [aggregation](../src/server/dsstats.dbServices/Stats/BrawlAggregation.Auras.cs) groups complete recorded builds by commander and exact modifier key. A repeat adds copies but no extra appearances. Missing, partial, excess, unknown and nonconsecutive picks are reported separately. The displayed matched means use the smaller appearance count in each overlapping combination as a common weight. Shrinkage then uses the smaller distinct replay count across the two matched samples. Both sides need 10 games and 3 players to rank. The commander summary highlights the top adjusted difference only when both sides have at least 50 games. The heatmap saturates at ±4 points. The underlying scores remain unrounded for sorting.

**Local MySQL verification on 31 December 2026** found 848 eligible games and 4,983 complete selections across the five positive slot counts, matching the Phase 0 totals. Independent read-only SQL grouped modifier and pick rows separately and matched the following Raynor comparisons for Ice.

| Slots | Complete selections | Ice appearances | Copies | Matched with / without | Matched means with / without | Adjusted difference |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | 232 | 25 | 25 | 25 / 131 | +7.254 / +4.991 | +0.393 |
| 4 | 54 | 15 | 17 | 15 / 39 | +18.046 / +8.062 | +1.302 |

The single-slot comparison matched 10 of 20 combinations and the four-slot comparison matched all four. Both comparisons were very sparse. The four-slot Ice result used 15 distinct games with Ice and 30 without.

| All-time request | First response | Cached repeat | JSON bytes | API working set after first response |
| --- | ---: | ---: | ---: | ---: |
| Default, cold process | 4.62 s | 16 ms | 183,029 | 224 MiB |
| Include leavers, warm snapshot | 56 ms | 9 ms | 193,270 | 224 MiB |

Local debug measurements include serialization. EF logged 29 replay batches, 17 appearance queries and 13 pick queries for batches with decoded Aura slots. Subsequent requests reused the snapshot. A sample MySQL `EXPLAIN ANALYZE` for the pick lookup used a primary key range scan. Total rows examined across batches were unavailable. Recheck costs at production volume.

[Phase 1B tests](../src/tests/dsstats.tests/BrawlStats.Auras.Tests.cs) cover repeated picks, incomplete selections, filtered mirrors, fallback, exact combinations, replay paging, cache refresh, rendered links and a reversal between pooled and matched results. Browser checks included keyboard selection, mobile sorting, rapid region changes, exact comparisons and replay pick timing.

## Phase 2A — Stacking, builds and uncertainty

- [x] For a selected commander, Aura and slot count, plot gain for zero through all available stacks. Show differences from the previous stack using comparable contexts. Each additional stack replaces another pick. Show what the remaining slots contained.
- [x] Group complete builds by sorted Aura names and counts. Keep timing and original order for replay inspection. At four slots, 11 known Auras allow 1,001 unordered combinations with repetition. Show popular builds even when strength rankings are unavailable. Paginate the long tail.
- [x] Compare builds within commander and exact Brawl combination. Use the commander mean in that combination as the build baseline. Display total bonuses, usage, distinct replays, players, gain, adjusted gain and replay examples.
- [x] Estimate 95% intervals for raw gains and differences by resampling whole replays and recomputing the full comparison. Keep all appearances from a sampled replay together. Use a fixed test seed, cache expensive estimates and suppress intervals when too many resamples lack a comparison group. Check sensitivity to repeat players separately.
- [x] Compare appearance-weighted results with equally weighted player means and results after removing the most frequent player. Flag unstable rankings. Avoid declaring one choice superior when uncertainty remains large.
- [x] Inspect first and last pick times and completion rates. Compare early selections with later selections as a sensitivity check. Later decisions may respond to a losing game. Avoid ranking by selection order until the timing evidence supports it.

**Exit check** — permutations share one build, identical picks retain multiplicity, stack buckets partition eligible appearances and build shares sum to 100% before rounding. Replay-level uncertainty tests include mirrors, teammates sharing a commander and one high-volume player.

### Phase 2A implementation and dev checks

Open [Aura Builds](../src/common/dsstats.weblib/Stats/BrawlBuilds.razor) at `/brawl?view=builds&cmdr=Raynor&slots=4&aura=Ice` or follow the link from any Aura detail. The standalone tab starts with that example. The [build report](../src/server/dsstats.dbServices/Stats/BrawlAggregation.Builds.cs) counts each complete selection in exactly one stack bucket. The other picks column counts copies. Each adjacent difference uses only exact contexts with both counts, weighted by the smaller appearance count. The presence comparison uses any copies versus none. The zero bucket has no previous comparison.

Each unordered build gets a separate row per exact combination. Usage and baseline use all complete selections for that commander in that combination. The baseline includes the build itself. The first page shows the ten most used choices. Sorting by adjusted gain groups the results by combination and retains unranked builds. Select a row to inspect total bonuses, estimates, player checks and matching replays.

[Uncertainty estimates](../src/server/dsstats.dbServices/Stats/BrawlAggregation.Estimates.cs) use 1,000 whole-replay draws with replacement and seed 1729. A replay contributes all its relevant appearances each time it is drawn. Recompute context overlap and weights in every draw. Suppress the percentile interval when a required side has fewer than two distinct games or fewer than 800 draws are usable. The interval describes raw gain or the raw difference. It does not account for player selection bias.

The sensitivity check averages each player's gains first or drops the choice's most frequent player from both sides. Equal-player differences retain the original context weights. Build reordering is checked within each combination holding the baseline and shrinkage fixed. A sign change, lost group or changed rank flags instability. Compare completion by 60 seconds with later completion, using the last pick's game loop at 22.4 loops per second. The cutoff is provisional. Neither timing nor order affects the ranking.

**Local MySQL verification on 31 December 2026** grouped modifier and pick rows separately. Raynor had 54 complete four-slot appearances and 49 distinct build and combination pairs. The independent SQL query matched these values.

| Ice copies | Appearances | Distinct builds by combination | Avg gain | Matched difference from previous |
| ---: | ---: | ---: | ---: | ---: |
| 0 | 39 | 35 | +6.829 | — |
| 1 | 13 | 12 | +16.084 | +7.818 |
| 2 | 2 | 2 | +30.800 | +8.294 |
| 3 or 4 | 0 | 0 | — | — |

The two-copy result has only two appearances. Both adjacent difference intervals included zero. [Tests](../src/tests/dsstats.tests/BrawlStats.Builds.Tests.cs) cover permutations, mirrors, teammates, repeat players, insufficient overlap, timing, pagination and replay matching.

## Phase 2B — Current Brawl and manual combinations

- [x] Detect recent combinations from distinct metadata-bearing games by game time, independently of rating publication. Ignore old games newly backfilled. Start by testing a rolling 24-hour window per region, at least 10 games and a leading combination accounting for at least 80% of known games. Tune against observed transitions and sparse regions.
- [x] Show the region, window, last game time, coverage and competing combinations. If evidence is stale, split or too sparse, show “Current Brawl uncertain” and offer recent choices. Check regional agreement before showing a global default.
- [x] Provide a manual selector with repeated modifiers and a shareable exact key. Distinguish the latest observed run from all historical games with the same combination. Show which period supplied the rankings.
- [x] Rank commanders using exact-match adjusted gain. For a selected commander show supported Aura and build choices from the same combination. If the combination has no Aura slots, hide those sections. If evidence is insufficient, link to individual modifier and same-slot Aura results with their broader scope clearly labelled.
- [x] Poll or cache detection separately from historical results. Try a 15-minute detection TTL. Keep the rated sample size and timestamp visible when games arrive faster than final ratings.

**Exit check** — test a rotation change, delayed uploads, a regional split, no recent games, recent games with no final ratings, a never-seen combination and an exact historical repeat. None should silently fall back to an unrelated ranking.

### Phase 2B implementation and dev checks

Open [Current Brawl](../src/common/dsstats.weblib/Stats/BrawlCurrentView.razor) at `/brawl?view=current`. [Detection](../src/server/dsstats.dbServices/Stats/BrawlDetection.cs) counts distinct decoded six-player Brawl Commanders uploads by game time. The denominator for agreement is the region's decoded games in the last 24 hours. Region coverage also shows all qualifying uploads. Ratings, scheduled modifiers, date filters and import times do not determine the winner.

Require at least ten decoded games, 80% agreement, a latest observation at most 12 hours old and no conflicting combination at the latest timestamp. A new combination can invalidate the previous majority immediately during a reset. Global detection requires NA and EU confirmation and agreement from any other region reporting decoded games. If detection is uncertain, show recent options from the last 14 days and wait for an explicit choice.

The manual selector preserves repeated modifiers and canonicalises their order. For example, `/brawl?view=current&combo=Aura,Aura,Aura,Aura,Bountiful,Synergy&cmdr=Raynor` selects the latest run. Add `&run=all` for all matching historical runs within the filters. Determine the latest run before filtering ratings and dates so an unrated repeat cannot inherit an old ranking. A gap longer than seven days separates runs. The exact Aura and build sections require complete decoded choices. Broader links explicitly leave the exact selection.

The [provider](../src/server/dsstats.dbServices/Stats/BrawlStatsProvider.cs) caches recent data independently for 15 minutes. Current results and latest-run build requests replace the last 14 days of the three-hour historical snapshot with that data. Detection can return an uncertain result without scanning history. The UI shows the observation window, last decoded game, final rating counts, last rated game time and snapshot timestamps.

At 20:03 UTC on 31 December 2026 the development sample had three NA and six EU decoded games in the window. All had Aura ×4, Bountiful and Synergy. The regional counts were too low for automatic selection and NA was also stale. Independent SQL confirmed 52 games in the latest run, 47 final ratings and 35 eligible games. The historical repeat added 307 eligible games, including scheduled evidence. Raynor had 21 complete decoded selections in the latest run and 39 across both runs.

| Local debug API request | First response | Cached repeat | JSON bytes | Working set after first response |
| --- | ---: | ---: | ---: | ---: |
| Uncertain detection, cold process | 536 ms | 11 ms | 1,462 | 150 MiB |
| Four-slot builds, cold historical snapshot | 5.34 s | 4 ms | 18,860 | 242 MiB |
| Manual exact latest run, warm snapshots | 87 ms | 4 ms | 30,658 | 247 MiB |
| Manual exact all runs, warm snapshots | 165 ms | 3 ms | 33,839 | 249 MiB |
| One-slot builds including leavers, warm snapshot | 90 ms | 3 ms | 17,576 | 250 MiB |

EF logged three recent queries and 59 historical queries. A MySQL `EXPLAIN ANALYZE` of the recent replay filter examined 264 game-time index entries and returned 198 games. Total rows examined across all queries were unavailable. Recheck at production volume. [Detection and ranking tests](../src/tests/dsstats.tests/BrawlStats.Current.Tests.cs) cover rotation changes, sparse and split regions, delayed uploads, fresh ratings, unseen keys and repeated runs. Browser checks included keyboard entry of repeated slots, manual links, run switching, commander drill-down, narrow-screen paging and matching examples.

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
