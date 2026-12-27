using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Entries;
using AnimeTracker.Api.Services.Ranking;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Sync;
using AnimeTracker.Api.Tests.Services.AppVersion;
using AnimeTracker.Api.Tests.Services.Scheduling;
using AnimeTracker.Api.Tests.Services.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AnimeTracker.Api.Tests.Services.Entries;

// ApplyDates: neither start nor finish date may be set into the future. And the dates an edit
// fills in, which are the app's local day (add-time-zone-setting-and-fix-dates design D5). A test
// that names no zone and no moment runs a minute after midnight in Helsinki.
public class UserAnimeEntryEditServiceDateTests
{
    private static AnimeTrackerDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static UserAnimeEntryEditService CreateService(
        AnimeTrackerDbContext db, IBroadcastLocalTimeConverter? localTimeConverter = null, TimeProvider? clock = null) =>
        new(
            db,
            new FakeEntrySyncScheduler(),
            new FakeEpisodeScheduleService(),
            new FakeNewEntryRefreshTrigger(),
            new AnimeRankingService(new UserAnimeEntryRepository(db), new TopAnimeSelectionRepository(db)),
            localTimeConverter ?? new BroadcastLocalTimeConverter(),
            new FakeServiceScopeFactory(),
            NullLogger<UserAnimeEntryEditService>.Instance,
            clock ?? new SettableClock(LocalDayKit.JustAfterMidnight));

    private static async Task SeedAsync(
        AnimeTrackerDbContext db, int animeId,
        WatchStatus status = WatchStatus.Watching, int episodesWatched = 5,
        DateOnly? startedAt = null, DateOnly? completedAt = null,
        int? totalEpisodes = 24, string? airingStatus = "finished_airing")
    {
        var anime = new AnimeMetadata { Id = animeId, Title = $"Anime {animeId}", TotalEpisodes = totalEpisodes, AiringStatus = airingStatus };
        var entry = new UserAnimeEntry
        {
            AnimeId = animeId,
            Anime = anime,
            Status = status,
            EpisodesWatched = episodesWatched,
            StartedAt = startedAt,
            CompletedAt = completedAt,
        };
        db.AnimeMetadata.Add(anime);
        db.UserAnimeEntries.Add(entry);
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task AFutureStartDateIsRejected()
    {
        using var db = CreateDb();
        await SeedAsync(db, 1);
        var tomorrow = LocalDayKit.Day.AddDays(1);

        var ex = await Assert.ThrowsAsync<EntryEditRejectedException>(() =>
            CreateService(db).UpdateEntryAsync(1, new UserAnimeEntryEditRequest { StartedAt = tomorrow }));

        Assert.Equal("Start date cannot be in the future.", ex.Message);
    }

    [Fact]
    public async Task AFutureFinishDateIsRejected()
    {
        using var db = CreateDb();
        await SeedAsync(db, 1);
        var tomorrow = LocalDayKit.Day.AddDays(1);

        var ex = await Assert.ThrowsAsync<EntryEditRejectedException>(() =>
            CreateService(db).UpdateEntryAsync(1, new UserAnimeEntryEditRequest { CompletedAt = tomorrow }));

        Assert.Equal("Finish date cannot be in the future.", ex.Message);
    }

    [Fact]
    public async Task TodayIsAllowedForBothDates()
    {
        using var db = CreateDb();
        await SeedAsync(db, 1);
        var today = LocalDayKit.Day;

        var result = await CreateService(db).UpdateEntryAsync(
            1, new UserAnimeEntryEditRequest { StartedAt = today, CompletedAt = today });

        Assert.Equal(today, result.StartedAt);
        Assert.Equal(today, result.CompletedAt);
    }

    [Fact]
    public async Task ClearingADateIsNeverRejected()
    {
        using var db = CreateDb();
        await SeedAsync(db, 1);
        var today = LocalDayKit.Day;
        await CreateService(db).UpdateEntryAsync(1, new UserAnimeEntryEditRequest { StartedAt = today });

        var result = await CreateService(db).UpdateEntryAsync(1, new UserAnimeEntryEditRequest { StartedAt = null });

        Assert.Null(result.StartedAt);
    }

    // ApplyEpisodesWatched's started-date fill (design.md D1/D2 of
    // fix-auto-date-fill-and-episode-cap): fills only where the user has said
    // nothing about either date, so it never hands ApplyDates's out-of-order
    // check a pair the user never entered.

    [Fact]
    public async Task FirstEpisodeOfARewatchLeavesBothDatesUntouched()
    {
        using var db = CreateDb();
        var completedAt = new DateOnly(2020, 1, 1);
        await SeedAsync(db, 1, status: WatchStatus.Rewatching, episodesWatched: 0, completedAt: completedAt);

        var result = await CreateService(db).UpdateEntryAsync(1, new UserAnimeEntryEditRequest { EpisodesWatched = 1 });

        Assert.Equal(1, result.EpisodesWatched);
        Assert.Null(result.StartedAt);
        Assert.Equal(completedAt, result.CompletedAt);
    }

    [Fact]
    public async Task BackfillingWithTheEpisodeCountInTheSameSaveEndsWithNoStartDate()
    {
        using var db = CreateDb();
        await SeedAsync(db, 1, status: WatchStatus.PlanToWatch, episodesWatched: 0);
        var finishDate = new DateOnly(2024, 1, 1);

        var result = await CreateService(db).UpdateEntryAsync(
            1, new UserAnimeEntryEditRequest { Status = WatchStatus.Completed, EpisodesWatched = 24, CompletedAt = finishDate });

        Assert.Equal(WatchStatus.Completed, result.Status);
        Assert.Equal(24, result.EpisodesWatched);
        Assert.Equal(finishDate, result.CompletedAt);
        Assert.Null(result.StartedAt);
    }

    [Fact]
    public async Task BackfillingWithoutTouchingEpisodesStillSaves()
    {
        using var db = CreateDb();
        await SeedAsync(db, 1, status: WatchStatus.PlanToWatch, episodesWatched: 0);
        var finishDate = new DateOnly(2024, 1, 1);

        var result = await CreateService(db).UpdateEntryAsync(
            1, new UserAnimeEntryEditRequest { Status = WatchStatus.Completed, CompletedAt = finishDate });

        Assert.Equal(WatchStatus.Completed, result.Status);
        Assert.Equal(24, result.EpisodesWatched);
        Assert.Equal(finishDate, result.CompletedAt);
        Assert.Null(result.StartedAt);
    }

    [Fact]
    public async Task AStartDateSuppliedAlongsideTheFirstEpisodeStandsAsSupplied()
    {
        using var db = CreateDb();
        await SeedAsync(db, 1, status: WatchStatus.Watching, episodesWatched: 0);
        var startDate = new DateOnly(2023, 5, 1);

        var result = await CreateService(db).UpdateEntryAsync(
            1, new UserAnimeEntryEditRequest { EpisodesWatched = 1, StartedAt = startDate });

        Assert.Equal(startDate, result.StartedAt);
    }

    [Fact]
    public async Task FreshEntryWithNoDatesGetsTodayAsStartDate()
    {
        using var db = CreateDb();
        await SeedAsync(db, 1, status: WatchStatus.PlanToWatch, episodesWatched: 0);
        var today = LocalDayKit.Day;

        var result = await CreateService(db).UpdateEntryAsync(1, new UserAnimeEntryEditRequest { EpisodesWatched = 1 });

        Assert.Equal(today, result.StartedAt);
    }

    [Fact]
    public async Task AnExistingStartDateIsNeverOverwrittenByTheFill()
    {
        using var db = CreateDb();
        var startedAt = new DateOnly(2022, 3, 1);
        await SeedAsync(db, 1, status: WatchStatus.Watching, episodesWatched: 0, startedAt: startedAt);

        var result = await CreateService(db).UpdateEntryAsync(1, new UserAnimeEntryEditRequest { EpisodesWatched = 1 });

        Assert.Equal(startedAt, result.StartedAt);
    }

    // The day a date is filled in with, and that of the log record written with it (design D5).

    private static async Task<UserAnimeEntryDto> EditOnTheDayAsync(
        AnimeTrackerDbContext db, string zone, string now, UserAnimeEntryEditRequest request)
    {
        var converter = LocalDayKit.ConverterIn(zone);

        var result = await CreateService(db, converter, new SettableClock(AppTimeZoneKit.Utc(now))).UpdateEntryAsync(1, request);

        var records = await db.ActivityLogs.ToListAsync();
        Assert.NotEmpty(records);
        Assert.All(records, r => Assert.Equal(LocalDayKit.Day, converter.GetLocalDate(r.Timestamp)));
        return result;
    }

    [Theory]
    [MemberData(nameof(LocalDayKit.FirstAndLastMinute), MemberType = typeof(LocalDayKit))]
    public async Task TheLastEpisodeFinishesItOnTheLocalDayOfItsRecord(string zone, string now)
    {
        using var db = CreateDb();
        await SeedAsync(db, 1, episodesWatched: 23);

        var result = await EditOnTheDayAsync(db, zone, now, new UserAnimeEntryEditRequest { EpisodesWatched = 24 });

        Assert.Equal(WatchStatus.Completed, result.Status);
        Assert.Equal(LocalDayKit.Day, result.CompletedAt);
    }

    [Theory]
    [MemberData(nameof(LocalDayKit.FirstAndLastMinute), MemberType = typeof(LocalDayKit))]
    public async Task ChoosingCompletedFinishesItOnTheLocalDayOfItsRecord(string zone, string now)
    {
        using var db = CreateDb();
        await SeedAsync(db, 1);

        var result = await EditOnTheDayAsync(db, zone, now, new UserAnimeEntryEditRequest { Status = WatchStatus.Completed });

        Assert.Equal(WatchStatus.Completed, result.Status);
        Assert.Equal(LocalDayKit.Day, result.CompletedAt);
    }

    [Theory]
    [MemberData(nameof(LocalDayKit.FirstAndLastMinute), MemberType = typeof(LocalDayKit))]
    public async Task AFirstEpisodeStartsItOnTheLocalDayOfItsRecord(string zone, string now)
    {
        using var db = CreateDb();
        await SeedAsync(db, 1, status: WatchStatus.PlanToWatch, episodesWatched: 0);

        var result = await EditOnTheDayAsync(db, zone, now, new UserAnimeEntryEditRequest { EpisodesWatched = 1 });

        Assert.Equal(LocalDayKit.Day, result.StartedAt);
        Assert.Null(result.CompletedAt);
    }

    [Fact]
    public async Task AFilmIsStartedAndFinishedToday()
    {
        using var db = CreateDb();
        await SeedAsync(db, 1, status: WatchStatus.PlanToWatch, episodesWatched: 0, totalEpisodes: 1);

        var result = await CreateService(db).UpdateEntryAsync(1, new UserAnimeEntryEditRequest { EpisodesWatched = 1 });

        Assert.Equal(WatchStatus.Completed, result.Status);
        Assert.Equal(LocalDayKit.Day, result.StartedAt);
        Assert.Equal(LocalDayKit.Day, result.CompletedAt);
    }

    [Fact]
    public async Task ADateAndItsRecordComeFromOneReadOfTheClock()
    {
        using var db = CreateDb();
        await SeedAsync(db, 1);
        // Midnight passes between a first read of the clock and a second one.
        var clock = new MovingClock(AppTimeZoneKit.Utc("2026-09-21T23:59+03:00"));

        var result = await CreateService(db, clock: clock).UpdateEntryAsync(1, new UserAnimeEntryEditRequest { Status = WatchStatus.Completed });

        // Its episodes and the completion.
        var records = await db.ActivityLogs.ToListAsync();
        Assert.Equal(2, records.Count);
        Assert.All(records, r => Assert.Equal(result.CompletedAt, new BroadcastLocalTimeConverter().GetLocalDate(r.Timestamp)));
    }

    // A finish date the edit leaves empty on purpose, as "I don't know" does (design D5, D10).

    [Fact]
    public async Task ChoosingCompletedKeepsAnEmptyFinishDateEmpty()
    {
        using var db = CreateDb();
        await SeedAsync(db, 1);

        var result = await CreateService(db).UpdateEntryAsync(
            1, new UserAnimeEntryEditRequest { Status = WatchStatus.Completed, CompletedAt = null });

        Assert.Equal(WatchStatus.Completed, result.Status);
        Assert.Null(result.CompletedAt);
        Assert.Equal(ActivityChangeType.Completed, (await db.ActivityLogs.SingleAsync()).ChangeType);
    }

    [Fact]
    public async Task TheLastEpisodeKeepsAnEmptyFinishDateEmpty()
    {
        using var db = CreateDb();
        await SeedAsync(db, 1, episodesWatched: 23);

        var result = await CreateService(db).UpdateEntryAsync(
            1, new UserAnimeEntryEditRequest { EpisodesWatched = 24, CompletedAt = null });

        Assert.Equal(WatchStatus.Completed, result.Status);
        Assert.Null(result.CompletedAt);
        Assert.Equal(
            [ActivityChangeType.EpisodeIncremented, ActivityChangeType.Completed],
            (await db.ActivityLogs.OrderBy(l => l.Id).ToListAsync()).Select(l => l.ChangeType));
    }

    [Fact]
    public async Task AnAnimeNotInMyListIsCompletedWithNoDatesAndOneRecord()
    {
        using var db = CreateDb();
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "Anime 1", TotalEpisodes = 24, AiringStatus = "finished_airing" });
        await db.SaveChangesAsync();

        var result = await CreateService(db).UpdateEntryAsync(
            1, new UserAnimeEntryEditRequest { Status = WatchStatus.Completed, CompletedAt = null });

        await AssertCompletedInFullWithNoDatesAsync(db, result, ActivityChangeType.Added);
    }

    [Fact]
    public async Task AnAnimeAtNoEpisodesIsCompletedWithNoDatesAndOneRecord()
    {
        using var db = CreateDb();
        await SeedAsync(db, 1, status: WatchStatus.PlanToWatch, episodesWatched: 0);

        var result = await CreateService(db).UpdateEntryAsync(
            1, new UserAnimeEntryEditRequest { Status = WatchStatus.Completed, CompletedAt = null });

        await AssertCompletedInFullWithNoDatesAsync(db, result, ActivityChangeType.Completed);
    }

    // Both dates have to be in the request, as empty fields: MyAnimeList keeps a date it isn't sent.
    [Theory]
    [InlineData(null)]
    [InlineData(WatchStatus.PlanToWatch)]
    [InlineData(WatchStatus.Rewatching)]
    public async Task IDontKnowSendsMyAnimeListBothDatesEmpty(WatchStatus? statusBefore)
    {
        using var db = CreateDb();
        if (statusBefore is { } status)
            await SeedAsync(db, 1, status: status, episodesWatched: 0);
        else
            db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "Anime 1", TotalEpisodes = 24, AiringStatus = "finished_airing" });
        await db.SaveChangesAsync();

        await CreateService(db).UpdateEntryAsync(
            1, new UserAnimeEntryEditRequest { Status = WatchStatus.Completed, CompletedAt = null });

        var malClient = new FakeHeldChangeMalClient();
        await new EntryPushService(db, malClient, new FakeEntrySyncScheduler(), NullLogger<EntryPushService>.Instance).PushIfPendingAsync(1);

        var sent = Assert.Single(malClient.Updates).ToFormFields().ToDictionary();
        Assert.Equal("completed", sent["status"]);
        Assert.Equal("24", sent["num_watched_episodes"]);
        Assert.Equal("", sent["start_date"]);
        Assert.Equal("", sent["finish_date"]);
    }

    private static async Task AssertCompletedInFullWithNoDatesAsync(
        AnimeTrackerDbContext db, UserAnimeEntryDto result, ActivityChangeType recordedAs)
    {
        Assert.Equal(WatchStatus.Completed, result.Status);
        Assert.Equal(24, result.EpisodesWatched);
        Assert.Null(result.StartedAt);
        Assert.Null(result.CompletedAt);
        Assert.Equal(recordedAs, (await db.ActivityLogs.SingleAsync()).ChangeType);
    }

    // A stored start date can be later than today for a few hours after a move to a time zone
    // further west. Today filled in as the finish date would then be refused as too early.

    [Fact]
    public async Task ChoosingCompletedLeavesTheFinishDateEmptyBeforeAStartDateStillToCome()
    {
        using var db = CreateDb();
        var startedAt = LocalDayKit.Day.AddDays(1);
        await SeedAsync(db, 1, startedAt: startedAt);

        var result = await CreateService(db).UpdateEntryAsync(1, new UserAnimeEntryEditRequest { Status = WatchStatus.Completed });

        Assert.Equal(WatchStatus.Completed, result.Status);
        Assert.Equal(startedAt, result.StartedAt);
        Assert.Null(result.CompletedAt);
    }

    [Fact]
    public async Task TheLastEpisodeLeavesTheFinishDateEmptyBeforeAStartDateStillToCome()
    {
        using var db = CreateDb();
        var startedAt = LocalDayKit.Day.AddDays(1);
        await SeedAsync(db, 1, episodesWatched: 23, startedAt: startedAt);

        var result = await CreateService(db).UpdateEntryAsync(1, new UserAnimeEntryEditRequest { EpisodesWatched = 24 });

        Assert.Equal(WatchStatus.Completed, result.Status);
        Assert.Equal(startedAt, result.StartedAt);
        Assert.Null(result.CompletedAt);
    }

    [Fact]
    public async Task AnEarlierStartDateInTheSameEditLetsTodayBeFilledIn()
    {
        using var db = CreateDb();
        var startedAt = new DateOnly(2015, 4, 1);
        await SeedAsync(db, 1, startedAt: LocalDayKit.Day.AddDays(1));

        var result = await CreateService(db).UpdateEntryAsync(
            1, new UserAnimeEntryEditRequest { Status = WatchStatus.Completed, StartedAt = startedAt });

        Assert.Equal(startedAt, result.StartedAt);
        Assert.Equal(LocalDayKit.Day, result.CompletedAt);
    }

    private sealed class FakeEntrySyncScheduler : IEntrySyncScheduler
    {
        public void ScheduleSync(int animeId) { }
    }

    private sealed class FakeNewEntryRefreshTrigger : INewEntryRefreshTrigger
    {
        public void Enqueue(int animeId) { }
        public Task<IReadOnlyList<int>> WaitAsync(CancellationToken ct) => throw new NotImplementedException();
    }

    private sealed class FakeServiceScopeFactory : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => throw new NotImplementedException();
    }

    private sealed class FakeEpisodeScheduleService : IEpisodeScheduleService
    {
        public Task<ResolvedEpisode?> ResolveOnLocalDateAsync(AnimeMetadata anime, DateOnly localDate, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<DateTimeOffset?> NextAiringInstantAsync(AnimeMetadata anime, DateTimeOffset afterUtc, CancellationToken ct = default) =>
            Task.FromResult<DateTimeOffset?>(null);
        public Task<int?> EpisodesAiredAsOfAsync(AnimeMetadata anime, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            Task.FromResult<int?>(null);
        public Task<Dictionary<int, int>> EpisodesAiredAsOfAsync(IReadOnlyCollection<AnimeMetadata> anime, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<Dictionary<int, int>> EpisodesAiredAsOfAsync(IReadOnlyCollection<int> animeIds, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }
}
