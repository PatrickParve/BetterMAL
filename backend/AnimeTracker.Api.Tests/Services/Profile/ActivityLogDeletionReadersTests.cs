using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Profile;
using AnimeTracker.Api.Services.Recap;
using AnimeTracker.Api.Services.Wrapped;
using AnimeTracker.Api.Tests.Services.Wrapped;
using static AnimeTracker.Api.Tests.Services.Profile.ActivityDeletionKit;
using static AnimeTracker.Api.Tests.Services.Wrapped.WrappedKit;

namespace AnimeTracker.Api.Tests.Services.Profile;

// What the readers of the log make of a deletion (spec `activity-recording` "Recorded changes can
// be deleted", delete-edit-history-logs tasks.md 2.4): the profile's watching days, the recap and
// the year's Wrapped each read the stored log on request, so a deleted record is simply not there,
// and they read it as they read any log. Real repositories and services over one store, in the
// app's own time zone (Helsinki).
public class ActivityLogDeletionReadersTests
{
    private static ProfileWatchingDaysService WatchingDays(AnimeTrackerDbContext db) =>
        new(new UserAnimeEntryRepository(db), new ActivityLogRepository(db), new TopAnimeSelectionRepository(db), AppTime);

    private static RecapService Recap(AnimeTrackerDbContext db) =>
        new(new UserAnimeEntryRepository(db), new ActivityLogRepository(db), new TopAnimeSelectionRepository(db), AppTime);

    private static Task<WrappedStoryDto> StoryAsync(AnimeTrackerDbContext db) =>
        StoryServiceOver(db).GetStoryAsync(2026, hideScores: true);

    private static ActivityLogDeletionService Deletion(AnimeTrackerDbContext db) => new(db);

    private static List<ActivityLog> Binge(int animeId, DateTimeOffset at, int from, int count)
    {
        // one raise per episode, a minute apart, so they read as one run on one day
        List<ActivityLog> rows = [];
        for (var n = from + 1; n <= from + count; n++)
            rows.Add(Episodes(animeId, at.AddMinutes(n), n - 1, n));
        return rows;
    }

    private static async Task<List<DateOnly>> ProfileDaysAsync(AnimeTrackerDbContext db)
    {
        var profile = await WatchingDays(db).GetWatchingDaysAsync();
        return profile.Years.SelectMany(y => y.WatchingDays.Days).Select(d => d.Date).ToList();
    }

    private static async Task<List<DateOnly>> RecapDaysAsync(AnimeTrackerDbContext db)
    {
        var recap = await Recap(db).GetRecapAsync(RecapPeriod.Yearly(2026), RecapTimeFilter.Watched);
        return recap.Highlights.WatchingDays?.Days.Select(d => d.Date).ToList() ?? [];
    }

    [Fact]
    public async Task AWatchingDayWhoseOnlyRecordsAreDeletedIsGoneFromTheProfileTheRecapAndTheWrapped()
    {
        using var db = CreateDb();
        var anime = Anime(1, "Show", totalEpisodes: 12);
        var day = On(2026, 8, 14);
        var otherDay = On(2026, 8, 20);
        var thatDay = Binge(1, day, 0, 3);
        await SeedAsync(db,
            [Entry(anime, status: WatchStatus.Watching, episodesWatched: 4)],
            [.. thatDay, Episodes(1, otherDay, 3, 4)]);

        // before: 14 August is a watching day on all three, and the Wrapped's busiest
        Assert.Equal([new DateOnly(2026, 8, 14), new DateOnly(2026, 8, 20)], await ProfileDaysAsync(db));
        Assert.Equal([new DateOnly(2026, 8, 14), new DateOnly(2026, 8, 20)], await RecapDaysAsync(db));
        Assert.Equal(new DateOnly(2026, 8, 14), (await StoryAsync(db)).BusiestDay!.Date);

        await Deletion(db).DeleteAsync(thatDay.Select(r => r.EventId).ToList());

        Assert.Equal([new DateOnly(2026, 8, 20)], await ProfileDaysAsync(db));
        Assert.Equal([new DateOnly(2026, 8, 20)], await RecapDaysAsync(db));
        var story = await StoryAsync(db);
        Assert.Equal(new DateOnly(2026, 8, 20), story.BusiestDay!.Date);
        Assert.Equal(1, story.Hours!.Episodes);
    }

    [Fact]
    public async Task ADeletionThatEmptiesTheWholeLogLeavesNoWatchingDayAnywhere()
    {
        using var db = CreateDb();
        var rows = Binge(1, On(2026, 8, 14), 0, 3);
        await SeedAsync(db, [Entry(Anime(1, "Show"), status: WatchStatus.Watching, episodesWatched: 3)], rows);

        await Deletion(db).DeleteAsync(rows.Select(r => r.EventId).ToList());

        Assert.Empty(await ProfileDaysAsync(db));
        Assert.Empty(await RecapDaysAsync(db));
        Assert.Null((await StoryAsync(db)).BusiestDay);
    }

    [Fact]
    public async Task ARecapCounts8EpisodesAfter4Of12AreDeleted()
    {
        using var db = CreateDb();
        var anime = Anime(1, "Show", totalEpisodes: 12);
        List<ActivityLog> rows = [];
        for (var n = 1; n <= 12; n++)
            rows.Add(Episodes(1, On(2026, 6, n), n - 1, n)); // one a day, 12 days
        await SeedAsync(db, [Entry(anime, score: 8, status: WatchStatus.Completed, completedAt: new DateOnly(2026, 6, 12))], rows);
        var before = await Recap(db).GetRecapAsync(RecapPeriod.Yearly(2026), RecapTimeFilter.Watched);
        Assert.Equal(12, before.Stats.EpisodesWatched);

        await Deletion(db).DeleteAsync(rows.Skip(4).Take(4).Select(r => r.EventId).ToList()); // episodes 5 to 8

        var after = await Recap(db).GetRecapAsync(RecapPeriod.Yearly(2026), RecapTimeFilter.Watched);
        Assert.Equal(8, after.Stats.EpisodesWatched);
        Assert.Equal(1, after.Stats.AnimeCounted);
    }

    [Fact]
    public async Task AnAnimeCompletedInThePeriodWithEveryRecordDeletedIsStillIncludedWithItsListEntrysEpisodes()
    {
        using var db = CreateDb();
        // Only 10 of its 12 episodes were ever logged in the app; the entry holds all 12.
        var anime = Anime(1, "Show", totalEpisodes: 12);
        var rows = Binge(1, On(2026, 6, 1), 0, 10);
        await SeedAsync(db, [Entry(anime, score: 8, status: WatchStatus.Completed, completedAt: new DateOnly(2026, 6, 12))], rows);
        var before = await Recap(db).GetRecapAsync(RecapPeriod.Yearly(2026), RecapTimeFilter.Watched);
        Assert.Equal(10, before.Stats.EpisodesWatched); // what the log reaches

        await Deletion(db).DeleteAsync(rows.Select(r => r.EventId).ToList());

        var after = await Recap(db).GetRecapAsync(RecapPeriod.Yearly(2026), RecapTimeFilter.Watched);
        Assert.Equal(1, after.Stats.AnimeCounted);
        Assert.Equal([1], after.Items.Select(i => i.AnimeId));
        Assert.Equal(12, after.Stats.EpisodesWatched); // the list entry's, as for a viewing that predates tracking
    }
}
