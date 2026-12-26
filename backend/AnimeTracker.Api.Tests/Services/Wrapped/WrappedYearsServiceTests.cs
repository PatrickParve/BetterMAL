using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Wrapped;
using AnimeTracker.Api.Tests.Services.Recap;
using static AnimeTracker.Api.Tests.Services.Wrapped.WrappedKit;

namespace AnimeTracker.Api.Tests.Services.Wrapped;

// WrappedYearsService (add-year-wrapped design.md D3, tasks.md 2.7): every year that has a
// Wrapped, oldest first, each counted as GET /api/wrapped/{year}/story counts it, the log's rows
// bucketed by the Wrapped their local date falls in (Helsinki's).
public class WrappedYearsServiceTests
{
    private static Task<List<WrappedYearDto>> YearsAsync(List<UserAnimeEntry> entries, List<ActivityLog>? logRows = null) =>
        new WrappedYearsService(new ListEntries(entries), new ListLog(logRows ?? []), AppTime).GetYearsAsync();

    [Fact]
    public async Task ALogRowOn20December2025CountsToward2026()
    {
        var watching = Entry(Anime(1), null, WatchStatus.Watching, episodesWatched: 2);

        var years = await YearsAsync([watching], [Episodes(1, On(2025, 12, 20), 0, 2)]);

        Assert.Equal([new WrappedYearDto(2026, 1)], years);
    }

    [Fact]
    public async Task ALogRowLateOn19DecemberCountsTowardItsOwnYear()
    {
        // 23:30 in Helsinki on 19 December 2025.
        var watching = Entry(Anime(1), null, WatchStatus.Watching, episodesWatched: 2);

        var years = await YearsAsync([watching], [Episodes(1, On(2025, 12, 19, hourUtc: 21, minuteUtc: 30), 0, 2)]);

        Assert.Equal([new WrappedYearDto(2025, 1)], years);
    }

    [Fact]
    public async Task ACompletionOn20DecemberCountsTowardTheNextYear()
    {
        var years = await YearsAsync(
        [
            Finished(Anime(1), 8, new DateOnly(2025, 12, 20)),
            Finished(Anime(2), 8, new DateOnly(2025, 12, 19)),
        ]);

        Assert.Equal([new WrappedYearDto(2025, 1), new WrappedYearDto(2026, 1)], years);
    }

    [Fact]
    public async Task PlanToWatchNeverCounts()
    {
        // A completion date left on an entry moved back to Plan to watch.
        var planToWatch = Entry(Anime(1), 8, WatchStatus.PlanToWatch, new DateOnly(2026, 3, 1), episodesWatched: 0);

        var years = await YearsAsync([planToWatch, Finished(Anime(2), 7, new DateOnly(2024, 5, 1))]);

        Assert.Equal([new WrappedYearDto(2024, 1)], years);
    }

    [Fact]
    public async Task AYearHoldingOnlyLoggedDecreasesIsAbsent()
    {
        var watching = Entry(Anime(1), null, WatchStatus.Watching, episodesWatched: 3);

        var years = await YearsAsync(
            [watching, Finished(Anime(2), 7, new DateOnly(2024, 5, 1))],
            [Episodes(1, On(2025, 3, 1), 10, 3)]);

        Assert.Equal([new WrappedYearDto(2024, 1)], years);
    }

    [Fact]
    public async Task ProgressForAnAnimeNoLongerOnMyListLeavesItsYearOut()
    {
        var years = await YearsAsync(
            [Finished(Anime(2), 7, new DateOnly(2024, 5, 1))],
            [Episodes(99, On(2025, 3, 1), 0, 3)]);

        Assert.Equal([new WrappedYearDto(2024, 1)], years);
    }

    [Fact]
    public async Task YearsComeOldestFirst()
    {
        var years = await YearsAsync(
        [
            Finished(Anime(1), 8, new DateOnly(2026, 2, 1)),
            Finished(Anime(2), 8, new DateOnly(2019, 7, 1)),
            Finished(Anime(3), 8, new DateOnly(2023, 1, 1)),
            Finished(Anime(4), 8, new DateOnly(2023, 6, 1)),
        ]);

        Assert.Equal([new WrappedYearDto(2019, 1), new WrappedYearDto(2023, 2), new WrappedYearDto(2026, 1)], years);
    }

    [Fact]
    public async Task EachYearsCountIsItsStorysAnimeCountOnASeededWorld()
    {
        using var db = RecapWorld.CreateDb();
        await RecapWorld.SeedAsync(db);
        var years = await new WrappedYearsService(new UserAnimeEntryRepository(db), new ActivityLogRepository(db), AppTime)
            .GetYearsAsync();
        var stories = StoryServiceOver(db);

        var counts = new List<WrappedYearDto>();
        for (var year = 2015; year <= 2028; year++)
        {
            var story = await stories.GetStoryAsync(year, hideScores: true);
            if (story.AnimeCount > 0)
                counts.Add(new WrappedYearDto(year, story.AnimeCount));
        }

        Assert.Equal(counts, years);
        // The world reaches across several years, both sides of 20 December included.
        Assert.True(years.Count >= 5);
        Assert.Contains(years, y => y.Year == 2026);
    }
}
