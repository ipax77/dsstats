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

- Confirm game-speed availability with Talv before using `durationSeconds`
  for ratings. It measures simulation time. The crawler currently estimates
  elapsed time from lobby close to match end.
- Evaluate `lobbyMode` separately from the Direct Strike variant. Check whether
  summary-provided player results improve winner coverage under existing rules.
- Keep S2GS hashes for optional Sc2Depot.NET analysis. Depot retention is
  promising but unguaranteed. Bulk downloads, score-screen data, build orders
  and automatic repair of historical links are outside this plan.
