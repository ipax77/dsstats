# Replay start time, live imports and Mydsstats sharing

**16 December 2026 · Implemented locally · Production rollout pending**

See [implementation and validation](replay-start-and-sharing.md) for the
configuration switches, local checks and remaining release gates. The
checklist below describes rollout acceptance, including field evidence.

Extend the [replay identity plan](../../PLAN.md). Preserve existing IDs and
published links. Handle multiple recordings as they arrive, even when the
first uploader left early. For new Mydsstats shares, let each uploader and
the server independently calculate the same versioned match hash.

## What users should experience

1. Two players finish a game and upload within seconds of each other. The
   first successful import makes the game visible. The second adds its
   uploader and any better evidence to the same game.
2. A player who left five minutes early can upload before everyone else.
   The same link later shows the full result, playback and revised ratings.
   A shorter upload that arrives last cannot shorten the game.
3. For eligible games Mydsstats offers **Open online**, **Copy link** and
   **Share** after upload acceptance. Players and observers get identical
   URLs even when the length of their recordings differs. Someone opening
   a link during import can stay on that page until it resolves. Sharing
   never posts anything automatically.

## Evidence and limits

The local Direct Strike (11317) recording contains the following times.
Elapsed seconds use the parser's 22.4 loops per second for this game speed.

| Event | Game loop | Elapsed |
|---|---:|---:|
| First opposing player leaves | 8,098 | 06:01.52 |
| Last opposing player leaves | 9,975 | 07:25.31 |
| PlayerStateVictory | 9,976 | 07:25.36 |
| Planetary Fortress destroyed | 10,056 | 07:28.93 |
| Last recorded exit and header length | 14,198 | 10:33.84 |

The recording timestamp was 16:09:23 UTC. Subtracting the stored 448 seconds
gives 16:01:55. Subtracting the header length gives **15:58:49 UTC**. The
playback sidecar ended at loop 10,056. Its duration cannot recover the delay.
The [current matcher](../common/dsstats.shared/ReplayDuplicateMatcher.cs)
rejects a simulated immediate exit paired with this recording even with the
same seed. A simulated exit uses the same underlying clock. Validate with
independently saved recordings before setting production tolerances.

## 1. Capture the recording length

The replay model and corresponding DTOs would carry these fields.

| Field | Meaning and ownership |
|---|---|
| Existing `Gametime` | UTC recording timestamp for the selected recording. Keep the existing hash input and time bucket. |
| Existing `Duration` | Parsed game duration in seconds. Preserve the current objective and fallback rules. |
| Existing player `Duration` | Participation time used by the current leaver and rating rules. |
| New `RecordingDurationMs` (nullable integer) | Elapsed recording time derived from the header and verified game speed, rounded once to milliseconds. Keep it paired with the selected recording's `Gametime`. |
| New `GameStartTime` (nullable UTC datetime) | Best supported start estimate for the game. Store at millisecond precision where supported. |
| New `GameStartTimeSource` | Stable values for unknown, legacy duration estimate, Arcade summary and replay header. Unknown is the default for existing rows. |

In the [parser mapper](../common/dsstats.parser/DirectStrikeReplayDtoMapper.cs),
derive recording length from `Header.ElapsedGameLoops`. Confirm the conversion
for supported speeds and builds. Leave it absent for unknown or invalid
inputs. Calculate the estimate in UTC before rounding. Pauses, differing
client clocks and timestamp precision can still affect it.

The server validates the duration and computes the source and estimate.
Reject implausible timing evidence without losing an otherwise valid upload.
Do not grant extra trust to a client-supplied source, start time or tolerance.
Preserve zero as a valid seed. Keep new fields optional across JSON, old
blobs, sidecars, IndexedDB and local SQLite. Verify round trips through
`ReplayDtoMapper`, shared evidence, audit projections and API reads.
Keep V2 payloads compatible.

Keep the best timing independently of the best gameplay. A short recording
can supply a reliable header estimate while a longer legacy one supplies the
result. Retain the timing evidence's originating recording hash in the audit
trail. Never subtract one recording's length from another's timestamp.
For equal-quality estimates keep the existing value unless a reviewed
correction is available. Record disagreements for investigation.

### Tolerance policy

Start with server configuration by **pair of sources**. Avoid persisting a
mutable `GameStartTimeTolerance` on every replay. Record the applied rule,
threshold and observed difference in audit output. These are initial
experiments, all in seconds, with merging disabled during measurement.

| Evidence pair | Starting comparison | Decision during evaluation |
|---|---|---|
| Header and header | Absolute start difference ≤ 15 | Candidate for seeded merging |
| Header and independently confirmed Arcade summary | ≤ 60 | Corroboration |
| Either side uses a legacy estimate | Measure signed differences around the existing 90-second window | Retain existing policy and audit new claims |
| Missing or conflicting evidence | No extra tolerance | Leave unresolved |

The thresholds apply once per pair. A delayed exit can push a legacy start
several minutes late. Measure that direction separately before widening any
window. Compare distributions by client version, game speed, pauses, mode
and known rematches. Set final values from independently confirmed pairs.

## 2. Resolve simultaneous uploads during import

Use the [existing upload workers](../server/dsstats.api/ChannelServiceCollectionExtensions.cs)
and [transactional importer](../server/dsstats.dbServices/ImportService.Server.cs).
Process the first recording immediately. No waiting period for other
uploaders and no dependency on the scheduled duplicate audit.

1. Persist the upload and enqueue it as today. Record acceptance, worker
   start, identity commit and rating completion separately. Upload arrival
   time measures latency only. Players can upload old games together.
   Route ordinary JSON, playback packages, raw files and InHouse through
   the same decision.
2. Resolve known hashes and aliases first. Preserve existing conflict checks.
   Extend the unchanged-batch shortcut so better timing, new uploader flags,
   missing playback or better gameplay cannot be skipped.
3. Probe existing indexed hashes, candidate keys and region/seed pairs. Keep
   the bounded recording-time search for older records. Measure query plans
   before adding a region/seed/start index. Within the transaction re-read
   candidates after any competing writer commits.
4. Require the same region, mode, TE status and ordered roster with full
   ToonIds. Conflicting known seeds veto a merge. For equal seeds and two
   reliable headers, use the calibrated start comparison. Close recording
   ends alone cannot override contradictory reliable starts. Preserve
   existing seedless safeguards. Audit shared middle history, builds and
   player timings for truncated seedless games before considering new rules.
5. Handle three or more distinct hashes from one match. The existing
   [pairwise check](../server/dsstats.dbServices/ImportService.Matching.cs)
   can classify several compatible partners as ambiguous. Allow one seeded
   group only when every pair agrees, the entire start range fits the rule,
   and at most one stored ID qualifies. Never join games through a chain of
   weak matches. Hold competing claims for review. Never merge two existing
   IDs during live import.
6. Atomically retain the existing ID and public hash, add one-hop aliases for
   every accepted alternate hash, union player uploader flags and preserve
   dependent links. Keep observers outside the player roster. For an all-new
   group choose a deterministic hash. Prefer complete gameplay, retain the
   longest compatible recording and keep the stored one on a tie. Preserve final
   results, upgrades and matching playback when shorter recordings arrive.
7. Publish the replay, aliases and eligible match hash together at commit.
   Include missing share mappings in the unchanged-batch check. Invalidate affected
   cached results. Refresh preliminary ratings only for material changes.
   Coalesce work by replay ID and revision, discard stale results and retry
   missed work after restart. Alias-only retries must have no rating effect.
   Preserve the 90-second leaver grace period. A shorter recording alone
   does not establish a leaver penalty. Apply the rule to participation
   times in the complete match. Keep the existing full rebuild for
   historical corrections.

The singleton gate serializes imports within one API process. Verify
serializable transactions, indexed reads and bounded retries across **two
independent API instances** on MySQL 8.4. Test races on the first insert
and across the canonical and alias tables. A hash must resolve to one ID
across both tables. If isolation cannot guarantee this, require a common
database identity lock or unique hash registry before enabling concurrent
writers. Do not rely on an in-memory cache for correctness.

**Proposed latency target** — p95 under five seconds from acceptance to
successful public lookup for each of eight near-simultaneous single-replay
uploads under normal load. Measure first visibility, last alias visibility
and rating convergence separately. Benchmark while a historical upload is
running. If large batches block recent games, split bulk work into bounded,
restartable chunks and interleave recent jobs fairly. Keep the first
release on the current workers unless measurements justify that change.

## 3. One share hash for all recordings

Build the proposed public URL for eligible matches using the configured web origin.

    https://dsstats.pax77.org/r/v1/{matchHash}

Keep the [existing URLs](../server/dsstats.web/Components/Pages/ReplaysPage.razor)
and [alias reads](../server/dsstats.db/ReplayIdentity.cs) working. The
recording hash remains the IndexedDB key, playback manifest key and upload
receipt. New share links use a separate `MatchHashV1`. Never insert a match
hash into the recording alias table or replace an existing public hash.

### Candidate V1 contract

Define one pure implementation in `dsstats.shared`. Run it in Mydsstats
on the local DTO and independently on the server after decoding the raw
file or validating the uploaded DTO. Keep the contract independent of JSON
property order, culture, local time, database IDs and runtime hash codes.
Pin the following proposed byte layout in test vectors before releasing V1.

| Order | Bytes |
|---|---|
| 1 | Fixed ASCII prefix `dsstats/match/v1` |
| 2 | Region ID, stable game-mode code, TE flag (0 or 1), lobby random seed, active roster count |
| 3 | One full ToonId triple per participant, sorted numerically by region, realm and ID |

Encode every number as an unsigned 32-bit big-endian integer. Freeze the
mode codes and TE classification for V1. Hash the bytes with SHA-256 and
encode all 32 bytes as 64 lowercase hexadecimal characters. Seed zero is
valid. Require a known seed, recognized mode and variant, and a complete
roster of distinct valid ToonIds. Start with six-player games. Exclude
observers, uploader flags, player names, local file data, results, races,
parsed positions and all timestamps and durations. Reordering the DTO
cannot change the URL. Check team and slot consistency separately during
server matching.

Even a one-second disagreement can put rounded start times on opposite
sides of a bucket. Use start time as server evidence outside the hash.
For (11317), the proposed fields agreed between the complete recording
and a simulated 06:01 exit after JSON serialization. Their existing hashes
differed. Verify with real independent recordings before freezing the format.

### Server authority and collisions

Ignore any claimed match hash when writing. Recompute from the accepted
fields. A client can fabricate the fields too. Recalculation guarantees
consistent addressing only. Retain normal upload validation, independent
matching evidence, conflict handling and access checks. Use server-decoded
raw files or independently verified Arcade data when stronger corroboration
is needed. No hash alone authorizes publication, merging or rating changes.

The same roster can play again and a 32-bit seed can repeat. Two games
with identical inputs will have identical digests regardless of hash
length. Resolve identity first using section 2. Apply the following rules
in the same transaction.

- Store a unique `(version, digest)` mapping to the accepted `ReplayId`.
  Repeating that mapping is idempotent. Concurrent insert races must
  re-read the committed decision. Never reassign a link to a different ID.
- If independent evidence establishes two distinct games with the same
  digest, flag the mapping as ambiguous, retain both IDs for review and
  suppress public resolution and previews for that key. A rejected upload
  alone must never disable an existing link. A URL alone cannot distinguish
  two games with identical inputs.
- If the seed or roster is missing, withhold automatic V1 sharing. An
  explicit server-confirmed link can be offered separately for these cases.
  Never invent a seed or silently substitute a recording hash.

Add a match lookup through the shared interface, DB service, API controller
and HTTP proxy. Resolve to the existing replay details and visibility rules.
Keep the V1 URL as the canonical share address through upgrades. Preserve
versioned reads when introducing future algorithms.

### Mydsstats flow

Compute the URL locally and keep the digest version with the local upload
state. Never include player IDs, credentials or file paths in the URL.

| Local or online state | Expected behavior |
|---|---|
| Decoded locally, upload disabled, failed or offline | Keep local viewing. No indication of successful publication. |
| Upload accepted | Enable Open online, Copy link and Share for eligible accepted recordings. Explain that processing may take a few seconds. |
| Recipient opens before commit | Preserve the requested hash, retry lookup with bounded backoff, then offer manual retry. Avoid caching a temporary miss. |
| Resolved | Show the one public game mapped to this digest, including later upgrades. |
| Invalid, unknown, private or ambiguous key | Show a neutral unavailable state and a retry path for transient failures. Never fall back to a recording lookup by digest. |

The link can be constructed offline. Successful upload still requires the
existing HTTP acknowledgement. [DecodeService.Upload](../mydsstats/dsstats.pwa/Services/DecodeService.Upload.cs)
uses exported hashes after a successful ordinary POST and returned recording
hashes for playback batches. Keep those receipt semantics, including partial
success. No additional request, canonical-hash response, SignalR subscription
or polling by the uploader is needed to construct the link. A queued upload
cannot guarantee successful final import. A timeout with no acknowledgement
stays unconfirmed until an idempotent retry succeeds. If the goal also
includes eliminating the current playback response body, first version the
upload contract so a successful status guarantees acceptance of every hash
in that request. Keep per-hash receipts for partial acceptance.

If an accepted upload later fails, a locally generated URL alone cannot
prove that this particular upload was published. A matching game may
already be online from another uploader. Keep the UI wording precise.

Start on the Mydsstats latest replay and replay details views. Read per-replay
upload state from [IndexedDB](../mydsstats/dsstats.indexedDb/Client/dsstatsDb.ts)
after reload and update it after acknowledgement. Offer the device share
sheet, copyable URL and user-initiated WhatsApp and Facebook actions.
Verify URL encoding, cancellation, clipboard fallback and mobile behavior.
Only send the link to a chosen service after the user acts.

The [current replay component](../common/dsstats.weblib/Replays/ReplaysComponent.razor)
loads details after interactive rendering. Plan server-rendered canonical
and Open Graph metadata for unfurling without a Blazor connection. Use a
generic preview while pending. Avoid exposing private InHouse details.
Test a crawler opening a V1 link immediately and a browser opening it later.

## 4. Migration and rollout

| Stage | Work and release gate |
|---|---|
| Baseline | Capture independent recordings of one match, including an early exit, victory-only exit, observer and delayed exit. Replay existing audits and establish latency and false-match baselines. |
| Expand | Add nullable timing columns, an unknown source default and the versioned share lookup with a unique key in MySQL, PostgreSQL and SQLite migrations. Review generated SQL, table-lock cost, backup and restore using the [deployment policy](../../DEPLOY.md#ef-migration-and-downgrade-policy). Test upgrades from existing client databases. |
| Collect | Deploy compatible server readers and writers first. Add raw decoding, then Mydsstats and IndexedDB export, then MAUI and service clients. Verify old clients, backups and exports still work. Keep timing-based changes to matching off. |
| Observe | Compare proposed decisions with the current matcher on the same inputs. Report agreement, newly joined or separated games, ambiguous groups, source coverage, latency and all conflicts. Review repeat rosters and known false positives. |
| Enable | Enable verified header-based seeded matches independently of fallback rules. Validate simultaneous uploads, aliases and ratings. Audit V1 collisions across eligible historical games and populate unambiguous mappings before enabling sharing for previously uploaded records. Deploy V1 reads and writes before the PWA controls. |
| Backfill | Pilot the optional Settings action in Mydsstats first. Verify the metadata-only reader, server validation and rollback on a restored copy before enabling writes. New uploads work independently of backfill. |
| Adopt | Consider chronological ratings, sessions, daily statistics and replay navigation separately. Compare a staged rating rebuild and date-boundary changes before switching any ordering or reporting semantics. |

### Historical data

- **Original files** — Reparse available `.SC2Replay` headers and validate
  identity before enrichment. The [December inventory](../../PLAN.md#backup-evidence)
  documents nine raw files alongside 11,591 compressed uploads.
- **Arcade summaries** — Use `EndedAt - DurationSeconds` only for independently
  verified associations. Check seed and roster. Avoid circular confirmation
  from a link established solely by the same timing estimate. See the
  [Arcade comparison](arcade-match-PLAN.md#local-comparison-15-december-2026).
- **Database and compressed uploads** — Compute `Gametime - Duration` on read
  and subtract another four seconds only for games with a recorded winner.
  Label this as a fallback. Avoid rewriting the entire table for a
  derivable estimate. Compare multiple independently identified recordings
  for outliers. Never infer header precision from playback or player duration.
- **Client enrichment** — Start with the [Mydsstats settings pilot](#optional-backfill-in-mydsstats-settings).
  Leave MAUI and service clients for a later decision based on coverage,
  processing time and conflict rates.

For each write pass, page by stable ID, checkpoint progress, throttle batches,
recheck the row at update time and log old/new values, evidence and run ID.
Prefer stronger evidence and leave disputed values untouched. Reruns must
be idempotent. Backfill must preserve hashes, IDs, player data, links and
ratings. Historical duplicate removal remains a separate reviewed project.

### Optional backfill in Mydsstats settings

Add **Backfill replay metadata** to [App Configuration](../mydsstats/dsstats.pwa/Pages/ConfigPage.razor)
under database maintenance. Make it a manual, one-time action. Installing
an update, enabling uploads or saving settings never starts a scan.

> Recover missing random seeds and recording lengths from your original
> replay files. This can improve duplicate detection and enable sharing
> for older games. Your replay files stay on this device.

1. **Check eligibility.** Count existing [IndexedDB](../mydsstats/dsstats.indexedDb/Client/dtos.ts)
   records missing a seed or recording length. Treat seed zero as present.
   Show how many have already been uploaded. Offer **Start backfill** for
   local updates and a separate, initially unchecked **Send metadata for
   previously uploaded replays** option. Respect the current upload setting.
   Never enable uploads or publish local-only games as a side effect.
2. **Read original files.** Reuse [folder access](../mydsstats/dsstats.indexedDb/Client/file-handle-repository.ts)
   and offer folder reselection if needed. Include already indexed files
   that ordinary new-replay discovery skips. Respect ignored files. Read
   only the header, details and InitData. Skip tracker, game and message
   events, full replay decoding and playback generation. Verify the file
   against the local recording using timestamp, roster and available file
   metadata. Skip missing, changed, unreadable or ambiguous files.
3. **Enrich in place.** Fill missing values and derive the start estimate
   from the verified recording. Keep the existing key, upload flag, player
   data, playback and ratings. Process small batches, yield to new imports
   and checkpoint in IndexedDB. Show progress, **Pause**, **Resume** and
   **Cancel**. Resume explicitly after a reload. Cancellation stops new
   work and keeps completed batches.
4. **Sync only when selected.** Send bounded batches of recording hash,
   UTC recording timestamp, seed and recording length. Exclude files,
   paths and gameplay payloads. Track pending sync separately so users can
   opt in later without rescanning. Recheck upload permission before each
   batch. Retry only unconfirmed items.
5. **Validate on the server.** Use the hash as a lookup hint. Resolve aliases,
   verify evidence against the original recording and recompute the match
   hash from validated fields and the stored roster. An alias can have a
   different end time from the selected replay. Skip unverifiable claims
   and quarantine conflicts. Never overwrite known seeds, create games,
   merge IDs or trigger rating changes through this endpoint.
6. **Report results.** Show scanned, enriched locally, synced, unchanged,
   skipped, conflicting and failed counts with retry options. Benchmark a
   large library before expanding the pilot.

**Rollback** — Disable the new matching rule, stop enrichment and hide new
share controls independently. Keep V1 and alias-aware reads and additive fields.
Restore backfilled values by run ID only where subsequent imports have not
superseded them. Disabling a rule cannot split a completed merge. Retain
source recordings and an audit of winner selection for investigated repairs.

## 5. Acceptance tests before rollout

- [ ] Reproduce the measured timing of (11317) with synthetic data. Compare
      against independent recordings, differing UTC offsets, midnight,
      pauses, clock skew and unsupported speeds.
- [ ] Extend the [upload integration tests](../tests/dsstats.tests/SpawnPlaybackUploadService.Tests.cs)
      to submit six players and two observers **without waiting between
      jobs**. Exercise one hash, three or more hashes, shuffled batches,
      simultaneous independent workers, retransmission and crash recovery.
- [ ] Upload the short recording first and last, then a delayed winner.
      Assert one ID, complete gameplay and playback, six uploader flags,
      eight accepted jobs, all expected aliases and one current rating per
      eligible rating type. Compare final ratings with a full-only import.
- [ ] Keep different seeds, ambiguous repeated rosters, incompatible starts
      and seedless bridges separate. Test exact and alias conflicts, partial
      batch failures and no accidental publication of a different game.
- [ ] Pin identical V1 bytes, digest and URL across Blazor WebAssembly,
      server DTO import and raw decoding. Cover six players and two
      observers, shuffled inputs, offsets, truncation, seed zero and
      uint maximum. Missing or duplicate identities must be ineligible.
- [ ] Verify different seeds change the URL. Simulate a repeated seed with
      an identical roster and incompatible starts, a false client-supplied
      hash, concurrent claims and a rejected claim against a valid link.
- [ ] Verify local URL creation with no hash lookup, both upload paths,
      an immediate open before commit, restored IndexedDB state, share
      previews, old public links and a reimport after a V1 upgrade.
- [ ] Test the Mydsstats settings action with uploads disabled, local-only
      records, revoked folder access, missing files, seed zero, cancellation,
      reload and later sync. Verify no network writes without opt-in, no
      full decode or replay reupload and no changes to existing ratings.
- [ ] Reject conflicting metadata and mismatched alias timestamps. Repeat
      a partially acknowledged sync without duplicating writes.
- [ ] Rehearse all three provider migrations, a resumed backfill, a second
      pass with zero unexpected changes and rollback during live uploads.

## Decisions to review

1. Confirm V1 eligibility and the collision policy after checking
   independent recordings and historical repeated rosters.
2. Is an accepted upload with a short pending page sufficient, or should
   sharing wait for proof of publication? The latter needs a completion
   signal beyond the current queue acknowledgement.
3. Confirm the latency target, acceptable timing discrepancies and evidence
   required before enabling each matching rule.
