using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Entries;

namespace AnimeTracker.Api.Tests.Services.Entries;

// A completion's text names the status before it, and reads back to it
// (fix-log-records-rewatches-and-undo design D5).
public class ActivityDetailTests
{
    [Theory]
    [InlineData(WatchStatus.Watching, "Completed from Watching")]
    [InlineData(WatchStatus.OnHold, "Completed from OnHold")]
    [InlineData(WatchStatus.PlanToWatch, "Completed from PlanToWatch")]
    [InlineData(WatchStatus.Dropped, "Completed from Dropped")]
    [InlineData(WatchStatus.Rewatching, "Completed from Rewatching")]
    public void ACompletionNamesTheStatusBeforeItAndReadsBackToIt(WatchStatus before, string detail)
    {
        Assert.Equal(detail, ActivityDetail.CompletedFrom(before));
        Assert.Equal(before, ActivityDetail.ParseCompletedFrom(detail));
    }

    [Fact]
    public void EveryStatusHasATextOfItsOwn()
    {
        var statuses = Enum.GetValues<WatchStatus>();

        Assert.Equal(statuses, statuses.Select(s => ActivityDetail.ParseCompletedFrom(ActivityDetail.CompletedFrom(s))!.Value));
    }

    [Theory]
    [InlineData("Completed")] // from an earlier version
    [InlineData("Completed from ")]
    [InlineData("Completed from 1")]
    [InlineData("Completed from Paused")]
    [InlineData("Added as Completed")]
    [InlineData("Rewatching -> Completed")]
    [InlineData(null)]
    public void AnyOtherTextReadsBackToNone(string? detail) => Assert.Null(ActivityDetail.ParseCompletedFrom(detail));

    // The log tells what an anime's status was from these (design D11).
    [Fact]
    public void AnAdditionAndAStatusChangeReadBackToTheirStatuses()
    {
        var statuses = Enum.GetValues<WatchStatus>();

        Assert.All(statuses, s => Assert.Equal(s, ActivityDetail.ParseAdded(ActivityDetail.Added(s))));
        Assert.All(
            from before in statuses from after in statuses select (before, after),
            c => Assert.Equal(c, ActivityDetail.ParseStatusChange(ActivityDetail.StatusChange(c.before, c.after))));
    }

    [Theory]
    [InlineData("Added as ")]
    [InlineData("Added as Paused")]
    [InlineData("Added as 9")]
    [InlineData("Watching -> ")]
    [InlineData("Watching -> Paused")]
    [InlineData("9 -> Watching")]
    [InlineData("Watching")]
    [InlineData("Completed from Watching")]
    [InlineData(null)]
    public void AnyOtherTextIsNeither(string? detail)
    {
        Assert.Null(ActivityDetail.ParseAdded(detail));
        Assert.Null(ActivityDetail.ParseStatusChange(detail));
    }

    [Theory]
    [InlineData(ActivityChangeType.Added, "Added as OnHold", WatchStatus.OnHold)]
    [InlineData(ActivityChangeType.StatusChanged, "OnHold -> Dropped", WatchStatus.Dropped)]
    [InlineData(ActivityChangeType.Completed, "Completed from OnHold", WatchStatus.Completed)]
    [InlineData(ActivityChangeType.Completed, "Completed", WatchStatus.Completed)]
    [InlineData(ActivityChangeType.EpisodeIncremented, "Episode 5", null)]
    public void ARowSaysWhatStatusItLeavesAnAnimeWith(ActivityChangeType type, string detail, WatchStatus? status) =>
        Assert.Equal(status, ActivityDetail.StatusAfter(new ActivityLog { ChangeType = type, ChangeDetail = detail }));
}
