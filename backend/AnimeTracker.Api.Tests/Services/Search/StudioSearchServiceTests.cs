using AnimeTracker.Api.Controllers;
using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Airing.AniList;
using AnimeTracker.Api.Services.Mal;
using AnimeTracker.Api.Services.Search;
using AnimeTracker.Api.Services.Studios;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AnimeTracker.Api.Tests.Services.Search;

// studio-search spec (add-my-top-anime-studio-search-and-instant-games tasks 3.1 and 3.2): the search
// over the real cached index and stored anime, with outside clients that refuse and record any call.
public class StudioSearchServiceTests
{
    private static ServiceProvider BuildProvider(out Tripwire mal, out Tripwire malStudios, out Tripwire aniList)
    {
        var databaseName = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddDbContext<AnimeTrackerDbContext>(options => options.UseInMemoryDatabase(databaseName));
        services.AddScoped<IAnimeMetadataRepository, AnimeMetadataRepository>();
        services.AddSingleton<IAnimeSearchIndex, AnimeSearchIndexCache>();
        services.AddScoped<StudioSearchService>();
        services.AddSingleton(Tripwire.Create<IMalClient>(out mal));
        services.AddSingleton(Tripwire.Create<IMalStudioClient>(out malStudios));
        services.AddSingleton(Tripwire.Create<IAniListClient>(out aniList));
        return services.BuildServiceProvider();
    }

    private static async Task SaveAsync(ServiceProvider provider, Action<AnimeTrackerDbContext> change)
    {
        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AnimeTrackerDbContext>();
        change(db);
        await db.SaveChangesAsync();
    }

    private static async Task<List<StudioSearchResultDto>> SearchAsync(
        ServiceProvider provider, string query, int limit = 5, bool hideHentai = false)
    {
        using var scope = provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<StudioSearchService>().SearchAsync(query, limit, hideHentai);
    }

    private static AnimeMetadata Stored(int id, string studio, int popularity, string? rating = null)
    {
        var anime = new AnimeMetadata
        {
            Id = id, Title = $"Anime {id}", MalPictureUrl = $"https://mal/{id}.jpg",
            PopularityRank = popularity, Rating = rating, Studios = [studio],
        };
        anime.ResolvePictureUrl();
        return anime;
    }

    [Fact]
    public async Task AStudioBringsItsNameItsCountAndItsPosters()
    {
        using var provider = BuildProvider(out _, out _, out _);
        await SaveAsync(provider, db => db.AnimeMetadata.AddRange(
            Stored(1, "MAPPA", 30), Stored(2, "MAPPA", 10), Stored(3, "MAPPA", 20), Stored(4, "MAPPA", 40), Stored(5, "Sunrise", 1)));

        var studio = Assert.Single(await SearchAsync(provider, "mappa"));

        Assert.Equal("MAPPA", studio.Name);
        Assert.Equal(4, studio.AnimeCount);
        Assert.Equal(["https://mal/2.jpg", "https://mal/3.jpg", "https://mal/1.jpg"], studio.PictureUrls);
    }

    [Fact]
    public async Task HideNsfwChangesThePostersAndNothingElse()
    {
        using var provider = BuildProvider(out _, out _, out _);
        await SaveAsync(provider, db => db.AnimeMetadata.AddRange(
            Stored(1, "Studio A", 1, "rx"), Stored(2, "Studio A", 2), Stored(3, "Studio A", 3), Stored(4, "Studio A", 4),
            Stored(5, "Studio B", 5, "rx")));

        var shown = await SearchAsync(provider, "studio");
        var hidden = await SearchAsync(provider, "studio", hideHentai: true);

        Assert.Equal([("Studio A", 4), ("Studio B", 1)], shown.Select(s => (s.Name, s.AnimeCount)));
        Assert.Equal(shown.Select(s => (s.Name, s.AnimeCount)), hidden.Select(s => (s.Name, s.AnimeCount)));
        Assert.Equal(["https://mal/1.jpg", "https://mal/2.jpg", "https://mal/3.jpg"], shown[0].PictureUrls);
        Assert.Equal(["https://mal/5.jpg"], shown[1].PictureUrls);
        Assert.Equal(["https://mal/2.jpg", "https://mal/3.jpg", "https://mal/4.jpg"], hidden[0].PictureUrls);
        Assert.Empty(hidden[1].PictureUrls);
    }

    [Fact]
    public async Task AChosenPictureIsUsedOnceTheIndexIsInvalidated()
    {
        using var provider = BuildProvider(out _, out _, out _);
        await SaveAsync(provider, db => db.AnimeMetadata.Add(Stored(1, "MAPPA", 1)));
        Assert.Equal(["https://mal/1.jpg"], Assert.Single(await SearchAsync(provider, "mappa")).PictureUrls);

        // What choosing a picture does: the choice stored, then the index told.
        await SaveAsync(provider, db =>
        {
            var anime = db.AnimeMetadata.Single();
            anime.SelectedPictureUrl = "https://image.tmdb.org/t/p/original/chosen.jpg";
            anime.ResolvePictureUrl();
        });
        Assert.Equal(["https://mal/1.jpg"], Assert.Single(await SearchAsync(provider, "mappa")).PictureUrls);
        provider.GetRequiredService<IAnimeSearchIndex>().Invalidate();

        Assert.Equal(
            ["https://image.tmdb.org/t/p/original/chosen.jpg"], Assert.Single(await SearchAsync(provider, "mappa")).PictureUrls);
    }

    [Fact]
    public async Task AStoredRatingReachesTheTableOnceTheIndexIsInvalidated()
    {
        using var provider = BuildProvider(out _, out _, out _);
        await SaveAsync(provider, db => db.AnimeMetadata.Add(Stored(1, "MAPPA", 1)));
        Assert.Single(Assert.Single(await SearchAsync(provider, "mappa", hideHentai: true)).PictureUrls);

        await SaveAsync(provider, db => db.AnimeMetadata.Single().Rating = "rx");
        provider.GetRequiredService<IAnimeSearchIndex>().Invalidate();

        var studio = Assert.Single(await SearchAsync(provider, "mappa", hideHentai: true));
        Assert.Empty(studio.PictureUrls);
        Assert.Equal(1, studio.AnimeCount);
    }

    [Fact]
    public async Task TheLimitKeepsTheFirstOfTheOrder()
    {
        using var provider = BuildProvider(out _, out _, out _);
        await SaveAsync(provider, db => db.AnimeMetadata.AddRange(
            Enumerable.Range(1, 9).Select(i => Stored(i, $"Studio {(char)('A' + i % 9)}", i))));

        Assert.Equal(["Studio A", "Studio B", "Studio C"], (await SearchAsync(provider, "studio", limit: 3)).Select(s => s.Name));
        Assert.Equal(9, (await SearchAsync(provider, "studio", limit: 200)).Count);
    }

    [Fact]
    public async Task NothingIsAskedOfMyAnimeListOrAniList()
    {
        using var provider = BuildProvider(out var mal, out var malStudios, out var aniList);
        await SaveAsync(provider, db => db.AnimeMetadata.AddRange(Stored(1, "MAPPA", 1), Stored(2, "Studio Deen", 2, "rx")));

        foreach (var query in new[] { "mappa", "deen", "\"mappa\"", "a", "nothing matches this", "!!!", "" })
        {
            await SearchAsync(provider, query);
            await SearchAsync(provider, query, limit: 200, hideHentai: true);
        }

        Assert.Equal("MAPPA", Assert.Single(await SearchAsync(provider, "mappa")).Name); // it did answer
        Assert.Empty(mal.Calls);
        Assert.Empty(malStudios.Calls);
        Assert.Empty(aniList.Calls);
    }

    [Theory]
    [InlineData(typeof(StudioSearchService), typeof(IAnimeSearchIndex))]
    [InlineData(typeof(StudioSearchController), typeof(StudioSearchService))]
    public void TheSearchIsGivenTheStoredIndexAndNothingElse(Type type, Type only)
    {
        var dependencies = type.GetConstructors().SelectMany(c => c.GetParameters()).Select(p => p.ParameterType);

        Assert.Equal([only], dependencies);
    }
}
