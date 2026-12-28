using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Mal.Dto;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Tests.Services.Sync;

// log-only-my-own-edits (design D2/D8): declining a held entry records one
// row per genuinely moved field (nothing when nothing moves), a MAL-absent
// decline records a removal, declining a held removal MyAnimeList still
// lists records the restored addition, and accepting records nothing at all
// — accepting never changes a stored field, only sync bookkeeping.
public class HeldChangeServiceActivityTests
{
    private static AnimeTrackerDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    [Fact]
    public async Task DecliningRecordsOneRowPerGenuinelyMovedField()
    {
        using var db = CreateDb();
        var anime = new AnimeMetadata { Id = 1, Title = "Anime 1" };
        db.AnimeMetadata.Add(anime);
        db.UserAnimeEntries.Add(new UserAnimeEntry
        {
            AnimeId = 1, Anime = anime, Status = WatchStatus.Watching, EpisodesWatched = 3, MyScore = null,
            PendingSync = true, HeldForReviewAt = DateTimeOffset.UtcNow.AddDays(-1),
        });
        await db.SaveChangesAsync();
        var malClient = new FakeHeldChangeMalClient();
        malClient.SetStatus(1, new MalListStatus { Status = "watching", NumEpisodesWatched = 7, Score = 8 });

        await HeldChangeServiceTestFactory.Create(db, malClient).DeclineAsync(1);

        var rows = await db.ActivityLogs.Where(a => a.AnimeId == 1).ToListAsync();
        Assert.Equal(2, rows.Count); // episodes + score; status unchanged, no row
        Assert.Contains(rows, r => r.ChangeType == ActivityChangeType.EpisodeIncremented && r.ChangeDetail == "Episode 7");
        Assert.Contains(rows, r => r.ChangeType == ActivityChangeType.ScoreChanged && r.ChangeDetail == "Score 8");
    }

    [Fact]
    public async Task ADeclineThatCompletesItNamesTheStatusBeforeAndRecordsTheEpisodes()
    {
        using var db = CreateDb();
        var anime = new AnimeMetadata { Id = 1, Title = "Anime 1" };
        db.AnimeMetadata.Add(anime);
        db.UserAnimeEntries.Add(new UserAnimeEntry
        {
            AnimeId = 1, Anime = anime, Status = WatchStatus.Dropped, EpisodesWatched = 3,
            PendingSync = true, HeldForReviewAt = DateTimeOffset.UtcNow.AddDays(-1),
        });
        await db.SaveChangesAsync();
        var malClient = new FakeHeldChangeMalClient();
        malClient.SetStatus(1, new MalListStatus { Status = "completed", NumEpisodesWatched = 12 });

        await HeldChangeServiceTestFactory.Create(db, malClient).DeclineAsync(1);

        var rows = await db.ActivityLogs.OrderBy(a => a.Id).ToListAsync();
        Assert.Equal(
            [("Episode 12", 3), ("Completed from Dropped", null)],
            rows.Select(r => (r.ChangeDetail!, r.PreviousEpisodesWatched)));
    }

    // The scenario "Backed out by declining", and the same for one I had set aside meanwhile, which
    // the log or its finish date tells (fix-log-records-rewatches-and-undo design D4, D8).
    [Theory]
    [InlineData(WatchStatus.Rewatching, null, null)]
    [InlineData(WatchStatus.OnHold, null, "Rewatching -> OnHold")]
    [InlineData(WatchStatus.Dropped, "2019-05-03", null)]
    public async Task DecliningARewatchThatNeverReachedMyAnimeListBacksOutOfIt(WatchStatus status, string? finishDate, string? logged)
    {
        using var db = await WithHeldRewatchAsync(status, finishDate, logged);
        var malClient = new FakeHeldChangeMalClient();
        malClient.SetStatus(1, new MalListStatus { Status = "completed", NumEpisodesWatched = 12, FinishDate = finishDate, NumTimesRewatched = 1 });

        await HeldChangeServiceTestFactory.Create(db, malClient).DeclineAsync(1);

        Assert.Equal([($"{status} -> Completed", 3)], await NewRowsAsync(db));
        var entry = await db.UserAnimeEntries.SingleAsync();
        Assert.Equal((WatchStatus.Completed, 12, 1), (entry.Status, entry.EpisodesWatched, entry.RewatchCount));
    }

    [Fact]
    public async Task DecliningOneThatMyAnimeListHasAsFinishedFinishesIt()
    {
        using var db = await WithHeldRewatchAsync(WatchStatus.OnHold, "2019-05-03", logged: null);
        var malClient = new FakeHeldChangeMalClient();
        malClient.SetStatus(1, new MalListStatus { Status = "completed", NumEpisodesWatched = 12, FinishDate = "2019-05-03", NumTimesRewatched = 2 });

        await HeldChangeServiceTestFactory.Create(db, malClient).DeclineAsync(1);

        Assert.Equal(
            [("Episode 12", 3), ("OnHold -> Rewatching", null), ("Completed from Rewatching", null), ("Rewatch count 2", null)],
            await NewRowsAsync(db));
    }

    // Still airing, it can't be a rewatch, whatever its finish date.
    [Theory]
    [InlineData(11, "Completed from OnHold")]
    [InlineData(12, "OnHold -> Completed")]
    public async Task HowFarItHasAiredDecidesWhetherItIsOne(int aired, string ending)
    {
        using var db = await WithHeldRewatchAsync(WatchStatus.OnHold, "2019-05-03", logged: null, airingStatus: "currently_airing");
        db.EpisodeAirings.Add(new EpisodeAiring { AnimeId = 1, Episode = aired, AirsAtUtc = DateTimeOffset.UtcNow.AddDays(-1) });
        await db.SaveChangesAsync();
        var malClient = new FakeHeldChangeMalClient();
        malClient.SetStatus(1, new MalListStatus { Status = "completed", NumEpisodesWatched = 12, FinishDate = "2019-05-03", NumTimesRewatched = 1 });

        await HeldChangeServiceTestFactory.Create(db, malClient).DeclineAsync(1);

        Assert.Equal(ending, (await NewRowsAsync(db))[^1].Detail);
    }

    // At 3 of 12, rewatched once before.
    private static async Task<AnimeTrackerDbContext> WithHeldRewatchAsync(
        WatchStatus status, string? finishDate, string? logged, string airingStatus = "finished_airing")
    {
        var db = CreateDb();
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "Anime 1", TotalEpisodes = 12, AiringStatus = airingStatus });
        db.UserAnimeEntries.Add(new UserAnimeEntry
        {
            AnimeId = 1, Status = status, EpisodesWatched = 3, RewatchCount = 1, CompletedAt = finishDate is null ? null : DateOnly.Parse(finishDate),
            PendingSync = true, HeldForReviewAt = DateTimeOffset.UtcNow.AddDays(-1),
        });
        if (logged is not null)
            db.ActivityLogs.Add(new ActivityLog
            {
                AnimeId = 1, Timestamp = DateTimeOffset.UtcNow.AddDays(-2), ChangeType = ActivityChangeType.StatusChanged, ChangeDetail = logged,
            });
        await db.SaveChangesAsync();
        return db;
    }

    private static async Task<List<(string Detail, int? Previous)>> NewRowsAsync(AnimeTrackerDbContext db) =>
        (await db.ActivityLogs.Where(l => l.Timestamp > DateTimeOffset.UtcNow.AddDays(-1)).OrderBy(l => l.Id).ToListAsync())
            .Select(l => (l.ChangeDetail!, l.PreviousEpisodesWatched)).ToList();

    [Fact]
    public async Task DecliningRecordsNothingWhenNothingActuallyMoves()
    {
        using var db = CreateDb();
        var anime = new AnimeMetadata { Id = 1, Title = "Anime 1" };
        db.AnimeMetadata.Add(anime);
        db.UserAnimeEntries.Add(new UserAnimeEntry
        {
            AnimeId = 1, Anime = anime, Status = WatchStatus.Watching, EpisodesWatched = 7, MyScore = 8,
            PendingSync = true, HeldForReviewAt = DateTimeOffset.UtcNow.AddDays(-1),
        });
        await db.SaveChangesAsync();
        var malClient = new FakeHeldChangeMalClient();
        malClient.SetStatus(1, new MalListStatus { Status = "watching", NumEpisodesWatched = 7, Score = 8 });

        await HeldChangeServiceTestFactory.Create(db, malClient).DeclineAsync(1);

        Assert.Empty(await db.ActivityLogs.Where(a => a.AnimeId == 1).ToListAsync());
    }

    [Fact]
    public async Task DecliningAMalAbsentEntryRecordsARemoval()
    {
        using var db = CreateDb();
        var anime = new AnimeMetadata { Id = 1, Title = "Anime 1" };
        db.AnimeMetadata.Add(anime);
        db.UserAnimeEntries.Add(new UserAnimeEntry
        {
            AnimeId = 1, Anime = anime, Status = WatchStatus.Watching, EpisodesWatched = 3,
            PendingSync = true, HeldForReviewAt = DateTimeOffset.UtcNow.AddDays(-1),
        });
        await db.SaveChangesAsync();
        var malClient = new FakeHeldChangeMalClient(); // MAL has no entry for this anime

        await HeldChangeServiceTestFactory.Create(db, malClient).DeclineAsync(1);

        var row = Assert.Single(await db.ActivityLogs.Where(a => a.AnimeId == 1).ToListAsync());
        Assert.Equal(ActivityChangeType.Removed, row.ChangeType);
    }

    [Fact]
    public async Task DecliningAHeldRemovalMyAnimeListStillListsRecordsOneAddition()
    {
        using var db = CreateDb();
        var anime = new AnimeMetadata { Id = 1, Title = "Anime 1" };
        db.AnimeMetadata.Add(anime);
        db.PendingEntryDeletions.Add(new PendingEntryDeletion
        {
            AnimeId = 1, Anime = anime, RequestedAt = DateTimeOffset.UtcNow.AddDays(-1), HeldForReviewAt = DateTimeOffset.UtcNow.AddDays(-1),
        });
        await db.SaveChangesAsync();
        var malClient = new FakeHeldChangeMalClient();
        malClient.SetStatus(1, new MalListStatus { Status = "watching", NumEpisodesWatched = 5 });

        await HeldChangeServiceTestFactory.Create(db, malClient).DeclineAsync(1);

        var row = Assert.Single(await db.ActivityLogs.Where(a => a.AnimeId == 1).ToListAsync());
        Assert.Equal(ActivityChangeType.Added, row.ChangeType);
        Assert.Equal("Added as Watching", row.ChangeDetail);
    }

    [Fact]
    public async Task AcceptingRecordsNothing()
    {
        using var db = CreateDb();
        var anime = new AnimeMetadata { Id = 1, Title = "Anime 1" };
        db.AnimeMetadata.Add(anime);
        db.UserAnimeEntries.Add(new UserAnimeEntry
        {
            AnimeId = 1, Anime = anime, Status = WatchStatus.Watching, EpisodesWatched = 3,
            PendingSync = true, HeldForReviewAt = DateTimeOffset.UtcNow.AddDays(-1),
        });
        await db.SaveChangesAsync();
        var malClient = new FakeHeldChangeMalClient();

        await HeldChangeServiceTestFactory.Create(db, malClient).AcceptAsync(1);

        Assert.Empty(await db.ActivityLogs.Where(a => a.AnimeId == 1).ToListAsync());
    }
}
