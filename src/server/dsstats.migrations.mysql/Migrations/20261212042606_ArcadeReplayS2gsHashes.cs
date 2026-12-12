using dsstats.db;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace dsstats.migrations.mysql.Migrations;

[DbContext(typeof(DsstatsContext))]
[Migration("20261212042606_ArcadeReplayS2gsHashes")]
public sealed class ArcadeReplayS2gsHashes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ArcadeReplayS2gsHashes",
            columns: table => new
            {
                ArcadeReplayId = table.Column<int>(type: "int", nullable: false),
                Hash = table.Column<byte[]>(type: "binary(32)", fixedLength: true, maxLength: 32, nullable: false)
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
            })
            .Annotation("MySql:CharSet", "utf8mb4");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.DropTable("ArcadeReplayS2gsHashes");
}
