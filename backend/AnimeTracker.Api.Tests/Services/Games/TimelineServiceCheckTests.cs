using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Games;
using Microsoft.EntityFrameworkCore;
using static AnimeTracker.Api.Tests.Services.Games.HigherOrLowerTestKit;
using static AnimeTracker.Api.Tests.Services.Games.TimelineServiceTests;
using static AnimeTracker.Api.Tests.Services.Games.TimelineTestKit;

namespace AnimeTracker.Api.Tests.Services.Games;

// add-timeline-game tasks 3.5 and 3.6 (design D7): a check judges places, answers with
// the real order, and ends the game in the same save; End ends it and says nothing.
// Anime 1 to 5 aired in that order throughout, one month apart.
public class TimelineServiceCheckTests
{
    private static readonly int[] RealOrder = [1, 2, 3, 4, 5];

    private static async Task<int> RunCountAsync(AnimeTrackerDbContext db) => await db.TimelineRuns.CountAsync();

    private static async Task<List<int>> AppearancesAsync(AnimeTrackerDbContext db) =>
        await db.TimelineAppearances.AsNoTracking().OrderBy(a => a.Id).Select(a => a.AnimeId).ToListAsync();

    private static IEnumerable<int[]> Orders(int[] items)
    {
        if (items.Length <= 1)
        {
            yield return items;
            yield break;
        }

        foreach (var first in items)
        {
            foreach (var rest in Orders(items.Where(i => i != first).ToArray()))
                yield return [first, .. rest];
        }
    }

    // ---- refusals ----

    [Fact]
    public async Task CheckingAGameNotInProgressIsNotFound()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 5);

        await Assert.ThrowsAsync<TimelineRunNotFoundException>(() => Make(db).CheckAsync(404, RealOrder));
    }

    [Theory]
    [InlineData(new[] { 1, 2, 3, 4 })]
    [InlineData(new[] { 1, 2, 3, 4, 5, 6 })]
    [InlineData(new[] { 1, 1, 2, 3, 4 })]
    [InlineData(new[] { 1, 2, 3, 4, 9 })]
    [InlineData(new[] { 5, 4, 3, 2, 1, 1 })]
    [InlineData(new int[0])]
    public async Task AnOrderThatIsNotTheGamesFiveIsRefusedAndTheGameCarriesOn(int[] order)
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 6);
        var run = await AddTimelineRunAsync(db, [2, 1, 3, 5, 4]);

        await Assert.ThrowsAsync<TimelineOrderMismatchException>(() => Make(db).CheckAsync(run.Id, order));

        var kept = await db.TimelineRuns.AsNoTracking().SingleAsync();
        Assert.Equal(run.Id, kept.Id);
        Assert.Equal([2, 1, 3, 5, 4], kept.AnimeIds);
    }

    [Fact]
    public async Task AGameNoLongerInProgressIsNotFoundWhateverTheOrder()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 5);

        await Assert.ThrowsAsync<TimelineRunNotFoundException>(() => Make(db).CheckAsync(404, [9, 9]));
    }

    // ---- the scoring ----

    [Fact]
    public async Task EveryOrderOfOneDealIsScoredByPlacesAndFourIsNeverRight()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 5);
        var service = Make(db);
        var tally = new Dictionary<int, int>();

        foreach (var order in Orders(RealOrder))
        {
            var run = await AddTimelineRunAsync(db, [2, 1, 3, 5, 4]);

            var result = await service.CheckAsync(run.Id, order);

            var right = Enumerable.Range(0, 5).Count(place => order[place] == RealOrder[place]);
            Assert.Equal(right, result.RightPlaces);
            Assert.Equal(order, result.Placed);
            Assert.Equal(RealOrder, result.Cards.Select(c => c.AnimeId));
            Assert.Equal(
                Enumerable.Range(0, 5).Select(place => order[place] == RealOrder[place]),
                result.Cards.Select(c => c.RightPlace));
            tally[result.RightPlaces] = tally.GetValueOrDefault(result.RightPlaces) + 1;
        }

        // 120 orders: 44 with none in place, 45 with one, 20 with two, 10 with three,
        // none with four (the fifth would be in place too) and 1 with all five.
        Assert.Equal(new Dictionary<int, int> { [0] = 44, [1] = 45, [2] = 20, [3] = 10, [5] = 1 }, tally);
        Assert.Equal(0, await RunCountAsync(db));
    }

    [Fact]
    public async Task TwoCardsSwappedLeaveTheOtherThreeInTheRightPlace()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 5);
        var run = await AddTimelineRunAsync(db, [5, 4, 3, 2, 1]);

        var result = await Make(db).CheckAsync(run.Id, [2, 1, 3, 4, 5]);

        Assert.Equal(3, result.RightPlaces);
        Assert.Equal([false, false, true, true, true], result.Cards.Select(c => c.RightPlace));
    }

    [Fact]
    public async Task ADealtOrderCheckedAsItIsIsCheckedAndIsNeverPerfect()
    {
        using var db = CreateDb();
        // Exactly five, so every game deals the same five and only the order differs.
        await SeedMonthsAsync(db, 5);

        for (var seed = 0; seed < 60; seed++)
        {
            var service = Make(db, seed);
            var game = await service.StartAsync(AnyAnime);
            var dealt = game.Cards.Select(c => c.AnimeId).ToList();

            var result = await service.CheckAsync(game.Id, dealt);

            Assert.Equal(dealt, result.Placed);
            Assert.InRange(result.RightPlaces, 0, 3);
        }
    }

    [Fact]
    public async Task TheResultHasTheFullTitlesTheDatesAndWhetherEachIsOnMyList()
    {
        using var db = CreateDb();
        db.AnimeMetadata.AddRange(
            Dated(1, 1998, 4, day: 3), Dated(2, 2006, 4, day: 4, mediaType: "movie"), Dated(3, 2011, 10, day: 2),
            Dated(4, 2016, 7, day: 1), Dated(5, 2021, 4, day: 1));
        await db.SaveChangesAsync();
        var shamanKing = await db.AnimeMetadata.SingleAsync(a => a.Id == 5);
        shamanKing.Title = "Shaman King (2021)";
        shamanKing.EnglishTitle = "Shaman King (2021)";
        var berserk = await db.AnimeMetadata.SingleAsync(a => a.Id == 4);
        berserk.Title = "Berserk";
        berserk.EnglishTitle = "Berserk (2016)";
        db.UserAnimeEntries.AddRange(OnList(2, WatchStatus.Completed), OnList(5));
        await db.SaveChangesAsync();
        var run = await AddTimelineRunAsync(db, [5, 3, 1, 4, 2]);

        var result = await Make(db).CheckAsync(run.Id, [5, 3, 1, 4, 2]);

        var cards = result.Cards;
        Assert.Equal([1, 2, 3, 4, 5], cards.Select(c => c.AnimeId));
        Assert.Equal([(1998, 4), (2006, 4), (2011, 10), (2016, 7), (2021, 4)], cards.Select(c => (c.Year!.Value, c.Month!.Value)));
        Assert.Equal(("Shaman King (2021)", "Shaman King (2021)"), (cards[4].Title, cards[4].EnglishTitle));
        Assert.Equal(("Berserk", "Berserk (2016)"), (cards[3].Title, cards[3].EnglishTitle));
        Assert.Equal([false, true, false, false, true], cards.Select(c => c.InMyList));
        Assert.Equal("movie", cards[1].MediaType);
        Assert.Equal("https://img/2.jpg", cards[1].PictureUrl);
        // 4 sits in the fourth place either way.
        Assert.Equal(1, result.RightPlaces);
        Assert.True(cards[3].RightPlace);
    }

    [Fact]
    public async Task TheRealOrderFollowsTheDatesNotTheIds()
    {
        using var db = CreateDb();
        // The higher the id, the earlier it aired; two share a year, months apart.
        db.AnimeMetadata.AddRange(
            Dated(10, 2020, 11), Dated(20, 2020, 2), Dated(30, 2009, 6), Dated(40, 1995, 12, day: 31), Dated(50, 1979, 1, day: 1));
        await db.SaveChangesAsync();
        var run = await AddTimelineRunAsync(db, [10, 20, 30, 40, 50]);

        var result = await Make(db).CheckAsync(run.Id, [10, 20, 30, 40, 50]);

        Assert.Equal([50, 40, 30, 20, 10], result.Cards.Select(c => c.AnimeId));
        Assert.Equal([1979, 1995, 2009, 2020, 2020], result.Cards.Select(c => c.Year!.Value));
        Assert.Equal([1, 12, 6, 2, 11], result.Cards.Select(c => c.Month!.Value));
        Assert.Equal(1, result.RightPlaces);
        Assert.True(result.Cards[2].RightPlace);
    }

    [Fact]
    public async Task ADateThatHasGoneSinceTheDealSortsLastWithNoDate()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 5);
        var run = await AddTimelineRunAsync(db, [2, 1, 3, 5, 4]);
        (await db.AnimeMetadata.SingleAsync(a => a.Id == 2)).AiredFrom = null;
        await db.SaveChangesAsync();

        var result = await Make(db).CheckAsync(run.Id, [1, 3, 4, 5, 2]);

        Assert.Equal([1, 3, 4, 5, 2], result.Cards.Select(c => c.AnimeId));
        Assert.Equal((null, null), (result.Cards[4].Year, result.Cards[4].Month));
        Assert.Equal(5, result.RightPlaces);
    }

    // ---- the check ends the game ----

    [Fact]
    public async Task ACheckEndsTheGameAndASecondCheckIsNotFound()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 5);
        var run = await AddTimelineRunAsync(db, [2, 1, 3, 5, 4]);
        var service = Make(db);

        await service.CheckAsync(run.Id, [1, 2, 3, 5, 4]);

        Assert.Equal(0, await RunCountAsync(db));
        await Assert.ThrowsAsync<TimelineRunNotFoundException>(() => service.CheckAsync(run.Id, [1, 2, 3, 5, 4]));
    }

    [Fact]
    public async Task TwoChecksAtOnceGetOneResultAndOneNotFound()
    {
        const string name = "timeline-two-checks";
        using var tabOne = CreateDb(name);
        await SeedMonthsAsync(tabOne, 5);
        var run = await AddTimelineRunAsync(tabOne, [2, 1, 3, 5, 4]);
        // Tab one has read the game and is about to save the check when tab two's
        // check of the same game lands: tab one's run is stale.
        TimelineCheckDto? other = null;
        var landed = false;
        tabOne.SavingChanges += (_, _) =>
        {
            if (landed)
                return;
            landed = true;
            using var tabTwo = CreateDb(name);
            other = Make(tabTwo).CheckAsync(run.Id, [5, 4, 3, 2, 1]).GetAwaiter().GetResult();
        };

        await Assert.ThrowsAsync<TimelineRunNotFoundException>(() => Make(tabOne).CheckAsync(run.Id, RealOrder));

        Assert.NotNull(other);
        Assert.Equal([5, 4, 3, 2, 1], other.Placed);
        using var check = CreateDb(name);
        Assert.Equal(0, await RunCountAsync(check));
    }

    [Fact]
    public async Task ACheckOfAGameNamingAnAnimeNoLongerStoredEndsItAndIsNotFound()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 4);
        var run = await AddTimelineRunAsync(db, [2, 1, 99, 4, 3]);

        await Assert.ThrowsAsync<TimelineRunNotFoundException>(() => Make(db).CheckAsync(run.Id, [1, 2, 3, 4, 99]));

        Assert.Equal(0, await RunCountAsync(db));
    }

    // ---- End game (3.6) ----

    [Fact]
    public async Task EndRemovesTheGame()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 5);
        var run = await AddTimelineRunAsync(db, [2, 1, 3, 5, 4]);

        await Make(db).EndAsync(run.Id);

        Assert.Equal(0, await RunCountAsync(db));
    }

    [Fact]
    public async Task EndingAGameNotInProgressIsNotFound()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 5);

        await Assert.ThrowsAsync<TimelineRunNotFoundException>(() => Make(db).EndAsync(404));
    }

    [Fact]
    public async Task AGameCheckedOrEndedCanBeNeitherCheckedNorEndedAgain()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 5);
        var service = Make(db);
        var checkedRun = await AddTimelineRunAsync(db, [2, 1, 3, 5, 4]);
        await service.CheckAsync(checkedRun.Id, RealOrder);
        var endedRun = await AddTimelineRunAsync(db, [2, 1, 3, 5, 4]);
        await service.EndAsync(endedRun.Id);

        await Assert.ThrowsAsync<TimelineRunNotFoundException>(() => service.EndAsync(checkedRun.Id));
        await Assert.ThrowsAsync<TimelineRunNotFoundException>(() => service.CheckAsync(endedRun.Id, RealOrder));
        await Assert.ThrowsAsync<TimelineRunNotFoundException>(() => service.EndAsync(endedRun.Id));
    }

    [Fact]
    public async Task AnEndThatACheckBeatsIsNotFound()
    {
        const string name = "timeline-end-after-check";
        using var tabOne = CreateDb(name);
        await SeedMonthsAsync(tabOne, 5);
        var run = await AddTimelineRunAsync(tabOne, [2, 1, 3, 5, 4]);
        var landed = false;
        tabOne.SavingChanges += (_, _) =>
        {
            if (landed)
                return;
            landed = true;
            using var tabTwo = CreateDb(name);
            Make(tabTwo).CheckAsync(run.Id, RealOrder).GetAwaiter().GetResult();
        };

        await Assert.ThrowsAsync<TimelineRunNotFoundException>(() => Make(tabOne).EndAsync(run.Id));
    }

    [Fact]
    public async Task EndingAReplacedGameIsNotFoundAndLeavesTheNewOne()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 30);
        var first = await Make(db, 1).StartAsync(AnyAnime);
        var second = await Make(db, 2).StartAsync(AnyAnime);

        await Assert.ThrowsAsync<TimelineRunNotFoundException>(() => Make(db).EndAsync(first.Id));

        Assert.Equal(second.Id, (await db.TimelineRuns.AsNoTracking().SingleAsync()).Id);
    }

    // ---- what a game leaves behind ----

    [Fact]
    public async Task TheAppearancesSurviveACheckAndAnEndAndNoRunIsLeft()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 30);
        var service = Make(db);

        var checkedGame = await service.StartAsync(AnyAnime);
        await service.CheckAsync(checkedGame.Id, checkedGame.Cards.Select(c => c.AnimeId).ToList());

        Assert.Equal(0, await RunCountAsync(db));
        Assert.Equal(checkedGame.Cards.Select(c => c.AnimeId), await AppearancesAsync(db));

        var endedGame = await service.StartAsync(AnyAnime);
        await service.EndAsync(endedGame.Id);

        Assert.Equal(0, await RunCountAsync(db));
        Assert.Equal(
            checkedGame.Cards.Select(c => c.AnimeId).Concat(endedGame.Cards.Select(c => c.AnimeId)),
            await AppearancesAsync(db));
    }

    [Fact]
    public async Task AfterACheckTheReadShowsNoGame()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 5);
        var service = Make(db);
        var game = await service.StartAsync(AnyAnime);

        await service.CheckAsync(game.Id, RealOrder);

        Assert.Null((await service.GetStateAsync(false)).Game);
    }
}
