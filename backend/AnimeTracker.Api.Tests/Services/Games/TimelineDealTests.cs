using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Games;
using Microsoft.EntityFrameworkCore;
using static AnimeTracker.Api.Tests.Services.Games.HigherOrLowerTestKit;
using static AnimeTracker.Api.Tests.Services.Games.TimelineTestKit;

namespace AnimeTracker.Api.Tests.Services.Games;

// add-timeline-game tasks 2.3 and 2.4 (design D4/D5, spec `timeline-game-selection`):
// five anime from five months and five franchises, drawn on Guess the Anime's curve
// with this game's own recent deals held back, in an order that is never the real
// one. Every test deals on a seeded Random, so a run is repeatable.
public class TimelineDealTests
{
    /// <summary>Deals <paramref name="games"/> games in a row on one seeded Random,
    /// as one Start after another would, failing if any deal comes back empty.</summary>
    private static async Task<List<List<int>>> DealManyAsync(
        AnimeTrackerDbContext db, int games, int seed = 7, GameSettings? settings = null)
    {
        var pool = await PoolAsync(db, settings);
        var deal = new TimelineDeal(db, new Random(seed));
        var deals = new List<List<int>>();
        for (var i = 0; i < games; i++)
        {
            var dealt = await deal.DealAsync(pool);
            Assert.NotNull(dealt);
            deals.Add(dealt);
        }

        return deals;
    }

    private static int Count(IEnumerable<List<int>> deals, int animeId) => deals.Count(d => d.Contains(animeId));

    private static bool Together(List<int> deal, int a, int b) => deal.Contains(a) && deal.Contains(b);

    // ---- five anime, five months ----

    [Fact]
    public async Task EveryDealIsFiveDifferentAnimeFromFiveDifferentMonths()
    {
        using var db = CreateDb();
        // Fifteen anime, three to a month over five months: a deal that ignored the
        // month would pair two of one month nine times in ten.
        for (var id = 1; id <= 15; id++)
            db.AnimeMetadata.Add(Dated(id, 2011, 1 + (id - 1) / 3 * 2, day: 1 + (id - 1) % 3 * 10));
        await db.SaveChangesAsync();
        var monthOf = (await PoolAsync(db)).ToDictionary(c => c.Pick.AnimeId, c => c.Month);

        var deals = await DealManyAsync(db, 200);

        Assert.All(deals, deal =>
        {
            Assert.Equal(TimelineDeal.Cards, deal.Count);
            Assert.Equal(5, deal.Distinct().Count());
            Assert.Equal(5, deal.Select(id => monthOf[id]).Distinct().Count());
        });
    }

    [Fact]
    public async Task TwoShowsOfTheSameMonthAreNeverDealtTogether()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 5, firstId: 10);
        db.AnimeMetadata.AddRange(Dated(1, 2016, 4, day: 1), Dated(2, 2016, 4, day: 30));
        await db.SaveChangesAsync();

        var deals = await DealManyAsync(db, 200);

        Assert.DoesNotContain(deals, deal => Together(deal, 1, 2));
        Assert.True(Count(deals, 1) > 20 && Count(deals, 2) > 20, "each of the two is dealt");
    }

    [Fact]
    public async Task TheLastDayOfAMonthAndTheFirstOfTheNextCanBeDealtTogether()
    {
        using var db = CreateDb();
        db.AnimeMetadata.AddRange(
            Dated(1, 2016, 4, day: 30), Dated(2, 2016, 5, day: 1), Dated(3, 2001, 1), Dated(4, 2003, 3), Dated(5, 2020, 9));
        await db.SaveChangesAsync();

        var deals = await DealManyAsync(db, 20);

        Assert.All(deals, deal => Assert.Equal([1, 2, 3, 4, 5], deal.Order()));
    }

    [Fact]
    public async Task FewerThanFiveMonthsGiveNoDeal()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 4);
        db.AnimeMetadata.Add(Dated(9, 2001, 1, day: 2));
        await db.SaveChangesAsync();

        Assert.Null(await new TimelineDeal(db, new Random(1)).DealAsync(await PoolAsync(db)));
    }

    // ---- five franchises ----

    [Fact]
    public async Task ARelationListedOnlyOneWayKeepsBothApart()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 6);
        // A movie (1) lists a TV series (2) among its related anime; the series lists
        // nothing. Either can be drawn first, so both directions of the read are needed.
        db.AnimeRelatedAnime.Add(Relation(1, 2, "parent_story"));
        await db.SaveChangesAsync();

        var deals = await DealManyAsync(db, 200);

        Assert.DoesNotContain(deals, deal => Together(deal, 1, 2));
        Assert.True(Count(deals, 1) > 40 && Count(deals, 2) > 40, "each of the two is dealt");
    }

    [Theory]
    [InlineData("sequel")]
    [InlineData("side_story")]
    [InlineData("alternative_version")]
    [InlineData("character")]
    [InlineData("other")]
    public async Task AnyKindOfRelationKeepsTwoApart(string relationType)
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 6);
        db.AnimeRelatedAnime.AddRange(Relation(3, 5, relationType), Relation(5, 3, relationType));
        await db.SaveChangesAsync();

        var deals = await DealManyAsync(db, 60);

        Assert.DoesNotContain(deals, deal => Together(deal, 3, 5));
    }

    [Fact]
    public async Task TwoMembersOfOneSeriesNeverMeet()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 6);
        // Built from my list into one series, with no related-anime row between them.
        await SameSeriesAsync(db, 100, 3, 4);

        var deals = await DealManyAsync(db, 200);

        Assert.DoesNotContain(deals, deal => Together(deal, 3, 4));
        Assert.True(Count(deals, 3) > 40 && Count(deals, 4) > 40, "each of the two is dealt");
    }

    [Fact]
    public async Task AnAnimeInTwoSeriesIsKeptFromTheMembersOfBoth()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 7);
        // 3 is a member of two series, as a boundary member is; 4 and 5 share none.
        await SameSeriesAsync(db, 100, 3, 4);
        await SameSeriesAsync(db, 200, 3, 5);

        var deals = await DealManyAsync(db, 200);

        Assert.DoesNotContain(deals, deal => Together(deal, 3, 4) || Together(deal, 3, 5));
        Assert.Contains(deals, deal => Together(deal, 4, 5));
    }

    [Fact]
    public async Task UnrelatedAnimeCanBeDealtTogether()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 5);
        // A relation to an anime outside the pool keeps nobody in it apart.
        db.AnimeMetadata.Add(Anime(99, airedFrom: null));
        db.AnimeRelatedAnime.AddRange(Relation(1, 99), Relation(99, 2), Relation(3, 12345));
        await SameSeriesAsync(db, 500, 4, 99);

        var deals = await DealManyAsync(db, 20);

        Assert.All(deals, deal => Assert.Equal([1, 2, 3, 4, 5], deal.Order()));
    }

    [Fact]
    public async Task APoolThatCannotBeDealtGivesNone()
    {
        using var db = CreateDb();
        // Five months, but both anime of the first month (1 and 6) are related to the
        // only anime of the second (2), so no five can span every month.
        await SeedMonthsAsync(db, 5);
        db.AnimeMetadata.Add(Dated(6, 2001, 1, day: 2));
        db.AnimeRelatedAnime.AddRange(Relation(1, 2), Relation(2, 6));
        await db.SaveChangesAsync();
        Assert.True(await TimelinePool.PlayableAsync(TimelinePool.Query(db, AnyAnime, Now)), "the months alone allow a game");

        var dealt = await new TimelineDeal(db, new Random(3)).DealAsync(await PoolAsync(db));

        Assert.Null(dealt);
    }

    [Fact]
    public async Task TheFranchiseReadFindsBothDirectionsAndEverySeriesMember()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 9);
        db.AnimeRelatedAnime.AddRange(Relation(1, 2), Relation(3, 1, "prequel"), Relation(7, 8));
        await SameSeriesAsync(db, 100, 1, 4);
        await SameSeriesAsync(db, 200, 5, 6);

        var related = await TimelineDeal.Related(db, 1).ToListAsync();

        // 1 itself comes back as a member of its own series, which changes nothing:
        // it is out of the deal once drawn.
        Assert.Equal([1, 2, 3, 4], related.Order());
    }

    [Fact]
    public void TheFranchiseReadTranslatesToOneStatementOnNpgsql()
    {
        using var db = NpgsqlDb();

        var sql = TimelineDeal.Related(db, 42).ToQueryString();

        Assert.Equal(2, sql.Split("UNION").Length - 1);
        Assert.Contains("\"AnimeRelatedAnime\"", sql);
        Assert.Contains("\"SeriesMembers\"", sql);
        Assert.Contains("EXISTS", sql);
    }

    // ---- the draw: Guess the Anime's curve ----

    /// <summary>Thirty anime of equal weight in months of their own, then the ones a
    /// test is about after them.</summary>
    private static async Task SeedCrowdAsync(AnimeTrackerDbContext db, params AnimeMetadata[] about)
    {
        await SeedMonthsAsync(db, 30);
        db.AnimeMetadata.AddRange(about);
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task PopularAnimeComeUpFarMore()
    {
        using var db = CreateDb();
        await SeedCrowdAsync(db, Dated(31, 1990, 3, rank: 500), Dated(32, 1991, 3, rank: 3000));

        var deals = await DealManyAsync(db, 400);

        // Rank 3,000 is about 1/81 of rank 500's weight on Guess the Anime's curve, and
        // a quarter on Higher or Lower's, so twenty times rarer tells the two apart.
        Assert.True(Count(deals, 32) * 20 < Count(deals, 31),
            $"rank 500 dealt {Count(deals, 31)} times, rank 3,000 {Count(deals, 32)} times");
    }

    [Fact]
    public async Task MyListIsNotPenalised()
    {
        using var db = CreateDb();
        await SeedCrowdAsync(db, Dated(31, 1990, 3, rank: 20_000), Dated(32, 1991, 3, rank: 500));
        db.UserAnimeEntries.Add(OnList(31));
        await db.SaveChangesAsync();

        var deals = await DealManyAsync(db, 400);

        var mine = Count(deals, 31);
        var popular = Count(deals, 32);
        Assert.True(Math.Abs(mine - popular) * 3 < mine + popular, $"on my list {mine}, rank 500 {popular}");
    }

    [Fact]
    public async Task APoolWithNothingPopularCanStillBeDealt()
    {
        using var db = CreateDb();
        for (var i = 0; i < 8; i++)
            db.AnimeMetadata.Add(Dated(i + 1, 1995 + i, 6, rank: 15_001 + i * 1000));
        db.AnimeMetadata.Add(Dated(9, 2010, 6, rank: null));
        await db.SaveChangesAsync();

        var deals = await DealManyAsync(db, 20);

        Assert.All(deals, deal => Assert.Equal(5, deal.Distinct().Count()));
    }

    // ---- holding recent deals back ----

    [Fact]
    public async Task RecentAppearancesAreDealtLessOften()
    {
        using var db = CreateDb();
        // Forty anime: the hold-back reaches back ten anime.
        await SeedMonthsAsync(db, 40);
        // 3 was dealt ten anime ago, just out of the window; 1 was the last dealt.
        db.TimelineAppearances.Add(new TimelineAppearance { AnimeId = 3 });
        for (var id = 30; id < 39; id++)
            db.TimelineAppearances.Add(new TimelineAppearance { AnimeId = id });
        db.TimelineAppearances.Add(new TimelineAppearance { AnimeId = 1 });
        await db.SaveChangesAsync();

        var deals = await DealManyAsync(db, 400);

        var justDealt = Count(deals, 1);
        var neverDealt = Count(deals, 2);
        var outOfTheWindow = Count(deals, 3);
        Assert.True(justDealt * 10 < neverDealt, $"just dealt {justDealt}, never dealt {neverDealt}");
        Assert.True(outOfTheWindow * 2 > neverDealt, $"out of the window {outOfTheWindow}, never dealt {neverDealt}");
    }

    [Fact]
    public async Task TheOtherGamesListsHaveNoEffect()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 40);
        db.GuessTheAnimeAppearances.Add(new GuessTheAnimeAppearance { AnimeId = 1 });
        db.HigherOrLowerAppearances.Add(new HigherOrLowerAppearance { AnimeId = 1 });
        await db.SaveChangesAsync();

        var deals = await DealManyAsync(db, 400);

        Assert.True(Count(deals, 1) * 2 > Count(deals, 2), $"1 dealt {Count(deals, 1)} times, 2 {Count(deals, 2)}");
    }

    [Fact]
    public async Task ASmallPoolAllDealtRecentlyStillDeals()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 5);
        foreach (var id in new[] { 4, 2, 5, 1, 3 })
            db.TimelineAppearances.Add(new TimelineAppearance { AnimeId = id });
        await db.SaveChangesAsync();

        var deals = await DealManyAsync(db, 10);

        Assert.All(deals, deal => Assert.Equal([1, 2, 3, 4, 5], deal.Order()));
    }

    [Fact]
    public async Task TheSameSeedDealsTheSameGame()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 60);
        var pool = await PoolAsync(db);

        var first = await new TimelineDeal(db, new Random(42)).DealAsync(pool);
        var again = await new TimelineDeal(db, new Random(42)).DealAsync(pool);
        var other = await new TimelineDeal(db, new Random(43)).DealAsync(pool);

        Assert.Equal(first, again);
        Assert.NotEqual(first, other);
    }

    // ---- the dealt order (2.4) ----

    private static readonly int[] RealOrder = [11, 22, 33, 44, 55];

    [Fact]
    public void TheDealtOrderIsNeverTheRealOne()
    {
        for (var seed = 0; seed < 3000; seed++)
        {
            var dealt = TimelineDeal.DealtOrder(RealOrder, new Random(seed));

            Assert.NotEqual(RealOrder, dealt);
            Assert.Equal(RealOrder, dealt.Order());
        }
    }

    [Fact]
    public void EachOfTheFiveReachesEachPlace()
    {
        var counts = new int[5, 5];
        for (var seed = 0; seed < 3000; seed++)
        {
            var dealt = TimelineDeal.DealtOrder(RealOrder, new Random(seed));
            for (var place = 0; place < 5; place++)
                counts[Array.IndexOf(RealOrder, dealt[place]), place]++;
        }

        // 600 each if every place were equally likely; a card's own place is a little
        // rarer, as the real order is never dealt.
        for (var card = 0; card < 5; card++)
        {
            for (var place = 0; place < 5; place++)
                Assert.InRange(counts[card, place], 480, 720);
        }
    }

    [Fact]
    public void EveryOtherOrderCanBeDealt()
    {
        var seen = new HashSet<string>();
        for (var seed = 0; seed < 3000; seed++)
            seen.Add(string.Join(",", TimelineDeal.DealtOrder(RealOrder, new Random(seed))));

        Assert.Equal(119, seen.Count);
    }

    [Fact]
    public void TheShuffleLeavesItsInputAlone()
    {
        List<int> real = [1, 2, 3, 4, 5];

        TimelineDeal.DealtOrder(real, new Random(1));

        Assert.Equal([1, 2, 3, 4, 5], real);
    }

    [Fact]
    public void FewerThanTwoDifferentAnimeComeBackAsTheyAre()
    {
        Assert.Equal([7], TimelineDeal.DealtOrder([7], new Random(1)));
        Assert.Empty(TimelineDeal.DealtOrder([], new Random(1)));
        Assert.Equal([3, 3], TimelineDeal.DealtOrder([3, 3], new Random(1)));
    }

    [Fact]
    public async Task ADealIsNeverInTheOrderTheAnimeAired()
    {
        using var db = CreateDb();
        // Exactly five, so every deal is the same five and only the order can differ;
        // the ids run in the order they aired.
        await SeedMonthsAsync(db, 5);

        var deals = await DealManyAsync(db, 600);

        Assert.DoesNotContain(deals, deal => deal.SequenceEqual([1, 2, 3, 4, 5]));
        Assert.True(deals.Select(d => string.Join(",", d)).Distinct().Count() > 100, "the orders vary");
    }
}
