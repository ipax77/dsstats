# Replay timing and sharing

This implementation follows the [rollout proposal](replay-start-and-sharing-PLAN.md).
Existing recording URLs, hash buckets, gameplay duration, participation times
and chronological ordering continue to use the previous contracts.

## Configuration

| Host | Key | Default | Effect |
|---|---|---|---|
| API | `dsstats:MergeHeaderReplays` | false | Enable the seeded header comparison and reject conflicting reliable starts, including known aliases. |
| API | `dsstats:MergeSeededReplays` | false | Existing seeded rule for legacy evidence. |
| API | `dsstats:MergeFallbackReplays` | false | Existing fallback rule. V2 timing remains observational. |
| API | `dsstats:ReplayTiming:HeaderSeconds` | 15 | One limit for the full header range. |
| API | `dsstats:ReplayTiming:ArcadeSeconds` | 60 | Audit independently verified Arcade estimates. |
| API | `dsstats:ReplayTiming:LegacySeconds` | 90 | Audit signed differences. The existing matcher keeps its original windows. |
| API | `dsstats:ReplayMetadataSync` | false | Accept authenticated metadata batches of up to 50. Enabled in Development. |
| Web and PWA | `ReplaySharing:WebOrigin` | https://dsstats.pax77.org | Origin for V1 links. Both use http://localhost:5261 in Development. |
| PWA | `ReplaySharing:Enabled` | false | Show actions for eligible acknowledged recordings. |
| PWA | `ReplaySharing:Backfill` | false | Show the manual Settings action. |
| PWA | `ReplaySharing:MetadataSync` | false | Offer the separate metadata opt-in. |

The PWA development settings turn on the three UI switches.
Keep cross-hash merging off during measurement. A
repeated digest across separately accepted IDs becomes ambiguous, including
during observation. Use a disposable database for trials. Disabling a rule
does not split merged games or clear an ambiguity.

The parser accepts Faster speed when both speed fields agree, with positive
build and loop count. The current safety cap is 12 hours. The server allows
one second for gameplay rounding and recomputes timing from the recording end.
The selected recording owns its length. A separate start origin identifies
the best evidence. When no start is stored, the legacy estimate subtracts the
gameplay duration from `Gametime` on read. Only games with a recorded winner
(`WinnerTeam` 1 or 2) subtract four additional seconds.
The adjustment reflects the median gap in one player's EU and NA replays.
Players who leave sooner may have shorter delays. Header and Arcade summary
starts use their own elapsed times without this adjustment.

V1 accepts six distinct, complete ToonIds and a known unsigned 32-bit seed.
The supported titles are Direct Strike and Direct Strike TE, case-insensitive.
See [the frozen byte layout](../common/dsstats.shared/MatchHashV1.cs) and
[the vectors](../tests/dsstats.tests/ReplaySharing.Tests.cs). The V1 URL
resolves through `GET api10/Replays/match/v1/{digest}`. Private open InHouse
sessions are suppressed. InHouse uploads alone do not publish share keys.
An ordinary successful POST acknowledges the exported hashes. Playback
packages acknowledge only the returned subset. Local receipt state never
proves an individual upload finished importing.

## Storage and recovery

Apply the provider's ReplayStartAndSharing migration before starting these
writers. MySQL uses one instant ALTER on Replays. PostgreSQL also has a
separate PostgreSqlModelParity migration because earlier model changes
blocked EF migration validation. Review its upload job indexes and columns,
player scan counts, spawn special values, MAUI folders and patch tables
separately. Follow the [backup and downgrade policy](../../DEPLOY.md#ef-migration-and-downgrade-policy).
A schema downgrade drops the new evidence, mappings and pending work.

Every cooperating server importer takes the same database row lock before
reading identities. Do not mix old and new writers during cutover. The
lock serializes identity decisions across instances. Inspect contention
before increasing worker count. An accepted recording can share a bucket
with another recording, so evidence uses hash and exact UTC ticks.
For older games without a selected recording, the importer checks the
canonical hash, gameplay duration and end time across the batch and stored
history. It selects only a unique match. A whole-second game end uses
MySQL's nearest-second rounding (half up). A stored fractional end requires
exact ticks. This comparison never changes the recording key.
A matching sidecar replaces an older one. An upgrade without a sidecar
keeps the existing playback until a matching replacement arrives.
Recent gameplay revisions queue preliminary ratings at commit. A recovery
worker retries every 15 seconds. Historical corrections still need the
regular full rebuild.

## Local review and maintenance

### MAUI

| Build | API | Website | Database | Optional filename override |
|---|---|---|---|---|
| Debug | http://localhost:5279 | http://localhost:5261 | `dsstats4.dev.db` | `DSSTATS_MAUI_DEBUG_DATABASE` |
| Release | https://dsstats.pax77.org | https://dsstats.pax77.org | `dsstats4.db` | `DSSTATS_MAUI_RELEASE_DATABASE` |

Set either environment variable before launching MAUI to select a different
`.db` filename in the app data directory. The two filenames must differ.
Settings shows the active file used for imports, backups and restores.
Each file has its own replay library, settings, upload flags and metadata
history. Debug starts empty on first use and leaves the existing Release file
in place. Both use the same `DsstatsContext` and SQLite migrations.

Under **Settings → Backfill replay metadata**, select **Check eligibility**
and **Start backfill**. For moved files, choose a folder containing the
original filenames. MAUI verifies each recording before filling missing
metadata. Pausing or leaving Settings keeps completed work. Check eligibility
again to resume. Cancel clears the checkpoint and keeps completed updates.

For games without an upload acknowledgement, use **Upload Replays** after
backfill. For previously uploaded games, enable the separate metadata option
to send the recording hash, UTC end time, seed and recording length to the
selected API. Use **Sync pending metadata** to retry without rereading files.
The server must confirm the update before the app offers a newly recovered
share link.

### File audit

The read-only file audit accepts a directory of original or compressed files.

```powershell
dotnet run --project src/cli/dsstats.inspect -- --duplicates src/tests/dsstats.tests/testdata
```

For a restored MySQL copy, set `DSS_REPLAY_MAINTENANCE_CONNECTION` explicitly.
Run the audit first. Each command accepts a run GUID and the last completed
replay ID, initially zero. Save each printed checkpoint and reuse that ID
and run GUID to resume. Each page rechecks the database. The commands below
show the available operations. Choose the relevant operation for the review.

```powershell
$run = [guid]::NewGuid()
dotnet run --project src/cli/dsstats.inspect -- --duplicates --maintenance audit $run 0
dotnet run --project src/cli/dsstats.inspect -- --duplicates --maintenance shares $run 0
dotnet run --project src/cli/dsstats.inspect -- --duplicates --maintenance raw $run 0 <original-directory>
dotnet run --project src/cli/dsstats.inspect -- --duplicates --maintenance arcade $run 0
dotnet run --project src/cli/dsstats.inspect -- --duplicates --maintenance restore $run 0
```

Only `audit` is read-only. `shares` examines repeated seeds across page
boundaries before publishing and records competing IDs. The raw pass uses
available original files. Arcade enrichment requires unique seed evidence
on both sides plus a matching region, mode and full roster. The restore
pass uses recorded before/after values and skips superseded writes. Share
reservations remain in place. A restored replay must still reproduce its
digest to resolve. Mydsstats uses the same audit and restore mechanism via
`POST api10/Upload/metadata/{runId}`. An alias without verifiable original
timing is skipped. No background scan starts when settings change.

## Validation scope

Local tests use synthetic timing for 11317 and a real 10912 recording for
raw decode, header-only recovery and V1. Local MySQL concurrency tests use
`DSS_REPLAY_TEST_MYSQL` with a migrated disposable `replay_test` database
on 127.0.0.1. The opt-in test inserts synthetic matches. Two independent
API processes were also exercised against an isolated MySQL 8.4 container.

### Local rehearsal on 16 December 2026

- The .NET suite passed 840 tests with four skips. All 132 IndexedDB project
  tests passed. Upgrade and downgrade checks covered MySQL 8.4, PostgreSQL
  18 and in-memory SQLite.
- Two API processes accepted eight uploads for one synthetic match. The
  final replay had six uploader flags and two current ratings, including
  when a 100-replay batch ran concurrently. The historical share pass added
  205 mappings and added zero on a second pass.
- Headless Chromium at 390 pixels verified local URL generation, clipboard
  copy, a pending page resolving in place, reload and separate opt-in sync.
  An inventory of 10,000 synthetic rows took about two seconds. A paused
  scan retained its checkpoint across reload and responded to cancellation
  after resume. This measures inventory time only.

The local fixtures do not establish production clock-skew tolerances. Before
rollout collect independent early, victory, observer and delayed saves,
review historical collisions and false positives on a restored snapshot,
measure p95 and lock contention at representative load, verify backup
recovery and try device sharing on physical phones. Keep the experimental
controls off until those checks are reviewed.
