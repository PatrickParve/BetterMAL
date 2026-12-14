using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace AnimeTracker.Api.Tests.Services.Recap;

/// <summary>A small, fixed list and activity log for tests that read a whole period
/// through the real repositories (add-year-wrapped tasks.md 1.2 and 2.7). Every date
/// is a fixed calendar date, never one relative to today, so what a period holds never
/// changes between runs. It covers what a recap and a Wrapped read: completions inside
/// and outside each year, logged progress without a completion, a rewatch started in
/// the log (with the reset saved alongside it), a lowering undone the same day, a
/// removal, the two sides of 20 December in the app's time zone, films, a dropped and
/// a scored Plan to watch entry, a hand-ordered tie at 10, enough scored pairs for hot
/// takes, genres, studios and a hidden gem.</summary>
internal static class RecapWorld
{
    public static AnimeTrackerDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    public static async Task SeedAsync(AnimeTrackerDbContext db)
    {
        Add(db, Anime(1, "Sousou no Frieren", "Frieren", "tv", 28, 1440, 9.3, new DateOnly(2023, 9, 29),
                ["Adventure", "Drama", "Fantasy", "Shounen"], ["Madhouse"], 150),
            Entry(1, WatchStatus.Completed, 10, 28, new DateOnly(2024, 3, 22)));
        Add(db, Anime(2, "Monster", null, "tv", 74, 1440, 8.9, new DateOnly(2004, 4, 7),
                ["Drama", "Mystery", "Seinen"], ["Madhouse"], 120),
            Entry(2, WatchStatus.Rewatching, 10, 20, new DateOnly(2019, 6, 1), rewatchCount: 1));
        Add(db, Anime(3, "Kaguya-sama wa Kokurasetai", "Kaguya-sama: Love Is War", "tv", 12, 1440, 8.4, new DateOnly(2025, 1, 10),
                ["Comedy", "Romance", "Seinen"], ["A-1 Pictures"], 900),
            Entry(3, WatchStatus.Completed, 9, 12, new DateOnly(2025, 3, 28)));
        Add(db, Anime(4, "Dungeon Meshi", "Delicious in Dungeon", "tv", 24, 1440, 8.5, new DateOnly(2025, 4, 5),
                ["Adventure", "Comedy", "Fantasy"], ["Trigger"], 400),
            Entry(4, WatchStatus.Completed, 9, 24, new DateOnly(2025, 6, 20)));
        Add(db, Anime(5, "Isekai Quartet", null, "tv", 12, 840, 7.0, new DateOnly(2025, 7, 9),
                ["Comedy", "Isekai"], ["Studio Puyukai"], 2500),
            Entry(5, WatchStatus.Completed, 7, 12, new DateOnly(2025, 9, 25)));
        Add(db, Anime(6, "Koe no Katachi", "A Silent Voice", "movie", 1, 7800, 8.9, new DateOnly(2016, 9, 17),
                ["Drama", "Romance", "Shounen"], ["Kyoto Animation"], 30),
            Entry(6, WatchStatus.Completed, 9, 1, new DateOnly(2025, 2, 14)));
        Add(db, Anime(7, "Kimi no Na wa.", "Your Name.", "movie", 1, 6400, 8.8, new DateOnly(2016, 8, 26),
                ["Drama", "Romance", "Supernatural"], ["CoMix Wave Films"], 10),
            Entry(7, WatchStatus.Completed, 8, 1, new DateOnly(2023, 12, 24)));
        Add(db, Anime(8, "Chainsaw Man", null, "tv", 12, 1440, 8.5, new DateOnly(2022, 10, 12),
                ["Action", "Fantasy", "Shounen"], ["MAPPA"], 60),
            Entry(8, WatchStatus.Completed, 8, 12, new DateOnly(2023, 1, 2)));
        Add(db, Anime(9, "Mushoku Tensei II", "Mushoku Tensei: Jobless Reincarnation Season 2", "tv", 23, 1440, 8.4, new DateOnly(2025, 7, 2),
                ["Drama", "Fantasy", "Isekai"], ["Studio Bind"], 700),
            Entry(9, WatchStatus.Watching, 9, 10, null));
        Add(db, Anime(10, "Obscure OVA", null, "ova", 2, 1800, 6.9, new DateOnly(2025, 10, 5),
                ["Action", "Drama"], ["Studio Gem"], 6000),
            Entry(10, WatchStatus.Completed, 8, 2, new DateOnly(2025, 12, 22)));
        Add(db, Anime(11, "Dropped Show", null, "tv", 24, 1440, 7.9, new DateOnly(2025, 1, 8),
                ["Action"], ["MAPPA"], 1500),
            Entry(11, WatchStatus.Dropped, 3, 5, new DateOnly(2025, 2, 10)));
        Add(db, Anime(12, "Watching Now", null, "tv", null, null, 7.6, new DateOnly(2025, 10, 3),
                ["Action", "Comedy"], ["MAPPA"], 800, airingStatus: "currently_airing"),
            Entry(12, WatchStatus.Watching, null, 6, null));
        Add(db, Anime(13, "Plan To Watch Scored", null, "tv", 12, 1440, 8.0, new DateOnly(2025, 4, 1),
                ["Romance"], ["Shaft"], 300),
            Entry(13, WatchStatus.PlanToWatch, 8, 0, null));
        Add(db, Anime(14, "Overrated Hit", null, "tv", 12, 1440, 8.8, new DateOnly(2024, 10, 2),
                ["Action", "Romance"], ["MAPPA"], 50),
            Entry(14, WatchStatus.Completed, 4, 12, new DateOnly(2025, 5, 5)));
        Add(db, Anime(15, "Underrated Gem", null, "tv", 12, 1440, 6.2, new DateOnly(2025, 1, 4),
                ["Drama", "Fantasy"], ["Studio Gem"], 4000),
            Entry(15, WatchStatus.Completed, 10, 12, new DateOnly(2025, 8, 8)));
        Add(db, Anime(16, "Filler A", null, "tv", 12, 1440, 7.2, new DateOnly(2024, 4, 3),
                ["Slice of Life"], ["Doga Kobo"], 1200),
            Entry(16, WatchStatus.Completed, 7, 12, new DateOnly(2024, 7, 1)));
        Add(db, Anime(17, "Filler B", null, "tv", 12, 1440, 7.0, new DateOnly(2024, 1, 9),
                ["Comedy"], ["Doga Kobo"], 1300),
            Entry(17, WatchStatus.Completed, 6, 12, new DateOnly(2024, 8, 1)));
        Add(db, Anime(18, "Filler C", null, "tv", 12, 1440, 8.1, new DateOnly(2023, 1, 6),
                ["Mystery"], ["Shaft"], 700),
            Entry(18, WatchStatus.Completed, 8, 12, new DateOnly(2023, 5, 1)));
        Add(db, Anime(19, "Filler D", null, "tv", 12, 1440, 6.0, new DateOnly(2022, 10, 1),
                ["Comedy"], ["Studio Gem"], 3000),
            Entry(19, WatchStatus.Completed, 5, 12, new DateOnly(2022, 11, 11)));

        // My hand order settles the tie at 10.
        db.TopAnimeSelections.AddRange(
            new TopAnimeSelection { AnimeId = 15, Position = 0 },
            new TopAnimeSelection { AnimeId = 1, Position = 1 },
            new TopAnimeSelection { AnimeId = 2, Position = 2 });

        db.ActivityLogs.AddRange(
            // Monster: a rewatch started on 5 January 2025, the reset saved in the same edit.
            Status(2, At(2025, 1, 5, 10), "Completed -> Rewatching"),
            Episodes(2, At(2025, 1, 5, 10), 74, 0),
            Episodes(2, At(2025, 1, 6, 18), 0, 5),
            Episodes(2, At(2025, 1, 7, 18), 5, 12),
            Episodes(2, At(2025, 2, 1, 18), 12, 20),
            // Kaguya over two days in March.
            Episodes(3, At(2025, 3, 20, 18), 0, 6),
            Episodes(3, At(2025, 3, 21, 18), 6, 12),
            // Dungeon Meshi over two days in June.
            Episodes(4, At(2025, 6, 1, 18), 0, 12),
            Episodes(4, At(2025, 6, 2, 18), 12, 24),
            // Mushoku Tensei, still being watched, with a lowering undone the same day.
            Episodes(9, At(2025, 7, 3, 18), 0, 1),
            Episodes(9, At(2025, 7, 10, 18), 1, 2),
            Episodes(9, At(2025, 7, 11, 18), 2, 5),
            Episodes(9, At(2025, 8, 1, 18), 5, 10),
            Episodes(9, At(2025, 8, 2, 12), 10, 9),
            Episodes(9, At(2025, 8, 2, 13), 9, 10),
            // Underrated Gem in one day.
            Episodes(15, At(2025, 8, 7, 18), 0, 12),
            // Watching Now on both sides of 20 December in Helsinki (UTC+2): 23:30 on the
            // 19th and 00:10 on the 20th.
            Episodes(12, new DateTimeOffset(2025, 12, 19, 21, 30, 0, TimeSpan.Zero), 0, 3),
            Episodes(12, new DateTimeOffset(2025, 12, 19, 22, 10, 0, TimeSpan.Zero), 3, 6),
            // Obscure OVA, finished on 22 December 2025.
            Episodes(10, At(2025, 12, 22, 18), 0, 2),
            // Filler A: removed and added again, then watched in one day.
            new ActivityLog { AnimeId = 16, Timestamp = At(2024, 6, 1, 9), ChangeType = ActivityChangeType.Removed, ChangeDetail = "Removed" },
            Episodes(16, At(2024, 6, 2, 18), 0, 12),
            // A lowering alone, which counts for nothing.
            Episodes(17, At(2024, 8, 1, 18), 12, 10));

        await db.SaveChangesAsync();
    }

    private static DateTimeOffset At(int year, int month, int day, int hourUtc) =>
        new(year, month, day, hourUtc, 0, 0, TimeSpan.Zero);

    private static ActivityLog Episodes(int animeId, DateTimeOffset timestamp, int previous, int now) => new()
    {
        AnimeId = animeId,
        Timestamp = timestamp,
        ChangeType = ActivityChangeType.EpisodeIncremented,
        ChangeDetail = $"Episode {now}",
        PreviousEpisodesWatched = previous,
    };

    private static ActivityLog Status(int animeId, DateTimeOffset timestamp, string detail) => new()
    {
        AnimeId = animeId,
        Timestamp = timestamp,
        ChangeType = ActivityChangeType.StatusChanged,
        ChangeDetail = detail,
    };

    private static void Add(AnimeTrackerDbContext db, AnimeMetadata anime, UserAnimeEntry entry)
    {
        db.AnimeMetadata.Add(anime);
        db.UserAnimeEntries.Add(entry);
    }

    private static AnimeMetadata Anime(
        int id, string title, string? englishTitle, string mediaType, int? totalEpisodes, int? durationSeconds,
        double malScore, DateOnly airedFrom, List<string> genres, List<string> studios, int popularityRank,
        string airingStatus = "finished_airing") => new()
    {
        Id = id,
        Title = title,
        EnglishTitle = englishTitle,
        PictureUrl = $"https://cdn.myanimelist.net/images/anime/{id}.jpg",
        MediaType = mediaType,
        AiringStatus = airingStatus,
        TotalEpisodes = totalEpisodes,
        AverageEpisodeDurationSeconds = durationSeconds,
        MalScore = malScore,
        AiredFrom = airedFrom,
        Genres = genres,
        Studios = studios,
        PopularityRank = popularityRank,
        Source = "manga",
    };

    private static UserAnimeEntry Entry(
        int animeId, WatchStatus status, int? score, int episodesWatched, DateOnly? completedAt, int rewatchCount = 0) => new()
    {
        AnimeId = animeId,
        Status = status,
        MyScore = score,
        EpisodesWatched = episodesWatched,
        CompletedAt = completedAt,
        RewatchCount = rewatchCount,
    };
}
