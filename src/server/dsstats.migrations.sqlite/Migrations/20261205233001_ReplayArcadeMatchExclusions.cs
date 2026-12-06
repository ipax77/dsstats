using System;
using Microsoft.EntityFrameworkCore.Migrations;
#nullable disable
namespace dsstats.migrations.sqlite.Migrations;

public partial class ReplayArcadeMatchExclusions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ReplayArcadeMatchExclusions",
            columns: table => new
            {
                ReplayId = table.Column<int>(type: "INTEGER", nullable: false),
                Reason = table.Column<string>(type: "TEXT", maxLength: 250, nullable: false),
                ExcludedAtUtc = table.Column<DateTime>(type: "TEXT", precision: 0, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ReplayArcadeMatchExclusions", x => x.ReplayId);
                table.ForeignKey("FK_ReplayArcadeMatchExclusions_Replays_ReplayId",
                    x => x.ReplayId, "Replays", "ReplayId", onDelete: ReferentialAction.Cascade);
            });
    }
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable("ReplayArcadeMatchExclusions");
}
