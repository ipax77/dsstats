
# dsstats Server

This repository contains the server-side components for the dsstats project, including the API, web interface, and database migrations.

## Project Structure

The solution is divided into several projects:

*   **dsstats.api:** The main ASP.NET Core web API that serves data to the clients.
*   **dsstats.web:** A web application that provides a user interface for the dsstats project.
*   **dsstats.db:** Contains the Entity Framework Core database context and models.
*   **dsstats.dbServices:** Contains services for accessing and manipulating the database.
*   **dsstats.apiServices:** Contains services used by the API.
*   **dsstats.migrations.mysql:** Contains the database migrations for MySQL.
*   **dsstats.migrations.postgresql:** Contains the database migrations for PostgreSQL.
*   **dsstats.migrations.sqlite:** Contains the database migrations for SQLite.
*   **dsstats.ratings:** Contains the logic for calculating player ratings.
*   **sc2arcade.crawler:** A service for crawling SC2 arcade data.

## Getting Started

### Prerequisites

*   [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
*   MySQL 8 (a Docker setup is available in the `docker` folder for use with WSL)
*   [Optional] Other database providers like PostgreSQL or SQLite.

### Running the application

1.  Clone the repository:
    ```bash
    git clone https://github.com/ipax77/dsstats10.git
    ```
2.  Navigate to the server directory:
    ```bash
    cd dsstats10/src/server
    ```
3.  Set up the database:
    *   Start the MySQL Docker container:
        ```bash
        cd docker
        docker-compose up -d
        ```

4.  Run the API:
    ```bash
    cd ../dsstats.api
    dotnet run
    ```

5.  Run the web project:
    ```bash
    cd ../dsstats.web
    dotnet run
    ```

## Monthly Upgrade Impact totals

The `UpgradeImpactMonthly` migration drops both daily aggregate tables. After deployment,
an administrator must start the first rebuild with `POST /api10/Admin/trigger-upgrade-impact`.
That first start enables automatic updates after successful nightly ratings publication.
See the [migration, trigger and recovery instructions](../docs/build-upgrade-priorities.md#deployment-and-first-calculation).

## Replay identity and duplicate detection

Apply the replay identity migration before deploying the matching API.
Cross-hash consolidation defaults to off. See the [replay identity plan](../../PLAN.md)
for the read-only audit commands, benchmark, conflict handling and rollout checklist.

## Rolling out replay random seeds on MySQL

Apply `20261212060500_ReplayRandomSeed` with the [server migration bundle](../../DEPLOY.md#ef-migration-and-downgrade-policy)
before activating the API, then release the clients. Review earlier pending
migrations separately. The migration appends nullable `Replays.RandomSeed`
without an index, a data update or a replay hash change. It requires
[instant DDL](https://dev.mysql.com/doc/refman/8.4/en/innodb-online-ddl-operations.html)
and fails if the table cannot support it. Avoid long-running transactions
during deployment because even instant DDL needs a metadata lock. If the
bundle fails, check the column and EF history before retrying. Keep the
instant requirement in place.

Service and MAUI migrate their local SQLite databases on startup. mydsstats
stores the optional field in its existing IndexedDB replay payload. Older
uploads remain valid. Missing seeds stay NULL until a new upload with the
same replay hash provides one. Zero is a valid seed. Existing files are
not automatically reprocessed.

After a new client uploads a replay, check recent rows by primary key.

```sql
SELECT ReplayId, ReplayHash, RandomSeed
FROM Replays ORDER BY ReplayId DESC LIMIT 10;
```

For an application rollback, leave the column in place. Downgrading the
schema discards collected seeds.

## Arcade summaries and seed matching

The migration `20261215091000_ArcadeReplaySummaries` renames
`ArcadeReplayS2gsHashes` in place and preserves each ID, hash and relationship.
It adds nullable `RandomSeed`, `DurationSeconds`, `EndedAt` (UTC) and
`LobbyMode`. It leaves existing `ArcadeReplays` rows, duration estimates,
links and rating eligibility unchanged.

### Deployment order

1. Pause archive imports. Back up the database and review any pending
   migrations, including the original hash table and uploaded replay seed.
   Allow long-running jobs to finish before acquiring metadata locks.
2. Apply the [server migration bundle](../../DEPLOY.md#ef-migration-and-downgrade-policy)
   with the API stopped. If a MySQL DDL step fails, inspect the table name,
   columns and migration history before retrying.
3. Start the matching API release and resume imports with its updated tools.
   Leave `dsstats:UseArcadeSeeds` at its default of `false` during collection.
   The v2 crawler fills missing fields on revisits. A v1 archive alone cannot
   supply summary data. No S2GS download is needed.
4. Check coverage by region and run the [read-only comparison](../tools/sc2arcade.backfill/README.md#compare-replay-matching).
   Review disagreements and ambiguous matches before opting in with
   `dsstats:UseArcadeSeeds=true` and restarting the API. Apply the same
   setting to any backfill configuration used for finalization.

The crawl log reports eligible and seeded observations. Enable Information
logging for `dsstats.dbServices.ImportService` for late seed counts and new
versus late durations crossing the 300-second threshold. These counts describe
observations during import. To check stored coverage over a recent period, run

```sql
SELECT a.RegionId, COUNT(*) AS Replays, COUNT(s.Hash) AS Summaries,
       COUNT(s.RandomSeed) AS Seeded, COUNT(s.DurationSeconds) AS Durations,
       SUM(CASE WHEN (s.DurationSeconds > 300) <> (a.Duration > 300)
                THEN 1 ELSE 0 END) AS CutoffCrossings
FROM ArcadeReplays AS a
LEFT JOIN ArcadeReplaySummaries AS s USING (ArcadeReplayId)
WHERE a.CreatedAt >= UTC_TIMESTAMP() - INTERVAL 5 DAY
GROUP BY a.RegionId;
```

With seed matching enabled, late seeds trigger a bounded recheck. Existing
links are preserved and contradictions logged. Use explicit historical
recovery to consider older unlinked games after enabling the switch.
Daily rating jobs keep their incremental scope.

To stop making new seed-based decisions, disable the switch. This leaves
existing links intact. A binary rollback across the table rename also
requires restoring the old schema. Pause writers and preserve a backup of
the summaries first. Downgrading to `20261212060500_ReplayRandomSeed`
renames the table back and discards the four new fields.

## 2026 Year in Review

The dashboard links to `/year-in-review/2026`. The website navigation also
links there through January 2027 UTC. The global page searches the ratings
leaderboard by name and region. Search results, lineup names and profile
headers link to live player recaps for the selected rating type. **Copy link**
shares the current review URL. Both views use the game's UTC date
and require a regular rating for an uploaded 3v3 replay without leavers.

The global banner counts replays, distinct players, total replay time (each
match counted once) and average duration. The personal banner shows games,
win rate, time played and the highest post-match rating recorded in those
games. Missing individual ratings do not exclude games from the other totals.

Personal summaries rank teammates by games together, and opponents separately
by losses and wins from the profile player's perspective. Each category uses
the lowest player ID to break ties. One opponent can lead both categories.
Portraits show each player's most-used commander in that role. Selecting a
player opens their profile in the same rating category.

The global summary shows the longest win streak. Personal summaries show
both win and loss streaks. Streaks count consecutive qualifying games per
player and rating type in 2026. Games are ordered by UTC game time,
then replay ID. Ties go to the first player to reach that length, with the
lowest player ID breaking ties in the same game. Each card shows the lineup
and opens the replay from the last game of the streak.

In production, `TimedHostedService` publishes the global results after the
nightly ratings update. Until the first successful refresh the page shows a
pending message. Subsequent refresh failures leave the previous result available.

- Keep the API's snapshot directory writable and persistent. It defaults to
  `year-review` under `UploadStorage:ReplayBaseDir`. Set `YearReview:Directory`
  to override it. The API replaces `2026.json` atomically.
- Set `YearReview:Weekly` to `true` to refresh every seven days instead of daily.
  The first successful run after January 2027 finalizes the global results
  regardless of cadence. It includes imports through January 31 UTC.
  Later uploads can still appear in live player summaries.

## Contributing

Contributions are welcome! Please feel free to open an issue or submit a pull request.

1.  Fork the Project.
2.  Create your Feature Branch (`git checkout -b feature/AmazingFeature`).
3.  Commit your Changes (`git commit -m 'Add some AmazingFeature'`).
4.  Push to the Branch (`git push origin feature/AmazingFeature`).
5.  Open a Pull Request.
