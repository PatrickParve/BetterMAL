using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Entries;
using AnimeTracker.Api.Services.Profile;
using AnimeTracker.Api.Services.Recap;
using AnimeTracker.Api.Services.Scheduling;

namespace AnimeTracker.Api.Tests.Services.Profile;

// ProfileWatchingDaysService (taste-stats "A year's watching days across my whole list" and
// "The years the profile offers", add-profile-watching-calendar task 1.3). The read may use my
// list's lean read, my stored ranking and the log's watch records; every other repository call
// throws, so a read that reached for anything else (MyAnimeList and AniList are not even
// constructor arguments here) fails loudly. Days follow the recap tests' fixed-zone converter,
// UTC unless a test says otherwise.
public class ProfileWatchingDaysServiceTests
{
    private static readonly IBroadcastLocalTimeConverter Utc = new FixedOffsetLocalTimeConverter(TimeSpan.Zero);

    private static UserAnimeEntry Entry(
        int id, WatchStatus status = WatchStatus.Completed, string? englishTitle = null, DateOnly? airedFrom = null,
        int? totalEpisodes = null) =>
        new()
        {
            AnimeId = id,
            Anime = new AnimeMetadata
            {
                Id = id,
                Title = $"Anime {id:D3}",
                EnglishTitle = englishTitle,
                PictureUrl = $"https://img.test/{id}.jpg",
                AiredFrom = airedFrom,
                TotalEpisodes = totalEpisodes,
            },
            Status = status,
        };

    private static DateTimeOffset At(int year, int month, int day, int hour = 12) => new(year, month, day, hour, 0, 0, TimeSpan.Zero);

    private static ActivityLog Episodes(int animeId, DateTimeOffset at, int from, int to) =>
        new()
        {
            AnimeId = animeId,
            Timestamp = at,
            ChangeType = ActivityChangeType.EpisodeIncremented,
            ChangeDetail = ActivityDetail.Episode(to),
            PreviousEpisodesWatched = from,
        };

    private static ActivityLog Row(int animeId, DateTimeOffset at, ActivityChangeType type, string detail) =>
        new() { AnimeId = animeId, Timestamp = at, ChangeType = type, ChangeDetail = detail };

    private static Task<ProfileWatchingDaysDto> ReadAsync(
        List<UserAnimeEntry> entries, List<ActivityLog> log, IBroadcastLocalTimeConverter? localTime = null) =>
        new ProfileWatchingDaysService(
                new FakeUserAnimeEntryRepository(entries), new FakeActivityLogRepository(log),
                new FakeTopAnimeSelectionRepository(), localTime ?? Utc)
            .GetWatchingDaysAsync(CancellationToken.None);

    [Fact]
    public async Task AnAnimeThatAiredYearsAgoCountsOnTheDayIWatchedIt()
    {
        // It aired in 2013; on 4 May 2026 I raised it from 0 to 6 in three edits.
        List<UserAnimeEntry> entries = [Entry(1, airedFrom: new DateOnly(2013, 4, 6), totalEpisodes: 25)];
        List<ActivityLog> log =
        [
            Episodes(1, At(2026, 5, 4, 10), 0, 2),
            Episodes(1, At(2026, 5, 4, 12), 2, 4),
            Episodes(1, At(2026, 5, 4, 14), 4, 6),
        ];

        var dto = await ReadAsync(entries, log);

        var year = Assert.Single(dto.Years);
        Assert.Equal(2026, year.Year);
        var day = Assert.Single(year.WatchingDays.Days);
        Assert.Equal(new DateOnly(2026, 5, 4), day.Date);
        var anime = Assert.Single(day.Anime);
        Assert.Equal(1, anime.AnimeId);
        Assert.Equal(6, anime.Episodes);
        Assert.Equal([new RecapEpisodeRunDto(1, 6)], anime.Runs);
    }

    [Fact]
    public async Task AnAnimeNowDroppedAndOneNowPlanToWatchStillCount()
    {
        // I watched 3 episodes of one before dropping it, and 2 of the other before moving it back to Plan to watch.
        List<UserAnimeEntry> entries = [Entry(1, WatchStatus.Dropped), Entry(2, WatchStatus.PlanToWatch)];
        List<ActivityLog> log = [Episodes(1, At(2026, 6, 1), 0, 3), Episodes(2, At(2026, 6, 2), 0, 2)];

        var dto = await ReadAsync(entries, log);

        var days = Assert.Single(dto.Years).WatchingDays.Days;
        Assert.Equal([new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 2)], days.Select(d => d.Date));
        var dropped = Assert.Single(days[0].Anime);
        Assert.Equal((1, 3), (dropped.AnimeId, dropped.Episodes));
        var planned = Assert.Single(days[1].Anime);
        Assert.Equal((2, 2), (planned.AnimeId, planned.Episodes));
    }

    [Fact]
    public async Task ADayBelongsToItsOwnYear()
    {
        // An episode on every day from 30 December 2025 to 2 January 2026, and on no day either side.
        List<UserAnimeEntry> entries = [Entry(1)];
        List<ActivityLog> log =
        [
            Episodes(1, At(2025, 12, 30), 0, 1),
            Episodes(1, At(2025, 12, 31), 1, 2),
            Episodes(1, At(2026, 1, 1), 2, 3),
            Episodes(1, At(2026, 1, 2), 3, 4),
        ];

        var dto = await ReadAsync(entries, log);

        Assert.Equal([2025, 2026], dto.Years.Select(y => y.Year));
        Assert.Equal(new RecapStreakDto(2, new DateOnly(2025, 12, 30), new DateOnly(2025, 12, 31)), dto.Years[0].WatchingDays.LongestStreak);
        Assert.Equal(new RecapStreakDto(2, new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 2)), dto.Years[1].WatchingDays.LongestStreak);
    }

    [Fact]
    public async Task ARemovedAnimeTakesNoPart()
    {
        // Anime 9 was all I watched on 3 March, and has since left my list: only its log rows remain.
        List<UserAnimeEntry> entries = [Entry(1)];
        List<ActivityLog> log =
        [
            Episodes(9, At(2026, 3, 3), 0, 5),
            Episodes(1, At(2026, 3, 4), 0, 2),
            Row(9, At(2026, 4, 1), ActivityChangeType.Removed, ActivityDetail.Removed),
        ];

        var dto = await ReadAsync(entries, log);

        var days = Assert.Single(dto.Years).WatchingDays.Days;
        Assert.Equal([new DateOnly(2026, 3, 4)], days.Select(d => d.Date));
        Assert.DoesNotContain(days.SelectMany(d => d.Anime), a => a.AnimeId == 9);
        Assert.DoesNotContain(dto.Items, i => i.AnimeId == 9);
    }

    [Fact]
    public async Task AYearWithoutAWatchingDayIsSkipped()
    {
        List<UserAnimeEntry> entries = [Entry(1), Entry(2)];
        List<ActivityLog> log = [Episodes(1, At(2024, 7, 1), 0, 3), Episodes(2, At(2026, 2, 1), 0, 2)];

        var dto = await ReadAsync(entries, log);

        Assert.Equal([2024, 2026], dto.Years.Select(y => y.Year));
    }

    [Fact]
    public async Task AYearOfScoreChangesAloneIsNotOffered()
    {
        List<UserAnimeEntry> entries = [Entry(1), Entry(2)];
        List<ActivityLog> log =
        [
            Row(1, At(2023, 3, 1), ActivityChangeType.ScoreChanged, ActivityDetail.Score(8)),
            Row(1, At(2023, 5, 1), ActivityChangeType.StatusChanged, ActivityDetail.StatusChange(WatchStatus.Watching, WatchStatus.Completed)),
            Episodes(2, At(2024, 1, 10), 0, 1),
        ];

        var dto = await ReadAsync(entries, log);

        Assert.Equal([2024], dto.Years.Select(y => y.Year));
    }

    [Fact]
    public async Task AYearOfCorrectionsThatCancelOutIsNotOffered()
    {
        // 2025's only progress rows: a miss-click raised 4 to 5 and was lowered back a minute later.
        List<UserAnimeEntry> entries = [Entry(1), Entry(2)];
        List<ActivityLog> log =
        [
            Episodes(1, At(2024, 6, 1), 0, 4),
            Episodes(1, At(2025, 3, 10), 4, 5),
            Episodes(1, At(2025, 3, 10).AddMinutes(1), 5, 4),
            Episodes(2, At(2026, 1, 5), 0, 1),
        ];

        var dto = await ReadAsync(entries, log);

        Assert.Equal([2024, 2026], dto.Years.Select(y => y.Year));
    }

    [Fact]
    public async Task AnEpisodeTakenBackInTheNewYearIsGoneFromTheOldYear()
    {
        // Episode 11 on 30 December, episode 12 on 31 December, and 12 taken back on 2 January.
        List<ActivityLog> log =
        [
            Episodes(1, At(2026, 12, 30), 10, 11),
            Episodes(1, At(2026, 12, 31), 11, 12),
            Episodes(1, At(2027, 1, 2), 12, 11),
        ];

        var dto = await ReadAsync([Entry(1)], log);

        var year = Assert.Single(dto.Years);
        Assert.Equal(2026, year.Year);
        var day = Assert.Single(year.WatchingDays.Days);
        Assert.Equal((new DateOnly(2026, 12, 30), 1), (day.Date, day.Episodes));
    }

    [Fact]
    public async Task AYearWhoseEpisodesWereAllTakenBackIsNotOffered()
    {
        // 2026's only episode was marked on 31 December and taken back on 2 January 2027.
        List<ActivityLog> log =
        [
            Episodes(2, At(2025, 6, 1), 0, 1),
            Episodes(1, At(2026, 12, 31), 0, 1),
            Episodes(1, At(2027, 1, 2), 1, 0),
        ];

        var dto = await ReadAsync([Entry(1), Entry(2)], log);

        Assert.Equal([2025], dto.Years.Select(y => y.Year));
        Assert.Equal([2], dto.Items.Select(i => i.AnimeId));
    }

    [Fact]
    public async Task AnEmptyLogGivesNoYearsAndNoItems()
    {
        var dto = await ReadAsync([Entry(1), Entry(2, WatchStatus.PlanToWatch)], []);

        Assert.Empty(dto.Years);
        Assert.Empty(dto.Items);
    }

    [Fact]
    public async Task ARowLateOn31DecemberLocalTimeLandsInThatYear()
    {
        // In a zone five hours behind UTC, 23:30 on 31 December 2025 is 04:30 on 1 January 2026 UTC.
        var fiveHoursBehind = TimeSpan.FromHours(-5);
        var lateOnNewYearsEve = new DateTimeOffset(2025, 12, 31, 23, 30, 0, fiveHoursBehind);
        Assert.Equal(2026, lateOnNewYearsEve.UtcDateTime.Year);

        var dto = await ReadAsync([Entry(1)], [Episodes(1, lateOnNewYearsEve, 0, 2)], new FixedOffsetLocalTimeConverter(fiveHoursBehind));

        var year = Assert.Single(dto.Years);
        Assert.Equal(2025, year.Year);
        Assert.Equal(new DateOnly(2025, 12, 31), Assert.Single(year.WatchingDays.Days).Date);
    }

    [Fact]
    public async Task ARowEarlyOn1JanuaryInHelsinkiLandsInTheNewYear()
    {
        // The app's own converter: 22:30 UTC on 31 December 2025 is 00:30 on 1 January 2026 in Helsinki.
        var justAfterMidnight = new DateTimeOffset(2025, 12, 31, 22, 30, 0, TimeSpan.Zero);

        var dto = await ReadAsync([Entry(1)], [Episodes(1, justAfterMidnight, 0, 2)], new BroadcastLocalTimeConverter());

        var year = Assert.Single(dto.Years);
        Assert.Equal(2026, year.Year);
        Assert.Equal(new DateOnly(2026, 1, 1), Assert.Single(year.WatchingDays.Days).Date);
    }

    [Fact]
    public async Task YearsGoOutOldestFirstFromOneReadOfTheLog()
    {
        List<UserAnimeEntry> entries = [Entry(1), Entry(2), Entry(3)];
        var log = new FakeActivityLogRepository(
        [
            Episodes(3, At(2026, 8, 1), 0, 1),
            Episodes(1, At(2024, 8, 1), 0, 1),
            Episodes(2, At(2025, 8, 1), 0, 1),
        ]);
        var service = new ProfileWatchingDaysService(new FakeUserAnimeEntryRepository(entries), log, new FakeTopAnimeSelectionRepository(), Utc);

        var dto = await service.GetWatchingDaysAsync(CancellationToken.None);

        Assert.Equal([2024, 2025, 2026], dto.Years.Select(y => y.Year));
        Assert.Equal(1, log.ReadCount);
    }

    [Fact]
    public async Task ItemsHoldExactlyTheAnimeTheDaysNameEachOnce()
    {
        // Anime 1 is named on three days, anime 3 on one. Anime 2 and 4 are on my list but were never
        // watched in the app, and anime 9, watched once, has left the list.
        List<UserAnimeEntry> entries =
        [
            Entry(3),
            Entry(1, englishTitle: "First"),
            Entry(2),
            Entry(4, WatchStatus.PlanToWatch),
        ];
        List<ActivityLog> log =
        [
            Episodes(1, At(2025, 5, 1), 0, 1),
            Episodes(3, At(2025, 5, 2), 0, 2),
            Episodes(1, At(2026, 5, 1), 1, 2),
            Episodes(1, At(2026, 5, 2), 2, 3),
            Episodes(9, At(2026, 5, 3), 0, 1),
        ];

        var dto = await ReadAsync(entries, log);

        Assert.Equal(
            [
                new WatchingDayItemDto(1, "Anime 001", "First", "https://img.test/1.jpg"),
                new WatchingDayItemDto(3, "Anime 003", null, "https://img.test/3.jpg"),
            ],
            dto.Items);
    }

    // The collaborators the read may use. Anything beyond them throws.

    private sealed class FakeUserAnimeEntryRepository(List<UserAnimeEntry> entries) : IUserAnimeEntryRepository
    {
        public Task<UserAnimeEntry?> GetByAnimeIdAsync(int animeId, CancellationToken ct = default) => throw new NotImplementedException();

        // The list's lean read is the one a list or aggregate page uses (ListViewReadParityTests), so the
        // full read throws.
        public Task<List<UserAnimeEntry>> GetAllAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<UserAnimeEntry>> GetAllForListViewAsync(CancellationToken ct = default) => Task.FromResult(entries);

        public Task<(int PendingCount, int HeldCount, DateTimeOffset? LastSyncedAt)> GetSyncStatusAsync(CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private sealed class FakeTopAnimeSelectionRepository : ITopAnimeSelectionRepository
    {
        public Task<List<int>> GetOrderedAnimeIdsAsync(CancellationToken ct = default) => Task.FromResult(new List<int>());
        public Task ReplaceOrderAsync(IReadOnlyList<int> editedIds, CancellationToken ct = default) => throw new NotImplementedException();
        public Task ReplaceAllAsync(IReadOnlyList<int> animeIds, DateTimeOffset modifiedAt, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<DateTimeOffset?> GetModifiedAtAsync(CancellationToken ct = default) => throw new NotImplementedException();
    }

    // Answers the watch records read as ActivityLogRepository does: the count changes, the completions
    // and the rows that start a new viewing (leaving the list, or a move to Rewatching), in log order:
    // time, then id. Ids follow the order the rows are given in, as a database's follow the order rows
    // are stored in.
    private sealed class FakeActivityLogRepository : IActivityLogRepository
    {
        private readonly List<ActivityLog> rows;

        public FakeActivityLogRepository(List<ActivityLog> rows)
        {
            for (var i = 0; i < rows.Count; i++)
                rows[i].Id = i + 1;
            this.rows = rows;
        }

        public int ReadCount { get; private set; }

        public Task<List<ActivityLog>> GetWatchRecordsAsync(CancellationToken ct = default)
        {
            ReadCount++;
            return Task.FromResult(rows
                .Where(r => r.ChangeType is ActivityChangeType.EpisodeIncremented
                        or ActivityChangeType.Completed
                        or ActivityChangeType.Removed
                    || ActivityDetail.MovesToRewatching(r))
                .OrderBy(r => r.Timestamp)
                .ThenBy(r => r.Id)
                .ToList());
        }

        public Task<List<ActivityLog>> GetEpisodeProgressInRangeAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<List<ActivityLog>> GetRecentAsync(int count, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<ActivityLog>> GetSinceAsync(DateTimeOffset cutoffUtc, int maxRows, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<ActivityLog>> GetAllAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<ActivityLog>> GetAllOldestFirstAsync(CancellationToken ct = default) => throw new NotImplementedException();
    }

    // The recap tests' fixed-zone converter, with the zone's offset from UTC as a parameter.
    private sealed class FixedOffsetLocalTimeConverter(TimeSpan offset) : IBroadcastLocalTimeConverter
    {
        public DateOnly GetLocalDate(DateTimeOffset instantUtc) => DateOnly.FromDateTime(instantUtc.ToOffset(offset).DateTime);
        public TimeOnly GetLocalTime(DateTimeOffset instantUtc) => TimeOnly.FromDateTime(instantUtc.ToOffset(offset).DateTime);
        public DateTimeOffset LocalMidnightUtc(DateOnly localDate) => new DateTimeOffset(localDate.ToDateTime(TimeOnly.MinValue), offset).ToUniversalTime();
        public DateOnly GetStartOfWeek(DateOnly referenceDate) => throw new NotImplementedException();
        public (DayOfWeek LocalDayOfWeek, TimeOnly LocalTime) ConvertBroadcastSlot(DayOfWeek jstDayOfWeek, TimeOnly jstTime, DateTimeOffset referenceUtc) =>
            throw new NotImplementedException();
    }
}
