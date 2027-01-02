# HybridCache migration plan

**Status** — Implemented on `codex/hybrid-cache`. Local checks passed, including
[published all-time priorities](#published-all-time-priorities). The
[production rollout](#production-rollout) is pending.

Use `HybridCache` for reusable query results across dsstats. Start with one
in-process cache per host. The main goal is to run an expensive query once
when concurrent requests miss the same key. Preserve existing response shapes,
expiration periods, eligibility rules and cancellation behavior.

Keep synchronization, single-use handoffs and authentication challenges in
dedicated local stores. Remove direct `IMemoryCache` dependencies from business
services and Razor components. A local store may use a private `MemoryCache`
where it needs bounded capacity or sliding expiration.

No Redis deployment, database migration, API route change, shared service
contract change or HTTP proxy rewrite is planned. Persistent replay rating
storage and playback sidecar caches are outside this migration.

## What the review established

The initial inventory found 24 `GetOrCreateAsync` calls in `dsstats.dbServices`,
plus manual lookups, writes and invalidation. An isolated .NET 10 probe used
`Microsoft.Extensions.Caching.Hybrid` 10.0.0 with no distributed backend.

| Observation | Consequence |
| --- | --- |
| Representative Count, Winrate, Synergy, Timeline, dashboard, player, build and priority responses retained the tested values. Repeated reads returned separate instances. | Verify values and database query counts. Measure allocation costs on realistic data. |
| The unit-cost `FrozenDictionary` failed to deserialize. | Share an immutable, local-only catalog and verify lookup semantics. |
| `PairedSample` lost collection contents. A populated tuple-keyed dictionary threw during serialization. | Map the full sample to an explicit snapshot before caching it. |
| Removing a key while its factory was running allowed later callers to receive the old result. | Use versioned keys for invalidation that must survive concurrent reads. |
| Cancelling one caller left another caller able to complete a shared load. | Use the factory token throughout the shared work. |

The implementation uses the same package version as the probe. See [Microsoft's HybridCache guide](https://learn.microsoft.com/en-us/aspnet/core/performance/caching/hybrid?view=aspnetcore-10.0)
for serialization, object reuse, limits and per-instance request coordination.

## 1. Fix stats keys independently

- [x] Add a failing regression test in [StatsFilterResolver.Tests.cs](../src/tests/dsstats.tests/StatsFilterResolver.Tests.cs).
  Two otherwise identical Count requests previously produced the same key.

  | Maximum expected win probability | Minimum team rating | Old key fragment |
  | --- | --- | --- |
  | 91% | 500 | `91500` |
  | 9% | 1500 | `91500` |

- [x] Fix [StatsRequestExtensions](../src/server/dsstats.dbServices/Stats/StatsService.cs).
  Give every field a delimiter, use invariant formatting and preserve the
  precision used by the query. Use a versioned prefix such as `stats:v2:count`.
  Distinguish global requests from player requests using region, realm and ID.
- [x] Keep comparison windows, leaver settings, rating type and all filter
  ranges distinct. Preserve intentional sharing across commander selection
  for Timeline and Synergy, normalized time periods and Brawl modifier permutations.
- [x] Test distinct filters against the same cache and verify the returned
  counts. Run the existing key tests before changing the cache provider.

## 2. Establish registration and cache policies

- [x] Select a compatible stable 10.x package. Reference the implementation
  where `AddHybridCache()` is called and the abstractions where only the
  `HybridCache` API is consumed. Keep provider dependencies out of shared DTOs.
- [x] Register once per host. Keep existing memory-cache registrations during
  the transition wherever a remaining consumer needs them.

  | Entry point | Consumers to resolve |
  | --- | --- |
  | [API](../src/server/dsstats.api/Program.cs) | Stats, builds, players, replay repository, imports, catalogs and local challenge store |
  | [Web](../src/server/dsstats.web/Program.cs) | Ratings preview and local replay handoff |
  | [Player profiles tool](../src/tools/dsstats.playerProfiles/Program.cs) | Player service, replay repository and stats providers |

- [x] Preserve the optional import dependency for hosts without a replay cache.
  Verify the [Windows service](../src/service/dsstats.service/Program.cs) and
  [arcade migration tool](../src/server/dsstats.arcade.migration/Program.cs)
  still resolve `ImportService`. Hosts with cached arcade reads must share the
  same invalidation state between imports and reads.
- [x] Define reusable `HybridCacheEntryOptions` for the lifetimes below.
  Set `Expiration` explicitly. With local-only caching, let the local lifetime
  inherit it. Preserve the separate sliding lifetime for balance state.
- [x] Provide a disposable test fixture built with `ServiceCollection` and
  `AddHybridCache()`. Share one provider across scopes in concurrency tests
  and isolate providers between tests. Support a controllable clock for expiry.

### Rules for each conversion

1. Use a stable string key per operation and concrete result type. Include
   every input that changes the result. Snapshot mutable request data before
   building the key and starting a shared load.
2. Pass the caller's token to `GetOrCreateAsync`. Use the factory's token for
   EF Core, nested cache loads and asynchronous enumeration. Create and dispose
   the database context inside the factory with `IDbContextFactory`. An early
   caller can leave while another still awaits the same query.
3. Keep exception handling and cancellation fallbacks outside the factory.
   Preserve existing rules for legitimate empty results. For successful-only
   caches, use a read-only lookup followed by a conditional `SetAsync` if
   needed. Test misses, errors and retries without caching fallback values.
4. Verify populated data survives a miss and a hit, including nested collections
   and private or ignored members. Measure large payloads and key lengths
   against configured limits. Only opt into object reuse for genuinely
   immutable, thread-safe data.

## 3. Migrate ordinary query results

Start with the dashboard as a small end-to-end change. Migrate each remaining
group with its tests and keep each change independently buildable.

| Done | Area | Lifetime | Behavior to preserve |
| --- | --- | --- | --- |
| [x] | [Dashboard](../src/server/dsstats.dbServices/Stats/DashboardStatsService.cs) | 1 h | One aggregate per host, including upload breakdowns |
| [x] | [Count, Winrate, Timeline and Synergy](../src/server/dsstats.dbServices/Stats/) | 3 h | Typed global and player results, comparison windows and filter rules |
| [x] | [Build details](../src/server/dsstats.dbServices/BuildDetails/BuildDetailsService.cs) | 3 h | Five overview and matchup queries. Keep sample replay queries uncached |
| [x] | [Builds and timings](../src/server/dsstats.dbServices/Builds/BuildsService.cs) | 24 h | Distinguish spawn and anecdotal flags. Reapply current life and cost to fresh compositions |
| [x] | [Player queries](../src/server/dsstats.dbServices/PlayerService.cs) | 1 h leaderboard, 12 h strength, 20 h max rank, 24 h distribution | Restrict leaderboard caching to eligible top requests. Give max-rank loads their own context |
| [x] | [Patch notes](../src/server/dsstats.dbServices/PatchNotesService.cs) | 24 h | Preserve name ordering and distinctness. Cache the latest 50 dates before slicing |
| [x] | [Unit life and cost](../src/server/dsstats.dbServices/UnitLifeCostService.cs) | 24 h | Keep Horner and Nova live. Reuse a frozen catalog with ordinal lookup and first-match handling for duplicate names |
| [x] | [Top replays](../src/server/dsstats.dbServices/ReplayRepository.cs) | 1 h | Preserve landing-page eligibility and identity revision. Cache only nonempty successful reads |
| [x] | [Ratings preview](../src/server/dsstats.web/Components/Pages/RatingsPage.razor) | 15 min | Key by region, realm, ID and rating type. Preserve the 3-second timeout and skip missing profiles |

## 4. Handle stateful and concurrent operations separately

### Arcade replay count

- [x] Replace the cached task in [ArcadeReplayCountCache](../src/server/dsstats.dbServices/ArcadeReplayCountCache.cs)
  with a singleton owning a generation counter and a 24-hour cached integer.
  Read the generation once per request and include it in the key. Keep
  filtered counts uncached and let callers cancel their own waits.
- [x] Advance the generation after [SaveChangesAsync](../src/server/dsstats.dbServices/ImportService.Arcade.cs)
  succeeds for new rows, including raw imports. Duplicate-only batches and
  failed writes must leave the generation unchanged. An older load may finish
  only under its original key.
- [x] Extend `ArcadeArchiveImport.Tests.cs` with a blocked count, a committed
  import and a second read before the first count finishes. Both the second
  read and subsequent hits must see the new total.

### Brawl statistics

- [x] Separate the 3-hour game snapshot from the [bounded response cache](../src/server/dsstats.dbServices/Stats/BrawlStatsProvider.cs).
  Measure the full historical snapshot before choosing a serialized cache
  value. If copying it per request is costly, keep one shared read-only
  snapshot in a local singleton with coordinated refresh.
- [x] Retain the 32-entry limit for Matrix responses only. Tie the response
  cache to the snapshot generation so a late calculation cannot populate the
  next snapshot. Verify refresh, eviction, cancellation and modifier ordering.

### Upgrade priorities and breakpoints

- [x] Extract [balance state](../src/server/dsstats.dbServices/Builds/BuildsService.Priorities.cs)
  into a singleton per host. Preserve shared scoring tables, matchup locks,
  24-hour sliding expiry, 15-minute revision checks and forced refresh.
  Keep the live version shared with [monthly publication](../src/server/dsstats.dbServices/Builds/BuildsService.PriorityRefresh.cs).
- [x] Convert [coverage and general results](../src/server/dsstats.dbServices/Builds/BuildsService.General.cs)
  to 15-minute entries. Preserve all tuple key fields, coverage checks and
  retries during publication. Cache only stable results. Test month rollover
  and invalidation while a calculation is running.
- [x] Define explicit snapshots for the 3-hour distribution and 24-hour
  [paired sample](../src/server/dsstats.dbServices/Builds/BuildsService.Breakpoints.cs).
  Keep frozen distribution lookups and ordered exposure rows. Preserve counts, exposures,
  replay IDs, warnings and timestamps. Compare cold and warm calculations
  using nonempty samples. Keep the 3-hour scenario key sensitive to balance,
  direction, enemy level and thresholds.

### Short-lived local state

- [x] Move pending registration, assertion and device-link challenges from
  [InHouseAuthService](../src/server/dsstats.api/InHouse/InHouseAuthService.cs)
  into a typed local store. Preserve configured expiry, type checks, invalid
  challenge handling and removal after success. Never recreate missing challenges.
- [x] Keep [SharedReplayPrerender](../src/server/dsstats.web/Components/Pages/SharedReplayPrerender.cs)
  as a local handoff with a 30-second lifetime, random key, digest check and
  atomic take. Preserve the API visibility check per page load. Test two
  concurrent consumers, wrong digests and expiry.

## 5. Verify and roll out

- [x] Use MSTest and SQLite in-memory fixtures. Count database reads across
  scopes for simultaneous misses, warm hits and expiry. Exercise one cancelled
  waiter, all callers cancelling, a failed factory and a successful retry.
- [x] Replace `Assert.AreSame` where it only detects a cache hit with value
  comparisons and query counts. Keep identity assertions for actual shared
  state. Replace direct cache clears with explicit invalidation or a fresh
  fixture. Retain the clock and concurrency barriers in the monthly tests.
- [x] Compare cold and warm latency, database query count, allocations and
  retained memory against the current implementation using representative
  MySQL data. Include large timelines, Brawl history and upgrade samples.
- [x] Run these checks from the repository root, including the Windows MAUI
  build on a machine with the workload installed.

```powershell
dotnet build src/server/server.sln
dotnet test src/tests/dsstats.tests/dsstats.tests.sln
dotnet build src/tools/dsstats.playerProfiles/dsstats.playerProfiles.csproj
dotnet build src/maui/dsstats.maui/dsstats.maui.csproj
dotnet build src/service/dsstats.service/dsstats.service.csproj
dotnet build src/server/dsstats.arcade.migration/dsstats.arcade.migration.csproj
```

- [x] Audit remaining `IMemoryCache`, `MemoryCache` and `AddMemoryCache`
  references. Document local store exceptions and update repository caching
  guidance. Confirm each host resolves its services at startup.
- [x] Rehearse the database-backed groups on local MySQL. Check response
  equality, SQL reads, latency, memory and cache logs. Test a targeted
  rollback in an isolated build with the independent stats-key fix.
- [x] Reduce warm general priority latency and allocations. Verify isolation
  for the first caller and cache hits, and check the 15-minute expiry.
- [x] Verify [all-time general priorities on MySQL with published monthly scores](#published-all-time-priorities).
- [ ] Deploy by group in production. Watch database load, response times, memory and
  serialization errors. Revert the affected group if results diverge or
  performance regresses. Keep the independent stats-key fix.

**Follow-up** — Evaluate tag invalidation after rating publication or catalog
updates separately. Retain the existing expiration schedule during migration.
Any future distributed deployment needs its own cross-host invalidation design.

### Production rollout

The [server runbook](../DEPLOY.md#deploy-or-roll-back-the-server) deploys
API and web together. There is no runtime switch per cache group. For
independent rollback, prepare a reviewed server release with the stats-key
fix first, then stage cumulative releases by group. Keep shared registration
and host wiring with the first consumers, and keep arcade reads and import
invalidation together. A single release of the whole branch allows monitoring
by group but rolls back all groups together.

1. Record the baseline release and comparable traffic by endpoint. Capture
   request rate, HTTP p50/p95 and errors, MySQL reads, CPU and I/O, and
   API/web working set and managed heap. Check logs for serialization
   failures and `MaximumPayloadBytes`.
2. Deploy one group and run the release smoke checks. Compare responses
   for the same inputs and data. Separate cold loads from warm traffic and
   observe a cache refresh and the nightly publication before advancing.
3. If results diverge, cache errors appear or performance consistently
   regresses at comparable load, stop and roll back to the previous compatible
   server release with the stats-key fix. Record the release, observations
   and decision for each group before closing the checklist.

## Implementation notes

The API, web and player profiles hosts register `AddHybridCache()`
once with `Microsoft.Extensions.Caching.Hybrid` 10.0.0. The database services
use the abstractions package and [shared entry options](../src/server/dsstats.dbServices/CachePolicies.cs).
There is no distributed backend. Concurrent misses using a shared factory
coalesce within one host. The following cases have additional rules.

- [MAUI](../src/maui/dsstats.maui/MauiProgram.cs) runs the replay repository
  and imports without HybridCache. Top replays and arcade counts query SQLite
  directly. The persistent SQLite replay ratings cache is independent.
- Top replays and profile previews look up a key with `DisableUnderlyingData`
  and write only eligible results. Concurrent misses here can still perform
  separate reads. Upgrade general results use the same conditional write
  pattern under a matchup lock and check the publication version. Both
  reads and writes for the private general snapshot disable distributed caching.
- [UpgradeBalanceStore](../src/server/dsstats.dbServices/Builds/UpgradeBalanceStore.cs)
  owns shared scoring objects, locks and the live version. It uses local
  memory for sliding expiry and the revision check.
- [InHouseChallengeStore](../src/server/dsstats.api/InHouse/InHouseChallengeStore.cs)
  keeps typed challenges locally. `SharedReplayPrerender` keeps a single-use
  entry and consumes its value atomically. Both use local memory with expiry.
- Brawl history is private to the provider and read-only after construction.
  HybridCache reuses the same object on local hits. Each history snapshot
  owns a separate [bounded Matrix cache](../src/server/dsstats.dbServices/Stats/BrawlMatrixCache.cs)
  through a weak association. Concurrent misses for the same key share one
  calculation, even if the 32-entry cache declines the completed result.
  The last waiter to cancel removes the pending calculation and signals it
  to stop. A late completion cannot replace a retry or a refreshed snapshot.
  Example pages still bypass the Matrix cache.
- Timeline shares immutable steps and creates fresh response lists for each caller.
- The unit life and cost catalog uses local-only HybridCache with frozen
  dictionaries and init-only `DsUnitLifeCostDto` records. A warm lookup
  reuses just the requested commander's map without deserializing the catalog.
  JSON fields are unchanged. C# callers must set these properties at construction
  or use a `with` expression. Horner and Nova still read live profiles.
- [Breakpoint calculations](../src/server/dsstats.dbServices/Builds/PilotMatchups.cs)
  iterate the immutable, ordered exposure rows from the 24-hour sample.
  The builder deduplicates replay IDs before copying them to immutable arrays.
  Unit totals use frozen dictionaries. The three-hour scenario cache and live
  balance review still apply independently.
- [Distribution scoring](../src/server/dsstats.dbServices/Builds/BuildsService.Priorities.cs)
  shares frozen unit-pair counts for each observed combination of upgrade
  levels. Scoring uses the frozen lookup directly for three hours.
- The Windows service and arcade migration tool omit the optional arcade
  count cache. Scope validation exposed existing importer registration issues.
  The Windows service now uses one EF factory registration and a singleton
  stateless ratings service. The migration tool registers both its normal and
  staging context factories.

### Large local snapshots

HybridCache 10.0.0 [serializes local writes to measure size](https://github.com/dotnet/extensions/blob/v10.0.0/src/Libraries/Microsoft.Extensions.Caching.Hybrid/Internal/DefaultHybridCache.StampedeStateT.cs#L288-L350).
On a cold cache, Brawl history and the two upgrade samples exceeded the
default 1 MiB limit. The immutable objects still served subsequent local
hits, so query counts alone missed the error.

These three snapshots use `[ImmutableObject(true)]` and disable distributed
caching. `[JsonIgnore]` keeps their collections out of the size check.
Only counts or timestamps are serialized. API responses are unchanged.
The full collections remain in memory. Before enabling a byte-based memory
limit or a distributed tier, provide separate size accounting or a complete
serialization format for these snapshots.

With error logging enabled, read-only MySQL checks reproduced the error
before the change and ran cleanly afterward. Brawl covered 140,306 games
and Horner versus Nova with `TimePeriod.AllTime` and `Breakpoint.All`
returned 7,070 pairs in both upgrade samples. Warm reads still issued zero
queries for Brawl and distribution, and six live balance queries for
breakpoints. Regression tests use a 128-byte quota to exercise the same
checks on small fixtures.

## Local validation

### Local rollout rehearsal

On 2027-01-02, separate Release processes ran the database services from
`4fb04b9b` (IMemoryCache with the stats-key fix) and `572cbea4` (HybridCache)
against local MySQL. The probe used read-only queries, primed the importer
name lookup, cleared application cache entries between cases and enabled
warning and error logs. Each case had a cold load, a first hit and 15 timed
warm calls. JSON response hashes matched within and across versions after
excluding the top-level Brawl `AsOfUtc` and upgrade `UpdatedUtc` timestamps.
There were no cache serialization or size errors.

Of 22 single-caller cases, 20 also ran twice with three callers released
together for each cold key. Run order reversed for the second comparison.
Both runs produced the following EF reader counts. Each cell covers one
pass through the group. Warm reads are per pass with one caller.

| Group | Single cold, both | Three cold, baseline → HybridCache | Warm, both |
| --- | ---: | ---: | ---: |
| Dashboard, Count, Winrate, Timeline, Synergy | 9 | 27 → 9 | 0 |
| Top five players, rating distribution, commander strength | 3 | 9 → 3 | 0 |
| Patch unit names, dates, unit costs | 3 | 9 → 3 | 0 |
| Arcade count and top five replays | 4 | 10 → 10 | 1 |
| Standard build overview, build with spawns, gas and upgrade timings | 9 | 27 → 9 | 0 |
| General upgrade priorities over 90 days and all-time breakpoints | 32 | 82 → 44 | 6 |
| All-time Brawl Matrix | 46 | 46 → 46 | 0 |
| **Total** | **106** | **210 → 124** | **7** |

Including the two single-caller-only cases, both versions issued 154 cold
reads and nine warm reads per pass. The all-time Horner versus Nova
distribution returned 7,070 pairs with 41 cold reads and zero warm reads.
All-time general priorities returned `AwaitingActivation` in both versions
with seven cold reads and two warm reads. A [separate run](#published-all-time-priorities)
verified published results. Warm top replay reads check the identity revision, and
breakpoints still perform six live balance checks per caller.

Across each three-caller pass, cold allocations fell from 1,009 MB to
600–601 MB and process peak working set fell from 373–380 MB to 340–341 MB.
These are decimal MB. The largest allocation reduction came from sharing
the Brawl calculation. The three Brawl calls finished in 2.61–2.62 s versus
2.75–2.79 s previously. Cold latency was mixed elsewhere. The all-time
Standard build overview took 5.42–7.25 s with HybridCache, even with one
shared query. Single-caller cold allocations across all 22 cases rose from
776 MB to 791 MB.

#### General upgrade priorities before the fix

Two focused runs per version used Horner versus Nova with 50 extra warmups
and 100 timed hits per window. Both windows returned identical scores and
made zero warm database reads. The table shows the range of run medians
and average managed bytes allocated per hit, rounded.

| Window | Baseline ms | HybridCache ms | Isolated rollback ms | Bytes, baseline → HybridCache → rollback |
| --- | ---: | ---: | ---: | ---: |
| 90 days, 197 snapshots | 0.0051–0.0052 | 2.47–3.06 | 0.0054–0.0055 | 1,000 → 646,000 → 1,544 |
| 12 months, 1,636 snapshots | 0.0061 | 2.39–2.45 | 0.0057–0.0058 | 1,000 → 1,163,000 → 1,552 |

The isolated build changed only the general result lookup and write in
[BuildsService.General.cs](../src/server/dsstats.dbServices/Builds/BuildsService.General.cs)
to use the balance store's local memory cache. It preserved the 15-minute
lifetime, locks, version checks and stats keys. This isolates the cost of
reconstructing the response on a hit. The experiment shared mutable arrays
between callers. The application kept HybridCache and addressed the
copying cost separately.

Before rollout, also watch warm Synergy and patch name reads. In the
100-hit check they allocated about 13 KB and 42 KB per call respectively,
with medians of 0.53 ms and 0.29 ms. The local measurements cover service
calls and SQL counts. Production monitoring still needs HTTP latency,
database CPU and I/O, sustained memory pressure, and cache errors under
real traffic. No deployment, import or monthly publication was performed.

#### General priority snapshot

`GeneralSnapshot` exclusively owns the scored result. Its only public
operation creates a response with independent arrays for both the first
caller and later readers. It copies nested rankings, levels, changes and
research arrays while reusing immutable leaves. HybridCache reuses the
snapshot in process. There are no public data properties for the JSON
size check, so the same memory accounting caveat as for the other large
local snapshots applies.

The [regression test](../src/tests/dsstats.tests/BuildsService.Priorities.Tests.cs)
uses a 128-byte cache limit. It clears arrays in the cold response and the
first hit, checks the complete original response at minutes 1 and 14,
and verifies a fresh calculation at minute 15.

The local MySQL comparison used the same Horner versus Nova requests
against `572cbea4` and the snapshot implementation. In three fresh
Release processes per version, each window had 50 additional warmups
and 100 timed hits. The table shows medians across the three runs.

| Window | Warm median ms, before → after | Warm p95 ms, before → after | Allocated bytes per hit, before → after |
| --- | ---: | ---: | ---: |
| 90 days | 2.874 → 0.077 | 5.94 → 0.21 | 646,298 → 89,424 |
| 12 months | 2.546 → 0.170 | 10.10 → 0.35 | 1,163,026 → 167,508 |

Both versions returned the same scores and made zero warm queries.
Across another 12 rounds per window with the result evicted before each
round, the median 12-month hit took 2.26 ms before and 0.089 ms after.
Copying arrays still costs more than the original shared-reference
baseline. It preserves caller isolation without changing the public DTOs.

Mixed runs showed variable cold timings. A separate check removed only
the general result, keeping the balance tables hot. Two processes per
version each ran six warmup reloads and eight measured reloads per window
without interleaved hits. Median reload times went from 49.3 to 45.6 ms
over 90 days and from 303.4 to 296.6 ms over 12 months. Both versions
made three and five reads respectively. The first caller also gets an
independent copy, increasing median reload allocations from 4.02 to
4.09 MB and from 19.47 to 19.60 MB.

#### Published all-time priorities

On 2027-01-02 a Release probe at `5e3309d6` used the development database
(MySQL 9.7.4). The initial request returned `AwaitingActivation`. A single
connection held temporary tables for the publication inputs, checkpoints
and scores. The probe restricted the publisher to Horner versus Nova
in Commanders and called `RefreshUpgradePriorities` directly. The reader
used the original replay data and the temporary publication tables.
Persistent activation, checkpoint and score counts remained zero.

For the reference, the service clock was set before the earliest replay
so the open-ended live range scored all replays directly. With the clock
restored, 71 published months from February 2021 through December 2026
returned `Ready` with the same 22,212 snapshots and two rankings. The
comparison excluded `UpdatedUtc` and rounded percentages and contribution
points to nine decimal places, as in the [SQLite tests](../src/tests/dsstats.tests/BuildsService.Priorities.Tests.cs).

The first published read took 273 ms with five SQL reads after the balance
and coverage start were primed. After 20 warmups, 100 hits measured 0.88 ms
median, 1.35 ms p95 and about 365 KB allocated per call. Each hit read
coverage once and skipped monthly totals. Mutating both cold and warm
responses left subsequent hits intact. No cache errors were logged.

An unchanged refresh published zero months. Invalidating December's revision
forced live scoring for the gap. The next refresh republished only December.
Both results matched the reference. This exercised one matchup and the
service publication path. The scheduled job and full-database backfill
were outside this check.

### Steady-state memory with all query caches populated

The earlier allocation totals count temporary work. This comparison keeps
the results resident together. It uses the same local MySQL database and
Release revisions as the rollout rehearsal. The probe primes the importer
and fills 35 service cache entries, including balance state. A separate
in-process cache mimics the web host's ratings preview with one profile.
The measurements exclude the web server, background jobs, authentication
challenges and single-use replay handoffs.

The workload includes player-specific Count, Winrate, Timeline and Synergy,
a Winrate comparison, percentile rank and all five build detail queries.
It uses one representative request per path.
General priorities use 90 days. The all-time coverage check still returns
`AwaitingActivation`. The distribution and breakpoint samples both use
7,070 all-time Horner versus Nova pairs at `Breakpoint.All`.

The first pass uses one all-time Matrix. The second fills its 32 slots
with four periods (all time, last 90 days, last and previous 12 months),
two regions (all and region 1), two duration settings (default and at
least ten minutes) and both leaver settings. The probe drops response
references and checks that every Matrix hit returns the same object via
weak references. All other entries remain resident throughout these passes.

Three fresh processes per version ran in alternating order. All 64 requests
matched across versions after excluding the two load timestamps. All 32
Matrix filters returned games. Each full warm pass issued 11 expected live
reads and logged no cache errors. The following medians use decimal MB.

| Measurement | IMemoryCache | HybridCache |
| --- | ---: | ---: |
| Estimated cache footprint with one Matrix | 42.28 | 40.34 |
| Estimated cache footprint with 32 Matrices | 50.30 | 48.37 |
| Brawl history and 32 Matrices | 40.06 | 40.07 |
| Breakpoint sample and scenario | 3.98 | 0.71 |
| Upgrade distribution sample | 5.54 | 6.81 |
| Remaining cache entries | 0.72 | 0.79 |
| Whole probe, live managed heap with 32 Matrices | 142.83 | 143.02 |
| Whole probe, working set with 32 Matrices | 371.61 | 399.28 |

After three warm passes, the probe forced full collections and recorded
the managed heap and process working set. It then measured the drop in
live managed bytes after evicting Brawl, reloaded a single Matrix and
repeated the eviction. It cleared the other entries in groups. Each cache
estimate sums the drops for the selected Brawl size and the remaining
groups within each run. Pooled buffers can survive eviction.

HybridCache freed about 1.9 MB less on eviction. The total live managed
heap was nearly unchanged. Working set ranged from 368–374 MB for
IMemoryCache and 388–399 MB for HybridCache. It includes runtime and
native memory and can reflect earlier allocations. These short runs
do not establish a production memory ceiling. Distinct player, filter,
matchup and scenario keys can accumulate until expiry.

### Build and dependency checks

All five build targets above passed during migration. After the general
priority fix, the server build passed and the test solution passed 1,242
tests with 20 skipped. The [test project](../src/tests/dsstats.tests/dsstats.tests.csproj)
now references `Microsoft.AspNetCore.App` directly. NuGet prunes the standalone
`System.Formats.Cbor` 9.0.0 dependency, and the audited restore completed
without `NU1902`.

Dependency resolution was checked in an isolated harness
using the relevant registrations from all six hosts. The checks did not
start workers, run migrations or launch the desktop UI.

### Initial MySQL comparison (before the P1 fixes)

A read-only Release-mode sample used separate processes for the original
implementation (`14d13f8a`) and HybridCache. Each operation ran once with a
cold application cache, then ten times warm against the same local database.
Each pair below shows **original → HybridCache**. Query counts per request
were identical for both versions. Warm time and allocations are per-call
averages. Live managed memory is the change after collection from the start
of each group through the warm reads, including runtime and response objects.

| Query | Reads cold / warm | Cold ms | Warm ms | Warm bytes allocated | Live MB |
| --- | ---: | ---: | ---: | ---: | ---: |
| Timeline | 1 / 0 | 734 → 830 | 0.009 → 0.014 | 640 → 4,856 | 0.38 → 0.44 |
| Brawl Matrix | 46 / 0 | 3,325 → 3,588 | 0.017 → 0.015 | 1,373 → 2,148 | 34.60 → 38.41 |
| Upgrade distribution | 7 / 0 | 280 → 290 | 3.696 → 3.941 | 605,256 → 620,392 | 1.64 → 2.63 |
| Breakpoints | 8 / 6 | 145 → 165 | 8.914 → 8.460 | 1,137,968 → 1,174,586 | 0.65 → 1.44 |

Both versions returned the same aggregate counts. The 12-month Commanders
Timeline summed to 177,398. The all-time Brawl Matrix covered 140,306 games.
Horner versus Nova at five minutes over 90 days yielded 62 distribution
snapshots and 62 eligible breakpoint pairs. Breakpoints still query live
data on warm reads. The longest observed key was 224 characters. The largest
public JSON response was 331,214 bytes, separate from the in-memory history.

Cold reads took longer and live memory increased in this sample. A single
run cannot establish a latency trend. The concurrency tests verify the
benefit of sharing an in-flight load. Monitor memory, especially during Brawl
refresh, and cold latency alongside query counts during rollout.

### P1 benchmark rerun

The comparison used `main` at `14d13f8a`, HybridCache before the two fixes
at `9f86f787`, and the revised code at `b7497bf1`. Three Release processes ran
per version in rotating order against local MySQL using read-only queries.
The table reports medians. Allocations are cumulative across each group of
callers. They do not measure peak memory or the retained size of an entry.

| Workload | Main | Before fixes | After fixes |
| --- | ---: | ---: | ---: |
| Warm Abathur catalog lookup, bytes per call | 248 | 67,502 | 256 |
| Warm Abathur catalog lookup, µs per call | 0.80 | 1,075 | 0.48 |
| Four Matrix requests, cold history, MB allocated | 954.2 | 958.6 | 509.4 |
| Four Matrix requests, cold history, ms elapsed | 3,842 | 3,770 | 3,341 |
| Four Matrix misses, warm history, MB allocated | 789.2 | 789.3 | 197.6 |
| Four Matrix misses, warm history, ms elapsed | 702 | 880 | 616 |
| Four Matrix hits, warm history, ms elapsed | 0.18 | 0.16 | 0.20 |
| Single Matrix miss, warm history, MB allocated | 197.3 | 197.3 | 197.2 |

The catalog test primed the map, ran ten warmups and averaged 100 reads.
All versions returned 15 Abathur entries with matching cost and life totals
and zero warm queries. Sub-microsecond timings vary between runs.

The Matrix test synchronized four callers requesting all-time Brawl data
(140,306 games), toggled leavers to miss only the Matrix cache, then repeated
the same request. All versions read history with 46 queries and issued zero
further queries for the two warm-history groups. Both miss groups produced
one shared response in the revised version and four distinct responses in
each baseline. One calculation still allocates about 197 MB. Different
filters can still run concurrently.

The original single-request benchmark also ran three times per version.
All nine runs returned the same counts and query totals as the initial
comparison. The following are median first reads in a fresh process, with
ten warm calls following each first read.

| Query | Main ms | Before fixes ms | After fixes ms | Warm bytes per call before → after fixes |
| --- | ---: | ---: | ---: | ---: |
| Timeline | 837 | 838 | 794 | 4,856 → 4,856 |
| Brawl Matrix | 3,563 | 3,573 | 3,470 | 2,148 → 2,500 |
| Upgrade distribution | 296 | 339 | 309 | 620,392 → 620,392 |
| Breakpoints | 152 | 188 | 187 | 1,173,496 → 1,173,689 |

The coordinator added about 350 bytes to a warm Matrix hit in this sample.
The single-request timing differences are small or noisy. The repeatable
benefits were fewer duplicate calculations and lower catalog allocations.

To distinguish process startup from cache refresh, a separate run warmed up
each operation once and then cleared the local cache before three more
loads in the same process. Median reload times were as follows.

| Query | Main ms | Before fixes ms | After fixes ms |
| --- | ---: | ---: | ---: |
| Timeline | 646 | 646 | 661 |
| Brawl Matrix | 2,449 | 2,362 | 2,447 |
| Upgrade distribution | 40.8 | 45.4 | 41.8 |
| Breakpoints | 32.1 | 33.7 | 31.2 |

Clearing the Brawl cache and collecting garbage released about 32.04 MB
in all three versions. The larger initial live-memory delta includes
process overhead whose exact source remains unconfirmed. The P1 changes
primarily reduce temporary allocations under concurrent requests.

### P2 benchmark rerun

The P2 comparison used the same read-only local MySQL database and Release
configuration. The baselines were `main` at `14d13f8a` and P1 at `ec49ec5c`.
P2 was measured at `d80cafb6`. Both windows used Horner versus Nova at five
minutes. The 90-day sample had 62 pairs and the all-time sample had 6,958.

To exercise the daily sample independently of the scenario cache, each
round started with empty caches and primed Weapons at enemy level zero.
The next seven requests covered the remaining combinations of direction
and enemy level. Repeating those seven measured completed scenario hits.
The distribution workload averaged ten reads of a primed distribution.
Each version ran in three fresh processes in rotating order, with one warmup
and three measured rounds per window in each process. Figures below are
medians of the nine per-round averages for a single request.

| Workload | Main ms | P1 ms | P2 ms | Main bytes | P1 bytes | P2 bytes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 90 days, new scenario | 10.86 | 10.96 | 10.45 | 1,169,829 | 1,271,413 | 1,202,292 |
| 90 days, scenario hit | 10.97 | 10.89 | 11.82 | 1,138,396 | 1,159,491 | 1,159,937 |
| 90 days, distribution | 3.68 | 3.76 | 4.02 | 604,692 | 620,176 | 604,900 |
| All time, new scenario | 6.94 | 11.30 | 7.28 | 1,226,632 | 4,395,122 | 1,312,915 |
| All time, scenario hit | 6.52 | 6.65 | 6.51 | 1,139,444 | 1,223,020 | 1,223,120 |
| All time, distribution | 6.01 | 5.94 | 5.78 | 2,433,032 | 2,567,974 | 2,445,856 |

Serialized response checksums agreed across versions for all eight scenarios
and the distribution, excluding only the distribution load timestamp.
Each breakpoint request still made six live review queries. Warm distribution
reads made none. Bytes measure cumulative managed allocations per request.

For the all-time sample, switching scenarios allocated 70% fewer bytes than
P1 and took 36% less time. Reuse of the observed pair counts reduced warm
distribution allocations by 2.5% over 90 days and 4.8% over all time.
The 90-day distribution and scenario-hit medians were slower, with overlapping
timing ranges across the runs. Repeated hits bypass the paired sample entirely.

The original four-query benchmark also ran three times per version.
Timeline, Brawl, distribution and breakpoint results had the same counts
and database reads across all nine runs. The following table compares
the median first load in a fresh process with the median of three cache
reloads after warmup in one process. A reload clears all local entries,
including the paired sample, before measuring a new request.

| Query | First load ms, main / P1 / P2 | Reload ms, main / P1 / P2 |
| --- | ---: | ---: |
| Timeline | 779 / 797 / 796 | 653 / 647 / 651 |
| Brawl Matrix | 3,444 / 3,522 / 3,552 | 2,408 / 2,424 / 2,409 |
| 90-day distribution | 293 / 315 / 332 | 40.9 / 43.4 / 41.1 |
| 90-day breakpoints | 152 / 183 / 191 | 31.9 / 32.4 / 31.2 |
| All-time distribution | — | 1,189 / 1,133 / 1,156 |
| All-time breakpoints | — | 693 / 710 / 707 |

First reads of both 90-day queries were slower than P1 in this sample.
Cache reload times were mixed. The all-time distribution allocated 149.5 MB
on reload versus 149.3 MB with P1. The all-time breakpoint reload allocated
37.7 MB versus 41.0 MB with P1. These measurements include EF Core work.

A separate memory check primed two all-time requests, then kept eight more
equivalent samples cached under distinct upper rating bounds at or above the
maximum. All returned 6,958 pairs. After each addition the harness forced
collection and measured the change in live managed bytes. A breakpoint
request adds a sample and one scenario. A distribution request adds one
sample. The median change across eight additions estimates the incremental
cost, with noise from runtime allocations and buffer pools.

| Additional all-time request | Main | P1 | P2 |
| --- | ---: | ---: | ---: |
| Breakpoint sample and scenario | 1,683 KB | 656 KB | 428 KB |
| Distribution sample | 192 KB | 149 KB | 213 KB |

The frozen pair lookups use about 64 KB more live memory per all-time
distribution than P1 in this check. They save about 122 KB of temporary
allocations per warm calculation. Monitor the number of distinct cached
distributions alongside the hit rate.
