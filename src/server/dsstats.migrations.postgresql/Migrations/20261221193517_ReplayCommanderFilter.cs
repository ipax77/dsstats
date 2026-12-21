using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace dsstats.migrations.postgresql.Migrations
{
    /// <inheritdoc />
    public partial class ReplayCommanderFilter : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_ReplayPlayers_Race_ReplayId",
                table: "ReplayPlayers",
                columns: new[] { "Race", "ReplayId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ReplayPlayers_Race_ReplayId",
                table: "ReplayPlayers");
        }
    }
}
