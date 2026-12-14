using AnimeTracker.Api.Models;
using AnimeTracker.Api.Tests.Services.AnimeThemes;
using Microsoft.EntityFrameworkCore;
using static AnimeTracker.Api.Tests.Services.Wrapped.WrappedKit;

namespace AnimeTracker.Api.Tests.Services.Wrapped;

// WrappedService (add-year-wrapped design.md D2/D3, tasks.md 2.6) over the real repositories
// and the app's time zone, Helsinki (UTC+2 in December): year-wrapped "A year's Wrapped covers
// 20 December to 19 December", "A Wrapped shows my list as it stands" and "A Wrapped with
// nothing in it".
public class WrappedServiceTests
{
    [Fact]
    public async Task ACompletionOn19DecemberCountsInItsYearAndOneOn20DecemberInTheNext()
    {
        using var db = CreateDb();
        await SeedAsync(db,
        [
            Finished(Anime(1, "Nineteenth"), 8, new DateOnly(2026, 12, 19)),
            Finished(Anime(2, "Twentieth"), 8, new DateOnly(2026, 12, 20)),
        ]);
        var service = ServiceOver(db);

        var wrapped2026 = await service.GetWrappedAsync(2026);
        var wrapped2027 = await service.GetWrappedAsync(2027);

        Assert.Equal([1], wrapped2026.OpeningPictures.Select(a => a.AnimeId));
        Assert.Equal([2], wrapped2027.OpeningPictures.Select(a => a.AnimeId));
        Assert.Equal((new DateOnly(2025, 12, 20), new DateOnly(2026, 12, 19)), (wrapped2026.Start, wrapped2026.End));
        Assert.Equal(2026, wrapped2026.Year);
    }

    [Fact]
    public async Task EpisodesAt2330On19DecemberAnd0010On20DecemberFallOnEitherSide()
    {
        using var db = CreateDb();
        await SeedAsync(db,
            [
                Entry(Anime(1, "Late Evening"), null, WatchStatus.Watching, episodesWatched: 3),
                Entry(Anime(2, "Just After Midnight"), null, WatchStatus.Watching, episodesWatched: 2),
            ],
            [
                // 23:30 on 19 December in Helsinki is 21:30 UTC; 00:10 on the 20th is 22:10 UTC on the 19th.
                Episodes(1, On(2026, 12, 19, hourUtc: 21, minuteUtc: 30), 0, 3),
                Episodes(2, On(2026, 12, 19, hourUtc: 22, minuteUtc: 10), 0, 2),
            ]);
        var service = ServiceOver(db);

        var wrapped2026 = await service.GetWrappedAsync(2026);
        var wrapped2027 = await service.GetWrappedAsync(2027);

        Assert.Equal([1], wrapped2026.OpeningPictures.Select(a => a.AnimeId));
        Assert.Equal(3, wrapped2026.Hours!.Episodes);
        Assert.Equal(new DateOnly(2026, 12, 19), wrapped2026.BusiestDay!.Date);
        Assert.Equal([2], wrapped2027.OpeningPictures.Select(a => a.AnimeId));
        Assert.Equal(2, wrapped2027.Hours!.Episodes);
        Assert.Equal(new DateOnly(2026, 12, 20), wrapped2027.BusiestDay!.Date);
    }

    [Fact]
    public async Task AnEmptyPeriodAnswersAnimeCountZero()
    {
        using var db = CreateDb();
        StoredThemes.MarkSynced(db);
        await SeedAsync(db,
            [Finished(Anime(1), 9, new DateOnly(2024, 3, 1))],
            [Episodes(1, On(2024, 3, 1), 0, 12)]);

        var wrapped = await ServiceOver(db).GetWrappedAsync(2026);

        Assert.Equal(0, wrapped.AnimeCount);
        Assert.Empty(wrapped.OpeningPictures);
        Assert.Null(wrapped.Hours);
        Assert.Null(wrapped.TopSeries);
        Assert.Null(wrapped.BusiestDay);
        Assert.Null(wrapped.LongestStreak);
        Assert.Null(wrapped.FavouriteGenre);
        Assert.Null(wrapped.TopStudio);
        Assert.Empty(wrapped.HotTakes);
        Assert.Null(wrapped.TopShow);
        Assert.Empty(wrapped.SeasonFavourites);
        Assert.Null(wrapped.FavouriteMovie);
        Assert.Empty(wrapped.GenreFavourites);
        Assert.Empty(wrapped.RewatchedFavourites);
        Assert.Empty(wrapped.TopFive);
        Assert.Empty(wrapped.Songs);
    }

    [Fact]
    public async Task AnEditShowsTheNextTimeTheWrappedIsRead()
    {
        using var db = CreateDb();
        await SeedAsync(db, [Finished(Anime(1), 7), Finished(Anime(2), 8)]);
        var service = ServiceOver(db);
        Assert.Equal(2, (await service.GetWrappedAsync(2026)).TopShow!.AnimeId);

        var entry = await db.UserAnimeEntries.SingleAsync(e => e.AnimeId == 1);
        entry.MyScore = 10;
        await db.SaveChangesAsync();

        var wrapped = await ServiceOver(db).GetWrappedAsync(2026);
        Assert.Equal((1, 10), (wrapped.TopShow!.AnimeId, wrapped.TopShow.MyScore));
    }
}
