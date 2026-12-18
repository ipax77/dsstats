using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace dsstats.migrations.mysql.Migrations
{
    /// <inheritdoc />
    public partial class UpgradeImpactDaily : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "UpgradeImpactDays",
                columns: table => new
                {
                    Day = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Revision = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RatingCount = table.Column<long>(type: "bigint", nullable: false),
                    RatingIdSum = table.Column<long>(type: "bigint", nullable: false),
                    RefreshedUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true)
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

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "UpgradeImpactTotals");

            migrationBuilder.DropTable(
                name: "UpgradeImpactDays");
        }
    }
}
