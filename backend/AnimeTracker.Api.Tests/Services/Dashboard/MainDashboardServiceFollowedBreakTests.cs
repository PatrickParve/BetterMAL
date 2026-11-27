using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Dashboard;
using AnimeTracker.Api.Services.Entries;
using AnimeTracker.Api.Services.Scheduling;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Tests.Services.Dashboard;

// main-dashboard "Followed shows airing" (fix-series-links-followed-breaks-and-
// settings-dot design.md D5): a show whose next stored episode airs more than
// 20 days from now is on a break and left out of the section. A show with no
// upcoming row, or one MAL reports as finished, is kept, and the rule touches
// no other section. Run over the real schedule service and an in-memory
// database, so the rule is fed by the real bulk next-instant read. Offsets are
// taken from the moment the rows are seeded; the dashboard reads a few
// milliseconds later, well inside the one-minute margins below.
public class MainDashboardServiceFollowedBreakTests
{
    private static readonly IBroadcastLocalTimeConverter LocalTime = new UtcLocalTimeConverter();

    private static AnimeTrackerDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static UserAnimeEntry Entry(
        int animeId,
        string airingStatus = "currently_airing",
        WatchStatus status = WatchStatus.Completed,
        int episodesWatched = 0,
        string? mediaType = "tv",
        DateOnly? airedFrom = null) => new()
    {
        AnimeId = animeId,
        Status = status,
        EpisodesWatched = episodesWatched,
        Anime = new AnimeMetadata
        {
            Id = animeId,
            Title = $"Anime {animeId}",
            AiringStatus = airingStatus,
            MediaType = mediaType,
            AiredFrom = airedFrom,
        },
    };

    private static EpisodeAiring Row(int animeId, int episode, DateTimeOffset airsAtUtc) =>
        new() { AnimeId = animeId, Episode = episode, AirsAtUtc = airsAtUtc, FetchedAt = DateTimeOffset.UtcNow };

    private static async Task<MainDashboardDto> DashboardFor(
        AnimeTrackerDbContext db, List<UserAnimeEntry> entries, params EpisodeAiring[] rows)
    {
        db.EpisodeAirings.AddRange(rows);
        await db.SaveChangesAsync();
        var scheduleService = new EpisodeScheduleService(new EpisodeAiringRepository(db), LocalTime);
        var service = new MainDashboardService(
            new FakeUserAnimeEntryRepository(entries), scheduleService, new NullAiringWatchStatusService(), LocalTime);
        return await service.GetDashboardAsync();
    }

    // Three episodes aired a week apart, the last 7 days ago, then the next
    // one `untilNext` from now.
    private static EpisodeAiring[] WeeklyRunThenNextIn(int animeId, DateTimeOffset now, TimeSpan untilNext) =>
    [
        Row(animeId, 1, now.AddDays(-21)),
        Row(animeId, 2, now.AddDays(-14)),
        Row(animeId, 3, now.AddDays(-7)),
        Row(animeId, 4, now + untilNext),
    ];

    [Theory]
    [InlineData(42 * 24 * 60, false)]      // One Piece's 3 January gap
    [InlineData(20 * 24 * 60 - 1, true)]   // just inside the threshold
    [InlineData(20 * 24 * 60 + 1, false)]  // just past it
    [InlineData(7 * 24 * 60, true)]        // an ordinary weekly show
    public async Task AShowIsLeftOutOnlyWhileItsNextEpisodeIsMoreThanTwentyDaysAway(int minutesUntilNext, bool listed)
    {
        using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;

        var dashboard = await DashboardFor(db, [Entry(1), Entry(2)],
            [.. WeeklyRunThenNextIn(1, now, TimeSpan.FromMinutes(minutesUntilNext)), .. WeeklyRunThenNextIn(2, now, TimeSpan.FromDays(7))]);

        Assert.Equal(listed, dashboard.CurrentSeason.Any(i => i.AnimeId == 1));
        // The other show, a week from its next episode, is never affected.
        Assert.Contains(dashboard.CurrentSeason, i => i.AnimeId == 2);
    }

    [Fact]
    public async Task AStillAiringShowWithNoUpcomingRowIsKeptHoweverLongAgoItsLastEpisodeAired()
    {
        using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;

        var dashboard = await DashboardFor(db, [Entry(1)],
            Row(1, 1, now.AddDays(-44)), Row(1, 2, now.AddDays(-37)), Row(1, 3, now.AddDays(-30)));

        var item = Assert.Single(dashboard.CurrentSeason);
        Assert.Equal(1, item.AnimeId);
        Assert.Equal(3, item.EpisodesAired);
    }

    [Theory]
    [InlineData(false)]
    // A row still to come more than 20 days out (AniList listing a later
    // screening) must not make a finished title count as on a break.
    [InlineData(true)]
    public async Task AFinishedCurrentSeasonMovieIsKept(bool hasALaterRowStored)
    {
        using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;
        var today = LocalTime.GetLocalDate(now);
        EpisodeAiring[] rows = hasALaterRowStored
            ? [Row(1, 1, LocalTime.LocalMidnightUtc(today)), Row(1, 2, now.AddDays(42))]
            : [Row(1, 1, LocalTime.LocalMidnightUtc(today))];

        var dashboard = await DashboardFor(db,
            [Entry(1, airingStatus: "finished_airing", mediaType: "movie", airedFrom: today)], rows);

        var item = Assert.Single(dashboard.CurrentSeason);
        Assert.Equal(1, item.AnimeId);
        Assert.True(item.FinishedAiring);
    }

    [Fact]
    public async Task AShowWithNoAiringRowsAtAllIsKept()
    {
        using var db = CreateDb();

        var dashboard = await DashboardFor(db, [Entry(1)]);

        var item = Assert.Single(dashboard.CurrentSeason);
        Assert.Equal(1, item.AnimeId);
        Assert.Null(item.EpisodesAired);
    }

    [Fact]
    public async Task AShowOnABreakStillAppearsInCurrentlyWatchingAndAiringToday()
    {
        using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;
        var todayMidnight = LocalTime.LocalMidnightUtc(LocalTime.GetLocalDate(now));

        // Episode 5 aired today, then a 42-day gap before episode 6. Watched 2
        // of the 5 aired, so the entry is behind and stays in Currently
        // watching under that section's own rule.
        var dashboard = await DashboardFor(db,
            [Entry(1, status: WatchStatus.Watching, episodesWatched: 2)],
            Row(1, 1, todayMidnight.AddDays(-28)),
            Row(1, 2, todayMidnight.AddDays(-21)),
            Row(1, 3, todayMidnight.AddDays(-14)),
            Row(1, 4, todayMidnight.AddDays(-7)),
            Row(1, 5, todayMidnight),
            Row(1, 6, now.AddDays(42)));

        Assert.Empty(dashboard.CurrentSeason);

        var watching = Assert.Single(dashboard.CurrentlyWatching);
        Assert.Equal(1, watching.AnimeId);
        Assert.Equal(5, watching.EpisodesAired);
        Assert.Equal(new NextEpisodeEtaDto(42, 0), watching.NextEpisode);

        var airingToday = Assert.Single(dashboard.AiringToday);
        Assert.Equal(1, airingToday.AnimeId);
        Assert.Equal(5, airingToday.EpisodeNumber);
    }

    private sealed class NullAiringWatchStatusService : IAiringWatchStatusService
    {
        public Task SettleAsync(IReadOnlyCollection<UserAnimeEntry> entries, IReadOnlyDictionary<int, int> airedSoFarByAnimeId, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class FakeUserAnimeEntryRepository(List<UserAnimeEntry> entries) : IUserAnimeEntryRepository
    {
        public Task<UserAnimeEntry?> GetByAnimeIdAsync(int animeId, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<List<UserAnimeEntry>> GetAllAsync(CancellationToken ct = default) => Task.FromResult(entries);
        public Task<(int PendingCount, int HeldCount, DateTimeOffset? LastSyncedAt)> GetSyncStatusAsync(CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    // The local zone is UTC, so today's local midnight is today's UTC midnight.
    private sealed class UtcLocalTimeConverter : IBroadcastLocalTimeConverter
    {
        public DateOnly GetStartOfWeek(DateOnly referenceDate) => referenceDate;
        public DateOnly GetLocalDate(DateTimeOffset instantUtc) => DateOnly.FromDateTime(instantUtc.UtcDateTime);
        public TimeOnly GetLocalTime(DateTimeOffset instantUtc) => TimeOnly.FromDateTime(instantUtc.UtcDateTime);
        public DateTimeOffset LocalMidnightUtc(DateOnly localDate) => new(localDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        public (DayOfWeek LocalDayOfWeek, TimeOnly LocalTime) ConvertBroadcastSlot(DayOfWeek jstDayOfWeek, TimeOnly jstTime, DateTimeOffset referenceUtc) =>
            (jstDayOfWeek, jstTime);
    }
}
