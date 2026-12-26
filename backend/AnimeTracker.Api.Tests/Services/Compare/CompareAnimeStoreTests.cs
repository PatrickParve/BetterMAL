using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Compare;
using AnimeTracker.Api.Services.Mal.Dto;
using AnimeTracker.Api.Services.Search;
using AnimeTracker.Api.Tests.Services.Search;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Tests.Services.Compare;

// compare-with-a-mal-user task 2.1 (design.md D7): one store for the anime the compare page's own
// fetch brings and for all that come with a user's list. What it may add, what it must leave, how
// often it saves, and what happens when another writer stores one of the anime first.
public class CompareAnimeStoreTests
{
    private static readonly string[] Details =
    [
        nameof(AnimeMetadata.Genres), nameof(AnimeMetadata.Studios), nameof(AnimeMetadata.MalStudioIds),
        nameof(AnimeMetadata.AverageEpisodeDurationSeconds),
    ];

    private static string NewStore() => Guid.NewGuid().ToString();

    private static async Task SeedAsync(string name, params AnimeMetadata[] rows)
    {
        using var db = CompareTestKit.CreateDb(name);
        db.AnimeMetadata.AddRange(rows);
        await db.SaveChangesAsync();
    }

    private static async Task StoreAsync(string name, params MalAnimeNode[] nodes)
    {
        using var db = CompareTestKit.CreateDb(name);
        await new CompareAnimeStore(db, new FakeAnimeSearchIndex()).StoreAsync(nodes);
    }

    // As a season listing left it, then fully fetched, or fetched by the compare page.
    private static AnimeMetadata FullyFetched(int id)
    {
        var row = CompareTestKit.ListingRow(CompareTestKit.ListingNode(id));
        row.LastSyncedAt = new DateTimeOffset(2026, 11, 2, 4, 0, 0, TimeSpan.Zero);
        row.Synopsis = "Stored by a full fetch.";
        row.AiredTo = new DateOnly(2024, 3, 22);
        return row;
    }

    private static AnimeMetadata WithGenresOnly(int id)
    {
        var row = CompareTestKit.ListingRow(CompareTestKit.ListingNode(id));
        row.Genres = []; // even an empty list says that the details were asked for
        return row;
    }

    [Fact]
    public async Task ANeverStoredAnimesRowIsTheOneTheSingleFetchStores()
    {
        var (fetched, listed) = (NewStore(), NewStore());

        using (var db = CompareTestKit.CreateDb(fetched))
            await CompareTestKit.Service(db, new CompareTestKit.FakeMal()).FetchAsync(52991);
        await StoreAsync(listed, CompareTestKit.Node(1), CompareTestKit.Node(52991), CompareTestKit.Node(3));

        var single = await CompareTestKit.ColumnsAsync(fetched, 52991);
        var ofMany = await CompareTestKit.ColumnsAsync(listed, 52991);

        // When the score was read is each store's own moment; everything else is the same answer.
        CompareTestKit.AssertUnchangedBut(single, ofMany, nameof(AnimeMetadata.LastScoreSyncedAt));
        Assert.NotEqual("null", ofMany[nameof(AnimeMetadata.LastScoreSyncedAt)]);
        Assert.Equal("[\"Adventure\"]", ofMany[nameof(AnimeMetadata.Genres)]);
        Assert.Equal("[\"Madhouse\"]", ofMany[nameof(AnimeMetadata.Studios)]);
        Assert.Equal("\"2023-09-29\"", ofMany[nameof(AnimeMetadata.AiredFrom)]);
        Assert.Equal("1440", ofMany[nameof(AnimeMetadata.AverageEpisodeDurationSeconds)]);
    }

    [Fact]
    public async Task AnAnimeStoredWithoutDetailsGainsOnlyThose()
    {
        var name = NewStore();
        var undated = CompareTestKit.ListingRow(CompareTestKit.ListingNode(2));
        undated.AiredFrom = null;
        await SeedAsync(name, CompareTestKit.ListingRow(CompareTestKit.ListingNode(1)), undated);
        var (before, undatedBefore) = (await CompareTestKit.ColumnsAsync(name, 1), await CompareTestKit.ColumnsAsync(name, 2));

        await StoreAsync(name, CompareTestKit.Node(1), CompareTestKit.Node(2), CompareTestKit.Node(3));

        var after = await CompareTestKit.ColumnsAsync(name, 1);
        CompareTestKit.AssertUnchangedBut(before, after, Details);
        Assert.All(Details, column => Assert.Equal("null", before[column]));
        Assert.Equal(["[\"Adventure\"]", "[\"Madhouse\"]", "[11]", "1440"], Details.Select(column => after[column]));

        // Its premiere date is one of them only where the listing had none.
        var undatedAfter = await CompareTestKit.ColumnsAsync(name, 2);
        CompareTestKit.AssertUnchangedBut(undatedBefore, undatedAfter, [.. Details, nameof(AnimeMetadata.AiredFrom)]);
        Assert.Equal("\"2023-09-29\"", undatedAfter[nameof(AnimeMetadata.AiredFrom)]);
    }

    [Fact]
    public async Task AnAnimeWithItsDetailsKeepsEveryColumn()
    {
        var name = NewStore();
        await SeedAsync(name, FullyFetched(1), WithGenresOnly(2));
        var before = (await CompareTestKit.ColumnsAsync(name, 1), await CompareTestKit.ColumnsAsync(name, 2));

        await StoreAsync(name, CompareTestKit.Node(1), CompareTestKit.Node(2), CompareTestKit.Node(3));

        CompareTestKit.AssertUnchangedBut(before.Item1, await CompareTestKit.ColumnsAsync(name, 1));
        CompareTestKit.AssertUnchangedBut(before.Item2, await CompareTestKit.ColumnsAsync(name, 2));
    }

    [Fact]
    public async Task OnlyAnimeRecordsAreWrittenAndTheyStillCountAsNeverFullyFetched()
    {
        var name = NewStore();
        await SeedAsync(name, CompareTestKit.ListingRow(CompareTestKit.ListingNode(1)));

        // Each of these comes with a relation, a season and airing details.
        await StoreAsync(name, CompareTestKit.Node(1), CompareTestKit.Node(2), CompareTestKit.Node(3));

        var tables = CompareTestKit.Tables(name);
        Assert.Equal([nameof(AnimeMetadata)], tables.Where(table => table.Value.Count > 0).Select(table => table.Key));

        using var db = CompareTestKit.CreateDb(name);
        var rows = await db.AnimeMetadata.AsNoTracking().ToListAsync();
        Assert.Equal([1, 2, 3], rows.Select(row => row.Id).Order());
        Assert.All(rows, row =>
        {
            Assert.Equal(default, row.LastSyncedAt);
            Assert.Null(row.AiringStatus);
            Assert.Null(row.Synopsis);
        });
    }

    // Nothing it is given could queue a series build, read a change as news or ask MyAnimeList.
    [Fact]
    public void ItIsGivenTheDatabaseAndTheSearchIndexAndNothingElse() => Assert.Equal(
        [typeof(AnimeTrackerDbContext), typeof(IAnimeSearchIndex)],
        typeof(CompareAnimeStore).GetConstructors().Single().GetParameters().Select(p => p.ParameterType));

    [Fact]
    public async Task AWholeListIsOneSaveAndMarksTheSearchIndexStaleOnceAfterIt()
    {
        var name = NewStore();
        await SeedAsync(name,
            [.. Enumerable.Range(1, 5).Select(id => CompareTestKit.ListingRow(CompareTestKit.ListingNode(id))),
             .. Enumerable.Range(6, 5).Select(FullyFetched)]);
        var watch = new CompareTestKit.SaveWatch();
        int? storedWhenMarked = null;
        var index = new Index(() => storedWhenMarked = CompareTestKit.Tables(name)[nameof(AnimeMetadata)].Count);

        using (var db = CompareTestKit.CreateDb(name, watch))
            await new CompareAnimeStore(db, index).StoreAsync([.. Enumerable.Range(1, 60).Select(CompareTestKit.Node)]);

        Assert.Equal(1, watch.Saves);
        Assert.Equal(1, index.Marked);
        Assert.Equal(60, storedWhenMarked); // the rows were there to be read by then
    }

    [Fact]
    public async Task NothingToStoreIsNoSaveAndLeavesTheSearchIndex()
    {
        var name = NewStore();
        await SeedAsync(name, FullyFetched(1), WithGenresOnly(2));
        var watch = new CompareTestKit.SaveWatch();
        var index = new Index();

        using (var db = CompareTestKit.CreateDb(name, watch))
        {
            await new CompareAnimeStore(db, index).StoreAsync([]);
            await new CompareAnimeStore(db, index).StoreAsync([CompareTestKit.Node(1), CompareTestKit.Node(2)]);
        }

        Assert.Equal(0, watch.Saves);
        Assert.Equal(0, index.Marked);
    }

    [Fact]
    public async Task AnAnimeGivenTwiceIsStoredOnceAsItCameFirst()
    {
        var name = NewStore();
        await SeedAsync(name, CompareTestKit.ListingRow(CompareTestKit.ListingNode(2)));
        var (again, bareAgain) = (CompareTestKit.Node(1), CompareTestKit.Node(2));
        again.Title = "Given again";
        bareAgain.Genres = [new MalGenre { Id = 4, Name = "Comedy" }];

        await StoreAsync(name, CompareTestKit.Node(1), CompareTestKit.Node(2), again, bareAgain);

        Assert.Equal("\"Sousou no Frieren\"", (await CompareTestKit.ColumnsAsync(name, 1))[nameof(AnimeMetadata.Title)]);
        Assert.Equal("[\"Adventure\"]", (await CompareTestKit.ColumnsAsync(name, 2))[nameof(AnimeMetadata.Genres)]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhenAnotherWriterStoresAnAnimeFirstTheirRowStaysAndTheRestIsStoredOnTheSecondTry(bool withDetails)
    {
        var name = NewStore();
        await SeedAsync(name, CompareTestKit.ListingRow(CompareTestKit.ListingNode(1)));
        Dictionary<string, string>? theirs = null;
        var watch = new CompareTestKit.SaveWatch(save =>
        {
            if (save > 1)
                return;
            // Between this store's read and its save, a visit to anime 2's page (or a listing).
            using var other = CompareTestKit.CreateDb(name);
            other.AnimeMetadata.Add(withDetails ? FullyFetched(2) : CompareTestKit.ListingRow(CompareTestKit.ListingNode(2)));
            other.SaveChanges();
            theirs = CompareTestKit.ColumnsAsync(name, 2).GetAwaiter().GetResult();
            throw CompareTestKit.KeyClash();
        });
        var index = new Index();

        using (var db = CompareTestKit.CreateDb(name, watch))
            await new CompareAnimeStore(db, index).StoreAsync([.. Enumerable.Range(1, 4).Select(CompareTestKit.Node)]);

        Assert.Equal(2, watch.Saves);
        Assert.Equal(1, index.Marked);
        // Their row by the same rules as any stored one: whole, or with the details it lacked.
        CompareTestKit.AssertUnchangedBut(theirs!, await CompareTestKit.ColumnsAsync(name, 2), withDetails ? [] : Details);

        using var read = CompareTestKit.CreateDb(name);
        var rows = await read.AnimeMetadata.AsNoTracking().ToDictionaryAsync(row => row.Id);
        Assert.Equal([1, 2, 3, 4], rows.Keys.Order());
        Assert.All([rows[1], rows[3], rows[4]], row => Assert.Equal(["Adventure"], row.Genres!));
    }

    [Fact]
    public async Task ASecondClashThrowsAndLeavesNothingForTheContextsNextSave()
    {
        var name = NewStore();
        await SeedAsync(name, CompareTestKit.ListingRow(CompareTestKit.ListingNode(1)));
        var before = CompareTestKit.Tables(name);
        var watch = new CompareTestKit.SaveWatch(save =>
        {
            if (save <= 2)
                throw CompareTestKit.KeyClash();
        });
        var index = new Index();
        using var db = CompareTestKit.CreateDb(name, watch);

        await Assert.ThrowsAsync<DbUpdateException>(() =>
            new CompareAnimeStore(db, index).StoreAsync([CompareTestKit.Node(1), CompareTestKit.Node(2)]));

        Assert.Equal(2, watch.Saves);
        Assert.Equal(0, index.Marked);
        await db.SaveChangesAsync();
        Assert.Equal(before[nameof(AnimeMetadata)], CompareTestKit.Tables(name)[nameof(AnimeMetadata)]);
    }

    [Fact]
    public async Task OnlyAClashIsTriedAgainAndNotOnceTheRequestIsGone()
    {
        async Task<int> SavesWhenTheFirstFailsAsync(Exception failure, bool requestGone)
        {
            using var request = new CancellationTokenSource();
            var watch = new CompareTestKit.SaveWatch(_ =>
            {
                if (requestGone)
                    request.Cancel();
                throw failure;
            });
            using var db = CompareTestKit.CreateDb(interceptor: watch);
            var thrown = await Assert.ThrowsAnyAsync<Exception>(() =>
                new CompareAnimeStore(db, new Index()).StoreAsync([CompareTestKit.Node(1)], request.Token));
            Assert.Same(failure, thrown);
            Assert.Empty(db.ChangeTracker.Entries());
            return watch.Saves;
        }

        Assert.Equal(2, await SavesWhenTheFirstFailsAsync(CompareTestKit.KeyClash(), requestGone: false));
        Assert.Equal(1, await SavesWhenTheFirstFailsAsync(CompareTestKit.KeyClash(), requestGone: true));
        Assert.Equal(1, await SavesWhenTheFirstFailsAsync(new InvalidOperationException("Not a clash."), requestGone: false));
    }

    // The page's own fetch stores through the same store, so it has the second try too.
    [Fact]
    public async Task TheSingleFetchAnswersWithTheRowAnotherWriterStoredFirst()
    {
        var name = NewStore();
        var watch = new CompareTestKit.SaveWatch(save =>
        {
            if (save > 1)
                return;
            using var other = CompareTestKit.CreateDb(name);
            other.AnimeMetadata.Add(FullyFetched(52991));
            other.SaveChanges();
            throw CompareTestKit.KeyClash();
        });
        using var db = CompareTestKit.CreateDb(name, watch);

        var answer = await CompareTestKit.Service(db, new CompareTestKit.FakeMal()).FetchAsync(52991);

        Assert.Equal(("Frieren", true), (answer!.EnglishTitle, answer.HasDetails)); // theirs, not this fetch's
        Assert.Equal(1, watch.Saves); // and with nothing left to store, no second save
    }

    private sealed class Index(Action? onMarked = null) : IAnimeSearchIndex
    {
        public int Marked { get; private set; }
        public Task<List<AnimeTracker.Api.Data.Repositories.AnimeTitleProjection>> GetAsync(CancellationToken ct = default) =>
            throw new InvalidOperationException("A store doesn't read the index.");

        public void Invalidate()
        {
            Marked++;
            onMarked?.Invoke();
        }
    }
}
