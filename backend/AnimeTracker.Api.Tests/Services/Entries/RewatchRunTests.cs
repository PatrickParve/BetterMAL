using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Entries;

namespace AnimeTracker.Api.Tests.Services.Entries;

// How far back a run of quick raises goes (fix-log-records-rewatches-and-undo design D10), on logs
// that the edits of UserAnimeEntryEditServiceRewatchEndTests don't come to. Every edit is five
// seconds after the one before it, and the raise that follows the run too.
public class RewatchRunTests
{
    private static readonly DateTimeOffset First = new(2026, 9, 21, 17, 0, 0, TimeSpan.Zero);

    private static ActivityLog Record(ActivityChangeType type, string? detail, int? previous = null) =>
        new() { AnimeId = 1, ChangeType = type, ChangeDetail = detail, PreviousEpisodesWatched = previous };

    private static ActivityLog Count(int from, int to) => Record(ActivityChangeType.EpisodeIncremented, $"Episode {to}", from);

    private static ActivityLog Status(string detail) => Record(ActivityChangeType.StatusChanged, detail);

    private static RewatchRun Before(int episodesWatched, params ActivityLog[][] edits)
    {
        var at = First;
        foreach (var edit in edits)
        {
            foreach (var record in edit)
                record.Timestamp = at;
            at = at.AddSeconds(5);
        }

        return RewatchRun.Before(edits.SelectMany(e => e).Reverse(), episodesWatched, at);
    }

    [Theory]
    [InlineData(ActivityChangeType.Completed, "Completed from Rewatching")]
    [InlineData(ActivityChangeType.Completed, "Completed")] // an earlier version's
    [InlineData(ActivityChangeType.StatusChanged, "Rewatching -> Completed")] // backed out
    [InlineData(ActivityChangeType.StatusChanged, "OnHold -> Completed")]
    [InlineData(ActivityChangeType.StatusChanged, "Completed -> Rewatching")]
    [InlineData(ActivityChangeType.StatusChanged, "OnHold -> Rewatching")] // "Add to watching"
    [InlineData(ActivityChangeType.Added, "Added as Watching")]
    [InlineData(ActivityChangeType.Removed, "Removed from list")]
    public void NothingFromBeforeTheRewatchIsPartOfIt(ActivityChangeType type, string detail)
    {
        ActivityLog[] five = [Count(4, 5)];

        var run = Before(6, [Count(0, 3)], [Record(type, detail)], [Count(3, 4)], five, [Count(5, 6)]);

        Assert.Equal((3, 3), (run.From, run.Records.Count));
        Assert.Contains(five[0], run.Records);
    }

    // An addition holds the count it was given, which was where I already was.
    [Fact]
    public void ACountGivenWhileAddingIsNoneOfIt()
    {
        var run = Before(6, [Record(ActivityChangeType.Added, "Added as Watching"), Count(0, 5)], [Status("Watching -> OnHold")], [Count(5, 6)]);

        Assert.Equal((5, 1), (run.From, run.Records.Count));
    }

    [Theory]
    [InlineData("Rewatching -> OnHold", "OnHold -> Rewatching")]
    [InlineData("Rewatching -> Dropped", "Dropped -> Rewatching")]
    public void SettingItAsideAndRaisingItAgainGoesOnWithIt(string aside, string pickedUp)
    {
        var run = Before(7, [Count(2, 5)], [Status(aside)], [Count(5, 6), Status(pickedUp)], [Count(6, 7)]);

        Assert.Equal(2, run.From);
        Assert.Equal(["Episode 7", "Episode 6", "Episode 5"], run.Records.Select(r => r.ChangeDetail));
    }

    [Fact]
    public void WhatElseIChangedMeanwhileIsNoneOfItsRecords()
    {
        var run = Before(
            4, [Count(2, 3)], [Record(ActivityChangeType.ScoreChanged, "Score 9")], [Record(ActivityChangeType.StartDateChanged, "Start date 2026-09-01")],
            [Count(3, 4), Record(ActivityChangeType.ScoreChanged, "Score 8")]);

        Assert.Equal(2, run.From);
        Assert.Equal(["Episode 4", "Episode 3"], run.Records.Select(r => r.ChangeDetail));
    }

    // The minute is between two raises, whatever came between them.
    [Theory]
    [InlineData(60, 4)]
    [InlineData(61, 6)]
    public void ALoweringIsNoRaiseToGoOnFrom(int seconds, int from)
    {
        ActivityLog[] log = [Count(4, 7), Count(7, 6), Count(6, 7)];
        log[0].Timestamp = First;
        log[1].Timestamp = First.AddSeconds(30);
        log[2].Timestamp = First.AddSeconds(seconds);

        Assert.Equal(from, RewatchRun.Before(log.Reverse(), 7, First.AddSeconds(seconds + 5)).From);
    }

    // One that went below no raise of the run leaves with it. One that did has taken those raises back,
    // so the run began after it. An edit takes such raises out of the log itself now (design D11), but
    // not where a sync or a deletion in the history came between.
    [Fact]
    public void ALoweringIsPartOfTheRunUnlessItWentBelowIt()
    {
        var inside = Before(7, [Count(4, 7)], [Count(7, 6)], [Count(6, 7)]);
        var below = Before(7, [Count(4, 6)], [Count(6, 2)], [Count(2, 7)]);

        Assert.Equal((4, "Episode 7, Episode 6, Episode 7"), (inside.From, string.Join(", ", inside.Records.Select(r => r.ChangeDetail))));
        Assert.Equal((2, "Episode 7"), (below.From, string.Join(", ", below.Records.Select(r => r.ChangeDetail))));
    }

    // Rows from before the count was kept say nothing of a direction.
    [Fact]
    public void ARecordWithoutTheCountBeforeItIsNoRaise()
    {
        var run = Before(6, [Record(ActivityChangeType.EpisodeIncremented, "Episode 5")], [Count(5, 6)]);

        Assert.Equal((5, 1), (run.From, run.Records.Count));
    }

    [Fact]
    public void WithNoRaiseBeforeItThereIsNoRun()
    {
        var run = Before(3);

        Assert.Equal((3, First, 0), (run.From, run.At, run.Records.Count));
        Assert.False(run.IsRushTo(7));
        Assert.True(run.IsRushTo(8));
    }
}
