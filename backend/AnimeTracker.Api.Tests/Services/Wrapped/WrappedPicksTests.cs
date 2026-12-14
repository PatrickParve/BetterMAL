using AnimeTracker.Api.Models;
using static AnimeTracker.Api.Tests.Services.Wrapped.WrappedKit;

namespace AnimeTracker.Api.Tests.Services.Wrapped;

// year-wrapped "First watches", "Favourites are first watches picked by my ranking" and the
// slides that pick: Top show, Top 5, Season favourites, Favourite movie and the genre slides
// (add-year-wrapped design.md D4, tasks.md 2.1). Every Wrapped here is 2026's: 20 December
// 2025 through 19 December 2026.
public class WrappedPicksTests
{
    // --- First watches ---

    [Fact]
    public async Task AClassicCompletedBeforeThePeriodIsNoFirstWatchWhenWatchedAgainInIt()
    {
        // Completed in 2019 and its episodes logged again in 2026, with no move to
        // Rewatching: only its completion date says it was seen before.
        var classic = Entry(Anime(1), 10, WatchStatus.Completed, new DateOnly(2019, 5, 1));
        var fresh = Finished(Anime(2), 8);
        var another = Finished(Anime(3), 7);

        var wrapped = await BuildAsync([classic, fresh, another], [Episodes(1, On(2026, 3, 1), 0, 12)]);

        Assert.Equal(3, wrapped.AnimeCount);
        Assert.Equal(2, wrapped.TopShow!.AnimeId);
        Assert.Equal([2, 3], wrapped.TopFive.Select(a => a.AnimeId));
    }

    [Fact]
    public async Task AClassicMovedToRewatchingInThePeriodIsNoFirstWatch()
    {
        var classic = Entry(Anime(1), 10, WatchStatus.Rewatching, new DateOnly(2019, 5, 1), episodesWatched: 4);
        var fresh = Finished(Anime(2), 8);

        var wrapped = await BuildAsync(
            [classic, fresh],
            [
                StatusChange(1, On(2026, 3, 1), "Completed -> Rewatching"),
                Episodes(1, On(2026, 3, 1), 12, 0),
                Episodes(1, On(2026, 3, 2), 0, 4),
            ]);

        Assert.Equal(2, wrapped.AnimeCount);
        Assert.Equal(2, wrapped.TopShow!.AnimeId);
    }

    [Fact]
    public async Task AFirstWatchFinishedInMarchIsPicked()
    {
        var wrapped = await BuildAsync([Finished(Anime(1), 9, new DateOnly(2026, 3, 15))]);

        Assert.Equal(1, wrapped.TopShow!.AnimeId);
    }

    [Fact]
    public async Task StartedInNovember2025AndFinishedInJanuaryIsAFirstWatch()
    {
        var anime = Finished(Anime(1), 9, new DateOnly(2026, 1, 10));

        var wrapped = await BuildAsync(
            [anime], [Episodes(1, On(2025, 11, 5), 0, 6), Episodes(1, On(2026, 1, 10), 6, 12)]);

        Assert.Equal(1, wrapped.TopShow!.AnimeId);
    }

    [Fact]
    public async Task AnAnimeStillBeingWatchedForTheFirstTimeIsAFirstWatch()
    {
        var watching = Entry(Anime(1), 9, WatchStatus.Watching, episodesWatched: 5);

        var wrapped = await BuildAsync([watching], [Episodes(1, On(2026, 4, 1), 0, 5)]);

        Assert.Equal(1, wrapped.TopShow!.AnimeId);
    }

    [Fact]
    public async Task FinishedInMarchAndMovedToRewatchingInOctoberIsStillAFirstWatch()
    {
        var anime = Entry(Anime(1), 9, WatchStatus.Rewatching, new DateOnly(2026, 3, 10), episodesWatched: 2);

        var wrapped = await BuildAsync(
            [anime],
            [
                Episodes(1, On(2026, 3, 1), 0, 12),
                StatusChange(1, On(2026, 10, 1), "Completed -> Rewatching"),
                Episodes(1, On(2026, 10, 1), 12, 0),
                Episodes(1, On(2026, 10, 2), 0, 2),
            ]);

        Assert.Equal(1, wrapped.TopShow!.AnimeId);
    }

    [Fact]
    public async Task ARewatchWithNoCompletionDateIsNoFirstWatch()
    {
        var rewatch = Entry(Anime(1), 10, WatchStatus.Rewatching, completedAt: null, episodesWatched: 3);
        var fresh = Finished(Anime(2), 7);

        var wrapped = await BuildAsync(
            [rewatch, fresh],
            [StatusChange(1, On(2026, 5, 1), "Completed -> Rewatching"), Episodes(1, On(2026, 5, 2), 0, 3)]);

        Assert.Equal(2, wrapped.AnimeCount);
        Assert.Equal(2, wrapped.TopShow!.AnimeId);
    }

    [Fact]
    public async Task ARewatchKnownOnlyFromTheLoggedMoveToRewatchingIsNoFirstWatch()
    {
        // Finished again since, so its status no longer says Rewatching, and no completion
        // date was ever recorded: only the logged move tells it was seen before.
        var rewatch = Entry(Anime(1), 10, WatchStatus.Completed, completedAt: null);
        var fresh = Finished(Anime(2), 7);

        var wrapped = await BuildAsync(
            [rewatch, fresh],
            [
                StatusChange(1, On(2026, 5, 1), "Completed -> Rewatching"),
                Episodes(1, On(2026, 5, 1), 12, 0),
                Episodes(1, On(2026, 5, 2), 0, 12),
            ]);

        Assert.Equal(2, wrapped.AnimeCount);
        Assert.Equal(2, wrapped.TopShow!.AnimeId);
    }

    // --- Favourites are first watches picked by my ranking ---

    [Fact]
    public async Task MyRankingSettlesATieAtTen()
    {
        // Title order would put Frieren first; my hand order puts Monster first.
        var frieren = Finished(Anime(1, "Frieren"), 10);
        var monster = Finished(Anime(2, "Monster"), 10);

        var wrapped = await BuildAsync([frieren, monster], storedOrder: [2, 1]);

        Assert.Equal(2, wrapped.TopShow!.AnimeId);
        Assert.Equal(1, wrapped.TopShow.MyRank);
        Assert.Equal([2, 1], wrapped.TopFive.Select(a => a.AnimeId));
    }

    [Fact]
    public async Task AHigherScoreWinsWhateverMyHandOrderSays()
    {
        var nine = Finished(Anime(1), 9);
        var ten = Finished(Anime(2), 10);

        var wrapped = await BuildAsync([nine, ten], storedOrder: [1, 2]);

        Assert.Equal([2, 1], wrapped.TopFive.Select(a => a.AnimeId));
    }

    [Fact]
    public async Task TheSameAnimeIsPickedOnTopShowAndFavouriteAction()
    {
        var hero = Finished(Anime(1, genres: ["Action", "Drama"]), 10);
        var other = Finished(Anime(2, genres: ["Action"]), 9);

        var wrapped = await BuildAsync([hero, other]);

        Assert.Equal(1, wrapped.TopShow!.AnimeId);
        var action = Assert.Single(wrapped.GenreFavourites, g => g.Genre == "Action");
        Assert.Equal(1, action.Anime.AnimeId);
        Assert.Equal([2], action.Others.Select(a => a.AnimeId));
    }

    // --- Season favourites ---

    [Fact]
    public async Task LastFallsAnimeFinishedOn26DecemberIsNoSeasonsFavourite()
    {
        var lastFall = Finished(Anime(1, airedFrom: new DateOnly(2025, 10, 5)), 10, new DateOnly(2025, 12, 26));
        var thisFall = Finished(Anime(2, airedFrom: new DateOnly(2026, 10, 2)), 8);

        var wrapped = await BuildAsync([lastFall, thisFall]);

        Assert.Equal(1, wrapped.TopShow!.AnimeId);
        var fall = Assert.Single(wrapped.SeasonFavourites);
        Assert.Equal((2026, "fall", 2), (fall.Year, fall.Season, fall.Anime.AnimeId));
    }

    [Fact]
    public async Task AQuietSummerIsLeftOutAndTheOthersCloseUp()
    {
        var wrapped = await BuildAsync(
        [
            Finished(Anime(1, airedFrom: new DateOnly(2026, 1, 8)), 8),
            Finished(Anime(5, airedFrom: new DateOnly(2026, 2, 1)), 9),
            Finished(Anime(2, airedFrom: new DateOnly(2026, 4, 3)), 7),
            Finished(Anime(3, airedFrom: new DateOnly(2026, 10, 1)), 6),
            // Summer's only anime is unscored, so Summer has no pick.
            Finished(Anime(4, airedFrom: new DateOnly(2026, 7, 1)), null),
        ]);

        Assert.Equal(
            [("winter", 5), ("spring", 2), ("fall", 3)],
            wrapped.SeasonFavourites.Select(s => (s.Season, s.Anime.AnimeId)));
        Assert.All(wrapped.SeasonFavourites, s => Assert.Equal(2026, s.Year));
    }

    // --- Favourite movie ---

    [Fact]
    public async Task OfThreeFilmsScored9_8And6TheNineIsPicked()
    {
        var wrapped = await BuildAsync(
        [
            Finished(Anime(1, mediaType: "movie", totalEpisodes: 1, durationSeconds: 7200), 8),
            Finished(Anime(2, mediaType: "movie", totalEpisodes: 1, durationSeconds: 7200), 9),
            Finished(Anime(3, mediaType: "movie", totalEpisodes: 1, durationSeconds: 7200), 6),
            Finished(Anime(4), 10),
        ]);

        Assert.Equal(2, wrapped.FavouriteMovie!.AnimeId);
        Assert.Equal(4, wrapped.TopShow!.AnimeId);
    }

    // --- Genre favourites ---

    [Fact]
    public async Task AnIsekaiFavouriteAt7IsLeftOut()
    {
        var wrapped = await BuildAsync(
        [
            Finished(Anime(1, genres: ["Isekai", "Comedy"]), 7),
            Finished(Anime(2, genres: ["Romance"]), 9),
        ]);

        Assert.Equal(["Romance"], wrapped.GenreFavourites.Select(g => g.Genre));
    }

    [Fact]
    public async Task AGenreFavouriteScoredExactly8IsShown()
    {
        var wrapped = await BuildAsync([Finished(Anime(1, genres: ["Romance"]), 8)]);

        var romance = Assert.Single(wrapped.GenreFavourites);
        Assert.Equal(("Romance", 1), (romance.Genre, romance.Anime.AnimeId));
        Assert.Empty(romance.Others);
    }

    [Fact]
    public async Task ADramaSavedOnlyByARewatchIsLeftOut()
    {
        var rewatchedDrama = Entry(Anime(1, genres: ["Drama"]), 9, WatchStatus.Rewatching, new DateOnly(2020, 1, 1), episodesWatched: 3);
        var firstDrama = Finished(Anime(2, genres: ["Drama"]), 6);

        var wrapped = await BuildAsync(
            [rewatchedDrama, firstDrama],
            [StatusChange(1, On(2026, 2, 1), "Completed -> Rewatching"), Episodes(1, On(2026, 2, 2), 0, 3)]);

        Assert.Equal(2, wrapped.AnimeCount);
        Assert.DoesNotContain(wrapped.GenreFavourites, g => g.Genre == "Drama");
    }

    [Fact]
    public async Task OthersHoldTheGenresNextTwoPicksInRankOrder()
    {
        var wrapped = await BuildAsync(
        [
            Finished(Anime(4, genres: ["Romance"]), 7),
            Finished(Anime(3, genres: ["Romance"]), 8),
            Finished(Anime(1, genres: ["Romance", "Drama"]), 10),
            Finished(Anime(2, genres: ["Comedy", "Romance"]), 9),
            Finished(Anime(5, genres: ["Comedy"]), 10),
        ]);

        var romance = Assert.Single(wrapped.GenreFavourites, g => g.Genre == "Romance");
        Assert.Equal(1, romance.Anime.AnimeId);
        Assert.Equal([2, 3], romance.Others.Select(a => a.AnimeId));
    }

    [Fact]
    public async Task GenresAreMatchedExactlyAsMyAnimeListNamesThem()
    {
        var wrapped = await BuildAsync(
        [
            Finished(Anime(1, genres: ["romance"]), 10),
            Finished(Anime(2, genres: ["Romance"]), 8),
        ]);

        var romance = Assert.Single(wrapped.GenreFavourites);
        Assert.Equal(2, romance.Anime.AnimeId);
        Assert.Empty(romance.Others);
    }

    [Fact]
    public async Task TheGenreSlidesComeInTheirFixedOrder()
    {
        var wrapped = await BuildAsync(
        [
            Finished(Anime(1, genres: ["Drama"]), 10),
            Finished(Anime(2, genres: ["Fantasy"]), 9),
            Finished(Anime(3, genres: ["Isekai"]), 9),
            Finished(Anime(4, genres: ["Action"]), 8),
            Finished(Anime(5, genres: ["Romance"]), 8),
        ]);

        Assert.Equal(
            ["Romance", "Action", "Isekai", "Fantasy", "Drama"],
            wrapped.GenreFavourites.Select(g => g.Genre));
    }

    // --- Top 5 ---

    [Fact]
    public async Task SixPicksGiveTheFirstFive()
    {
        var wrapped = await BuildAsync(
            [.. Enumerable.Range(1, 6).Select(id => Finished(Anime(id), 11 - id))]);

        Assert.Equal([1, 2, 3, 4, 5], wrapped.TopFive.Select(a => a.AnimeId));
    }

    [Fact]
    public async Task ThreePicksGiveATopFiveOfThree()
    {
        var wrapped = await BuildAsync(
        [
            Finished(Anime(1), 7),
            Finished(Anime(2), 9),
            Finished(Anime(3), 8),
            Finished(Anime(4), null),
        ]);

        Assert.Equal([2, 3, 1], wrapped.TopFive.Select(a => a.AnimeId));
    }

    [Fact]
    public async Task OnePickGivesAnEmptyTopFiveButATopShow()
    {
        var wrapped = await BuildAsync([Finished(Anime(1), 7), Finished(Anime(2), null)]);

        Assert.Empty(wrapped.TopFive);
        Assert.Equal(1, wrapped.TopShow!.AnimeId);
    }

    // --- Nothing scored ---

    [Fact]
    public async Task NothingScoredGivesNullsAndEmptyLists()
    {
        var wrapped = await BuildAsync(
            [
                Finished(Anime(1, genres: ["Romance"], airedFrom: new DateOnly(2026, 1, 5)), null),
                Finished(Anime(2, mediaType: "movie", totalEpisodes: 1, durationSeconds: 7200), null),
                Entry(Anime(3), null, WatchStatus.Rewatching, new DateOnly(2019, 1, 1), episodesWatched: 2),
            ],
            [StatusChange(3, On(2026, 2, 1), "Completed -> Rewatching"), Episodes(3, On(2026, 2, 2), 0, 2)]);

        Assert.Equal(3, wrapped.AnimeCount);
        Assert.NotEmpty(wrapped.OpeningPictures);
        Assert.Null(wrapped.TopShow);
        Assert.Empty(wrapped.TopFive);
        Assert.Empty(wrapped.SeasonFavourites);
        Assert.Null(wrapped.FavouriteMovie);
        Assert.Empty(wrapped.GenreFavourites);
        Assert.Empty(wrapped.RewatchedFavourites);
        Assert.Empty(wrapped.HotTakes);
    }
}
