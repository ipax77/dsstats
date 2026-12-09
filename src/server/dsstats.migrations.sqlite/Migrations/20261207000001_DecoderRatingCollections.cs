using dsstats.db;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace dsstats.migrations.sqlite.Migrations;

[DbContext(typeof(DsstatsContext))]
[Migration("20261207000001_DecoderRatingCollections")]
public class DecoderRatingCollections : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql("""
            CREATE TABLE DecoderRatingCollections (
                ReplayId INTEGER PRIMARY KEY REFERENCES Replays(ReplayId) ON DELETE CASCADE
            )
            """);

    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.DropTable("DecoderRatingCollections");
}
