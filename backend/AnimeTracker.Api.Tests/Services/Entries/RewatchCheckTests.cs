using AnimeTracker.Api.Controllers;
using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Entries;
using AnimeTracker.Api.Services.Ranking;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Sync;
using AnimeTracker.Api.Tests.Services.AppVersion;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AnimeTracker.Api.Tests.Services.Entries;

// The one answer to "is this a rewatch?" (fix-log-records-rewatches-and-undo design D8), asked the
// way the pages ask it: a rewatch is Rewatching when its count is raised, and anything else is
// Watching. Every anime has 12 episodes and has aired in full where a test says nothing else.
public class RewatchCheckTests
{
    private static readonly DateTimeOffset Now = LocalDayKit.JustAfterMidnight;
    private static readonly DateOnly LongAgo = new(2019, 5, 3);

    private static AnimeTrackerDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static UserAnimeEntryEditService CreateService(AnimeTrackerDbContext db, int? airedSoFar = null) =>
        new(
            db,
            new NoSync(),
            new FakeEpisodeScheduleService(airedSoFar),
            new FakeNewEntryRefreshTrigger(),
            new AnimeRankingService(new UserAnimeEntryRepository(db), new TopAnimeSelectionRepository(db)),
            new BroadcastLocalTimeConverter(),
            new FakeServiceScopeFactory(),
            NullLogger<UserAnimeEntryEditService>.Instance,
            new SettableClock(Now));

    // Anime 1 as it stands, with a log of these details, a day apart and oldest first.
    private static async Task<AnimeTrackerDbContext> WithEntryAsync(
        WatchStatus status, DateOnly? completedAt = null, int rewatchCount = 0, string airingStatus = "finished_airing", params string[] log)
    {
        var db = CreateDb();
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 1, Title = "Anime 1", TotalEpisodes = 12, AiringStatus = airingStatus });
        db.UserAnimeEntries.Add(new UserAnimeEntry
        {
            AnimeId = 1, Status = status, EpisodesWatched = 4, CompletedAt = completedAt, RewatchCount = rewatchCount,
        });
        for (var i = 0; i < log.Length; i++)
            db.ActivityLogs.Add(Record(1, Now.AddDays(i - log.Length), log[i]));
        await db.SaveChangesAsync();
        return db;
    }

    private static ActivityLog Record(int animeId, DateTimeOffset at, string detail) => new()
    {
        AnimeId = animeId,
        Timestamp = at,
        ChangeDetail = detail,
        ChangeType = detail switch
        {
            _ when detail.Contains("->") => ActivityChangeType.StatusChanged,
            _ when detail.StartsWith("Completed") => ActivityChangeType.Completed,
            _ when detail.StartsWith("Added") => ActivityChangeType.Added,
            _ when detail.StartsWith("Removed") => ActivityChangeType.Removed,
            _ when detail.StartsWith("Score") => ActivityChangeType.ScoreChanged,
            _ => ActivityChangeType.EpisodeIncremented,
        },
    };

    private static async Task<WatchStatus> ResumesAsAsync(AnimeTrackerDbContext db, int? airedSoFar = null) =>
        (await CreateService(db, airedSoFar).GetResumeAsync(1)).Status;

    [Theory]
    [InlineData(WatchStatus.OnHold)]
    [InlineData(WatchStatus.Dropped)]
    public async Task OneISetAsideWithAFinishDateIsARewatch(WatchStatus status)
    {
        using var db = await WithEntryAsync(status, completedAt: LongAgo, log: "Watching -> OnHold");

        Assert.Equal(WatchStatus.Rewatching, await ResumesAsAsync(db));
    }

    [Fact]
    public async Task ARewatchingEntryIsARewatch()
    {
        using var db = await WithEntryAsync(WatchStatus.Rewatching);

        Assert.Equal(WatchStatus.Rewatching, await ResumesAsAsync(db));
    }

    // Whatever else speaks for it: a sync can have changed the status since the log's last record.
    [Theory]
    [InlineData(WatchStatus.Watching)]
    [InlineData(WatchStatus.PlanToWatch)]
    [InlineData(WatchStatus.Completed)]
    public async Task NoOtherStatusIsARewatch(WatchStatus status)
    {
        using var db = await WithEntryAsync(status, completedAt: LongAgo, rewatchCount: 1, log: "Rewatching -> OnHold");

        Assert.Equal(WatchStatus.Watching, await ResumesAsAsync(db));
    }

    [Theory]
    [InlineData(WatchStatus.OnHold, "Completed -> Rewatching", "Rewatching -> OnHold")]
    [InlineData(WatchStatus.Dropped, "Rewatching -> Dropped")]
    [InlineData(WatchStatus.Dropped, "Rewatching -> OnHold", "OnHold -> Dropped")]
    [InlineData(WatchStatus.OnHold, "Rewatching -> OnHold", "OnHold -> Dropped", "Dropped -> OnHold")]
    [InlineData(WatchStatus.OnHold, "Rewatching -> OnHold", "Episode 4", "Score 8")]
    // Set aside a first time as a first watch.
    [InlineData(WatchStatus.OnHold, "Watching -> OnHold", "Completed from OnHold", "Completed -> Rewatching", "Rewatching -> OnHold")]
    // A sync dropped it after I had put it on hold.
    [InlineData(WatchStatus.Dropped, "Rewatching -> OnHold")]
    public async Task WithoutAFinishDateOneISetAsideWhileRewatchingIsARewatch(WatchStatus status, params string[] log)
    {
        using var db = await WithEntryAsync(status, log: log);

        Assert.Equal(WatchStatus.Rewatching, await ResumesAsAsync(db));
    }

    [Theory]
    [InlineData] // set aside before the log began
    [InlineData("Added as Watching", "Watching -> OnHold")]
    [InlineData("Watching -> OnHold", "OnHold -> Dropped", "Dropped -> OnHold")]
    [InlineData("Rewatching -> OnHold", "OnHold -> Watching", "Watching -> OnHold")]
    [InlineData("Rewatching -> OnHold", "OnHold -> PlanToWatch", "PlanToWatch -> OnHold")]
    [InlineData("Rewatching -> OnHold", "Removed from list", "Added as OnHold")]
    // A sync took it off my list in between, which has no record.
    [InlineData("Rewatching -> OnHold", "Added as OnHold")]
    // A sync changed it since: added it again, or set it aside from Rewatching or Completed.
    [InlineData("Rewatching -> OnHold", "Removed from list")]
    [InlineData("Completed -> Rewatching")]
    [InlineData("Rewatching -> OnHold", "OnHold -> Rewatching")]
    [InlineData("Rewatching -> OnHold", "Completed from OnHold")]
    public async Task WithoutAFinishDateAnyOtherIsAFirstWatch(params string[] log)
    {
        using var db = await WithEntryAsync(WatchStatus.OnHold, rewatchCount: 1, log: log);

        Assert.Equal(WatchStatus.Watching, await ResumesAsAsync(db));
    }

    [Fact]
    public async Task OnlyTheAnimesOwnLogCounts()
    {
        using var db = await WithEntryAsync(WatchStatus.OnHold, log: "Watching -> OnHold");
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 2, Title = "Anime 2" });
        db.ActivityLogs.Add(Record(2, Now, "Rewatching -> OnHold"));
        await db.SaveChangesAsync();

        Assert.Equal(WatchStatus.Watching, await ResumesAsAsync(db));
    }

    // The records of one edit share one time, and their order is the one they were stored in.
    [Fact]
    public async Task TheLastRecordOfAnEditDecides()
    {
        using var db = await WithEntryAsync(WatchStatus.OnHold);
        db.ActivityLogs.AddRange(Record(1, Now, "Rewatching -> OnHold"), Record(1, Now, "Completed from Rewatching"));
        await db.SaveChangesAsync();

        Assert.Equal(WatchStatus.Watching, await ResumesAsAsync(db));
    }

    [Fact]
    public async Task OneStillAiringIsNoRewatch()
    {
        using var db = await WithEntryAsync(
            WatchStatus.OnHold, completedAt: LongAgo, rewatchCount: 1, airingStatus: "currently_airing", log: "Rewatching -> OnHold");

        Assert.Equal(WatchStatus.Watching, await ResumesAsAsync(db, airedSoFar: 11));
        // MyAnimeList still has it as airing weeks after its last episode.
        Assert.Equal(WatchStatus.Rewatching, await ResumesAsAsync(db, airedSoFar: 12));
    }

    // --- GET api/anime/{id}/entry/resume -------------------------------------------------------

    [Fact]
    public async Task TheRouteAnswersTheStatusAndWritesNothing()
    {
        using var db = await WithEntryAsync(WatchStatus.OnHold, log: "Rewatching -> OnHold");
        db.ChangeTracker.Clear();
        db.SavingChanges += (_, _) => Assert.Fail("the read saved something");

        var answer = await new EntriesController(CreateService(db)).GetResume(1, CancellationToken.None);

        Assert.Equal(new EntryResumeDto(WatchStatus.Rewatching), Assert.IsType<OkObjectResult>(answer).Value);
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Theory]
    [InlineData(2)] // not in my list
    [InlineData(3)] // no such anime
    public async Task TheRouteFindsOnlyAnAnimeInMyList(int animeId)
    {
        using var db = await WithEntryAsync(WatchStatus.OnHold);
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 2, Title = "Anime 2" });
        await db.SaveChangesAsync();

        Assert.IsType<NotFoundResult>(await new EntriesController(CreateService(db)).GetResume(animeId, CancellationToken.None));
    }

    private sealed class NoSync : IEntrySyncScheduler
    {
        public void ScheduleSync(int animeId) => Assert.Fail("nothing changed, so nothing is sent");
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

    private sealed class FakeEpisodeScheduleService(int? airedSoFar) : IEpisodeScheduleService
    {
        public Task<ResolvedEpisode?> ResolveOnLocalDateAsync(AnimeMetadata anime, DateOnly localDate, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<DateTimeOffset?> NextAiringInstantAsync(AnimeMetadata anime, DateTimeOffset afterUtc, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int?> EpisodesAiredAsOfAsync(AnimeMetadata anime, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            Task.FromResult(airedSoFar);
        public Task<Dictionary<int, int>> EpisodesAiredAsOfAsync(IReadOnlyCollection<AnimeMetadata> anime, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<Dictionary<int, int>> EpisodesAiredAsOfAsync(IReadOnlyCollection<int> animeIds, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }
}
