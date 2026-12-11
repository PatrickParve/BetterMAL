using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Games;
using Microsoft.EntityFrameworkCore;
using static AnimeTracker.Api.Tests.Services.Games.HigherOrLowerTestKit;
using static AnimeTracker.Api.Tests.Services.Games.TimelineTestKit;

namespace AnimeTracker.Api.Tests.Services.Games;

// add-timeline-game task 2.2 (design D4, spec `timeline-game-selection` "The pool is
// the other games' anime with a known start date" and "The five started in five
// different months"): the pool is GamePool's with a start date required, and it can
// give a game when its anime span at least five months.
public class TimelinePoolTests
{
    private static async Task<List<int>> IdsAsync(AnimeTrackerDbContext db, GameSettings settings) =>
        await TimelinePool.Query(db, settings, Now).OrderBy(a => a.Id).Select(a => a.Id).ToListAsync();

    private static async Task<bool> PlayableAsync(AnimeTrackerDbContext db, GameSettings? settings = null) =>
        await TimelinePool.PlayableAsync(TimelinePool.Query(db, settings ?? AnyAnime, Now));

    private static async Task<List<int>> MonthsAsync(AnimeTrackerDbContext db, GameSettings? settings = null) =>
        await TimelinePool.Months(TimelinePool.Query(db, settings ?? AnyAnime, Now)).OrderBy(m => m).ToListAsync();

    // ---- a start date is required ----

    [Fact]
    public async Task AnAnimeWithNoStartDateIsLeftOutWithBothYearsAny()
    {
        using var db = CreateDb();
        db.AnimeMetadata.AddRange(Dated(1, 2006, 4), Anime(2, airedFrom: null));
        await db.SaveChangesAsync();

        Assert.Equal([1], await IdsAsync(db, AnyAnime));
        // The other games can use it: the date is the only thing it lacks.
        Assert.Equal([1, 2], await GamePool.Query(db, AnyAnime, Now).OrderBy(a => a.Id).Select(a => a.Id).ToListAsync());
    }

    [Fact]
    public async Task AnAnimeWithNoStartDateIsLeftOutWhateverTheOtherSettings()
    {
        using var db = CreateDb();
        db.AnimeMetadata.AddRange(Dated(1, 2006, 4), Anime(2, airedFrom: null, mediaType: "movie"));
        db.UserAnimeEntries.AddRange(OnList(1), OnList(2));
        await db.SaveChangesAsync();

        Assert.Equal([1], await IdsAsync(db, AnyAnime with { List = GameListScope.OnlyMyList }));
        Assert.Empty(await IdsAsync(db, AnyAnime with { MediaTypes = ["movie"] }));
    }

    // ---- every setting means what it means in the other games ----

    private static async Task SeedVarietyAsync(AnimeTrackerDbContext db)
    {
        db.AnimeMetadata.AddRange(
            Dated(1, 2012, 4, rank: 50),
            Dated(2, 2009, 12, day: 31, mediaType: "movie"),
            Dated(3, 2010, 1, day: 1, mediaType: "ova", rating: "rx"),
            Anime(4, airedFrom: null),
            Anime(5, airedFrom: new DateOnly(2015, 12, 31), airingStatus: "not_yet_aired"),
            Anime(6, airedFrom: new DateOnly(2016, 1, 1), picture: null),
            Dated(7, 2013, 7, mediaType: "movie", rating: "rx"),
            Anime(8, airedFrom: null, mediaType: "movie"),
            Anime(9, airedFrom: new DateOnly(2014, 2, 3), score: null),
            Dated(10, 2011, 5, mediaType: "ona", rating: null),
            Anime(11, airedFrom: new DateOnly(2018, 8, 8), airingStatus: "not_yet_aired"),
            Dated(12, 2010, 6, mediaType: null),
            Dated(13, 2015, 12, day: 31, mediaType: "tv"),
            Dated(14, 2016, 1, day: 1, mediaType: "special"),
            Dated(15, 2014, 9, mediaType: "movie"),
            Dated(16, 2011, 2, mediaType: "tv", rating: "rx"));
        db.UserAnimeEntries.AddRange(OnList(1), OnList(7, WatchStatus.Dropped), OnList(8), OnList(13, WatchStatus.Completed));
        // 11 has aired by now, whatever its stale status says.
        db.EpisodeAirings.Add(new EpisodeAiring { AnimeId = 11, Episode = 1, AirsAtUtc = Now.AddDays(-3), FetchedAt = Now });
        await db.SaveChangesAsync();
    }

    public static readonly (string Label, GameSettings Settings)[] EverySetting =
    [
        ("any", AnyAnime),
        ("2010 to 2015", AnyAnime with { YearFrom = 2010, YearTo = 2015 }),
        ("from 2012", AnyAnime with { YearFrom = 2012 }),
        ("to 2011", AnyAnime with { YearTo = 2011 }),
        ("2010 only", AnyAnime with { YearFrom = 2010, YearTo = 2010 }),
        ("TV", AnyAnime with { MediaTypes = ["tv"] }),
        ("movie and OVA", AnyAnime with { MediaTypes = ["movie", "ova"] }),
        ("only my list", AnyAnime with { List = GameListScope.OnlyMyList }),
        ("not in my list", AnyAnime with { List = GameListScope.NotOnMyList }),
        ("hide NSFW", AnyAnime with { HideHentai = true }),
        ("everything at once", new GameSettings(2010, 2015, ["tv", "movie"], GameListScope.NotOnMyList, true)),
    ];

    [Fact]
    public async Task EverySettingNarrowsAsTheOtherGamesPoolDoes()
    {
        using var db = CreateDb();
        await SeedVarietyAsync(db);

        foreach (var (label, settings) in EverySetting)
        {
            var shared = await GamePool.Query(db, settings, Now).Select(a => new { a.Id, a.AiredFrom }).ToListAsync();
            var expected = shared.Where(a => a.AiredFrom is not null).Select(a => a.Id).Order().ToList();

            var actual = await IdsAsync(db, settings);

            Assert.True(expected.SequenceEqual(actual),
                $"{label}: expected [{string.Join(", ", expected)}], got [{string.Join(", ", actual)}]");
        }
    }

    // The same rows, read off by hand, so the comparison above can't pass by both
    // pools being wrong the same way.
    [Theory]
    [InlineData("any", new[] { 1, 2, 3, 7, 10, 11, 12, 13, 14, 15, 16 })]
    [InlineData("2010 to 2015", new[] { 1, 3, 7, 10, 12, 13, 15, 16 })]
    [InlineData("from 2012", new[] { 1, 7, 11, 13, 14, 15 })]
    [InlineData("to 2011", new[] { 2, 3, 10, 12, 16 })]
    [InlineData("2010 only", new[] { 3, 12 })]
    [InlineData("TV", new[] { 1, 11, 13, 16 })]
    [InlineData("movie and OVA", new[] { 2, 3, 7, 15 })]
    [InlineData("only my list", new[] { 1, 7, 13 })]
    [InlineData("not in my list", new[] { 2, 3, 10, 11, 12, 14, 15, 16 })]
    [InlineData("hide NSFW", new[] { 1, 2, 10, 11, 12, 13, 14, 15 })]
    [InlineData("everything at once", new[] { 15 })]
    public async Task TheSettingsLeaveExactlyTheseAnime(string label, int[] expected)
    {
        using var db = CreateDb();
        await SeedVarietyAsync(db);
        var settings = EverySetting.Single(s => s.Label == label).Settings;

        Assert.Equal(expected, await IdsAsync(db, settings));
    }

    [Fact]
    public async Task AYearRangeAndATypeLeaveOnlyThatTypeInThoseYears()
    {
        using var db = CreateDb();
        db.AnimeMetadata.AddRange(
            Dated(1, 2009, 12, day: 31), Dated(2, 2010, 1, day: 1), Dated(3, 2015, 12, day: 31),
            Dated(4, 2016, 1, day: 1), Dated(5, 2012, 6, mediaType: "movie"), Dated(6, 2013, 3));
        await db.SaveChangesAsync();

        Assert.Equal([2, 3, 6], await IdsAsync(db, AnyAnime with { YearFrom = 2010, YearTo = 2015, MediaTypes = ["tv"] }));
    }

    // ---- five different months make a game ----

    [Fact]
    public async Task FourMonthsAreNotPlayableAndFiveAre()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 4);

        Assert.False(await PlayableAsync(db));

        db.AnimeMetadata.Add(Dated(5, 2020, 2));
        await db.SaveChangesAsync();

        Assert.True(await PlayableAsync(db));
    }

    [Fact]
    public async Task TwoAnimeInOneMonthCountOnce()
    {
        using var db = CreateDb();
        // Five anime, but 2 and 3 both started in March 2004: four months.
        db.AnimeMetadata.AddRange(
            Dated(1, 2004, 1), Dated(2, 2004, 3, day: 1), Dated(3, 2004, 3, day: 31), Dated(4, 2004, 5), Dated(5, 2004, 7));
        await db.SaveChangesAsync();

        Assert.Equal(4, (await MonthsAsync(db)).Count);
        Assert.False(await PlayableAsync(db));
        Assert.Equal(5, await TimelinePool.Query(db, AnyAnime, Now).CountAsync());
    }

    [Fact]
    public async Task TheLastDayOfAMonthAndTheFirstOfTheNextAreTwoMonths()
    {
        using var db = CreateDb();
        db.AnimeMetadata.AddRange(Dated(1, 2016, 4, day: 30), Dated(2, 2016, 5, day: 1));
        await db.SaveChangesAsync();

        Assert.Equal(2, (await MonthsAsync(db)).Count);
    }

    [Fact]
    public async Task TheSameMonthOfTwoYearsIsTwoMonths()
    {
        using var db = CreateDb();
        db.AnimeMetadata.AddRange(
            Dated(1, 2015, 4), Dated(2, 2016, 4), Dated(3, 2015, 12, day: 31), Dated(4, 2016, 1, day: 1), Dated(5, 1999, 4));
        await db.SaveChangesAsync();

        Assert.Equal(5, (await MonthsAsync(db)).Count);
        Assert.True(await PlayableAsync(db));
    }

    [Fact]
    public async Task WhetherItIsPlayableFollowsTheSettings()
    {
        using var db = CreateDb();
        // Five months in all, but only four of them in 2020, and four TV.
        db.AnimeMetadata.AddRange(
            Dated(1, 2020, 1), Dated(2, 2020, 3), Dated(3, 2020, 5), Dated(4, 2020, 7, mediaType: "movie"), Dated(5, 2021, 2));
        await db.SaveChangesAsync();

        Assert.True(await PlayableAsync(db));
        Assert.False(await PlayableAsync(db, AnyAnime with { YearFrom = 2020, YearTo = 2020 }));
        Assert.False(await PlayableAsync(db, AnyAnime with { MediaTypes = ["tv"] }));
    }

    [Fact]
    public async Task ASingleYearWithFiveMonthsIsPlayable()
    {
        using var db = CreateDb();
        db.AnimeMetadata.AddRange(
            Dated(1, 2020, 1), Dated(2, 2020, 4), Dated(3, 2020, 4, day: 2), Dated(4, 2020, 7), Dated(5, 2020, 10), Dated(6, 2020, 12));
        await db.SaveChangesAsync();

        Assert.True(await PlayableAsync(db, AnyAnime with { YearFrom = 2020, YearTo = 2020 }));
    }

    [Fact]
    public async Task NoAnimeAtAllIsNotPlayable()
    {
        using var db = CreateDb();

        Assert.False(await PlayableAsync(db));
    }

    [Fact]
    public async Task UndatedAnimeAddNoMonth()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 4);
        db.AnimeMetadata.AddRange(Anime(10, airedFrom: null), Anime(11, airedFrom: null));
        await db.SaveChangesAsync();

        Assert.False(await PlayableAsync(db));
    }

    // ---- the month key and the candidates ----

    [Fact]
    public void TheMonthKeyIsTheSameThroughAMonthAndSortsAsTheDatesDo()
    {
        Assert.Equal(TimelinePool.MonthKey(new DateOnly(2016, 4, 1)), TimelinePool.MonthKey(new DateOnly(2016, 4, 30)));
        Assert.Equal(TimelinePool.MonthKey(new DateOnly(2016, 4, 30)) + 1, TimelinePool.MonthKey(new DateOnly(2016, 5, 1)));
        Assert.Equal(TimelinePool.MonthKey(new DateOnly(2015, 12, 31)) + 1, TimelinePool.MonthKey(new DateOnly(2016, 1, 1)));
        Assert.True(TimelinePool.MonthKey(new DateOnly(1999, 12, 1)) < TimelinePool.MonthKey(new DateOnly(2000, 1, 1)));
    }

    [Fact]
    public async Task TheDatabasesMonthsAreTheMonthKeys()
    {
        using var db = CreateDb();
        db.AnimeMetadata.AddRange(Dated(1, 1987, 7, day: 3), Dated(2, 2020, 12, day: 31), Dated(3, 2021, 1, day: 1));
        await db.SaveChangesAsync();

        Assert.Equal(
            [TimelinePool.MonthKey(new DateOnly(1987, 7, 3)), TimelinePool.MonthKey(new DateOnly(2020, 12, 31)), TimelinePool.MonthKey(new DateOnly(2021, 1, 1))],
            await MonthsAsync(db));
    }

    [Fact]
    public async Task ACandidateCarriesWhatTheDrawNeedsAndItsMonth()
    {
        using var db = CreateDb();
        db.AnimeMetadata.AddRange(Dated(1, 2006, 4, day: 4, rank: 1234), Anime(2, score: 8.25, airedFrom: new DateOnly(1998, 10, 24), rank: null));
        db.UserAnimeEntries.Add(OnList(2));
        await db.SaveChangesAsync();

        var candidates = (await PoolAsync(db)).OrderBy(c => c.Pick.AnimeId).ToList();

        Assert.Equal(new PickCandidate(1, 7.0, 1234, false), candidates[0].Pick);
        Assert.Equal(TimelinePool.MonthKey(new DateOnly(2006, 4, 4)), candidates[0].Month);
        Assert.Equal(new PickCandidate(2, 8.25, null, true), candidates[1].Pick);
        Assert.Equal(TimelinePool.MonthKey(new DateOnly(1998, 10, 24)), candidates[1].Month);
    }

    // ---- it translates on Npgsql ----

    [Fact]
    public void ThePoolItsMonthsAndItsCandidatesTranslateOnNpgsql()
    {
        using var db = NpgsqlDb();
        var pool = TimelinePool.Query(db, new GameSettings(2010, 2015, ["tv"], GameListScope.NotOnMyList, true), Now);

        var months = TimelinePool.Months(pool).ToQueryString();
        var candidates = pool.ToTimelineCandidates().ToQueryString();

        Assert.Contains("\"AiredFrom\" IS NOT NULL", months);
        Assert.Contains("DISTINCT", months);
        // The month key is worked out in the database, not in memory.
        Assert.Contains("date_part('year'", months);
        Assert.Contains("date_part('month'", months);
        Assert.Contains("\"MalScore\"", months);
        Assert.Contains("\"AiredFrom\" IS NOT NULL", candidates);
        Assert.Contains("\"PopularityRank\"", candidates);
    }
}
