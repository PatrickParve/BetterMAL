using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Games;
using Microsoft.EntityFrameworkCore;
using static AnimeTracker.Api.Tests.Services.Games.GuessTheAnimeTestKit;
using static AnimeTracker.Api.Tests.Services.Games.GuessTheThemeTestKit;
using static AnimeTracker.Api.Tests.Services.Games.HigherOrLowerTestKit;
using static AnimeTracker.Api.Tests.Services.Games.TimelineTestKit;

namespace AnimeTracker.Api.Tests.Services.Games;

// add-timeline-game tasks 3.2-3.4: TimelineService's state read, pool count and Start
// on InMemory. Checking and ending are in TimelineServiceCheckTests.
public class TimelineServiceTests
{
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    // The deal and the lobby reads share the service's Random, as they do in the app.
    internal static TimelineService Make(AnimeTrackerDbContext db, int seed = 11)
    {
        var random = new Random(seed);
        return new TimelineService(db, new TimelineDeal(db, random), new GameLobbyReads(db, random));
    }

    private static async Task<TimelineRun?> StoredRunAsync(AnimeTrackerDbContext db) =>
        await db.TimelineRuns.AsNoTracking().SingleOrDefaultAsync();

    private static async Task<List<int>> AppearancesAsync(AnimeTrackerDbContext db) =>
        await db.TimelineAppearances.AsNoTracking().OrderBy(a => a.Id).Select(a => a.AnimeId).ToListAsync();

    // ---- the read both pages open on (3.2) ----

    [Fact]
    public async Task WithNoGameTheReadHasNoGame()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 6);

        var state = await Make(db).GetStateAsync(hideHentai: false);

        Assert.Null(state.Game);
    }

    [Fact]
    public async Task AGameInProgressIsInTheReadWithItsCardsInTheOrderDealt()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 6);
        var run = await AddTimelineRunAsync(db, [3, 1, 5, 2, 4]);

        var game = (await Make(db).GetStateAsync(false)).Game;

        Assert.NotNull(game);
        Assert.Equal(run.Id, game.Id);
        Assert.Equal([3, 1, 5, 2, 4], game.Cards.Select(c => c.AnimeId));
        var card = game.Cards[0];
        Assert.Equal("Anime 3", card.Title);
        Assert.Equal("English 3", card.EnglishTitle);
        Assert.Equal("https://img/3.jpg", card.PictureUrl);
        Assert.Equal("tv", card.MediaType);
    }

    [Fact]
    public async Task ACardsTitlesLoseAYearInBracketsAtTheirEnd()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 5);
        var shamanKing = await db.AnimeMetadata.SingleAsync(a => a.Id == 1);
        shamanKing.Title = "Shaman King (2021)";
        shamanKing.EnglishTitle = "Shaman King (2021)";
        var berserk = await db.AnimeMetadata.SingleAsync(a => a.Id == 2);
        berserk.Title = "Berserk";
        berserk.EnglishTitle = "Berserk (2016)";
        var pokemon = await db.AnimeMetadata.SingleAsync(a => a.Id == 3);
        pokemon.Title = "Pokémon: The Movie 2000";
        pokemon.EnglishTitle = null;
        await db.SaveChangesAsync();
        await AddTimelineRunAsync(db, [2, 1, 3, 5, 4]);

        var cards = (await Make(db).GetStateAsync(false)).Game!.Cards.ToDictionary(c => c.AnimeId);

        Assert.Equal(("Shaman King", "Shaman King"), (cards[1].Title, cards[1].EnglishTitle));
        Assert.Equal(("Berserk", "Berserk"), (cards[2].Title, cards[2].EnglishTitle));
        Assert.Equal("Pokémon: The Movie 2000", cards[3].Title);
        Assert.Null(cards[3].EnglishTitle);
    }

    [Fact]
    public async Task TheSerialisedStateHoldsNoStartDateYearOrMonthOfTheFive()
    {
        using var db = CreateDb();
        db.AnimeMetadata.AddRange(
            Named(Anime(1, airedFrom: new DateOnly(2021, 4, 1)), "Shaman King (2021)", "Shaman King (2021)"),
            Named(Anime(2, airedFrom: new DateOnly(2016, 7, 1)), "Berserk", "Berserk (2016)"),
            Named(Anime(3, airedFrom: new DateOnly(2011, 10, 9)), "Mirai Nikki (TV)", "The Future Diary"),
            Named(Anime(4, airedFrom: new DateOnly(1999, 7, 17), mediaType: "movie"), "Pokémon: The Movie 2000", null),
            Named(Anime(5, airedFrom: new DateOnly(1988, 7, 16), mediaType: "movie"), "Akira", "Akira"),
            // The years the setup screen offers come from these two, not from the five.
            Anime(6, airedFrom: new DateOnly(1963, 1, 1), rank: 1),
            Anime(7, airedFrom: new DateOnly(2025, 1, 1), rank: 2));
        await db.SaveChangesAsync();
        await AddTimelineRunAsync(db, [3, 5, 1, 4, 2]);

        var state = await Make(db).GetStateAsync(false);
        var json = JsonSerializer.Serialize(state, Wire);

        Assert.Equal(5, state.Game!.Cards.Count);
        Assert.Equal(new GameYearsDto(1963, 2025), state.Years);
        foreach (var year in new[] { "2021", "2016", "2011", "1999", "1988" })
            Assert.DoesNotContain(year, json);
        Assert.DoesNotMatch(new Regex(@"\((?:19|20)[0-9]{2}\)"), json);
        using var doc = JsonDocument.Parse(json);
        var names = new SortedSet<string>(StringComparer.Ordinal);
        CollectNames(doc.RootElement.GetProperty("game"), names);
        Assert.Equal(["animeId", "cards", "englishTitle", "id", "mediaType", "pictureUrl", "title"], names);
    }

    private static AnimeMetadata Named(AnimeMetadata anime, string title, string? english)
    {
        anime.Title = title;
        anime.EnglishTitle = english;
        return anime;
    }

    private static void CollectNames(JsonElement element, ISet<string> names)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                names.Add(property.Name);
                CollectNames(property.Value, names);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                CollectNames(item, names);
        }
    }

    [Fact]
    public async Task ARunNamingAnAnimeNoLongerStoredIsNoGame()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 4);
        await AddTimelineRunAsync(db, [1, 2, 3, 4, 99]);

        var state = await Make(db).GetStateAsync(false);

        Assert.Null(state.Game);
        // A read can't delete it; the next Start replaces it.
        Assert.NotNull(await StoredRunAsync(db));
    }

    [Fact]
    public async Task TheYearsAndPostersAreTheLobbysAndFollowHideNsfw()
    {
        using var db = CreateDb();
        db.AnimeMetadata.AddRange(
            Anime(1, airedFrom: new DateOnly(1970, 5, 5), rating: "rx", rank: 1),
            Anime(2, airedFrom: new DateOnly(2001, 5, 5), rank: 2),
            Anime(3, airedFrom: new DateOnly(2019, 5, 5), rank: 3));
        await db.SaveChangesAsync();

        var shown = await Make(db).GetStateAsync(hideHentai: false);
        var hidden = await Make(db).GetStateAsync(hideHentai: true);

        Assert.Equal(new GameYearsDto(1970, 2019), shown.Years);
        Assert.Equal(new GameYearsDto(2001, 2019), hidden.Years);
        Assert.Equal(2, hidden.Pictures.Count);
        Assert.DoesNotContain("https://img/1.jpg", hidden.Pictures);
    }

    [Fact]
    public async Task AGameKeepsItsCardsWhateverHideNsfwSaysNow()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 5);
        (await db.AnimeMetadata.SingleAsync(a => a.Id == 4)).Rating = "rx";
        await db.SaveChangesAsync();
        await AddTimelineRunAsync(db, [5, 4, 3, 2, 1]);

        var game = (await Make(db).GetStateAsync(hideHentai: true)).Game;

        Assert.Equal([5, 4, 3, 2, 1], game!.Cards.Select(c => c.AnimeId));
    }

    [Fact]
    public async Task WithNothingStoredTheReadStillAnswers()
    {
        using var db = CreateDb();

        var state = await Make(db).GetStateAsync(false);

        Assert.Null(state.Game);
        Assert.Null(state.Years);
        Assert.Empty(state.Pictures);
    }

    // ---- the pool count (3.3) ----

    [Theory]
    [InlineData(2016, 2015)]
    [InlineData(0, null)]
    [InlineData(null, 10_000)]
    public async Task SettingsThatCannotDescribeAGameAreRefused(int? from, int? to)
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 6);

        await Assert.ThrowsAsync<GameSettingsException>(
            () => Make(db).GetPoolAsync(AnyAnime with { YearFrom = from, YearTo = to }));
    }

    [Fact]
    public async Task AnUnknownListSettingIsRefused()
    {
        using var db = CreateDb();

        await Assert.ThrowsAsync<GameSettingsException>(
            () => Make(db).GetPoolAsync(AnyAnime with { List = (GameListScope)9 }));
    }

    [Fact]
    public async Task TheCountIsThePoolAndFourMonthsAreNotEnough()
    {
        using var db = CreateDb();
        // Five eligible anime in four months, one with no start date, one with no score.
        await SeedMonthsAsync(db, 4);
        db.AnimeMetadata.AddRange(Dated(5, 2001, 2, day: 2), Anime(6, airedFrom: null), Anime(7, score: null, airedFrom: new DateOnly(2010, 1, 1)));
        await db.SaveChangesAsync();
        var service = Make(db);

        Assert.Equal(new GamePoolDto(5, false), await service.GetPoolAsync(AnyAnime));

        db.AnimeMetadata.Add(Dated(8, 2030, 1));
        await db.SaveChangesAsync();

        Assert.Equal(new GamePoolDto(6, true), await service.GetPoolAsync(AnyAnime));
    }

    [Fact]
    public async Task TheCountFollowsTheSettings()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 30);
        db.UserAnimeEntries.AddRange(OnList(1), OnList(2), OnList(3));
        await db.SaveChangesAsync();
        var service = Make(db);

        Assert.Equal(new GamePoolDto(3, false), await service.GetPoolAsync(AnyAnime with { List = GameListScope.OnlyMyList }));
        Assert.Equal(new GamePoolDto(27, true), await service.GetPoolAsync(AnyAnime with { List = GameListScope.NotOnMyList }));
        // January 2001 to June 2003: twelve in 2002.
        Assert.Equal(new GamePoolDto(12, true), await service.GetPoolAsync(AnyAnime with { YearFrom = 2002, YearTo = 2002 }));
        Assert.Equal(new GamePoolDto(0, false), await service.GetPoolAsync(AnyAnime with { MediaTypes = ["movie"] }));
        // No type at all is every type.
        Assert.Equal(new GamePoolDto(30, true), await service.GetPoolAsync(AnyAnime with { MediaTypes = [] }));
    }

    // ---- Start (3.4) ----

    [Fact]
    public async Task StartDealsFiveAndKeepsThemInTheOrderDealtWithTheSettings()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 30);
        var settings = new GameSettings(2001, 2002, ["tv", "tv"], GameListScope.NotOnMyList, true);

        var game = await Make(db).StartAsync(settings);

        var run = await StoredRunAsync(db);
        Assert.NotNull(run);
        Assert.Equal(run.Id, game.Id);
        Assert.Equal(5, game.Cards.Count);
        Assert.Equal(game.Cards.Select(c => c.AnimeId), run.AnimeIds);
        Assert.Equal(5, run.AnimeIds.Distinct().Count());
        Assert.All(run.AnimeIds, id => Assert.InRange(id, 1, 24));
        Assert.Equal((2001, 2002), (run.YearFrom, run.YearTo));
        Assert.Equal(["tv"], run.MediaTypes);
        Assert.Equal(GameListScope.NotOnMyList, run.ListScope);
        Assert.True(run.HideHentai);
        // One appearance per card, in the order dealt.
        Assert.Equal(run.AnimeIds, await AppearancesAsync(db));
    }

    [Fact]
    public async Task StartAnswersTheCardsWithTheirTitlesShortened()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 5);
        var remake = await db.AnimeMetadata.SingleAsync(a => a.Id == 3);
        remake.Title = "Hunter x Hunter (2011)";
        await db.SaveChangesAsync();

        var game = await Make(db).StartAsync(AnyAnime);

        Assert.Equal("Hunter x Hunter", game.Cards.Single(c => c.AnimeId == 3).Title);
    }

    [Fact]
    public async Task StartingAgainReplacesTheGameAndKeepsTheAppearancesOfBoth()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 30);
        var first = await Make(db, 1).StartAsync(AnyAnime);

        var second = await Make(db, 2).StartAsync(AnyAnime);

        var run = await StoredRunAsync(db);
        Assert.Equal(second.Id, run!.Id);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(10, (await AppearancesAsync(db)).Count);
    }

    [Fact]
    public async Task HideNsfwIsKeptByTheGame()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 10);
        foreach (var anime in await db.AnimeMetadata.Where(a => a.Id <= 5).ToListAsync())
            anime.Rating = "rx";
        await db.SaveChangesAsync();

        var game = await Make(db).StartAsync(AnyAnime with { HideHentai = true });

        Assert.All(game.Cards, c => Assert.InRange(c.AnimeId, 6, 10));
        Assert.True((await StoredRunAsync(db))!.HideHentai);
        // Turning Hide NSFW off afterwards changes none of the five.
        Assert.Equal(game.Cards.Select(c => c.AnimeId), (await Make(db).GetStateAsync(false)).Game!.Cards.Select(c => c.AnimeId));
    }

    public static TheoryData<string> Refusals => ["bad settings", "too few months", "a deal that fails"];

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task ARefusedStartLeavesTheGameInProgressAsItWas(string refusal)
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 5);
        db.AnimeMetadata.Add(Dated(6, 2001, 1, day: 2));
        // 1 and 6, the two anime of January 2001, are both related to 2, February's
        // only anime, so these five months can't be dealt.
        db.AnimeRelatedAnime.AddRange(Relation(1, 2), Relation(6, 2));
        // On my list: four anime from four months (January, March, April, May).
        db.UserAnimeEntries.AddRange(OnList(3), OnList(4), OnList(5), OnList(6));
        await db.SaveChangesAsync();
        var run = await AddTimelineRunAsync(db, [3, 1, 2, 5, 4]);
        var service = Make(db);

        Task start = refusal switch
        {
            "bad settings" => Assert.ThrowsAsync<GameSettingsException>(
                () => service.StartAsync(AnyAnime with { YearFrom = 2002, YearTo = 2001 })),
            "too few months" => Assert.ThrowsAsync<TimelineNotPlayableException>(
                () => service.StartAsync(AnyAnime with { List = GameListScope.OnlyMyList })),
            _ => Assert.ThrowsAsync<TimelineNotPlayableException>(() => service.StartAsync(AnyAnime)),
        };
        await start;

        var kept = await StoredRunAsync(db);
        Assert.Equal(run.Id, kept!.Id);
        Assert.Equal([3, 1, 2, 5, 4], kept.AnimeIds);
        Assert.Empty(await AppearancesAsync(db));
    }

    [Fact]
    public async Task TheOtherGamesRunsAreUntouched()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 30);
        var higherOrLower = await AddRunAsync(db, left: 1, right: 2, round: 4, streak: 3);
        var guess = await AddGuessRunAsync(db, answer: 3, guessed: [4, 5]);
        var (theme, _) = await AddThemeRunAsync(db, animeId: 6);
        var service = Make(db);

        var game = await service.StartAsync(AnyAnime);
        await service.EndAsync(game.Id);
        var again = await service.StartAsync(AnyAnime);
        await service.CheckAsync(again.Id, again.Cards.Select(c => c.AnimeId).ToList());

        var keptHigherOrLower = await db.HigherOrLowerRuns.AsNoTracking().SingleAsync();
        Assert.Equal((higherOrLower.Id, 4, 3), (keptHigherOrLower.Id, keptHigherOrLower.Round, keptHigherOrLower.Streak));
        var keptGuess = await db.GuessTheAnimeRuns.AsNoTracking().SingleAsync();
        Assert.Equal((guess.Id, 3), (keptGuess.Id, keptGuess.AnswerAnimeId));
        Assert.Equal([4, 5], keptGuess.GuessedAnimeIds);
        Assert.Equal(theme.Id, (await db.GuessTheThemeRuns.AsNoTracking().SingleAsync()).Id);
        Assert.Empty(await db.GuessTheAnimeAppearances.ToListAsync());
        Assert.Empty(await db.HigherOrLowerAppearances.ToListAsync());
    }

    [Fact]
    public async Task StartRetriesOnceWhenAnotherTabEndsTheGameMeanwhile()
    {
        const string name = "timeline-start-while-ending";
        using var tabOne = CreateDb(name);
        await SeedMonthsAsync(tabOne, 30);
        var old = await AddTimelineRunAsync(tabOne, [2, 1, 3, 4, 5]);
        // Tab one has read the old game to replace it when tab two ends it, just
        // before tab one saves.
        var landed = false;
        tabOne.SavingChanges += (_, _) =>
        {
            if (landed)
                return;
            landed = true;
            using var tabTwo = CreateDb(name);
            tabTwo.TimelineRuns.Remove(tabTwo.TimelineRuns.Single());
            tabTwo.SaveChanges();
        };

        var game = await Make(tabOne).StartAsync(AnyAnime);

        using var check = CreateDb(name);
        var stored = await check.TimelineRuns.AsNoTracking().SingleAsync();
        Assert.Equal(game.Id, stored.Id);
        Assert.NotEqual(old.Id, stored.Id);
        Assert.Equal(game.Cards.Select(c => c.AnimeId), stored.AnimeIds);
        // The new game's five are the last appearances. InMemory keeps the failed first
        // attempt's rows too, as its saves aren't atomic; Postgres rolls them back.
        Assert.Equal(stored.AnimeIds, (await AppearancesAsync(check)).TakeLast(5));
    }

    [Fact]
    public async Task TwoStartsDealDifferentAnime()
    {
        using var db = CreateDb();
        await SeedMonthsAsync(db, 200);
        var service = Make(db);

        var first = await service.StartAsync(AnyAnime);
        var second = await service.StartAsync(AnyAnime);

        Assert.NotEqual(
            first.Cards.Select(c => c.AnimeId).Order(),
            second.Cards.Select(c => c.AnimeId).Order());
    }

    // ---- what the tables hold (data-persistence) ----

    [Fact]
    public void AnAppearanceGoesWithItsAnimeAndARunHasNoForeignKey()
    {
        using var db = CreateDb();

        var appearance = db.Model.FindEntityType(typeof(TimelineAppearance))!.GetForeignKeys().Single();
        var run = db.Model.FindEntityType(typeof(TimelineRun))!;

        Assert.Equal(typeof(AnimeMetadata), appearance.PrincipalEntityType.ClrType);
        Assert.Equal(DeleteBehavior.Cascade, appearance.DeleteBehavior);
        Assert.Empty(run.GetForeignKeys());
        Assert.DoesNotContain(run.GetProperties(), p => p.IsConcurrencyToken);
    }
}
