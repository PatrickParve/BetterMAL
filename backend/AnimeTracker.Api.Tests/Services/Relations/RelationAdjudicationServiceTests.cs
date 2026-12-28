using System.Net;
using System.Text;
using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Airing.AniList;
using AnimeTracker.Api.Services.Relations;
using AnimeTracker.Api.Services.Setup;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace AnimeTracker.Api.Tests.Services.Relations;

// relation-confidence spec, "A split anime's AniList relations are those of all its
// parts". The real AniList client over a stubbed answer, so that joining the parts
// and storing their relations are one path.
public class RelationAdjudicationServiceTests
{
    // A (MAL 100) is two AniList entries; only the second lists B (MAL 200) as a sequel.
    private const string Answer =
        """
        {"data":{"Page":{"media":[
          {"id":1000,"idMal":100,"episodes":1,"relations":{"edges":[{"relationType":"SEQUEL","node":{"id":2000,"idMal":100}}]}},
          {"id":2000,"idMal":100,"episodes":11,"relations":{"edges":[
            {"relationType":"PREQUEL","node":{"id":1000,"idMal":100}},
            {"relationType":"SEQUEL","node":{"id":3000,"idMal":200}}]}}
        ]}}}
        """;

    private sealed class AnsweringHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }

    [Fact]
    public async Task ASequelThatOnlyTheSecondPartHasIsStoredAndConfirmsTheRelation()
    {
        using var db = new AnimeTrackerDbContext(
            new DbContextOptionsBuilder<AnimeTrackerDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var fetched = DateTimeOffset.UtcNow;
        // MyAnimeList lists B as the sequel of A, and B stores nothing back.
        db.AnimeMetadata.Add(new AnimeMetadata
        {
            Id = 100, Title = "A", LastSyncedAt = fetched,
            RelatedAnime = [new AnimeRelatedAnime { AnimeId = 100, RelatedAnimeId = 200, RelationType = "sequel", Title = "B" }],
        });
        db.AnimeMetadata.Add(new AnimeMetadata { Id = 200, Title = "B", LastSyncedAt = fetched });
        db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = 100, Status = WatchStatus.Watching });
        // B is known to AniList too, so a relation AniList didn't list would read as Contradicted.
        db.AnimeAiringSyncs.Add(new AnimeAiringSync { AnimeId = 200, AniListId = 3000, LastFetchedAt = fetched, RelationsFetchedAt = fetched });
        await db.SaveChangesAsync();
        var client = new AniListClient(
            new HttpClient(new AnsweringHandler(Answer)) { BaseAddress = new Uri("https://graphql.anilist.co/") },
            new AniListRequestPacer(), new AniListServiceHealth(), NullLogger<AniListClient>.Instance);
        var service = new RelationAdjudicationService(
            db, client, new AniListRelationStore(db), NullLogger<RelationAdjudicationService>.Instance);

        Assert.Equal(1, await service.RunBatchAsync(25));

        var stored = await db.AniListRelations.AsNoTracking().SingleAsync();
        Assert.Equal((100, 200, "SEQUEL"), (stored.AnimeId, stored.RelatedAnimeId, stored.RelationType));
        Assert.Equal(1000, (await db.AnimeAiringSyncs.AsNoTracking().SingleAsync(s => s.AnimeId == 100)).AniListId);
        var a = await db.AnimeMetadata.Include(x => x.RelatedAnime).SingleAsync(x => x.Id == 100);
        Assert.Equal(RelationConfidence.Confirmed, Assert.Single(await new RelationResolver(db).GetEdgesAsync(a)).Confidence);
    }
}
