using System.Text.Json;
using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Profile;
using AnimeTracker.Api.Services.Ranking;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Series;
using AnimeTracker.Api.Services.Studios;
using AnimeTracker.Api.Services.Taste;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Tests.Services.Studios;

// add-studio-pages tasks 2.1/2.2 (design.md D3): a studio page's one read. Every stored anime
// crediting the name exactly, mine marked, and my figures for the studio over the profile's
// counted set, ranked by the builder the profile's Top studios uses. From Postgres alone.
public class StudioPageServiceTests
{
    private static AnimeTrackerDbContext CreateDb(string? name = null) =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(name ?? Guid.NewGuid().ToString())
            .Options);

    private static StudioPageService Service(AnimeTrackerDbContext db) =>
        new(db, new UserAnimeEntryRepository(db), new TopAnimeSelectionRepository(db));

    private static AnimeMetadata Anime(int id, List<string>? studios, double? malScore = null, string mediaType = "tv") => new()
    {
        Id = id,
        Title = $"Anime {id:D3}",
        MediaType = mediaType,
        AiringStatus = "finished_airing",
        AiredFrom = new DateOnly(2015, 1, 1).AddDays(id),
        MalScore = malScore,
        Studios = studios,
    };

    private static UserAnimeEntry Entry(
        AnimeMetadata anime, WatchStatus status = WatchStatus.Completed, int? score = null, int episodes = 12, int rewatches = 0) => new()
    {
        AnimeId = anime.Id,
        Anime = anime,
        Status = status,
        MyScore = score,
        EpisodesWatched = episodes,
        RewatchCount = rewatches,
    };

    private static async Task SeedAsync(AnimeTrackerDbContext db, IEnumerable<AnimeMetadata> anime, IEnumerable<UserAnimeEntry> entries)
    {
        db.AnimeMetadata.AddRange(anime);
        db.UserAnimeEntries.AddRange(entries);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private static async Task<StudioPageDto> ReadAsync(AnimeTrackerDbContext db, string name) =>
        await Service(db).GetAsync(name);

    // ---- what the page lists (2.1) ----

    [Fact]
    public async Task AnAnimeCreditingTheNameIsListedWhetherOrNotItIsInMyList()
    {
        using var db = CreateDb();
        var mine = Anime(1, ["MAPPA"]);
        var notMine = Anime(2, ["MAPPA"]);
        var other = Anime(3, ["Bones"]);
        await SeedAsync(db, [mine, notMine, other], [Entry(mine)]);

        var page = await ReadAsync(db, "MAPPA");

        Assert.Equal("MAPPA", page.Name);
        Assert.Equal([1, 2], page.Anime.Select(a => a.AnimeId).Order());
    }

    [Fact]
    public async Task ACoProducedAnimeIsOnBothStudiosPages()
    {
        using var db = CreateDb();
        await SeedAsync(db, [Anime(1, ["MAPPA", "Tezuka Productions"]), Anime(2, ["Tezuka Productions"])], []);

        Assert.Equal([1], (await ReadAsync(db, "MAPPA")).Anime.Select(a => a.AnimeId));
        Assert.Equal([1, 2], (await ReadAsync(db, "Tezuka Productions")).Anime.Select(a => a.AnimeId).Order());
        Assert.Equal(["MAPPA", "Tezuka Productions"], (await ReadAsync(db, "MAPPA")).Anime.Single().Studios);
    }

    [Theory]
    [InlineData("Studio DEEN")]
    [InlineData("studio deen")]
    [InlineData("Deen")]
    [InlineData("Pierrot")]
    [InlineData("Studio Pierrot ")]
    public async Task MatchingIsExact(string asked)
    {
        using var db = CreateDb();
        await SeedAsync(db, [Anime(1, ["Studio Deen"]), Anime(2, ["Studio Pierrot"])], []);

        Assert.Empty((await ReadAsync(db, asked)).Anime);
        Assert.Equal([1], (await ReadAsync(db, "Studio Deen")).Anime.Select(a => a.AnimeId));
        Assert.Equal([2], (await ReadAsync(db, "Studio Pierrot")).Anime.Select(a => a.AnimeId));
    }

    [Fact]
    public async Task AnAnimeWithNoStoredStudiosIsNeverListed()
    {
        using var db = CreateDb();
        var stub = Anime(1, null); // stored from a listing before listings kept studios
        await SeedAsync(db, [stub, Anime(2, []), Anime(3, ["MAPPA"])], [Entry(stub)]);

        Assert.Equal([3], (await ReadAsync(db, "MAPPA")).Anime.Select(a => a.AnimeId));
        Assert.Empty((await ReadAsync(db, "")).Anime);
    }

    [Fact]
    public async Task EveryFieldPassesThrough()
    {
        using var db = CreateDb();
        var anime = new AnimeMetadata
        {
            Id = 7,
            Title = "Jujutsu Kaisen",
            EnglishTitle = "Jujutsu Kaisen EN",
            PictureUrl = "https://img.test/7.jpg",
            MediaType = "tv",
            AiringStatus = "finished_airing",
            AiredFrom = new DateOnly(2020, 10, 3),
            MalTotalEpisodes = 24,
            TotalEpisodes = 24,
            MalScore = 8.56,
            PopularityRank = 21,
            Rating = "r",
            Studios = ["MAPPA", "Studio B"],
        };
        var rx = Anime(8, ["MAPPA"]);
        rx.Rating = "rx";
        var ranked = Anime(9, ["MAPPA"]);
        await SeedAsync(db, [anime, rx, ranked],
            [Entry(anime, WatchStatus.Rewatching, score: 9, episodes: 5, rewatches: 2), Entry(ranked, score: 10)]);

        var page = await ReadAsync(db, "MAPPA");
        var item = page.Anime.Single(a => a.AnimeId == 7);

        Assert.Equal("Jujutsu Kaisen", item.Title);
        Assert.Equal("Jujutsu Kaisen EN", item.EnglishTitle);
        Assert.Equal("https://img.test/7.jpg", item.PictureUrl);
        Assert.Equal("tv", item.MediaType);
        Assert.Equal("finished_airing", item.AiringStatus);
        Assert.Equal(new DateOnly(2020, 10, 3), item.AiredFrom);
        Assert.Equal(24, item.TotalEpisodes);
        Assert.Equal(8.56, item.MalScore);
        Assert.Equal(21, item.PopularityRank);
        Assert.False(item.IsHentai); // r is not Rx
        Assert.Equal(["MAPPA", "Studio B"], item.Studios);
        Assert.NotNull(item.Entry);
        Assert.Equal(WatchStatus.Rewatching, item.Entry.Status);
        Assert.Equal(9, item.Entry.MyScore);
        Assert.Equal(5, item.Entry.EpisodesWatched);
        Assert.Equal(2, item.Entry.RewatchCount);

        // My ranking holds both scored anime, the 10 first, so the 9 is second.
        Assert.Equal(1, page.Anime.Single(a => a.AnimeId == 9).Entry!.MyRank);
        Assert.Equal(2, item.Entry.MyRank);
        Assert.True(page.Anime.Single(a => a.AnimeId == 8).IsHentai);
    }

    [Fact]
    public async Task MyRankFollowsMyStoredOrderAndAnUnscoredEntryHasNone()
    {
        using var db = CreateDb();
        var a = Anime(1, ["MAPPA"]);
        var b = Anime(2, ["MAPPA"]);
        var unscored = Anime(3, ["MAPPA"]);
        await SeedAsync(db, [a, b, unscored], [Entry(a, score: 9), Entry(b, score: 9), Entry(unscored)]);
        // Two 9s: my hand order puts anime 2 ahead of anime 1.
        db.TopAnimeSelections.AddRange(
            new TopAnimeSelection { AnimeId = 2, Position = 0 },
            new TopAnimeSelection { AnimeId = 1, Position = 1 });
        await db.SaveChangesAsync();

        var page = await ReadAsync(db, "MAPPA");

        Assert.Equal(1, page.Anime.Single(x => x.AnimeId == 2).Entry!.MyRank);
        Assert.Equal(2, page.Anime.Single(x => x.AnimeId == 1).Entry!.MyRank);
        Assert.Null(page.Anime.Single(x => x.AnimeId == 3).Entry!.MyRank);
    }

    [Fact]
    public async Task AnAnimeOutsideMyListHasNoEntry()
    {
        using var db = CreateDb();
        await SeedAsync(db, [Anime(1, ["MAPPA"])], []);

        Assert.Null((await ReadAsync(db, "MAPPA")).Anime.Single().Entry);
    }

    [Fact]
    public async Task AnUnknownNameAnswersAnEmptyListAndFiguresOfNothing()
    {
        using var db = CreateDb();
        var anime = Anime(1, ["MAPPA"]);
        await SeedAsync(db, [anime], [Entry(anime, score: 8)]);

        var page = await ReadAsync(db, "Nobody Studio");

        Assert.Equal("Nobody Studio", page.Name);
        Assert.Empty(page.Anime);
        Assert.Equal(0, page.Mine.WatchedCount);
        Assert.Equal(0, page.Mine.ScoredCount);
        Assert.Null(page.Mine.MeanScore);
        Assert.Null(page.Mine.MalMean);
        Assert.False(page.Mine.MalMeanSettled);
        Assert.Null(page.Mine.CountRank);
        Assert.Null(page.Mine.ScoreRank);
        Assert.Equal(1, page.Mine.StudioCount); // MAPPA is still among my studios
        Assert.Equal(0, page.Mine.WatchedSeconds);
    }

    [Fact]
    public async Task TheReadWritesNothing()
    {
        var name = Guid.NewGuid().ToString();
        using (var seed = CreateDb(name))
        {
            var a = Anime(1, ["MAPPA"], malScore: 8.1);
            var b = Anime(2, ["MAPPA", "Bones"]);
            await SeedAsync(seed, [a, b, Anime(3, null)], [Entry(a, score: 8), Entry(b, WatchStatus.PlanToWatch)]);
        }
        var before = await SnapshotAsync(name);

        using (var db = CreateDb(name))
        {
            await ReadAsync(db, "MAPPA");
            await Service(db).GetRankingAsync();
            Assert.Empty(db.ChangeTracker.Entries());
        }

        Assert.Equal(before, await SnapshotAsync(name));
    }

    [Fact]
    public void TheServiceHasNoMyAnimeListOrAniListClientAmongItsDependencies()
    {
        var dependencies = typeof(StudioPageService).GetConstructors().Single()
            .GetParameters().Select(p => p.ParameterType).ToList();

        Assert.Equal([typeof(AnimeTrackerDbContext), typeof(IUserAnimeEntryRepository), typeof(ITopAnimeSelectionRepository)], dependencies);
    }

    // Every row of every table the read could touch, as JSON, so two reads compare whole.
    private static async Task<string> SnapshotAsync(string name)
    {
        using var db = CreateDb(name);
        var anime = await db.AnimeMetadata.AsNoTracking().OrderBy(a => a.Id).ToListAsync();
        var entries = await db.UserAnimeEntries.AsNoTracking().OrderBy(e => e.AnimeId)
            .Select(e => new { e.AnimeId, e.Status, e.MyScore, e.EpisodesWatched, e.RewatchCount, e.PendingSync, e.LastSyncedAt })
            .ToListAsync();
        var selections = await db.TopAnimeSelections.AsNoTracking().OrderBy(s => s.AnimeId).ToListAsync();
        return JsonSerializer.Serialize(new
        {
            anime = anime.Select(a => typeof(AnimeMetadata).GetProperties()
                .Where(p => p.Name is not (nameof(AnimeMetadata.RelatedAnime) or nameof(AnimeMetadata.UserEntry)))
                .ToDictionary(p => p.Name, p => JsonSerializer.Serialize(p.GetValue(a)))),
            entries,
            selections = selections.Select(s => new { s.AnimeId, s.Position }),
            links = await db.StudioLinks.AsNoTracking().CountAsync(),
        });
    }

    // ---- my figures (2.2) ----

    [Fact]
    public async Task WatchedCountLeavesOutPlanToWatchAndCountsEveryOtherStatus()
    {
        using var db = CreateDb();
        var statuses = new[]
        {
            WatchStatus.Watching, WatchStatus.Completed, WatchStatus.OnHold, WatchStatus.Dropped,
            WatchStatus.Rewatching, WatchStatus.PlanToWatch,
        };
        var anime = statuses.Select((_, i) => Anime(i + 1, ["MAPPA"])).ToList();
        await SeedAsync(db, [.. anime, Anime(99, ["MAPPA"])], anime.Select((a, i) => Entry(a, statuses[i])));

        var page = await ReadAsync(db, "MAPPA");

        Assert.Equal(5, page.Mine.WatchedCount);
        Assert.Equal(7, page.Anime.Count); // the planned one and the one outside my list still listed
    }

    [Fact]
    public async Task MeanScoreIsThePlainMeanOfTheScoredOnes()
    {
        using var db = CreateDb();
        var a = Anime(1, ["MAPPA"]);
        var b = Anime(2, ["MAPPA"]);
        var c = Anime(3, ["MAPPA"]);
        var planned = Anime(4, ["MAPPA"]);
        await SeedAsync(db, [a, b, c, planned],
            [Entry(a, score: 8), Entry(b, score: 10), Entry(c), Entry(planned, WatchStatus.PlanToWatch, score: 2)]);

        var mine = (await ReadAsync(db, "MAPPA")).Mine;

        Assert.Equal(9.00, mine.MeanScore);
        Assert.Equal(2, mine.ScoredCount);
        Assert.Equal(3, mine.WatchedCount);
    }

    [Fact]
    public async Task MeanScoreIsRoundedToTwoDecimalsAsTheProfilesMeanIs()
    {
        using var db = CreateDb();
        var anime = Enumerable.Range(1, 3).Select(i => Anime(i, ["MAPPA"])).ToList();
        await SeedAsync(db, anime, [Entry(anime[0], score: 8), Entry(anime[1], score: 8), Entry(anime[2], score: 9)]);

        Assert.Equal(8.33, (await ReadAsync(db, "MAPPA")).Mine.MeanScore);
    }

    [Fact]
    public async Task WithNoneScoredMeanScoreIsNullAndThereIsNoMalMean()
    {
        using var db = CreateDb();
        var a = Anime(1, ["MAPPA"], malScore: 8.5);
        await SeedAsync(db, [a], [Entry(a)]);

        var mine = (await ReadAsync(db, "MAPPA")).Mine;

        Assert.Null(mine.MeanScore);
        Assert.Null(mine.MalMean);
        Assert.False(mine.MalMeanSettled);
        Assert.Equal(0, mine.ScoredCount);
    }

    [Fact]
    public async Task MalMeanAveragesTheSameScoredAnimeThatHaveAMalScore()
    {
        using var db = CreateDb();
        var a = Anime(1, ["MAPPA"], malScore: 8.5);
        var b = Anime(2, ["MAPPA"], malScore: 7.5);
        var noMal = Anime(3, ["MAPPA"]);
        var unscored = Anime(4, ["MAPPA"], malScore: 9.9);
        var planned = Anime(5, ["MAPPA"], malScore: 1.0);
        var notMine = Anime(6, ["MAPPA"], malScore: 2.0);
        await SeedAsync(db, [a, b, noMal, unscored, planned, notMine],
            [Entry(a, score: 8), Entry(b, score: 10), Entry(noMal, score: 9), Entry(unscored), Entry(planned, WatchStatus.PlanToWatch, score: 7)]);

        var mine = (await ReadAsync(db, "MAPPA")).Mine;

        Assert.Equal(8.00, mine.MalMean);
        Assert.Equal(9.00, mine.MeanScore); // 8, 10 and 9
    }

    [Theory]
    [InlineData(new[] { WatchStatus.Completed, WatchStatus.Dropped, WatchStatus.Rewatching }, true)]
    [InlineData(new[] { WatchStatus.Completed }, true)]
    [InlineData(new[] { WatchStatus.Completed, WatchStatus.Watching }, false)]
    [InlineData(new[] { WatchStatus.Dropped, WatchStatus.OnHold }, false)]
    [InlineData(new[] { WatchStatus.Dropped }, true)]
    public async Task MalMeanSettledOnlyWhenEveryAnimeItAveragesIsCompletedDroppedOrRewatching(WatchStatus[] statuses, bool settled)
    {
        using var db = CreateDb();
        var anime = statuses.Select((_, i) => Anime(i + 1, ["MAPPA"], malScore: 8.0)).ToList();
        // A watching anime I scored that MyAnimeList hasn't scored isn't averaged, so it never
        // unsettles the mean.
        var unaveraged = Anime(50, ["MAPPA"]);
        await SeedAsync(db, [.. anime, unaveraged],
            [.. anime.Select((a, i) => Entry(a, statuses[i], score: 7)), Entry(unaveraged, WatchStatus.Watching, score: 6)]);

        Assert.Equal(settled, (await ReadAsync(db, "MAPPA")).Mine.MalMeanSettled);
    }

    [Fact]
    public async Task TheRanksAndStudioCountsEqualTheProfilesTopStudios()
    {
        using var db = CreateDb();
        // Six studios, with ties in the anime count and in the score, a planned anime that must
        // not count, a studio known only from a planned anime, and a studio never scored.
        var rows = new List<(string[] Studios, WatchStatus Status, int? Score)>
        {
            (["MAPPA"], WatchStatus.Completed, 9),
            (["MAPPA", "Tezuka Productions"], WatchStatus.Completed, 8),
            (["MAPPA"], WatchStatus.Dropped, 4),
            (["Bones"], WatchStatus.Completed, 9),
            (["Bones"], WatchStatus.Watching, 9),
            (["Bones", "MAPPA"], WatchStatus.PlanToWatch, 10),
            (["Tezuka Productions"], WatchStatus.OnHold, 8),
            (["Kyoto Animation"], WatchStatus.Completed, 10),
            (["Kyoto Animation"], WatchStatus.Rewatching, null),
            (["Shaft"], WatchStatus.Completed, null),
            (["Shaft"], WatchStatus.Watching, null),
            (["Madhouse"], WatchStatus.Completed, 7),
            (["Planned Only"], WatchStatus.PlanToWatch, 9),
            (["madhouse"], WatchStatus.Completed, 7),
        };
        var anime = rows.Select((r, i) => Anime(i + 1, r.Studios.ToList(), malScore: 7.5)).ToList();
        await SeedAsync(db, anime, anime.Select((a, i) => Entry(a, rows[i].Status, rows[i].Score)));

        var profile = await new ProfileService(
                new UserAnimeEntryRepository(db),
                new ActivityLogRepository(db),
                new TopAnimeSelectionRepository(db),
                new SeriesRankingLookup(db),
                new SeriesBuildTrigger(),
                new EpisodeScheduleService(new EpisodeAiringRepository(db), new BroadcastLocalTimeConverter()),
                new AnimeRankingService(new UserAnimeEntryRepository(db), new TopAnimeSelectionRepository(db)))
            .GetTasteSectionAsync();
        Assert.True(profile.Studios.Count >= 5);

        foreach (var studio in profile.Studios)
        {
            var mine = (await ReadAsync(db, studio.Name)).Mine;
            Assert.True(
                (studio.CountRank, studio.ScoreRank, studio.AnimeCount, studio.ScoredCount, studio.WeightedScore)
                == (mine.CountRank, mine.ScoreRank, mine.WatchedCount, mine.ScoredCount, mine.WeightedScore),
                $"{studio.Name}: the profile has {(studio.CountRank, studio.ScoreRank, studio.AnimeCount, studio.ScoredCount, studio.WeightedScore)}, the page {(mine.CountRank, mine.ScoreRank, mine.WatchedCount, mine.ScoredCount, mine.WeightedScore)}");
            Assert.Equal(profile.Studios.Count, mine.StudioCount);
            Assert.Equal(profile.Studios.Count(s => s.ScoreRank is not null), mine.RatedStudioCount);
        }

        // The ties and the never-scored studio really are there: four studios share a count
        // of two, and Madhouse and madhouse (two names, as everywhere) share a score.
        Assert.Contains(profile.Studios, s => s.Name == "Shaft" && s.ScoreRank is null);
        Assert.Equal(4, profile.Studios.Count(s => s.AnimeCount == 2));
        Assert.Equal(
            profile.Studios.Single(s => s.Name == "Madhouse").WeightedScore,
            profile.Studios.Single(s => s.Name == "madhouse").WeightedScore);
        Assert.DoesNotContain(profile.Studios, s => s.Name == "Planned Only");
    }

    [Fact]
    public async Task AStudioWithNoCountedAnimeHasNoRanks()
    {
        using var db = CreateDb();
        var planned = Anime(1, ["Planned Only"]);
        var watched = Anime(2, ["MAPPA"]);
        await SeedAsync(db, [planned, watched, Anime(3, ["Planned Only"])],
            [Entry(planned, WatchStatus.PlanToWatch, score: 9), Entry(watched, score: 8)]);

        var mine = (await ReadAsync(db, "Planned Only")).Mine;

        Assert.Equal(0, mine.WatchedCount);
        Assert.Null(mine.CountRank);
        Assert.Null(mine.ScoreRank);
        Assert.Null(mine.WeightedScore);
        Assert.Null(mine.TimeRank);
        Assert.Null(mine.MeanScore);
        Assert.Equal(1, mine.StudioCount);
        Assert.Equal(1, mine.RatedStudioCount);
    }

    [Fact]
    public async Task AStudioWatchedButNeverScoredHasAPlaceByCountAndNoneByScore()
    {
        using var db = CreateDb();
        var a = Anime(1, ["Shaft"]);
        var b = Anime(2, ["Shaft"]);
        var c = Anime(3, ["MAPPA"]);
        await SeedAsync(db, [a, b, c], [Entry(a), Entry(b), Entry(c, score: 8)]);

        var mine = (await ReadAsync(db, "Shaft")).Mine;

        Assert.Equal(1, mine.CountRank);
        Assert.Null(mine.ScoreRank);
        Assert.Null(mine.WeightedScore);
        Assert.Equal(2, mine.StudioCount);
        Assert.Equal(1, mine.RatedStudioCount);
    }

    // My mean and Highest rated differ on purpose: the order ranks the weighted score, which
    // pulls a studio scored only a few times toward my whole list's mean (taste-stats, m = 5).
    [Fact]
    public async Task AHigherMeanFromFewerScoresRanksBelowByScoreAndTheWeightedScoreSaysWhy()
    {
        using var db = CreateDb();
        var anime = Enumerable.Range(1, 10).Select(id => Anime(id, [id <= 6 ? "MAPPA" : id == 7 ? "Bones" : "Other"])).ToList();
        int[] scores = [9, 9, 9, 9, 9, 9, 10, 5, 5, 5];
        await SeedAsync(db, anime, anime.Select((a, i) => Entry(a, score: scores[i])));

        var mappa = (await ReadAsync(db, "MAPPA")).Mine;
        var bones = (await ReadAsync(db, "Bones")).Mine;

        // C = 79 / 10 = 7.9. MAPPA: 6/11 * 9 + 5/11 * 7.9 = 8.5. Bones: 1/6 * 10 + 5/6 * 7.9 = 8.25.
        Assert.Equal((9.0, 8.5, 1), (mappa.MeanScore!.Value, mappa.WeightedScore!.Value, mappa.ScoreRank!.Value));
        Assert.Equal((10.0, 8.25, 2), (bones.MeanScore!.Value, bones.WeightedScore!.Value, bones.ScoreRank!.Value));
    }

    [Fact]
    public async Task ACompletedTwelveEpisodeAnimeRewatchedOnceGives34560Seconds()
    {
        using var db = CreateDb();
        var anime = Anime(1, ["MAPPA"]);
        anime.MalTotalEpisodes = anime.TotalEpisodes = 12;
        anime.AverageEpisodeDurationSeconds = 24 * 60;
        await SeedAsync(db, [anime], [Entry(anime, episodes: 12, rewatches: 1)]);

        Assert.Equal(34_560, (await ReadAsync(db, "MAPPA")).Mine.WatchedSeconds);
    }

    [Fact]
    public async Task ARewatchingEntryCountsOneFullRunPlusItsProgress()
    {
        using var db = CreateDb();
        var anime = Anime(1, ["MAPPA"]);
        anime.MalTotalEpisodes = anime.TotalEpisodes = 12;
        anime.AverageEpisodeDurationSeconds = 1_500;
        await SeedAsync(db, [anime], [Entry(anime, WatchStatus.Rewatching, episodes: 5)]);

        Assert.Equal((12 + 5) * 1_500, (await ReadAsync(db, "MAPPA")).Mine.WatchedSeconds);
    }

    [Fact]
    public async Task APlanToWatchEntryAddsNothingAndAnAnimeWithNoDurationRunsTwentyFourMinutes()
    {
        using var db = CreateDb();
        var planned = Anime(1, ["MAPPA"]);
        planned.AverageEpisodeDurationSeconds = 1_440;
        var noDuration = Anime(2, ["MAPPA"]);
        noDuration.MalTotalEpisodes = noDuration.TotalEpisodes = 3;
        await SeedAsync(db, [planned, noDuration],
            [Entry(planned, WatchStatus.PlanToWatch, episodes: 0), Entry(noDuration, WatchStatus.Dropped, episodes: 2)]);

        Assert.Equal(2 * ProfileService.AssumedMinutesPerEpisode * 60, (await ReadAsync(db, "MAPPA")).Mine.WatchedSeconds);
    }

    [Fact]
    public async Task ACoProducedAnimesTimeCountsForBothStudios()
    {
        using var db = CreateDb();
        var shared = Anime(1, ["MAPPA", "Tezuka Productions"]);
        shared.AverageEpisodeDurationSeconds = 1_000;
        var mappaOnly = Anime(2, ["MAPPA"]);
        mappaOnly.AverageEpisodeDurationSeconds = 1_000;
        await SeedAsync(db, [shared, mappaOnly], [Entry(shared, episodes: 10), Entry(mappaOnly, WatchStatus.Watching, episodes: 3)]);

        Assert.Equal(13_000, (await ReadAsync(db, "MAPPA")).Mine.WatchedSeconds);
        Assert.Equal(10_000, (await ReadAsync(db, "Tezuka Productions")).Mine.WatchedSeconds);
    }

    // ---- the Top studios overlay and its Time spent order (design.md D12) ----

    // An anime whose episodes run 1,000 seconds each, so a studio's time is set exactly by the
    // episodes watched.
    private static AnimeMetadata Timed(int id, List<string> studios)
    {
        var anime = Anime(id, studios);
        anime.AverageEpisodeDurationSeconds = 1_000;
        return anime;
    }

    private static Task<TasteSectionDto> ProfileTasteAsync(AnimeTrackerDbContext db) =>
        new ProfileService(
                new UserAnimeEntryRepository(db),
                new ActivityLogRepository(db),
                new TopAnimeSelectionRepository(db),
                new SeriesRankingLookup(db),
                new SeriesBuildTrigger(),
                new EpisodeScheduleService(new EpisodeAiringRepository(db), new BroadcastLocalTimeConverter()),
                new AnimeRankingService(new UserAnimeEntryRepository(db), new TopAnimeSelectionRepository(db)))
            .GetTasteSectionAsync();

    [Fact]
    public async Task TheRankingListsTheProfilesTopStudiosRowForRow()
    {
        using var db = CreateDb();
        var rows = new List<(string[] Studios, WatchStatus Status, int? Score)>
        {
            (["MAPPA"], WatchStatus.Completed, 9),
            (["MAPPA", "Tezuka Productions"], WatchStatus.Completed, 8),
            (["MAPPA"], WatchStatus.Dropped, 4),
            (["MAPPA"], WatchStatus.Completed, 7),
            (["Bones"], WatchStatus.Completed, 9),
            (["Bones"], WatchStatus.Watching, null),
            (["Bones", "MAPPA"], WatchStatus.PlanToWatch, 10),
            (["Shaft"], WatchStatus.Completed, null),
            (["Planned Only"], WatchStatus.PlanToWatch, 9),
            (["madhouse"], WatchStatus.Completed, 7),
            (["Madhouse"], WatchStatus.Completed, 7),
        };
        var anime = rows.Select((r, i) => Timed(i + 1, r.Studios.ToList())).ToList();
        await SeedAsync(db, anime, anime.Select((a, i) => Entry(a, rows[i].Status, rows[i].Score)));

        var profile = (await ProfileTasteAsync(db)).Studios;
        var ranking = (await Service(db).GetRankingAsync()).Studios;

        // The profile's Top studios carries the overlay's time figures too (its Time spent tab).
        Assert.Equal(profile.Count, ranking.Count);
        for (var i = 0; i < profile.Count; i++)
        {
            var (want, got) = (profile[i], ranking[i]);
            Assert.Equal(
                (want.Name, want.AnimeCount, want.ScoredCount, want.WeightedScore, want.CountRank, want.ScoreRank, want.WatchedSeconds, want.TimeRank),
                (got.Name, got.AnimeCount, got.ScoredCount, got.WeightedScore, got.CountRank, got.ScoreRank, got.WatchedSeconds, got.TimeRank));
            Assert.Equal(want.Posters.Select(x => x.AnimeId), got.Posters.Select(x => x.AnimeId));
            Assert.Equal(want.Posters.Select(x => x.PictureUrl), got.Posters.Select(x => x.PictureUrl));
        }
        Assert.Equal(["MAPPA", "Bones"], ranking.Take(2).Select(r => r.Name));
        Assert.DoesNotContain(ranking, r => r.Name == "Planned Only");
        // Time is there to compare: twelve 1,000-second episodes per entry, the planned
        // co-credit's included (time counts every status), so MAPPA holds five entries' worth.
        Assert.Equal((60_000L, (int?)1), (ranking[0].WatchedSeconds, ranking[0].TimeRank));
        Assert.Equal(6, profile.Count(r => r.TimeRank is not null));
    }

    [Fact]
    public async Task TheTimeOrderPutsTheMostTimeFirstAndEqualTimesInTheMostWatchedOrder()
    {
        using var db = CreateDb();
        var a1 = Timed(1, ["Alpha"]);
        var a2 = Timed(2, ["Alpha"]);
        var b = Timed(3, ["Beta"]);
        var c1 = Timed(4, ["Gamma"]);
        var c2 = Timed(5, ["Gamma"]);
        var d = Timed(6, ["Delta"]);
        var e = Timed(7, ["Epsilon"]);
        await SeedAsync(db, [a1, a2, b, c1, c2, d, e],
        [
            Entry(a1, episodes: 10), Entry(a2, episodes: 10), // Alpha 20,000 s over two anime
            Entry(b, episodes: 30),                             // Beta 30,000 s over one
            Entry(c1, episodes: 10), Entry(c2, WatchStatus.Dropped, episodes: 0), // Gamma 10,000 s, two anime
            Entry(d, episodes: 10),                             // Delta 10,000 s, one anime: after Gamma
            Entry(e, WatchStatus.Watching, episodes: 0),        // Epsilon counted, no time
        ]);

        var ranking = (await Service(db).GetRankingAsync()).Studios.ToDictionary(r => r.Name);

        Assert.Equal(
            [("Beta", 30_000L, (int?)1), ("Alpha", 20_000L, 2), ("Gamma", 10_000L, 3), ("Delta", 10_000L, 4), ("Epsilon", 0L, null)],
            new[] { "Beta", "Alpha", "Gamma", "Delta", "Epsilon" }
                .Select(name => (name, ranking[name].WatchedSeconds, ranking[name].TimeRank)));
        // Gamma and Delta tie on time; Gamma watched more anime, so it is ahead in Most watched.
        Assert.True(ranking["Gamma"].CountRank < ranking["Delta"].CountRank);
    }

    [Fact]
    public async Task EachPagesTimeRankAndTimeSpentEqualItsRowInTheRanking()
    {
        using var db = CreateDb();
        var shared = Timed(1, ["MAPPA", "Tezuka Productions"]);
        var mappa = Timed(2, ["MAPPA"]);
        var bones = Timed(3, ["Bones"]);
        var planned = Timed(4, ["Bones"]);
        var idle = Timed(5, ["Shaft"]);
        await SeedAsync(db, [shared, mappa, bones, planned, idle],
        [
            Entry(shared, episodes: 12, rewatches: 1), Entry(mappa, WatchStatus.Watching, episodes: 3),
            Entry(bones, WatchStatus.Rewatching, episodes: 4), Entry(planned, WatchStatus.PlanToWatch, episodes: 0),
            Entry(idle, WatchStatus.OnHold, episodes: 0),
        ]);

        var ranking = (await Service(db).GetRankingAsync()).Studios;

        Assert.Equal(4, ranking.Count);
        foreach (var row in ranking)
        {
            var mine = (await ReadAsync(db, row.Name)).Mine;
            Assert.Equal((row.WatchedSeconds, row.TimeRank), (mine.WatchedSeconds, mine.TimeRank));
            Assert.Equal(ranking.Count(r => r.TimeRank is not null), mine.TimedStudioCount);
        }
        Assert.Null(ranking.Single(r => r.Name == "Shaft").TimeRank);
        Assert.Equal(3, ranking.Count(r => r.TimeRank is not null));
    }

    [Fact]
    public async Task WithNothingInMyListTheRankingIsEmpty()
    {
        using var db = CreateDb();
        await SeedAsync(db, [Anime(1, ["MAPPA"])], []);

        Assert.Empty((await Service(db).GetRankingAsync()).Studios);
        var mine = (await ReadAsync(db, "MAPPA")).Mine;
        Assert.Null(mine.TimeRank);
        Assert.Equal(0, mine.TimedStudioCount);
    }
}
