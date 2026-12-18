using AnimeTracker.Api.Models;
using Microsoft.EntityFrameworkCore;
using static AnimeTracker.Api.Tests.Services.Profile.ActivityDeletionKit;

namespace AnimeTracker.Api.Tests.Services.Profile;

// The full edit history's rows carry the ids of the log records they stand for
// (delete-edit-history-logs design D3, tasks.md 2.1), read through the real activity-log
// repository: "Episodes 1-12" stands for twelve records, "Completed — Score 8" for two, any
// other row for one, and every stored record is in exactly one row.
public class ProfileServiceActivityHistoryLogIdsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 8, 14, 20, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task AnEpisodeRunCarriesEveryRecordsId()
    {
        using var db = CreateDb();
        await SeedAnimeAsync(db, 1);
        var rows = Enumerable.Range(1, 5).Select(n => Episode(1, T0.AddMinutes(n), n - 1, n)).ToArray();
        await AddInOrderAsync(db, rows);

        var history = await ProfileOver(db).GetActivityHistoryAsync();

        var row = Assert.Single(history);
        Assert.Equal("Episodes 1-5", row.Summary);
        Assert.Equal(rows.Select(r => r.EventId).Order(), row.LogIds.Order());
    }

    [Fact]
    public async Task ACompletionWithItsMergedScoreCarriesBoth()
    {
        using var db = CreateDb();
        await SeedAnimeAsync(db, 1);
        var completed = Completed(1, T0);
        var score = Score(1, T0, 8); // saved together with the completion, so it takes the higher id
        await AddInOrderAsync(db, completed, score);

        var history = await ProfileOver(db).GetActivityHistoryAsync();

        var row = Assert.Single(history);
        Assert.Equal("Completed — Score 8", row.Summary);
        Assert.Equal(2, row.LogIds.Count);
        Assert.Equal(new[] { completed.EventId, score.EventId }.Order(), row.LogIds.Order());
    }

    [Fact]
    public async Task AnyOtherRowCarriesItsOwnRecordsId()
    {
        using var db = CreateDb();
        await SeedAnimeAsync(db, 1, 2, 3);
        ActivityLog[] rows =
        [
            Row(1, T0, ActivityChangeType.Added, "Added as Watching"),
            Row(2, T0.AddMinutes(1), ActivityChangeType.StatusChanged, "Watching -> Dropped"),
            Score(3, T0.AddMinutes(2), 7),
            Row(1, T0.AddMinutes(3), ActivityChangeType.Removed, null),
            Row(2, T0.AddMinutes(4), ActivityChangeType.RewatchCountChanged, "Rewatched 1 time"),
            Episode(3, T0.AddMinutes(5), 4, 3), // a lowering is not part of a run
        ];
        await AddInOrderAsync(db, rows);

        var history = await ProfileOver(db).GetActivityHistoryAsync();

        Assert.Equal(rows.Length, history.Count);
        foreach (var item in history)
            Assert.Single(item.LogIds);
        Assert.Equal(rows.Select(r => r.EventId).Order(), history.SelectMany(i => i.LogIds).Order());
    }

    [Fact]
    public async Task AScoreThatIsNotNextToACompletionStaysItsOwnRow()
    {
        using var db = CreateDb();
        await SeedAnimeAsync(db, 1);
        var completed = Completed(1, T0);
        var score = Score(1, T0.AddHours(2), 8); // well past the merge window
        await AddInOrderAsync(db, completed, score);

        var history = await ProfileOver(db).GetActivityHistoryAsync();

        Assert.Equal(2, history.Count);
        Assert.Equal([score.EventId], history[0].LogIds);
        Assert.Equal([completed.EventId], history[1].LogIds);
    }

    [Fact]
    public async Task AcrossAMixedHistoryEveryStoredRecordsIdIsInExactlyOneRow()
    {
        using var db = CreateDb();
        await SeedAnimeAsync(db, 1, 2, 3);
        var minute = 0;
        DateTimeOffset Next() => T0.AddMinutes(minute++);
        List<ActivityLog> rows = [];

        // anime 1: added, a binge of 6, a gap, 3 more, then a completion with its score
        rows.Add(Row(1, Next(), ActivityChangeType.Added, "Added as Watching"));
        for (var n = 1; n <= 6; n++) rows.Add(Episode(1, Next(), n - 1, n));
        rows.Add(Row(1, Next(), ActivityChangeType.StatusChanged, "Watching -> OnHold"));
        for (var n = 7; n <= 9; n++) rows.Add(Episode(1, Next(), n - 1, n));
        var completionTime = Next();
        rows.Add(Completed(1, completionTime));
        rows.Add(Score(1, completionTime, 9));
        // anime 2 interleaves with anime 3, so their episodes never form a run
        for (var n = 1; n <= 3; n++)
        {
            rows.Add(Episode(2, Next(), n - 1, n));
            rows.Add(Episode(3, Next(), n - 1, n));
        }
        // a miss-click up and a lowering straight after
        rows.Add(Episode(2, Next(), 3, 13));
        rows.Add(Episode(2, Next(), 13, 4));
        // a lone score, a removal and a re-add
        rows.Add(Score(3, Next(), 5));
        rows.Add(Row(3, Next(), ActivityChangeType.Removed, null));
        rows.Add(Row(3, Next(), ActivityChangeType.Added, "Added as PlanToWatch"));
        await AddInOrderAsync(db, [.. rows]);

        var history = await ProfileOver(db).GetActivityHistoryAsync();

        var allIds = history.SelectMany(i => i.LogIds).ToList();
        Assert.Equal(rows.Count, allIds.Count);
        Assert.Equal(allIds.Count, allIds.Distinct().Count());
        Assert.Equal(
            (await db.ActivityLogs.AsNoTracking().Select(l => l.EventId).ToListAsync()).Order(),
            allIds.Order());
        // and the rows really are collapsed: fewer rows than records, so some carry several
        Assert.True(history.Count < rows.Count);
        Assert.Contains(history, i => i.Summary == "Episodes 1-6" && i.LogIds.Count == 6);
        Assert.Contains(history, i => i.Summary == "Completed — Score 9" && i.LogIds.Count == 2);
    }

    [Fact]
    public async Task TheRowsOtherFieldsAreWhatTheyWereBeforeTheIdsWereAdded()
    {
        using var db = CreateDb();
        await SeedAnimeAsync(db, 1);
        var row = Row(1, T0, ActivityChangeType.StatusChanged, "Watching -> Dropped");
        await AddInOrderAsync(db, row);

        var item = Assert.Single(await ProfileOver(db).GetActivityHistoryAsync());

        Assert.Equal(row.Id, item.Id);
        Assert.Equal(T0, item.Timestamp);
        Assert.Equal(1, item.AnimeId);
        Assert.Equal("Anime 1", item.AnimeTitle);
        Assert.Equal(ActivityChangeType.StatusChanged, item.ChangeType);
        Assert.Equal("Watching -> Dropped", item.ChangeDetail);
        Assert.Equal("Watching → Dropped", item.Summary);
    }

    [Fact]
    public async Task AnEmptyLogGivesAnEmptyHistory()
    {
        using var db = CreateDb();

        Assert.Empty(await ProfileOver(db).GetActivityHistoryAsync());
    }
}
