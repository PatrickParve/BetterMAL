using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Compare;
using AnimeTracker.Api.Services.Mal;
using Microsoft.EntityFrameworkCore;
using static AnimeTracker.Api.Tests.Services.Compare.CompareTestKit;

namespace AnimeTracker.Api.Tests.Services.Compare;

// add-list-comparison task 1.1: the compare page's lookup (design.md D9) splits a file's anime
// ids into the stored and the missing, answers each id once, refuses more than 20,000, passes
// the displayed picture and the English title through, and writes nothing. add-compare-stats
// task 1.1 (design.md D4): it also answers what the page's stats read, and whether the anime
// holds it.
public class CompareAnimeServiceLookupTests
{
    [Fact]
    public async Task TheStoredAnimeAreAnsweredAndTheRestAreMissingInTheOrderAsked()
    {
        using var db = CreateDb();
        db.AnimeMetadata.AddRange(Stored(10), Stored(30));
        await db.SaveChangesAsync();

        var result = await Service(db).LookupAsync([30, 20, 10, 40]);

        Assert.Equal([30, 10], result.Items.Select(i => i.AnimeId));
        Assert.Equal([20, 40], result.MissingIds);
    }

    [Fact]
    public async Task AnAnimeIsHentaiOnlyWhenItsStoredRatingIsRx()
    {
        using var db = CreateDb();
        db.AnimeMetadata.AddRange(
            Stored(1, rating: "rx"),
            Stored(2, rating: "r+"),
            Stored(3, rating: "r"),
            Stored(4, rating: null));
        await db.SaveChangesAsync();

        var result = await Service(db).LookupAsync([1, 2, 3, 4]);

        var hentai = result.Items.ToDictionary(i => i.AnimeId, i => i.IsHentai);
        Assert.True(hentai[1]);
        Assert.False(hentai[2]);
        Assert.False(hentai[3]);
        Assert.False(hentai[4]); // a rating that isn't known is never taken for rx
    }

    [Fact]
    public async Task AnIdAskedForMoreThanOnceIsAnsweredOnce()
    {
        using var db = CreateDb();
        db.AnimeMetadata.Add(Stored(5));
        await db.SaveChangesAsync();

        var result = await Service(db).LookupAsync([5, 9, 5, 9, 5]);

        Assert.Equal([5], result.Items.Select(i => i.AnimeId));
        Assert.Equal([9], result.MissingIds);
    }

    [Fact]
    public async Task TwentyThousandDistinctIdsAreAnsweredAndOneMoreIsRefused()
    {
        using var db = CreateDb();
        db.AnimeMetadata.Add(Stored(1));
        await db.SaveChangesAsync();
        var service = Service(db);

        var atTheCap = await service.LookupAsync(Enumerable.Range(1, CompareAnimeService.MaxLookupIds).ToList());
        Assert.Equal(20_000, CompareAnimeService.MaxLookupIds);
        Assert.Single(atTheCap.Items);
        Assert.Equal(19_999, atTheCap.MissingIds.Count);

        // The cap counts distinct anime, so a repeated id doesn't push a list over it.
        var repeated = Enumerable.Range(1, 20_000).Append(1).ToList();
        Assert.Equal(19_999, (await service.LookupAsync(repeated)).MissingIds.Count);

        await Assert.ThrowsAsync<CompareLookupTooLargeException>(
            () => service.LookupAsync(Enumerable.Range(1, 20_001).ToList()));
    }

    [Fact]
    public async Task AnEmptyListIsAnsweredWithNothing()
    {
        using var db = CreateDb();
        db.AnimeMetadata.Add(Stored(1));
        await db.SaveChangesAsync();

        var result = await Service(db).LookupAsync([]);

        Assert.Empty(result.Items);
        Assert.Empty(result.MissingIds);
    }

    [Fact]
    public async Task AStoredAnimeCarriesItsEnglishTitleTheDisplayedPictureAndWhatTheEditorNeeds()
    {
        using var db = CreateDb();
        var anime = Stored(52991, english: "Frieren: Beyond Journey's End");
        anime.MalPictureUrl = "https://cdn.myanimelist.net/images/anime/1015/138006l.jpg";
        anime.SelectedPictureUrl = "https://image.tmdb.org/t/p/original/chosen.jpg";
        anime.ResolvePictureUrl();
        anime.MediaType = "tv";
        anime.MalTotalEpisodes = 28;
        anime.ResolveTotalEpisodes();
        anime.MalScore = 9.3;
        anime.AiringStatus = "currently_airing";
        db.AnimeMetadata.Add(anime);
        var now = DateTimeOffset.UtcNow;
        db.EpisodeAirings.AddRange(
            new EpisodeAiring { AnimeId = 52991, Episode = 1, AirsAtUtc = now.AddDays(-14), FetchedAt = now },
            new EpisodeAiring { AnimeId = 52991, Episode = 2, AirsAtUtc = now.AddDays(-7), FetchedAt = now },
            new EpisodeAiring { AnimeId = 52991, Episode = 3, AirsAtUtc = now.AddDays(7), FetchedAt = now });
        await db.SaveChangesAsync();

        var item = (await Service(db).LookupAsync([52991])).Items.Single();

        Assert.Equal(52991, item.AnimeId);
        Assert.Equal("Title 52991", item.Title);
        Assert.Equal("Frieren: Beyond Journey's End", item.EnglishTitle);
        Assert.Equal("https://image.tmdb.org/t/p/original/chosen.jpg", item.PictureUrl); // the chosen picture, not MAL's
        Assert.Equal("tv", item.MediaType);
        Assert.Equal(28, item.TotalEpisodes);
        Assert.Equal(9.3, item.MalScore);
        Assert.Equal("currently_airing", item.AiringStatus);
        Assert.Equal(2, item.EpisodesAired); // episode 3 hasn't aired yet
        Assert.False(item.IsHentai);
    }

    [Fact]
    public async Task AnAnimeWithNoAiredEpisodeStoredHasNoAiredCount()
    {
        using var db = CreateDb();
        db.AnimeMetadata.Add(Stored(1));
        await db.SaveChangesAsync();

        var item = (await Service(db).LookupAsync([1])).Items.Single();

        Assert.Null(item.EpisodesAired);
        Assert.Null(item.EnglishTitle);
    }

    // ---- what the stats read (add-compare-stats task 1.1, design.md D4) ----

    [Fact]
    public async Task AnAnimeHasItsDetailsAfterAFullFetchOrWithItsGenresButNotFromAListingAlone()
    {
        using var db = CreateDb();
        var now = DateTimeOffset.UtcNow;

        // Fully fetched, though MyAnimeList listed no genres for it, so none are stored.
        var fullyFetched = Stored(1);
        fullyFetched.LastSyncedAt = now.AddDays(-3);

        // Setup's basic row: genres from the list read, but never fully fetched.
        var basic = Node(2).ToBasicAnimeMetadata(now);

        // Stored from a season listing only.
        var listingOnly = Stored(3);

        db.AnimeMetadata.AddRange(fullyFetched, basic, listingOnly);
        await db.SaveChangesAsync();
        Assert.Null(fullyFetched.Genres);
        Assert.Equal(default, basic.LastSyncedAt);
        Assert.NotNull(basic.Genres);

        var result = await Service(db).LookupAsync([1, 2, 3]);

        var hasDetails = result.Items.ToDictionary(i => i.AnimeId, i => i.HasDetails);
        Assert.True(hasDetails[1]);
        Assert.True(hasDetails[2]);
        Assert.False(hasDetails[3]);

        // Missing still means never stored: an anime stored without its details is answered.
        Assert.Empty(result.MissingIds);
    }

    [Fact]
    public async Task NoStoredGenresOrStudiosAreAnsweredAsEmptyLists()
    {
        using var db = CreateDb();
        var noGenres = Stored(1);
        noGenres.Studios = ["Madhouse"];
        var noStudios = Stored(2);
        noStudios.Genres = ["Adventure"];
        var neither = Stored(3);
        db.AnimeMetadata.AddRange(noGenres, noStudios, neither);
        await db.SaveChangesAsync();

        var items = (await Service(db).LookupAsync([1, 2, 3])).Items.ToDictionary(i => i.AnimeId);

        Assert.Empty(items[1].Genres);
        Assert.Equal(["Madhouse"], items[1].Studios);
        Assert.Equal(["Adventure"], items[2].Genres);
        Assert.Empty(items[2].Studios);
        Assert.NotNull(items[3].Genres);
        Assert.Empty(items[3].Genres);
        Assert.NotNull(items[3].Studios);
        Assert.Empty(items[3].Studios);
        Assert.Null(items[3].AiredFrom);
        Assert.Null(items[3].AverageEpisodeDurationSeconds);
    }

    [Fact]
    public async Task TheStoredGenresStudiosAirDateAndEpisodeLengthPassThrough()
    {
        using var db = CreateDb();
        var anime = Stored(52991);
        anime.Genres = ["Adventure", "Drama", "Fantasy", "Shounen"];
        anime.Studios = ["Madhouse", "Studio B"];
        anime.AiredFrom = new DateOnly(2023, 9, 29);
        anime.AverageEpisodeDurationSeconds = 1440;
        db.AnimeMetadata.Add(anime);
        await db.SaveChangesAsync();

        var item = (await Service(db).LookupAsync([52991])).Items.Single();

        Assert.Equal(["Adventure", "Drama", "Fantasy", "Shounen"], item.Genres); // as stored, in MyAnimeList's order
        Assert.Equal(["Madhouse", "Studio B"], item.Studios);
        Assert.Equal(new DateOnly(2023, 9, 29), item.AiredFrom);
        Assert.Equal(1440, item.AverageEpisodeDurationSeconds);
        Assert.True(item.HasDetails);
    }

    [Fact]
    public async Task ALookupAddsNothingAndChangesNothing()
    {
        var name = Guid.NewGuid().ToString();
        using (var seed = CreateDb(name))
        {
            var detailed = Stored(5);
            detailed.Genres = ["Adventure"];
            detailed.Studios = ["Madhouse"];
            detailed.AiredFrom = new DateOnly(2023, 9, 29);
            detailed.AverageEpisodeDurationSeconds = 1440;
            seed.AnimeMetadata.AddRange(Stored(1, rating: "rx"), Stored(2, english: "Two"), detailed);
            seed.EpisodeAirings.Add(new EpisodeAiring
            {
                AnimeId = 1, Episode = 1, AirsAtUtc = DateTimeOffset.UtcNow.AddDays(-1), FetchedAt = DateTimeOffset.UtcNow,
            });
            await seed.SaveChangesAsync();
        }

        var before = await Snapshot(name);
        using (var db = CreateDb(name))
        {
            await Service(db).LookupAsync([1, 2, 3, 4, 5]);
            Assert.Empty(db.ChangeTracker.Entries()); // untracked: nothing a later save could write
        }

        Assert.Equal(before, await Snapshot(name));
    }

    /// <summary>Every anime row's stored values, and how many rows each table the page could
    /// touch holds, read through a fresh context.</summary>
    private static async Task<string> Snapshot(string name)
    {
        using var db = CreateDb(name);
        var anime = await db.AnimeMetadata.AsNoTracking().OrderBy(a => a.Id).ToListAsync();
        var rows = anime.Select(a => string.Join("|",
            a.Id, a.Title, a.EnglishTitle, a.PictureUrl, a.MalPictureUrl, a.SelectedPictureUrl, a.MediaType,
            a.TotalEpisodes, a.MalScore, a.AiringStatus, a.Rating, a.LastSyncedAt, a.LastScoreSyncedAt,
            a.Genres is null ? "no genres" : string.Join(",", a.Genres),
            a.Studios is null ? "no studios" : string.Join(",", a.Studios),
            a.AiredFrom, a.AverageEpisodeDurationSeconds));
        return string.Join("\n", rows) +
               $"\nairings {await db.EpisodeAirings.CountAsync()}" +
               $"\nentries {await db.UserAnimeEntries.CountAsync()}" +
               $"\nlistings {await db.SeasonAnimeListings.CountAsync()}";
    }
}
