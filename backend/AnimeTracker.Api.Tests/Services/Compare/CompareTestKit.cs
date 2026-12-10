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
using Microsoft.Extensions.Logging.Abstractions;

namespace AnimeTracker.Api.Tests.Services.Compare;

/// <summary>What the compare service tests stand on: an in-memory store, the service over it
/// with the real aired-episodes read, a stored anime, and a MyAnimeList answer.</summary>
internal static class CompareTestKit
{
    /// <summary>A shared name gives two contexts one store, as two requests each get their
    /// own context over one database.</summary>
    public static AnimeTrackerDbContext CreateDb(string? name = null) =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(name ?? Guid.NewGuid().ToString())
            .Options);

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
            searchIndex ?? new FakeAnimeSearchIndex(),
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
    /// genres, synopsis, background, duration, source, relations). The lean read never asks
    /// for those, so a lean store must keep none of them even when they come back.</summary>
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

    /// <summary>The lookup never calls MyAnimeList; a call here fails the test.</summary>
    private sealed class NoCallsMal : IMalCompareClient
    {
        public Task<MalAnimeNode?> GetLeanAnimeAsync(int animeId, CancellationToken ct = default) =>
            throw new InvalidOperationException($"Unexpected MyAnimeList call for anime {animeId}.");
    }
}
