using System.Diagnostics;
using System.Text.Json;
using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Studios;
using AnimeTracker.Api.Tests.Data.Repositories;
using AnimeTracker.Api.Tests.Services.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace AnimeTracker.Api.Tests.Services.Studios;

// add-studio-pages task 2.6 (design.md D11; studio-links "A studio's MyAnimeList link opens the
// studio on MyAnimeList", "MyAnimeList studio ids are kept from MyAnimeList's answers"). A kept
// id is answered with no request. Otherwise one stored anime credited to the name is asked about,
// mine first and then the most recently stored, capped at five seconds; the answer rewrites that
// anime's two studio columns as a listing would, and nothing else.
public class MalStudioLinkResolverTests
{
    private static readonly DateTimeOffset Older = new(2025, 3, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Newer = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    private static AnimeTrackerDbContext CreateDb(string? name = null) =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(name ?? Guid.NewGuid().ToString())
            .Options);

    private static MalStudioLinkResolver Resolver(AnimeTrackerDbContext db, ScriptedMalStudioClient mal, FakeAnimeSearchIndex? searchIndex = null) =>
        new(db, mal, searchIndex ?? new FakeAnimeSearchIndex(), NullLogger<MalStudioLinkResolver>.Instance);

    private static async Task SeedAsync(
        AnimeTrackerDbContext db, int id, List<string>? studios, List<int>? ids = null, DateTimeOffset? storedAt = null, bool inList = false)
    {
        var anime = new AnimeMetadata { Id = id, Title = $"Anime {id}", Studios = studios, MalStudioIds = ids, LastScoreSyncedAt = storedAt };
        db.AnimeMetadata.Add(anime);
        if (inList)
            db.UserAnimeEntries.Add(new UserAnimeEntry { AnimeId = id, Anime = anime, Status = WatchStatus.Completed });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private static async Task<AnimeMetadata> RowAsync(AnimeTrackerDbContext db, int id) =>
        await db.AnimeMetadata.AsNoTracking().SingleAsync(a => a.Id == id);

    // ---- a kept id ----

    [Fact]
    public async Task AKeptIdIsAnsweredWithNoRequest()
    {
        using var db = CreateDb();
        await SeedAsync(db, 1, ["MAPPA", "Tezuka Productions"], [569, 200], Newer);
        var mal = new ScriptedMalStudioClient();
        var searchIndex = new FakeAnimeSearchIndex();

        Assert.Equal(569, await Resolver(db, mal, searchIndex).ResolveAsync("MAPPA"));
        Assert.Equal(200, await Resolver(db, mal, searchIndex).ResolveAsync("Tezuka Productions"));

        Assert.Empty(mal.Calls);
        Assert.Equal(0, searchIndex.InvalidateCallCount);
    }

    [Fact]
    public async Task TheMostRecentlyStoredRowsIdIsTheOneTaken()
    {
        using var db = CreateDb();
        await SeedAsync(db, 1, ["MAPPA"], [1], Older, inList: true);
        await SeedAsync(db, 2, ["MAPPA"], [569], Newer);
        var mal = new ScriptedMalStudioClient();

        Assert.Equal(569, await Resolver(db, mal).ResolveAsync("MAPPA"));
        Assert.Empty(mal.Calls);
    }

    [Fact]
    public async Task ARowWhoseTwoListsDifferInLengthIsNotTrustedSoMyAnimeListIsAsked()
    {
        using var db = CreateDb();
        await SeedAsync(db, 1, ["MAPPA", "Tezuka Productions"], [200], Newer);
        var mal = new ScriptedMalStudioClient();
        mal.Answer(1, (569, "MAPPA"), (200, "Tezuka Productions"));

        Assert.Equal(569, await Resolver(db, mal).ResolveAsync("MAPPA"));
        Assert.Equal([1], mal.Calls);
    }

    // ---- no id kept: one read ----

    [Fact]
    public async Task WithNoIdKeptAnAnimeOfMineIsAskedAboutFirst()
    {
        using var db = CreateDb();
        await SeedAsync(db, 1, ["MAPPA"], storedAt: Newer);
        await SeedAsync(db, 2, ["MAPPA"], storedAt: Older, inList: true);
        await SeedAsync(db, 3, ["MAPPA"], storedAt: null);
        var mal = new ScriptedMalStudioClient();
        mal.Answer(2, (569, "MAPPA"));

        Assert.Equal(569, await Resolver(db, mal).ResolveAsync("MAPPA"));

        Assert.Equal([2], mal.Calls);
        var row = await RowAsync(db, 2);
        Assert.Equal(["MAPPA"], row.Studios);
        Assert.Equal([569], row.MalStudioIds);
    }

    [Fact]
    public async Task WithNoAnimeOfMineTheMostRecentlyStoredIsAskedAbout()
    {
        using var db = CreateDb();
        await SeedAsync(db, 1, ["MAPPA"], storedAt: Older);
        await SeedAsync(db, 2, ["MAPPA"], storedAt: null);
        await SeedAsync(db, 3, ["MAPPA"], storedAt: Newer);
        var mal = new ScriptedMalStudioClient();
        mal.Answer(3, (569, "MAPPA"));

        Assert.Equal(569, await Resolver(db, mal).ResolveAsync("MAPPA"));
        Assert.Equal([3], mal.Calls);
    }

    [Fact]
    public async Task TheSecondClickMakesNoRequest()
    {
        using var db = CreateDb();
        await SeedAsync(db, 1, ["MAPPA"], storedAt: Older, inList: true);
        var mal = new ScriptedMalStudioClient();
        mal.Answer(1, (569, "MAPPA"));

        Assert.Equal(569, await Resolver(db, mal).ResolveAsync("MAPPA"));
        Assert.Equal(569, await Resolver(db, mal).ResolveAsync("MAPPA"));

        Assert.Equal([1], mal.Calls);
    }

    [Fact]
    public async Task TheAnswerChangesNothingButThatAnimesTwoStudioColumns()
    {
        var name = Guid.NewGuid().ToString();
        using (var seed = CreateDb(name))
        {
            var asked = AnimeMetadataFixture.FullyPopulatedAnime(7);
            asked.Studios = ["MAPPA"];
            asked.MalStudioIds = null; // stored before ids were kept
            var other = AnimeMetadataFixture.FullyPopulatedAnime(8);
            other.Studios = ["MAPPA"];
            other.MalStudioIds = null;
            other.LastScoreSyncedAt = asked.LastScoreSyncedAt!.Value.AddDays(-30);
            seed.AnimeMetadata.AddRange(asked, other);
            await seed.SaveChangesAsync();
        }
        var before = await ColumnsAsync(name);
        var mal = new ScriptedMalStudioClient();
        mal.Answer(7, (569, "MAPPA"), (200, "Tezuka Productions"));

        using (var db = CreateDb(name))
            Assert.Equal(569, await Resolver(db, mal).ResolveAsync("MAPPA"));

        var after = await ColumnsAsync(name);
        Assert.Equal(before.Keys.Order(), after.Keys.Order());
        foreach (var (column, value) in before)
        {
            if (column is "7.Studios" or "7.MalStudioIds")
                continue;
            Assert.True(value == after[column], $"{column} was {value} and is now {after[column]}");
        }
        Assert.Equal(JsonSerializer.Serialize(new List<string> { "MAPPA", "Tezuka Productions" }), after["7.Studios"]);
        Assert.Equal(JsonSerializer.Serialize(new List<int> { 569, 200 }), after["7.MalStudioIds"]);

        using var check = CreateDb(name);
        Assert.Empty(await check.UserAnimeEntries.ToListAsync());
        Assert.Empty(await check.StudioLinks.ToListAsync());
        Assert.Empty(await check.AnimeUpdates.ToListAsync());
        Assert.Empty(await check.AnimeScoreRecords.ToListAsync());
    }

    [Fact]
    public async Task TheSearchIndexIsInvalidatedOnceTheAnswerIsStored()
    {
        using var db = CreateDb();
        await SeedAsync(db, 1, ["MAPPA"], storedAt: Older);
        var mal = new ScriptedMalStudioClient();
        mal.Answer(1, (569, "MAPPA"), (200, "Tezuka Productions"));
        var searchIndex = new FakeAnimeSearchIndex();

        await Resolver(db, mal, searchIndex).ResolveAsync("MAPPA");

        Assert.Equal(1, searchIndex.InvalidateCallCount);
    }

    // ---- nothing kept ----

    [Fact]
    public async Task ANameNoStoredAnimeCreditsMakesNoRequest()
    {
        using var db = CreateDb();
        await SeedAsync(db, 1, ["Aniplex"], [17], Newer);
        await SeedAsync(db, 2, null, storedAt: Newer);
        var mal = new ScriptedMalStudioClient();

        Assert.Null(await Resolver(db, mal).ResolveAsync("MAPPA"));
        Assert.Empty(mal.Calls);
    }

    [Fact]
    public async Task AnAnswerThatNoLongerCreditsTheNameKeepsNoIdButStoresTheAnimesStudios()
    {
        using var db = CreateDb();
        await SeedAsync(db, 1, ["Old Name"], storedAt: Newer, inList: true);
        await SeedAsync(db, 2, ["Old Name"], storedAt: Older);
        var mal = new ScriptedMalStudioClient();
        mal.Answer(1, (77, "New Name"));
        mal.Answer(2, (78, "Old Name"));

        Assert.Null(await Resolver(db, mal).ResolveAsync("Old Name"));

        var row = await RowAsync(db, 1);
        Assert.Equal(["New Name"], row.Studios);
        Assert.Equal([77], row.MalStudioIds);
        Assert.Null((await RowAsync(db, 2)).MalStudioIds);

        // The next click asks about the anime that still credits the name.
        Assert.Equal(78, await Resolver(db, mal).ResolveAsync("Old Name"));
        Assert.Equal([1, 2], mal.Calls);
    }

    [Fact]
    public async Task AFailureKeepsNothingAndTheNextClickAsksAgain()
    {
        using var db = CreateDb();
        await SeedAsync(db, 1, ["MAPPA"], storedAt: Older, inList: true);
        var mal = new ScriptedMalStudioClient { Failure = new HttpRequestException("MyAnimeList is down") };
        mal.Answer(1, (569, "MAPPA"));
        var searchIndex = new FakeAnimeSearchIndex();

        Assert.Null(await Resolver(db, mal, searchIndex).ResolveAsync("MAPPA"));
        Assert.Null((await RowAsync(db, 1)).MalStudioIds);
        Assert.Equal(0, searchIndex.InvalidateCallCount);

        mal.Failure = null;
        Assert.Equal(569, await Resolver(db, mal).ResolveAsync("MAPPA"));
        Assert.Equal([1, 1], mal.Calls);
    }

    [Fact]
    public async Task AnAnimeMyAnimeListNoLongerHasKeepsNothing()
    {
        using var db = CreateDb();
        await SeedAsync(db, 1, ["MAPPA"], storedAt: Older);
        var mal = new ScriptedMalStudioClient();
        mal.AnswerNotFound(1);

        Assert.Null(await Resolver(db, mal).ResolveAsync("MAPPA"));

        var row = await RowAsync(db, 1);
        Assert.Equal(["MAPPA"], row.Studios);
        Assert.Null(row.MalStudioIds);
    }

    [Fact]
    public async Task AnAnswerSlowerThanFiveSecondsKeepsNothingAndTheNextClickAsksAgain()
    {
        using var db = CreateDb();
        await SeedAsync(db, 1, ["MAPPA"], storedAt: Older, inList: true);
        var mal = new ScriptedMalStudioClient { BeforeAnswer = ct => Task.Delay(Timeout.Infinite, ct) }; // MyAnimeList never answers
        mal.Answer(1, (569, "MAPPA"));

        // WaitAsync only guards the test: without the cap this call would never come back.
        var clock = Stopwatch.StartNew();
        var id = await Resolver(db, mal).ResolveAsync("MAPPA").WaitAsync(TimeSpan.FromSeconds(20));
        clock.Stop();

        Assert.Null(id);
        Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(4.5), TimeSpan.FromSeconds(12));
        Assert.Null((await RowAsync(db, 1)).MalStudioIds);

        mal.BeforeAnswer = null;
        Assert.Equal(569, await Resolver(db, mal).ResolveAsync("MAPPA"));
        Assert.Equal([1, 1], mal.Calls);
    }

    [Fact]
    public async Task AnAskerWhoGoesAwayIsNotMistakenForASlowAnswer()
    {
        using var db = CreateDb();
        await SeedAsync(db, 1, ["MAPPA"], storedAt: Older, inList: true);
        using var caller = new CancellationTokenSource();
        var mal = new ScriptedMalStudioClient
        {
            BeforeAnswer = async ct =>
            {
                await caller.CancelAsync();
                await Task.Delay(Timeout.Infinite, ct);
            },
        };
        mal.Answer(1, (569, "MAPPA"));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Resolver(db, mal).ResolveAsync("MAPPA", caller.Token));

        Assert.Null((await RowAsync(db, 1)).MalStudioIds);
    }

    // Every column of every stored anime, as "<id>.<column>" → JSON, read through a fresh context.
    private static async Task<Dictionary<string, string>> ColumnsAsync(string name)
    {
        using var db = CreateDb(name);
        var rows = await db.AnimeMetadata.AsNoTracking().OrderBy(a => a.Id).ToListAsync();
        return rows
            .SelectMany(row => AnimeMetadataFixture.CheckedProperties
                .Select(p => ($"{row.Id}.{p.Name}", JsonSerializer.Serialize(p.GetValue(row)))))
            .ToDictionary(x => x.Item1, x => x.Item2);
    }
}
