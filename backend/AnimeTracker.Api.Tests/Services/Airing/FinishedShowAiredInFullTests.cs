using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Dashboard;
using AnimeTracker.Api.Services.Detail;
using AnimeTracker.Api.Services.Entries;
using AnimeTracker.Api.Services.Infrastructure;
using AnimeTracker.Api.Services.Library;
using AnimeTracker.Api.Services.Ranking;
using AnimeTracker.Api.Services.Relations;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Tests.Services.AnimeThemes;
using AnimeTracker.Api.Tests.Services.Compare;
using AnimeTracker.Api.Tests.Services.IdMapping;
using AnimeTracker.Api.Tests.Services.ScoreHistory;
using AnimeTracker.Api.Tests.Services.Sync;
using AnimeTracker.Api.Tests.Services.Tmdb;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AnimeTracker.Api.Tests.Services.Airing;

// A finished show of 3 episodes that AniList dates the first of only, as it does
// Grotesqqque: what Home, the edits, My List, the detail page, Compare, the
// Airing page and "Refresh all airing dates" make of it, over the real services
// (fix-aired-counts-for-batch-and-split-shows design D1).
public class FinishedShowAiredInFullTests
{
    private const int Id = 59217;

    private static readonly IBroadcastLocalTimeConverter LocalTime = new BroadcastLocalTimeConverter();

    private static readonly DateTimeOffset Released = new(2026, 11, 6, 12, 0, 0, TimeSpan.Zero);

    private static async Task<AnimeTrackerDbContext> SeedAsync(int watched)
    {
        var db = AiringRefreshTestKit.CreateDb();
        var anime = new AnimeMetadata
        {
            Id = Id,
            Title = "Grotesqqque",
            AiringStatus = "finished_airing",
            MalTotalEpisodes = 3,
            // Whenever this runs, in the current season, so Home's Followed shows airing has it.
            AiredFrom = LocalTime.GetLocalDate(DateTimeOffset.UtcNow),
            // Fetched just now, so the detail page fetches nothing.
            LastSyncedAt = DateTimeOffset.UtcNow,
            PicturesSyncedAt = DateTimeOffset.UtcNow,
        };
        anime.ResolveTotalEpisodes();
        db.AnimeMetadata.Add(anime);
        db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = Id, Status = WatchStatus.Watching, EpisodesWatched = watched });
        db.EpisodeAirings.Add(new EpisodeAiring { AnimeId = Id, Episode = 1, AirsAtUtc = Released });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return db;
    }

    private static EpisodeScheduleService Schedule(AnimeTrackerDbContext db) => new(new EpisodeAiringRepository(db), LocalTime);

    private static AiringWatchStatusService Settling(AnimeTrackerDbContext db) =>
        new(db, new NoOpEntrySyncScheduler(), LocalTime, NullLogger<AiringWatchStatusService>.Instance);

    private static Task<MainDashboardDto> HomeAsync(AnimeTrackerDbContext db) =>
        new MainDashboardService(new UserAnimeEntryRepository(db), Schedule(db), Settling(db), LocalTime).GetDashboardAsync();

    private static Task<UserAnimeEntry> StoredAsync(AnimeTrackerDbContext db) => db.UserAnimeEntries.AsNoTracking().SingleAsync();

    private static async Task EditAsync(AnimeTrackerDbContext db, int episodesWatched)
    {
        db.ChangeTracker.Clear();
        var edits = new UserAnimeEntryEditService(
            db,
            new NoOpEntrySyncScheduler(),
            Schedule(db),
            new RecordingNewEntryRefreshTrigger(),
            new AnimeRankingService(new UserAnimeEntryRepository(db), new TopAnimeSelectionRepository(db)),
            LocalTime,
            new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            NullLogger<UserAnimeEntryEditService>.Instance);
        await edits.UpdateEntryAsync(Id, new UserAnimeEntryEditRequest { EpisodesWatched = episodesWatched });
    }

    private static AnimeDetailService Detail(AnimeTrackerDbContext db) =>
        new(
            new AnimeMetadataRepository(db),
            refreshService: null!, // nothing is due a fetch
            Schedule(db),
            Settling(db),
            new RelationResolver(db),
            db,
            new RefreshGate(),
            TmdbTestData.ArtworkService(db, new FakeTmdbClient(), apiKey: ""),
            TestIdMappings.Resolver(db, null),
            ScoreHistoryServiceTestKit.Create(db),
            AnimeThemesReadsTestKit.Create(db),
            new AnimeRankingService(new UserAnimeEntryRepository(db), new TopAnimeSelectionRepository(db)),
            NullLogger<AnimeDetailService>.Instance);

    [Fact]
    public async Task HomesFollowedShowsAiringReadsThreeAiredOfThree()
    {
        using var db = await SeedAsync(watched: 1);

        var row = Assert.Single((await HomeAsync(db)).CurrentSeason);

        Assert.Equal(3, row.EpisodesAired);
        Assert.Equal(3, row.TotalEpisodes);
    }

    [Fact]
    public async Task WithOneEpisodeWatchedItStaysInCurrentlyWatching()
    {
        using var db = await SeedAsync(watched: 1);

        var card = Assert.Single((await HomeAsync(db)).CurrentlyWatching);

        Assert.Equal(3, card.EpisodesAired);
        Assert.Equal(WatchStatus.Watching, (await StoredAsync(db)).Status);
    }

    [Fact]
    public async Task WithThreeEpisodesWatchedItIsCompleted()
    {
        using var db = await SeedAsync(watched: 3);

        var home = await HomeAsync(db);

        Assert.Empty(home.CurrentlyWatching);
        Assert.Equal(WatchStatus.Completed, (await StoredAsync(db)).Status);
    }

    [Fact]
    public async Task EditsToTwoAndThreeAreSavedAndOneToFourIsRefused()
    {
        using var db = await SeedAsync(watched: 1);

        var refused = await Assert.ThrowsAsync<EntryEditRejectedException>(() => EditAsync(db, 4));
        Assert.Equal("Episodes watched cannot exceed the number of episodes available (3).", refused.Message);
        Assert.Equal(1, (await StoredAsync(db)).EpisodesWatched);

        await EditAsync(db, 2);
        var two = await StoredAsync(db);
        Assert.Equal((WatchStatus.Watching, 2), (two.Status, two.EpisodesWatched));

        await EditAsync(db, 3);
        var three = await StoredAsync(db);
        Assert.Equal((WatchStatus.Completed, 3), (three.Status, three.EpisodesWatched));
    }

    [Fact]
    public async Task MyListTheDetailPageAndCompareGiveHomesCount()
    {
        using var db = await SeedAsync(watched: 1);

        var home = Assert.Single((await HomeAsync(db)).CurrentSeason).EpisodesAired;
        var myList = await new MyListService(
            new UserAnimeEntryRepository(db), new TopAnimeSelectionRepository(db), Schedule(db), Settling(db)).GetMyListAsync();
        var detail = await Detail(db).GetDetailAsync(Id);
        var compare = await CompareTestKit.Service(db).LookupAsync([Id]);

        Assert.Equal(3, home);
        Assert.Equal(home, Assert.Single(myList).EpisodesAired);
        Assert.Equal(home, detail.EpisodesAired);
        Assert.Equal(home, Assert.Single(compare.Items).EpisodesAired);
    }

    [Fact]
    public async Task OnlyTheDatedEpisodeIsOnTheAiringPage()
    {
        using var db = await SeedAsync(watched: 1);
        var anime = await db.AnimeMetadata.AsNoTracking().SingleAsync();
        var released = LocalTime.GetLocalDate(Released);

        var onTheDay = await Schedule(db).ResolveOnLocalDateAsync(anime, released);
        var week = await new AiringScheduleService(new UserAnimeEntryRepository(db), new EpisodeAiringRepository(db), LocalTime)
            .GetWeekAsync(released);

        Assert.Equal(1, onTheDay!.EpisodeNumber);
        var slot = Assert.Single(week.Days.SelectMany(d => d.Slots));
        Assert.Equal(1, slot.EpisodeNumber);
        Assert.Null(slot.EpisodeNumberEnd);
    }

    [Fact]
    public async Task RefreshAllAiringDatesStillIncludesTheShow()
    {
        using var db = await SeedAsync(watched: 1);
        db.AnimeAiringSyncs.Add(new AnimeAiringSync { AnimeId = Id, AniListId = 1, LastFetchedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();

        var targets = await AiringRefreshTestKit.CreateService(db, new ScriptedAniListClient()).GetFullRefreshTargetsAsync(force: false);

        Assert.Equal([Id], targets);
    }
}
