using dsstats.db;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace dsstats.migrations.sqlite.Migrations;

[DbContext(typeof(DsstatsContext))]
[Migration("20261221120000_Sc2DiscoveryFolders")]
public sealed class Sc2DiscoveryFolders : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("Sc2Directories", "MauiConfig", "TEXT", nullable: false, defaultValue: "[]");
        migrationBuilder.AddColumn<string>("AdditionalFolders", "Sc2Profiles", "TEXT", nullable: false, defaultValue: "[]");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("ALTER TABLE Sc2Profiles DROP COLUMN AdditionalFolders");
        migrationBuilder.Sql("ALTER TABLE MauiConfig DROP COLUMN Sc2Directories");
    }
}
