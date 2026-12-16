using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace dsstats.migrations.postgresql.Migrations
{
    /// <inheritdoc />
    public partial class PostgreSqlModelParity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_UploadJobs_CreatedAt",
                table: "UploadJobs");

            migrationBuilder.DropIndex(
                name: "IX_ReplayUploadJobs_CreatedAt",
                table: "ReplayUploadJobs");

            migrationBuilder.AlterColumn<string>(
                name: "Version",
                table: "UploadJobs",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(10)",
                oldMaxLength: 10,
                oldNullable: true);

            migrationBuilder.AddColumn<byte>(
                name: "DecoderSource",
                table: "UploadJobs",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DecoderVersion",
                table: "UploadJobs",
                type: "character varying(24)",
                maxLength: 24,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Special",
                table: "SpawnUnits",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<byte>(
                name: "DecoderSource",
                table: "ReplayUploadJobs",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DecoderVersion",
                table: "ReplayUploadJobs",
                type: "character varying(24)",
                maxLength: 24,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Version",
                table: "ReplayUploadJobs",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ScanCount",
                table: "ReplayPlayers",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ManualReplayFolders",
                columns: table => new
                {
                    MauiReplayFolderId = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Folder = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    DetectedName = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    DetectedToonIdRegion = table.Column<int>(type: "integer", nullable: true),
                    DetectedToonIdRealm = table.Column<int>(type: "integer", nullable: true),
                    DetectedToonIdId = table.Column<int>(type: "integer", nullable: true),
                    DetectedAtUtc = table.Column<DateTime>(type: "timestamp(0) with time zone", precision: 0, nullable: true),
                    DetectedReplayCount = table.Column<int>(type: "integer", nullable: false),
                    MauiConfigId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ManualReplayFolders", x => x.MauiReplayFolderId);
                    table.ForeignKey(
                        name: "FK_ManualReplayFolders_MauiConfig_MauiConfigId",
                        column: x => x.MauiConfigId,
                        principalTable: "MauiConfig",
                        principalColumn: "MauiConfigId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PatchNotes",
                columns: table => new
                {
                    PatchNoteId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SourceKey = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: false),
                    Source = table.Column<byte>(type: "smallint", nullable: false),
                    SourceMessageId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    SourceSequence = table.Column<int>(type: "integer", nullable: false),
                    PublishedAtUtc = table.Column<DateTime>(type: "timestamp(6) with time zone", precision: 6, nullable: false),
                    Commander = table.Column<short>(type: "smallint", nullable: false),
                    Content = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PatchNotes", x => x.PatchNoteId);
                });

            migrationBuilder.CreateTable(
                name: "PatchNoteSyncStates",
                columns: table => new
                {
                    PatchNoteSyncStateId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Cursor = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp(6) with time zone", precision: 6, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PatchNoteSyncStates", x => x.PatchNoteSyncStateId);
                });

            migrationBuilder.CreateIndex(
                name: "IX_UploadJobs_CreatedAt_DecoderSource_DecoderVersion",
                table: "UploadJobs",
                columns: new[] { "CreatedAt", "DecoderSource", "DecoderVersion" });

            migrationBuilder.CreateIndex(
                name: "IX_ReplayUploadJobs_CreatedAt_DecoderSource_DecoderVersion",
                table: "ReplayUploadJobs",
                columns: new[] { "CreatedAt", "DecoderSource", "DecoderVersion" });

            migrationBuilder.CreateIndex(
                name: "IX_ManualReplayFolders_Folder",
                table: "ManualReplayFolders",
                column: "Folder");

            migrationBuilder.CreateIndex(
                name: "IX_ManualReplayFolders_MauiConfigId",
                table: "ManualReplayFolders",
                column: "MauiConfigId");

            migrationBuilder.CreateIndex(
                name: "IX_PatchNotes_Commander_PublishedAtUtc_PatchNoteId",
                table: "PatchNotes",
                columns: new[] { "Commander", "PublishedAtUtc", "PatchNoteId" },
                descending: new[] { false, true, true });

            migrationBuilder.CreateIndex(
                name: "IX_PatchNotes_PublishedAtUtc_PatchNoteId",
                table: "PatchNotes",
                columns: new[] { "PublishedAtUtc", "PatchNoteId" },
                descending: new bool[0]);

            migrationBuilder.CreateIndex(
                name: "IX_PatchNotes_SourceKey",
                table: "PatchNotes",
                column: "SourceKey",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ManualReplayFolders");

            migrationBuilder.DropTable(
                name: "PatchNotes");

            migrationBuilder.DropTable(
                name: "PatchNoteSyncStates");

            migrationBuilder.DropIndex(
                name: "IX_UploadJobs_CreatedAt_DecoderSource_DecoderVersion",
                table: "UploadJobs");

            migrationBuilder.DropIndex(
                name: "IX_ReplayUploadJobs_CreatedAt_DecoderSource_DecoderVersion",
                table: "ReplayUploadJobs");

            migrationBuilder.DropColumn(
                name: "DecoderSource",
                table: "UploadJobs");

            migrationBuilder.DropColumn(
                name: "DecoderVersion",
                table: "UploadJobs");

            migrationBuilder.DropColumn(
                name: "Special",
                table: "SpawnUnits");

            migrationBuilder.DropColumn(
                name: "DecoderSource",
                table: "ReplayUploadJobs");

            migrationBuilder.DropColumn(
                name: "DecoderVersion",
                table: "ReplayUploadJobs");

            migrationBuilder.DropColumn(
                name: "Version",
                table: "ReplayUploadJobs");

            migrationBuilder.DropColumn(
                name: "ScanCount",
                table: "ReplayPlayers");

            migrationBuilder.AlterColumn<string>(
                name: "Version",
                table: "UploadJobs",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(32)",
                oldMaxLength: 32,
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_UploadJobs_CreatedAt",
                table: "UploadJobs",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_ReplayUploadJobs_CreatedAt",
                table: "ReplayUploadJobs",
                column: "CreatedAt");
        }
    }
}
