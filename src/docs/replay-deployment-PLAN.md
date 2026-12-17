# Replay deployment plan for server, mydsstats, MAUI and Windows service

**Draft for review · 16 December 2026 · No production approval**

The first release collects recording times and preserves existing replay links and upload workflows. Roll out the **server first**, then **mydsstats**, **MAUI** and the **Windows service**. Verify each step before widening distribution. The service goes last because publishing its updater feed can reach unattended installations.

Use [DEPLOY.md](../../DEPLOY.md) for the operator procedures and [Replay timing and sharing](replay-start-and-sharing.md) for the data contracts. All checkboxes below describe future work. This plan authorizes no release, deployment or data changes.

**Decision after each stage** — Record the owner, observation window and evidence. Advance only after the stage checks pass, the queues return to baseline and no stop condition remains open. Otherwise hold the remaining releases and follow section 5.

## 1. Prepare one release candidate

- [ ] Pick one reviewed, green commit containing the replay changes through `4117fda9`. Record the actual versions in use, current EF migration, effective feature settings and previous artifact checksums. Local tags alone cannot establish what is live.
- [ ] **Proposed version 3.3.0.** The [parser mapper](../common/dsstats.parser/DirectStrikeReplayDtoMapper.cs) now emits `RecordingDurationMs`. Under [VERSIONING.md](../../VERSIONING.md), advance `DsstatsParserLine` from 2 to 3 and reset all five patches to zero in [Directory.Build.props](../../Directory.Build.props) during release preparation. Recheck tag availability and validate against the merge base with [Validate-Versions.ps1](../../eng/Validate-Versions.ps1). The current 3.2.x manifest is a release blocker.
- [ ] Run the Release parser and server test suites, IndexedDB type check, Vitest and webpack build. Include the opt-in independent worker test only on a migrated, disposable loopback MySQL `replay_test` database. Record failures and skipped coverage.
- [ ] After separate release approval, use the [central workflow](../../.github/workflows/release.yml) for immutable component tags. Check `release-manifest.json`, clean source, matching commit, versions and `SHA256SUMS` for every set. Review drafts before publication. Parser packaging is a separate release decision.

| Order | Proposed tag | Artifacts to verify | Expected decoder |
|---|---|---|---|
| 1 | `server/v3.3.0` | `dsstats-api-v3.3.0.zip`, `dsstats-web-v3.3.0.zip`, Linux x64 `dsstats-migrations-v3.3.0` | `api3.3.0` for raw files |
| 2 | `mydsstats/v3.3.0` | Release AOT `mydsstats-v3.3.0.zip` | `myds3.3.0` |
| 3 | `maui/v3.3.0` | Unsigned Windows x64 Store package, package version `3.3.0.0` | `ma3.3.0` |
| 4 | `service/v3.3.0` | `dsstats.installer.msi` and matching `latest.yml` | `ser3.3.0` |

## 2. Rehearse in isolation

- [ ] Restore a representative MySQL backup and the corresponding replay blobs, raw files and playback packages into an isolated environment. Verify recovery and measure migration time, free space and lock waits. Exercise failed activation and recovery using the [WSL rehearsal](../../DEPLOY.md#wsl-2-rehearsal).
- [ ] Keep test traffic off production. MAUI and the production PWA target the public API. Use isolated endpoint routing or development builds for upload tests. Check the final artifacts separately. Keep the local PWA builds configured for Development out of the release.
- [ ] Capture pre-change replay counts, unfinished and failed jobs, oldest pending job, import throughput, p95 completion time and database contention. Record acceptable limits and the observation window before cutover. Compare the same workload after each stage.
- [ ] Test older and new clients against the new API. Cover legacy uploads, plain batches, playback batches, raw decoding, retries, partial acknowledgements and simultaneous uploads. Verify one known game end to end through each client, including its decoder source, uploader, playback availability and stored timing.
- [ ] Check fractional UTC ends against `ReplayRecordings.EndTicks` and whole-second MySQL rounding. Repeating an upload must preserve the correct selected recording and replay ID. For missing starts, subtract four extra seconds only for `WinnerTeam` 1 or 2. Leave header and Arcade timing intact. No historical start-time rewrite or mass re-upload is planned.

**Initial configuration.** Keep API `dsstats:MergeHeaderReplays`, `dsstats:MergeSeededReplays`, `dsstats:MergeFallbackReplays` and `dsstats:ReplayMetadataSync` off for the observation phase. Review any existing overrides before changing them. Keep PWA `ReplaySharing:Enabled`, `ReplaySharing:Backfill` and `ReplaySharing:MetadataSync` off. Verify the public `ReplaySharing:WebOrigin`. The API can still record share mappings and ambiguities while the UI is hidden.

## 3. Server cutover

- [ ] Schedule a window outside rating rebuilds. Pause new uploads and drain both queues. Check unfinished `UploadJobs` and `ReplayUploadJobs` separately. The [batch worker](../server/dsstats.api/Services/UploadProcessingService.cs) requeues unfinished jobs on startup. The [raw worker](../server/dsstats.api/Services/ReplayProcessingService.cs) only reads its in-memory channel. Resolve outstanding raw jobs before stopping it.
- [ ] Stop all old replay writers. Record a verified recovery point covering MySQL and upload files. Use the [server deployment procedure](../../DEPLOY.md#deploy-or-roll-back-the-server) with the backup hook. Keep `Database:MigrateOnStartup=false`. Never overlap old and new identity writers.
- [ ] Compare `__EFMigrationsHistory` with the manifest. From the `server/v3.2.1` schema (`20261215091000_ArcadeReplaySummaries`), expect `20261216080954_ReplayIdentity` followed by `20261216172547_ReplayStartAndSharing`. Review any additional pending migrations. Budget for the region/seed/time index separately from the instant timing-column ALTER. Apply the matching bundle once and verify the resulting migration ID.
- [ ] Activate API and then web from the same release. Verify both `/health/live` endpoints, database-backed `/api10/Stats`, the web home page, Blazor connection, existing replay URLs and playback. Admit controlled uploads before reopening general traffic.
- [ ] Match warning summaries for `upload/<id>` and `raw/<id>` to finished jobs with no error. Check unchanged retries, new games, upgrades and conflicts. A client acknowledgement only proves acceptance. Verify actual replay rows, uploader flags and ratings. Monitor `ReplayImportConflicts`, `ReplayShareConflicts` and `ReplayRatingQueue` for unexpected growth.

## 4. Client rollout

### mydsstats

- [ ] Test an existing browser profile with a backup and a clean install. Close other tabs for the IndexedDB upgrade from v9 to v10. Verify the `regionGametime` index, replay counts, folder permissions, saved profiles, upload flags, backup restore and service-worker update across reload and offline launch.
- [ ] Verify detection before upload with EU and NA together. Each region uses its newest 10 games, with at least 5 sampled, 80% participation and a 20 percentage point lead. Confirm ties stay manual, saved and disabled profiles survive, removed players stay removed and uploads use active profiles only.
- [ ] Verify the production environment, API origin, service-worker asset hashes and bundled IndexedDB scripts. Use the [PWA artifact switch](../../DEPLOY.md#deploy-or-roll-back-mydsstats) after the server passes. Check both a returning browser and a fresh browser.

### MAUI

- [ ] Test clean install and upgrade on Windows with a copy of `dsstats4.db` from app data. Verify startup SQLite migrations through `20261216172558_ReplayStartAndSharing`, saved settings, watched folders, prior games, upload consent, pending uploads and session progress.
- [ ] Verify a new decode retains its recording duration through SQLite, restart and upload. Check Store identity and version. Submit the exact verified package to Partner Center after approval. Keep public availability on hold until pilot checks pass.

### Windows service

- [ ] Test a fresh install and an in-place MSI upgrade on an isolated Windows machine. Preserve `%ProgramData%\dsstats.worker\workerconfig.json` and `dsstats3.db` with the worker stopped. Verify the same SQLite migration target as MAUI, service restart, folder access, upload consent, pending work and retry after network interruption.
- [ ] Mirror the exact verified MSI and `latest.yml` to a draft in `ipax77/dsstats.service`. Verify version and MSI SHA-256. Test update discovery, checksum rejection and successful upgrade using an isolated feed. Publish only after approval. Verify one installed worker updates and resumes uploads. Follow the [distribution procedure](../../DEPLOY.md#service-and-maui-distribution).

## 5. Stop and recover

Pause wider distribution on migration errors, missing data, wrong uploader attribution, false merges, broken links, stalled queues or a breach of the agreed performance limits. Preserve job IDs, logs, manifests and recovery points.

| Component | Recovery decision |
|---|---|
| Server | Pause writes. Restore the previous API and web together only after confirming compatibility with the expanded schema and queued payloads. Otherwise keep writers stopped and fix forward or restore the verified database and files together. Reconcile uploads accepted since the backup. Avoid automatic EF downgrade because it drops evidence and mappings. |
| mydsstats | A site rollback leaves IndexedDB at v10. A v9 build cannot open it. Prepare a v10-compatible recovery build before rollout. Update the service worker and preserve browser storage. |
| MAUI | Halt further Store distribution where possible. Prefer a higher-version fix compatible with migrated SQLite. Retain the pre-upgrade backup for tested recovery. |
| Service | Pause updater distribution. A lower feed version will not downgrade installed workers. Use a higher-version corrective MSI with matching metadata. Preserve config and SQLite before any manual recovery. |

## 6. Close the release and review optional features separately

- [ ] Record the release owner, approved commit, deployed versions, backup ID, EF boundary before and after, smoke-test job IDs, observed metrics and decision for each stage. Confirm old clients still work and the queues return to baseline.
- [ ] Review independent early exits, victory/defeat exits, observers, delayed saves and repeated rosters before enabling any cross-hash merge rule. The four-second estimate comes from one player's sample. Disabling a rule cannot split previously merged games.
- [ ] Audit historical V1 collisions on a restored copy before publishing historical mappings or exposing sharing controls. Verify private InHouse games stay private. Pilot optional metadata backfill separately with explicit consent, resumable checkpoints, repeat-run checks and a tested restore. See the [acceptance checklist](replay-start-and-sharing-PLAN.md#5-acceptance-tests-before-rollout).
