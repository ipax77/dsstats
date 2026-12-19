using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace dsstats.migrations.mysql.Migrations
{
    /// <inheritdoc />
    public partial class UpgradeImpactMonthly : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "UpgradeImpactTotals");

            migrationBuilder.DropTable(
                name: "UpgradeImpactDays");

            migrationBuilder.CreateTable(
                name: "UpgradeImpactActivations",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    StartedUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UpgradeImpactActivations", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "UpgradeImpactMonths",
                columns: table => new
                {
                    Month = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Revision = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SourceHash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RefreshedUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UpgradeImpactMonths", x => x.Month);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "UpgradeImpactMonthlyTotals",
                columns: table => new
                {
                    Interest = table.Column<int>(type: "int", nullable: false),
                    Versus = table.Column<int>(type: "int", nullable: false),
                    RatingType = table.Column<int>(type: "int", nullable: false),
                    Month = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Scores = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UpgradeImpactMonthlyTotals", x => new { x.Interest, x.Versus, x.RatingType, x.Month });
                    table.ForeignKey(
                        name: "FK_UpgradeImpactMonthlyTotals_UpgradeImpactMonths_Month",
                        column: x => x.Month,
                        principalTable: "UpgradeImpactMonths",
                        principalColumn: "Month",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_UpgradeImpactMonthlyTotals_Month",
                table: "UpgradeImpactMonthlyTotals",
                column: "Month");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "UpgradeImpactActivations");

            migrationBuilder.DropTable(
                name: "UpgradeImpactMonthlyTotals");

            migrationBuilder.DropTable(
                name: "UpgradeImpactMonths");

            migrationBuilder.CreateTable(
                name: "UpgradeImpactDays",
                columns: table => new
                {
                    Day = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    RatingCount = table.Column<long>(type: "bigint", nullable: false),
                    RatingIdSum = table.Column<long>(type: "bigint", nullable: false),
                    RefreshedUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    Revision = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UpgradeImpactDays", x => x.Day);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "UpgradeImpactTotals",
                columns: table => new
                {
                    Interest = table.Column<int>(type: "int", nullable: false),
                    Versus = table.Column<int>(type: "int", nullable: false),
                    RatingType = table.Column<int>(type: "int", nullable: false),
                    Day = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Scores = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UpgradeImpactTotals", x => new { x.Interest, x.Versus, x.RatingType, x.Day });
                    table.ForeignKey(
                        name: "FK_UpgradeImpactTotals_UpgradeImpactDays_Day",
                        column: x => x.Day,
                        principalTable: "UpgradeImpactDays",
                        principalColumn: "Day",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_UpgradeImpactTotals_Day",
                table: "UpgradeImpactTotals",
                column: "Day");
        }
    }
}
