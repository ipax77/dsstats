# PAX Arcade matching investigation

Investigated on 2026-12-06 (Europe/Berlin), against local development MySQL
`localhost:9801/dsstats10`. Player: PAX, `226401x2x1`, database player ID `12`.
Production was not changed.

## Findings

The persisted profile counts agreed with the source tables:

| Source | Before recovery |
| --- | ---: |
| Uploaded dsstats replays | 12,837 |
| Arcade replays | 3,880 |
| Linked replays | 2,730 |
| Arcade coverage | 70.36% |

Of the 1,150 unlinked Arcade games, 1,125 had an unlinked dsstats recording
within 12 hours with the **same complete region/realm/profile-ID roster**.
All those candidates agreed on game mode. For 1,123 games there was exactly
one dsstats candidate; two games had competing recordings. Two of the unique
pairs disagreed on team membership, even after allowing team-number reversal.

The other **1,121 pairs were unique in both directions**, including consideration
of already-linked records. Their source metadata and current links were
revalidated in a serializable transaction before inserting the new links.
No source replays were edited or deleted; no existing link or exclusion was
changed. This recovers 97.48% of the original gap and yields **3,851 / 3,880
(99.25%)** linked Arcade games.

Most of the gap was historical: 1,078 candidate dsstats records were imported
on 2026-05-11. The current database cannot establish why matching missed each
record at its original import time; that requires historical job logs.
It does establish that the normal full rating rebuild could not heal the gap:
`GetArcadeMatches()` called `MatchNewDsstatsReplays()` with its default 24-hour
import cutoff. Records missed during an outage, failed job, or historical
backfill could remain unmatched indefinitely. The crawler already calls
`MatchWithNewArcadeReplays()` after crawling; that path is not absent.
The cutoff is on **import time**, not game time: historical games uploaded
today are eligible for incremental matching. The cutoff explains why a missed
match is not retried later, but does not establish why its original matching
attempt missed it. The historical cause remains unproven.

Other problems found in the matcher:

- The explicit full scan required six players, duration over 300 seconds, and
  a known winner. Among the 1,125 exact-roster candidates, 31 had durations at
  or below 300 seconds and another four had unknown winners. Matching source
  records should not depend on rating eligibility.
- Full-scan paging used only `Gametime > lastTimestamp`. Games sharing the
  timestamp at a 5,000-row boundary could be skipped.
- Refreshing the Arcade cache queried from the replay timestamp, dropping the
  preceding lobby window after gaps. The fixed 25,000-row limit also meant
  cache coverage was inferred from row count rather than a complete time range.
- Candidate selection considered the whole prefetched cache without enforcing
  a per-replay time window. A repeated roster far away could be selected.
- The roster key used only numeric profile IDs, conflating regions and realms.

## Code changes

Daily/full rating rebuilds retain `MatchNewDsstatsReplays()` and its import-time
window. The initial change to run a full historical scan during every rating
rebuild was reverted because its daily cost was not justified or benchmarked.
`FindSc2ArcadeMatches()` remains available for explicit historical recovery.
That recovery pass starts at actual Arcade coverage, excludes already-linked and
explicitly excluded source records, and pages by `(Gametime, ReplayId)`.
It no longer applies rating eligibility filters. Hourly/incremental entry
points retain their import-window behavior.

Arcade candidates are prefetched by a complete bounded time range and indexed
by full roster identity. Every refresh includes the look-behind window, and
candidate selection enforces the existing intended 12-hour tolerance in both
directions. Empty windows do not end the full scan. Existing one-to-one
constraints, process locking, and persistent exclusions remain in effect.
Saved links are detached between batches to avoid retaining the whole recovery
in EF's change tracker. Full-scan logging now reports cumulative totals.

This changes candidate discovery and historical recovery, not the existing
score formula. Repeated rosters, conflicting recordings, legacy timestamps,
and bad source metadata still require care; the matcher does not independently
prove the correctness of old links or reassign them. Production-scale runtime
of the revised full historical pass has not been benchmarked; it is not part
of normal daily matching.

## Rerunning the live crawl

After an interrupted crawl, send an authenticated POST with an empty body.

```http
POST /api10/Admin/trigger-arcade-crawl
Authorization: <value of dsstats:AdminAuth>
```

The API starts a fresh NA and EU crawl from the newest lobbies back to UTC
midnight five days ago. It checks existing lobby keys, imports missing games
and matches new results to uploads. Duplicate cleanup and the full rating
rebuild remain on their normal schedule. Avoid starting a manual run close
to 03:30 UTC because the scheduled job skips its run if the lock is held.

HTTP `200` with `{"started":true}` confirms acceptance. Check the two
`SC2Arcade crawl finished` log entries for `stopReason=DateCutoffReached`
and `requestFailures=0`. A regional error can stop both regions even when
the background task returns normally.

HTTP `409` reports `already running` when an Arcade job holds the lock or
`crawling disabled` when `SC2Arcade:CrawlEnabled` is false. An invalid or
missing key returns `401`. The usual admin rate limit applies.

## Running recovery through the admin API

Send an authenticated POST with no request body:

```http
POST /api10/Admin/trigger-arcade-match-recovery
Authorization: <value of dsstats:AdminAuth>
```

The endpoint uses the existing admin rate limit and returns `200` with
`{"started":true}` when it accepts the run, `409` if an Arcade job is already
running, or `401` if the admin key is missing/incorrect. Acceptance is not a
completion result. Like the existing admin triggers, the job runs in the API
process; monitor server logs for `Arcade match recovery completed.` or
`Arcade match recovery failed.`

The job calls `FindSc2ArcadeMatches()`, then `CreateRatings()` to publish ratings
and coverage counts consistently. It holds the shared Arcade job lock across
both phases, excluding other recovery, calculation, and scheduled Arcade jobs.
It does not crawl or run duplicate-deletion maintenance. Existing links and
matching exclusions are respected. Daily rating rebuilds still use incremental
matching; this endpoint is for an explicit historical recovery run.

## Remaining 29 games

Detailed IDs, timestamps, and candidate differences are in
[pax-arcade-unmatched.json](pax-arcade-unmatched.json).

| Reason left for review | Games |
| --- | ---: |
| Same numeric player IDs, but realm metadata differs | 10 |
| One player identity differs, sometimes with additional realm differences | 3 |
| Same roster, different team membership | 2 |
| Two competing uploaded recordings | 2 |
| No sufficiently similar uploaded roster found | 12 |

Six source recordings involved in the four team-conflict/competing-recording
cases were added to `ReplayArcadeMatchExclusions`, so subsequent incremental
or explicit historical passes cannot silently choose them. These are replay IDs `1119812`,
`1118751`, `1119714`, `1138075`, `1083701`, and `1118841`. Their source records
remain intact. Release an exclusion only after reviewing the original files.
The five pre-existing exclusions remain unchanged.

For the last 12, an additional database-wide search found no replay containing
at least five of the six numeric player IDs in EU realms 1 or 2, at **any**
stored timestamp. This is evidence of missing or substantially different
database records, not evidence that the player never uploaded the files.
Eight of these Arcade games are from 2021-11-30 / 2021-12-01; the others are
2021-04-23, 2021-12-02 (two games), and 2022-01-02. Re-importing or re-decoding
the original files and inspecting historical import failures is the next
step for these records. Realm corrections should likewise be established
from original replay metadata rather than weakening identity matching.

## Local recovery and validation

The local recovery deliberately applied only the 1,121 reviewed pairs.
The operational rating runner uses the pre-change rating assembly to rebuild
derived data for those links using incremental matching, which is also the
final daily behavior. It checks that link count does not change during
the rating rebuild. Ratings and coverage counts publish together through the
existing staging-table swap.

The rebuild completed in 11.87 minutes. The published PAX summary now contains
12,837 dsstats replays, 3,880 Arcade replays, and **3,851 matched replays**;
the live participation query independently returns 3,851. The stored publication
timestamp is `2026-12-05T23:18:27.557390Z` (2026-12-06 00:18:27 in Berlin).
Postflight checks found zero orphan links, zero invalid coverage bounds, and
zero linked excluded records. All 3,851 PAX links match the before/insert audit
manifests. There are 509,821 links globally and 11 exclusions; no staging/old
rating tables remain, and MySQL redo logging is enabled.

Audit exports, the exact proposal, committed-link IDs/timestamps, operational
runner, and logs are under:

`C:/Users/pax77/.codex/visualizations/2026/12/05/01a24869-8142-7e90-aeb1-935e02a03469/matching-audit/`

The committed links are recorded in `recovery/committed-links.json`; the
prior PAX links are in `recovery/before-existing-pax-links.json`. Rolling back
this recovery requires deleting only those exact inserted pairs and then
rebuilding derived ratings/counts. No replay restoration is needed because
the recovery did not delete or alter source replays. The six added exclusions
are recorded separately in `recovery/committed-exclusions.json`; removing
those rows reverses that protection.

Validation: 26 matching tests passed; the complete normal suite passed 687
tests, with seven opt-in MySQL tests and four existing parser cases skipped.
All eight MySQL tests (including the added historical-recovery test) then
passed against isolated temporary databases: 695 distinct passing tests across
these runs, with four existing parser skips. The server solution builds
successfully. It retains the existing `System.Formats.Cbor` package advisory.

After restoring incremental matching for daily rating rebuilds, all 34 targeted
matching and MySQL tests passed again. The daily-path regression verifies that
a historical game imported today is matched, an old import is not rescanned,
and an explicit full recovery subsequently links the old import idempotently.
