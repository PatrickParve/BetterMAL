using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Tests.Data.Repositories;

// log-only-my-own-edits (design D5): the log holds only changes made in the
// app, so GetEpisodeProgressInRangeAsync returns every episode row in range
// with no filter of its own.
public class ActivityLogRepositoryTests
{
    private static AnimeTrackerDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static ActivityLog EpisodeRow(int animeId, DateTimeOffset timestamp) => new()
    {
        AnimeId = animeId,
        Timestamp = timestamp,
        ChangeType = ActivityChangeType.EpisodeIncremented,
        ChangeDetail = "Episode 5",
    };

    [Fact]
    public async Task GetEpisodeProgressInRangeReturnsEveryEpisodeRowInRangeAndNothingElse()
    {
        using var db = CreateDb();
        var anime = new AnimeMetadata { Id = 1, Title = "Anime 1" };
        db.AnimeMetadata.Add(anime);
        var from = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var to = new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero);
        db.ActivityLogs.AddRange(
            EpisodeRow(1, from.AddDays(1)),
            EpisodeRow(1, from.AddDays(2)),
            EpisodeRow(1, from.AddDays(-1)), // outside the range, before it
            EpisodeRow(1, to), // outside the range, exclusive upper bound
            new ActivityLog { AnimeId = 1, Timestamp = from.AddDays(1), ChangeType = ActivityChangeType.ScoreChanged, ChangeDetail = "Score 8" });
        await db.SaveChangesAsync();

        var rows = await new ActivityLogRepository(db).GetEpisodeProgressInRangeAsync(from, to);

        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal(ActivityChangeType.EpisodeIncremented, r.ChangeType));
    }

    [Fact]
    public async Task GetEpisodeProgressInRangeAlsoReturnsTheRowsThatStartAViewing()
    {
        // The watching days read net gain per viewing: a move to Rewatching and a removal begin a new one.
        using var db = CreateDb();
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "Anime 1" });
        var at = new DateTimeOffset(2026, 1, 5, 12, 0, 0, TimeSpan.Zero);
        ActivityLog Row(int id, ActivityChangeType type, string detail, int minutes) =>
            new() { Id = id, AnimeId = 1, Timestamp = at.AddMinutes(minutes), ChangeType = type, ChangeDetail = detail };
        db.ActivityLogs.AddRange(
            Row(1, ActivityChangeType.EpisodeIncremented, "Episode 3", 0),
            Row(2, ActivityChangeType.StatusChanged, "Completed -> Rewatching", 1),
            Row(3, ActivityChangeType.StatusChanged, "Completed -> Watching", 2), // not a new viewing
            Row(4, ActivityChangeType.StatusChanged, "Watching -> Rewatching", 3),
            Row(5, ActivityChangeType.Removed, "Removed from list", 4),
            Row(6, ActivityChangeType.ScoreChanged, "Score 8", 5),
            Row(7, ActivityChangeType.Completed, "Completed", 6),
            Row(8, ActivityChangeType.Added, "Added as Watching", 7),
            Row(9, ActivityChangeType.StatusChanged, "Completed -> Rewatching", 3 * 24 * 60)); // outside the range
        await db.SaveChangesAsync();

        var rows = await new ActivityLogRepository(db).GetEpisodeProgressInRangeAsync(at.AddDays(-1), at.AddDays(2));

        Assert.Equal([1, 2, 4, 5], rows.Select(r => r.Id));
    }

    [Fact]
    public async Task GetEpisodeProgressInRangeOrdersRowsSharingATimestampById()
    {
        // The watching days merge an anime's increases into runs in this order, so two rows with one
        // timestamp must always come back the same way, whatever order they were stored in.
        using var db = CreateDb();
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "Anime 1" });
        var at = new DateTimeOffset(2026, 1, 5, 12, 0, 0, TimeSpan.Zero);
        db.ActivityLogs.AddRange(
            new ActivityLog { Id = 3, AnimeId = 1, Timestamp = at, ChangeType = ActivityChangeType.EpisodeIncremented, ChangeDetail = "Episode 9" },
            new ActivityLog { Id = 1, AnimeId = 1, Timestamp = at, ChangeType = ActivityChangeType.EpisodeIncremented, ChangeDetail = "Episode 3" },
            new ActivityLog { Id = 2, AnimeId = 1, Timestamp = at, ChangeType = ActivityChangeType.EpisodeIncremented, ChangeDetail = "Episode 6" },
            new ActivityLog { Id = 4, AnimeId = 1, Timestamp = at.AddMinutes(-1), ChangeType = ActivityChangeType.EpisodeIncremented, ChangeDetail = "Episode 1" });
        await db.SaveChangesAsync();

        var rows = await new ActivityLogRepository(db).GetEpisodeProgressInRangeAsync(at.AddDays(-1), at.AddDays(1));

        Assert.Equal([4, 1, 2, 3], rows.Select(r => r.Id));
    }

    [Fact]
    public async Task GetRecentAndGetAllReturnEveryRow()
    {
        using var db = CreateDb();
        var anime = new AnimeMetadata { Id = 1, Title = "Anime 1" };
        db.AnimeMetadata.Add(anime);
        db.ActivityLogs.AddRange(
            new ActivityLog { AnimeId = 1, Timestamp = DateTimeOffset.UtcNow, ChangeType = ActivityChangeType.Added },
            new ActivityLog { AnimeId = 1, Timestamp = DateTimeOffset.UtcNow, ChangeType = ActivityChangeType.ScoreChanged, ChangeDetail = "Score 8" });
        await db.SaveChangesAsync();

        var repository = new ActivityLogRepository(db);
        Assert.Equal(2, (await repository.GetRecentAsync(20)).Count);
        Assert.Equal(2, (await repository.GetAllAsync()).Count);
    }

    [Fact]
    public async Task RowsSavedWithoutSettingEventIdGetDistinctNonEmptyValues()
    {
        using var db = CreateDb();
        var anime = new AnimeMetadata { Id = 1, Title = "Anime 1" };
        db.AnimeMetadata.Add(anime);
        db.ActivityLogs.AddRange(
            new ActivityLog { AnimeId = 1, Timestamp = DateTimeOffset.UtcNow, ChangeType = ActivityChangeType.Added },
            new ActivityLog { AnimeId = 1, Timestamp = DateTimeOffset.UtcNow, ChangeType = ActivityChangeType.Added });
        await db.SaveChangesAsync();

        var rows = await new ActivityLogRepository(db).GetAllAsync();

        Assert.All(rows, r => Assert.NotEqual(Guid.Empty, r.EventId));
        Assert.Equal(2, rows.Select(r => r.EventId).Distinct().Count());
    }

    [Fact]
    public async Task ARowSavedWithAnExplicitEventIdKeepsIt()
    {
        using var db = CreateDb();
        var anime = new AnimeMetadata { Id = 1, Title = "Anime 1" };
        db.AnimeMetadata.Add(anime);
        var eventId = Guid.NewGuid();
        db.ActivityLogs.Add(new ActivityLog { AnimeId = 1, Timestamp = DateTimeOffset.UtcNow, ChangeType = ActivityChangeType.Added, EventId = eventId });
        await db.SaveChangesAsync();

        var row = (await new ActivityLogRepository(db).GetAllAsync()).Single();

        Assert.Equal(eventId, row.EventId);
    }

    // --- 5.2: GetAllOldestFirstAsync (device-transfer's activity-log read) ---

    [Fact]
    public async Task GetAllOldestFirstAsyncOrdersByTimestampAscending()
    {
        using var db = CreateDb();
        var anime = new AnimeMetadata { Id = 1, Title = "Anime 1" };
        db.AnimeMetadata.Add(anime);
        var t1 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var t2 = t1.AddDays(1);
        var t3 = t1.AddDays(2);
        db.ActivityLogs.AddRange(
            new ActivityLog { AnimeId = 1, Timestamp = t3, ChangeType = ActivityChangeType.Added },
            new ActivityLog { AnimeId = 1, Timestamp = t1, ChangeType = ActivityChangeType.Added },
            new ActivityLog { AnimeId = 1, Timestamp = t2, ChangeType = ActivityChangeType.Added });
        await db.SaveChangesAsync();

        var rows = await new ActivityLogRepository(db).GetAllOldestFirstAsync();

        Assert.Equal([t1, t2, t3], rows.Select(r => r.Timestamp));
    }

    [Fact]
    public async Task GetAllOldestFirstAsyncBreaksASharedTimestampByStorageOrder()
    {
        using var db = CreateDb();
        var anime = new AnimeMetadata { Id = 1, Title = "Anime 1" };
        db.AnimeMetadata.Add(anime);
        var timestamp = DateTimeOffset.UtcNow;
        var first = new ActivityLog { AnimeId = 1, Timestamp = timestamp, ChangeType = ActivityChangeType.EpisodeIncremented };
        var second = new ActivityLog { AnimeId = 1, Timestamp = timestamp, ChangeType = ActivityChangeType.ScoreChanged };
        var third = new ActivityLog { AnimeId = 1, Timestamp = timestamp, ChangeType = ActivityChangeType.Completed };
        db.ActivityLogs.AddRange(first, second, third);
        await db.SaveChangesAsync();

        var rows = await new ActivityLogRepository(db).GetAllOldestFirstAsync();

        Assert.Equal([first.Id, second.Id, third.Id], rows.Select(r => r.Id));
    }

    // --- When the log began, and what it says of rewatches (redesign-wrapped-data tasks.md 1.1) ---

    private static readonly DateTimeOffset InThePeriod = new(2026, 8, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset AfterThePeriod = new(2027, 3, 1, 12, 0, 0, TimeSpan.Zero);

    // Every kind of row the log can hold, for two anime that are asked for (1, 2) and one
    // that isn't (3), stored in no order. The rows that say an anime is being rewatched
    // are 4, 6, 9, 11 and 12.
    private static List<ActivityLog> RewatchLog()
    {
        static ActivityLog Row(int id, int animeId, DateTimeOffset at, ActivityChangeType type, string? detail) =>
            new() { Id = id, AnimeId = animeId, Timestamp = at, ChangeType = type, ChangeDetail = detail };
        return
        [
            Row(12, 1, AfterThePeriod, ActivityChangeType.RewatchCountChanged, "Rewatch count 6"),
            Row(11, 2, AfterThePeriod.AddDays(-1), ActivityChangeType.StatusChanged, "Completed -> Rewatching"),
            Row(1, 1, InThePeriod.AddDays(-5), ActivityChangeType.Added, "Added as Rewatching"),
            Row(2, 1, InThePeriod.AddDays(-4), ActivityChangeType.ScoreChanged, "Score 9"),
            Row(3, 1, InThePeriod.AddDays(-3), ActivityChangeType.EpisodeIncremented, "Episode 12"),
            Row(9, 1, InThePeriod, ActivityChangeType.StatusChanged, "OnHold -> Rewatching"), // the second of one instant
            Row(4, 1, InThePeriod, ActivityChangeType.RewatchCountChanged, "Rewatch count 5"), // the first of it
            Row(5, 3, InThePeriod.AddHours(1), ActivityChangeType.StatusChanged, "Completed -> Rewatching"),
            Row(7, 3, InThePeriod.AddHours(1), ActivityChangeType.RewatchCountChanged, "Rewatch count 1"),
            Row(6, 2, InThePeriod.AddHours(-1), ActivityChangeType.StatusChanged, "Completed -> Rewatching"),
            Row(8, 2, InThePeriod.AddHours(2), ActivityChangeType.StatusChanged, "Rewatching -> Completed"),
            Row(10, 2, InThePeriod.AddHours(3), ActivityChangeType.StatusChanged, "Completed -> Watching"),
            Row(13, 2, InThePeriod.AddHours(4), ActivityChangeType.Completed, "Completed"),
            Row(14, 2, InThePeriod.AddHours(5), ActivityChangeType.StatusChanged, null),
            Row(15, 2, InThePeriod.AddHours(6), ActivityChangeType.StartDateChanged, "Start date 2026-08-01"),
            Row(16, 2, InThePeriod.AddHours(7), ActivityChangeType.FinishDateChanged, "Finish date 2026-08-01"),
            Row(17, 2, InThePeriod.AddHours(8), ActivityChangeType.Removed, "Removed from list"),
        ];
    }

    private static async Task<AnimeTrackerDbContext> SeedRewatchLogAsync()
    {
        var db = CreateDb();
        db.AnimeMetadata.AddRange(Enumerable.Range(1, 3).Select(id => new AnimeMetadata { Id = id, Title = $"Anime {id}" }));
        db.ActivityLogs.AddRange(RewatchLog());
        await db.SaveChangesAsync();
        return db;
    }

    [Fact]
    public async Task AnEmptyLogHasNoFirstTimestamp()
    {
        using var db = CreateDb();

        Assert.Null(await new ActivityLogRepository(db).GetFirstTimestampAsync());
    }

    [Fact]
    public async Task TheFirstTimestampIsTheEarliestRecordsWhateverItsKind()
    {
        using var db = await SeedRewatchLogAsync();

        Assert.Equal(InThePeriod.AddDays(-5), await new ActivityLogRepository(db).GetFirstTimestampAsync()); // an Added row
    }

    [Fact]
    public async Task RewatchRecordsAreTheAskedAnimesMovesToRewatchingAndCountsOldestFirst()
    {
        using var db = await SeedRewatchLogAsync();

        var rows = await new ActivityLogRepository(db).GetRewatchRecordsAsync([1, 2]);

        // 4 before 9: rows of one instant come in the order they were stored. 11 and 12 are
        // from after the 2026 period. Nothing of anime 3, and no other kind of row.
        Assert.Equal([6, 4, 9, 11, 12], rows.Select(r => r.Id));
        Assert.Equal(
            ["Completed -> Rewatching", "Rewatch count 5", "OnHold -> Rewatching", "Completed -> Rewatching", "Rewatch count 6"],
            rows.Select(r => r.ChangeDetail));
    }

    [Fact]
    public async Task AskingForNoAnimeGivesNoRewatchRecord()
    {
        using var db = await SeedRewatchLogAsync();

        Assert.Empty(await new ActivityLogRepository(db).GetRewatchRecordsAsync([]));
    }

    [Fact]
    public async Task ADoubleThatHandsOutTheWholeLogAnswersBothReadsAsTheRepositoryDoes()
    {
        // The interface's default implementations, which the test doubles use.
        using var db = await SeedRewatchLogAsync();
        var repository = new ActivityLogRepository(db);
        IActivityLogRepository wholeLog = new WholeLogOnly(RewatchLog().OrderBy(l => l.Timestamp).ThenBy(l => l.Id).ToList());

        Assert.Equal(await repository.GetFirstTimestampAsync(), await wholeLog.GetFirstTimestampAsync());
        Assert.Equal(
            (await repository.GetRewatchRecordsAsync([1, 2])).Select(r => r.Id),
            (await wholeLog.GetRewatchRecordsAsync([1, 2])).Select(r => r.Id));
        Assert.Null(await ((IActivityLogRepository)new WholeLogOnly([])).GetFirstTimestampAsync());
    }

    // --- What I watched is counted from ----------------------------------------------------------

    [Fact]
    public async Task WatchRecordsAreTheCountsCompletionsRemovalsAndMovesToRewatchingOfEveryAnimeOldestFirst()
    {
        using var db = await SeedRewatchLogAsync();

        var rows = await new ActivityLogRepository(db).GetWatchRecordsAsync();

        // 3 is a count change, 13 a completion, 17 a removal, and 6, 9, 5 and 11 moves to
        // Rewatching. Every other kind is left out, a status change to anything else included.
        Assert.Equal([3, 6, 9, 5, 13, 17, 11], rows.Select(r => r.Id));
    }

    [Fact]
    public async Task WatchRecordsSharingATimestampComeById()
    {
        // Each day is read from its first record to its last, so the order within one instant is fixed.
        using var db = CreateDb();
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "Anime 1" });
        var at = new DateTimeOffset(2026, 1, 5, 12, 0, 0, TimeSpan.Zero);
        db.ActivityLogs.AddRange(
            new ActivityLog { Id = 3, AnimeId = 1, Timestamp = at, ChangeType = ActivityChangeType.Completed, ChangeDetail = "Completed" },
            new ActivityLog { Id = 1, AnimeId = 1, Timestamp = at, ChangeType = ActivityChangeType.EpisodeIncremented, ChangeDetail = "Episode 3" },
            new ActivityLog { Id = 2, AnimeId = 1, Timestamp = at, ChangeType = ActivityChangeType.EpisodeIncremented, ChangeDetail = "Episode 6" },
            new ActivityLog { Id = 4, AnimeId = 1, Timestamp = at.AddMinutes(-1), ChangeType = ActivityChangeType.Removed });
        await db.SaveChangesAsync();

        var rows = await new ActivityLogRepository(db).GetWatchRecordsAsync();

        Assert.Equal([4, 1, 2, 3], rows.Select(r => r.Id));
    }

    [Fact]
    public async Task ADoubleThatHandsOutTheWholeLogAnswersTheWatchReadAsTheRepositoryDoes()
    {
        using var db = await SeedRewatchLogAsync();
        IActivityLogRepository wholeLog = new WholeLogOnly(RewatchLog().OrderBy(l => l.Timestamp).ThenBy(l => l.Id).ToList());

        Assert.Equal(
            (await new ActivityLogRepository(db).GetWatchRecordsAsync()).Select(r => r.Id),
            (await wholeLog.GetWatchRecordsAsync()).Select(r => r.Id));
    }

    private sealed class WholeLogOnly(List<ActivityLog> oldestFirst) : IActivityLogRepository
    {
        public Task<List<ActivityLog>> GetAllOldestFirstAsync(CancellationToken ct = default) => Task.FromResult(oldestFirst);
        public Task<List<ActivityLog>> GetRecentAsync(int count, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<ActivityLog>> GetSinceAsync(DateTimeOffset cutoffUtc, int maxRows, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<List<ActivityLog>> GetAllAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<ActivityLog>> GetEpisodeProgressInRangeAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }
}
