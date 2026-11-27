using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Infrastructure;
using AnimeTracker.Api.Services.Metadata;
using AnimeTracker.Api.Services.Ranking;
using AnimeTracker.Api.Services.Relations;
using AnimeTracker.Api.Services.Series;
using AnimeTracker.Api.Tests.Services.AnimeThemes;
using AnimeTracker.Api.Tests.Services.IdMapping;
using AnimeTracker.Api.Tests.Services.ScoreHistory;
using AnimeTracker.Api.Tests.Services.Tmdb;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using SeriesEntity = AnimeTracker.Api.Models.Series;

namespace AnimeTracker.Api.Tests.Services.Series;

// A side story with its own run of seasons is its own series
// (fix-series-links-followed-breaks-and-settings-dot design.md D9, D10, tasks
// 9.1-9.2). The fixture is the Toaru family as MAL relates it: Index I-III on
// the sequel chain; Railgun, S, T and 4th Season on their own chain, each a
// `side_story` of Index; Accelerator (one season plus a special) and Item as
// side stories of Index; the Index-tan specials; the Index movie; Railgun's own
// OVAs and Motto Marutto Railgun.
public class SeriesGraphBuilderSideSeriesTests
{
    private const int Index = 4654;
    private const int Index2 = 8937;
    private const int Index3 = 36432;
    private const int Railgun = 6213;
    private const int RailgunS = 16049;
    private const int RailgunT = 38481;
    private const int Railgun4 = 61000;
    private const int Accelerator = 38480;
    private const int AcceleratorSpecial = 40000;
    private const int Item = 59000;
    private const int IndexTan = 5400;
    private const int IndexTan2 = 9800;
    private const int IndexTan3 = 37000;
    private const int IndexMovie = 15961;
    private const int RailgunOva = 8023;
    private const int RailgunSOva = 21877;
    private const int MottoMaruttoRailgun = 8771;

    private const int FullEpisode = 1440;

    private static readonly int[] IndexPart =
        [Index, Index2, Index3, Accelerator, AcceleratorSpecial, Item, IndexTan, IndexTan2, IndexTan3, IndexMovie];
    private static readonly int[] RailgunPart = [Railgun, RailgunS, RailgunT, Railgun4, RailgunOva, RailgunSOva, MottoMaruttoRailgun];

    // The re-root path opens the builder's one explicit transaction, which
    // InMemory rejects unless told to ignore it.
    private static AnimeTrackerDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);

    private static AnimeMetadata Anime(int id, string mediaType, int year, int? episodeSeconds = null, int month = 1) => new()
    {
        Id = id,
        Title = $"Anime {id}",
        MediaType = mediaType,
        AiredFrom = new DateOnly(year, month, 1),
        AverageEpisodeDurationSeconds = episodeSeconds ?? (mediaType is "tv" or "ona" ? FullEpisode : 600),
    };

    private static void Relate(AnimeMetadata from, AnimeMetadata to, string relationType) =>
        from.RelatedAnime.Add(new AnimeRelatedAnime
        {
            AnimeId = from.Id,
            RelatedAnimeId = to.Id,
            RelationType = relationType,
            Title = to.Title,
        });

    private static void Chain(params AnimeMetadata[] inOrder)
    {
        for (var i = 0; i + 1 < inOrder.Length; i++)
        {
            Relate(inOrder[i], inOrder[i + 1], "sequel");
            Relate(inOrder[i + 1], inOrder[i], "prequel");
        }
    }

    private static void SideStory(AnimeMetadata parent, AnimeMetadata side)
    {
        Relate(parent, side, "side_story");
        Relate(side, parent, "parent_story");
    }

    private static Dictionary<int, AnimeMetadata> SeedToaru(AnimeTrackerDbContext db, bool withRailgun = true)
    {
        var anime = new Dictionary<int, AnimeMetadata>
        {
            [Index] = Anime(Index, "tv", 2008),
            [Index2] = Anime(Index2, "tv", 2010),
            [Index3] = Anime(Index3, "tv", 2018),
            [Accelerator] = Anime(Accelerator, "tv", 2019),
            [AcceleratorSpecial] = Anime(AcceleratorSpecial, "special", 2020),
            [Item] = Anime(Item, "tv", 2026),
            [IndexTan] = Anime(IndexTan, "special", 2009),
            [IndexTan2] = Anime(IndexTan2, "special", 2011),
            [IndexTan3] = Anime(IndexTan3, "special", 2019),
            [IndexMovie] = Anime(IndexMovie, "movie", 2013),
        };
        Chain(anime[Index], anime[Index2], anime[Index3]);
        SideStory(anime[Index], anime[Accelerator]);
        Chain(anime[Accelerator], anime[AcceleratorSpecial]);
        SideStory(anime[Index], anime[Item]);
        SideStory(anime[Index], anime[IndexTan]);
        Chain(anime[IndexTan], anime[IndexTan2], anime[IndexTan3]);
        SideStory(anime[Index2], anime[IndexMovie]);

        if (withRailgun)
        {
            anime[Railgun] = Anime(Railgun, "tv", 2009);
            anime[RailgunS] = Anime(RailgunS, "tv", 2013);
            anime[RailgunT] = Anime(RailgunT, "tv", 2020);
            anime[Railgun4] = Anime(Railgun4, "tv", 2026);
            anime[RailgunOva] = Anime(RailgunOva, "ova", 2010);
            anime[RailgunSOva] = Anime(RailgunSOva, "ova", 2014);
            anime[MottoMaruttoRailgun] = Anime(MottoMaruttoRailgun, "special", 2010);
            Chain(anime[Railgun], anime[RailgunS], anime[RailgunT], anime[Railgun4]);
            foreach (var season in new[] { Railgun, RailgunS, RailgunT, Railgun4 })
                SideStory(anime[Index], anime[season]);
            SideStory(anime[Railgun], anime[RailgunOva]);
            SideStory(anime[RailgunS], anime[RailgunSOva]);
            Relate(anime[Railgun], anime[MottoMaruttoRailgun], "spin_off");
        }

        db.AnimeMetadata.AddRange(anime.Values);
        return anime;
    }

    private static SeriesGraphBuilder CreateBuilder(AnimeTrackerDbContext db) =>
        new(db, new NotFoundRefreshService(), new RelationResolver(db), NullLogger<SeriesGraphBuilder>.Instance);

    private static async Task<SeriesEntity> BuildAsync(AnimeTrackerDbContext db, int seedAnimeId)
    {
        var series = await CreateBuilder(db).BuildAsync(seedAnimeId, fetchBudget: 0, probeBudget: 0, expandLeanMembers: false);
        Assert.NotNull(series);
        return series!;
    }

    private static Task<Dictionary<int, SeriesMember>> MembersOfAsync(AnimeTrackerDbContext db, int seriesId) =>
        db.SeriesMembers.AsNoTracking().Where(m => m.SeriesId == seriesId).ToDictionaryAsync(m => m.AnimeId);

    private static List<int> MainLineInOrder(Dictionary<int, SeriesMember> members) =>
        members.Values.Where(m => m.IsMainLine).OrderBy(m => m.Order).Select(m => m.AnimeId).ToList();

    private static SeriesMember Member(int seriesId, int animeId, bool isMainLine, int order) => new()
    {
        SeriesId = seriesId,
        AnimeId = animeId,
        IsMainLine = isMainLine,
        Order = order,
        IsPrimary = true,
        MembershipKind = nameof(MembershipKind.Core),
    };

    // --- 9.1: the partition, the seed's part, the links ---

    [Fact]
    public async Task ABuildFromIndexStoresIndexWithOneRailgunLink()
    {
        using var db = CreateDb();
        SeedToaru(db);
        await db.SaveChangesAsync();

        var series = await BuildAsync(db, Index);
        var members = await MembersOfAsync(db, series.Id);

        Assert.Equal(Index, series.Id);
        Assert.Equal([Index, Index2, Index3], MainLineInOrder(members));
        Assert.Equal(IndexPart.Append(Railgun).Order(), members.Keys.Order());

        var link = members[Railgun];
        Assert.False(link.IsMainLine);
        Assert.False(link.IsPrimary);
        Assert.Equal(nameof(MembershipKind.NeighbourTelling), link.MembershipKind);
        Assert.Equal(nameof(RelationGroup.SideStory), link.RelationGroup);
        Assert.Equal(1, members.Values.Count(m => m.MembershipKind == nameof(MembershipKind.NeighbourTelling)));

        // Accelerator (one season plus a special), Item and the Index-tan
        // specials stay with Index, as story members.
        foreach (var animeId in new[] { Accelerator, AcceleratorSpecial, Item, IndexTan, IndexTan2, IndexTan3, IndexMovie })
        {
            Assert.Equal(nameof(MembershipKind.Core), members[animeId].MembershipKind);
            Assert.False(members[animeId].IsMainLine);
        }
    }

    [Fact]
    public async Task ABuildFromRailgunSStoresRailgunWithItsOwnMainLineAndAnIndexLink()
    {
        using var db = CreateDb();
        SeedToaru(db);
        await db.SaveChangesAsync();

        var series = await BuildAsync(db, RailgunS);
        var members = await MembersOfAsync(db, series.Id);

        Assert.Equal(Railgun, series.Id);
        Assert.Equal([Railgun, RailgunS, RailgunT, Railgun4], MainLineInOrder(members));
        Assert.Equal(RailgunPart.Append(Index).Order(), members.Keys.Order());
        foreach (var extra in new[] { RailgunOva, RailgunSOva, MottoMaruttoRailgun })
            Assert.False(members[extra].IsMainLine);

        var link = members[Index];
        Assert.False(link.IsPrimary);
        Assert.Equal(nameof(MembershipKind.NeighbourTelling), link.MembershipKind);
        Assert.Equal(nameof(RelationGroup.ParentStory), link.RelationGroup);

        // A build stores only the seed's part: Index isn't stored by it.
        Assert.False(await db.Series.AnyAsync(s => s.Id == Index));
    }

    [Fact]
    public async Task BothBuildsLeaveEveryAnimeWithOnePrimarySeries()
    {
        using var db = CreateDb();
        SeedToaru(db);
        await db.SaveChangesAsync();

        await BuildAsync(db, Index);
        await BuildAsync(db, RailgunS);

        foreach (var animeId in IndexPart.Concat(RailgunPart))
        {
            var primary = Assert.Single(await db.SeriesMembers.AsNoTracking().Where(m => m.AnimeId == animeId && m.IsPrimary).ToListAsync());
            Assert.Equal(RailgunPart.Contains(animeId) ? Railgun : Index, primary.SeriesId);
        }

        Assert.Equal(Railgun, await CreateService(db).FindSeriesIdAsync(RailgunS));
        Assert.Equal(Railgun, await CreateService(db).FindSeriesIdAsync(Railgun));
        Assert.Equal(Index, await CreateService(db).FindSeriesIdAsync(Index));
    }

    [Fact]
    public async Task ATieGoesToTheMainLine()
    {
        using var db = CreateDb();
        var anime = SeedToaru(db);
        var tieOva = Anime(70000, "ova", 2015);
        Relate(tieOva, anime[Index2], "parent_story");
        Relate(anime[Railgun], tieOva, "side_story");
        db.AnimeMetadata.Add(tieOva);
        await db.SaveChangesAsync();

        var index = await MembersOfAsync(db, (await BuildAsync(db, Index)).Id);
        var railgun = await MembersOfAsync(db, (await BuildAsync(db, RailgunS)).Id);

        Assert.Contains(tieOva.Id, index.Keys);
        Assert.DoesNotContain(tieOva.Id, railgun.Keys);
    }

    [Fact]
    public async Task AChainOfShortOnasStaysAsExtras()
    {
        using var db = CreateDb();
        var overlord = Anime(1, "tv", 2015);
        var overlord2 = Anime(2, "tv", 2018);
        var pleiades2 = Anime(3, "ona", 2018, episodeSeconds: 120);
        var pleiades3 = Anime(4, "ona", 2019, episodeSeconds: 90);
        var pleiades4 = Anime(5, "ona", 2022, episodeSeconds: 120);
        Chain(overlord, overlord2);
        Chain(pleiades2, pleiades3, pleiades4);
        SideStory(overlord, pleiades2);
        db.AnimeMetadata.AddRange(overlord, overlord2, pleiades2, pleiades3, pleiades4);
        await db.SaveChangesAsync();

        var members = await MembersOfAsync(db, (await BuildAsync(db, 4)).Id);

        Assert.Equal([1, 2, 3, 4, 5], members.Keys.Order());
        Assert.Equal([1, 2], MainLineInOrder(members));
        Assert.All(members.Values, m => Assert.Equal(nameof(MembershipKind.Core), m.MembershipKind));
    }

    [Fact]
    public async Task TwoSideChainsInOneComponentEachGetTheirOwnSeries()
    {
        using var db = CreateDb();
        var a1 = Anime(1, "tv", 2000);
        var a2 = Anime(2, "tv", 2002);
        var b1 = Anime(10, "tv", 2004);
        var b2 = Anime(11, "tv", 2005);
        var c1 = Anime(20, "ona", 2006);
        var c2 = Anime(21, "ona", 2007);
        Chain(a1, a2);
        Chain(b1, b2);
        Chain(c1, c2);
        SideStory(a1, b1);
        SideStory(a2, c1);
        db.AnimeMetadata.AddRange(a1, a2, b1, b2, c1, c2);
        await db.SaveChangesAsync();

        var parent = await MembersOfAsync(db, (await BuildAsync(db, 2)).Id);
        var sideB = await MembersOfAsync(db, (await BuildAsync(db, 11)).Id);
        var sideC = await MembersOfAsync(db, (await BuildAsync(db, 20)).Id);

        Assert.Equal([1, 2, 10, 20], parent.Keys.Order());
        Assert.Equal([1, 2], MainLineInOrder(parent));
        Assert.All(new[] { parent[10], parent[20] }, link => Assert.Equal(nameof(MembershipKind.NeighbourTelling), link.MembershipKind));
        Assert.Equal([1, 10, 11], sideB.Keys.Order());
        Assert.Equal([10, 11], MainLineInOrder(sideB));
        Assert.Equal([1, 20, 21], sideC.Keys.Order());
        Assert.Equal([20, 21], MainLineInOrder(sideC));
        Assert.Equal([1, 10, 20], await db.Series.Select(s => s.Id).OrderBy(id => id).ToListAsync());
    }

    [Fact]
    public async Task AComponentWithNoSideChainIsStoredAsOneSeriesAsBefore()
    {
        using var db = CreateDb();
        SeedToaru(db, withRailgun: false);
        await db.SaveChangesAsync();

        var series = await BuildAsync(db, Item);
        var members = await MembersOfAsync(db, series.Id);

        Assert.Equal(Index, series.Id);
        Assert.Equal(IndexPart.Order(), members.Keys.Order());
        Assert.Equal([Index, Index2, Index3], MainLineInOrder(members));
        Assert.All(members.Values, m =>
        {
            Assert.Equal(nameof(MembershipKind.Core), m.MembershipKind);
            Assert.True(m.IsPrimary);
        });
        Assert.Equal(nameof(RelationGroup.SideStory), members[Accelerator].RelationGroup);
        Assert.Equal(nameof(RelationGroup.SideStory), members[AcceleratorSpecial].RelationGroup); // inherited from Accelerator
        Assert.Equal(nameof(RelationGroup.SideStory), members[IndexMovie].RelationGroup);
    }

    // --- 9.2: a stored series rooted outside the stored part is a donor ---

    // Index was stored under the old rules, holding Railgun's seasons as story
    // extras, with a chosen title and picture. The Railgun build doesn't match
    // it, re-root it or delete it: Index keeps its id and choices, gives up only
    // the Railgun rows, and re-derives on its next read.
    [Fact]
    public async Task DividingOffRailgunKeepsTheStoredIndexSeries()
    {
        using var db = CreateDb();
        SeedToaru(db);
        db.Series.Add(new SeriesEntity
        {
            Id = Index, BuiltAt = DateTimeOffset.UtcNow.AddDays(-1),
            SelectedTitle = "A Certain Magical Index", SelectedPictureUrl = "https://example.test/index.jpg",
        });
        var order = 0;
        foreach (var animeId in IndexPart.Concat(RailgunPart))
            db.SeriesMembers.Add(Member(Index, animeId, isMainLine: animeId is Index or Index2 or Index3, order++));
        await db.SaveChangesAsync();

        var railgun = await BuildAsync(db, RailgunS);

        Assert.Equal(Railgun, railgun.Id);
        Assert.Null(railgun.SelectedTitle);
        Assert.Null(railgun.SelectedPictureUrl);
        Assert.Equal(RailgunPart.Append(Index).Order(), (await MembersOfAsync(db, Railgun)).Keys.Order());

        var index = await db.Series.AsNoTracking().SingleAsync(s => s.Id == Index);
        Assert.Equal("A Certain Magical Index", index.SelectedTitle);
        Assert.Equal("https://example.test/index.jpg", index.SelectedPictureUrl);
        Assert.Equal(DateTimeOffset.MinValue, index.BuiltAt);
        Assert.Equal(IndexPart.Order(), (await MembersOfAsync(db, Index)).Keys.Order());

        // The next read of Index re-derives it, with the link to Railgun.
        await CreateService(db).GetSeriesAsync(Index);

        var rebuilt = await db.Series.AsNoTracking().SingleAsync(s => s.Id == Index);
        Assert.True(rebuilt.BuiltAt > DateTimeOffset.UtcNow.AddMinutes(-1));
        Assert.Equal("A Certain Magical Index", rebuilt.SelectedTitle);
        var rebuiltMembers = await MembersOfAsync(db, Index);
        Assert.Equal(IndexPart.Append(Railgun).Order(), rebuiltMembers.Keys.Order());
        Assert.Equal(nameof(MembershipKind.NeighbourTelling), rebuiltMembers[Railgun].MembershipKind);
    }

    // The same through the re-root path: an older Railgun fragment rooted at
    // Railgun S is matched and re-rooted onto Railgun, while Index, still
    // holding Railgun itself, is a donor.
    [Fact]
    public async Task ADonorIsDetachedOnTheReRootPathToo()
    {
        using var db = CreateDb();
        SeedToaru(db);
        db.Series.Add(new SeriesEntity { Id = RailgunS, BuiltAt = DateTimeOffset.UtcNow.AddDays(-1), SelectedTitle = "Railgun" });
        db.SeriesMembers.AddRange(
            Member(RailgunS, RailgunS, isMainLine: true, 0),
            Member(RailgunS, RailgunT, isMainLine: true, 1),
            Member(RailgunS, Railgun4, isMainLine: true, 2));
        db.Series.Add(new SeriesEntity { Id = Index, BuiltAt = DateTimeOffset.UtcNow.AddDays(-1), SelectedTitle = "Index" });
        var order = 0;
        foreach (var animeId in IndexPart.Append(Railgun))
            db.SeriesMembers.Add(Member(Index, animeId, isMainLine: animeId is Index or Index2 or Index3, order++));
        await db.SaveChangesAsync();

        var railgun = await BuildAsync(db, RailgunS);

        Assert.Equal(Railgun, railgun.Id);
        Assert.Equal("Railgun", railgun.SelectedTitle);
        Assert.False(await db.Series.AnyAsync(s => s.Id == RailgunS));
        var index = await db.Series.AsNoTracking().SingleAsync(s => s.Id == Index);
        Assert.Equal("Index", index.SelectedTitle);
        Assert.Equal(DateTimeOffset.MinValue, index.BuiltAt);
        Assert.Equal(IndexPart.Order(), (await MembersOfAsync(db, Index)).Keys.Order());
    }

    // Monogatari was stored holding Nisekoi through the crossover PV. The
    // Nisekoi build stores Nisekoi on its own and leaves Monogatari its id and
    // title, minus the Nisekoi rows.
    [Fact]
    public async Task UnfusingACrossoverKeepsTheStoredMonogatariSeries()
    {
        using var db = CreateDb();
        var bake = Anime(5081, "tv", 2009);
        var nise = Anime(11597, "tv", 2012);
        var nisekoi = Anime(18897, "tv", 2014);
        var nisekoi2 = Anime(27787, "tv", 2015);
        var pv = Anime(30514, "pv", 2014);
        Chain(bake, nise);
        Chain(nisekoi, nisekoi2);
        Relate(pv, bake, "other");
        Relate(pv, nisekoi, "other");
        Relate(bake, pv, "other");
        Relate(nisekoi, pv, "other");
        db.AnimeMetadata.AddRange(bake, nise, nisekoi, nisekoi2, pv);
        db.Series.Add(new SeriesEntity { Id = 5081, BuiltAt = DateTimeOffset.UtcNow.AddDays(-1), SelectedTitle = "Monogatari Series" });
        var order = 0;
        foreach (var animeId in new[] { 5081, 11597, 18897, 27787, 30514 })
            db.SeriesMembers.Add(Member(5081, animeId, isMainLine: animeId is 5081 or 11597, order++));
        await db.SaveChangesAsync();

        var nisekoiSeries = await BuildAsync(db, 18897);

        Assert.Equal(18897, nisekoiSeries.Id);
        Assert.Equal([18897, 27787], (await MembersOfAsync(db, 18897)).Keys.Order());
        var monogatari = await db.Series.AsNoTracking().SingleAsync(s => s.Id == 5081);
        Assert.Equal("Monogatari Series", monogatari.SelectedTitle);
        Assert.Equal(DateTimeOffset.MinValue, monogatari.BuiltAt);
        Assert.Equal([5081, 11597, 30514], (await MembersOfAsync(db, 5081)).Keys.Order());
    }

    // A donor whose every story row this build takes is an empty shell, and
    // goes.
    [Fact]
    public async Task ADonorLeftWithNoStoryMemberIsDeleted()
    {
        using var db = CreateDb();
        SeedToaru(db);
        // A malformed leftover: rooted at an id no longer in any series,
        // holding only Railgun rows as story members.
        db.Series.Add(new SeriesEntity { Id = 99999, BuiltAt = DateTimeOffset.UtcNow.AddDays(-1), SelectedTitle = "Leftover" });
        db.SeriesMembers.AddRange(Member(99999, RailgunT, isMainLine: true, 0), Member(99999, Railgun4, isMainLine: true, 1));
        await db.SaveChangesAsync();

        await BuildAsync(db, RailgunS);

        Assert.False(await db.Series.AnyAsync(s => s.Id == 99999));
        Assert.False(await db.SeriesMembers.AnyAsync(m => m.SeriesId == 99999));
    }

    private static SeriesService CreateService(AnimeTrackerDbContext db) =>
        new(
            db,
            CreateBuilder(db),
            new RefreshGate(),
            new FakeEpisodeScheduleService(),
            new NoOpAnimeRankingService(),
            TmdbTestData.ArtworkService(db, new FakeTmdbClient(), apiKey: ""),
            TestIdMappings.Resolver(db),
            ScoreHistoryServiceTestKit.Create(db),
            AnimeThemesReadsTestKit.Create(db),
            SeriesRankServiceTestKit.Create(db));

    private sealed class NotFoundRefreshService : IMetadataRefreshService
    {
        public Task RefreshStaleBatchAsync(int batchSize, int? skipAnimeId, MalCallTally tally, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task RefreshOneAsync(int animeId, CancellationToken ct = default) =>
            throw new AnimeMetadataNotFoundException(animeId);
    }

    private sealed class FakeEpisodeScheduleService : IEpisodeScheduleService
    {
        public Task<ResolvedEpisode?> ResolveOnLocalDateAsync(AnimeMetadata anime, DateOnly localDate, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<DateTimeOffset?> NextAiringInstantAsync(AnimeMetadata anime, DateTimeOffset afterUtc, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int?> EpisodesAiredAsOfAsync(AnimeMetadata anime, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<Dictionary<int, int>> EpisodesAiredAsOfAsync(IReadOnlyCollection<AnimeMetadata> anime, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<Dictionary<int, int>> EpisodesAiredAsOfAsync(IReadOnlyCollection<int> animeIds, DateTimeOffset nowUtc, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private sealed class NoOpAnimeRankingService : IAnimeRankingService
    {
        public Task<AnimeRankingSnapshot> GetSnapshotAsync(CancellationToken ct = default) =>
            Task.FromResult(AnimeRankingSnapshot.Build([], []));
        public Task<List<AnimeRankingScoreCountDto>> GetScoreCountsAsync(string mediaTypeScope, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<AnimeRankingTierDto?> GetTierAsync(int score, string mediaTypeScope, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task ApplyTierOrderAsync(List<AnimeRankingTierOrderRequest> tiers, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task MoveAdjacentAsync(int promotedAnimeId, int demotedAnimeId, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task PlaceLastInTierAsync(int animeId, int score, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }
}
