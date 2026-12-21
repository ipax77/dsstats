using dsstats.db.UnitModels;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using System.Reflection;

namespace dsstats.db;

public class StagingDsstatsContext : DsstatsContext
{
    public StagingDsstatsContext(DbContextOptions<StagingDsstatsContext> options) : base(options) { }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PlayerRating>().ToTable("PlayerRatings_tmp");
        modelBuilder.Entity<ReplayRating>().ToTable("ReplayRatings_tmp");
        modelBuilder.Entity<ReplayPlayerRating>().ToTable("ReplayPlayerRatings_tmp");
        modelBuilder.Entity<ArcadeReplayRating>().ToTable("ArcadeReplayRatings_tmp");
        modelBuilder.Entity<PlayerReplayCounts>().ToTable("PlayerReplayCounts_tmp");

        base.OnModelCreating(modelBuilder);
    }
};

public class DsstatsContext : DbContext
{
    public DbSet<Replay> Replays { get; set; }
    public DbSet<ReplayShare> ReplayShares { get; set; }
    public DbSet<ReplayShareConflict> ReplayShareConflicts { get; set; }
    public DbSet<ReplayRecording> ReplayRecordings { get; set; }
    public DbSet<ReplayRatingWork> ReplayRatingQueue { get; set; }
    public DbSet<ReplayMetadataAudit> ReplayMetadataAudits { get; set; }
    public DbSet<ReplayHashAlias> ReplayHashAliases { get; set; }
    public DbSet<ReplayImportConflict> ReplayImportConflicts { get; set; }
    public DbSet<ReplayPlayer> ReplayPlayers { get; set; }
    public DbSet<Player> Players { get; set; }
    public DbSet<Spawn> Spawns { get; set; }
    public DbSet<SpawnUnit> SpawnUnits { get; set; }
    public DbSet<Unit> Units { get; set; }
    public DbSet<ReplayBrawlModifier> ReplayBrawlModifiers => Set<ReplayBrawlModifier>();
    public DbSet<ReplayPlayerAura> ReplayPlayerAuras => Set<ReplayPlayerAura>();
    public DbSet<PlayerUpgrade> PlayerUpgrades { get; set; }
    public DbSet<Upgrade> Upgrades { get; set; }
    public DbSet<PlayerRating> PlayerRatings { get; set; }
    public DbSet<PlayerReplayCounts> PlayerReplayCounts { get; set; }
    public DbSet<ReplayRating> ReplayRatings { get; set; }
    public DbSet<ReplayPlayerRating> ReplayPlayerRatings { get; set; }
    public DbSet<ReplayBuildDetail> ReplayBuildDetails { get; set; }
    public DbSet<ReplayPlayerBuildDetail> ReplayPlayerBuildDetails { get; set; }
    public DbSet<ReplayTeamBuildDetail> ReplayTeamBuildDetails { get; set; }
    public DbSet<ArcadeReplay> ArcadeReplays { get; set; }
    public DbSet<ArcadeReplaySummary> ArcadeReplaySummaries { get; set; }
    public DbSet<ArcadeReplayPlayer> ArcadeReplayPlayers { get; set; }
    public DbSet<ReplayArcadeMatch> ReplayArcadeMatches { get; set; }
    public DbSet<ReplayArcadeMatchExclusion> ReplayArcadeMatchExclusions { get; set; }
    public DbSet<CombinedReplay> CombinedReplays { get; set; }
    public DbSet<ArcadeReplayRating> ArcadeReplayRatings { get; set; }
    public DbSet<UploadJob> UploadJobs { get; set; }
    public DbSet<ReplayUploadJob> ReplayUploadJobs { get; set; }
    public DbSet<DsUnit> DsUnits { get; set; }
    public DbSet<UpgradeImpactMonth> UpgradeImpactMonths { get; set; }
    public DbSet<UpgradeImpactMonthlyTotal> UpgradeImpactMonthlyTotals { get; set; }
    public DbSet<UpgradeImpactActivation> UpgradeImpactActivations { get; set; }
    public DbSet<DsWeapon> DsWeapons { get; set; }
    public DbSet<BonusDamage> BonusDamages { get; set; }
    public DbSet<DsAbility> DsAbilities { get; set; }
    public DbSet<DsUpgrade> DsUpgrades { get; set; }

    public DbSet<MauiConfig> MauiConfig { get; set; }
    public DbSet<Sc2Profile> Sc2Profiles { get; set; }
    public DbSet<MauiReplayFolder> ManualReplayFolders { get; set; }
    public DbSet<InHouseUser> InHouseUsers { get; set; }
    public DbSet<InHousePasskeyCredential> InHousePasskeyCredentials { get; set; }
    public DbSet<InHouseProfile> InHouseProfiles { get; set; }
    public DbSet<InHouseSession> InHouseSessions { get; set; }
    public DbSet<InHouseDeviceLinkCode> InHouseDeviceLinkCodes { get; set; }
    public DbSet<InHouseGameSessionSimplified> InHouseGameSessions { get; set; }
    public DbSet<InHouseGameSessionStateSnapshot> InHouseGameSessionStateSnapshots { get; set; }
    public DbSet<ReplayObservers> ReplayObservers { get; set; }
    public DbSet<ReplaySpawnPlayback> ReplaySpawnPlaybacks { get; set; }
    public DbSet<ReplayUserRatingCollect> ReplayUserRatingCollects { get; set; }
    public DbSet<ReplayUserRatingSummary> ReplayUserRatingSummaries { get; set; }
    public DbSet<PatchNote> PatchNotes { get; set; }
    public DbSet<PatchNoteSyncState> PatchNoteSyncStates { get; set; }

    public int Week(DateTime date) => throw new InvalidOperationException($"{nameof(Week)} cannot be called client side.");

    public DsstatsContext(DbContextOptions options) : base(options)
    {
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ReplayIdentityLock>().HasData(new ReplayIdentityLock { Id = 1 });
        modelBuilder.Entity<Replay>().Property(r => r.GameStartTimeSource).HasDefaultValue(GameStartTimeSource.Unknown);
        modelBuilder.Entity<ReplayShare>().HasIndex(s => s.ReplayId);
        modelBuilder.Entity<ReplayRecording>().HasOne<Replay>().WithMany().HasForeignKey(r => r.ReplayId);
        modelBuilder.Entity<ReplayRatingWork>().HasOne<Replay>().WithMany().HasForeignKey(r => r.ReplayId);

        // No FK: this snapshot is replaced atomically with the rating tables, and may
        // temporarily contain players removed since its source snapshot was taken.
        modelBuilder.Entity<PlayerReplayCounts>().HasKey(x => x.PlayerId);
        modelBuilder.Entity<PlayerReplayCounts>().Property(x => x.PlayerId).ValueGeneratedNever();
        modelBuilder.Entity<ReplayPlayer>().HasIndex(x => x.PlayerId);
        modelBuilder.Entity<ReplayPlayer>().HasIndex(x => new { x.PlayerId, x.ReplayId });
        modelBuilder.Entity<ReplayPlayer>().HasIndex(x => new { x.Race, x.ReplayId });
        modelBuilder.Entity<ArcadeReplayPlayer>().HasIndex(x => x.PlayerId);
        modelBuilder.Entity<ArcadeReplayPlayer>().HasIndex(x => new { x.PlayerId, x.ArcadeReplayId });
        modelBuilder.Entity<ReplayArcadeMatch>().HasIndex(x => new { x.ReplayId, x.ArcadeReplayId });
        modelBuilder.Entity<ReplayArcadeMatch>().HasIndex(x => x.ReplayId).IsUnique();
        modelBuilder.Entity<ReplayArcadeMatch>().HasIndex(x => x.ArcadeReplayId).IsUnique();
        modelBuilder.Entity<ReplayArcadeMatch>().HasOne<Replay>().WithOne()
            .HasForeignKey<ReplayArcadeMatch>(x => x.ReplayId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ReplayArcadeMatch>().HasOne<ArcadeReplay>().WithOne()
            .HasForeignKey<ReplayArcadeMatch>(x => x.ArcadeReplayId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ReplayArcadeMatchExclusion>().HasKey(x => x.ReplayId);
        modelBuilder.Entity<ReplayArcadeMatchExclusion>().Property(x => x.ReplayId).ValueGeneratedNever();
        modelBuilder.Entity<ReplayArcadeMatchExclusion>().HasOne<Replay>().WithOne()
            .HasForeignKey<ReplayArcadeMatchExclusion>(x => x.ReplayId).OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<Replay>(entity =>
        {
            entity.HasIndex(i => i.ReplayHash).IsUnique();
            entity.HasIndex(i => i.CompatHash);
            entity.HasIndex(i => new { i.RegionId, i.RandomSeed, i.Gametime });
            entity.HasIndex(i => i.Gametime);
            entity.HasIndex(i => new { i.Gametime, i.ReplayId });
            entity.HasIndex(i => new { i.Gametime, i.Duration, i.WinnerTeam, i.PlayerCount, i.GameMode, i.TE });
            entity.HasIndex(i => new { i.GameMode, i.TE, i.PlayerCount, i.WinnerTeam, i.Duration, i.ReplayId });
        });

        modelBuilder.Entity<Player>(entity =>
        {
            entity.OwnsOne(p => p.ToonId, toon =>
            {
                toon.Property(t => t.Region).IsRequired();
                toon.Property(t => t.Realm).IsRequired();
                toon.Property(t => t.Id).IsRequired();

                toon.HasIndex(t => new { t.Region, t.Realm, t.Id }).IsUnique();
            });

            entity.HasIndex(i => i.Name);
        });

        if (Database.ProviderName != "Microsoft.EntityFrameworkCore.Sqlite")
        {
            modelBuilder.Entity<MauiConfig>().Ignore(c => c.Sc2Directories);
            modelBuilder.Entity<Sc2Profile>().Ignore(p => p.AdditionalFolders);
        }

        modelBuilder.Entity<Sc2Profile>(entity =>
        {
            entity.OwnsOne(p => p.ToonId, toon =>
            {
                toon.Property(t => t.Region).IsRequired();
                toon.Property(t => t.Realm).IsRequired();
                toon.Property(t => t.Id).IsRequired();

                toon.HasIndex(t => new { t.Region, t.Realm, t.Id });
            });

            entity.HasIndex(i => i.Name);
        });

        modelBuilder.Entity<MauiReplayFolder>(entity =>
        {
            entity.HasIndex(i => i.Folder);
        });

        modelBuilder.Entity<InHouseUser>(entity =>
        {
            entity.HasIndex(i => i.PublicId).IsUnique();
            entity.HasIndex(i => i.DisplayName);
        });

        modelBuilder.Entity<InHousePasskeyCredential>(entity =>
        {
            entity.HasIndex(i => i.CredentialId).IsUnique();
            entity.HasIndex(i => i.UserHandle);
            entity.HasOne(i => i.User)
                .WithMany(i => i.Passkeys)
                .HasForeignKey(i => i.InHouseUserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<InHouseProfile>(entity =>
        {
            entity.OwnsOne(p => p.ToonId, toon =>
            {
                toon.Property(t => t.Region).IsRequired();
                toon.Property(t => t.Realm).IsRequired();
                toon.Property(t => t.Id).IsRequired();

                toon.HasIndex(t => new { t.Region, t.Realm, t.Id }).IsUnique();
            });

            entity.HasOne(i => i.User)
                .WithMany(i => i.Profiles)
                .HasForeignKey(i => i.InHouseUserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<InHouseSession>(entity =>
        {
            entity.HasIndex(i => i.AccessTokenHash).IsUnique();
            entity.HasIndex(i => i.RefreshTokenHash).IsUnique();
            entity.HasIndex(i => i.ExpiresAt);
            entity.HasOne(i => i.User)
                .WithMany(i => i.Sessions)
                .HasForeignKey(i => i.InHouseUserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<InHouseDeviceLinkCode>(entity =>
        {
            entity.HasIndex(i => i.CodeHash).IsUnique();
            entity.HasIndex(i => i.ExpiresAt);
            entity.HasOne(i => i.User)
                .WithMany(i => i.DeviceLinkCodes)
                .HasForeignKey(i => i.InHouseUserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<InHouseGameSessionSimplified>(entity =>
        {
            entity.ToTable("InHouseGameSessions");
            entity.HasKey(i => i.InHouseGameSessionId);
            entity.HasIndex(i => i.PublicId).IsUnique();
            entity.HasIndex(i => i.ClosedAt);
            entity.HasIndex(i => i.CreatedAt);
            entity.HasOne(i => i.CreatedBy)
                .WithMany()
                .HasForeignKey(i => i.CreatedByInHouseUserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<InHouseGameSessionStateSnapshot>(entity =>
        {
            entity.HasKey(i => i.InHouseGameSessionId);
            entity.HasOne(i => i.Session)
                .WithOne(i => i.StateSnapshot)
                .HasForeignKey<InHouseGameSessionStateSnapshot>(i => i.InHouseGameSessionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ReplayObservers>(entity =>
        {
            entity.HasIndex(i => i.ReplayId).IsUnique();
            entity.HasOne(i => i.Replay)
                .WithMany()
                .HasForeignKey(i => i.ReplayId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ReplaySpawnPlayback>(entity =>
        {
            entity.HasKey(i => i.ReplayId);
            entity.Property(i => i.Payload).IsRequired();
            entity.HasOne(i => i.Replay)
                .WithOne(i => i.SpawnPlayback)
                .HasForeignKey<ReplaySpawnPlayback>(i => i.ReplayId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ReplayUserRatingCollect>(entity =>
        {
            entity.Property(i => i.IpHash).HasMaxLength(64).IsRequired();
            entity.HasIndex(i => new { i.ReplayId, i.IpHash, i.CreatedAt });
            entity.HasIndex(i => new { i.ProcessedAt, i.ReplayId });
            entity.HasOne(i => i.Replay)
                .WithMany()
                .HasForeignKey(i => i.ReplayId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ReplayUserRatingSummary>(entity =>
        {
            entity.HasIndex(i => i.ReplayId).IsUnique();
            entity.HasOne(i => i.Replay)
                .WithMany()
                .HasForeignKey(i => i.ReplayId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PatchNote>(entity =>
        {
            entity.Property(i => i.SourceKey).HasMaxLength(96).IsRequired();
            entity.Property(i => i.Source).HasConversion<byte>();
            entity.Property(i => i.SourceMessageId).HasMaxLength(32);
            entity.Property(i => i.PublishedAtUtc).HasPrecision(6);
            entity.Property(i => i.Commander).HasConversion<short>();
            entity.Property(i => i.Content).IsRequired();
            entity.HasIndex(i => i.SourceKey).IsUnique();
            entity.HasIndex(i => new { i.PublishedAtUtc, i.PatchNoteId })
                .IsDescending(true, true);
            entity.HasIndex(i => new { i.Commander, i.PublishedAtUtc, i.PatchNoteId })
                .IsDescending(false, true, true);
        });

        modelBuilder.Entity<PatchNoteSyncState>(entity =>
        {
            entity.Property(i => i.PatchNoteSyncStateId).HasMaxLength(32);
            entity.Property(i => i.Cursor).HasMaxLength(32);
            entity.Property(i => i.UpdatedAtUtc).HasPrecision(6);
        });

        modelBuilder.Entity<ReplayBrawlModifier>(entity =>
        {
            entity.HasKey(x => new { x.ReplayId, x.Ordinal });
            entity.HasIndex(x => new { x.ModifierId, x.ReplayId });
            entity.HasOne<Replay>().WithMany(x => x.BrawlModifiers)
                .HasForeignKey(x => x.ReplayId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ReplayPlayerAura>(entity =>
        {
            entity.HasKey(x => new { x.ReplayPlayerId, x.Ordinal });
            entity.HasIndex(x => new { x.AuraId, x.ReplayPlayerId });
            entity.HasOne<ReplayPlayer>().WithMany(x => x.AuraPicks)
                .HasForeignKey(x => x.ReplayPlayerId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Unit>(entity =>
        {
            entity.HasIndex(u => u.Name).IsUnique();
        });

        modelBuilder.Entity<Upgrade>(entity =>
        {
            entity.HasIndex(u => u.Name).IsUnique();
        });

        modelBuilder.Entity<ArcadeReplay>(entity =>
        {
            entity.HasIndex(i => new { i.CreatedAt, i.ArcadeReplayId })
                .IsDescending(true, false);

            entity.HasIndex(i => new { i.CreatedAt, i.ArcadeReplayId })
                .IsDescending(false, true);

            entity.HasIndex(i => new { i.RegionId, i.BnetBucketId, i.BnetRecordId }).IsUnique();
        });

        modelBuilder.Entity<ArcadeReplaySummary>(entity =>
        {
            // Retain the physical constraint names when renaming the original hash table.
            entity.HasKey(x => x.ArcadeReplayId).HasName("PK_ArcadeReplayS2gsHashes");
            entity.Property(x => x.ArcadeReplayId).ValueGeneratedNever();
            entity.Property(x => x.Hash).HasMaxLength(32).IsFixedLength();
            entity.HasOne<ArcadeReplay>().WithOne(x => x.Summary)
                .HasForeignKey<ArcadeReplaySummary>(x => x.ArcadeReplayId)
                .HasConstraintName("FK_ArcadeReplayS2gsHashes_ArcadeReplays_ArcadeReplayId")
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CombinedReplay>(entity =>
        {
            entity.HasIndex(i => i.Gametime);
            entity.HasIndex(i => i.ReplayId).IsUnique();
            entity.HasIndex(i => i.ArcadeReplayId).IsUnique();
            entity.HasIndex(i => i.Imported);
        });

        modelBuilder.Entity<PlayerRating>(entity =>
        {
            entity.HasIndex(x => new { x.PlayerId, x.RatingType })
                .IsUnique();
            // Match the leaderboard's default order, including its tie breaker.
            entity.HasIndex(i => new { i.RatingType, i.Rating, i.PlayerId })
                .IsDescending(false, true, false);
            entity.HasIndex(i => new { i.RatingType, i.Change });
            entity.HasIndex(i => i.Rating);
            entity.HasIndex(i => i.LastGame);
        });

        modelBuilder.Entity<UploadJob>(entity =>
        {
            entity.Property(x => x.DecoderSource).HasConversion<byte?>();
            entity.HasIndex(x => x.FinishedAt);
            entity.HasIndex(x => new { x.CreatedAt, x.DecoderSource, x.DecoderVersion });
        });

        modelBuilder.Entity<ReplayUploadJob>(entity =>
        {
            entity.Property(x => x.DecoderSource).HasConversion<byte?>();
            entity.HasIndex(x => x.FinishedAt);
            entity.HasIndex(x => new { x.CreatedAt, x.DecoderSource, x.DecoderVersion });
        });

        modelBuilder.Entity<ReplayRating>(entity =>
        {
            entity.HasIndex(x => new { x.ReplayId, x.RatingType })
            .IsUnique();

            entity.HasIndex(i => i.IsPreRating);
        });

        modelBuilder.Entity<ReplayPlayerRating>()
            .HasIndex(x => new { x.ReplayRatingId, x.ReplayPlayerId, x.RatingType })
            .IsUnique();

        modelBuilder.Entity<ReplayBuildDetail>(entity =>
        {
            entity.HasIndex(x => x.ReplayId)
                .IsUnique();

            entity.HasIndex(x => new { x.Status, x.DetectionVersion });

            entity.HasOne(x => x.Replay)
                .WithMany()
                .HasForeignKey(x => x.ReplayId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ReplayPlayerBuildDetail>(entity =>
        {
            entity.HasIndex(x => x.ReplayPlayerId)
                .IsUnique();

            entity.HasIndex(x => new { x.Commander, x.Build, x.OppCommander, x.OppBuild });
            entity.HasIndex(x => new { x.TeamId, x.Lane });
            entity.HasIndex(x => new { x.Commander, x.Build, x.TeamId, x.Won });
            entity.HasIndex(x => x.OppReplayPlayerId);

            entity.HasOne(x => x.ReplayBuildDetail)
                .WithMany(x => x.PlayerBuilds)
                .HasForeignKey(x => x.ReplayBuildDetailId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(x => x.ReplayPlayer)
                .WithMany()
                .HasForeignKey(x => x.ReplayPlayerId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(x => x.OppReplayPlayer)
                .WithMany()
                .HasForeignKey(x => x.OppReplayPlayerId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ReplayTeamBuildDetail>(entity =>
        {
            entity.HasIndex(x => new { x.TeamBuild, x.TeamId });
            entity.HasIndex(x => x.LeaderReplayPlayerId);
            entity.HasIndex(x => x.FollowerReplayPlayerId);

            entity.HasOne(x => x.ReplayBuildDetail)
                .WithMany(x => x.TeamBuilds)
                .HasForeignKey(x => x.ReplayBuildDetailId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(x => x.LeaderReplayPlayer)
                .WithMany()
                .HasForeignKey(x => x.LeaderReplayPlayerId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(x => x.FollowerReplayPlayer)
                .WithMany()
                .HasForeignKey(x => x.FollowerReplayPlayerId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ReplayIdResult>().HasNoKey();

        MethodInfo weekMethodInfo = typeof(DsstatsContext)
            .GetRuntimeMethod(nameof(DsstatsContext.Week), new[] { typeof(DateTime) }) ?? throw new ArgumentNullException();

        modelBuilder.HasDbFunction(weekMethodInfo)
           .HasTranslation(args =>
                    new SqlFunctionExpression("WEEK",
                        new[]
                        {
                    args.ToArray()[0],
                    new SqlConstantExpression(3, typeof(int), new IntTypeMapping("int")),
                        },
                        true,
                        new[] { false, false },
                        typeof(int),
                        null
                    )
                );

    }
}
