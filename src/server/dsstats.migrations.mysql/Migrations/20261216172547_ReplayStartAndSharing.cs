using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace dsstats.migrations.mysql.Migrations
{
    /// <inheritdoc />
    public partial class ReplayStartAndSharing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE Replays
                    ADD COLUMN GameStartHash varchar(64) NULL,
                    ADD COLUMN GameStartTime datetime(3) NULL,
                    ADD COLUMN GameStartTimeSource int NOT NULL DEFAULT 0,
                    ADD COLUMN RecordingDurationMs int NULL,
                    ALGORITHM=INSTANT;
                """);

            migrationBuilder.CreateTable(
                name: "ReplayIdentityLock",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReplayIdentityLock", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ReplayMetadataAudits",
                columns: table => new
                {
                    ReplayMetadataAuditId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    RunId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ReplayId = table.Column<int>(type: "int", nullable: false),
                    Hash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    EndTicks = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Status = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Before = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    After = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Superseded = table.Column<bool>(type: "tinyint(1)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReplayMetadataAudits", x => x.ReplayMetadataAuditId);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ReplayRatingQueue",
                columns: table => new
                {
                    ReplayId = table.Column<int>(type: "int", nullable: false),
                    Revision = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    QueuedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReplayRatingQueue", x => x.ReplayId);
                    table.ForeignKey(
                        name: "FK_ReplayRatingQueue_Replays_ReplayId",
                        column: x => x.ReplayId,
                        principalTable: "Replays",
                        principalColumn: "ReplayId",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ReplayRecordings",
                columns: table => new
                {
                    Hash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    EndTicks = table.Column<long>(type: "bigint", nullable: false),
                    ReplayId = table.Column<int>(type: "int", nullable: false),
                    Duration = table.Column<int>(type: "int", nullable: false),
                    RecordingDurationMs = table.Column<int>(type: "int", nullable: true),
                    PlaybackSource = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Selected = table.Column<bool>(type: "tinyint(1)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReplayRecordings", x => new { x.Hash, x.EndTicks });
                    table.ForeignKey(
                        name: "FK_ReplayRecordings_Replays_ReplayId",
                        column: x => x.ReplayId,
                        principalTable: "Replays",
                        principalColumn: "ReplayId",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ReplayShareConflicts",
                columns: table => new
                {
                    Version = table.Column<int>(type: "int", nullable: false),
                    Digest = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ReplayId = table.Column<int>(type: "int", nullable: false),
                    DetectedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReplayShareConflicts", x => new { x.Version, x.Digest, x.ReplayId });
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ReplayShares",
                columns: table => new
                {
                    Version = table.Column<int>(type: "int", nullable: false),
                    Digest = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ReplayId = table.Column<int>(type: "int", nullable: false),
                    Ambiguous = table.Column<bool>(type: "tinyint(1)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReplayShares", x => new { x.Version, x.Digest });
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.InsertData(
                table: "ReplayIdentityLock",
                columns: new[] { "Id", "Revision" },
                values: new object[] { 1, 0L });

            migrationBuilder.CreateIndex(
                name: "IX_ReplayMetadataAudits_RunId_ReplayId",
                table: "ReplayMetadataAudits",
                columns: new[] { "RunId", "ReplayId" });

            migrationBuilder.CreateIndex(
                name: "IX_ReplayRecordings_ReplayId",
                table: "ReplayRecordings",
                column: "ReplayId");

            migrationBuilder.CreateIndex(
                name: "IX_ReplayShares_ReplayId",
                table: "ReplayShares",
                column: "ReplayId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReplayIdentityLock");

            migrationBuilder.DropTable(
                name: "ReplayMetadataAudits");

            migrationBuilder.DropTable(
                name: "ReplayRatingQueue");

            migrationBuilder.DropTable(
                name: "ReplayRecordings");

            migrationBuilder.DropTable(
                name: "ReplayShareConflicts");

            migrationBuilder.DropTable(
                name: "ReplayShares");

            migrationBuilder.DropColumn(
                name: "GameStartHash",
                table: "Replays");

            migrationBuilder.DropColumn(
                name: "GameStartTime",
                table: "Replays");

            migrationBuilder.DropColumn(
                name: "GameStartTimeSource",
                table: "Replays");

            migrationBuilder.DropColumn(
                name: "RecordingDurationMs",
                table: "Replays");
        }
    }
}
