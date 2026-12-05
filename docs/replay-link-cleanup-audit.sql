-- Read-only MySQL preflight/postflight. Run against the explicitly verified
-- local dev database (localhost:9801/dsstats10), with maintenance writers paused.
-- No deletes, updates, or DDL are performed by this script.
SELECT DATABASE() AS DatabaseName, @@hostname AS Hostname, UTC_TIMESTAMP() AS AuditedAtUtc;

SELECT COUNT(*) AS TotalLinks,
       SUM(r.ReplayId IS NULL) AS MissingDsstats,
       SUM(a.ArcadeReplayId IS NULL) AS MissingArcade
FROM ReplayArcadeMatches m
LEFT JOIN Replays r ON r.ReplayId = m.ReplayId
LEFT JOIN ArcadeReplays a ON a.ArcadeReplayId = m.ArcadeReplayId;

-- Export before any repair. These rows can be removed without deleting a game;
-- every ID must still fail the existence check when the repair is applied.
SELECT m.*
FROM ReplayArcadeMatches m
LEFT JOIN Replays r ON r.ReplayId = m.ReplayId
LEFT JOIN ArcadeReplays a ON a.ArcadeReplayId = m.ArcadeReplayId
WHERE r.ReplayId IS NULL OR a.ArcadeReplayId IS NULL
ORDER BY m.ReplayArcadeMatchId;

-- Both queries must return zero rows before the constraint migration.
-- COUNT(*) also catches duplicate copies of the exact same pair.
SELECT ReplayId, COUNT(*) AS LinkCount
FROM ReplayArcadeMatches
GROUP BY ReplayId HAVING COUNT(*) > 1;

SELECT ArcadeReplayId, COUNT(*) AS LinkCount
FROM ReplayArcadeMatches
GROUP BY ArcadeReplayId HAVING COUNT(*) > 1;

-- Live conflict evidence, excluding orphans. Compare detailed player identities
-- and event timelines before declaring two replay records duplicates.
WITH conflicts AS (
    SELECT m.ArcadeReplayId
    FROM ReplayArcadeMatches m
    JOIN Replays r ON r.ReplayId = m.ReplayId
    JOIN ArcadeReplays a ON a.ArcadeReplayId = m.ArcadeReplayId
    GROUP BY m.ArcadeReplayId HAVING COUNT(*) > 1
)
SELECT m.ReplayArcadeMatchId, m.ReplayId, m.ArcadeReplayId, m.MatchTime,
       r.ReplayHash, r.Gametime, r.Duration, r.GameMode, r.Version,
       r.MiddleChanges, r.Cannon, r.Bunker,
       a.CreatedAt AS ArcadeCreatedAt, a.Duration AS ArcadeDuration
FROM conflicts c
JOIN ReplayArcadeMatches m ON m.ArcadeReplayId = c.ArcadeReplayId
JOIN Replays r ON r.ReplayId = m.ReplayId
JOIN ArcadeReplays a ON a.ArcadeReplayId = m.ArcadeReplayId
ORDER BY m.ArcadeReplayId, m.ReplayId;

-- Verify constraint deployment after cleanup.
SELECT INDEX_NAME, NON_UNIQUE, COLUMN_NAME
FROM information_schema.STATISTICS
WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'ReplayArcadeMatches'
ORDER BY INDEX_NAME, SEQ_IN_INDEX;

SELECT CONSTRAINT_NAME, REFERENCED_TABLE_NAME, DELETE_RULE
FROM information_schema.REFERENTIAL_CONSTRAINTS
WHERE CONSTRAINT_SCHEMA = DATABASE() AND TABLE_NAME = 'ReplayArcadeMatches';
