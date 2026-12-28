using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Profile;
using Microsoft.EntityFrameworkCore;
using static AnimeTracker.Api.Tests.Services.Profile.ActivityDeletionKit;

namespace AnimeTracker.Api.Tests.Services.Profile;

// profile-stats "A completion's row tells the whole completion", "An anime added as Completed is
// one update" and the episodes a history row names (fix-log-records-rewatches-and-undo design
// D6), in Latest updates and the full history, read through the real activity-log repository.
// Rows are newest first.
public class ProfileServiceCompletionRowTests
{
    private static readonly DateTimeOffset T0 = Now.AddDays(-2);

    private static ActivityLog CompletedFrom(DateTimeOffset at, string status, int? holding = null, int anime = 1) =>
        Row(anime, at, ActivityChangeType.Completed, $"Completed from {status}", holding);

    private static ActivityLog RewatchCount(DateTimeOffset at, int count, int anime = 1) =>
        Row(anime, at, ActivityChangeType.RewatchCountChanged, $"Rewatch count {count}");

    private static ActivityLog FinishDate(DateTimeOffset at, string date) =>
        Row(1, at, ActivityChangeType.FinishDateChanged, $"Finish date {date}");

    private static ActivityLog Added(DateTimeOffset at, WatchStatus status) => Row(1, at, ActivityChangeType.Added, $"Added as {status}");

    // "+" on the last episode of a rewatch that had been watched once more before.
    private static ActivityLog[] FinishedRewatch(DateTimeOffset at) =>
        [Episode(1, at, 11, 12), CompletedFrom(at, "Rewatching"), RewatchCount(at, 2)];

    private static async Task<(List<string> Feed, List<string> History)> ReadAsync(params ActivityLog[] rows)
    {
        using var db = CreateDb();
        await SeedAnimeAsync(db, 1, 2);
        await AddInOrderAsync(db, rows);

        var history = await ProfileOver(db).GetActivityHistoryAsync();
        Assert.Equal(rows.Select(r => r.EventId).Order(), history.SelectMany(i => i.LogIds).Order()); // each record in one row
        var feed = await ProfileOver(db).GetRecentActivityAsync();
        return (feed.Select(i => i.Summary).ToList(), history.Select(i => i.Summary).ToList());
    }

    // --- A completion's one row ----------------------------------------------------------------

    [Theory]
    [InlineData("Completed", null)] // from an earlier version
    [InlineData("Completed from Watching", null)]
    [InlineData("Completed from OnHold", 5)]
    [InlineData("Completed from Rewatching", null)]
    public async Task ACompletionReadsCompletedWhateverItsRecordHolds(string detail, int? holding)
    {
        var (feed, history) = await ReadAsync(Row(1, T0, ActivityChangeType.Completed, detail, holding));

        Assert.Equal(["Completed"], feed);
        Assert.Equal(["Completed"], history);
    }

    [Fact]
    public async Task ARewatchFinishedAndScoredIsOneRow()
    {
        var (feed, history) = await ReadAsync([.. FinishedRewatch(T0), Score(1, T0.AddMinutes(2), 9)]);

        Assert.Equal(["Completed — Rewatch 2 — Score 9"], feed);
        Assert.Equal(["Completed — Rewatch 2 — Score 9", "Episode 12"], history);
    }

    [Fact]
    public async Task ARewatchThatHadAScoreNamesTheRewatchAlone()
    {
        var (feed, history) = await ReadAsync(FinishedRewatch(T0));

        Assert.Equal(["Completed — Rewatch 2"], feed);
        Assert.Equal(["Completed — Rewatch 2", "Episode 12"], history);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AScoreOfTheSameEditIsFoundOnEitherSideOfTheRewatchCount(bool scoreFirst)
    {
        ActivityLog score = Score(1, T0, 9), rewatch = RewatchCount(T0, 2);
        ActivityLog[] both = scoreFirst ? [score, rewatch] : [rewatch, score];

        var (feed, history) = await ReadAsync([CompletedFrom(T0, "Rewatching"), .. both]);

        Assert.Equal(["Completed — Rewatch 2 — Score 9"], feed);
        Assert.Equal(["Completed — Rewatch 2 — Score 9"], history);
    }

    [Fact]
    public async Task OlderValuesOfWhatARowNamesStayOutOfLatestUpdates()
    {
        ActivityLog[] older = [RewatchCount(T0.AddDays(-7), 1), Score(1, T0.AddDays(-6), 7)];

        var (feed, history) = await ReadAsync([.. older, .. FinishedRewatch(T0), Score(1, T0.AddMinutes(2), 9)]);

        Assert.Equal(["Completed — Rewatch 2 — Score 9"], feed);
        Assert.Equal(["Completed — Rewatch 2 — Score 9", "Episode 12", "Score 7", "Rewatch count 1"], history);
    }

    [Fact]
    public async Task AnOlderScoreStaysBesideARewatchThatNamesNone()
    {
        var (feed, _) = await ReadAsync([Score(1, T0.AddDays(-6), 7), .. FinishedRewatch(T0)]);

        Assert.Equal(["Completed — Rewatch 2", "Score 7"], feed);
    }

    [Fact]
    public async Task SomethingInBetweenLeavesTheScoreARowOfItsOwn()
    {
        var (feed, history) = await ReadAsync(
            CompletedFrom(T0, "Watching"), FinishDate(T0.AddMinutes(1), "2026-02-10"), Score(1, T0.AddMinutes(2), 9));

        Assert.Equal(["Score 9", "Completed"], feed);
        Assert.Equal(["Score 9", "Finish date 2026-02-10", "Completed"], history);
    }

    [Fact]
    public async Task AFinishDateGivenWithTheCompletionIsNotInBetween()
    {
        var (feed, history) = await ReadAsync(
            CompletedFrom(T0, "Watching"), FinishDate(T0, "2026-02-10"), Score(1, T0.AddMinutes(2), 9));

        Assert.Equal(["Completed — Score 9"], feed);
        Assert.Equal(["Finish date 2026-02-10", "Completed — Score 9"], history);
    }

    // One edit of its own, whose finish date is stored before its score.
    [Fact]
    public async Task ALaterEditThatChangesSomethingBeforeItsScoreIsInBetweenItself()
    {
        var later = T0.AddMinutes(2);
        var (feed, _) = await ReadAsync(CompletedFrom(T0, "Watching"), FinishDate(later, "2026-02-10"), Score(1, later, 9));

        Assert.Equal(["Score 9", "Completed"], feed);
    }

    [Theory]
    [InlineData(300, "Completed — Score 9")]
    [InlineData(301, "Score 9", "Completed")]
    public async Task AScoreBelongsToTheCompletionForFiveMinutes(int seconds, params string[] expected)
    {
        var (feed, history) = await ReadAsync(CompletedFrom(T0, "Watching"), Score(1, T0.AddSeconds(seconds), 9));

        Assert.Equal(expected, feed);
        Assert.Equal(expected, history);
    }

    [Fact]
    public async Task OnlyTheFirstScoreAfterItBelongsToTheCompletion()
    {
        var (_, history) = await ReadAsync(CompletedFrom(T0, "Watching"), Score(1, T0.AddMinutes(1), 8), Score(1, T0.AddMinutes(2), 9));

        Assert.Equal(["Score 9", "Completed — Score 8"], history);
    }

    [Fact]
    public async Task ARewatchCountOfAnotherEditIsNotTheCompletions()
    {
        var (feed, history) = await ReadAsync(CompletedFrom(T0, "Watching"), RewatchCount(T0.AddMinutes(1), 1));

        Assert.Equal(["Rewatch count 1", "Completed"], feed);
        Assert.Equal(["Rewatch count 1", "Completed"], history);
    }

    [Fact]
    public async Task ARewatchCountSetTo0IsNotOneThatWasRaised()
    {
        var (feed, _) = await ReadAsync(CompletedFrom(T0, "Watching"), RewatchCount(T0, 0));

        Assert.Equal(["Rewatch count 0", "Completed"], feed);
    }

    [Fact]
    public async Task AnotherAnimesChangesAreNeverInBetween()
    {
        var (feed, _) = await ReadAsync(
            CompletedFrom(T0, "Watching"), CompletedFrom(T0, "OnHold", anime: 2), RewatchCount(T0, 1, anime: 2),
            Score(2, T0.AddMinutes(1), 6), Score(1, T0.AddMinutes(2), 9));

        Assert.Equal(["Completed — Rewatch 1 — Score 6", "Completed — Score 9"], feed);
    }

    [Fact]
    public async Task DeletingTheRowDeletesAllThreeRecords()
    {
        using var db = CreateDb();
        await SeedAnimeAsync(db, 1);
        await AddInOrderAsync(db, [.. FinishedRewatch(T0), Score(1, T0.AddMinutes(2), 9)]);
        var row = (await ProfileOver(db).GetActivityHistoryAsync()).Single(i => i.ChangeType == ActivityChangeType.Completed);

        await new ActivityLogDeletionService(db).DeleteAsync(row.LogIds);

        Assert.Equal("Episode 12", (await db.ActivityLogs.SingleAsync()).ChangeDetail);
        Assert.Equal(3, await db.DeletedActivityLogs.CountAsync());
    }

    // --- Added as Completed --------------------------------------------------------------------

    [Fact]
    public async Task AnAnimeAddedAsCompletedIsOneUpdate()
    {
        var (feed, history) = await ReadAsync(Added(T0, WatchStatus.Completed), Episode(1, T0, 0, 12));

        Assert.Equal(["Added to list as Completed"], feed);
        Assert.Equal(["Episodes 1-12", "Added to list as Completed"], history);
    }

    [Fact]
    public async Task AnAnimeAddedAgainAsCompletedBringsNoOlderEpisodesBack()
    {
        var (feed, _) = await ReadAsync(
            Episode(1, T0.AddDays(-3), 0, 3), Row(1, T0.AddDays(-2), ActivityChangeType.Removed, "Removed from list"),
            Added(T0, WatchStatus.Completed), Episode(1, T0, 0, 12));

        Assert.Equal(["Added to list as Completed"], feed);
    }

    [Fact]
    public async Task AnAnimeAddedAsWatchingShowsItsCountToo()
    {
        var (feed, history) = await ReadAsync(Added(T0, WatchStatus.Watching), Episode(1, T0, 0, 5));

        Assert.Equal(["Episode 5", "Added to list as Watching"], feed);
        Assert.Equal(["Episodes 1-5", "Added to list as Watching"], history);
    }

    // --- Backing out of a rewatch (activity-recording "Going back to Completed without finishing a
    // rewatch is a status change") ---------------------------------------------------------------

    [Theory]
    [InlineData("Rewatching -> Completed", "Rewatching → Completed")]
    [InlineData("OnHold -> Completed", "On hold → Completed")]
    [InlineData("Dropped -> Completed", "Dropped → Completed")]
    public async Task BackingOutOfARewatchIsInTheHistoryAlone(string detail, string summary)
    {
        var (feed, history) = await ReadAsync(
            Episode(1, T0, 2, 3), Row(1, T0.AddMinutes(1), ActivityChangeType.StatusChanged, detail, 3), Score(1, T0.AddMinutes(2), 9));

        // No completion, so the score is no part of one.
        Assert.Equal(["Score 9", "Episode 3"], feed);
        Assert.Equal(["Score 9", summary, "Episode 3"], history);
    }

    // --- The episodes a history row names ------------------------------------------------------

    [Fact]
    public async Task OneEntryThatAddedSeveralEpisodesNamesThemAll()
    {
        var (feed, history) = await ReadAsync(Episode(1, T0, 5, 12));

        Assert.Equal(["Episode 12"], feed);
        Assert.Equal(["Episodes 6-12"], history);
    }

    [Fact]
    public async Task ARunBeginsAtTheFirstEpisodeItAdded()
    {
        var (_, several) = await ReadAsync(Episode(1, T0, 3, 5), Episode(1, T0.AddMinutes(1), 5, 6), Episode(1, T0.AddMinutes(2), 6, 8));
        var (_, one) = await ReadAsync(Episode(1, T0, 3, 4));

        Assert.Equal(["Episodes 4-8"], several);
        Assert.Equal(["Episode 4"], one);
    }

    [Fact]
    public async Task AnEntryWithoutTheCountBeforeItStandsForItsOwnEpisode()
    {
        var unknown = Row(1, T0, ActivityChangeType.EpisodeIncremented, "Episode 7");

        var (_, one) = await ReadAsync(unknown);
        var (_, run) = await ReadAsync(
            Row(1, T0, ActivityChangeType.EpisodeIncremented, "Episode 7"), Episode(1, T0.AddMinutes(1), 7, 9));

        Assert.Equal(["Episode 7"], one);
        Assert.Equal(["Episodes 7-9"], run);
    }
}
