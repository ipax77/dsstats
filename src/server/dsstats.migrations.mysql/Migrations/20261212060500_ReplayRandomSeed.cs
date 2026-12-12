using dsstats.db;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace dsstats.migrations.mysql.Migrations;

[DbContext(typeof(DsstatsContext))]
[Migration("20261212060500_ReplayRandomSeed")]
public sealed class ReplayRandomSeed : Migration
{
    // Fail if the server cannot apply this as a metadata-only change.
    protected override void Up(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql("ALTER TABLE `Replays` ADD COLUMN `RandomSeed` BIGINT NULL, ALGORITHM=INSTANT;");

    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql("ALTER TABLE `Replays` DROP COLUMN `RandomSeed`, ALGORITHM=INSTANT;");
}
