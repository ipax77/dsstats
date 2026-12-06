using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace dsstats.migrations.mysql.Migrations;

public partial class UniqueReplayArcadeLinks : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Deliberately do not choose historical winners or delete data here.
        // Resolve duplicate/orphan links before applying this migration.
        // MySQL DDL commits implicitly. One atomic ALTER avoids partially added
        // indexes when a later constraint rejects existing data (MySQL 8+).
        migrationBuilder.Sql("""
            ALTER TABLE ReplayArcadeMatches
              ADD UNIQUE INDEX IX_ReplayArcadeMatches_ReplayId (ReplayId),
              ADD UNIQUE INDEX IX_ReplayArcadeMatches_ArcadeReplayId (ArcadeReplayId),
              ADD CONSTRAINT FK_ReplayArcadeMatches_Replays_ReplayId
                FOREIGN KEY (ReplayId) REFERENCES Replays (ReplayId) ON DELETE CASCADE,
              ADD CONSTRAINT FK_ReplayArcadeMatches_ArcadeReplays_ArcadeReplayId
                FOREIGN KEY (ArcadeReplayId) REFERENCES ArcadeReplays (ArcadeReplayId) ON DELETE CASCADE
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE ReplayArcadeMatches
              DROP FOREIGN KEY FK_ReplayArcadeMatches_Replays_ReplayId,
              DROP FOREIGN KEY FK_ReplayArcadeMatches_ArcadeReplays_ArcadeReplayId,
              DROP INDEX IX_ReplayArcadeMatches_ReplayId,
              DROP INDEX IX_ReplayArcadeMatches_ArcadeReplayId
            """);
    }
}
