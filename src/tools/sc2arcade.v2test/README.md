# SC2Arcade v2 five-day experiment

Run from the repository root, today and on subsequent days:

```powershell
dotnet run --project src/tools/sc2arcade.v2test -- fetch
```

This standalone .NET 10 diagnostic reads the production API at `https://sc2arcade.com/api/v2/` anonymously. It does not
connect to a database or change the production crawler. It fetches Direct Strike
on NA (region 1, map 208271) and EU (region 2, map 140436), matching the normal
crawler's UTC-midnight-minus-five-days cutoff. The upper bound is the run's start.
It includes every concluded lobby, including abandoned or unresolved ones.

Each invocation creates a new directory under `artifacts/sc2arcade-v2test/`.
The second completed run automatically compares with the most recent earlier
completed run. A completed run has reached the cutoff in both regions; a run
that exhausted accessible history early is partial even if every request succeeded.
No scheduling is installed: rerun the command manually tomorrow.

## Outputs

- `snapshot.json`: normalized lobby data, exact window bounds, per-region coverage
  and run status. Lobbies are keyed by region/epoch/id, players by full handle.
- `pages/*.json`: original response bodies with request/response timestamps,
  HTTP status, selected diagnostic headers and request deadlines. Entire cutoff
  pages are saved; only records inside the window enter the snapshot.
- `summary.json` / `summary.csv`: totals by region, UTC creation date, variant and
  match state, primarily counting lobbies with a determined winning team.
  Explicit player result completeness is retained as a secondary diagnostic.
- `lobbies.csv`: one row per lobby for inspection.
- `players.csv`: explicit API result and derived team outcome, separately.
- `comparison.json` / `comparison.csv`: changed, new, newly observed, aged-out
  and missing-in-overlap lobbies, including player result additions, corrections
  and removals. Missing lobbies are not assumed deleted.
- `comparison-summary.json`: shared/unchanged counts, change categories, and
  match/result changes by region and lobby age at its baseline observation,
  including newly determined winners and changes to previously known winners.

Comparison treats `match -> match` with added player results as an update.
Match state/reason/hash, end time, match players and teams are compared, as are
lobby status, variant, close time and roster. Display names, portraits and polling
timestamps do not cause false updates. One explicit `win` is enough to determine
the winning team when all explicit winners have a known, identical team. All
players on that team receive a derived `win`; players on other known teams receive
a derived `loss`. This does not overwrite the API's explicit result fields.
Conflicting winners, missing winner teams and loss-only evidence stay unresolved.
The legacy converter also derives a team winner from individual wins, but uses
a majority when both teams have winning evidence; this experiment deliberately
requires no opposing winner, as requested. Raw v2 match team numbers (zero-based)
and roster team numbers are kept independently.

`NewLobby` means created after the previous run's upper bound. `NewlyObserved`
means an older lobby appeared for the first time (for example, it concluded later).
`OutsideWindow` means it aged out of the moving window. `MissingInOverlap` needs
investigation; an API collection is a sequence of observations, not an atomic
snapshot of the server. Age buckets show when delayed changes were observed,
not the exact time they became available upstream. Compare more days before
choosing a shorter refresh window.

To compare two saved runs offline (including partial runs, clearly labelled as
incomplete coverage), run:

```powershell
dotnet run --project src/tools/sc2arcade.v2test -- compare --before artifacts/sc2arcade-v2test/<older-run> --after artifacts/sc2arcade-v2test/<newer-run>
```

This writes comparison reports into the newer run, replacing only its previous
comparison reports. Fetches never replace previous snapshots or raw responses.
Summaries can also be regenerated offline after changes to diagnostic reporting:

```powershell
dotnet run --project src/tools/sc2arcade.v2test -- report --run artifacts/sc2arcade-v2test/<run>
```

## Pacing and failures

Requests are sequential, with 50 rows requested per page (the live anonymous
maximum) and opaque cursors. The v2 adapter uses a three-second minimum when
successful responses omit quota headers, comfortably below the draft anonymous
budget of 30 requests per 10 seconds, even at the documented list cost of 2.
See https://tmp.talv.space/sc2arcade/api-v2/contract/ (these limits remain a draft).
The production policy handles `Retry-After` and legacy quota headers; the adapter
also honors exhausted structured `RateLimit` policies. Unrecognized quota headers
retain the conservative 60-second fallback. Any HTTP failure still stops the run.
The deadline is saved between runs; a root-directory
lock prevents simultaneous fetches into the same output directory.

The first HTTP failure, invalid response, repeated cursor, timeout or cancellation
stops requests for all regions. Partial data is retained. There are no automatic
retries or authentication fallbacks; inspect the saved error before explicitly
starting another fetch. A process killed abruptly leaves a `Running` snapshot
and raw pages; it will not be selected as a completed comparison baseline.
API history/depth limits are reported as limited coverage, never as five days
successfully collected. A new fetch starts at the newest page; there is no resume
command because each run is a fresh observation for comparison.

Exit codes: `0` complete fetch or successful offline comparison, `2` partial or
failed fetch, `130` cancellation, `1` command/file error.

The output is git-ignored local data. Preserve it for tomorrow; release packaging
may clear `artifacts/` if used with its default output path. Use a separate release
output directory, or set `fetch --output <another-local-directory>` consistently.

## Offline tests

```powershell
dotnet test src/tests/sc2arcade.v2test.tests/sc2arcade.v2test.tests.csproj
```

These tests use fake HTTP responses and do not call the live API. The project is
also included in `src/tests/dsstats.tests/dsstats.tests.sln`.
