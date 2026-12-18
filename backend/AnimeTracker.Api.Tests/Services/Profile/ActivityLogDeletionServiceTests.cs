using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Profile;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static AnimeTracker.Api.Tests.Services.Profile.ActivityDeletionKit;

namespace AnimeTracker.Api.Tests.Services.Profile;

// ActivityLogDeletionService (delete-edit-history-logs design D4, tasks.md 2.2): deleting
// removes the stored records and remembers their ids in one save, changes the history and
// nothing else, and starts over from a fresh read when another tab or an import deleted one
// of the same records in between.
public class ActivityLogDeletionServiceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 8, 14, 20, 0, 0, TimeSpan.Zero);

    private static async Task<List<Guid>> RememberedAsync(AnimeTrackerDbContext db) =>
        (await db.DeletedActivityLogs.AsNoTracking().Select(d => d.EventId).ToListAsync()).Order().ToList();

    // --- The records go, their ids are remembered ---

    [Fact]
    public async Task TheRecordsGoAndTheirIdsAreRememberedWithNoOtherRecordTouched()
    {
        using var db = CreateDb();
        await SeedAnimeAsync(db, 1, 2);
        ActivityLog[] rows =
        [
            Episode(1, T0, 0, 1), Episode(1, T0.AddMinutes(1), 1, 2), Score(2, T0.AddMinutes(2), 8),
            Row(1, T0.AddMinutes(3), ActivityChangeType.StatusChanged, "Watching -> OnHold"),
        ];
        await AddInOrderAsync(db, rows);
        var before = await db.ActivityLogs.AsNoTracking().OrderBy(l => l.Id).ToListAsync();

        await new ActivityLogDeletionService(db).DeleteAsync([rows[0].EventId, rows[2].EventId]);

        var after = await db.ActivityLogs.AsNoTracking().OrderBy(l => l.Id).ToListAsync();
        Assert.Equal([before[1].Id, before[3].Id], after.Select(l => l.Id));
        foreach (var kept in after)
        {
            var original = before.Single(l => l.Id == kept.Id);
            Assert.Equal((original.EventId, original.Timestamp, original.AnimeId, original.ChangeType, original.ChangeDetail, original.PreviousEpisodesWatched),
                (kept.EventId, kept.Timestamp, kept.AnimeId, kept.ChangeType, kept.ChangeDetail, kept.PreviousEpisodesWatched));
        }
        Assert.Equal(new[] { rows[0].EventId, rows[2].EventId }.Order(), await RememberedAsync(db));
    }

    [Fact]
    public async Task AnIdThatMatchesNothingIsIgnoredAndNotRemembered()
    {
        using var db = CreateDb();
        await SeedAnimeAsync(db, 1);
        var row = Episode(1, T0, 0, 1);
        await AddInOrderAsync(db, row);
        var stranger = Guid.NewGuid();

        await new ActivityLogDeletionService(db).DeleteAsync([stranger, row.EventId]);

        Assert.Empty(await db.ActivityLogs.ToListAsync());
        Assert.Equal([row.EventId], await RememberedAsync(db));
    }

    [Fact]
    public async Task OnlyIdsThatMatchNothingChangesNothingAndFailsNowhere()
    {
        using var db = CreateDb();
        await SeedAnimeAsync(db, 1);
        await AddInOrderAsync(db, Episode(1, T0, 0, 1));

        await new ActivityLogDeletionService(db).DeleteAsync([Guid.NewGuid(), Guid.NewGuid()]);

        Assert.Single(await db.ActivityLogs.ToListAsync());
        Assert.Empty(await RememberedAsync(db));
    }

    [Fact]
    public async Task DeletingTheSameIdsTwiceSucceedsAndRemembersEachOnce()
    {
        using var db = CreateDb();
        await SeedAnimeAsync(db, 1);
        ActivityLog[] rows = [Episode(1, T0, 0, 1), Episode(1, T0.AddMinutes(1), 1, 2), Episode(1, T0.AddMinutes(2), 2, 3)];
        await AddInOrderAsync(db, rows);
        var ids = rows.Take(2).Select(r => r.EventId).ToList();
        var service = new ActivityLogDeletionService(db);

        await service.DeleteAsync(ids);
        await service.DeleteAsync(ids);

        Assert.Equal([rows[2].EventId], await db.ActivityLogs.Select(l => l.EventId).ToListAsync());
        Assert.Equal(ids.Order(), await RememberedAsync(db));
    }

    [Fact]
    public async Task AnIdListedTwiceInOneRequestIsRememberedOnce()
    {
        using var db = CreateDb();
        await SeedAnimeAsync(db, 1);
        var row = Episode(1, T0, 0, 1);
        await AddInOrderAsync(db, row);

        await new ActivityLogDeletionService(db).DeleteAsync([row.EventId, row.EventId]);

        Assert.Equal([row.EventId], await RememberedAsync(db));
    }

    [Fact]
    public async Task AnEmptyListDoesNothing()
    {
        using var db = CreateDb();
        await SeedAnimeAsync(db, 1);
        await AddInOrderAsync(db, Episode(1, T0, 0, 1));

        await new ActivityLogDeletionService(db).DeleteAsync([]);

        Assert.Single(await db.ActivityLogs.ToListAsync());
        Assert.Empty(await RememberedAsync(db));
    }

    [Fact]
    public async Task ManyRecordsAreDeletedInOneCall()
    {
        using var db = CreateDb();
        await SeedAnimeAsync(db, 1);
        var rows = Enumerable.Range(1, 3000).Select(n => Episode(1, T0.AddSeconds(n), n - 1, n)).ToArray();
        await AddInOrderAsync(db, rows);

        await new ActivityLogDeletionService(db).DeleteAsync(rows.Select(r => r.EventId).ToList());

        Assert.Empty(await db.ActivityLogs.ToListAsync());
        Assert.Equal(3000, await db.DeletedActivityLogs.CountAsync());
    }

    // --- The history changes and nothing else ---

    [Fact]
    public async Task NoListEntryRankingPositionOrPendingSyncMarkChangesAndNoRecordOfTheDeletionIsWritten()
    {
        using var db = CreateDb();
        var anime1 = new AnimeMetadata { Id = 1, Title = "Anime 1" };
        var anime2 = new AnimeMetadata { Id = 2, Title = "Anime 2" };
        db.AnimeMetadata.AddRange(anime1, anime2);
        db.UserAnimeEntries.AddRange(
            new UserAnimeEntry
            {
                AnimeId = 1, Anime = anime1, Status = WatchStatus.Watching, EpisodesWatched = 7, MyScore = 8,
                PendingSync = true, HeldForReviewAt = T0, StartedAt = new DateOnly(2026, 8, 1), RewatchCount = 1,
            },
            new UserAnimeEntry { AnimeId = 2, Anime = anime2, Status = WatchStatus.Completed, EpisodesWatched = 12, MyScore = 9 });
        db.TopAnimeSelections.AddRange(
            new TopAnimeSelection { AnimeId = 2, Position = 0 }, new TopAnimeSelection { AnimeId = 1, Position = 1 });
        db.PendingEntryDeletions.Add(new PendingEntryDeletion { AnimeId = 2 });
        ActivityLog[] rows = [Episode(1, T0, 6, 7), Score(1, T0.AddMinutes(1), 8), Episode(2, T0.AddMinutes(2), 11, 12)];
        db.ActivityLogs.AddRange(rows);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var entriesBefore = await db.UserAnimeEntries.AsNoTracking().OrderBy(e => e.AnimeId).ToListAsync();
        var selectionsBefore = await db.TopAnimeSelections.AsNoTracking().OrderBy(s => s.AnimeId).ToListAsync();
        var logIdsBefore = await db.ActivityLogs.AsNoTracking().Select(l => l.Id).ToListAsync();

        await new ActivityLogDeletionService(db).DeleteAsync(rows.Select(r => r.EventId).ToList());

        var entriesAfter = await db.UserAnimeEntries.AsNoTracking().OrderBy(e => e.AnimeId).ToListAsync();
        Assert.Equal(entriesBefore.Count, entriesAfter.Count);
        for (var i = 0; i < entriesBefore.Count; i++)
        {
            var (b, a) = (entriesBefore[i], entriesAfter[i]);
            Assert.Equal(
                (b.AnimeId, b.Status, b.EpisodesWatched, b.MyScore, b.PendingSync, b.HeldForReviewAt, b.StartedAt, b.CompletedAt, b.RewatchCount, b.LastSyncedAt),
                (a.AnimeId, a.Status, a.EpisodesWatched, a.MyScore, a.PendingSync, a.HeldForReviewAt, a.StartedAt, a.CompletedAt, a.RewatchCount, a.LastSyncedAt));
        }
        var selectionsAfter = await db.TopAnimeSelections.AsNoTracking().OrderBy(s => s.AnimeId).ToListAsync();
        Assert.Equal(selectionsBefore.Select(s => (s.AnimeId, s.Position)), selectionsAfter.Select(s => (s.AnimeId, s.Position)));
        Assert.Equal([2], await db.PendingEntryDeletions.Select(p => p.AnimeId).ToListAsync());
        // nothing was written to the log: every record is gone, and none describes the deletion
        Assert.Empty(await db.ActivityLogs.ToListAsync());
        Assert.Equal(logIdsBefore.Count, await db.DeletedActivityLogs.CountAsync());
    }

    // --- What the history and Latest updates read afterwards ---

    [Fact]
    public async Task DeletingTheRowBetweenTwoRunsGivesOneJoinedRun()
    {
        using var db = CreateDb();
        await SeedAnimeAsync(db, 1);
        List<ActivityLog> rows = [];
        for (var n = 1; n <= 5; n++) rows.Add(Episode(1, T0.AddMinutes(n), n - 1, n));
        rows.Add(Row(1, T0.AddMinutes(6), ActivityChangeType.StatusChanged, "Watching -> OnHold"));
        for (var n = 6; n <= 12; n++) rows.Add(Episode(1, T0.AddMinutes(n + 1), n - 1, n));
        await AddInOrderAsync(db, [.. rows]);
        var profile = ProfileOver(db);
        var before = await profile.GetActivityHistoryAsync();
        Assert.Equal(3, before.Count); // "Episodes 6-12", the status change, "Episodes 1-5"
        var between = before.Single(i => i.ChangeType == ActivityChangeType.StatusChanged);

        await new ActivityLogDeletionService(db).DeleteAsync(between.LogIds);

        var after = await profile.GetActivityHistoryAsync();
        var row = Assert.Single(after);
        Assert.Equal("Episodes 1-12", row.Summary);
        Assert.Equal(12, row.LogIds.Count);
    }

    [Fact]
    public async Task DeletingAnAnimesNewestScoreBringsItsOlderOneBackToLatestUpdates()
    {
        using var db = CreateDb();
        await SeedAnimeAsync(db, 1);
        var older = Score(1, Now.AddDays(-5), 7);
        var newer = Score(1, Now.AddDays(-1), 9);
        await AddInOrderAsync(db, older, newer);
        var profile = ProfileOver(db);
        var feedBefore = await profile.GetRecentActivityAsync();
        Assert.Equal("Score 9", Assert.Single(feedBefore).Summary);

        await new ActivityLogDeletionService(db).DeleteAsync([newer.EventId]);

        var feedAfter = await profile.GetRecentActivityAsync();
        Assert.Equal("Score 7", Assert.Single(feedAfter).Summary);
    }

    [Fact]
    public async Task DeletingACompletionRowTakesItsMergedScoreAwayToo()
    {
        using var db = CreateDb();
        await SeedAnimeAsync(db, 1);
        var completed = Completed(1, T0);
        var score = Score(1, T0, 8);
        await AddInOrderAsync(db, completed, score);
        var profile = ProfileOver(db);
        var row = Assert.Single(await profile.GetActivityHistoryAsync());

        await new ActivityLogDeletionService(db).DeleteAsync(row.LogIds);

        Assert.Empty(await profile.GetActivityHistoryAsync()); // no "Score 8" row appears in its place
        Assert.Empty(await db.ActivityLogs.ToListAsync());
    }

    [Fact]
    public async Task ARecordLoggedAfterTheHistoryWasReadStaysWhenTheRowIsDeleted()
    {
        using var db = CreateDb();
        await SeedAnimeAsync(db, 1);
        List<ActivityLog> rows = [];
        for (var n = 4; n <= 8; n++) rows.Add(Episode(1, T0.AddMinutes(n), n - 1, n));
        await AddInOrderAsync(db, [.. rows]);
        var profile = ProfileOver(db);
        var run = Assert.Single(await profile.GetActivityHistoryAsync());
        Assert.Equal("Episodes 4-8", run.Summary);
        await AddInOrderAsync(db, Episode(1, T0.AddMinutes(20), 8, 9)); // another tab logs episode 9

        await new ActivityLogDeletionService(db).DeleteAsync(run.LogIds);

        var after = Assert.Single(await profile.GetActivityHistoryAsync());
        Assert.Equal("Episode 9", after.Summary);
    }

    // --- When another tab or an import deletes the same records meanwhile ---

    // Mirrors what Postgres does when a competing deletion commits between this one's read
    // and its save: the first save writes the competitor's deletion through its own context
    // and fails on the rows that are no longer there, and writes nothing of its own.
    private sealed class CompetingDeletionInterceptor(string databaseName, Guid competitorDeletes, int failures) : SaveChangesInterceptor
    {
        public int Attempts { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Attempts++;
            if (Attempts > failures)
                return result;

            if (Attempts == 1 && competitorDeletes != Guid.Empty)
            {
                using var other = CreateDb(databaseName);
                var row = await other.ActivityLogs.SingleOrDefaultAsync(l => l.EventId == competitorDeletes, cancellationToken);
                if (row is not null)
                {
                    other.ActivityLogs.Remove(row);
                    other.DeletedActivityLogs.Add(new DeletedActivityLog { EventId = competitorDeletes });
                    await other.SaveChangesAsync(cancellationToken);
                }
            }

            throw new DbUpdateConcurrencyException("Simulated: a row this deletion meant to delete is already gone.");
        }
    }

    [Fact]
    public async Task ADeletionThatLosesARaceStartsOverFromAFreshReadAndSucceeds()
    {
        var name = Guid.NewGuid().ToString();
        using (var seed = CreateDb(name))
        {
            await SeedAnimeAsync(seed, 1);
            await AddInOrderAsync(seed, Episode(1, T0, 0, 1), Episode(1, T0.AddMinutes(1), 1, 2), Episode(1, T0.AddMinutes(2), 2, 3));
        }
        using var reader = CreateDb(name);
        var ids = await reader.ActivityLogs.OrderBy(l => l.Id).Select(l => l.EventId).ToListAsync();
        var interceptor = new CompetingDeletionInterceptor(name, competitorDeletes: ids[0], failures: 1);
        using var db = new AnimeTrackerDbContext(
            new DbContextOptionsBuilder<AnimeTrackerDbContext>().UseInMemoryDatabase(name).AddInterceptors(interceptor).Options);

        await new ActivityLogDeletionService(db).DeleteAsync(ids.Take(2).ToList());

        Assert.Equal(2, interceptor.Attempts);
        using var check = CreateDb(name);
        Assert.Equal([ids[2]], await check.ActivityLogs.Select(l => l.EventId).ToListAsync());
        // the id the competitor deleted is remembered once, not twice, and ours with it
        Assert.Equal(ids.Take(2).Order(), await RememberedAsync(check));
    }

    [Fact]
    public async Task ADeletionThatKeepsLosingGivesUpAfterThreeAttemptsAndLeavesEverythingAsItWas()
    {
        var name = Guid.NewGuid().ToString();
        using (var seed = CreateDb(name))
        {
            await SeedAnimeAsync(seed, 1);
            await AddInOrderAsync(seed, Episode(1, T0, 0, 1), Episode(1, T0.AddMinutes(1), 1, 2));
        }
        using var reader = CreateDb(name);
        var ids = await reader.ActivityLogs.OrderBy(l => l.Id).Select(l => l.EventId).ToListAsync();
        var interceptor = new CompetingDeletionInterceptor(name, competitorDeletes: Guid.Empty, failures: int.MaxValue);
        using var db = new AnimeTrackerDbContext(
            new DbContextOptionsBuilder<AnimeTrackerDbContext>().UseInMemoryDatabase(name).AddInterceptors(interceptor).Options);

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => new ActivityLogDeletionService(db).DeleteAsync(ids));

        Assert.Equal(3, interceptor.Attempts);
        using var check = CreateDb(name);
        Assert.Equal(2, await check.ActivityLogs.CountAsync());
        Assert.Empty(await RememberedAsync(check)); // none of their ids is remembered
    }
}
