using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace dsstats.migrations.postgresql.Migrations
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
                    ReplayId = table.Column<int>(type: "integer", nullable: false),
                    Ordinal = table.Column<int>(type: "integer", nullable: false),
                    ModifierId = table.Column<byte>(type: "smallint", nullable: false),
                    UnknownName = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true)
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
                });

            migrationBuilder.CreateTable(
                name: "ReplayPlayerAuras",
                columns: table => new
                {
                    ReplayPlayerId = table.Column<int>(type: "integer", nullable: false),
                    Ordinal = table.Column<int>(type: "integer", nullable: false),
                    AuraId = table.Column<byte>(type: "smallint", nullable: false),
                    GameLoop = table.Column<int>(type: "integer", nullable: false),
                    UnknownName = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true)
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
                });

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
