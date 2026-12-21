using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace dsstats.migrations.postgresql.Migrations
{
    /// <inheritdoc />
    public partial class PlayerRatingLeaderboard : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PlayerRatings_RatingType",
                table: "PlayerRatings");

            migrationBuilder.CreateIndex(
                name: "IX_PlayerRatings_RatingType_Change",
                table: "PlayerRatings",
                columns: new[] { "RatingType", "Change" });

            migrationBuilder.CreateIndex(
                name: "IX_PlayerRatings_RatingType_Rating_PlayerId",
                table: "PlayerRatings",
                columns: new[] { "RatingType", "Rating", "PlayerId" },
                descending: new[] { false, true, false });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PlayerRatings_RatingType_Change",
                table: "PlayerRatings");

            migrationBuilder.DropIndex(
                name: "IX_PlayerRatings_RatingType_Rating_PlayerId",
                table: "PlayerRatings");

            migrationBuilder.CreateIndex(
                name: "IX_PlayerRatings_RatingType",
                table: "PlayerRatings",
                column: "RatingType");
        }
    }
}
