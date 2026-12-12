using dsstats.db;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace dsstats.migrations.postgresql.Migrations;

[DbContext(typeof(DsstatsContext))]
[Migration("20261212042616_ArcadeReplayS2gsHashes")]
public sealed class ArcadeReplayS2gsHashes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ArcadeReplayS2gsHashes",
            columns: table => new
            {
                ArcadeReplayId = table.Column<int>(type: "integer", nullable: false),
                Hash = table.Column<byte[]>(type: "bytea", fixedLength: true, maxLength: 32, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ArcadeReplayS2gsHashes", x => x.ArcadeReplayId);
                table.ForeignKey(
                    name: "FK_ArcadeReplayS2gsHashes_ArcadeReplays_ArcadeReplayId",
                    column: x => x.ArcadeReplayId,
                    principalTable: "ArcadeReplays",
                    principalColumn: "ArcadeReplayId",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.DropTable("ArcadeReplayS2gsHashes");
}
