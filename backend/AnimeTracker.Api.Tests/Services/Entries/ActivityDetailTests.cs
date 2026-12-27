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
}
