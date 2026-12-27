using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Airing.AniList;
using AnimeTracker.Api.Services.Mal;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.ScoreHistory;
using AnimeTracker.Api.Services.Series;
using Microsoft.EntityFrameworkCore;
using SeriesModel = AnimeTracker.Api.Models.Series;

namespace AnimeTracker.Api.Tests.Services.ScoreHistory;

// add-score-history-graph tasks 4.2/4.5 and redesign-score-history task 1.3:
// ScoreHistoryService's reads over stored records on InMemory — an anime's
// points and what aired during them, a series' main-line line, and the
// has-changed answers the page reads carry.
public class ScoreHistoryServiceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly D0 = new(2026, 10, 30);

    private static AnimeTrackerDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static ScoreHistoryService Service(AnimeTrackerDbContext db) => ScoreHistoryServiceTestKit.Create(db);

    private static void AddAnime(
        AnimeTrackerDbContext db, int id, string status = "finished_airing", DateOnly? airedFrom = null, DateOnly? airedTo = null,
        string mediaType = "tv", int? episodes = 12) =>
        db.AnimeMetadata.Add(new AnimeMetadata
        {
            Id = id, Title = $"Anime {id}", EnglishTitle = $"English {id}", PictureUrl = $"https://img/{id}.jpg",
            AiringStatus = status, AiredFrom = airedFrom, AiredTo = airedTo, MediaType = mediaType, TotalEpisodes = episodes,
        });

    private static void AddEpisode(AnimeTrackerDbContext db, int animeId, int episode, DateTimeOffset airsAt) =>
        db.EpisodeAirings.Add(new EpisodeAiring { AnimeId = animeId, Episode = episode, AirsAtUtc = airsAt, FetchedAt = T0 });

    private static void Record(AnimeTrackerDbContext db, int animeId, int dayOffset, double score, int hour = 12) =>
        db.AnimeScoreRecords.Add(new AnimeScoreRecord
        {
            AnimeId = animeId, Score = score, DetectedAt = T0.AddDays(dayOffset).AddHours(hour - 12),
        });

    private static void AddSeries(AnimeTrackerDbContext db, int seriesId, int[] mainLine, int[]? extras = null)
    {
        db.Series.Add(new SeriesModel { Id = seriesId, BuiltAt = T0 });
        var order = 0;
        foreach (var animeId in mainLine)
            db.SeriesMembers.Add(new SeriesMember { SeriesId = seriesId, AnimeId = animeId, IsMainLine = true, IsPrimary = true, Order = order++ });
        foreach (var animeId in extras ?? [])
            db.SeriesMembers.Add(new SeriesMember { SeriesId = seriesId, AnimeId = animeId, IsMainLine = false, IsPrimary = false, Order = order++, RelationGroup = "SideStory" });
    }

    // ---- an anime ----

    [Fact]
    public async Task AnAnimesPointsComeOldestFirstOnTheLocalDate()
    {
        using var db = CreateDb();
        AddAnime(db, 1);
        Record(db, 1, 3, 8.33);
        Record(db, 1, 0, 8.31);
        await db.SaveChangesAsync();

        var history = await Service(db).GetAnimeHistoryAsync(1);

        Assert.Equal([new ScoreHistoryPointDto(D0, 8.31), new ScoreHistoryPointDto(D0.AddDays(3), 8.33)], history.Points);
        Assert.Empty(history.Markers);
    }

    [Fact]
    public async Task APointsDateIsTheAppsLocalDayNotTheInstantsUtcDate()
    {
        using var db = CreateDb();
        AddAnime(db, 1);
        Record(db, 1, 0, 8.31, hour: 23); // 23:00 UTC on the 30th is already the 31st in Helsinki
        await db.SaveChangesAsync();

        var history = await Service(db).GetAnimeHistoryAsync(1);

        Assert.Equal(D0.AddDays(1), Assert.Single(history.Points).Date);
    }

    [Fact]
    public async Task AnUnknownOrUnrecordedAnimeHasNoPoints()
    {
        using var db = CreateDb();
        AddAnime(db, 1);
        await db.SaveChangesAsync();

        Assert.Empty((await Service(db).GetAnimeHistoryAsync(1)).Points);
        Assert.Empty((await Service(db).GetAnimeHistoryAsync(999)).Points);
        Assert.False(await Service(db).AnimeHasChangedAsync(999));
    }

    [Fact]
    public async Task OtherAnimesRecordsAreNeverRead()
    {
        using var db = CreateDb();
        AddAnime(db, 1);
        AddAnime(db, 2);
        Record(db, 1, 0, 8.31);
        Record(db, 2, 0, 5.00);
        Record(db, 2, 4, 5.50);
        await db.SaveChangesAsync();

        var history = await Service(db).GetAnimeHistoryAsync(1);

        Assert.Equal(8.31, Assert.Single(history.Points).Score);
        Assert.False(await Service(db).AnimeHasChangedAsync(1));
        Assert.True(await Service(db).AnimeHasChangedAsync(2));
    }

    [Fact]
    public async Task AnAnimeHasChangedOnlyWhenItsPointsHoldTwoDifferentScores()
    {
        using var db = CreateDb();
        AddAnime(db, 1);
        AddAnime(db, 2);
        AddAnime(db, 3);
        Record(db, 1, 0, 8.01); // one record
        Record(db, 2, 0, 8.01); // a move that returns within a day
        Record(db, 2, 1, 8.02, hour: 9);
        Record(db, 2, 1, 8.01, hour: 18);
        Record(db, 3, 0, 8.01); // a real change
        Record(db, 3, 5, 8.02);
        await db.SaveChangesAsync();

        Assert.False(await Service(db).AnimeHasChangedAsync(1));
        Assert.False(await Service(db).AnimeHasChangedAsync(2));
        Assert.True(await Service(db).AnimeHasChangedAsync(3));
    }

    // ---- what aired during an anime's history ----

    [Fact]
    public async Task AnAnimesHistoryCarriesItsStoredEpisodesOnTheLocalDate()
    {
        using var db = CreateDb();
        AddAnime(db, 1, status: "currently_airing", airedFrom: D0.AddDays(-70));
        AddAnime(db, 2);
        Record(db, 1, 0, 7.85);
        Record(db, 1, 7, 8.01, hour: 21);
        AddEpisode(db, 1, 11, T0.AddDays(-1)); // before the first score
        AddEpisode(db, 1, 12, T0.AddDays(7)); // nine hours before that day's change
        AddEpisode(db, 1, 13, T0.AddDays(14).AddHours(11)); // 23:00 UTC, already the next day in Helsinki
        AddEpisode(db, 1, 14, DateTimeOffset.UtcNow.AddHours(1)); // still to air as of the read's own now
        AddEpisode(db, 2, 5, T0.AddDays(8)); // another anime's
        await db.SaveChangesAsync();

        var history = await Service(db).GetAnimeHistoryAsync(1);

        Assert.Equal([new(D0.AddDays(7), 12, 12, 7.85), new(D0.AddDays(15), 13, 13, 8.01)], history.Airings);
    }

    // ---- whether an anime's episode dates are still to be fetched (redesign-score-history D7) ----

    private static async Task<bool> EpisodesPendingAsync(AnimeTrackerDbContext db)
    {
        await db.SaveChangesAsync();
        return (await Service(db).GetAnimeHistoryAsync(1)).EpisodesPending;
    }

    [Theory]
    [InlineData(12)]
    [InlineData(null)] // no count is known yet
    public async Task EpisodeDatesNeverFetchedArePending(int? episodes)
    {
        using var db = CreateDb();
        AddAnime(db, 1, status: "currently_airing", airedFrom: D0.AddDays(-70), episodes: episodes);
        Record(db, 1, 0, 8.31);
        AddAnime(db, 2);
        db.AnimeAiringSyncs.Add(new AnimeAiringSync { AnimeId = 2, AniListId = 102, LastFetchedAt = T0 }); // another anime's fetch

        Assert.True(await EpisodesPendingAsync(db)); // each test below changes one thing about this
    }

    [Fact]
    public async Task AnAnimeWithNoHistoryHasNoEpisodeDatesPending()
    {
        using var db = CreateDb();
        AddAnime(db, 1, status: "currently_airing", airedFrom: D0.AddDays(-70));

        Assert.False(await EpisodesPendingAsync(db));
    }

    [Fact]
    public async Task AnAnimeOfOneEpisodeHasNoEpisodeDatesPending()
    {
        using var db = CreateDb();
        AddAnime(db, 1, status: "currently_airing", airedFrom: D0.AddDays(-4), mediaType: "special", episodes: 1);
        Record(db, 1, 0, 8.31);

        Assert.False(await EpisodesPendingAsync(db));
    }

    [Fact]
    public async Task AMovieHasNoEpisodeDatesPending()
    {
        using var db = CreateDb();
        AddAnime(db, 1, airedFrom: D0.AddDays(-4), mediaType: "movie", episodes: null);
        Record(db, 1, 0, 8.31);

        Assert.False(await EpisodesPendingAsync(db));
    }

    [Fact]
    public async Task EpisodeDatesFetchedBeforeAreNotPendingEvenWhereAniListHadNone()
    {
        using var db = CreateDb();
        AddAnime(db, 1, status: "currently_airing", airedFrom: D0.AddDays(-70));
        Record(db, 1, 0, 8.31);
        db.AnimeAiringSyncs.Add(new AnimeAiringSync { AnimeId = 1, AniListId = null, LastFetchedAt = T0 });

        Assert.False(await EpisodesPendingAsync(db));
    }

    [Fact]
    public async Task ARelationsLookupIsNoFetchOfEpisodeDates()
    {
        using var db = CreateDb();
        AddAnime(db, 1, status: "currently_airing", airedFrom: D0.AddDays(-70));
        Record(db, 1, 0, 8.31);
        db.AnimeAiringSyncs.Add(new AnimeAiringSync { AnimeId = 1, AniListId = 101, RelationsFetchedAt = T0 });

        Assert.True(await EpisodesPendingAsync(db));
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)] // its last episode may have aired after that day's first score
    [InlineData(20, true)]
    public async Task AnAnimeThatFinishedBeforeItsFirstPointHasNoEpisodeDatesPending(int finishedAfterFirstPoint, bool pending)
    {
        using var db = CreateDb();
        AddAnime(db, 1, airedFrom: D0.AddDays(-120), airedTo: D0.AddDays(finishedAfterFirstPoint));
        Record(db, 1, 0, 8.31);

        Assert.Equal(pending, await EpisodesPendingAsync(db));
    }

    // ---- a series ----

    [Fact]
    public async Task ASeriesLineIsTheMeanOfItsMainLinesPointsAndAnExtrasAreIgnored()
    {
        using var db = CreateDb();
        foreach (var id in new[] { 1, 2, 3 })
            AddAnime(db, id, airedFrom: new DateOnly(2020, 1, 1));
        AddSeries(db, 1, mainLine: [1, 2], extras: [3]);
        Record(db, 1, 0, 8.10);
        Record(db, 2, 0, 7.90);
        Record(db, 3, 0, 1.00); // an extra's score, and then a change to it
        Record(db, 3, 6, 2.00);
        await db.SaveChangesAsync();

        var history = await Service(db).GetSeriesHistoryAsync(1);

        Assert.Equal([new ScoreHistoryPointDto(D0, 8.00)], history.Points);
        Assert.False(await Service(db).SeriesHasChangedAsync(1)); // a change on an extra alone offers nothing
    }

    [Fact]
    public async Task EveryAlternativeOfAVersionSlotCountsWhichEverOneIsPicked()
    {
        using var db = CreateDb();
        foreach (var id in new[] { 1, 2, 3 })
            AddAnime(db, id, airedFrom: new DateOnly(2020, 1, 1));
        AddSeries(db, 1, mainLine: [1, 2, 3]);
        // Anime 2 and 3 are two alternatives of one slot; the picker is the page's, not the history's.
        foreach (var member in db.SeriesMembers.Local.Where(m => m.AnimeId is 2 or 3))
        {
            member.VersionSlotKey = 2;
            member.BranchHeadAnimeId = member.AnimeId;
        }
        Record(db, 1, 0, 8.0);
        Record(db, 2, 0, 7.0);
        Record(db, 3, 0, 6.0);
        await db.SaveChangesAsync();

        var history = await Service(db).GetSeriesHistoryAsync(1);

        Assert.Equal(7.0, Assert.Single(history.Points).Score); // (8 + 7 + 6) / 3, both alternatives included
    }

    [Fact]
    public async Task AMemberMovedOffTheMainLineStopsCountingOnTheNextRead()
    {
        using var db = CreateDb();
        foreach (var id in new[] { 1, 2 })
            AddAnime(db, id, airedFrom: new DateOnly(2020, 1, 1));
        AddSeries(db, 1, mainLine: [1, 2]);
        Record(db, 1, 0, 8.0);
        Record(db, 2, 0, 6.0);
        Record(db, 2, 4, 6.5);
        await db.SaveChangesAsync();
        var service = Service(db);
        Assert.Equal(7.0, (await service.GetSeriesHistoryAsync(1)).Points[0].Score);
        Assert.True(await service.SeriesHasChangedAsync(1));

        // A rebuild reclassifies anime 2 as an extra.
        (await db.SeriesMembers.SingleAsync(m => m.AnimeId == 2)).IsMainLine = false;
        await db.SaveChangesAsync();

        var after = await service.GetSeriesHistoryAsync(1);
        Assert.Equal([new ScoreHistoryPointDto(D0, 8.0)], after.Points); // at every date, not just from now on
        Assert.False(await service.SeriesHasChangedAsync(1));
    }

    [Fact]
    public async Task ASeriesWithNoRecordsOnItsMainLineHasNoLine()
    {
        using var db = CreateDb();
        AddAnime(db, 1);
        AddSeries(db, 1, mainLine: [1]);
        await db.SaveChangesAsync();

        var history = await Service(db).GetSeriesHistoryAsync(1);

        Assert.Empty(history.Points);
        Assert.Empty(history.Markers);
    }

    [Fact]
    public async Task AnUnknownSeriesIsNotFoundButItsHasChangedAnswerIsFalse()
    {
        using var db = CreateDb();

        await Assert.ThrowsAsync<SeriesIdNotFoundException>(() => Service(db).GetSeriesHistoryAsync(999));
        Assert.False(await Service(db).SeriesHasChangedAsync(999));
    }

    // ---- a series' markers ----

    [Fact]
    public async Task ASeasonThatAiredDuringTheHistoryIsMarkedWithItsTitlesAndPicture()
    {
        using var db = CreateDb();
        AddAnime(db, 1, airedFrom: new DateOnly(2020, 1, 1));
        AddAnime(db, 2, status: "currently_airing", airedFrom: D0.AddDays(20));
        AddSeries(db, 1, mainLine: [1, 2]);
        Record(db, 1, 0, 8.0);
        Record(db, 1, 40, 8.2);
        Record(db, 2, 22, 7.0); // its first score, two days after the first episode
        await db.SaveChangesAsync();

        var history = await Service(db).GetSeriesHistoryAsync(1);

        var marker = Assert.Single(history.Markers);
        Assert.Equal((2, "Anime 2", "English 2", "https://img/2.jpg", D0.AddDays(20)),
            (marker.AnimeId, marker.Title, marker.EnglishTitle, marker.PictureUrl, marker.Date));
        Assert.Contains(history.Points, p => p.Date == marker.Date);
    }

    [Fact]
    public async Task AStoredAiredEpisodeMarksASeasonMyAnimeListStillCallsUnaired()
    {
        using var db = CreateDb();
        AddAnime(db, 1, airedFrom: new DateOnly(2020, 1, 1));
        AddAnime(db, 2, status: "not_yet_aired", airedFrom: D0.AddDays(20));
        AddSeries(db, 1, mainLine: [1, 2]);
        Record(db, 1, 0, 8.0);
        Record(db, 1, 40, 8.2);
        db.EpisodeAirings.Add(new EpisodeAiring { AnimeId = 2, Episode = 1, AirsAtUtc = DateTimeOffset.UtcNow.AddDays(-1), FetchedAt = T0 }); // aired as of the read's own now
        await db.SaveChangesAsync();

        var history = await Service(db).GetSeriesHistoryAsync(1);

        Assert.Equal(2, Assert.Single(history.Markers).AnimeId);
    }

    [Fact]
    public async Task ASeasonThatHasNotAiredIsNotMarkedWhateverDateItIsAnnouncedFor()
    {
        using var db = CreateDb();
        AddAnime(db, 1, airedFrom: new DateOnly(2020, 1, 1));
        AddAnime(db, 2, status: "not_yet_aired", airedFrom: D0.AddDays(20));
        AddSeries(db, 1, mainLine: [1, 2]);
        Record(db, 1, 0, 8.0);
        Record(db, 1, 40, 8.2);
        await db.SaveChangesAsync();

        Assert.Empty((await Service(db).GetSeriesHistoryAsync(1)).Markers);
    }

    [Fact]
    public async Task ASeasonOnAirWhenTheHistoryBeginsIsMarkedAtItsStart()
    {
        using var db = CreateDb();
        AddAnime(db, 1, airedFrom: new DateOnly(2020, 1, 1)); // finished on a date MyAnimeList doesn't give
        AddAnime(db, 2, airedFrom: D0.AddDays(-90), airedTo: D0.AddDays(-1)); // finished the day before
        AddAnime(db, 3, airedFrom: D0.AddDays(-60), airedTo: D0.AddDays(10), mediaType: "ona"); // finished since
        AddAnime(db, 4, status: "currently_airing", airedFrom: D0.AddDays(-21));
        AddSeries(db, 1, mainLine: [1, 2, 3, 4]);
        foreach (var id in new[] { 1, 2, 3, 4 })
            Record(db, id, 0, 8.0);
        AddEpisode(db, 4, 1, T0.AddDays(-21));
        await db.SaveChangesAsync();

        var history = await Service(db).GetSeriesHistoryAsync(1);

        Assert.Equal(
            [
                new(3, "Anime 3", "English 3", "https://img/3.jpg", "ona", D0.AddDays(-60), D0, 8.0),
                new(4, "Anime 4", "English 4", "https://img/4.jpg", "tv", D0.AddDays(-21), D0, 8.0),
            ],
            history.Markers);
        Assert.Empty(history.Airings); // episodes are an anime's own
        Assert.False(history.EpisodesPending);
    }

    [Fact]
    public async Task ASeasonThatPremieresTodayIsMarkedAndOneDatedLaterIsNot()
    {
        using var db = CreateDb();
        var today = new BroadcastLocalTimeConverter().GetLocalDate(DateTimeOffset.UtcNow);
        AddAnime(db, 1, airedFrom: new DateOnly(2020, 1, 1));
        AddAnime(db, 2, status: "currently_airing", airedFrom: today);
        AddAnime(db, 3, status: "currently_airing", airedFrom: today.AddDays(2));
        AddSeries(db, 1, mainLine: [1, 2, 3]);
        Record(db, 1, 0, 8.0);
        await db.SaveChangesAsync();

        var history = await Service(db).GetSeriesHistoryAsync(1);

        Assert.Equal((2, today), (Assert.Single(history.Markers).AnimeId, history.Markers[0].Date));
        Assert.Equal([new(D0, 8.0), new(today, 8.0)], history.Points); // the line runs on to it, level
        Assert.False(await Service(db).SeriesHasChangedAsync(1)); // which is no change
    }

    [Fact]
    public async Task TheHasChangedReadMakesNoAiredEpisodeRead()
    {
        using var db = CreateDb();
        AddAnime(db, 1, airedFrom: new DateOnly(2020, 1, 1));
        AddAnime(db, 2, status: "currently_airing", airedFrom: D0.AddDays(20));
        AddSeries(db, 1, mainLine: [1, 2]);
        Record(db, 1, 0, 8.0);
        Record(db, 1, 40, 8.2);
        await db.SaveChangesAsync();
        var service = new ScoreHistoryService(db, new BroadcastLocalTimeConverter(), new PoisonedScheduleService());

        Assert.True(await service.SeriesHasChangedAsync(1)); // a marker only repeats a score, so it can't decide this
        await Assert.ThrowsAsync<NotImplementedException>(() => service.GetSeriesHistoryAsync(1));
    }

    // ---- no outside calls ----

    [Fact]
    public void NothingTheServiceIsBuiltFromCanAskMyAnimeListOrAniList()
    {
        // From the service down through every implementation of what each type is given, so that a
        // service which fetches (IEpisodeScheduleRefreshService, say) is found by what it holds.
        Type[] outside = [typeof(IMalClient), typeof(IAniListClient), typeof(HttpClient), typeof(IHttpClientFactory)];
        var builtFrom = new HashSet<Type> { typeof(ScoreHistoryService) };
        var toVisit = new Queue<Type>(builtFrom);
        while (toVisit.TryDequeue(out var type))
        {
            foreach (var given in type.GetConstructors().SelectMany(c => c.GetParameters()).Select(p => p.ParameterType))
            {
                Assert.False(outside.Contains(given), $"{type.Name} is given {given.Name}");
                foreach (var implementation in type.Assembly.GetTypes().Where(t => t is { IsClass: true, IsAbstract: false } && given.IsAssignableFrom(t)))
                {
                    if (builtFrom.Add(implementation))
                        toVisit.Enqueue(implementation);
                }
            }
        }

        Assert.Contains(typeof(EpisodeAiringRepository), builtFrom); // two steps down
    }

    private sealed class PoisonedScheduleService : IEpisodeScheduleService
    {
        public Task<ResolvedEpisode?> ResolveOnLocalDateAsync(AnimeMetadata anime, DateOnly localDate, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<DateTimeOffset?> NextAiringInstantAsync(AnimeMetadata anime, DateTimeOffset afterUtc, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int?> EpisodesAiredAsOfAsync(AnimeMetadata anime, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<Dictionary<int, int>> EpisodesAiredAsOfAsync(IReadOnlyCollection<AnimeMetadata> anime, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<Dictionary<int, int>> EpisodesAiredAsOfAsync(IReadOnlyCollection<int> animeIds, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }
}
