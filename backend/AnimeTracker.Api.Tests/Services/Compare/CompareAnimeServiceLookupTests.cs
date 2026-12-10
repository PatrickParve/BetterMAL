using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Compare;
using Microsoft.EntityFrameworkCore;
using static AnimeTracker.Api.Tests.Services.Compare.CompareTestKit;

namespace AnimeTracker.Api.Tests.Services.Compare;

// add-list-comparison task 1.1: the compare page's lookup (design.md D9) splits a file's anime
// ids into the stored and the missing, answers each id once, refuses more than 20,000, passes
// the displayed picture and the English title through, and writes nothing.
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

    [Fact]
    public async Task ALookupAddsNothingAndChangesNothing()
    {
        var name = Guid.NewGuid().ToString();
        using (var seed = CreateDb(name))
        {
            seed.AnimeMetadata.AddRange(Stored(1, rating: "rx"), Stored(2, english: "Two"));
            seed.EpisodeAirings.Add(new EpisodeAiring
            {
                AnimeId = 1, Episode = 1, AirsAtUtc = DateTimeOffset.UtcNow.AddDays(-1), FetchedAt = DateTimeOffset.UtcNow,
            });
            await seed.SaveChangesAsync();
        }

        var before = await Snapshot(name);
        using (var db = CreateDb(name))
        {
            await Service(db).LookupAsync([1, 2, 3, 4]);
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
            a.TotalEpisodes, a.MalScore, a.AiringStatus, a.Rating, a.LastSyncedAt, a.LastScoreSyncedAt));
        return string.Join("\n", rows) +
               $"\nairings {await db.EpisodeAirings.CountAsync()}" +
               $"\nentries {await db.UserAnimeEntries.CountAsync()}" +
               $"\nlistings {await db.SeasonAnimeListings.CountAsync()}";
    }
}
