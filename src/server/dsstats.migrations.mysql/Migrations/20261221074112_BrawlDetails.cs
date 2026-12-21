using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace dsstats.migrations.mysql.Migrations
{
    /// <inheritdoc />
    public partial class BrawlDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ReplayBrawlModifiers",
                columns: table => new
                {
                    ReplayId = table.Column<int>(type: "int", nullable: false),
                    Ordinal = table.Column<int>(type: "int", nullable: false),
                    ModifierId = table.Column<byte>(type: "tinyint unsigned", nullable: false),
                    UnknownName = table.Column<string>(type: "varchar(80)", maxLength: 80, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReplayBrawlModifiers", x => new { x.ReplayId, x.Ordinal });
                    table.ForeignKey(
                        name: "FK_ReplayBrawlModifiers_Replays_ReplayId",
                        column: x => x.ReplayId,
                        principalTable: "Replays",
                        principalColumn: "ReplayId",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ReplayPlayerAuras",
                columns: table => new
                {
                    ReplayPlayerId = table.Column<int>(type: "int", nullable: false),
                    Ordinal = table.Column<int>(type: "int", nullable: false),
                    AuraId = table.Column<byte>(type: "tinyint unsigned", nullable: false),
                    GameLoop = table.Column<int>(type: "int", nullable: false),
                    UnknownName = table.Column<string>(type: "varchar(80)", maxLength: 80, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReplayPlayerAuras", x => new { x.ReplayPlayerId, x.Ordinal });
                    table.ForeignKey(
                        name: "FK_ReplayPlayerAuras_ReplayPlayers_ReplayPlayerId",
                        column: x => x.ReplayPlayerId,
                        principalTable: "ReplayPlayers",
                        principalColumn: "ReplayPlayerId",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_ReplayBrawlModifiers_ModifierId_ReplayId",
                table: "ReplayBrawlModifiers",
                columns: new[] { "ModifierId", "ReplayId" });

            migrationBuilder.CreateIndex(
                name: "IX_ReplayPlayerAuras_AuraId_ReplayPlayerId",
                table: "ReplayPlayerAuras",
                columns: new[] { "AuraId", "ReplayPlayerId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReplayBrawlModifiers");

            migrationBuilder.DropTable(
                name: "ReplayPlayerAuras");
        }
    }
}
