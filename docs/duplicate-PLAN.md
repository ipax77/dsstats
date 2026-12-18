# Replay identity and duplicate detection

**16 December 2026 · Implemented locally, pending deployment and validation**

The [proposed next phase](src/docs/replay-start-and-sharing-PLAN.md) covers
game start estimates, near-simultaneous uploads, historical enrichment and
Mydsstats share links. It is separate from the implementation described here.

Keep the first persisted public hash and database ID for a game. Resolve additional
recordings at import time. A longer recording can improve the game without breaking
links, votes, or InHouse sessions. Historical reconciliation is read-only.

## Why the existing hashes stay

| Value | Meaning | Use |
| --- | --- | --- |
| `ReplayId` | Internal primary key | All dependent data |
| `ReplayHash` | SHA-256 of title, three-minute UTC bucket and position-ordered ToonIds and races | Stable public links, client storage, upload receipts and sidecar manifests |
| `Replay.CompatHash` | SHA-256 of mode, region and ordered player names and full ToonIds | Indexed candidate lookup |
| Parser `ReplayDto.CompatHash` | Gameplay snapshot assembled from player fingerprints | The server recomputes its own candidate key when mapping the DTO |
| `ReplayPlayer.CompatHash` | Player identity and early gameplay snapshot | Retained for compatibility. Short or differently decoded recordings can lack comparable snapshots |
| `RandomSeed` | Optional unsigned 32-bit lobby seed stored in a nullable long | Strong corroborating evidence, including zero |

The recording timestamp is an end time. Two observers can straddle a bucket
boundary or leave at different times. A roster can also play several games in
quick succession. The old cleanup grouped matching candidate hashes within
90 seconds, then deleted shorter recordings. Its separate realm pass scanned
historical years. Neither checked seed conflicts. Replacing a game by deletion
also changed its ID and could remove dependent rows.

The [Arcade investigation](src/docs/arcade-match-PLAN.md) established the
relationship between the replay lobby seed and S2GS `m_seed`. Import uses the
seed already in the upload. The audit compares linked Arcade summaries
independently. No S2GS download or change to Arcade rating eligibility is required.

## Backup evidence

The 16 December backup contained 11,591 compressed uploads and nine raw
recordings. All 11,600 inputs were readable. The DTO-only investigation excluded
8,028 invalid entries and found 188,798 valid entries, 120,504 public hashes,
117,375 candidate hashes and 3,389 seeded entries covering 392 public hashes.
Seven raw recordings overlapped an uploaded hash.

The implemented audit includes the raw files. It keeps the longest recording per
hash and fills missing seeds from compatible retries before comparing games.

| Observation | Count |
| --- | ---: |
| Valid recordings including raw files | 188,807 |
| Public hashes | 120,506 |
| Exact repeats | 68,301 |
| Seeded recordings / seeded hashes | 3,398 / 401 |
| Different hashes with the same candidate key and ends within 90 seconds | 227 |
| Pairs passing the conservative fallback | 157 |
| Pairs the old time rule accepted that the fallback leaves separate | 70 |
| Possible early leavers for review | 40 |
| Same candidate key with differing known seeds within 12 hours | 11 |
| Cross-hash pairs confirmed by equal seeds | 0 |

All sampled ma3.2.0, myds3.2.0 and ser3.2.0 entries included seeds. Repeated
uploads account for much of the apparent coverage. The sample cannot establish
the precision of cross-hash seed matching. The pair counts are review candidates.
The initial all-recordings comparison found 41 possible leaver pairs. Selecting
one representative per public hash reduces this to 40.

## Server decisions

1. Probe indexed public hashes. If every recording is unchanged and supplies
   no uploader, seed or playback enrichment, finish after one query.
2. Resolve known aliases and probe indexed candidate hashes and non-null
   region/seed pairs. Compare recordings within the batch and against stored
   games using the same rules. Search up to 12 hours either side.
3. Reject out-of-range seeds. Conflicting known seeds prevent a match.
   For an occupied public hash or alias, hold the conflicting recording out of
   import, persist a diagnostic in `ReplayImportConflicts` and retain the original.
   Source references identify the upload job, raw job, package or InHouse session.
   A hash-only manifest cannot assign playback between conflicting seeds.
4. Accept compatible exact hashes and aliases. For different hashes require
   matching region, game mode, TE status and complete ordered ToonIds including
   realms. Equal known seeds qualify when the ends **or** estimated starts are
   within 90 seconds. Estimate start as UTC end minus recorded duration.
5. If either seed is missing, require equal candidate key and title,
   both time differences within 90 seconds, and identical middle control through
   the shorter history, including the first team and at least three changes.
   Require equal builds except when a legacy recording has `Version = "v2"`
   and `BaseBuild = 0`. Treat that placeholder as unknown for matching only.
   In that case require identical end times, durations and **complete** middle
   histories. A shared prefix alone cannot compensate for a missing build.
   Longer end gaps with matching history and starts within 30 seconds are
   review-only. Realm discrepancies and insufficient evidence stay separate.
6. Merge only mutually unambiguous pairs under the enabled rule. Never coalesce
   two persisted IDs. In an all-new pair the ordinally smaller hash wins. Keep
   the longest recording and preserve the stored recording on a duration tie.

A serialized, transactional server import updates the existing replay and
players in place. It unions uploader flags, fills a missing seed, retains
playback if the upgrade lacks it and records alternate hashes as one-hop
aliases. It invalidates stale calculated ratings and build details. Recent
games receive preliminary ratings after commit. Older games wait for the full
rating rebuild. Client-side import rules, upload payloads and receipts stay
compatible. Completed raw uploads and server reads return the canonical hash.

### Observation-only V2 timing rule

When exactly one build is the V2 placeholder and the other is positive,
recordings with different end times or durations can qualify as
`LegacyV2Timing`. Keep the same identity and seed checks. Both recordings
must last at least 90 seconds, both time differences must be at most 90 seconds,
and the complete middle histories must match with a known initial team and at
least three changes. Reject conflicting known winners, positions, teams or races.

Load player timings in one additional query for qualifying stored recordings.
Compare each player's refinery and tier-upgrade lists separately. A difference
at a shared index vetoes the pair. A truncated list contributes no evidence.
Identical lists must provide at least four distinct seconds across at least
two players, from second 30 through the shorter duration inclusive.

Count competing seed, fallback and timing candidates before reporting the
pair. Report a competing timing pair as `Ambiguous`. Neither merge setting
enables consolidation for this rule. Short histories and one-second
middle-control discrepancies remain outside it.

On the 16 December development import, 991 of the 1,583 previously unresolved
pairs qualified, three were ambiguous and 589 remained inconclusive. The 991
IDs matched the prior review pair for pair. This validates the implementation
against the sample. It does not establish a false-positive rate.

## Verification

Run from the repository root in PowerShell. Use a read-only MySQL account via
`DSS_AUDIT_CONNECTION_STRING`. Database ranges are half-open in UTC.

```powershell
$root = 'D:\backup\sc2dsstats\replayblobs_2026-12-16_07-45-18.tar\replayblobs'
dotnet build src/server/server.sln
dotnet test src/tests/dsstats.tests/dsstats.tests.sln
dotnet run --project src/cli/dsstats.inspect -- --duplicates $root
dotnet run --project src/cli/dsstats.inspect -- --duplicates --mysql 2026-12-01 2026-12-17
dotnet run --project src/cli/dsstats.inspect -- --duplicates --sqlite ./dsstats.db 2026-12-01 2026-12-17
dotnet run --project src/cli/dsstats.inspect -- --duplicates --benchmark legacy $root 500
dotnet run --project src/cli/dsstats.inspect -- --duplicates --benchmark server $root 500
```

Local Debug benchmark using the first 500 valid DTOs in ordinal file order,
batches of 50, isolated in-memory SQLite, both rules enabled for the server,
without ratings or sidecar decoding. Both runs retained 478 games and created
zero aliases. Peak process memory includes the sample and SQLite database.

| Importer | Initial SQL commands | Initial entries/s | Repeat SQL commands | Repeat entries/s | Peak MiB |
| --- | ---: | ---: | ---: | ---: | ---: |
| Legacy | 63,489 | 96 | 20 | 7,329 | 225 |
| Server | 63,452 | 105 | 10 | 32,894 | 247 |

The repeat pass took less than a tenth of a second. Treat throughput as
indicative. Recheck query plans, latency and memory against production-sized
MySQL data before enabling consolidation.

## Rollout checklist

- [ ] Back up the database and apply the reviewed [migration bundle](DEPLOY.md#ef-migration-and-downgrade-policy)
      before activating the API. MySQL migration `20261216080954_ReplayIdentity`
      adds the alias and diagnostic tables and an index on
      `(RegionId, RandomSeed, Gametime)`. Allow time and space for index creation.
      SQLite and PostgreSQL have corresponding migrations.
- [ ] Start with both settings below at their default of false. Exact matching,
      in-place upgrades, conflict isolation and existing alias resolution remain
      active. The scheduled job audits the last 25 hours of recording times.
      Use explicit date ranges for historical audits. No historical deletion or
      hash backfill runs.
- [ ] Observe at least seven days of candidate logs. Review disagreements, seed
      coverage by client, linked Arcade mismatches, ambiguous pairs and every
      conflict. Check the source blobs before their normal retention expires.
- [ ] Enable `dsstats:MergeSeededReplays` first after reviewing confirmed pairs.
      Validate `dsstats:MergeFallbackReplays` independently before enabling it.
      Restart the API after changing the settings. `dsstats:UseArcadeSeeds`
      controls a separate feature.
- [ ] To stop new consolidation, disable both settings and keep alias-aware
      readers and tables in place. This preserves issued links. A schema
      downgrade drops aliases and conflict evidence and cannot undo merges.
      Historical data repair requires a separate reviewed plan.
