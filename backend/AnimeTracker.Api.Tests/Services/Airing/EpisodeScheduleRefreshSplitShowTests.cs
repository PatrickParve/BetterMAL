using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Entries;
using AnimeTracker.Api.Services.Ranking;
using AnimeTracker.Api.Services.Relations;
using AnimeTracker.Api.Services.Series;
using AnimeTracker.Api.Services.Updates;
using AnimeTracker.Api.Tests.Services.ScoreHistory;
using AnimeTracker.Api.Tests.Services.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Kit = AnimeTracker.Api.Tests.Services.Airing.AiringRefreshTestKit;

namespace AnimeTracker.Api.Tests.Services.Airing;

// episode-airing-data "A split anime is stored whole" and the split shows of "AniList
// supplies a total episode count MyAnimeList does not have"
// (fix-aired-counts-for-batch-and-split-shows design D4, D6 and D7), modelled on
// Steel Ball Run: AniList holds 1 episode and then 11 for the one MyAnimeList entry.
// Each runs through the batched path and the single one.
public class EpisodeScheduleRefreshSplitShowTests
{
    private const int Id = 61469;
    private const int FirstStage = 190327;
    private const int LaterStages = 210482;

    // The scripted client airs a first part weekly from here, and each later part 200
    // days after the one before.
    private static readonly DateTimeOffset FirstAired = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static void AddSteelBallRun(ScriptedAniListClient aniList, int? secondPartTotal = 11)
    {
        aniList.Add(Id, FirstStage, rows: 1, episodes: 1);
        aniList.AddPart(Id, LaterStages, rows: 11, episodes: secondPartTotal);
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

    /// <summary>A split show as a refresh left it: the sync row with both parts, and rows.</summary>
    private static async Task SeedStoredSplitAsync(AnimeTrackerDbContext db, string airingStatus, int rows = 12)
    {
        await Kit.SeedAsync(db, Id, airingStatus, fetchedAgo: TimeSpan.FromDays(5), aniListId: FirstStage);
        (await db.AnimeAiringSyncs.SingleAsync(s => s.AnimeId == Id)).AniListPartIds = [FirstStage, LaterStages];
        db.EpisodeAirings.AddRange(Enumerable.Range(1, rows)
            .Select(n => new EpisodeAiring { AnimeId = Id, Episode = n, AirsAtUtc = FirstAired.AddDays(n), FetchedAt = FirstAired }));
        await db.SaveChangesAsync();
    }

    private static Task<List<EpisodeAiring>> RowsAsync(AnimeTrackerDbContext db, int animeId = Id) =>
        db.EpisodeAirings.AsNoTracking().Where(e => e.AnimeId == animeId).OrderBy(e => e.Episode).ToListAsync();

    private static async Task<List<string>> RowTextsAsync(AnimeTrackerDbContext db, int animeId = Id) =>
        (await RowsAsync(db, animeId)).Select(e => $"{e.Episode}/{e.AirsAtUtc:O}").ToList();

    private static Task<AnimeAiringSync> SyncAsync(AnimeTrackerDbContext db, int animeId = Id) =>
        db.AnimeAiringSyncs.AsNoTracking().SingleAsync(s => s.AnimeId == animeId);

    private static Task<AnimeMetadata> AnimeAsync(AnimeTrackerDbContext db) =>
        db.AnimeMetadata.AsNoTracking().SingleAsync(a => a.Id == Id);

    // --- Stored whole ---

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BothPartsAreStoredAsOneRunWithTheirOwnDates(bool batched)
    {
        using var db = Kit.CreateDb();
        await Kit.SeedAsync(db, Id);
        var aniList = new ScriptedAniListClient();
        AddSteelBallRun(aniList);

        await RefreshAsync(Kit.CreateService(db, aniList), batched, Id);

        var rows = await RowsAsync(db);
        Assert.Equal(Enumerable.Range(1, 12), rows.Select(r => r.Episode));
        Assert.Equal(FirstAired, rows[0].AirsAtUtc);
        Assert.Equal(FirstAired.AddDays(200), rows[1].AirsAtUtc);          // the second part's episode 1
        Assert.Equal(FirstAired.AddDays(200 + 70), rows[11].AirsAtUtc);    // and its episode 11
        var sync = await SyncAsync(db);
        Assert.Equal(FirstStage, sync.AniListId);
        Assert.Equal([FirstStage, LaterStages], sync.AniListPartIds);
    }

    [Fact]
    public async Task AnOrdinaryShowStoresNoPartIds()
    {
        using var db = Kit.CreateDb();
        await Kit.SeedAsync(db, 1);
        var aniList = new ScriptedAniListClient();
        aniList.Add(1, rows: 3);

        await Kit.CreateService(db, aniList).RefreshBatchAsync([1]);

        var sync = await SyncAsync(db, 1);
        Assert.Equal(901, sync.AniListId);
        Assert.Null(sync.AniListPartIds);
    }

    // --- One part fails ---

    [Fact]
    public async Task WhenTheSecondPartCantBeReadTheStoredRowsStayAndTheOtherAnimeAreStored()
    {
        using var db = Kit.CreateDb();
        await SeedStoredSplitAsync(db, "currently_airing", rows: 3);
        await Kit.SeedAsync(db, 1, "finished_airing");
        var aniList = new ScriptedAniListClient { FailScheduleReadAfterCompletions = 2 };
        AddSteelBallRun(aniList);
        aniList.Add(1, aniListId: 100, rows: 4); // read first, so it is saved before the read fails
        var before = await RowTextsAsync(db);
        var syncBefore = await SyncAsync(db);
        var done = new List<(int Id, AiringRefreshOutcome Outcome)>();

        var result = await Kit.CreateService(db, aniList).RefreshBatchAsync(
            [Id, 1], new RefreshBatchOptions(OnAnimeDone: (id, outcome) => done.Add((id, outcome))));

        Assert.Equal(new RefreshBatchResult(Fetched: 1, NoData: 0, Failed: 1), result);
        Assert.Contains((Id, AiringRefreshOutcome.Failed), done);
        Assert.Equal(before, await RowTextsAsync(db));
        Assert.Equal(syncBefore.LastFetchedAt, (await SyncAsync(db)).LastFetchedAt);
        Assert.Equal(4, (await RowsAsync(db, 1)).Count);
    }

    [Fact]
    public async Task ASingleRefreshWhoseSecondPartFailsKeepsTheStoredRows()
    {
        using var db = Kit.CreateDb();
        await SeedStoredSplitAsync(db, "currently_airing", rows: 3);
        var aniList = new ScriptedAniListClient
        {
            Fail = (what, ids) => what == "schedule" && ids.Contains(LaterStages) ? new HttpRequestException("AniList is down") : null,
        };
        AddSteelBallRun(aniList);
        var before = await RowTextsAsync(db);

        await Assert.ThrowsAsync<HttpRequestException>(() => Kit.CreateService(db, aniList).RefreshOneAsync(Id));

        Assert.Equal(before, await RowTextsAsync(db));
        Assert.Equal([FirstStage, LaterStages], aniList.SingleSchedules);
    }

    [Fact]
    public async Task ASecondPartCutOffByThePageCapIsReadAgainTogetherWithTheFirst()
    {
        using var db = Kit.CreateDb();
        await Kit.SeedAsync(db, Id);
        await Kit.SeedAsync(db, 1, "finished_airing");
        var aniList = new ScriptedAniListClient { PageSize = 50, PageCap = 1 };
        AddSteelBallRun(aniList);
        aniList.Add(1, aniListId: 100, rows: 45); // rows 46 and on are the split show's, and 51 is past the cap

        var result = await Kit.CreateService(db, aniList).RefreshBatchAsync([1, Id]);

        Assert.Equal(new RefreshBatchResult(Fetched: 2, NoData: 0, Failed: 0), result);
        Assert.Equal([100, FirstStage, LaterStages], aniList.ScheduleReads[0].Order());
        Assert.Equal([FirstStage, LaterStages], aniList.ScheduleReads[1].Order());
        Assert.Equal(12, (await RowsAsync(db)).Count);
    }

    [Fact]
    public async Task APartTooLongForOneReadLeavesTheWholeShowAsItWas()
    {
        using var db = Kit.CreateDb();
        await SeedStoredSplitAsync(db, "currently_airing", rows: 3);
        var aniList = new ScriptedAniListClient { PageSize = 5, PageCap = 1 }; // 11 rows never fit
        AddSteelBallRun(aniList);
        var before = await RowTextsAsync(db);

        var result = await Kit.CreateService(db, aniList).RefreshBatchAsync([Id]);

        Assert.Equal(new RefreshBatchResult(Fetched: 0, NoData: 0, Failed: 1), result);
        Assert.Equal(before, await RowTextsAsync(db));
    }

    // --- A finished split show is read by its stored ids ---

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFinishedSplitShowStoresTheEpisodesOfBothPartsAfterARefresh(bool batched)
    {
        using var db = Kit.CreateDb();
        await SeedStoredSplitAsync(db, "finished_airing", rows: 0);
        var aniList = new ScriptedAniListClient();
        AddSteelBallRun(aniList);

        await RefreshAsync(Kit.CreateService(db, aniList), batched, Id);

        Assert.Equal(Enumerable.Range(1, 12), (await RowsAsync(db)).Select(r => r.Episode));
        Assert.Equal([FirstStage, LaterStages], (await SyncAsync(db)).AniListPartIds);
        Assert.Empty(aniList.LookupBatches);
        Assert.Empty(aniList.SingleLookups);
        if (batched)
            Assert.Equal([FirstStage, LaterStages], Assert.Single(aniList.MediaBatches));
        else
            Assert.Equal([FirstStage, LaterStages], aniList.SingleSchedules);
    }

    [Theory]
    [InlineData(true, FirstStage)]
    [InlineData(true, LaterStages)]
    [InlineData(false, FirstStage)]
    [InlineData(false, LaterStages)]
    public async Task APartAniListNoLongerHasFailsTheRefreshAndKeepsTheRows(bool batched, int removed)
    {
        using var db = Kit.CreateDb();
        await SeedStoredSplitAsync(db, "finished_airing");
        var aniList = new ScriptedAniListClient();
        AddSteelBallRun(aniList);
        aniList.Remove(removed);
        var before = await RowTextsAsync(db);
        var syncBefore = await SyncAsync(db);
        var service = Kit.CreateService(db, aniList);

        if (batched)
            Assert.Equal(new RefreshBatchResult(Fetched: 0, NoData: 0, Failed: 1), await service.RefreshBatchAsync([Id]));
        else
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.RefreshOneAsync(Id));

        Assert.Equal(before, await RowTextsAsync(db));
        var sync = await SyncAsync(db);
        Assert.Equal(syncBefore.LastFetchedAt, sync.LastFetchedAt);
        Assert.Equal([FirstStage, LaterStages], sync.AniListPartIds);
    }

    // --- The parts of one show are never in different requests ---

    [Theory]
    [InlineData(48, false)]
    [InlineData(49, false)]
    [InlineData(48, true)]
    [InlineData(49, true)]
    public async Task AGroupOf50AniListIdsNeverSplitsTheParts(int ordinaryBefore, bool storedIds)
    {
        using var db = Kit.CreateDb();
        var aniList = new ScriptedAniListClient();
        var ids = Enumerable.Range(1, ordinaryBefore).ToList();
        foreach (var id in ids)
        {
            if (storedIds)
                await Kit.SeedAsync(db, id, "finished_airing", fetchedAgo: TimeSpan.FromDays(1), aniListId: 900 + id);
            else
                await Kit.SeedAsync(db, id, "finished_airing");
            aniList.Add(id, rows: 1);
        }

        if (storedIds)
            await SeedStoredSplitAsync(db, "finished_airing", rows: 0);
        else
            await Kit.SeedAsync(db, Id, "finished_airing");
        AddSteelBallRun(aniList);
        ids.Add(Id);

        var result = await Kit.CreateService(db, aniList).RefreshBatchAsync(ids);

        Assert.Equal(ids.Count, result.Fetched);
        // 48 and the two parts make 50; with 49 the split show starts a group of its own.
        int[] expected = ordinaryBefore == 48 ? [50] : [49, 2];
        Assert.Equal(expected, aniList.ScheduleReads.Select(r => r.Length));
        Assert.All(aniList.ScheduleReads, r => Assert.Equal(r.Contains(FirstStage), r.Contains(LaterStages)));
        if (storedIds)
        {
            Assert.Equal(expected, aniList.MediaBatches.Select(r => r.Length));
            Assert.All(aniList.MediaBatches, r => Assert.Equal(r.Contains(FirstStage), r.Contains(LaterStages)));
        }

        Assert.Equal(12, (await RowsAsync(db)).Count);
    }

    // --- The total ---

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASplitShowThatIsStillAiringHasNoTotalAndMarkingEpisodesDoesNotCompleteIt(bool batched)
    {
        using var db = Kit.CreateDb();
        await Kit.SeedAsync(db, Id);
        var aniList = new ScriptedAniListClient();
        AddSteelBallRun(aniList);

        await RefreshAsync(Kit.CreateService(db, aniList), batched, Id);

        var anime = await AnimeAsync(db);
        Assert.Null(anime.AniListTotalEpisodes);
        Assert.Null(anime.TotalEpisodes);
        foreach (var watched in new[] { 1, 12 })
        {
            await EditAsync(db, watched);
            var entry = await db.UserAnimeEntries.AsNoTracking().SingleAsync();
            Assert.Equal((WatchStatus.Watching, watched), (entry.Status, entry.EpisodesWatched));
        }
    }

    private static async Task EditAsync(AnimeTrackerDbContext db, int episodesWatched)
    {
        db.ChangeTracker.Clear();
        var edits = new UserAnimeEntryEditService(
            db,
            new NoOpEntrySyncScheduler(),
            new EpisodeScheduleService(new EpisodeAiringRepository(db), Kit.LocalTime),
            new RecordingNewEntryRefreshTrigger(),
            new AnimeRankingService(new UserAnimeEntryRepository(db), new TopAnimeSelectionRepository(db)),
            Kit.LocalTime,
            new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            NullLogger<UserAnimeEntryEditService>.Instance);
        await edits.UpdateEntryAsync(Id, new UserAnimeEntryEditRequest { EpisodesWatched = episodesWatched });
    }

    [Theory]
    [InlineData(true, 11, null, 12)]
    [InlineData(false, 11, null, 12)]
    [InlineData(true, null, null, null)] // the sum only when every part states a total
    [InlineData(false, null, null, null)]
    [InlineData(true, 11, 13, 13)]       // MyAnimeList's own total wins
    [InlineData(false, 11, 13, 13)]
    public async Task ASplitShowThatHasFinishedGetsTheSumOfItsParts(bool batched, int? secondPartTotal, int? malTotal, int? total)
    {
        using var db = Kit.CreateDb();
        await Kit.SeedAsync(db, Id, "finished_airing", malTotal: malTotal);
        var aniList = new ScriptedAniListClient();
        AddSteelBallRun(aniList, secondPartTotal);

        await RefreshAsync(Kit.CreateService(db, aniList), batched, Id);

        var anime = await AnimeAsync(db);
        Assert.Equal(secondPartTotal is null ? null : 12, anime.AniListTotalEpisodes);
        Assert.Equal(total, anime.TotalEpisodes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhenMyAnimeListPublishesATotalLaterItWinsAndTheReleaseIsRecordedOnce(bool batched)
    {
        using var db = Kit.CreateDb();
        await Kit.SeedAsync(db, Id);
        (await db.AnimeMetadata.SingleAsync()).LastSyncedAt = DateTimeOffset.UtcNow.AddDays(-60); // fully fetched before
        await db.SaveChangesAsync();
        var aniList = new ScriptedAniListClient();
        AddSteelBallRun(aniList);
        var service = Kit.CreateService(db, aniList);
        await RefreshAsync(service, batched, Id);

        // A MyAnimeList refresh brings the total.
        db.ChangeTracker.Clear();
        var detector = new AnimeMetadataChangeDetector(
            db, new AnimeUpdateRecorder(db, new AnimeUpdateRelevance(db, new RelationResolver(db))), new SeriesBuildTrigger(), ScoreRecorderTestKit.Create(db));
        var anime = await db.AnimeMetadata.Include(a => a.RelatedAnime).SingleAsync();
        var before = detector.Snapshot(anime);
        anime.MalTotalEpisodes = 24;
        anime.ResolveTotalEpisodes();
        await detector.RecordAsync(anime, before, DateTimeOffset.UtcNow);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        await RefreshAsync(service, batched, Id);

        Assert.Equal(24, (await AnimeAsync(db)).TotalEpisodes);
        var update = Assert.Single(await db.AnimeUpdates.AsNoTracking().ToListAsync());
        Assert.Equal(AnimeUpdateKinds.EpisodeCountReleased, update.Kinds);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheTotalGoingFromOneToUnknownAndTheEpisodesThatJoinRecordNoUpdate(bool batched)
    {
        // As the version before left it: the first part only, and its 1 as the total.
        using var db = Kit.CreateDb();
        await Kit.SeedAsync(db, Id, fetchedAgo: TimeSpan.FromDays(3), aniListId: FirstStage);
        var anime = await db.AnimeMetadata.SingleAsync();
        anime.AniListTotalEpisodes = 1;
        anime.ResolveTotalEpisodes();
        db.EpisodeAirings.Add(new EpisodeAiring { AnimeId = Id, Episode = 1, AirsAtUtc = FirstAired, FetchedAt = FirstAired });
        await db.SaveChangesAsync();
        var aniList = new ScriptedAniListClient();
        AddSteelBallRun(aniList);

        await RefreshAsync(Kit.CreateService(db, aniList), batched, Id);

        Assert.Null((await AnimeAsync(db)).TotalEpisodes);
        Assert.Equal(12, (await RowsAsync(db)).Count);
        Assert.Empty(await db.AnimeUpdates.ToListAsync());
    }
}
