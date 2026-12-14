using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Wrapped;
using static AnimeTracker.Api.Tests.Services.Wrapped.WrappedKit;

namespace AnimeTracker.Api.Tests.Services.Wrapped;

// year-wrapped "The Rewatched favourites slide" (add-year-wrapped design.md D5, tasks.md
// 2.2): the anime of the 2026 Wrapped the log moves to Rewatching inside the period, scored
// 8 or higher, in my ranking's order.
public class WrappedRewatchedFavouritesTests
{
    // An anime first completed in 2020, moved to Rewatching on the given April day of 2026
    // (the reset saved with the move) and three episodes watched the next day.
    private static (UserAnimeEntry Entry, List<ActivityLog> Rows) Rewatch(
        int animeId, int? score, int day, string from = "Completed") =>
        (Entry(Anime(animeId), score, WatchStatus.Rewatching, new DateOnly(2020, 1, 1), episodesWatched: 3),
        [
            StatusChange(animeId, On(2026, 4, day), $"{from} -> Rewatching"),
            Episodes(animeId, On(2026, 4, day), 12, 0),
            Episodes(animeId, On(2026, 4, day + 1), 0, 3),
        ]);

    private static Task<WrappedDto> BuildRewatchesAsync(
        IEnumerable<(UserAnimeEntry Entry, List<ActivityLog> Rows)> rewatches, List<int>? storedOrder = null,
        List<UserAnimeEntry>? others = null)
    {
        var all = rewatches.ToList();
        return BuildAsync([.. all.Select(r => r.Entry), .. others ?? []], [.. all.SelectMany(r => r.Rows)], storedOrder);
    }

    [Fact]
    public async Task FiveRewatchesScored10_9_9_9And8AreListedInMyRankingsOrder()
    {
        // Title order would put the three nines as 2, 3, 5; my hand order says 5, 2, 3.
        var wrapped = await BuildRewatchesAsync(
            [Rewatch(1, 8, 1), Rewatch(2, 9, 3), Rewatch(3, 9, 5), Rewatch(4, 10, 7), Rewatch(5, 9, 9)],
            storedOrder: [5, 2, 3]);

        Assert.Equal([4, 5, 2, 3, 1], wrapped.RewatchedFavourites.Select(a => a.AnimeId));
    }

    [Fact]
    public async Task ARewatchScored7IsNotListed()
    {
        var wrapped = await BuildRewatchesAsync([Rewatch(1, 9, 1), Rewatch(2, 7, 3)]);

        Assert.Equal([1], wrapped.RewatchedFavourites.Select(a => a.AnimeId));
    }

    [Fact]
    public async Task AMoveToRewatchingWithNothingWatchedInThePeriodIsNotARewatch()
    {
        // Moved on 30 November 2026, the reset saved with it, and nothing watched since.
        var moved = Entry(Anime(1), 10, WatchStatus.Rewatching, new DateOnly(2019, 1, 1), episodesWatched: 0);
        var fresh = Finished(Anime(2), 7);

        var wrapped = await BuildAsync(
            [moved, fresh],
            [StatusChange(1, On(2026, 11, 30), "Completed -> Rewatching"), Episodes(1, On(2026, 11, 30), 12, 0)]);

        Assert.Equal(1, wrapped.AnimeCount);
        Assert.Empty(wrapped.RewatchedFavourites);
    }

    [Fact]
    public async Task WatchingToRewatchingCountsAsCompletedToRewatchingDoes()
    {
        var wrapped = await BuildRewatchesAsync([Rewatch(1, 9, 1, from: "Watching"), Rewatch(2, 8, 3)]);

        Assert.Equal([1, 2], wrapped.RewatchedFavourites.Select(a => a.AnimeId));
    }

    [Fact]
    public async Task APeriodWithNoLogRowsGivesAnEmptyList()
    {
        // Completed in the period, scored 10 and rewatched once by its stored count, but the
        // log records no move to Rewatching.
        var wrapped = await BuildAsync(
        [
            Entry(Anime(1), 10, WatchStatus.Completed, new DateOnly(2026, 2, 1), rewatchCount: 1),
            Finished(Anime(2), 9),
        ]);

        Assert.Equal(2, wrapped.AnimeCount);
        Assert.Empty(wrapped.RewatchedFavourites);
    }

    [Fact]
    public async Task ARewatchedFavouriteIsNoPickButCanBeShownBesideThem()
    {
        // A rewatch never counts for the favourites, and has its own slide instead.
        var wrapped = await BuildRewatchesAsync([Rewatch(1, 10, 1)], others: [Finished(Anime(2), 8)]);

        Assert.Equal([1], wrapped.RewatchedFavourites.Select(a => a.AnimeId));
        Assert.Equal(2, wrapped.TopShow!.AnimeId);
    }
}
