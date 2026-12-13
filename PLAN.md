# SC2Arcade v2 replay matching

**Status** — Proposed, 13 December 2026. No implementation or deployment yet.

## Goal

Use the optional SC2Arcade `randomSeed` to distinguish repeated Direct Strike
games with the same players. Keep historical matching working when either
source lacks a seed. Avoid downloading an S2GS file just to identify a game.

[Talv's reply](https://github.com/sc2-arcade-watcher/sc2arcade-issue-tracker/issues/6#issuecomment-7680081002)
confirms that the four bytes of S2GS `m_seed`, read as an unsigned big-endian
integer, match the replay's lobby seed. The API will return the decoded number
after processing the summary. Availability will vary by region and match age.
Seeds can collide and the API offers no lookup by seed.

On 13 December, a sample of 50 [US matches](https://sc2arcade.com/api/v2/maps/1/208271/matches?limit=50)
and 50 [EU matches](https://sc2arcade.com/api/v2/maps/2/140436/matches?limit=50)
contained no seeds. Verify the nested match in the **lobby** response used by
the crawler when the fields appear. The standalone match endpoint is useful
for comparison.

## Duration check, 13 December 2026

**Use the raw seconds as supporting evidence for matching.** All 16 local
replay and S2GS pairs had matching seeds and speed code `Fasr`. The three
public lobby responses checked below still omitted `durationSeconds`, so
this comparison uses the S2GS `m_simulationTime` field identified by Talv.
Verify that the API returns the same integer after rollout.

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

- [ ] Store the optional raw summary duration separately from `Duration`,
  including on repeat imports. Keep the existing estimate for legacy rows.
- [ ] Compare estimated starts and duration differences as tie-breakers for
  repeated rosters. Measure both on a larger sample of seed-confirmed pairs.
  A duration discrepancy alone should never rule out a match.
- [ ] Keep rating eligibility unchanged while measuring how many games cross
  the [MySQL combined replay cutoff](src/server/dsstats.migrations.mysql/Migrations/20250827151815_CombinedReplays.cs)
  of more than 300 seconds. Every sampled game exceeded five minutes.
  Check late updates separately because the procedure uses `INSERT IGNORE`.

## 1. Capture the seed and match end time

- [ ] Extend `sc2arcade.crawler/V2Lobby.cs` to read `match.match.randomSeed`.
  Accept integers from 0 through 4,294,967,295. Preserve zero. Treat missing
  and null values as unknown. Report invalid values and ignore the invalid
  field without discarding an otherwise valid lobby.
- [ ] Pass the seed and the already parsed UTC `endedAt` through
  `ArcadeReplayConverter`, `ArcadeReplayDto` and `ArcadeReplayDtoMapper`.
  Retain `CreatedAt` as lobby creation time and keep collecting `S2gsHash`.
- [ ] Add nullable `RandomSeed` and `EndedAt` to `ArcadeReplay`. Use `long?`
  for the seed to match the existing uploaded `Replay.RandomSeed` and support
  all providers. Add MySQL, PostgreSQL and SQLite migrations and snapshots.
  Leave historical values null. Keep the existing unique lobby key
  `(RegionId, BnetBucketId, BnetRecordId)`.

## 2. Handle late summaries and repeated imports

- [ ] Extend `ArcadeReplayImportBatch.PrepareAsync` to merge complementary
  fields by lobby key, including duplicates in a single batch. Fill missing
  seeds, end times and hashes independently. Preserve known values on later
  incomplete responses. Log conflicting values with the lobby key for review.
- [ ] Apply the same rules in `ImportService.Arcade.cs` and the backfill
  tool's `ArcadeArchiveImporter.cs`, including its explicit SQL column list
  and early return when there are no new rows. Keep dry runs read-only and
  make repeated imports idempotent.
- [ ] Reconsider unlinked games when a later crawl fills a missing seed.
  `MatchWithNewArcadeReplays` currently selects by original import time, so
  a seed-only update can be missed. Pass affected IDs or bounded game-time
  ranges to the matcher after saving. Preserve the original `Imported` value.
  Check the equivalent path when a duplicate upload supplies a missing seed.

## 3. Use the same candidate rules in every matching path

Update `ReplayMatchDto` and all projections in `RatingService.Arcade.cs`.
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
  lobby with a populated seed and player results.
- [ ] Extend SQLite import and migration tests for existing rows, new rows,
  seed-only updates, hash-only updates, conflicts, dry runs and repeat imports.
  Verify generated migration SQL for MySQL and PostgreSQL.
- [ ] Test repeated rosters, mismatches, collisions, missing seeds, exclusions,
  existing links and delayed updates in both incremental paths and historical
  recovery. Confirm that old fixtures produce the same links without seeds.
- [ ] Run `dotnet build src/server/server.sln` and
  `dotnet test src/tests/dsstats.tests/dsstats.tests.sln`.
- [ ] Deploy the nullable schema and collection changes first. Track coverage
  and delayed seed updates by region. Compare proposed links with the current
  matcher on a read-only sample of paired US and EU games. Inspect disagreements
  before enabling new matching decisions. Keep historical recovery separate
  from routine rating rebuilds.

## Follow-up work

- Evaluate `lobbyMode` separately from the Direct Strike variant. Check whether
  summary-provided player results improve winner coverage under existing rules.
- Keep S2GS hashes for optional Sc2Depot.NET analysis. Depot retention is
  promising but unguaranteed. Bulk downloads, score-screen data, build orders
  and automatic repair of historical links are outside this plan.
