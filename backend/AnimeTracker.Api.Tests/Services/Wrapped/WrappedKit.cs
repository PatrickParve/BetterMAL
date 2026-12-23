using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.AnimeThemes;
using AnimeTracker.Api.Services.Recap;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Series;
using AnimeTracker.Api.Services.Tmdb;
using AnimeTracker.Api.Services.Wrapped;
using AnimeTracker.Api.Tests.Services.Tmdb;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Tests.Services.Wrapped;

/// <summary>Builders for the Wrapped's tests (add-year-wrapped tasks.md 2.1-2.7). A
/// Wrapped is read through the real <see cref="RecapPeriodReader"/> over list-backed
/// repositories and the app's own time zone, then built, so every test goes through the
/// same selection the endpoint does.</summary>
internal static class WrappedKit
{
    /// <summary>The app's time zone, Helsinki: UTC+2 in winter.</summary>
    public static readonly IBroadcastLocalTimeConverter AppTime = new BroadcastLocalTimeConverter();

    public static AnimeMetadata Anime(
        int id,
        string? title = null,
        string mediaType = "tv",
        int? totalEpisodes = 12,
        int? durationSeconds = 1440,
        DateOnly? airedFrom = null,
        string[]? genres = null,
        string[]? studios = null,
        double? malScore = null,
        string? englishTitle = null) => new()
    {
        Id = id,
        Title = title ?? $"Anime {id}",
        EnglishTitle = englishTitle,
        PictureUrl = Picture(id),
        MediaType = mediaType,
        AiringStatus = "finished_airing",
        TotalEpisodes = totalEpisodes,
        AverageEpisodeDurationSeconds = durationSeconds,
        AiredFrom = airedFrom,
        Genres = genres is null ? null : [.. genres],
        Studios = studios is null ? null : [.. studios],
        MalScore = malScore,
    };

    public static string Picture(int animeId) => $"https://cdn.myanimelist.net/images/anime/{animeId}.jpg";

    public static UserAnimeEntry Entry(
        AnimeMetadata anime,
        int? score = null,
        WatchStatus status = WatchStatus.Completed,
        DateOnly? completedAt = null,
        int? episodesWatched = null,
        int rewatchCount = 0) => new()
    {
        AnimeId = anime.Id,
        Anime = anime,
        Status = status,
        MyScore = score,
        CompletedAt = completedAt,
        EpisodesWatched = episodesWatched ?? anime.TotalEpisodes ?? 0,
        RewatchCount = rewatchCount,
    };

    /// <summary>A first watch completed inside the 2026 Wrapped, on 1 June 2026 unless
    /// told otherwise, with no log rows of its own.</summary>
    public static UserAnimeEntry Finished(AnimeMetadata anime, int? score, DateOnly? completedAt = null) =>
        Entry(anime, score, WatchStatus.Completed, completedAt ?? new DateOnly(2026, 6, 1));

    /// <summary>An instant on a day, at 10:00 UTC (noon in Helsinki) unless told otherwise.</summary>
    public static DateTimeOffset On(int year, int month, int day, int hourUtc = 10, int minuteUtc = 0) =>
        new(year, month, day, hourUtc, minuteUtc, 0, TimeSpan.Zero);

    public static ActivityLog Episodes(int animeId, DateTimeOffset at, int from, int to) => new()
    {
        AnimeId = animeId,
        Timestamp = at,
        ChangeType = ActivityChangeType.EpisodeIncremented,
        ChangeDetail = $"Episode {to}",
        PreviousEpisodesWatched = from,
    };

    public static ActivityLog StatusChange(int animeId, DateTimeOffset at, string detail) => new()
    {
        AnimeId = animeId,
        Timestamp = at,
        ChangeType = ActivityChangeType.StatusChanged,
        ChangeDetail = detail,
    };

    /// <summary>The row a rewatch count leaves when it is set. Watching a rewatch to its end
    /// raises the count too, but leaves none.</summary>
    public static ActivityLog CountSet(int animeId, DateTimeOffset at, int rewatchCount) => new()
    {
        AnimeId = animeId,
        Timestamp = at,
        ChangeType = ActivityChangeType.RewatchCountChanged,
        ChangeDetail = $"Rewatch count {rewatchCount}",
    };

    public static Task<RecapPeriodData> ReadAsync(
        int year, List<UserAnimeEntry> entries, List<ActivityLog>? logRows = null, List<int>? storedOrder = null) =>
        new RecapPeriodReader(
                new ListEntries(entries), new ListLog(logRows ?? []), new ListOrder(storedOrder ?? []), AppTime)
            .ReadAsync(RecapPeriod.Wrapped(year), RecapTimeFilter.Watched);

    /// <summary>The 2026 Wrapped of the given list, as the builder makes it.</summary>
    public static async Task<WrappedDto> BuildAsync(
        List<UserAnimeEntry> entries, List<ActivityLog>? logRows = null, List<int>? storedOrder = null,
        SeriesRankingIndex? series = null, int year = 2026) =>
        WrappedBuilder.Build(
            await ReadAsync(year, entries, logRows, storedOrder), series ?? SeriesRankingIndex.Empty, AppTime);

    /// <summary>The facts of the 2026 story of the given list. The log began with the first
    /// of its rows, unless told otherwise.</summary>
    public static async Task<WrappedStoryFacts> FactsAsync(
        List<UserAnimeEntry> entries, List<ActivityLog>? logRows = null, List<int>? storedOrder = null,
        SeriesRankingIndex? series = null, int year = 2026, DateTimeOffset? logStart = null) =>
        WrappedStoryFacts.Build(
            await ReadAsync(year, entries, logRows, storedOrder), series ?? SeriesRankingIndex.Empty, AppTime,
            logStart ?? logRows?.Min(row => (DateTimeOffset?)row.Timestamp));

    /// <summary>What the 2026 story of the given list picks. The log began with the first of
    /// its rows, unless told otherwise, no stored season list holds an anime and none has a
    /// song.</summary>
    public static async Task<WrappedStoryPicks> PicksAsync(
        List<UserAnimeEntry> entries, List<ActivityLog>? logRows = null, List<int>? storedOrder = null,
        SeriesRankingIndex? series = null, int year = 2026, DateTimeOffset? logStart = null,
        Dictionary<int, (int Year, string Season)>? filedSeasons = null, int[]? animeWithSongs = null, bool hideScores = true)
    {
        IActivityLogRepository log = new ListLog(logRows ?? []);
        var data = await ReadAsync(year, entries, logRows, storedOrder);
        logStart ??= await log.GetFirstTimestampAsync();
        return WrappedStoryPicks.Build(
            data, WrappedStoryFacts.Build(data, series ?? SeriesRankingIndex.Empty, AppTime, logStart), filedSeasons ?? [],
            await log.GetRewatchRecordsAsync(WrappedStoryFacts.FinishedIn(data).Select(e => e.AnimeId).ToList()),
            logStart, (animeWithSongs ?? []).ToHashSet(), hideScores, AppTime);
    }

    /// <summary>One stored series member, as <see cref="SeriesRankingLookup"/> projects it.
    /// Only what the period's series time reads is meaningful: the series, the anime, the
    /// main-line flag, the order and the identity fields.</summary>
    public static SeriesRankingMemberProjection Member(
        int seriesId, int animeId, bool isMainLine, int order = 0, string? title = null,
        string? selectedTitle = null, string? selectedPictureUrl = null, string? englishTitle = null) =>
        new(seriesId, animeId, isMainLine, order, title ?? $"Anime {animeId}", englishTitle, $"https://mal/{animeId}.jpg",
            MalScore: null, MyScore: null, EntryStatus: null, AiringStatus: "finished_airing",
            RewatchCount: null, EpisodesWatched: null, TotalEpisodes: 12, AverageEpisodeDurationSeconds: 1440,
            AiredFrom: null, AiredTo: null, SelectedTitle: selectedTitle, SelectedPictureUrl: selectedPictureUrl,
            MembershipKind: "Core", PopularityRank: null, VersionSlotKey: null, BranchHeadAnimeId: null);

    public static SeriesRankingIndex StoredSeries(params SeriesRankingMemberProjection[] members) => new([.. members]);

    // --- Over a database, as the endpoint reads ---

    public static AnimeTrackerDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    /// <summary>Stores the entries (their anime with them) and the log rows.</summary>
    public static async Task SeedAsync(
        AnimeTrackerDbContext db, IEnumerable<UserAnimeEntry> entries, IEnumerable<ActivityLog>? logRows = null)
    {
        db.UserAnimeEntries.AddRange(entries);
        db.ActivityLogs.AddRange(logRows ?? []);
        await db.SaveChangesAsync();
    }

    /// <summary>A list whose 2026 story has every part. Anime 1 is its top show.</summary>
    public static async Task SeedAYearAsync(AnimeTrackerDbContext db)
    {
        await SeedAsync(
            db,
            [
                Entry(Anime(1, genres: ["Action"], studios: ["Bones"], malScore: 8.6), 10, WatchStatus.Completed, new DateOnly(2026, 2, 1), rewatchCount: 2),
                Finished(Anime(2, genres: ["Action", "Drama"], studios: ["Bones"], airedFrom: new DateOnly(2026, 4, 9), malScore: 8.4), 9),
                Finished(Anime(3, genres: ["Romance"], malScore: 8.3), 9),
                Finished(Anime(4, genres: ["Action"], malScore: 8.5), 8),
                Finished(Anime(5, mediaType: "movie", totalEpisodes: 1, malScore: 8.2), 8),
                Finished(Anime(6, totalEpisodes: 60, malScore: 7.2), 7),
                Finished(Anime(7, genres: ["Action"], malScore: 8.9), 3),
                Finished(Anime(8, genres: ["Action"], malScore: 7.5), 7, new DateOnly(2026, 1, 15)),
                Entry(Anime(9, malScore: 8.0), 8, WatchStatus.Completed, new DateOnly(2020, 2, 1)),
                Entry(Anime(10, airedFrom: new DateOnly(2026, 1, 8), malScore: 7.8), 8, WatchStatus.Completed, new DateOnly(2027, 2, 1)),
                Entry(Anime(11, malScore: 7.1), 7, WatchStatus.Completed, new DateOnly(2019, 2, 1)),
            ],
            [
                Episodes(2, On(2026, 8, 1), 0, 9), Episodes(3, On(2026, 8, 1), 0, 2),
                Episodes(2, On(2026, 8, 2), 9, 12),
                StatusChange(9, On(2026, 9, 1), "Completed -> Rewatching"), Episodes(9, On(2026, 9, 1), 0, 2),
            ]);
        TmdbTestData.AddSeries(db, seriesId: 6, mainLine: [6]);
        await db.SaveChangesAsync();
    }

    /// <summary>The Wrapped's read as Program.cs wires it, over the real repositories,
    /// series lookup and catalogue reader, in the app's time zone.</summary>
    public static WrappedService ServiceOver(AnimeTrackerDbContext db) => new(
        new RecapPeriodReader(
            new UserAnimeEntryRepository(db), new ActivityLogRepository(db), new TopAnimeSelectionRepository(db), AppTime),
        new SeriesRankingLookup(db),
        new AnimeThemesReads(db),
        AppTime);

    /// <summary>A story's read over the real repositories, series lookup, catalogue reader and
    /// artwork service, whose TMDB client fails when it is asked for anything, unless a test
    /// gives an artwork service of its own.</summary>
    public static WrappedStoryService StoryServiceOver(
        AnimeTrackerDbContext db, IAnimeThemesReads? themes = null, ITmdbArtworkService? artwork = null) => new(
        new RecapPeriodReader(
            new UserAnimeEntryRepository(db), new ActivityLogRepository(db), new TopAnimeSelectionRepository(db), AppTime),
        new ActivityLogRepository(db),
        new SeasonRepository(db),
        new AnimeMetadataRepository(db),
        new SeriesRankingLookup(db),
        artwork ?? TmdbTestData.ArtworkService(db, new FakeTmdbClient
        {
            BeforeAnswer = key => throw new InvalidOperationException($"TMDB was asked for {key}"),
        }),
        themes ?? new AnimeThemesReads(db),
        AppTime);

    /// <summary>My list, as the repository hands it out.</summary>
    public sealed class ListEntries(List<UserAnimeEntry> entries) : IUserAnimeEntryRepository
    {
        public Task<UserAnimeEntry?> GetByAnimeIdAsync(int animeId, CancellationToken ct = default) =>
            Task.FromResult(entries.FirstOrDefault(e => e.AnimeId == animeId));

        public Task<List<UserAnimeEntry>> GetAllAsync(CancellationToken ct = default) => Task.FromResult(entries.ToList());

        public Task<(int PendingCount, int HeldCount, DateTimeOffset? LastSyncedAt)> GetSyncStatusAsync(CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    /// <summary>The log, filtered and ordered as <see cref="ActivityLogRepository.GetEpisodeProgressInRangeAsync"/>
    /// filters and orders it: episode rows, removals and moves to Rewatching, oldest first,
    /// rows of one instant in the order given.</summary>
    public sealed class ListLog(List<ActivityLog> rows) : IActivityLogRepository
    {
        public Task<List<ActivityLog>> GetEpisodeProgressInRangeAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default) =>
            Task.FromResult(rows
                .Where(l => l.Timestamp >= fromUtc && l.Timestamp < toUtc
                    && (l.ChangeType == ActivityChangeType.EpisodeIncremented
                        || l.ChangeType == ActivityChangeType.Removed
                        || (l.ChangeType == ActivityChangeType.StatusChanged
                            && l.ChangeDetail != null && l.ChangeDetail.EndsWith("-> Rewatching"))))
                .OrderBy(l => l.Timestamp)
                .ToList());

        public Task<List<ActivityLog>> GetRecentAsync(int count, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<ActivityLog>> GetSinceAsync(DateTimeOffset cutoffUtc, int maxRows, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<List<ActivityLog>> GetAllAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<ActivityLog>> GetAllOldestFirstAsync(CancellationToken ct = default) =>
            Task.FromResult(rows.OrderBy(l => l.Timestamp).ToList());
    }

    /// <summary>My stored hand order.</summary>
    public sealed class ListOrder(List<int> animeIds) : ITopAnimeSelectionRepository
    {
        public Task<List<int>> GetOrderedAnimeIdsAsync(CancellationToken ct = default) => Task.FromResult(animeIds.ToList());
        public Task ReplaceOrderAsync(IReadOnlyList<int> editedIds, CancellationToken ct = default) => throw new NotImplementedException();
        public Task ReplaceAllAsync(IReadOnlyList<int> animeIds, DateTimeOffset modifiedAt, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<DateTimeOffset?> GetModifiedAtAsync(CancellationToken ct = default) => throw new NotImplementedException();
    }
}
