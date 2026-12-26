using System.Text.Json;
using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Airing;
using AnimeTracker.Api.Services.Compare;
using AnimeTracker.Api.Services.Infrastructure;
using AnimeTracker.Api.Services.Mal;
using AnimeTracker.Api.Services.Mal.Dto;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Search;
using AnimeTracker.Api.Tests.Services.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace AnimeTracker.Api.Tests.Services.Compare;

/// <summary>What the compare service tests stand on: an in-memory store, the service over it
/// with the real aired-episodes read, a stored anime, and a MyAnimeList answer.</summary>
internal static class CompareTestKit
{
    /// <summary>A shared name gives two contexts one store, as two requests each get their
    /// own context over one database.</summary>
    public static AnimeTrackerDbContext CreateDb(string? name = null, SaveChangesInterceptor? interceptor = null)
    {
        var options = new DbContextOptionsBuilder<AnimeTrackerDbContext>().UseInMemoryDatabase(name ?? Guid.NewGuid().ToString());
        if (interceptor is not null)
            options.AddInterceptors(interceptor);
        return new AnimeTrackerDbContext(options.Options);
    }

    public static CompareAnimeService Service(
        AnimeTrackerDbContext db,
        IMalCompareClient? mal = null,
        RefreshGate? gate = null,
        IAnimeSearchIndex? searchIndex = null) =>
        new(
            db,
            new EpisodeScheduleService(new EpisodeAiringRepository(db), new BroadcastLocalTimeConverter()),
            mal ?? new NoCallsMal(),
            gate ?? new RefreshGate(),
            new CompareAnimeStore(db, searchIndex ?? new FakeAnimeSearchIndex()),
            NullLogger<CompareAnimeService>.Instance);

    /// <summary>A stored anime as a season listing leaves it: never fully fetched.</summary>
    public static AnimeMetadata Stored(int id, string? rating = "pg_13", string? english = null)
    {
        var anime = new AnimeMetadata
        {
            Id = id,
            Title = $"Title {id}",
            EnglishTitle = english,
            MalPictureUrl = $"https://cdn.myanimelist.net/images/anime/{id}.jpg",
            MediaType = "tv",
            Rating = rating,
        };
        anime.ResolvePictureUrl();
        return anime;
    }

    /// <summary>MyAnimeList's answer for one anime, with every field a season listing asks for
    /// and, as well, the full-detail fields (airing status and end date, studios, broadcast,
    /// genres, synopsis, background, duration, source, relations). The compare read asks only
    /// for the listing's fields plus genres and duration, so a store must keep none of the
    /// others even when they come back.</summary>
    public static MalAnimeNode Node(int id) => new()
    {
        Id = id,
        Title = "Sousou no Frieren",
        AlternativeTitles = new MalAlternativeTitles { En = "Frieren: Beyond Journey's End" },
        MainPicture = new MalMainPicture
        {
            Medium = "https://cdn.myanimelist.net/images/anime/1015/138006.jpg",
            Large = "https://cdn.myanimelist.net/images/anime/1015/138006l.jpg",
        },
        Mean = 9.3,
        MediaType = "tv",
        Status = "finished_airing",
        NumEpisodes = 28,
        StartDate = "2023-09-29",
        EndDate = "2024-03-22",
        Studios = [new MalStudio { Id = 11, Name = "Madhouse" }],
        Broadcast = new MalBroadcast { DayOfTheWeek = "friday", StartTime = "23:00" },
        Popularity = 150,
        Rank = 1,
        StartSeason = new MalStartSeason { Year = 2023, Season = "fall" },
        Rating = "pg_13",
        Genres = [new MalGenre { Id = 2, Name = "Adventure" }],
        Synopsis = "An elf mage outlives her party.",
        Background = "Adapted from the manga.",
        AverageEpisodeDuration = 1440,
        Source = "manga",
        RelatedAnime =
        [
            new MalRelatedAnimeEdge { Node = new MalAnimeNode { Id = 59978, Title = "Sousou no Frieren 2nd Season" }, RelationType = "sequel" },
        ],
    };

    /// <summary>A season listing's answer for the same anime, read while it was airing: every
    /// lean field differs from <see cref="Node"/>'s (English title, picture, score, episode
    /// count, popularity, rank, rating, premiere date), so a write of the lean fields over a
    /// stored row would show.</summary>
    public static MalAnimeNode ListingNode(int id) => new()
    {
        Id = id,
        Title = "Sousou no Frieren",
        AlternativeTitles = new MalAlternativeTitles { En = "Frieren" },
        MainPicture = new MalMainPicture
        {
            Medium = "https://cdn.myanimelist.net/images/anime/1015/100000.jpg",
            Large = "https://cdn.myanimelist.net/images/anime/1015/100000l.jpg",
        },
        Mean = 9.1,
        MediaType = "tv",
        NumEpisodes = 0,
        StartDate = "2023-09-28",
        Popularity = 300,
        Rank = 5,
        StartSeason = new MalStartSeason { Year = 2023, Season = "fall" },
        Rating = "pg",
    };

    /// <summary>The row a season listing stores for <paramref name="node"/> when it hasn't seen
    /// the anime (the season ingest's created branch): the lean fields and the premiere date.
    /// No genres, studios or episode length, and never fully fetched.</summary>
    public static AnimeMetadata ListingRow(MalAnimeNode node)
    {
        var row = node.ToLeanAnimeMetadata(DateTimeOffset.UtcNow.AddDays(-30));
        row.AiredFrom = MalMappingExtensions.ParseMalDate(node.StartDate);
        return row;
    }

    /// <summary>Every column of the stored anime, read through a fresh context, each written
    /// as JSON, so two reads can be compared column by column.</summary>
    public static async Task<Dictionary<string, string>> ColumnsAsync(string name, int animeId)
    {
        using var db = CreateDb(name);
        var row = await db.AnimeMetadata.AsNoTracking().SingleAsync(a => a.Id == animeId);
        return typeof(AnimeMetadata).GetProperties()
            .Where(p => p.Name is not (nameof(AnimeMetadata.RelatedAnime) or nameof(AnimeMetadata.UserEntry)))
            .ToDictionary(p => p.Name, p => JsonSerializer.Serialize(p.GetValue(row)));
    }

    /// <summary>Every row of every table, by entity name, each written as its columns and their
    /// values. For what a write changed anywhere, and what it left out.</summary>
    public static Dictionary<string, List<string>> Tables(string name)
    {
        using var db = CreateDb(name);
        var set = typeof(DbContext).GetMethod(nameof(DbContext.Set), Type.EmptyTypes)!;
        return db.Model.GetEntityTypes().ToDictionary(
            type => type.ClrType.Name,
            type => ((IEnumerable<object>)set.MakeGenericMethod(type.ClrType).Invoke(db, null)!).ToList()
                .Select(row => string.Join("; ", type.GetProperties()
                    .Select(p => $"{p.Name}={JsonSerializer.Serialize(db.Entry(row).Property(p.Name).CurrentValue)}")))
                .Order(StringComparer.Ordinal).ToList());
    }

    /// <summary>Counts the saves of a context and runs <paramref name="onSave"/> with the count
    /// before each: what another writer does in that moment, or how the save fails.</summary>
    internal sealed class SaveWatch(Action<int>? onSave = null) : SaveChangesInterceptor
    {
        public int Saves { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Saves++;
            onSave?.Invoke(Saves);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result) =>
            throw new InvalidOperationException("Every save here is asynchronous.");
    }

    /// <summary>What Postgres raises when another writer stored a row of the same key first. The
    /// in-memory store raises another exception for it.</summary>
    public static DbUpdateException KeyClash() =>
        new("duplicate key value violates unique constraint \"PK_AnimeMetadata\"");

    /// <summary>Every column but <paramref name="changed"/> holds what it held before.</summary>
    public static void AssertUnchangedBut(
        IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> after, params string[] changed)
    {
        Assert.Equal(before.Keys.Order(), after.Keys.Order());
        foreach (var (column, value) in before)
        {
            if (changed.Contains(column))
                continue;
            Assert.True(value == after[column], $"{column} was {value} and is now {after[column]}");
        }
    }

    /// <summary>The lookup never calls MyAnimeList; a call here fails the test.</summary>
    private sealed class NoCallsMal : IMalCompareClient
    {
        public Task<MalAnimeNode?> GetCompareAnimeAsync(int animeId, CancellationToken ct = default) =>
            throw new InvalidOperationException($"Unexpected MyAnimeList call for anime {animeId}.");
    }

    /// <summary>Stands in for MyAnimeList's compare read: records each call, can hold a call
    /// open or fail it, and otherwise answers with <see cref="Node"/>.</summary>
    internal sealed class FakeMal(Func<int, MalAnimeNode?>? answer = null) : IMalCompareClient
    {
        private readonly object _callsLock = new();
        private readonly List<int> _calls = [];

        public List<int> Calls
        {
            get { lock (_callsLock) return [.. _calls]; }
        }

        public Exception? Failure { get; set; }
        public Func<CancellationToken, Task>? OnFetch { get; init; }

        public async Task<MalAnimeNode?> GetCompareAnimeAsync(int animeId, CancellationToken ct = default)
        {
            lock (_callsLock) _calls.Add(animeId);
            if (OnFetch is not null)
                await OnFetch(ct);
            if (Failure is not null)
                throw Failure;
            return (answer ?? Node)(animeId);
        }
    }
}
