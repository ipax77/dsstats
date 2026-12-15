# SC2Arcade v2 replay matching

**Status** — Verified on the live US and EU lobby endpoints on 15 December
2026. Collection and matching changes in dsstats are still proposed.

## Goal

Use the optional SC2Arcade `randomSeed` to distinguish repeated Direct Strike
games with the same players. Keep historical matching working when either
source lacks a seed. Avoid downloading an S2GS file just to identify a game.

[Talv's reply](https://github.com/sc2-arcade-watcher/sc2arcade-issue-tracker/issues/6#issuecomment-7680081002)
confirms that the four bytes of S2GS `m_seed`, read as an unsigned big-endian
integer, match the replay's lobby seed. Seeds can collide and the API offers
no lookup by seed.

## Live API check, 15 December 2026

The [rollout confirmation](https://github.com/sc2-arcade-watcher/sc2arcade-issue-tracker/issues/6#issuecomment-7728518378)
reports that summary processing began exposing `randomSeed`, `durationSeconds`
and `lobbyMode` on 13 December in EU, US and KR and on 14 December in CN.
These fields remain optional. Older summaries and matches still awaiting
summary processing can lack them.

On 13 December, a sample of 50 [US matches](https://sc2arcade.com/api/v2/maps/1/208271/matches?limit=50)
and 50 [EU matches](https://sc2arcade.com/api/v2/maps/2/140436/matches?limit=50)
contained no seeds. On 15 December, one page per region using the
[crawler's query](src/server/sc2arcade.crawler/CrawlerService.cs) returned
all three fields under `items[].match.match` for every lobby with
`match.state == "match"` in the sample.

| Direct Strike map | Concluded lobbies | Matched lobbies | With all three fields | Seeds above 2,147,483,647 |
| --- | ---: | ---: | ---: | ---: |
| [US 208271](https://sc2arcade.com/api/v2/maps/1/208271/lobbies?state=concluded&order=desc&include=roster,match&limit=50) | 50 | 18 | 18 | 9 |
| [EU 140436](https://sc2arcade.com/api/v2/maps/2/140436/lobbies?state=concluded&order=desc&include=roster,match&limit=50) | 50 | 7 | 7 | 4 |

For one lobby per region, the downloaded [S2GS summary](https://github.com/sc2-arcade-watcher/sc2-file-format-docs/blob/main/s2gs.md)
passed the SHA-256 check against the match hash. In both cases the API seed
equaled the unsigned big-endian `m_seed` and `durationSeconds` equaled
`m_simulationTime` without scaling.

| Lobby | API and S2GS seed | API and S2GS seconds | Lobby close to match end |
| --- | ---: | ---: | ---: |
| [US 21561094](https://sc2arcade.com/lobby/1/1782861089/21561094) | 2,710,100,845 | 1,178 | 1,207 s |
| [EU 13093572](https://sc2arcade.com/lobby/2/1786081564/13093572) | 4,008,285,241 | 214 | 245 s |

## Duration check, 13 December 2026

**Use the raw seconds as supporting evidence for matching.** All 16 local
replay and S2GS pairs had matching seeds and speed code `Fasr`. The three
public lobby responses checked below omitted `durationSeconds` at the time,
so this comparison uses S2GS `m_simulationTime` directly.

| Sample | Games | Median absolute difference from dsstats | Within 30 seconds |
| --- | ---: | ---: | ---: |
| US/EU Standard and Commanders | 7 | 15 s | 6 |
| EU Brawl Commanders | 6 | 13.5 s | 6 |
| EU Direct Strike TE | 3 | 11 s | 2 |
| All pairs | 16 | 13.5 s | 14 |

Dividing by 1.4 increased the median absolute difference to 235 seconds.
The [replay parser](src/common/dsstats.parser/DirectStrike/Sc2DirectStrikeParser.cs)
uses objective destruction when available, otherwise the longest player
duration. The [crawler](src/server/sc2arcade.crawler/ArcadeReplayConverter.cs)
uses rounded elapsed seconds from lobby close to match end. Three paired
games had public lobby timestamps available for a direct comparison.

| Lobby | Replay seconds | Summary seconds | Lobby estimate in seconds |
| --- | ---: | ---: | ---: |
| [EU 11854694](https://sc2arcade.com/lobby/2/1786081564/11854694) | 623 | 630 | 649 |
| [EU 11856117](https://sc2arcade.com/lobby/2/1786081564/11856117) | 985 | 1,014 | 1,050 |
| [US 21168730](https://sc2arcade.com/lobby/1/1782861089/21168730) | 1,304 | 1,309 | 1,313 |

One Commanders game lasted 1,891 seconds in dsstats and 2,133 seconds in
the summary. The summary end was 267.5 seconds after replay `Gametime`.
Comparing estimated starts (`endedAt - durationSeconds` versus
`Gametime - replay.Duration`) reduced that gap to 25.5 seconds. Across
the 13 non-TE pairs, the largest estimated start difference was 44 seconds.
This sample includes only one Commanders game and no Heroic Commanders games.

- [ ] Compare estimated starts and duration differences as tie-breakers for
  repeated rosters. Measure both on a larger sample of seed-confirmed pairs.
  A duration discrepancy alone should never rule out a match.
- [ ] Keep rating eligibility unchanged while measuring how many games cross
  the [MySQL combined replay cutoff](src/server/dsstats.migrations.mysql/Migrations/20250827151815_CombinedReplays.cs)
  of more than 300 seconds. All 16 paired games exceeded five minutes.
  Check late updates separately because the procedure uses `INSERT IGNORE`.

## 1. Extend the existing summary table

Rename `ArcadeReplayS2gsHashes` to `ArcadeReplaySummaries` in place. Each
Arcade replay can have zero or one summary. Keep the `ArcadeReplays` table,
its unique lobby key `(RegionId, BnetBucketId, BnetRecordId)` and its
existing duration estimate unchanged. Ratings continue to use that estimate.

| Summary column | Type | Meaning |
| --- | --- | --- |
| `ArcadeReplayId` | `int` | Existing primary key and foreign key to `ArcadeReplays`, with cascade delete |
| `Hash` | Required 32-byte binary | Existing S2GS hash |
| `RandomSeed` | `long?` | Unsigned 32-bit seed, stored like the uploaded `Replay.RandomSeed` |
| `DurationSeconds` | `int?` | Raw summary duration in seconds |
| `EndedAt` | `DateTime?` | UTC match end time, available even before summary processing |
| `LobbyMode` | Nullable enum | Public, private, matchmade or unknown. Null means the field was absent or null. |

- [ ] Add MySQL, PostgreSQL and SQLite migrations and update their snapshots.
  Preserve every existing ID and hash, leaving the four new columns null.
  Leave replays without a hash row untouched.
- [ ] Rename the entity to `ArcadeReplaySummary`, the navigation to
  `ArcadeReplay.Summary` and the DbSet to `ArcadeReplaySummaries`.
  Preserve the optional one-to-one mapping in `DsstatsContext`.
- [ ] Extend `sc2arcade.crawler/V2Lobby.cs` to read `match.match.randomSeed`.
  Accept integers from 0 through 4,294,967,295. Preserve zero. Treat missing
  and null values as unknown. Report invalid values and ignore the invalid
  field without discarding an otherwise valid lobby.
- [ ] Read `durationSeconds` and `lobbyMode` from the same match object.
  Pass them, the seed and the already parsed `endedAt` through
  `ArcadeReplayConverter`, `ArcadeReplayDto` and `ArcadeReplayDtoMapper`.
  Keep the DTO's `S2gsHash` representation and map it to `Summary.Hash`.
  Keep `CreatedAt` as lobby creation time and derive `GameMode` from the
  Direct Strike variant independently of `LobbyMode`.

## 2. Handle late summaries and repeated imports

- [ ] Extend `ArcadeReplayImportBatch.PrepareAsync` to merge complementary
  fields by lobby key, including duplicates in a single batch. Insert a
  summary when a hash first arrives, even if all optional fields are null.
  For an existing summary, fill each missing field independently. Preserve
  known values on later incomplete responses. Log conflicts with the lobby
  key for review and never combine data from different hashes.
- [ ] Apply the same rules in `ImportService.Arcade.cs` and the backfill
  tool's `ArcadeArchiveImporter.cs`. Update the explicit summary SQL to
  handle both inserts and updates, including batches with no new replays.
  Keep dry runs read-only and make repeated imports idempotent.
- [ ] Reconsider unlinked games when a later crawl fills a missing seed.
  `MatchWithNewArcadeReplays` currently selects by original import time, so
  a seed-only update can be missed. Pass affected IDs or bounded game-time
  ranges to the matcher after saving. Preserve the original `Imported` value.
  Check the equivalent path when a duplicate upload supplies a missing seed.

## 3. Use the same candidate rules in every matching path

Update `ReplayMatchDto` and all projections in `RatingService.Arcade.cs`.
Use a left join through `ArcadeReplay.Summary` to read `RandomSeed`,
`EndedAt` and `DurationSeconds` so replays without summaries remain eligible.
Share candidate selection across new uploads, new Arcade imports and explicit
historical recovery. Preserve exclusions, existing links and one-to-one
matching. Keep the current full region/realm/profile-ID roster check and
12-hour candidate window.

| Evidence within the candidate set | Proposed decision |
| --- | --- |
| Both seeds known and different | Reject the pair, even if it has the closest timestamp. |
| Both seeds equal | Prefer a compatible Direct Strike map, region and mode with matching players and consistent timing over a candidate with a missing seed. |
| Either seed missing | Use the existing time, roster and mode scoring for remaining eligible candidates. |
| Several equally plausible seed matches | Leave the game unlinked and count it for review. |

- [ ] Verify map identity through the crawler's regional map checks and
  confirm what time uploaded `Gametime` represents against paired replays.
  Compare `endedAt` with a verified replay end time. Measure observed offsets
  before choosing a tighter tolerance. Keep the existing lobby-time fallback
  for older records.
- [ ] Evaluate seeded pairs before fallback pairs so an earlier unseeded
  candidate cannot claim a stronger match in the same batch. Check collisions
  in both directions. Never link on the seed alone.
- [ ] If late data contradicts an existing link, report it for review.
  Leave existing links and ratings unchanged.

## 4. Verify and roll out

- [ ] Add crawler fixtures for absent, null, zero, `2^31`, `2^32 - 1`,
  malformed and out-of-range seeds. Include a later response for the same
  lobby with a populated seed and player results. Check raw duration, UTC
  end time and the distinction between absent and unknown lobby modes.
- [ ] Test the SQLite migration with and without existing hash rows. Verify
  IDs, hashes, null defaults, one-to-one uniqueness and cascade delete.
  Review MySQL and PostgreSQL migration SQL for preservation of existing data.
- [ ] Test both import paths with hash-only inserts, partial updates, duplicate
  lobbies, conflicting hashes and repeat imports. Verify archive dry runs
  write nothing and enrichment leaves `Duration` and `Imported` unchanged.
- [ ] Test repeated rosters, mismatches, collisions, missing seeds, exclusions,
  existing links and delayed updates in both incremental paths and historical
  recovery. Confirm that old fixtures produce the same links without seeds.
- [ ] Run `dotnet build src/server/server.sln` and
  `dotnet test src/tests/dsstats.tests/dsstats.tests.sln`.
- [ ] Pause archive imports and deploy the table rename with the updated
  collector using the [server migration bundle](DEPLOY.md#ef-migration-and-downgrade-policy).
  Resume imports with the updated tool. Older binaries expect the original
  table name. Plan rollback before deployment because dropping the four
  new columns loses collected data.
- [ ] Track coverage and delayed seed updates by region. Compare proposed
  links with the current matcher on a read-only sample of paired US and EU
  games. Inspect disagreements before enabling new matching decisions.
  Keep historical recovery separate from routine rating rebuilds.

## Follow-up work

- Evaluate how lobby visibility affects matching. Check whether
  summary-provided player results improve winner coverage under existing rules.
- Keep S2GS hashes for optional Sc2Depot.NET analysis. Depot retention is
  promising but unguaranteed. Bulk downloads, score-screen data, build orders
  and automatic repair of historical links are outside this plan.
