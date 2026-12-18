# Roadmap: per-player replay and match counts

Status: implemented and locally validated on 2026-12-05. Production deployment, the first production refresh, and production-scale timing/index checks remain rollout work.

Decision: collect and persist the counts as part of the existing daily full rating calculation. Refresh cadence follows that job, including manual full recalculations; there is no separate 24-hour timer or freshness SLA. Web profiles read the last successfully published summary; they do not calculate counts on request.

## Implementation and verification

- [RatingService.Counts.cs](src/server/dsstats.ratings/RatingService.Counts.cs) rebuilds `PlayerReplayCounts_tmp` after matching using a single grouped SQL statement. A short `READ COMMITTED` transaction gives the source read a consistent snapshot while imports continue, following [MySQL's INSERT ... SELECT isolation behavior](https://dev.mysql.com/doc/refman/8.4/en/innodb-locks-set.html).
- [RatingService.cs](src/server/dsstats.ratings/RatingService.cs) publishes the summary in the same atomic rename as ratings, retains live values on pre-publication failure, reports full-job failures, and logs post-publication cleanup failures separately.
- [PlayerService.Counts.cs](src/server/dsstats.dbServices/PlayerService.Counts.cs) reads only the stored summary. [ProfileReplayCounts.razor](src/common/dsstats.weblib/Players/Profile/ProfileReplayCounts.razor) displays the counts and UTC as-of time, including a pending state before the first snapshot.
- Feature-only migrations add the table and three non-unique composite indexes for MySQL, PostgreSQL, and SQLite. Existing single-column indexes remain. PostgreSQL's pre-existing model/migration gaps are not included in this feature migration.
- The server solution and PostgreSQL migration project build. The full test suite passed (670 tests, four existing parser skips); the subsequently added MySQL migration and concurrent-import tests also passed. MySQL tests use fresh, randomly named databases on a disposable local MySQL 8.4 instance. Set `DSS_COUNTS_MYSQL_TEST_CONNECTION` to a local test server with database-creation permission to run them; otherwise they are skipped as inconclusive.
- The actual API and web project were checked with synthetic profiles at desktop and mobile sizes. Counts remain unchanged when switching rating category, and missing summaries display pending instead of zero.

### Dev full-run validation (2026-12-05)

Applied the count migration to the local `dsstats10` dev database and completed a full calculation on MySQL 9.7.0. The successful run processed 9,753,667 rating-input records in 9.94 minutes; count aggregation took 27.69 seconds. It published summaries for all 500,481 players. Verification found zero invalid summaries, matched all three counts against source queries for three high-history players, and confirmed staging cleanup and enabled redo logging.

The first attempt exposed an overly strict validation assumption: historical links associate 31,092 Arcade records with multiple distinct dsstats replays. For 16 players, the matched dsstats count exceeds their Arcade count. Validation now enforces the actual subset rule (`MatchedReplayCount <= DsstatsReplayCount`) and logs the Arcade discrepancy without blocking publication. A regression test covers this case; no replay links were changed to resolve it. All 10 focused count/profile tests and the server build passed after the correction.

### Deployment order

1. Apply `20261205212127_PlayerReplayCounts` from `dsstats.migrations.mysql` before deploying the updated API/rating job. Use the existing protected migration connection configuration. Review production link integrity and index-build cost before applying it.
2. Deploy the updated API/job and web project. Until the first successful full rating calculation publishes the summary, web profiles show the pending state.
3. Let the existing daily full calculation run, or invoke the existing full recalculation workflow. Verify the count snapshot timestamps and job duration. No separate count schedule or import-time hooks are needed.

The design details below document the implemented counting rules and publication lifecycle. Production-volume performance and historical matching accuracy have not been established by the synthetic tests.

## Goal and counting rules

Show three lifetime counts in the player profiles displayed by the server web project, `src/server/dsstats.web`. **Matches means dsstats replays successfully linked to Arcade replays**, as confirmed for this feature.

The first release targets the web profile UI. Its profile components live in `dsstats.weblib`, and data flows through `dsstats.apiServices` to `dsstats.api` and the database service; `dsstats.web` must not query the database directly. MAUI/PWA rollout and counts in player lists or leaderboards are outside the requested scope. Shared component changes may also appear in other consumers, but those clients are not release requirements.

| UI label | Suggested DTO field | Definition |
| --- | --- | --- |
| dsstats replays | `DsstatsReplayCount` | Distinct stored `ReplayId` values in which the player participates. |
| Arcade replays | `ArcadeReplayCount` | Distinct stored `ArcadeReplayId` values in which the player participates. |
| Matched replays | `MatchedReplayCount` | Distinct dsstats `ReplayId` values with a stored `ReplayArcadeMatch` link to an existing Arcade replay in which the same player participates. |

Proposed defaults:

- Identify a player by `PlayerId`, resolved from the full `(Region, Realm, Id)` ToonId. Names can change and are not identifiers.
- Count participation, not uploads by that player. `ReplayPlayer.IsUploader` does not affect these totals.
- Include all stored modes and unrated games. Do not apply rating eligibility, duration, winner, or selected `RatingType` filters. Label the section **Lifetime replay coverage** so it is distinct from the existing rating-specific “Games played” metric.
- Count each source replay once even if duplicate participation rows exist. Reuploads that update an existing replay do not increase its count. These are stored replay counts, not a new real-world game deduplication system.
- Count only persisted links, without running the matcher during profile requests. A newly imported replay can remain unmatched until matching runs.
- Historical links can map several dsstats replay IDs to one Arcade record. Count each distinct linked dsstats replay; consequently the matched count can exceed the Arcade count. Log this condition for auditing, without aborting ratings, clamping counts, or changing links. The unconditional bound is `0 <= MatchedReplayCount <= DsstatsReplayCount`.
- An existing player included in the snapshot with no records gets zeros; an unknown player keeps the profile endpoint's existing not-found behavior. A missing summary or load failure must not appear as zero.

Example: 120 dsstats replays, 200 Arcade replays, and 90 matched replays displays **120 / 200 / 90**. Do not sum these three values: the matched count overlaps both source counts. Distinct games across sources is outside this feature.

## Existing integration points (before this change)

| Existing code | Relevance |
| --- | --- |
| [Player.cs](src/server/dsstats.db/Player.cs), [ReplayPlayer.cs](src/server/dsstats.db/ReplayPlayer.cs) | Shared player identity and dsstats participation. |
| [ArcadeReplay.cs](src/server/dsstats.db/ArcadeReplay.cs) | Arcade participation and the `ReplayArcadeMatch` link entity. |
| [DsstatsContext.cs](src/server/dsstats.db/DsstatsContext.cs) and the [MySQL model snapshot](src/server/dsstats.migrations.mysql/Migrations/DsstatsContextModelSnapshot.cs) | Participation tables have individual player/replay indexes. The checked-in match entity has only its primary key, with no replay lookup indexes or foreign-key relationships. Verify the deployed schema before migration. |
| [RatingService.Arcade.cs](src/server/dsstats.ratings/RatingService.Arcade.cs) | Matching writes links in `SaveMatches`; incremental matching tracks used Arcade IDs in memory. Database constraints do not currently enforce one-to-one matching. |
| [PlayerService.Overview.cs](src/server/dsstats.dbServices/PlayerService.Overview.cs) | Profile overview resolves the player once, but its history is rating-filtered and cannot supply lifetime source counts. |
| [PlayerProfile.cs](src/common/dsstats.shared/PlayerProfile.cs), [PlayersV11Controller.cs](src/server/dsstats.api/Controllers/PlayersV11Controller.cs), [PlayerProfileService.cs](src/server/dsstats.apiServices/PlayerProfileService.cs) | Existing shared DTO and `api11/Players/overview` HTTP path. Despite the general `api10` convention, this profile endpoint already uses `api11`. |
| [PlayerProfileModal.razor](src/common/dsstats.weblib/Players/Profile/PlayerProfileModal.razor) | Shared profile UI for displaying the counts. |

Do not use `PlayerRating.Games` or count `CombinedReplays`. The checked-in [combined replay procedure](src/server/dsstats.migrations.mysql/Migrations/20250827151815_CombinedReplays.cs) inserts the two sources separately with eligibility filters; it does not merge matched pairs into one canonical game row. It can also lag imports.

## Chosen implementation: persisted daily counts

During `CreateRatings`, after matching has finished, compute lifetime source-table aggregates and persist a complete staged summary. Publish it with the successful full rating result. Return each player's persisted counts with the existing overview response. This requires neither per-upload counter increments nor changes to hourly `ContinueRatings`.

### Batch aggregation shape

Aggregate all players in the database, then join the three grouped results to the player population. Conceptually:

```sql
WITH ds AS (
  SELECT PlayerId, COUNT(DISTINCT ReplayId) AS Total
  FROM ReplayPlayers GROUP BY PlayerId
), arcade AS (
  SELECT PlayerId, COUNT(DISTINCT ArcadeReplayId) AS Total
  FROM ArcadeReplayPlayers GROUP BY PlayerId
), matched AS (
  SELECT rp.PlayerId, COUNT(DISTINCT rp.ReplayId) AS Total
  FROM ReplayPlayers rp
  WHERE EXISTS (
    SELECT 1 FROM ReplayArcadeMatches m
    JOIN ArcadeReplayPlayers ap ON ap.ArcadeReplayId = m.ArcadeReplayId
    WHERE m.ReplayId = rp.ReplayId AND ap.PlayerId = rp.PlayerId
  )
  GROUP BY rp.PlayerId
)
SELECT p.PlayerId,
       COALESCE(ds.Total, 0) AS DsstatsReplayCount,
       COALESCE(arcade.Total, 0) AS ArcadeReplayCount,
       COALESCE(matched.Total, 0) AS MatchedReplayCount
FROM Players p
LEFT JOIN ds ON ds.PlayerId = p.PlayerId
LEFT JOIN arcade ON arcade.PlayerId = p.PlayerId
LEFT JOIN matched ON matched.PlayerId = p.PlayerId;
```

Use this grouped shape for a bulk staging-table write, with `long`/`BIGINT` counts. Choose EF translation or explicit provider-specific SQL based on the generated query and measured batch performance. Do not issue three count queries per player or load replay histories into application memory. If aggregation needs bounded batches, use player-ID ranges within a consistent source snapshot. Verify the actual isolation/locking behavior of the staging-write SQL on MySQL; do not assume that a multi-statement bulk operation sees one snapshot automatically.

`EXISTS` avoids multiplication by duplicate match rows. Checking participation on both sides also excludes dangling Arcade IDs and links to a replay that does not contain this player. The existing participation foreign keys protect the source records. This does not repair conflicting many-to-one links: audit those separately before treating match coverage as reliable.

### Indexes and integrity

Candidate indexes to validate on representative MySQL data:

| Table | Index | Purpose |
| --- | --- | --- |
| `ReplayPlayers` | `(PlayerId, ReplayId)` | Cover the player's distinct dsstats IDs. |
| `ArcadeReplayPlayers` | `(PlayerId, ArcadeReplayId)` | Cover Arcade counts and same-player membership lookups. |
| `ReplayArcadeMatches` | `(ReplayId, ArcadeReplayId)` | Look up links for the player's dsstats IDs without scanning all links. |

Start with non-unique lookup indexes unless the data audit proves stronger constraints are safe. Do not add a unique `(PlayerId, ReplayId)` participation index solely for this feature without checking historical data and slot semantics. Keep existing replay-leading indexes needed by other queries; review redundancy before dropping any player-only indexes.

Audit duplicate pairs, multiple Arcade targets for one dsstats replay, multiple dsstats sources for one Arcade replay, dangling links, and mismatched full ToonIds. The current matcher key uses numeric ToonId IDs alone in `GetOrderedToonKey`; review cross-region/realm collisions during this audit. Counts report existing valid links, not independently verified match accuracy.

If one-to-one linking is the intended invariant, clean conflicts deliberately and consider separate unique indexes on `ReplayId` and `ArcadeReplayId`, plus foreign keys with a deliberate deletion policy. A unique composite pair alone does not enforce one-to-one matching. Coordinate this hardening with matcher retry/concurrency behavior; do not silently discard conflicting historical links in a migration.

### DTO, services, and UI

- Add a `PlayerReplayCountsDto` with the three `long` fields, `AsOfUtc`, and `PublishedAtUtc`, and a nullable `ReplayCounts` property on `PlayerOverview`. A null value means unavailable, including an older server response; zero means measured zero.
- Put the persisted-summary lookup in a focused `PlayerService.Counts.cs` partial and populate it from `GetOverview` after the existing player lookup. Read by the summary's `PlayerId` primary key with cancellation support. Keep lifetime counts independent of the selected rating type; no source-table aggregation runs during profile requests.
- Reuse `IPlayerProfileService.GetOverview`, its controller, and its HTTP proxy. An additive DTO change needs no new interface method or endpoint. Verify serialization through both database and API service paths. If a separate count endpoint is later required, implement it in both service layers.
- Add the three labeled values to the shared profile modal with localized number formatting, an as-of timestamp, and a tooltip explaining matched replays. Preserve the existing rating-based game count. Show unavailable/pending until a player's first summary is published; retain and label older values when a refresh is overdue.
- Verify Arcade-only players and players without ratings still render the coverage section in `dsstats.web` player profiles.

## Collecting counts during the daily rating calculation

Use the full rating job's scheduling and publication lifecycle, with a dedicated aggregation step over all stored source records. No extra scheduler, incremental dirty-player tracking, per-upload updates, or on-demand counting fallback is needed for this feature.

### What the current calculation already counts

[PlayerRating](src/server/dsstats.db/PlayerRating.cs) already stores `DsstatsGames` and `ArcadeGames` per rating type. [ProcessPlayer](src/server/dsstats.ratings/RatingService.Calc.cs) increments them, and the CSV and continuation paths persist them. They cannot directly supply the proposed lifetime coverage values:

- `CreateRatings` reads eligibility-filtered `CombinedReplays` starting at 2021-02-01, rather than all source records.
- A replay can be processed for multiple rating types. Counting inside `ProcessPlayer` would repeat lifetime increments unless separated from those passes.
- For an Arcade replay with a stored match, `CreateRatings` sets `applyChanges = false`. `PlayerRatingsStore` returns a copy, so those Arcade games do not increase the persisted player's rating counters. There is no stored matched-replay counter.
- `ContinueRatings` reads at most 1,000 unrated dsstats replays from the last three hours of game time. It does not cover every import, older backfill, Arcade record, or changed match link.

Therefore, collect lifetime counts in a dedicated step of `CreateRatings`, outside the rating-type/replay-processing loops. Do not increment them inside `ProcessPlayer` or derive them from the existing rating counters.

### Persistence and job integration

1. Add a dedicated `PlayerReplayCounts` summary entity/table with `PlayerId` as its primary key, the three `long` counts, `AsOfUtc`, and `PublishedAtUtc`. Keep it separate from `PlayerRating`, since these totals are independent of rating type and must include unrated players.
2. Extend the full rating job's staging setup to create `PlayerReplayCounts_tmp`. After `GetArcadeMatches` has completed matching, run the grouped source aggregation shown above into that staging table. Include existing players with zero counts. Build absolute totals from scratch on each full run, including manual recalculations.
3. Use a consistent source snapshot for the aggregates. Imports can run while ratings calculate; the in-process rating lock alone does not freeze source data. Store the snapshot/as-of time separately from publication time and end the source transaction after aggregation, rather than holding it open throughout the rating calculation. The timestamp describes the counts' source snapshot, not an assertion that all rating inputs share that snapshot.
4. Validate the staged counts and include the summary table in the same atomic MySQL rename operation used by `SwapStagingTables`. Explicitly extend staging creation, publication, and old-table cleanup for this table. Publish only after the count aggregation and rating calculation both succeed. Preserve the previous live counts on failure; never clear them at the start of a rebuild. A failure after the atomic rename must be distinguished from failure before publication, so cleanup errors do not misreport the live generation.
5. Read one summary row through the existing profile API. Return unavailable/pending before initial publication and for players added after the snapshot; a missing summary row is not evidence of zero replays. The next successful full run supplies those players' counts. No source-query fallback or additional server cache is planned for this primary-key lookup.

The checked-in [TimedHostedService](src/server/dsstats.api/Services/TimedHostedService.cs) schedules the full [Arcade job](src/server/dsstats.api/Services/ArcadeJobService.cs) in its 03:30 UTC slot, with rating continuation in other hourly slots. Keep this schedule: the user confirmed that daily full ratings are the intended count-refresh cadence. `ContinueRatings` leaves the summary unchanged. If a full run fails, keep serving the previous successful summary with its original timestamp until a later full run succeeds.

`CreateRatings` now logs and propagates exceptions so callers can report full-job failure. Staging and publication stay inside its success path. Post-publication cleanup errors are logged separately because the live data has already been replaced.

The modal's [PlayerProfileSession](src/common/dsstats.weblib/Players/Profile/PlayerProfileSession.cs) retains successful overview responses for the session. An already-open profile may keep displaying its previous snapshot; a fresh overview request reads the newly published row. Show the returned as-of timestamp accurately. Automatic polling or live push after publication is outside this feature.

This design adds one batch aggregation and summary storage to the daily calculation while keeping profile reads small. Measure aggregation duration, database load, and staging size as part of implementation. Full recomputation is retry-safe and incorporates late matches, deletions, and historical backfills on the next successful run. No changes to rating eligibility are required.

## Delivery steps and acceptance criteria

1. **Audit and baseline.** Inspect deployed indexes and link integrity. Capture the full aggregation plan, timings, and expected summary size. Check that the added work fits the daily full rating job; the refresh cadence is already decided.
2. **Implement persistence and job integration.** Add the summary entity, grouped aggregation, staging/publication lifecycle, timestamps, and justified EF model indexes. Wire them into `CreateRatings`, including explicit failure reporting. Create/review provider-specific MySQL, PostgreSQL, and SQLite migrations; keep the production table-swap SQL MySQL-specific and assess index-build cost before deployment.
3. **Expose the web profile UI.** Extend the existing overview flow and shared modal used by `dsstats.web`; verify API serialization, null/unavailable handling, and rating-independent labels. Check the rendered profile through the server web project.
4. **Validate correctness and lifecycle.** Add MSTest coverage using SQLite in-memory for empty, dsstats-only, Arcade-only, overlapping, unrated, pre-2021, and mixed-mode histories; duplicate participation/link rows; dangling/wrong-player links; full ToonId identity separation; reimports, deletion, and late matching. Always assert `0 <= MatchedReplayCount <= DsstatsReplayCount`; the additional Arcade bound applies only to one-to-one links. Historical many-to-one links must preserve distinct dsstats counts and produce an audit warning instead of blocking publication. Test repeat full runs without double counting, continuation leaving counts unchanged, and missing summaries remaining unavailable.
5. **Validate production aggregation and publication.** Use representative MySQL data and `EXPLAIN ANALYZE` to check batch index access and rows examined. Test concurrent imports against snapshot semantics, failure before publication retaining old values, atomic publication, and cleanup failure after publication. SQLite tests do not establish MySQL swap behavior or performance. Record added job duration, staging size, and profile lookup latency; verify the profile request reads persisted counts without source aggregation.
6. **Build and release.** Run `dotnet build src/server/server.sln` and `dotnet test src/tests/dsstats.tests/dsstats.tests.sln`. Deploy the schema and updated job/API, complete the first successful full calculation to populate summaries, then deploy the updated `dsstats.web` profile UI. Monitor full-job success, summary timestamps, and aggregation cost. Continue using the existing daily full calculation schedule.

First-release completion: each successful daily full rating calculation publishes complete per-player counts, including unrated and Arcade-only players. Profiles in `dsstats.web` read those persisted values and their timestamp; switching rating type leaves them unchanged. New players wait for the next full run, duplicate participation does not inflate counts, and failed runs retain the previous published values. Batch aggregation and atomic publication have been verified on MySQL, with no counting work in profile requests.

## Replay link integrity and dev cleanup plan (2026-12-05)

### Implemented prevention; historical repair not applied

- Replay replacement and candidate deduplication delete the discarded replay's links in the same `SaveChanges` transaction. A failed replay deletion rolls back link deletion too. This explicit cleanup also works on the previous schema.
- Full matching reserves all existing Arcade IDs and skips already-linked dsstats replays. Full and incremental entry points share a semaphore, and the final save checks both sides before inserting. Existing links remain authoritative; a full run is not a historical repair operation.
- New `UniqueReplayArcadeLinks` migrations add separate unique indexes on `ReplayId` and `ArcadeReplayId`, plus cascading foreign keys to both source tables. Database constraints protect against separate processes competing for a record. A competing write fails rather than committing a second link; rerunning the matching job reloads the winning link.
- The migrations do not delete data or choose keepers. The MySQL migration uses one atomic `ALTER TABLE` so rejected dirty data does not leave partially installed indexes. SQLite and PostgreSQL use their normal transactional migration operations.
- **Dev cleanup and constraint installation were completed on 2026-12-05; see the execution record below.** Other databases still require their own audit and cleanup before migration.

The API enables migrations by default in Development. For databases that have not yet been repaired, start updated development builds with `Database__MigrateOnStartup=false`; otherwise startup will try to apply the constraint migration and correctly fail on existing conflicts. The repaired dev database no longer needs this temporary override. Do not apply this migration to production before its own audit and cleanup.

Validation: the server solution and separate PostgreSQL migrations project build successfully. The complete test suite passed 682 tests with four existing parser skips, including local MySQL atomic migration rejection, cascading deletion, and concurrent unique-claim tests in isolated temporary databases. Twelve matching regression tests passed again after the final batch-check optimization. Cleanup/rollback tests cover both the previous unconstrained schema and the new constrained schema. PostgreSQL migration code was compiled but not exercised against a running PostgreSQL server. Builds used an isolated output directory because the running dev API locks its normal output files.

### Evidence and review inventory

Verified target: local `localhost:9801/dsstats10`, using `src/server/dsstats.api/appsettings.Development.json`. Do not use `C:/data/localserverconfig.json`, which targets another server.

The read-only preflight found 575,301 link rows and **64,590 orphan links**, all referencing missing dsstats replays. This is the whole-table orphan count, not the earlier count of 29,082 conflicting Arcade groups containing stale links.

Among the 31,092 Arcade IDs with multiple dsstats links:

| Classification | Arcade groups | Planned action |
| --- | ---: | --- |
| Zero or one surviving dsstats replay | 29,082 | Remove only links whose source is still missing. |
| Identical duration and detailed game fingerprint, allowing historic region/realm corrections | 1,902 | Review proposed canonical replay and merge duplicate metadata. |
| Same numeric player identities/positions/races and matching event timeline prefix | 91 | Review partial-recording candidates and preserve the most complete replay. |
| Distinct games wrongly sharing one Arcade record | 14 | Preserve both games; review and repair links only. |
| Too little replay data for a reliable decision | 3 | Manual review; quarantine ambiguous links if unresolved. |

The 1,993 duplicate proposals are strong metadata-based candidates, not an instruction to delete raw replay files. Identical event sequences support the classification; raw replay re-decoding remains the arbiter for disputed cases. Numeric IDs alone are not player identity: compare region and realm as well before adopting metadata or relinking.

Review artifacts from this chat are under `C:/Users/pax77/.codex/visualizations/2026/12/05/01a247f5-949c-7302-a498-3c6f6d70abcc/link-investigation/`:

- `duplicate-cleanup-proposals.csv`: all 1,993 proposed keeper/discard pairs, expected hashes, current link IDs, durations, and identity/mode review flags. Proposal order prefers the longer recording, then exact Arcade roster, modern decode, and newer replay ID. Two proposed keepers do not exactly match the Arcade roster, and 31 disagree on game mode; these require explicit metadata review rather than blindly trusting the proposed keeper.
- `incorrect-match-candidates.csv`: both dsstats records in each of the 14 distinct-game groups.
- `findings.json`: evidence, examples, and the three unresolved groups.
- `conflicts.json` and `details.json`: underlying snapshots used to classify the groups.
- `preflight.json`: whole-table link/orphan totals. All manifests must be revalidated against live rows before execution.

### Execution order for a later approved dev repair

1. **Freeze writers and take a restorable backup.** Pause imports, matching, rating jobs, and all other writers to this dev DB. Record the database identity and migration history. Back up the entire database, including replay children, match links, ratings, counts, and stored procedures; verify restore to an isolated database. Keep raw replay files. Save before-values for every proposed change and every quarantined link.
2. **Re-audit under the freeze.** Run [the read-only audit](docs/replay-link-cleanup-audit.sql). Export every orphan row and both directions of uniqueness conflicts. Refresh the metadata manifests if hashes, IDs, event histories, or links changed; abort a planned row change if its expected before-values no longer match. Do not treat the recorded counts as a deletion predicate.
3. **Remove proven orphan links.** In a transaction, remove only exported link IDs that still have a missing dsstats or Arcade source. No source replay is deleted in this stage. Recheck for orphans and retain the deleted link export for rollback.
4. **Review and merge the 1,993 duplicate candidates.** For each approved group, retain one canonical replay with the most complete trustworthy data. Merge uploader flags using full ToonId identity, preserve spawn playback when missing on the keeper, and review user ratings, observers, build details, in-house references, upgrades, and any other dependent records before deleting the duplicate. Correct suspect identity/mode metadata only with supporting evidence. If the keeper has no link and the discarded replay's link is verified, transfer it in the same transaction, subject to both sides being free. The normal deletion helper intentionally removes links; it does not automatically transfer historical matches. Use a purpose-built repair transaction rather than bulk deleting replay IDs. Do not globally widen the existing 90-second deduplication window: that would merge repeated games with the same players.
5. **Repair the 14 distinct-game groups.** Keep both dsstats replays. Compare candidate Arcade records around each game using full identities, team assignments (allowing team-label inversion), duration, outcome, and timestamps with the lobby/game-time semantics accounted for. Resolve competing assignments together, especially crossed neighbors such as Arcade `853262`/`853289`. Export a proposed old-link/new-link diff. Remove a demonstrably wrong link even if no replacement is proven; leave that replay unmatched. Do not assign the nearest timestamp merely to make every game matched.
6. **Resolve or quarantine the three insufficient-data groups.** Arcade IDs `6528161`, `6677391`, and `8446511` contain very short/incomplete replays. Preserve the source records. If a link cannot be established confidently, archive and remove the uncertain link(s), and keep those replay IDs excluded from broad rematching until reviewed. The current matcher still uses its existing scoring policy; one-to-one enforcement alone does not establish accuracy.
7. **Verify and install the constraints.** The audit must show zero orphan links, zero repeated `ReplayId` values, and zero repeated `ArcadeReplayId` values, including repeated identical pairs. Apply `UniqueReplayArcadeLinks` while writers remain paused. Verify both unique indexes and both `ON DELETE CASCADE` constraints. PostgreSQL/SQLite changes are prepared for those providers; this repair targets only dev MySQL.
8. **Rebuild derived data and validate.** Reconcile `CombinedReplays` against surviving sources and the repaired timestamps/modes; inspect its batch-import cutoff behavior instead of assuming deleted/reclassified sources automatically disappear. Then run one full ratings calculation and counts publication. Check zero invalid count bounds, compare selected profiles to source participation, confirm no deleted replay contributes ratings, and verify unmatched real games are still included once. The wider orphan cleanup can restore Arcade games previously suppressed from ratings by stale links, so review rating changes as an expected consequence. Do not run broad historical matching over quarantined replay IDs.
9. **Resume writers and monitor.** Re-enable normal imports and matching only after validating the exclusions/manual-review handling for unresolved cases. Check another matching pass for uniqueness and orphan regressions. Re-enable development startup migration behavior after the schema is current.

Rollback: before committing a repair batch, use its transaction rollback. After committed replay merges, restore the verified backup rather than recreating only parent rows. If restoring archived links would violate the new constraints, restore the matching pre-repair schema/data together; do not disable foreign-key checks and leave the database in a mixed state. Rebuild derived tables after any restored source/link state.

Completion criteria: the migrations are applied, there are no orphan or repeated-side links, reviewed duplicate games have one canonical replay with preserved useful data, distinct games remain separate, ambiguous records remain available for review, and a successful full ratings run publishes counts consistent with repaired source data. Historical cleanup execution is a separate step from preparing this plan.

## Dev cleanup execution (2026-12-05)

The user authorized execution and explicitly waived a new backup in favor of existing recovery dumps at `D:/backup/sc2dsstats` (including `full_dump.sql.gz`). The started backup/restore check was stopped, its temporary database and partial files were removed, and its read locks were released. No dsstats API, web, crawler, or other dev writer was running; no application needed to be stopped or restarted. Other databases on the shared MySQL server were left running.

All repair candidates were refreshed and checked against expected hashes, durations, modes, timestamps, player identities, and event timelines before mutation. The connected assignment review found 13 additional exact duplicate copies in neighboring links, extending the merge list from 1,993 to 2,006. New assignments were checked against full rosters, teams (allowing label inversion), outcomes, durations, and lobby/game timing. Distinct games were retained.

The repair committed at `2026-12-05T22:34:04Z`:

- Removed 64,590 orphan links and merged 2,006 duplicate replay records.
- Recreated 2,019 affected assignments, preserving the original match time when the pair was unchanged.
- Preserved 87 uploader flags, transferred 23 build-detail records with remapped player references, and retained useful existing keeper data. Discarded records had no spawn-playback payloads, observer records, or user-rating records to transfer. In-house session/snapshot references were checked and none required rewriting.
- Corrected three legacy player identity references in two retained recordings and 29 Tutorial-to-Standard classifications corroborated by the duplicate recordings and Arcade data. Seven pre-existing Commanders/Heroic disagreements were left unchanged: both dsstats copies agreed on Commanders, and evidence did not justify changing their mode solely from the Arcade label.
- Verified zero orphan links and zero repeated IDs on either side before applying `UniqueReplayArcadeLinks` and `ReplayArcadeMatchExclusions`.

`ReplayArcadeMatchExclusions` preserves ambiguous source replays while preventing all three matching entry points from recreating uncertain assignments. Five replay IDs were excluded:

| Replay ID | Reason |
| --- | --- |
| 922559 | An 810-second game ends before the previously linked Arcade lobby; no verified alternative was found. |
| 597925 | Zero-duration recording. |
| 606971 | Zero-duration recording. |
| 1060158 | A 428-second partial recording versus a 2,246-second Arcade game; assignment deferred. |
| 860843 | A 48-second incomplete recording. |

These are source records, not deleted games. Releasing an exclusion requires reviewing the replay and removing its exclusion row; matching can then consider it again. The exclusion FK cascades if the source replay is later deleted.

Reconciliation removed 1,994 stale/ineligible `CombinedReplays` rows and updated 29 mode values. No additional missing source rows needed insertion. The full ratings calculation completed successfully at `2026-12-05T22:45:30Z` in 8.95 minutes, processing 9,751,673 input records and publishing the ratings and count tables together.

Post-publication verification:

- 508,700 one-to-one links; zero orphan links, repeated dsstats IDs, or repeated Arcade IDs. Both unique indexes and both cascading foreign keys are installed.
- All 2,019 reviewed assignments match the repair plan; all 2,006 discarded records are absent and contribute no remaining replay-rating rows.
- 500,481 persisted count summaries for 500,481 players. Totals: 6,011,417 dsstats participations, 53,911,206 Arcade participations, and 2,968,155 matched participations. These totals count player participation, not unique games.
- Zero invalid count bounds, including `MatchedReplayCount > ArcadeReplayCount`. Five sampled profiles, including corrected identities and the previously inflated player 3903, agree exactly with source-table counts. Player 3903 now has 3,305 matched replays versus 3,461 Arcade replays.
- All five exclusions remain unmatched. No stale `CombinedReplays` rows, staging/old rating tables, or temporary restore databases remain. MySQL redo logging is enabled.
- All-category rated player participations increased from 55,139,991 to 55,336,935, consistent with removing stale links that previously suppressed real Arcade games, while also removing duplicate dsstats games.

Validation for the exclusion change: 685 tests passed, with four existing parser skips; the PostgreSQL migrations project also compiled. Operational logs, the exact repair plan, before-change row audits, and resulting verification are stored under `C:/Users/pax77/.codex/visualizations/2026/12/05/01a247f5-949c-7302-a498-3c6f6d70abcc/dev-cleanup/`. These row audits are not a replacement for the user's recovery dumps.
