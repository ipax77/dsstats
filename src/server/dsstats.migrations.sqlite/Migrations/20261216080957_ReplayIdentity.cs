using System;
using dsstats.db;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace dsstats.migrations.sqlite.Migrations
{
    /// <inheritdoc />
    [DbContext(typeof(DsstatsContext))]
    [Migration("20261216080957_ReplayIdentity")]
    public sealed class ReplayIdentity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ReplayHashAliases",
                columns: table => new
                {
                    Hash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    ReplayId = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReplayHashAliases", x => x.Hash);
                    table.ForeignKey(
                        name: "FK_ReplayHashAliases_Replays_ReplayId",
                        column: x => x.ReplayId,
                        principalTable: "Replays",
                        principalColumn: "ReplayId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ReplayImportConflicts",
                columns: table => new
                {
                    Fingerprint = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    ReplayHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    CanonicalHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    StoredSeed = table.Column<long>(type: "INTEGER", nullable: true),
                    IncomingSeed = table.Column<long>(type: "INTEGER", nullable: true),
                    Gametime = table.Column<DateTime>(type: "TEXT", nullable: false),
                    DetectedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Source = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReplayImportConflicts", x => x.Fingerprint);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Replays_RegionId_RandomSeed_Gametime",
                table: "Replays",
                columns: new[] { "RegionId", "RandomSeed", "Gametime" });

            migrationBuilder.CreateIndex(
                name: "IX_ReplayHashAliases_ReplayId",
                table: "ReplayHashAliases",
                column: "ReplayId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReplayHashAliases");

            migrationBuilder.DropTable(
                name: "ReplayImportConflicts");

            migrationBuilder.DropIndex(
                name: "IX_Replays_RegionId_RandomSeed_Gametime",
                table: "Replays");
        }
    }
}
