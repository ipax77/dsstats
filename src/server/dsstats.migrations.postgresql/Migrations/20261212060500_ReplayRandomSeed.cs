using dsstats.db;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace dsstats.migrations.postgresql.Migrations;

[DbContext(typeof(DsstatsContext))]
[Migration("20261212060500_ReplayRandomSeed")]
public sealed class ReplayRandomSeed : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
        => migrationBuilder.AddColumn<long>(name: "RandomSeed", table: "Replays", type: "bigint", nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.DropColumn(name: "RandomSeed", table: "Replays");
}
