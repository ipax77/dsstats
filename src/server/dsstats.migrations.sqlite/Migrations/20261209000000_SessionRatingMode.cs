using dsstats.db;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace dsstats.migrations.sqlite.Migrations;

[DbContext(typeof(DsstatsContext))]
[Migration("20261209000000_SessionRatingMode")]
public sealed class SessionRatingMode : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
        => migrationBuilder.AddColumn<int>(name: "SessionRatingMode", table: "MauiConfig",
            type: "INTEGER", nullable: false, defaultValue: 0);

    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql("ALTER TABLE MauiConfig DROP COLUMN SessionRatingMode");
}
