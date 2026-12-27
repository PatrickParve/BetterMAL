using System.Text.Json;
using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Entries;
using AnimeTracker.Api.Services.Profile;
using AnimeTracker.Api.Services.Ranking;
using AnimeTracker.Api.Services.Recap;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Taste;
using AnimeTracker.Api.Services.Watching;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Tests.Services.Profile;

// The oracle of add-profile-watching-calendar design.md D3 (task 1.4): a profile year's watching days
// must equal those of the yearly recap of that year under the watched filter, since that recap counts
// every anime with a raise in the year, and so every anime that made net progress in it. Both services
// read one seeded store through the real repositories, with the app's own Helsinki converter. The log
// runs from 2024 to 2026 and holds a rewatch, a miss-click correction, a removal, every status, rows
// either side of two New Year midnights, and two anime tied on one day that only my stored ranking
// puts in order.
public class ProfileWatchingDaysRecapOracleTests
{
    private const int OldShow = 10;          // aired in 2013, watched in 2026
    private const int NewShow = 11;          // aired in 2026
    private const int RewatchedShow = 12;
    private const int RemovedShow = 13;      // has left my list
    private const int PausedShow = 14;
    private const int DroppedShow = 15;
    private const int PlannedShow = 16;
    private const int ZetaTie = 20;
    private const int AlphaTie = 21;
    private const int NeverWatched = 30;

    private static readonly IBroadcastLocalTimeConverter Helsinki = new BroadcastLocalTimeConverter();

    private static string Json<T>(T value) => JsonSerializer.Serialize(value);

    private static DateTimeOffset At(int year, int month, int day, int hour = 12) => new(year, month, day, hour, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task EachYearEqualsTheYearlyRecapUnderTheWatchedFilter()
    {
        using var db = await SeedAsync();
        var profile = await ProfileService(db).GetWatchingDaysAsync();
        var recapService = RecapService(db);

        Assert.Equal([2024, 2025, 2026], profile.Years.Select(y => y.Year));

        // 2023 holds nothing in either.
        foreach (var year in Enumerable.Range(2023, 4))
        {
            var recap = await recapService.GetRecapAsync(RecapPeriod.Yearly(year), RecapTimeFilter.Watched);
            var profileYear = profile.Years.SingleOrDefault(y => y.Year == year);

            Assert.Equal(Json(recap.Highlights.WatchingDays), Json(profileYear?.WatchingDays));
        }
    }

    [Fact]
    public async Task EpisodesTakenBackInALaterYearAreGoneFromBothAlike()
    {
        // 2024's only episode is taken back in 2025, and one of 2025's on 2 January 2026.
        var anime = new AnimeMetadata { Id = OldShow, Title = "Old Show", TotalEpisodes = 26 };
        ActivityLog Episodes(DateTimeOffset at, int from, int to) =>
            new()
            {
                AnimeId = OldShow, Timestamp = at, ChangeType = ActivityChangeType.EpisodeIncremented,
                ChangeDetail = ActivityDetail.Episode(to), PreviousEpisodesWatched = from,
            };
        using var db = new AnimeTrackerDbContext(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);
        db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = OldShow, Anime = anime, Status = WatchStatus.Watching });
        db.ActivityLogs.AddRange(
            Episodes(At(2024, 12, 31), 0, 1),
            Episodes(At(2025, 1, 2), 1, 0),
            Episodes(At(2025, 6, 10), 0, 3),
            Episodes(At(2025, 12, 31), 3, 4),
            Episodes(At(2026, 1, 2), 4, 3));
        await db.SaveChangesAsync();

        var profile = await ProfileService(db).GetWatchingDaysAsync();
        var recapService = RecapService(db);

        var only = Assert.Single(profile.Years);
        Assert.Equal(2025, only.Year);
        var day = Assert.Single(only.WatchingDays.Days);
        Assert.Equal((new DateOnly(2025, 6, 10), 3), (day.Date, day.Episodes));

        foreach (var year in Enumerable.Range(2024, 3))
        {
            var recap = await recapService.GetRecapAsync(RecapPeriod.Yearly(year), RecapTimeFilter.Watched);
            var profileYear = profile.Years.SingleOrDefault(y => y.Year == year);

            Assert.Equal(Json(recap.Highlights.WatchingDays), Json(profileYear?.WatchingDays));
        }
    }

    [Fact]
    public async Task SplittingTheLogByYearGivesTheDaysOfTheWholeLog()
    {
        // The count is worked out from the whole log and split by year only afterwards, so the years
        // put together are the whole log's days.
        using var db = await SeedAsync();
        var profile = await ProfileService(db).GetWatchingDaysAsync();

        var wholeList = await new UserAnimeEntryRepository(db).GetAllForListViewAsync();
        var snapshot = AnimeRankingSnapshot.Build(wholeList, await new TopAnimeSelectionRepository(db).GetOrderedAnimeIdsAsync());
        var records = await new ActivityLogRepository(db).GetWatchRecordsAsync();
        var wholeLog = TasteStatsBuilder.WatchingDays(WatchedEpisodes.From(records, Helsinki).Counted, wholeList, snapshot);

        Assert.NotNull(wholeLog);
        Assert.Equal(
            Json(wholeLog.Days),
            Json(profile.Years.SelectMany(y => y.WatchingDays.Days).ToList()));
    }

    [Fact]
    public async Task AnOldAnimeIsTheProfileYearsBiggestBingeAndAbsentFromTheAiredRecap()
    {
        // taste-stats "Watching-day figures": the profile's year counts my whole list.
        using var db = await SeedAsync();
        var profile = await ProfileService(db).GetWatchingDaysAsync();
        var aired = await RecapService(db).GetRecapAsync(RecapPeriod.Yearly(2026), RecapTimeFilter.Aired);

        var profile2026 = profile.Years.Single(y => y.Year == 2026).WatchingDays;
        Assert.Equal(new RecapBingeDto(OldShow, 14, new DateOnly(2026, 3, 2)), profile2026.BiggestBinge);

        Assert.NotNull(aired.Highlights.WatchingDays);
        Assert.DoesNotContain(aired.Highlights.WatchingDays.Days.SelectMany(d => d.Anime), a => a.AnimeId == OldShow);
        Assert.Equal(NewShow, aired.Highlights.WatchingDays.BiggestBinge.AnimeId);
    }

    [Fact]
    public async Task TheSeededCasesComeOutAsIntended()
    {
        // The oracle above compares two reads; this pins what they both read, so they cannot agree on
        // something wrong.
        using var db = await SeedAsync();
        var years = (await ProfileService(db).GetWatchingDaysAsync()).Years.ToDictionary(y => y.Year, y => y.WatchingDays);

        RecapWatchingDayDto Day(int year, int month, int day) => years[year].Days.Single(d => d.Date == new DateOnly(year, month, day));

        // Only my stored ranking puts Zeta before Alpha: alike in score, episodes and day.
        Assert.Equal([ZetaTie, AlphaTie], Day(2025, 9, 14).Anime.Select(a => a.AnimeId));
        Assert.Equal(ZetaTie, years[2025].BiggestBinge.AnimeId);

        // The removed anime was all I watched on 1 November 2024 and 1 April 2025.
        Assert.DoesNotContain(years.Values.SelectMany(y => y.Days).SelectMany(d => d.Anime), a => a.AnimeId == RemovedShow);
        Assert.DoesNotContain(years[2024].Days, d => d.Date == new DateOnly(2024, 11, 1));
        Assert.DoesNotContain(years[2025].Days, d => d.Date == new DateOnly(2025, 4, 1));

        // Each side of two New Year midnights in Helsinki.
        Assert.Equal(PausedShow, Assert.Single(Day(2024, 12, 31).Anime).AnimeId);
        Assert.Equal(PausedShow, Assert.Single(Day(2026, 1, 1).Anime).AnimeId);

        // Every status counts: Completed, Watching, Rewatching, On hold, Dropped and Plan to watch.
        Assert.Equal(
            [OldShow, NewShow, RewatchedShow, PausedShow, DroppedShow, PlannedShow, ZetaTie, AlphaTie],
            years.Values.SelectMany(y => y.Days).SelectMany(d => d.Anime).Select(a => a.AnimeId).Distinct().Order());

        // The miss-click to 13 counts only the two episodes it ended on.
        Assert.Equal([new RecapEpisodeRunDto(4, 5)], Assert.Single(Day(2026, 1, 17).Anime).Runs);

        // The first rewatch ends and the second begins on one day: two runs, the first finishing it.
        var rewatchDay = Assert.Single(Day(2026, 2, 1).Anime);
        Assert.Equal([new RecapEpisodeRunDto(6, 12), new RecapEpisodeRunDto(1, 2)], rewatchDay.Runs);
        Assert.True(rewatchDay.Finished);
    }

    private static ProfileWatchingDaysService ProfileService(AnimeTrackerDbContext db) =>
        new(new UserAnimeEntryRepository(db), new ActivityLogRepository(db), new TopAnimeSelectionRepository(db), Helsinki);

    private static RecapService RecapService(AnimeTrackerDbContext db) =>
        new(new UserAnimeEntryRepository(db), new ActivityLogRepository(db), new TopAnimeSelectionRepository(db), Helsinki);

    private static async Task<AnimeTrackerDbContext> SeedAsync()
    {
        var db = new AnimeTrackerDbContext(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

        var anime = new Dictionary<int, AnimeMetadata>();
        void AddAnime(int id, string title, DateOnly airedFrom, int totalEpisodes) =>
            anime[id] = new AnimeMetadata
            {
                Id = id, Title = title, AiredFrom = airedFrom, TotalEpisodes = totalEpisodes, MediaType = "tv",
                PictureUrl = $"https://img.test/{id}.jpg",
            };

        AddAnime(OldShow, "Old Show", new DateOnly(2013, 4, 5), 26);
        AddAnime(NewShow, "New Show", new DateOnly(2026, 1, 8), 12);
        AddAnime(RewatchedShow, "Rewatched Show", new DateOnly(2020, 10, 1), 12);
        AddAnime(RemovedShow, "Removed Show", new DateOnly(2024, 4, 1), 12);
        AddAnime(PausedShow, "Paused Show", new DateOnly(2019, 7, 1), 24);
        AddAnime(DroppedShow, "Dropped Show", new DateOnly(2024, 10, 1), 12);
        AddAnime(PlannedShow, "Planned Show", new DateOnly(2023, 1, 1), 13);
        AddAnime(ZetaTie, "Zeta Tie", new DateOnly(2025, 7, 1), 12);
        AddAnime(AlphaTie, "Alpha Tie", new DateOnly(2025, 7, 1), 12);
        AddAnime(NeverWatched, "Never Watched", new DateOnly(2022, 1, 1), 12);
        db.AnimeMetadata.AddRange(anime.Values);

        UserAnimeEntry Entry(int id, WatchStatus status, int? score, int episodesWatched) =>
            new() { AnimeId = id, Anime = anime[id], Status = status, MyScore = score, EpisodesWatched = episodesWatched };

        // RemovedShow has no entry: it has left my list, and only its metadata and log rows remain.
        db.UserAnimeEntries.AddRange(
            Entry(OldShow, WatchStatus.Completed, 8, 26),
            Entry(NewShow, WatchStatus.Watching, 7, 6),
            Entry(RewatchedShow, WatchStatus.Rewatching, 10, 2),
            Entry(PausedShow, WatchStatus.OnHold, 6, 6),
            Entry(DroppedShow, WatchStatus.Dropped, 4, 3),
            Entry(PlannedShow, WatchStatus.PlanToWatch, null, 1),
            Entry(ZetaTie, WatchStatus.Completed, 9, 6),
            Entry(AlphaTie, WatchStatus.Completed, 9, 6),
            Entry(NeverWatched, WatchStatus.Completed, 9, 12));

        // Zeta above Alpha among my 9s. Their titles run the other way.
        db.TopAnimeSelections.AddRange(
            new TopAnimeSelection { AnimeId = ZetaTie, Position = 0 },
            new TopAnimeSelection { AnimeId = AlphaTie, Position = 1 });

        ActivityLog Episodes(int id, DateTimeOffset at, int from, int to) =>
            new()
            {
                AnimeId = id, Anime = anime[id], Timestamp = at, ChangeType = ActivityChangeType.EpisodeIncremented,
                ChangeDetail = ActivityDetail.Episode(to), PreviousEpisodesWatched = from,
            };

        ActivityLog Row(int id, DateTimeOffset at, ActivityChangeType type, string detail) =>
            new() { AnimeId = id, Anime = anime[id], Timestamp = at, ChangeType = type, ChangeDetail = detail };

        ActivityLog Status(int id, DateTimeOffset at, WatchStatus from, WatchStatus to) =>
            Row(id, at, ActivityChangeType.StatusChanged, ActivityDetail.StatusChange(from, to));

        // Added in log order, so the ids the store gives them follow it, as a database's do.
        db.ActivityLogs.AddRange(
            // 2024
            Episodes(RewatchedShow, At(2024, 2, 10, 9), 0, 6),
            Episodes(RewatchedShow, At(2024, 2, 10, 18), 6, 12),
            Status(RewatchedShow, At(2024, 2, 10, 18), WatchStatus.Watching, WatchStatus.Completed),
            Episodes(PausedShow, At(2024, 6, 15), 0, 2),
            Episodes(DroppedShow, At(2024, 10, 5), 0, 2),
            Episodes(RemovedShow, At(2024, 11, 1), 0, 4),
            // 21:59 UTC on 31 December 2024 is 23:59 that day in Helsinki: still 2024.
            Episodes(PausedShow, new DateTimeOffset(2024, 12, 31, 21, 59, 0, TimeSpan.Zero), 2, 4),

            // 2025
            Episodes(DroppedShow, At(2025, 1, 3), 2, 3),
            Status(DroppedShow, At(2025, 1, 4), WatchStatus.Watching, WatchStatus.Dropped),
            Episodes(RemovedShow, At(2025, 4, 1), 4, 8),
            Episodes(PlannedShow, At(2025, 5, 5), 0, 1),
            Status(PlannedShow, At(2025, 5, 6), WatchStatus.Watching, WatchStatus.PlanToWatch),
            // The rewatch begins: one edit moves it to Rewatching and resets the count.
            Episodes(RewatchedShow, At(2025, 6, 1, 10), 12, 0),
            Status(RewatchedShow, At(2025, 6, 1, 10), WatchStatus.Completed, WatchStatus.Rewatching),
            Episodes(RewatchedShow, At(2025, 6, 1, 15), 0, 3),
            Episodes(RewatchedShow, At(2025, 6, 2), 3, 5),
            Row(RemovedShow, At(2025, 8, 1), ActivityChangeType.Removed, ActivityDetail.Removed),
            Episodes(ZetaTie, At(2025, 9, 14, 10), 0, 6),
            Episodes(AlphaTie, At(2025, 9, 14, 11), 0, 6),
            // 22:30 UTC on 31 December 2025 is 00:30 on 1 January 2026 in Helsinki: already 2026.
            Episodes(PausedShow, new DateTimeOffset(2025, 12, 31, 22, 30, 0, TimeSpan.Zero), 4, 6),

            // 2026
            Episodes(NewShow, At(2026, 1, 10), 0, 3),
            // A miss-click to 13, lowered to 5 a minute later.
            Episodes(NewShow, At(2026, 1, 17, 18), 3, 13),
            Episodes(NewShow, At(2026, 1, 17, 18).AddMinutes(1), 13, 5),
            // The rewatch finishes, and the next one begins the same day.
            Episodes(RewatchedShow, At(2026, 2, 1, 9), 5, 12),
            Status(RewatchedShow, At(2026, 2, 1, 9), WatchStatus.Rewatching, WatchStatus.Completed),
            Episodes(RewatchedShow, At(2026, 2, 1, 12), 12, 0),
            Status(RewatchedShow, At(2026, 2, 1, 12), WatchStatus.Completed, WatchStatus.Rewatching),
            Episodes(RewatchedShow, At(2026, 2, 1, 15), 0, 2),
            // The 2013 anime: 14 episodes on 2 March, the most of one anime on one day in 2026.
            Episodes(OldShow, At(2026, 3, 2, 9), 0, 4),
            Episodes(NewShow, At(2026, 3, 2, 12), 5, 6),
            Episodes(OldShow, At(2026, 3, 2, 13), 4, 9),
            Episodes(OldShow, At(2026, 3, 2, 17), 9, 14),
            Row(OldShow, At(2026, 3, 2, 17), ActivityChangeType.ScoreChanged, ActivityDetail.Score(8)),
            Episodes(OldShow, At(2026, 3, 5), 14, 26));

        await db.SaveChangesAsync();
        return db;
    }
}
