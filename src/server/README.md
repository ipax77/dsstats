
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

## Rolling out arcade summary hashes on MySQL

Apply `20261212042606_ArcadeReplayS2gsHashes` before deploying the updated crawler
or import tools. Review any earlier pending migrations separately. This migration
creates an empty table with one 32-byte SHA-256 per `ArcadeReplayId` and leaves
existing replay rows unchanged.

Schedule the migration outside long-running jobs. The foreign key can require
[metadata locks on related tables](https://dev.mysql.com/doc/refman/8.4/en/create-table-foreign-keys.html).
When running the reviewed SQL in a dedicated session, consider
`SET SESSION lock_wait_timeout = 5;` before the migration to bound each
[metadata lock wait](https://dev.mysql.com/doc/refman/8.4/en/server-system-variables.html#sysvar_lock_wait_timeout).
On timeout, check the table and migration history before retrying.

The v2 crawler fills missing hashes when it revisits eligible lobbies. Older rows
outside the crawl window need a source that still has the hash. Legacy v1 data
alone cannot supply it. To verify a sample after the next crawl, run

```sql
SELECT h.ArcadeReplayId, a.RegionId, LOWER(HEX(h.Hash)) AS S2gsHash
FROM ArcadeReplayS2gsHashes AS h
JOIN ArcadeReplays AS a USING (ArcadeReplayId)
ORDER BY h.ArcadeReplayId DESC
LIMIT 10;
```

For an application rollback, leave the table in place. Reverting the migration
drops all collected hashes.

## Contributing

Contributions are welcome! Please feel free to open an issue or submit a pull request.

1.  Fork the Project.
2.  Create your Feature Branch (`git checkout -b feature/AmazingFeature`).
3.  Commit your Changes (`git commit -m 'Add some AmazingFeature'`).
4.  Push to the Branch (`git push origin feature/AmazingFeature`).
5.  Open a Pull Request.
