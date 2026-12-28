using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Airing.AniList;
using Microsoft.EntityFrameworkCore;
using Kit = AnimeTracker.Api.Tests.Services.Airing.AiringRefreshTestKit;

namespace AnimeTracker.Api.Tests.Services.Airing;

// episode-airing-data "An unfinished anime is looked up again at each refresh"
// (fix-aired-counts-for-batch-and-split-shows design D5). Each refresh runs through
// the batched path and the single one.
public class EpisodeScheduleRefreshLookUpAgainTests
{
    private const int Id = 61469;
    private const int FirstStage = 190327;
    private const int LaterStages = 210482;
    private const int LastStages = 220622;

    private static void AddSteelBallRun(ScriptedAniListClient aniList)
    {
        aniList.Add(Id, FirstStage, rows: 1, episodes: 1);
        aniList.AddPart(Id, LaterStages, rows: 11, episodes: 11);
    }

    private static async Task RefreshAsync(EpisodeScheduleRefreshService service, bool batched, params int[] ids)
    {
        if (batched)
        {
            await service.RefreshBatchAsync(ids);
            return;
        }

        foreach (var id in ids)
            await service.RefreshOneAsync(id);
    }

    private static async Task<List<int>> EpisodesAsync(AnimeTrackerDbContext db, int animeId = Id) =>
        await db.EpisodeAirings.AsNoTracking().Where(e => e.AnimeId == animeId).OrderBy(e => e.Episode).Select(e => e.Episode).ToListAsync();

    private static Task<AnimeAiringSync> SyncAsync(AnimeTrackerDbContext db, int animeId = Id) =>
        db.AnimeAiringSyncs.AsNoTracking().SingleAsync(s => s.AnimeId == animeId);

    // --- A part linked later ---

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APartLinkedLaterJoinsByItself(bool batched)
    {
        using var db = Kit.CreateDb();
        await Kit.SeedAsync(db, Id);
        var aniList = new ScriptedAniListClient();
        AddSteelBallRun(aniList);
        var service = Kit.CreateService(db, aniList);
        await RefreshAsync(service, batched, Id);
        Assert.Equal(Enumerable.Range(1, 12), await EpisodesAsync(db));

        aniList.AddPart(Id, LastStages, rows: 12, status: "RELEASING", episodes: 12); // AniList links it now
        db.ChangeTracker.Clear();
        await RefreshAsync(service, batched, Id);

        Assert.Equal(Enumerable.Range(1, 24), await EpisodesAsync(db));
        Assert.Equal([FirstStage, LaterStages, LastStages], (await SyncAsync(db)).AniListPartIds);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APartAniListUnlinksLeavesAgain(bool batched)
    {
        using var db = Kit.CreateDb();
        await Kit.SeedAsync(db, Id);
        var aniList = new ScriptedAniListClient();
        AddSteelBallRun(aniList);
        var second = aniList.AddPart(Id, LastStages, rows: 2, episodes: 2);
        var service = Kit.CreateService(db, aniList);
        await RefreshAsync(service, batched, Id);

        second.Linked = false;
        db.ChangeTracker.Clear();
        await RefreshAsync(service, batched, Id);

        Assert.Equal(Enumerable.Range(1, 12), await EpisodesAsync(db));
        Assert.Equal([FirstStage, LaterStages], (await SyncAsync(db)).AniListPartIds);
    }

    [Theory]
    [InlineData(true, "currently_airing")]
    [InlineData(false, "currently_airing")]
    [InlineData(true, "not_yet_aired")]
    [InlineData(false, "not_yet_aired")]
    [InlineData(true, null)]
    [InlineData(false, null)]
    public async Task AnAnimeThatHasntFinishedIsLookedUpAgainAndItsRelationsRenewed(bool batched, string? airingStatus)
    {
        using var db = Kit.CreateDb();
        await Kit.SeedAsync(db, 1, airingStatus!, fetchedAgo: TimeSpan.FromDays(3), aniListId: 901);
        db.AniListRelations.Add(new AniListRelation { AnimeId = 1, RelatedAnimeId = 2, RelationType = "PREQUEL" });
        await db.SaveChangesAsync();
        var aniList = new ScriptedAniListClient();
        aniList.Add(1, rows: 2, status: "RELEASING").Relations = [new AniListRelationEdge("SEQUEL", 3)];

        await RefreshAsync(Kit.CreateService(db, aniList), batched, 1);

        Assert.Equal(1, batched ? aniList.LookupBatches.Count : aniList.SingleLookups.Count);
        Assert.Empty(aniList.MediaBatches);
        var relation = Assert.Single(await db.AniListRelations.AsNoTracking().ToListAsync());
        Assert.Equal((3, "SEQUEL"), (relation.RelatedAnimeId, relation.RelationType));
        Assert.True((await SyncAsync(db, 1)).RelationsFetchedAt > DateTimeOffset.UtcNow.AddMinutes(-1));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFinishedAnimeWithAStoredIdIsntLookedUp(bool batched)
    {
        using var db = Kit.CreateDb();
        await Kit.SeedAsync(db, 1, "finished_airing", fetchedAgo: TimeSpan.FromDays(3), aniListId: 901);
        var aniList = new ScriptedAniListClient();
        aniList.Add(1, rows: 2);

        await RefreshAsync(Kit.CreateService(db, aniList), batched, 1);

        Assert.Empty(aniList.LookupBatches);
        Assert.Empty(aniList.SingleLookups);
        Assert.Equal([1, 2], await EpisodesAsync(db, 1));
    }

    [Fact]
    public async Task FiftySixUnfinishedAnimeWithAStoredIdTakeThreeLookupsAndNoReadByAniListId()
    {
        using var db = Kit.CreateDb();
        var aniList = new ScriptedAniListClient();
        var ids = Enumerable.Range(1, 56).ToList();
        foreach (var id in ids)
        {
            await Kit.SeedAsync(db, id, fetchedAgo: TimeSpan.FromDays(1), aniListId: 900 + id);
            aniList.Add(id, rows: 1, status: "RELEASING");
        }

        var result = await Kit.CreateService(db, aniList).RefreshBatchAsync(ids);

        Assert.Equal(56, result.Fetched);
        Assert.Equal([25, 25, 6], aniList.LookupBatches.Select(b => b.Length));
        Assert.Empty(aniList.MediaBatches);
    }

    // --- AniList drops the link ---

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhereAniListNoLongerAnswersForTheMalIdTheStoredIdIsRead(bool batched)
    {
        using var db = Kit.CreateDb();
        await Kit.SeedAsync(db, 1, fetchedAgo: TimeSpan.FromDays(3), aniListId: 901);
        var relationsAt = (await SyncAsync(db, 1)).RelationsFetchedAt;
        db.AniListRelations.Add(new AniListRelation { AnimeId = 1, RelatedAnimeId = 2, RelationType = "PREQUEL" });
        await db.SaveChangesAsync();
        var aniList = new ScriptedAniListClient();
        aniList.Add(1, rows: 2, status: "RELEASING").Linked = false;

        await RefreshAsync(Kit.CreateService(db, aniList), batched, 1);

        Assert.Equal([1, 2], await EpisodesAsync(db, 1));
        var sync = await SyncAsync(db, 1);
        Assert.Equal(901, sync.AniListId); // not recorded as unknown to AniList
        Assert.True(sync.LastFetchedAt > DateTimeOffset.UtcNow.AddMinutes(-1));
        Assert.Equal(relationsAt, sync.RelationsFetchedAt); // no lookup answered, so nothing new about relations
        Assert.Single(await db.AniListRelations.ToListAsync());
        if (batched)
        {
            Assert.Equal([1], Assert.Single(aniList.LookupBatches));
            Assert.Equal([901], Assert.Single(aniList.MediaBatches));
        }
        else
        {
            Assert.Equal([1], aniList.SingleLookups);
            Assert.Equal([901], aniList.SingleSchedules);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhereAniListDropsTheLinkOfASplitShowEveryStoredPartIsRead(bool batched)
    {
        using var db = Kit.CreateDb();
        await Kit.SeedAsync(db, Id, fetchedAgo: TimeSpan.FromDays(3), aniListId: FirstStage);
        (await db.AnimeAiringSyncs.SingleAsync()).AniListPartIds = [FirstStage, LaterStages];
        await db.SaveChangesAsync();
        var aniList = new ScriptedAniListClient();
        aniList.Add(Id, FirstStage, rows: 1, episodes: 1).Linked = false;
        aniList.AddPart(Id, LaterStages, rows: 11, episodes: 11).Linked = false;

        await RefreshAsync(Kit.CreateService(db, aniList), batched, Id);

        Assert.Equal(Enumerable.Range(1, 12), await EpisodesAsync(db));
        var sync = await SyncAsync(db);
        Assert.Equal(FirstStage, sync.AniListId);
        Assert.Equal([FirstStage, LaterStages], sync.AniListPartIds);
        Assert.Null((await db.AnimeMetadata.AsNoTracking().SingleAsync()).TotalEpisodes);
    }

    // --- A lookup that fails ---

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFailedLookupCountsAsFailedAndLeavesTheStoredEpisodesAndIdsAlone(bool batched)
    {
        using var db = Kit.CreateDb();
        await Kit.SeedAsync(db, Id, fetchedAgo: TimeSpan.FromDays(3), aniListId: FirstStage);
        (await db.AnimeAiringSyncs.SingleAsync()).AniListPartIds = [FirstStage, LaterStages];
        db.EpisodeAirings.Add(new EpisodeAiring { AnimeId = Id, Episode = 7, AirsAtUtc = DateTimeOffset.UtcNow.AddDays(-9), FetchedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        var fetchedAt = (await SyncAsync(db)).LastFetchedAt;
        var aniList = new ScriptedAniListClient { Fail = (what, _) => what == "lookup" ? new HttpRequestException("AniList is down") : null };
        AddSteelBallRun(aniList);
        var service = Kit.CreateService(db, aniList);

        if (batched)
            Assert.Equal(new RefreshBatchResult(Fetched: 0, NoData: 0, Failed: 1), await service.RefreshBatchAsync([Id]));
        else
            await Assert.ThrowsAsync<HttpRequestException>(() => service.RefreshOneAsync(Id));

        Assert.Equal([7], await EpisodesAsync(db));
        var sync = await SyncAsync(db);
        Assert.Equal(FirstStage, sync.AniListId);
        Assert.Equal([FirstStage, LaterStages], sync.AniListPartIds);
        Assert.Equal(fetchedAt, sync.LastFetchedAt);
        Assert.Empty(aniList.MediaBatches);
        Assert.Empty(aniList.ScheduleReads);
        Assert.Empty(aniList.SingleSchedules);
    }

    // --- The hourly catch-up ---

    [Fact]
    public async Task TheCatchUpMakesNoRequestForAnimeThatAreStillAiringAndHaveTheirMark()
    {
        using var db = Kit.CreateDb();
        await Kit.SeedAsync(db, 1, "currently_airing", fetchedAgo: TimeSpan.FromDays(1), aniListId: 901);
        await Kit.SeedAsync(db, 2, "currently_airing", fetchedAgo: TimeSpan.FromDays(30), aniListId: 902);
        await Kit.SeedAsync(db, 3, "not_yet_aired", fetchedAgo: TimeSpan.FromDays(200), aniListId: 903);
        await Kit.SeedAsync(db, 4, "finished_airing", fetchedAgo: TimeSpan.FromDays(200), aniListId: 904);
        var aniList = new ScriptedAniListClient();
        foreach (var id in new[] { 1, 2, 3, 4 })
            aniList.Add(id, rows: 2);

        await Kit.CreateService(db, aniList).CatchUpAsync();

        Assert.Empty(aniList.LookupBatches);
        Assert.Empty(aniList.MediaBatches);
        Assert.Empty(aniList.ScheduleReads);
    }
}
