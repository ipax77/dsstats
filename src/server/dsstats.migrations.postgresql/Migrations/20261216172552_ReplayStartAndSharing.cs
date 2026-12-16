using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace dsstats.migrations.postgresql.Migrations
{
    /// <inheritdoc />
    public partial class ReplayStartAndSharing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "GameStartHash",
                table: "Replays",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "GameStartTime",
                table: "Replays",
                type: "timestamp(3) with time zone",
                precision: 3,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "GameStartTimeSource",
                table: "Replays",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "RecordingDurationMs",
                table: "Replays",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ReplayIdentityLock",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReplayIdentityLock", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ReplayMetadataAudits",
                columns: table => new
                {
                    ReplayMetadataAuditId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReplayId = table.Column<int>(type: "integer", nullable: false),
                    Hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    EndTicks = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Before = table.Column<string>(type: "text", nullable: false),
                    After = table.Column<string>(type: "text", nullable: false),
                    Superseded = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReplayMetadataAudits", x => x.ReplayMetadataAuditId);
                });

            migrationBuilder.CreateTable(
                name: "ReplayRatingQueue",
                columns: table => new
                {
                    ReplayId = table.Column<int>(type: "integer", nullable: false),
                    Revision = table.Column<Guid>(type: "uuid", nullable: false),
                    QueuedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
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
                });

            migrationBuilder.CreateTable(
                name: "ReplayRecordings",
                columns: table => new
                {
                    Hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    EndTicks = table.Column<long>(type: "bigint", nullable: false),
                    ReplayId = table.Column<int>(type: "integer", nullable: false),
                    Duration = table.Column<int>(type: "integer", nullable: false),
                    RecordingDurationMs = table.Column<int>(type: "integer", nullable: true),
                    PlaybackSource = table.Column<bool>(type: "boolean", nullable: false),
                    Selected = table.Column<bool>(type: "boolean", nullable: false)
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
                });

            migrationBuilder.CreateTable(
                name: "ReplayShareConflicts",
                columns: table => new
                {
                    Version = table.Column<int>(type: "integer", nullable: false),
                    Digest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ReplayId = table.Column<int>(type: "integer", nullable: false),
                    DetectedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReplayShareConflicts", x => new { x.Version, x.Digest, x.ReplayId });
                });

            migrationBuilder.CreateTable(
                name: "ReplayShares",
                columns: table => new
                {
                    Version = table.Column<int>(type: "integer", nullable: false),
                    Digest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ReplayId = table.Column<int>(type: "integer", nullable: false),
                    Ambiguous = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReplayShares", x => new { x.Version, x.Digest });
                });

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
