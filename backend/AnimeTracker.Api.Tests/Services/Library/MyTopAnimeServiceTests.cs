using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Library;
using AnimeTracker.Api.Services.Mal;
using AnimeTracker.Api.Services.Ranking;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Tests.Services.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace AnimeTracker.Api.Tests.Services.Library;

// add-my-top-anime-studio-search-and-instant-games task 2.1 (design.md D6): the Top anime
// page's My list is my one ranking, whole, in its order and with its ranks.
public class MyTopAnimeServiceTests
{
    private static AnimeTrackerDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static AnimeRankingService CreateRankingService(AnimeTrackerDbContext db) =>
        new(new UserAnimeEntryRepository(db), new TopAnimeSelectionRepository(db));

    private static MyTopAnimeService CreateService(AnimeTrackerDbContext db) =>
        new(CreateRankingService(db), new EpisodeScheduleService(new EpisodeAiringRepository(db), new BroadcastLocalTimeConverter()));

    private static void Seed(
        AnimeTrackerDbContext db, int animeId, string title, int? myScore,
        WatchStatus status = WatchStatus.Completed, string? mediaType = "tv", string? airingStatus = "finished_airing",
        int? position = null)
    {
        var anime = new AnimeMetadata { Id = animeId, Title = title, MediaType = mediaType, AiringStatus = airingStatus };
        db.AnimeMetadata.Add(anime);
        db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = animeId, Anime = anime, Status = status, MyScore = myScore });
        if (position is { } p)
            db.TopAnimeSelections.Add(new TopAnimeSelection { AnimeId = animeId, Anime = anime, Position = p });
    }

    // Ids run against the ranking's order, so neither the id nor the order of storing
    // could pass for it. The placed 9s are out of alphabetical order for the same reason.
    private static void SeedARankingOfEveryBand(AnimeTrackerDbContext db)
    {
        Seed(db, 1, "Dropped eight", 8, WatchStatus.Dropped);
        Seed(db, 2, "A music video", 8, mediaType: "music");
        Seed(db, 3, "On hold eight", 8, WatchStatus.OnHold);
        Seed(db, 4, "Never placed nine", 9);
        Seed(db, 5, "Another nine", 9, position: 1);
        Seed(db, 6, "Zeroth nine", 9, WatchStatus.Watching, position: 0);
        Seed(db, 7, "The ten", 10);
    }

    [Fact]
    public async Task TheListIsMyRankingInOrderWithDroppedAndOnHoldAnimeInTheirPlaces()
    {
        using var db = CreateDb();
        SeedARankingOfEveryBand(db);
        await db.SaveChangesAsync();

        var list = await CreateService(db).GetAsync();

        Assert.Equal([7, 6, 5, 4, 3, 2, 1], list.Select(i => i.AnimeId));
        Assert.Equal([1, 2, 3, 4, 5, 6, 7], list.Select(i => i.Rank));
    }

    [Fact]
    public async Task EveryRankIsTheOneTheRestOfTheAppShows()
    {
        using var db = CreateDb();
        SeedARankingOfEveryBand(db);
        await db.SaveChangesAsync();
        var snapshot = await CreateRankingService(db).GetSnapshotAsync();

        var list = await CreateService(db).GetAsync();

        Assert.Equal(snapshot.RankedEntries.Select(e => e.AnimeId), list.Select(i => i.AnimeId));
        Assert.All(list, item => Assert.Equal(snapshot.RankOf(item.AnimeId), item.Rank));
    }

    [Fact]
    public async Task UnscoredPlannedAndUnairedAnimeAreLeftOut()
    {
        using var db = CreateDb();
        Seed(db, 1, "Ranked", 7);
        Seed(db, 2, "Unscored", null);
        Seed(db, 3, "Planned", 9, WatchStatus.PlanToWatch);
        Seed(db, 4, "Unaired", 9, WatchStatus.Watching, airingStatus: "not_yet_aired");
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 5, Title = "Not in my list" });
        await db.SaveChangesAsync();

        var item = Assert.Single(await CreateService(db).GetAsync());

        Assert.Equal(1, item.AnimeId);
        Assert.Equal(1, item.Rank);
    }

    [Fact]
    public async Task ARankingOfMoreThanFiveHundredComesWhole()
    {
        using var db = CreateDb();
        for (var i = 1; i <= 509; i++)
            Seed(db, i, $"Anime {i:000}", 8);
        await db.SaveChangesAsync();

        var list = await CreateService(db).GetAsync();

        Assert.Equal(Enumerable.Range(1, 509), list.Select(i => i.Rank));
        Assert.Equal(Enumerable.Range(1, 509), list.Select(i => i.AnimeId)); // same score, so by title
    }

    [Fact]
    public async Task NothingScoredIsAnEmptyList()
    {
        using var db = CreateDb();
        Seed(db, 1, "Unscored", null);
        await db.SaveChangesAsync();

        Assert.Empty(await CreateService(db).GetAsync());
    }

    [Fact]
    public async Task ARowCarriesWhatThePageAndItsEditorNeed()
    {
        using var db = CreateDb();
        var anime = new AnimeMetadata
        {
            Id = 21, Title = "Romaji", EnglishTitle = "English", PictureUrl = "https://example.test/chosen.jpg",
            TotalEpisodes = 24, MalScore = 8.61, AiringStatus = "currently_airing", MediaType = "ona",
        };
        db.AnimeMetadata.Add(anime);
        db.UserAnimeEntries.Add(new UserAnimeEntry
        {
            AnimeId = 21, Anime = anime, Status = WatchStatus.Watching, MyScore = 9, EpisodesWatched = 5, RewatchCount = 2,
        });
        Seed(db, 22, "No stored episodes", 8);
        db.EpisodeAirings.AddRange(
            new EpisodeAiring { AnimeId = 21, Episode = 6, AirsAtUtc = DateTimeOffset.UtcNow.AddDays(-8) },
            new EpisodeAiring { AnimeId = 21, Episode = 7, AirsAtUtc = DateTimeOffset.UtcNow.AddDays(-1) },
            new EpisodeAiring { AnimeId = 21, Episode = 8, AirsAtUtc = DateTimeOffset.UtcNow.AddDays(6) });
        await db.SaveChangesAsync();

        var list = await CreateService(db).GetAsync();

        var item = list[0];
        Assert.Equal(21, item.AnimeId);
        Assert.Equal("Romaji", item.Title);
        Assert.Equal("English", item.EnglishTitle);
        Assert.Equal("https://example.test/chosen.jpg", item.PictureUrl);
        Assert.Equal(24, item.TotalEpisodes);
        Assert.Equal(8.61, item.MalScore);
        Assert.Equal("currently_airing", item.AiringStatus);
        Assert.Equal("ona", item.MediaType);
        Assert.Equal(7, item.EpisodesAired); // the last one that has aired
        Assert.NotNull(item.Entry);
        Assert.Equal(WatchStatus.Watching, item.Entry.Status);
        Assert.Equal(9, item.Entry.MyScore);
        Assert.Equal(5, item.Entry.EpisodesWatched);
        Assert.Equal(2, item.Entry.RewatchCount);
        Assert.Null(list[1].EpisodesAired);
    }

    // Built the way the app builds it, with a MyAnimeList client that refuses every call and
    // an interceptor that counts every save.
    [Fact]
    public async Task ReadingTheListAsksMyAnimeListForNothingAndWritesNothing()
    {
        var saves = new SaveCounter();
        var databaseName = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddDbContext<AnimeTrackerDbContext>(o => o.UseInMemoryDatabase(databaseName).AddInterceptors(saves));
        services.AddScoped<IUserAnimeEntryRepository, UserAnimeEntryRepository>();
        services.AddScoped<ITopAnimeSelectionRepository, TopAnimeSelectionRepository>();
        services.AddScoped<IEpisodeAiringRepository, EpisodeAiringRepository>();
        services.AddSingleton<IBroadcastLocalTimeConverter, BroadcastLocalTimeConverter>();
        services.AddScoped<IEpisodeScheduleService, EpisodeScheduleService>();
        services.AddScoped<IAnimeRankingService, AnimeRankingService>();
        services.AddScoped<IMyTopAnimeService, MyTopAnimeService>();
        services.AddSingleton(Tripwire.Create<IMalClient>(out var mal));
        await using var provider = services.BuildServiceProvider();
        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AnimeTrackerDbContext>();
            SeedARankingOfEveryBand(db);
            await db.SaveChangesAsync();
        }
        Assert.Equal(1, saves.Count); // the seed's own, so the counter counts

        using (var scope = provider.CreateScope())
        {
            var list = await scope.ServiceProvider.GetRequiredService<IMyTopAnimeService>().GetAsync();
            Assert.Equal(7, list.Count);
            Assert.False(scope.ServiceProvider.GetRequiredService<AnimeTrackerDbContext>().ChangeTracker.HasChanges());
        }

        Assert.Equal(1, saves.Count);
        Assert.Empty(mal.Calls);
    }

    private sealed class SaveCounter : SaveChangesInterceptor
    {
        public int Count { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Count++;
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }

        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            Count++;
            return base.SavingChanges(eventData, result);
        }
    }
}
