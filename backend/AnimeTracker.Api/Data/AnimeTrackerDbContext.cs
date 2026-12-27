using AnimeTracker.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Data;

public class AnimeTrackerDbContext(DbContextOptions<AnimeTrackerDbContext> options) : DbContext(options)
{
    public DbSet<AnimeMetadata> AnimeMetadata => Set<AnimeMetadata>();
    public DbSet<UserAnimeEntry> UserAnimeEntries => Set<UserAnimeEntry>();
    public DbSet<ActivityLog> ActivityLogs => Set<ActivityLog>();
    public DbSet<DeletedActivityLog> DeletedActivityLogs => Set<DeletedActivityLog>();
    public DbSet<OAuthToken> OAuthTokens => Set<OAuthToken>();
    public DbSet<TopAnimeSelection> TopAnimeSelections => Set<TopAnimeSelection>();
    public DbSet<RankingState> RankingStates => Set<RankingState>();
    public DbSet<DeviceIdentity> DeviceIdentities => Set<DeviceIdentity>();
    public DbSet<PendingEntryDeletion> PendingEntryDeletions => Set<PendingEntryDeletion>();
    public DbSet<PendingReconciliationDiff> PendingReconciliationDiffs => Set<PendingReconciliationDiff>();
    public DbSet<PendingReconciliationDiffEntry> PendingReconciliationDiffEntries => Set<PendingReconciliationDiffEntry>();
    public DbSet<SeasonFetchLog> SeasonFetchLogs => Set<SeasonFetchLog>();
    public DbSet<TopAnimeRankingEntry> TopAnimeRankingEntries => Set<TopAnimeRankingEntry>();
    public DbSet<TopAnimeFetchLog> TopAnimeFetchLogs => Set<TopAnimeFetchLog>();
    public DbSet<SeasonAnimeListing> SeasonAnimeListings => Set<SeasonAnimeListing>();
    public DbSet<ReconciliationRunLog> ReconciliationRunLogs => Set<ReconciliationRunLog>();
    public DbSet<EpisodeAiring> EpisodeAirings => Set<EpisodeAiring>();
    public DbSet<AnimeAiringSync> AnimeAiringSyncs => Set<AnimeAiringSync>();
    public DbSet<AiringRefreshState> AiringRefreshStates => Set<AiringRefreshState>();
    public DbSet<SetupState> SetupStates => Set<SetupState>();
    public DbSet<TimeZoneEntry> TimeZoneEntries => Set<TimeZoneEntry>();
    public DbSet<AnimeRelatedAnime> AnimeRelatedAnime => Set<AnimeRelatedAnime>();
    public DbSet<Series> Series => Set<Series>();
    public DbSet<SeriesMember> SeriesMembers => Set<SeriesMember>();
    public DbSet<AniListRelation> AniListRelations => Set<AniListRelation>();
    public DbSet<RelationDiscovery> RelationDiscoveries => Set<RelationDiscovery>();
    public DbSet<AnimeUpdate> AnimeUpdates => Set<AnimeUpdate>();
    public DbSet<AnimeScoreRecord> AnimeScoreRecords => Set<AnimeScoreRecord>();
    public DbSet<HigherOrLowerRun> HigherOrLowerRuns => Set<HigherOrLowerRun>();
    public DbSet<HigherOrLowerAppearance> HigherOrLowerAppearances => Set<HigherOrLowerAppearance>();
    public DbSet<GuessTheAnimeRun> GuessTheAnimeRuns => Set<GuessTheAnimeRun>();
    public DbSet<GuessTheAnimeAppearance> GuessTheAnimeAppearances => Set<GuessTheAnimeAppearance>();
    public DbSet<GuessTheThemeRun> GuessTheThemeRuns => Set<GuessTheThemeRun>();
    public DbSet<GuessTheThemeRound> GuessTheThemeRounds => Set<GuessTheThemeRound>();
    public DbSet<AnimeTheme> AnimeThemes => Set<AnimeTheme>();
    public DbSet<AnimeThemesSyncState> AnimeThemesSyncStates => Set<AnimeThemesSyncState>();
    public DbSet<AnimeIdMapping> AnimeIdMappings => Set<AnimeIdMapping>();
    public DbSet<AnimeIdMappingSyncState> AnimeIdMappingSyncStates => Set<AnimeIdMappingSyncState>();
    public DbSet<TmdbTvImageSet> TmdbTvImageSets => Set<TmdbTvImageSet>();
    public DbSet<TmdbTvImage> TmdbTvImages => Set<TmdbTvImage>();
    public DbSet<TmdbSeasonImageSet> TmdbSeasonImageSets => Set<TmdbSeasonImageSet>();
    public DbSet<TmdbSeasonImage> TmdbSeasonImages => Set<TmdbSeasonImage>();
    public DbSet<TmdbMovieImageSet> TmdbMovieImageSets => Set<TmdbMovieImageSet>();
    public DbSet<TmdbMovieImage> TmdbMovieImages => Set<TmdbMovieImage>();
    public DbSet<StudioLink> StudioLinks => Set<StudioLink>();
    public DbSet<ThisOrThatRun> ThisOrThatRuns => Set<ThisOrThatRun>();
    public DbSet<UpdateCheckState> UpdateCheckStates => Set<UpdateCheckState>();
    public DbSet<TimelineRun> TimelineRuns => Set<TimelineRun>();
    public DbSet<TimelineAppearance> TimelineAppearances => Set<TimelineAppearance>();

    // A new log record never takes the identifier of one deleted (spec
    // data-persistence "A new log record never takes a deleted record's identifier",
    // delete-edit-history-logs design D2). Overriding the two forms every other
    // SaveChanges call reaches keeps the guarantee in one place for every writer,
    // present and future. A save that adds no log record runs no query.
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        var pending = NewLogRecords();
        while (pending.Count > 0)
        {
            var ids = pending.Select(l => l.EventId).Distinct().ToList();
            var remembered = DeletedActivityLogs.AsNoTracking()
                .Where(d => ids.Contains(d.EventId)).Select(d => d.EventId).ToHashSet();
            pending = GiveFreshIds(pending, remembered);
        }

        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        var pending = NewLogRecords();
        while (pending.Count > 0)
        {
            var ids = pending.Select(l => l.EventId).Distinct().ToList();
            var remembered = (await DeletedActivityLogs.AsNoTracking()
                .Where(d => ids.Contains(d.EventId)).Select(d => d.EventId).ToListAsync(cancellationToken)).ToHashSet();
            pending = GiveFreshIds(pending, remembered);
        }

        return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    // The log records this save adds. Change detection is off for the read: Add has
    // already marked them, and the save runs its own detection straight after, so a
    // large save of other rows (metadata, say) is not scanned twice.
    private List<ActivityLog> NewLogRecords()
    {
        var detecting = ChangeTracker.AutoDetectChangesEnabled;
        ChangeTracker.AutoDetectChangesEnabled = false;
        try
        {
            return ChangeTracker.Entries<ActivityLog>()
                .Where(e => e.State == EntityState.Added)
                .Select(e => e.Entity)
                .ToList();
        }
        finally
        {
            ChangeTracker.AutoDetectChangesEnabled = detecting;
        }
    }

    // Gives every record whose id is remembered a new one, and returns those records,
    // whose new ids still have to be checked. Empty when nothing matched.
    private static List<ActivityLog> GiveFreshIds(List<ActivityLog> records, HashSet<Guid> remembered)
    {
        if (remembered.Count == 0)
            return [];

        var changed = records.Where(l => remembered.Contains(l.EventId)).ToList();
        foreach (var record in changed)
            record.EventId = Guid.NewGuid();
        return changed;
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AnimeMetadata>(entity =>
        {
            // Id is the MAL anime id, supplied by the application — not DB-generated.
            entity.Property(e => e.Id).ValueGeneratedNever();
        });

        modelBuilder.Entity<UserAnimeEntry>(entity =>
        {
            entity.HasKey(e => e.AnimeId);
            entity.HasOne(e => e.Anime)
                .WithOne(a => a.UserEntry)
                .HasForeignKey<UserAnimeEntry>(e => e.AnimeId);
            entity.Property(e => e.Status).HasConversion<string>();
            // Maps Postgres's built-in xmin system column as a concurrency token
            // (no migration needed for the column itself — every row already has
            // one). Lets the debounced push detect, via
            // DbUpdateConcurrencyException, that an edit landed between its read
            // and its save, so it can leave PendingSync set instead of silently
            // clearing it for values it never actually pushed to MAL.
            entity.Property<uint>("RowVersion")
                .HasColumnName("xmin")
                .HasColumnType("xid")
                .ValueGeneratedOnAddOrUpdate()
                .IsConcurrencyToken();
        });

        modelBuilder.Entity<ActivityLog>(entity =>
        {
            entity.HasOne(e => e.Anime)
                .WithMany()
                .HasForeignKey(e => e.AnimeId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.Property(e => e.ChangeType).HasConversion<string>();
            entity.HasIndex(e => e.Timestamp);
            // No default value: EF always sends the object's EventId, so a
            // database default would never fire for the app, and an
            // EF-scaffolded zero-GUID default would turn a forgotten value
            // into a unique-index collision on the second row (design.md D5).
            entity.HasIndex(e => e.EventId).IsUnique();
        });

        // The identifiers of deleted log records, kept for good (delete-edit-history-logs
        // design D1). The id is the key and is supplied by the application. No foreign
        // key to ActivityLogs (the record is gone, or was never stored here) and no date.
        modelBuilder.Entity<DeletedActivityLog>(entity =>
        {
            entity.HasKey(e => e.EventId);
            entity.Property(e => e.EventId).ValueGeneratedNever();
        });

        modelBuilder.Entity<TopAnimeSelection>(entity =>
        {
            entity.HasKey(e => e.AnimeId);
            entity.HasOne(e => e.Anime)
                .WithMany()
                .HasForeignKey(e => e.AnimeId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PendingEntryDeletion>(entity =>
        {
            entity.HasKey(e => e.AnimeId);
            entity.HasOne(e => e.Anime)
                .WithMany()
                .HasForeignKey(e => e.AnimeId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PendingReconciliationDiff>(entity =>
        {
            entity.HasMany(e => e.Entries)
                .WithOne(e => e.Diff)
                .HasForeignKey(e => e.PendingReconciliationDiffId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PendingReconciliationDiffEntry>(entity =>
        {
            entity.Property(e => e.Status).HasConversion<string>();
            entity.Property(e => e.ChangeType).HasConversion<string>();
        });

        modelBuilder.Entity<SeasonFetchLog>(entity =>
        {
            entity.HasKey(e => new { e.Year, e.Season });
        });

        modelBuilder.Entity<SeasonAnimeListing>(entity =>
        {
            entity.HasKey(e => new { e.Year, e.Season, e.AnimeId });
            entity.HasOne(e => e.Anime)
                .WithMany()
                .HasForeignKey(e => e.AnimeId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TopAnimeRankingEntry>(entity =>
        {
            entity.HasKey(e => new { e.RankingType, e.AnimeId });
            entity.HasOne(e => e.Anime)
                .WithMany()
                .HasForeignKey(e => e.AnimeId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TopAnimeFetchLog>(entity =>
        {
            entity.HasKey(e => e.RankingType);
        });

        modelBuilder.Entity<SetupState>(entity =>
        {
            // The one row is always Id 1, written by the app (SetupGate) or by
            // the migration that marks an existing install finished — never
            // database-generated, so a second row can't appear.
            entity.Property(e => e.Id).ValueGeneratedNever();
        });

        modelBuilder.Entity<EpisodeAiring>(entity =>
        {
            entity.HasKey(e => new { e.AnimeId, e.Episode });
            entity.HasOne<AnimeMetadata>()
                .WithMany()
                .HasForeignKey(e => e.AnimeId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => new { e.AnimeId, e.AirsAtUtc });
        });

        modelBuilder.Entity<AnimeAiringSync>(entity =>
        {
            entity.HasKey(e => e.AnimeId);
            entity.HasOne<AnimeMetadata>()
                .WithMany()
                .HasForeignKey(e => e.AnimeId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AnimeRelatedAnime>(entity =>
        {
            entity.HasKey(e => new { e.AnimeId, e.RelatedAnimeId, e.RelationType });
            entity.HasOne(e => e.Anime)
                .WithMany(a => a.RelatedAnime)
                .HasForeignKey(e => e.AnimeId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => e.AnimeId);
            // Reverse lookup: relations that point *at* a given anime. Every
            // detail-page read needs this direction now (relation-confidence
            // union of outgoing/incoming edges), not just rare series builds.
            entity.HasIndex(e => e.RelatedAnimeId);
        });

        modelBuilder.Entity<AniListRelation>(entity =>
        {
            entity.HasKey(e => new { e.AnimeId, e.RelatedAnimeId, e.RelationType });
            entity.HasOne<AnimeMetadata>()
                .WithMany()
                .HasForeignKey(e => e.AnimeId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => e.AnimeId);
            entity.HasIndex(e => e.RelatedAnimeId);
        });

        modelBuilder.Entity<RelationDiscovery>(entity =>
        {
            entity.HasOne(e => e.Anime)
                .WithMany()
                .HasForeignKey(e => e.AnimeId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => e.DiscoveredAt);
            entity.HasIndex(e => e.ProcessedAt); // the "still unprocessed" query
        });

        modelBuilder.Entity<AnimeUpdate>(entity =>
        {
            entity.HasOne(e => e.Anime)
                .WithMany()
                .HasForeignKey(e => e.AnimeId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => e.DetectedAt);
            entity.HasIndex(e => e.AnimeId);
        });

        modelBuilder.Entity<AnimeScoreRecord>(entity =>
        {
            entity.HasOne<AnimeMetadata>()
                .WithMany()
                .HasForeignKey(e => e.AnimeId)
                .OnDelete(DeleteBehavior.Cascade);
            // Unique, and ordered by instant within an anime: the index that
            // keeps two records of one anime from sharing a moment is the same
            // one that serves "latest record" and an anime's records in order
            // (add-score-history-graph design.md D1).
            entity.HasIndex(e => new { e.AnimeId, e.DetectedAt }).IsUnique();
        });

        // The two Higher or Lower tables (add-games-higher-or-lower design.md
        // D2). The run is the game in progress and is deleted when it ends;
        // its anime foreign keys cascade so a removed anime can't leave a
        // dangling game, though nothing deletes metadata rows today.
        modelBuilder.Entity<HigherOrLowerRun>(entity =>
        {
            entity.HasOne<AnimeMetadata>()
                .WithMany()
                .HasForeignKey(e => e.LeftAnimeId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<AnimeMetadata>()
                .WithMany()
                .HasForeignKey(e => e.RightAnimeId)
                .OnDelete(DeleteBehavior.Cascade);
            // A double submit, or a pick from a tab behind the game, must not
            // advance a round twice: the second save finds Round already moved.
            entity.Property(e => e.Round).IsConcurrencyToken();
            entity.Property(e => e.ListScope).HasConversion<string>();
            // MediaTypes (text[]) and ShownAnimeIds (integer[]) come from the
            // List<string>/List<int> properties, as Genres and PictureUrls do.
        });

        modelBuilder.Entity<HigherOrLowerAppearance>(entity =>
        {
            entity.HasOne<AnimeMetadata>()
                .WithMany()
                .HasForeignKey(e => e.AnimeId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // The two Guess the Anime tables (add-guess-the-anime design.md D2), the
        // same shape as Higher or Lower's: the run is the game in progress and
        // is deleted when it ends, and the answer's foreign key cascades so a
        // removed anime can't leave a dangling game.
        modelBuilder.Entity<GuessTheAnimeRun>(entity =>
        {
            entity.HasOne<AnimeMetadata>()
                .WithMany()
                .HasForeignKey(e => e.AnswerAnimeId)
                .OnDelete(DeleteBehavior.Cascade);
            // A double submit, or a guess from a tab behind the game, must not
            // be counted twice: the second save finds GuessCount already moved.
            entity.Property(e => e.GuessCount).IsConcurrencyToken();
            entity.Property(e => e.ListScope).HasConversion<string>();
            // MediaTypes (text[]) and GuessedAnimeIds (integer[]) come from the
            // List<string>/List<int> properties, as Genres and PictureUrls do.
        });

        modelBuilder.Entity<GuessTheAnimeAppearance>(entity =>
        {
            entity.HasOne<AnimeMetadata>()
                .WithMany()
                .HasForeignKey(e => e.AnimeId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // The two Guess the Opening/Ending tables (add-anime-themes-and-guess-the-theme
        // design.md D7). The run is the game in progress and is deleted when it
        // ends, taking its rounds with it. A round is a drawn song, the one being
        // played and the next one, keyed on the run and its number; its anime
        // foreign key cascades so a removed anime can't leave a dangling game,
        // though nothing deletes metadata rows today.
        modelBuilder.Entity<GuessTheThemeRun>(entity =>
        {
            // Every move bumps Moves, so a double press, or a move from a tab behind
            // the game, finds it already moved and fails on the token.
            entity.Property(e => e.Moves).IsConcurrencyToken();
            entity.Property(e => e.Phase).HasConversion<string>();
            entity.Property(e => e.ListScope).HasConversion<string>();
            entity.Property(e => e.Themes).HasConversion<string>();
            // MediaTypes (text[]), RoundGuesses and PlayedSongIds (integer[]) come
            // from the List<string>/List<int> properties, as Genres and PictureUrls do.
        });

        modelBuilder.Entity<GuessTheThemeRound>(entity =>
        {
            entity.HasKey(e => new { e.RunId, e.Number });
            entity.HasOne<GuessTheThemeRun>()
                .WithMany(r => r.Rounds)
                .HasForeignKey(e => e.RunId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<AnimeMetadata>()
                .WithMany()
                .HasForeignKey(e => e.AnimeId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.Property(e => e.Kind).HasConversion<string>();
            // Artists (text[]) and AcceptedAnimeIds (integer[]) come from the
            // List<string>/List<int> properties.
        });

        // The two Timeline tables (add-timeline-game design.md D2). The run is the
        // game in progress and is deleted when it's checked or ended. Its five anime
        // are an array, which can't carry a foreign key, as GuessedAnimeIds can't: a
        // run naming an anime that's gone is no game, and the next Start replaces it.
        // Nothing updates a run, so it has no concurrency token.
        modelBuilder.Entity<TimelineRun>(entity =>
        {
            entity.Property(e => e.ListScope).HasConversion<string>();
            // AnimeIds (integer[]) and MediaTypes (text[]) come from the
            // List<int>/List<string> properties, as Genres and PictureUrls do.
        });

        modelBuilder.Entity<TimelineAppearance>(entity =>
        {
            entity.HasOne<AnimeMetadata>()
                .WithMany()
                .HasForeignKey(e => e.AnimeId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // The AnimeThemes catalogue (spec `anime-themes`, design.md D1): one row
        // per opening or ending of each MAL id, written only by the weekly sync.
        // Both key parts are supplied by it, so neither is DB-generated. Deliberately
        // no FK to AnimeMetadata, as AnimeIdMapping has none: most rows name anime the
        // app may never store.
        modelBuilder.Entity<AnimeTheme>(entity =>
        {
            entity.HasKey(e => new { e.AnimeId, e.ThemeId });
            entity.Property(e => e.AnimeId).ValueGeneratedNever();
            entity.Property(e => e.ThemeId).ValueGeneratedNever();
            entity.Property(e => e.Kind).HasConversion<string>();
            // Which other anime use a song (AcceptedAnimeIds), and which songs a
            // pool holds, both read by song id. Artists is text[], from the List<string>.
            entity.HasIndex(e => e.SongId);
        });

        modelBuilder.Entity<Series>(entity =>
        {
            // Id is the root entry's MAL id, supplied by the builder — the
            // uniqueness the RootAnimeId index used to guarantee is now the
            // primary key's job.
            entity.Property(e => e.Id).ValueGeneratedNever();
        });

        modelBuilder.Entity<SeriesMember>(entity =>
        {
            entity.HasKey(e => new { e.SeriesId, e.AnimeId });
            entity.HasOne<Series>()
                .WithMany(s => s.Members)
                .HasForeignKey(e => e.SeriesId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Anime)
                .WithMany()
                .HasForeignKey(e => e.AnimeId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => e.SeriesId);
            // Anime -> series lookups (FindSeriesAsync/IsPrimary resolution,
            // RelationResolver, ArtworkSelectionService, ...) no longer hit the
            // primary key now that it's composite (split-series-by-version
            // tasks 1.2/8.*).
            entity.HasIndex(e => e.AnimeId);
            // Every membership recorded before this column existed was a
            // core one (rebuild-series-by-story-component design.md decision
            // D8) — VersionSlotKey/BranchHeadAnimeId need no default of their
            // own, since null is already the correct "not an alternative"
            // value for pre-existing rows.
            entity.Property(e => e.MembershipKind).HasDefaultValue("Core");
        });

        modelBuilder.Entity<AnimeIdMapping>(entity =>
        {
            // The MAL id, supplied by the sync — not DB-generated. Deliberately
            // no FK to AnimeMetadata (see the entity's comment). The array
            // columns (integer[], text[]) come from the List<int>/List<string>
            // properties, as PictureUrls and Genres do.
            entity.HasKey(e => e.AnimeId);
            entity.Property(e => e.AnimeId).ValueGeneratedNever();
        });

        // The three TMDB image caches share one shape: a fetch-log set row and
        // image rows that cascade-delete with it (design.md D5). The set ids are
        // TMDB's own, so never DB-generated; Kind is stored as its name, as
        // RelationGroup is. Image rows share their columns through a plain base
        // class that is not in the model, so each table gets them as its own.
        modelBuilder.Entity<TmdbTvImageSet>(entity =>
        {
            entity.HasKey(e => e.TvId);
            entity.Property(e => e.TvId).ValueGeneratedNever();
            entity.HasMany(e => e.Images)
                .WithOne()
                .HasForeignKey(e => e.TvId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TmdbTvImage>(entity =>
        {
            entity.HasKey(e => new { e.TvId, e.FilePath });
            entity.Property(e => e.Kind).HasConversion<string>();
        });

        modelBuilder.Entity<TmdbSeasonImageSet>(entity =>
        {
            entity.HasKey(e => new { e.TvId, e.SeasonNumber });
            entity.HasMany(e => e.Images)
                .WithOne()
                .HasForeignKey(e => new { e.TvId, e.SeasonNumber })
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TmdbSeasonImage>(entity =>
        {
            entity.HasKey(e => new { e.TvId, e.SeasonNumber, e.FilePath });
            entity.Property(e => e.Kind).HasConversion<string>();
        });

        modelBuilder.Entity<TmdbMovieImageSet>(entity =>
        {
            entity.HasKey(e => e.MovieId);
            entity.Property(e => e.MovieId).ValueGeneratedNever();
            entity.HasMany(e => e.Images)
                .WithOne()
                .HasForeignKey(e => e.MovieId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TmdbMovieImage>(entity =>
        {
            entity.HasKey(e => new { e.MovieId, e.FilePath });
            entity.Property(e => e.Kind).HasConversion<string>();
        });

        // One row per studio name MyAnimeList credits that AniList has been asked
        // about (see the entity's comment). The name is the key, as MyAnimeList
        // spells it, and compared exactly; no foreign key, since a studio outlives
        // any one anime.
        modelBuilder.Entity<StudioLink>(entity =>
        {
            entity.HasKey(e => e.Name);
        });

        // A This or That ranking in progress, one row per score
        // (add-this-or-that-ranking design.md D4). The score is the key, supplied
        // by the service, never DB-generated. No foreign keys: the ids live in
        // arrays, and an anime gone from the database is just one that has left
        // the score. QueueIds and the three parallel answer lists
        // (AnswerChallengerIds, AnswerOtherIds, AnswerOutcomes) are integer[]
        // from the List<int> properties, as ShownAnimeIds is. Every write bumps
        // Version, so a double submit or a tab behind the ranking finds it moved
        // and fails on the token.
        modelBuilder.Entity<ThisOrThatRun>(entity =>
        {
            entity.HasKey(e => e.Score);
            entity.Property(e => e.Score).ValueGeneratedNever();
            entity.Property(e => e.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<UpdateCheckState>(entity =>
        {
            // The one row is always Id 1, created by the update check on its first
            // success (add-update-notice design D6) — never database-generated, so a
            // second row can't appear.
            entity.Property(e => e.Id).ValueGeneratedNever();
        });
    }
}
