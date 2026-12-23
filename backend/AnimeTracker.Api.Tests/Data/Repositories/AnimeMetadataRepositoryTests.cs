using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Tests.Data.Repositories;

public class AnimeMetadataRepositoryTests
{
    private static AnimeTrackerDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    // redesign-wrapped-data tasks.md 4.1: MyAnimeList's pictures, for a year's Wrapped.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThePicturesOfTheAskedAnimeComeInMyAnimeListsOrderAndUnfetchedOnesAreAbsent(bool byTheDefault)
    {
        using var db = CreateDb();
        db.AnimeMetadata.AddRange(
            new AnimeMetadata { Id = 1, Title = "Three", PictureUrls = ["c", "a", "b"] },
            new AnimeMetadata { Id = 2, Title = "Never fetched" },
            new AnimeMetadata { Id = 3, Title = "None there", PictureUrls = [] },
            new AnimeMetadata { Id = 4, Title = "Not asked for", PictureUrls = ["d"] });
        await db.SaveChangesAsync();
        var repository = new AnimeMetadataRepository(db);
        IAnimeMetadataRepository asked = byTheDefault ? new OlderReadsOnly(repository) : repository;

        var pictures = await asked.GetPictureUrlsAsync([1, 2, 3, 99]);

        Assert.Equal([1, 3], pictures.Keys.Order());
        Assert.Equal(["c", "a", "b"], pictures[1]);
        Assert.Empty(pictures[3]);
    }

    private sealed class OlderReadsOnly(IAnimeMetadataRepository inner) : IAnimeMetadataRepository
    {
        public Task<AnimeMetadata?> GetByIdAsync(int id, CancellationToken ct = default) => inner.GetByIdAsync(id, ct);
        public Task<List<AnimeMetadata>> GetAllAsync(CancellationToken ct = default) => inner.GetAllAsync(ct);
        public Task<List<AnimeTitleProjection>> GetSearchIndexAsync(CancellationToken ct = default) => inner.GetSearchIndexAsync(ct);
        public Task<List<AnimeSearchFallbackProjection>> GetSearchFallbackIndexAsync(CancellationToken ct = default) =>
            inner.GetSearchFallbackIndexAsync(ct);
    }
}
