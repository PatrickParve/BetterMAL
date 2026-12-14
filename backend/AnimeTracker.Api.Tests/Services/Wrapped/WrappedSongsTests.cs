using AnimeTracker.Api.Data;
using AnimeTracker.Api.Data.Repositories;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.AnimeThemes;
using AnimeTracker.Api.Services.Recap;
using AnimeTracker.Api.Services.Scheduling;
using AnimeTracker.Api.Services.Series;
using AnimeTracker.Api.Services.Taste;
using AnimeTracker.Api.Services.Wrapped;
using AnimeTracker.Api.Tests.Services.AnimeThemes;
using AnimeTracker.Api.Tests.Services.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static AnimeTracker.Api.Tests.Services.Wrapped.WrappedKit;

namespace AnimeTracker.Api.Tests.Services.Wrapped;

// The Wrapped's songs (add-year-wrapped design.md D16, tasks.md 2.5): every song with audio
// of every anime a slide may draw its music from, through one read of the stored catalogue,
// in the catalogue's order, and no request to AnimeThemes.
public class WrappedSongsTests
{
    // --- Which anime are read (pure) ---

    [Fact]
    public void EverySlidesSourcesAreReadOnceInTheOrderTheSlidesNameThem()
    {
        var wrapped = new WrappedDto(
            2026, new DateOnly(2025, 12, 20), new DateOnly(2026, 12, 19), 30,
            OpeningPictures: [AnimeOf(1), AnimeOf(2)],
            Hours: new WrappedHoursDto(3600, 2, 0),
            TopSeries: new WrappedTopSeriesDto("Series", null, null, 3600, 2, [3, 1]),
            // The slide lists three of the day's anime; the fourth plays nothing.
            BusiestDay: new WrappedBusiestDayDto(new DateOnly(2026, 3, 1), 10,
                [DayAnimeOf(4), DayAnimeOf(5), DayAnimeOf(6), DayAnimeOf(7)]),
            LongestStreak: new WrappedStreakDto(3, new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 3), 9, [AnimeOf(8)]),
            FavouriteGenre: new TasteGenreDto("Action", 4, 0, null, 1, null, [PosterOf(9)]),
            TopStudio: new TasteStudioDto("MAPPA", 3, 0, null, 1, null, [PosterOf(10)]),
            HotTakes: [HotTakeOf(11), HotTakeOf(12)],
            TopShow: AnimeOf(13),
            SeasonFavourites: [new WrappedSeasonFavouriteDto(2026, "winter", AnimeOf(14))],
            FavouriteMovie: AnimeOf(15),
            GenreFavourites: [new WrappedGenreFavouriteDto("Romance", AnimeOf(16), [AnimeOf(17), AnimeOf(18)])],
            // Six: the slide shows five, and every one is read.
            RewatchedFavourites: [AnimeOf(19), AnimeOf(20), AnimeOf(21), AnimeOf(22), AnimeOf(23), AnimeOf(24)],
            TopFive: [AnimeOf(13), AnimeOf(25)],
            Songs: []);

        Assert.Equal(
            [1, 2, 3, 4, 5, 6, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25],
            WrappedSongs.SourceAnimeIds(wrapped));
    }

    [Fact]
    public void AnEmptyWrappedReadsNoSongs()
    {
        var empty = new WrappedDto(
            2026, new DateOnly(2025, 12, 20), new DateOnly(2026, 12, 19), 0, [], null, null, null, null, null, null,
            [], null, [], null, [], [], [], []);

        Assert.Empty(WrappedSongs.SourceAnimeIds(empty));
    }

    // --- The songs a read carries ---

    [Fact]
    public async Task OnlySongsWithAudioAreKeptOpeningsBeforeEndingsByNumber()
    {
        using var db = await SongsWorldAsync();

        var wrapped = await ServiceOver(db).GetWrappedAsync(2026);

        var filler = Assert.Single(wrapped.Songs, g => g.AnimeId == 101);
        // OP1 has no audio; the rest come in the catalogue's order whatever order they were stored in.
        Assert.Equal(["OP2", "ED1", "ED2"], filler.Songs.Select(s => s.Label));
        Assert.All(filler.Songs, s => Assert.StartsWith("https://a.animethemes.moe/", s.AudioUrl));
        Assert.All(filler.Songs, s => Assert.Equal(101, s.AnimeId));
        Assert.Equal(AnimeThemeKind.Opening, filler.Songs[0].Kind);
    }

    [Fact]
    public async Task EverySourceHasItsSongsTheHotTakeTheRewatchesAndTheGenresOthersIncluded()
    {
        using var db = await SongsWorldAsync();

        var wrapped = await ServiceOver(db).GetWrappedAsync(2026);

        // In this world the six long fillers fill every slide that shows several anime, so
        // these are read for their own slides alone: the romance favourite and its Others
        // (202, 203), the hot take (301), and all six rewatched favourites (401-406).
        Assert.Contains(wrapped.HotTakes, t => t.AnimeId == 301);
        Assert.Equal([202, 203], wrapped.GenreFavourites.Single(g => g.Genre == "Romance").Others.Select(a => a.AnimeId));
        Assert.Equal(6, wrapped.RewatchedFavourites.Count);
        Assert.DoesNotContain(wrapped.OpeningPictures, a => a.AnimeId is 202 or 203 or 301 or > 400);
        Assert.DoesNotContain(wrapped.TopFive, a => a.AnimeId is 202 or 203 or 301);

        int[] expected = [101, 102, 103, 104, 201, 202, 203, 301, 401, 402, 403, 404, 405, 406];
        Assert.Equal(expected.Order(), wrapped.Songs.Select(g => g.AnimeId).Order());
        Assert.All(wrapped.Songs, g => Assert.NotEmpty(g.Songs));
    }

    [Fact]
    public async Task AnAnimeWithNoSongsHasNoGroup()
    {
        using var db = await SongsWorldAsync();

        var wrapped = await ServiceOver(db).GetWrappedAsync(2026);

        // 105's only song has no audio, and 106 has no song stored at all.
        Assert.Contains(wrapped.OpeningPictures, a => a.AnimeId == 105);
        Assert.Contains(wrapped.OpeningPictures, a => a.AnimeId == 106);
        Assert.DoesNotContain(wrapped.Songs, g => g.AnimeId is 105 or 106);
    }

    [Fact]
    public async Task NoSongsBeforeTheCataloguesFirstFinishedRefresh()
    {
        using var db = await SongsWorldAsync(catalogueReady: false);

        var wrapped = await ServiceOver(db).GetWrappedAsync(2026);

        Assert.NotEmpty(await db.AnimeThemes.ToListAsync());
        Assert.Empty(wrapped.Songs);
        Assert.NotNull(wrapped.TopShow);
    }

    // --- Nothing is asked of AnimeThemes ---

    // The read path as Program.cs wires it, with AnimeThemes reachable only through a handler
    // that records every request and fails it, and the audio relay a tripwire. Were the read
    // ever to ask AnimeThemes for anything, the container would hand it these.
    private static ServiceProvider BuildProvider(string databaseName, FakeAnimeThemesHandler handler, out Tripwire relay)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AnimeTrackerDbContext>(options => options.UseInMemoryDatabase(databaseName));
        services.AddScoped<IUserAnimeEntryRepository, UserAnimeEntryRepository>();
        services.AddScoped<IActivityLogRepository, ActivityLogRepository>();
        services.AddScoped<ITopAnimeSelectionRepository, TopAnimeSelectionRepository>();
        services.AddSingleton<IBroadcastLocalTimeConverter, BroadcastLocalTimeConverter>();
        services.AddScoped<RecapPeriodReader>();
        services.AddScoped<SeriesRankingLookup>();
        services.AddScoped<IAnimeThemesReads, AnimeThemesReads>();
        services.AddScoped<IWrappedService, WrappedService>();
        services.AddHttpClient<IAnimeThemesClient, AnimeThemesClient>(AnimeThemesClient.Configure)
            .ConfigurePrimaryHttpMessageHandler(() => handler);
        services.AddSingleton(Tripwire.Create<IAnimeThemesMediaRelay>(out relay));
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task TheReadMakesNoRequestToAnimeThemes()
    {
        var databaseName = Guid.NewGuid().ToString();
        var handler = new FakeAnimeThemesHandler();
        using var provider = BuildProvider(databaseName, handler, out var relay);
        using (var scope = provider.CreateScope())
            await SeedSongsWorldAsync(scope.ServiceProvider.GetRequiredService<AnimeTrackerDbContext>(), catalogueReady: true);

        WrappedDto wrapped;
        using (var scope = provider.CreateScope())
            wrapped = await scope.ServiceProvider.GetRequiredService<IWrappedService>().GetWrappedAsync(2026);

        Assert.NotEmpty(wrapped.Songs); // it answered, with songs, from what is stored
        Assert.Empty(handler.Requests);
        Assert.Empty(relay.Calls);
    }

    [Fact]
    public async Task TheRefusingHandlerReallyRecordsAndFailsACall()
    {
        // The control for the test above: a request to AnimeThemes would be seen, and would fail.
        var handler = new FakeAnimeThemesHandler();
        using var provider = BuildProvider(Guid.NewGuid().ToString(), handler, out var relay);

        using var scope = provider.CreateScope();
        await Assert.ThrowsAnyAsync<Exception>(async () =>
            await scope.ServiceProvider.GetRequiredService<IAnimeThemesClient>().GetPageAsync(1));
        await Assert.ThrowsAnyAsync<Exception>(async () =>
            await provider.GetRequiredService<IAnimeThemesMediaRelay>().OpenClipAsync("https://a.animethemes.moe/T1.ogg"));

        Assert.Single(handler.Requests);
        Assert.Single(relay.Calls);
    }

    // --- The world ---

    private static async Task<AnimeTrackerDbContext> SongsWorldAsync(bool catalogueReady = true)
    {
        var db = CreateDb();
        await SeedSongsWorldAsync(db, catalogueReady);
        return db;
    }

    // Six long first watches (101-106), scored 10, one a day from 1 May 2026, fill the
    // opening, the top series, the busiest day, the streak, Action and Big Studio's posters,
    // the Top show and the Top 5. Beside them: a romance favourite at 9 with its next two
    // (201-203), a hot take MyAnimeList liked far more than I did (301), and six rewatches
    // scored 9 (401-406), each moved to Rewatching on a day of its own.
    private static async Task SeedSongsWorldAsync(AnimeTrackerDbContext db, bool catalogueReady)
    {
        var entries = new List<UserAnimeEntry>();
        var rows = new List<ActivityLog>();
        double[] fillerMalScores = [8.0, 8.2, 7.9, 8.4, 8.1, 7.8];
        for (var i = 0; i < 6; i++)
        {
            var id = 101 + i;
            entries.Add(Finished(
                Anime(id, $"Filler {i + 1}", totalEpisodes: 24, genres: ["Action"], studios: ["Big Studio"], malScore: fillerMalScores[i]),
                10, new DateOnly(2026, 5, 1 + i)));
            rows.Add(Episodes(id, On(2026, 5, 1 + i), 0, 24));
        }

        entries.Add(Finished(Anime(201, "Romance One", totalEpisodes: 1, genres: ["Romance"], malScore: 7.6), 9));
        entries.Add(Finished(Anime(202, "Romance Two", totalEpisodes: 1, genres: ["Romance"], malScore: 7.4), 8));
        entries.Add(Finished(Anime(203, "Romance Three", totalEpisodes: 1, genres: ["Romance"], malScore: 7.2), 7));
        entries.Add(Finished(Anime(301, "Hot Take", totalEpisodes: 1, malScore: 8.9), 3));
        for (var i = 0; i < 6; i++)
        {
            var id = 401 + i;
            entries.Add(Entry(Anime(id, $"Rewatch {i + 1}", malScore: 8.5), 9, WatchStatus.Rewatching, new DateOnly(2019, 1, 1), episodesWatched: 1));
            rows.Add(StatusChange(id, On(2026, 8, 1 + 2 * i), "Completed -> Rewatching"));
            rows.Add(Episodes(id, On(2026, 8, 1 + 2 * i), 12, 0));
            rows.Add(Episodes(id, On(2026, 8, 1 + 2 * i, hourUtc: 12), 0, 1));
        }

        db.UserAnimeEntries.AddRange(entries);
        db.ActivityLogs.AddRange(rows);

        if (catalogueReady)
            StoredThemes.MarkSynced(db);
        // 101: stored out of order, its OP1 without audio.
        var silentOpening = StoredThemes.Row(101, 1011, AnimeThemeKind.Opening, 1);
        silentOpening.AudioUrl = null;
        db.AnimeThemes.AddRange(
            StoredThemes.Row(101, 1014, AnimeThemeKind.Ending, 2),
            StoredThemes.Row(101, 1013, AnimeThemeKind.Ending, 1),
            silentOpening,
            StoredThemes.Row(101, 1012, AnimeThemeKind.Opening, 2));
        // 105: one song, with no audio. 106: none at all.
        var silentOnly = StoredThemes.Row(105, 1051);
        silentOnly.AudioUrl = null;
        db.AnimeThemes.Add(silentOnly);
        foreach (var id in new[] { 102, 103, 104, 201, 202, 203, 301, 401, 402, 403, 404, 405, 406 })
            db.AnimeThemes.Add(StoredThemes.Row(id, id * 10));

        await db.SaveChangesAsync();
    }

    private static WrappedAnimeDto AnimeOf(int id) => new(id, $"Anime {id}", null, null, "tv", 8, null);

    private static WrappedDayAnimeDto DayAnimeOf(int id) => new(id, $"Anime {id}", null, null, 3);

    private static RecapRankingPosterDto PosterOf(int id) => new(id, $"Anime {id}", null);

    private static RecapHotTakeDto HotTakeOf(int id) => new(id, $"Anime {id}", null, null, 4, 8.5, 2.1, true);
}
