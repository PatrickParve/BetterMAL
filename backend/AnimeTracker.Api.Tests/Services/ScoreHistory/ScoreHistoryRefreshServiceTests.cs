using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Infrastructure;
using AnimeTracker.Api.Services.ScoreHistory;
using AnimeTracker.Api.Tests.Services.Airing;
using AnimeTracker.Api.Tests.Services.IdMapping;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Tests.Services.ScoreHistory;

// redesign-score-history task 2.1 (design.md D7): the fetch of the episode dates a
// shown history lacks. Every call gets a context of its own over one database, as
// every request does, and AniList is scripted, so what was asked of it can be counted.
public class ScoreHistoryRefreshServiceTests
{
    private const int AnimeId = 1;
    private const int AniListId = 901; // the scripted client's own for anime 1

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private static readonly DateTimeOffset T0 = new(2026, 10, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly D0 = new(2026, 10, 30);
    private static readonly List<ScoreHistoryPointDto> StoredPoints = [new(D0, 7.85), new(D0.AddDays(7), 8.01)];

    private readonly string _dbName = Guid.NewGuid().ToString();
    private readonly RefreshGate _gate = new();
    private readonly ScriptedAniListClient _aniList = new();

    private AnimeTrackerDbContext CreateDb() => AiringRefreshTestKit.CreateDb(_dbName);

    // An airing anime outside my list, never fetched from AniList: its fetch is due.
    private async Task SeedAsync(Action<AnimeMetadata>? change = null, AnimeAiringSync? sync = null, bool recorded = true)
    {
        using var db = CreateDb();
        var anime = new AnimeMetadata
        {
            Id = AnimeId, Title = "Anime 1", AiringStatus = "currently_airing", MediaType = "tv", AiredFrom = D0.AddDays(-14), TotalEpisodes = 12, MalTotalEpisodes = 12,
        };
        change?.Invoke(anime);
        db.AnimeMetadata.Add(anime);
        if (sync is not null)
            db.AnimeAiringSyncs.Add(sync);
        if (recorded)
        {
            db.AnimeScoreRecords.Add(new AnimeScoreRecord { AnimeId = AnimeId, Score = 7.85, DetectedAt = T0 });
            db.AnimeScoreRecords.Add(new AnimeScoreRecord { AnimeId = AnimeId, Score = 8.01, DetectedAt = T0.AddDays(7).AddHours(4) });
        }

        await db.SaveChangesAsync();
    }

    // Two episodes from before the first score, then one four hours before the change and one after it.
    private void ScriptEpisodes() => _aniList.Add(AnimeId).Rows =
        [new(1, T0.AddDays(-14)), new(2, T0.AddDays(-7)), new(3, T0.AddDays(7)), new(4, T0.AddDays(14))];

    private static readonly List<ScoreHistoryAiringDto> ScriptedAirings = [new(D0.AddDays(7), 3, 3, 7.85), new(D0.AddDays(14), 4, 4, 8.01)];

    private async Task<ScoreHistoryDto> RefreshAsync(
        CapturingLogger<ScoreHistoryRefreshService>? logger = null, CancellationToken ct = default, TimeSpan? fetchLimit = null)
    {
        using var db = CreateDb();
        return await ScoreHistoryRefreshTestKit.Create(db, _aniList, _gate, logger, fetchLimit).RefreshAnimeAsync(AnimeId, ct).WaitAsync(Limit);
    }

    private void AssertAskedOnce()
    {
        Assert.Equal([AnimeId], _aniList.SingleLookups);
        Assert.Equal([AniListId], _aniList.SingleSchedules);
    }

    private void AssertNothingAsked()
    {
        Assert.Empty(_aniList.SingleLookups);
        Assert.Empty(_aniList.SingleSchedules);
    }

    [Fact]
    public async Task ADueFetchStoresTheEpisodesAndAnswersWithThem()
    {
        await SeedAsync();
        ScriptEpisodes();

        var history = await RefreshAsync();

        Assert.Equal(StoredPoints, history.Points);
        Assert.Equal(ScriptedAirings, history.Airings);
        Assert.Empty(history.Markers);
        Assert.False(history.EpisodesPending);
        AssertAskedOnce();
        using var db = CreateDb();
        Assert.Equal([1, 2, 3, 4], await db.EpisodeAirings.Where(e => e.AnimeId == AnimeId).Select(e => e.Episode).Order().ToListAsync()); // all of them, not only the shown
        var sync = await db.AnimeAiringSyncs.SingleAsync();
        Assert.Equal((AnimeId, AniListId), (sync.AnimeId, sync.AniListId!.Value));
        Assert.NotNull(sync.LastFetchedAt);
        Assert.NotNull(sync.NextRecheckAtUtc); // the hourly recheck has it from here
    }

    [Fact]
    public async Task ASecondOpeningAsksNothingMore()
    {
        await SeedAsync();
        ScriptEpisodes();
        await RefreshAsync();

        var again = await RefreshAsync();

        Assert.Equal(ScriptedAirings, again.Airings);
        AssertAskedOnce();
    }

    [Fact]
    public async Task AnAnimeAniListDoesNotKnowIsAskedForOnceAndNeverAgain()
    {
        await SeedAsync(); // nothing scripted: AniList has no such anime

        var first = await RefreshAsync();
        var second = await RefreshAsync();

        // An automatic pass looks an unknown anime up again once that record is 90 days old. This doesn't.
        using (var db = CreateDb())
        {
            var sync = await db.AnimeAiringSyncs.SingleAsync();
            Assert.Null(sync.AniListId);
            sync.LastFetchedAt = DateTimeOffset.UtcNow - EpisodeScheduleRefreshService.AbsentRecheckAfter - TimeSpan.FromDays(1);
            await db.SaveChangesAsync();
        }
        var monthsLater = await RefreshAsync();

        Assert.All([first, second, monthsLater], history =>
        {
            Assert.Equal(StoredPoints, history.Points);
            Assert.Empty(history.Airings);
            Assert.False(history.EpisodesPending);
        });
        Assert.Equal([AnimeId], _aniList.SingleLookups);
        Assert.Empty(_aniList.SingleSchedules);
    }

    [Theory]
    [InlineData("lookup", false)]
    [InlineData("schedule", false)] // AniList knew it, then failed: nothing of it may count as fetched
    [InlineData("lookup", true)]
    public async Task AFailedFetchAnswersTheStoredHistoryStillPendingAndTheNextOpeningTriesAgain(string failing, bool timesOut)
    {
        await SeedAsync();
        ScriptEpisodes();
        // An HttpClient timeout is a cancellation nobody asked for.
        _aniList.Fail = (what, _) => what != failing ? null : timesOut ? new TaskCanceledException("timed out") : new HttpRequestException("AniList is down");
        var logger = new CapturingLogger<ScoreHistoryRefreshService>();

        var history = await RefreshAsync(logger);

        Assert.Equal(StoredPoints, history.Points);
        Assert.Empty(history.Airings);
        Assert.True(history.EpisodesPending);
        Assert.StartsWith("Warning: Fetching episode dates for the score history of anime 1 failed", Assert.Single(logger.Lines));
        using (var db = CreateDb())
        {
            Assert.False(await db.EpisodeAirings.AnyAsync());
            Assert.False(await db.AnimeAiringSyncs.AnyAsync());
        }

        _aniList.Fail = null;
        var next = await RefreshAsync(logger);

        Assert.Equal(ScriptedAirings, next.Airings);
        Assert.False(next.EpisodesPending);
        Assert.Single(logger.Lines);
    }

    [Fact]
    public async Task TwoCallsAtOnceMakeOneFetchAndBothCarryTheEpisodes()
    {
        await SeedAsync();
        ScriptEpisodes();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _aniList.BeforeLookupAnswer = async _ =>
        {
            entered.TrySetResult();
            await release.Task;
        };

        var first = RefreshAsync();
        await entered.Task.WaitAsync(Limit); // the first is inside AniList's lookup, with nothing stored yet
        var second = RefreshAsync();
        await Task.Delay(100); // long enough for the second to find the fetch due and queue behind the first
        Assert.False(second.IsCompleted);
        release.SetResult();
        var both = await Task.WhenAll(first, second).WaitAsync(Limit);

        Assert.All(both, history =>
        {
            Assert.Equal(ScriptedAirings, history.Airings);
            Assert.False(history.EpisodesPending);
        });
        AssertAskedOnce();
    }

    // AniList's rate limit can hold a fetch up for minutes, and nginx answers 504 after one: the page
    // would take the app for down.
    [Fact]
    public async Task AFetchThatTakesTooLongIsAFailedOne()
    {
        Assert.True(ScoreHistoryRefreshService.FetchLimit < TimeSpan.FromSeconds(60)); // nginx's own limit for /api/
        await SeedAsync();
        ScriptEpisodes();
        _aniList.BeforeLookupAnswer = ct => Task.Delay(Timeout.Infinite, ct);
        var logger = new CapturingLogger<ScoreHistoryRefreshService>();

        var history = await RefreshAsync(logger, fetchLimit: TimeSpan.FromMilliseconds(100));

        Assert.Equal(StoredPoints, history.Points);
        Assert.True(history.EpisodesPending);
        Assert.StartsWith("Warning: ", Assert.Single(logger.Lines));

        _aniList.BeforeLookupAnswer = null;
        Assert.Equal(ScriptedAirings, (await RefreshAsync(logger)).Airings);
    }

    [Fact]
    public async Task AWaitBehindAnotherCallsFetchHasTheSameLimitAndLeavesThatFetchAlone()
    {
        await SeedAsync();
        ScriptEpisodes();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _aniList.BeforeLookupAnswer = async _ =>
        {
            entered.TrySetResult();
            await release.Task;
        };

        var first = RefreshAsync();
        await entered.Task.WaitAsync(Limit);
        var second = await RefreshAsync(fetchLimit: TimeSpan.FromMilliseconds(100));

        Assert.Equal(StoredPoints, second.Points);
        Assert.True(second.EpisodesPending);
        Assert.False(first.IsCompleted);
        release.SetResult();
        Assert.Equal(ScriptedAirings, (await first).Airings);
        AssertAskedOnce();
    }

    [Fact]
    public async Task ACallThatIsGivenUpThrowsAndLetsTheNextOneThrough()
    {
        await SeedAsync();
        ScriptEpisodes();
        using var closed = new CancellationTokenSource();
        _aniList.BeforeLookupAnswer = ct =>
        {
            closed.Cancel(); // the page went away while AniList was being asked
            return Task.FromCanceled(ct);
        };
        var logger = new CapturingLogger<ScoreHistoryRefreshService>();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RefreshAsync(logger, closed.Token));
        Assert.Empty(logger.Lines); // nothing failed

        _aniList.BeforeLookupAnswer = null;
        Assert.Equal(ScriptedAirings, (await RefreshAsync(logger)).Airings);
    }

    // One of each reason ScoreHistoryServiceTests goes through: EpisodesPending alone decides, so none may ask.
    [Theory]
    [InlineData("fetched before")]
    [InlineData("a movie")]
    [InlineData("one episode")]
    [InlineData("finished before its first point")]
    [InlineData("no history")]
    public async Task ACallWhenNothingIsDueMakesNoFetch(string reason)
    {
        await (reason switch
        {
            "fetched before" => SeedAsync(sync: new AnimeAiringSync { AnimeId = AnimeId, AniListId = AniListId, LastFetchedAt = T0 }),
            "a movie" => SeedAsync(a => a.MediaType = "movie"),
            "one episode" => SeedAsync(a => a.TotalEpisodes = 1),
            "finished before its first point" => SeedAsync(a => a.AiredTo = D0.AddDays(-1)),
            _ => SeedAsync(recorded: false),
        });
        ScriptEpisodes();

        var history = await RefreshAsync();

        Assert.Equal(reason == "no history" ? [] : StoredPoints, history.Points);
        Assert.Empty(history.Airings);
        Assert.False(history.EpisodesPending);
        AssertNothingAsked();
    }
}
