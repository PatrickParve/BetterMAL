using AnimeTracker.Api.Data;
using AnimeTracker.Api.Models;
using AnimeTracker.Api.Services.Infrastructure;
using AnimeTracker.Api.Services.Tmdb;
using AnimeTracker.Api.Services.Wrapped;
using AnimeTracker.Api.Tests.Services.Tmdb;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static AnimeTracker.Api.Tests.Services.Tmdb.FakeTmdbClient;
using static AnimeTracker.Api.Tests.Services.Tmdb.TmdbTestData;
using static AnimeTracker.Api.Tests.Services.Wrapped.WrappedKit;

namespace AnimeTracker.Api.Tests.Services.Wrapped;

// The follow-up that fetches the TMDB sets a story could use and that were never fetched
// (redesign-wrapped-data tasks.md 5.2, design.md D10; spec tmdb-artwork "A Wrapped fetches the
// TMDB sets it never had", "A Wrapped keeps to a pace TMDB allows", "A Wrapped doesn't refresh
// stored sets"): the real story and artwork services over one database, and a TMDB client that
// counts its requests and answers them when the test says so.
public class WrappedPicturesFetchTests
{
    private static DbContextOptions<AnimeTrackerDbContext> CreateOptions(params IInterceptor[] interceptors) =>
        new DbContextOptionsBuilder<AnimeTrackerDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(interceptors)
            .Options;

    // One browser's request: a scope of its own, on the gate and the pacer the whole app shares.
    private static async Task<int> FetchAsync(
        DbContextOptions<AnimeTrackerDbContext> options, FakeTmdbClient client, string apiKey = "test-key",
        TmdbRequestPacer? pacer = null, RefreshGate? gate = null, WrappedScoreVisibility? scores = null,
        CancellationToken ct = default)
    {
        using var db = new AnimeTrackerDbContext(options);
        return await StoryServiceOver(db, artwork: ArtworkService(db, client, apiKey, gate, pacer: pacer))
            .FetchPicturesAsync(2026, scores ?? ScoresHidden, ct);
    }

    private static async Task<WrappedStoryDto> StoryAsync(DbContextOptions<AnimeTrackerDbContext> options)
    {
        using var db = new AnimeTrackerDbContext(options);
        return await StoryServiceOver(db).GetStoryAsync(2026, ScoresHidden);
    }

    // --- Lists ---

    private static AnimeIdMapping Mapping(int animeId, int? tvId = null, int? season = null, int? movieId = null) => new()
    {
        AnimeId = animeId, TmdbTvId = tvId, TmdbSeasonNumber = season, TmdbMovieIds = movieId is { } id ? [id] : [], ImdbIds = [],
    };

    private static TmdbSetKey FilmOf(int animeId) => TmdbSetKey.Movie(5000 + animeId);

    private static TmdbSetKey[] ShowAndSeasonOf(int animeId) => [TmdbSetKey.Tv(1000 + animeId), TmdbSetKey.Season(1000 + animeId, 1)];

    // Anime 1 to count, each finished in the period with a film of its own at TMDB, the first
    // with the most time and so on down: count sets, in the order of the ids.
    private static async Task SeedFilmsAsync(DbContextOptions<AnimeTrackerDbContext> options, int count)
    {
        using var db = new AnimeTrackerDbContext(options);
        db.AnimeIdMappings.AddRange(Enumerable.Range(1, count).Select(id => Mapping(id, movieId: 5000 + id)));
        await SeedAsync(db, Enumerable.Range(1, count).Select(id => Finished(Anime(id, durationSeconds: 3000 - id), null)));
    }

    // 340 sets. Two each of 1, the top show, 2, the hottest take, 3 to 6, the season favourites
    // from winter to fall, and 7, the series with the most time. Then a film each of 8 to 333,
    // which answer nothing, by their time.
    private static async Task<List<TmdbSetKey>> SeedAVeryLargeYearAsync(DbContextOptions<AnimeTrackerDbContext> options)
    {
        (int My, double Mal)[] ordinary =
            [(7, 7.4), (7, 7.6), (8, 8.0), (8, 7.8), (6, 7.0), (6, 7.2), (7, 7.5), (8, 8.1), (7, 7.3), (6, 6.9)];
        using var db = new AnimeTrackerDbContext(options);
        db.AnimeIdMappings.AddRange(Enumerable.Range(1, 7).Select(id => Mapping(id, tvId: 1000 + id, season: 1)));
        db.AnimeIdMappings.AddRange(Enumerable.Range(8, 326).Select(id => Mapping(id, movieId: 5000 + id)));
        await SeedAsync(db,
        [
            Finished(Anime(1), 10),
            Finished(Anime(2, malScore: 8.9), 1),
            .. Enumerable.Range(0, 4).Select(season => Finished(Anime(3 + season, airedFrom: new DateOnly(2026, 1 + (3 * season), 8)), 9)),
            Finished(Anime(7, totalEpisodes: 200), null),
            .. Enumerable.Range(8, 326).Select(id => Finished(
                Anime(id, durationSeconds: 3000 - id, malScore: id < 18 ? ordinary[id - 8].Mal : null), id < 18 ? ordinary[id - 8].My : null)),
        ]);
        return [.. Enumerable.Range(1, 7).SelectMany(ShowAndSeasonOf), .. Enumerable.Range(8, 326).Select(FilmOf)];
    }

    // --- TMDB, held back ---

    // Each request waits for the test to answer it, and is noted with the time it started.
    private sealed class HeldTmdb
    {
        private readonly SkippingClock _clock;
        private readonly object _lock = new();
        private readonly List<(TmdbSetKey Key, TaskCompletionSource Answered)> _requests = [];
        private readonly SemaphoreSlim _came = new(0);
        private int _underWay;
        private bool _answersByItself;

        public HeldTmdb(SkippingClock? clock = null)
        {
            _clock = clock ?? new SkippingClock();
            Client = new FakeTmdbClient { BeforeAnswer = HoldAsync };
        }

        public FakeTmdbClient Client { get; }
        public List<TimeSpan> Starts { get; } = [];
        public int MostUnderWay { get; private set; }

        private async Task HoldAsync(TmdbSetKey key)
        {
            var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            bool byItself;
            lock (_lock)
            {
                _requests.Add((key, answered));
                Starts.Add(_clock.Elapsed);
                MostUnderWay = Math.Max(MostUnderWay, ++_underWay);
                byItself = _answersByItself;
            }

            _came.Release();
            await (byItself ? Task.Delay(2) : answered.Task);
            lock (_lock)
                _underWay--;
        }

        /// <summary>Waits until so many requests have been made in all.</summary>
        public async Task MadeAsync(int requests)
        {
            while (true)
            {
                lock (_lock)
                {
                    if (_requests.Count >= requests)
                        return;
                }

                Assert.True(await _came.WaitAsync(TimeSpan.FromSeconds(5)), $"Request {requests} was never made.");
            }
        }

        public void Answer(int request, bool fails = false)
        {
            lock (_lock)
            {
                if (fails)
                    Client.Serve(_requests[request].Key, new TmdbImagesResult.Failed());
                _requests[request].Answered.SetResult();
            }
        }

        /// <summary>Answers what is under way, and from now on every request a moment after it
        /// came.</summary>
        public void AnswerTheRest()
        {
            lock (_lock)
            {
                _answersByItself = true;
                foreach (var (_, answered) in _requests)
                    answered.TrySetResult();
            }
        }
    }

    // Answers the requests six at a time, each six once all of them are under way.
    private static async Task<int> AnswerInSixesAsync(HeldTmdb tmdb, Task<int> fetch, int requests, Action? whileUnderWay = null)
    {
        for (var answered = 0; answered < requests; answered += 6)
        {
            await tmdb.MadeAsync(answered + 6);
            whileUnderWay?.Invoke();
            for (var i = answered; i < answered + 6; i++)
                tmdb.Answer(i);
        }

        tmdb.AnswerTheRest(); // there is none, if only so many are made
        return await fetch;
    }

    // --- How many, and which first ---

    [Fact]
    public async Task AVeryLargeYearGetsThreeHundredSetsTheMostNeededFirstAndTheRestNextTime()
    {
        var options = CreateOptions();
        var inOrder = await SeedAVeryLargeYearAsync(options);
        Assert.Equal(340, inOrder.Count);
        Assert.Equal(340, (await StoryAsync(options)).PicturesToFetch);
        var tmdb = new HeldTmdb();

        var remaining = await AnswerInSixesAsync(tmdb, FetchAsync(options, tmdb.Client), requests: 300);

        Assert.Equal(40, remaining);
        Assert.Equal(300, tmdb.Client.Calls.Count);
        // The six under way at a time are always the next six: the top show's, the take's and
        // the season favourites' are the first twelve.
        for (var i = 0; i < 300; i += 6)
            Assert.Equal(inOrder.Skip(i).Take(6).ToHashSet(), tmdb.Client.Calls.Skip(i).Take(6).ToHashSet());
        Assert.Equal(40, (await StoryAsync(options)).PicturesToFetch);

        tmdb.AnswerTheRest();
        Assert.Equal(0, await FetchAsync(options, tmdb.Client));
        Assert.Equal(340, tmdb.Client.Calls.Count);
        Assert.Equal(inOrder.Skip(300).ToHashSet(), tmdb.Client.Calls.Skip(300).ToHashSet());
        Assert.Equal(0, (await StoryAsync(options)).PicturesToFetch);
    }

    [Fact]
    public async Task TheStoryAskedForAgainGivesThePicturesFetched()
    {
        var options = CreateOptions();
        using (var db = new AnimeTrackerDbContext(options))
        {
            db.AnimeIdMappings.AddRange(Mapping(1, tvId: 1001, season: 1), Mapping(2, movieId: 5002));
            await SeedAsync(db, [Finished(Anime(1), 9), Finished(Anime(2, totalEpisodes: 2), null)]);
        }

        var client = new FakeTmdbClient()
            .Serve(TmdbSetKey.Tv(1001), [Image("/show.jpg")], [Image("/wide.jpg", null, 3840, 2160)])
            .Serve(TmdbSetKey.Season(1001, 1), [Image("/season.jpg")])
            .Serve(FilmOf(2), new TmdbImagesResult.NotFound());
        var before = await StoryAsync(options);

        var remaining = await FetchAsync(options, client);

        var after = await StoryAsync(options);
        Assert.Equal((3, 0, 0), (before.PicturesToFetch, remaining, after.PicturesToFetch));
        Assert.Empty(before.Anime.SelectMany(a => a.OtherPictures.Concat(a.Landscapes.Select(l => l.Url))));
        var answer = after.Anime.Single(a => a.AnimeId == 1);
        Assert.Equal([$"{ImageBase}/season.jpg", $"{ImageBase}/show.jpg"], answer.OtherPictures);
        Assert.Equal([new($"{ImageBase}/wide.jpg", 3840)], answer.Landscapes);

        // One TMDB doesn't know is answered too, and nothing is asked for twice.
        Assert.Equal(0, await FetchAsync(options, client));
        Assert.Equal(3, client.Calls.Count);
    }

    // The hottest take needs its season's posters, and which anime that is, if any, depends on
    // which of MyAnimeList's scores may be shown.
    [Theory]
    [InlineData(true, true, 12)]
    [InlineData(false, true, 11)]
    [InlineData(true, false, null)]
    public async Task TheSetsAreThoseOfTheStoryAsItIsTold(bool hidden, bool completedShown, int? take)
    {
        (int My, double Mal)[] ordinary =
            [(7, 7.4), (7, 7.6), (8, 8.0), (8, 7.8), (6, 7.0), (6, 7.2), (7, 7.5), (8, 8.1), (7, 7.3), (6, 6.9)];
        var options = CreateOptions();
        using (var db = new AnimeTrackerDbContext(options))
        {
            db.AnimeIdMappings.AddRange(Mapping(11, tvId: 1011, season: 1), Mapping(12, tvId: 1012, season: 1));
            await SeedAsync(
                db,
                [
                    Finished(Anime(20, totalEpisodes: 100), 10),
                    .. ordinary.Select((s, i) => Finished(Anime(i + 1, malScore: s.Mal), s.My)),
                    // The hottest, but its MyAnimeList score is hidden until I finish it.
                    Entry(Anime(11, malScore: 8.9), 1, WatchStatus.Watching, episodesWatched: 3),
                    Entry(Anime(12, malScore: 8.7), 2, WatchStatus.Dropped, new DateOnly(2026, 5, 1)),
                ],
                // Another anime makes the busiest day, so nothing else needs either's posters.
                [Episodes(1, On(2026, 8, 1), 0, 6), Episodes(11, On(2026, 7, 30), 0, 3)]);
        }

        var client = new FakeTmdbClient();
        await FetchAsync(options, client, scores: new(hidden, completedShown));

        TmdbSetKey[] season = take is { } animeId ? [TmdbSetKey.Season(1000 + animeId, 1)] : [];
        Assert.Equal(
            [TmdbSetKey.Tv(1011), TmdbSetKey.Tv(1012), .. season],
            client.Calls.OrderBy(key => key.Scope).ThenBy(key => key.Id));
    }

    // --- The pace ---

    [Fact]
    public async Task NeverMoreThanSixAreUnderWayAndNeverMoreThanThirtyStartInASecond()
    {
        var options = CreateOptions();
        await SeedFilmsAsync(options, 300);
        var clock = new SkippingClock();
        var tmdb = new HeldTmdb(clock);

        var fetch = FetchAsync(options, tmdb.Client, pacer: new TmdbRequestPacer(clock));
        await tmdb.MadeAsync(6);
        await Task.Delay(100); // long enough for a seventh, were there one
        Assert.Equal(6, tmdb.Client.Calls.Count);
        // As long as TMDB takes for one, in the app's own log.
        var remaining = await AnswerInSixesAsync(
            tmdb, fetch, requests: 300, whileUnderWay: () => clock.Advance(TimeSpan.FromMilliseconds(170)));

        Assert.Equal((0, 300, 6), (remaining, tmdb.Client.Calls.Count, tmdb.MostUnderWay));
        Assert.All(Enumerable.Range(0, 270), i =>
            Assert.True(tmdb.Starts[i + 30] - tmdb.Starts[i] >= TimeSpan.FromSeconds(1), $"31 started within a second of request {i}"));
        // Six at a time would take 8.5 s, thirty a second make it ten.
        Assert.Equal(TimeSpan.FromSeconds(9.68), tmdb.Starts[^1]);
    }

    [Fact]
    public async Task OnlyTheRequestsOverlap()
    {
        var turns = new DatabaseTurns();
        var options = CreateOptions(turns);
        await SeedFilmsAsync(options, 18);
        var tmdb = new HeldTmdb();

        var remaining = await AnswerInSixesAsync(tmdb, FetchAsync(options, tmdb.Client), requests: 18);

        // The seed's own save, and one of each set.
        Assert.Equal((0, 19, 1), (remaining, turns.Saves, turns.MostAtOnce));
    }

    // Makes every save last a moment, and counts how many are at it at once.
    private sealed class DatabaseTurns : SaveChangesInterceptor
    {
        private readonly object _lock = new();
        private int _now;

        public int Saves { get; private set; }
        public int MostAtOnce { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            lock (_lock)
            {
                Saves++;
                MostAtOnce = Math.Max(MostAtOnce, ++_now);
            }

            await Task.Delay(5, CancellationToken.None);
            lock (_lock)
                _now--;
            return result;
        }
    }

    // --- When TMDB fails ---

    [Fact]
    public async Task FiveFailuresInARowEndIt()
    {
        var options = CreateOptions();
        await SeedFilmsAsync(options, 60);
        var tmdb = new HeldTmdb();

        var fetch = FetchAsync(options, tmdb.Client);
        for (var i = 0; i < 4; i++)
        {
            await tmdb.MadeAsync(6 + i);
            tmdb.Answer(i, fails: true);
        }

        await tmdb.MadeAsync(10); // four failures don't end it
        for (var i = 4; i < 10; i++)
            tmdb.Answer(i, fails: true);
        tmdb.AnswerTheRest();

        // Those under way when the fifth failed were the last.
        Assert.Equal(60, await fetch);
        Assert.Equal(10, tmdb.Client.Calls.Count);
        Assert.Equal(60, (await StoryAsync(options)).PicturesToFetch);
    }

    [Fact]
    public async Task FailuresWithAnAnswerBetweenThemDontEndIt()
    {
        var options = CreateOptions();
        await SeedFilmsAsync(options, 60);
        var tmdb = new HeldTmdb();

        var fetch = FetchAsync(options, tmdb.Client);
        for (var i = 0; i < 25; i++)
        {
            await tmdb.MadeAsync(6 + i);
            tmdb.Answer(i, fails: i % 5 != 4); // four in a row, then an answer, five times over
        }

        await tmdb.MadeAsync(6 + 25);
        tmdb.AnswerTheRest();

        Assert.Equal(20, await fetch);
        Assert.Equal(60, tmdb.Client.Calls.Count);
    }

    [Fact]
    public async Task ASetWhoseRequestFailedStaysNeverFetchedAndIsAskedForNextTime()
    {
        var options = CreateOptions();
        await SeedFilmsAsync(options, 3);
        var client = new FakeTmdbClient()
            .Serve(FilmOf(1), [Image("/one.jpg")])
            .Serve(FilmOf(2), new TmdbImagesResult.Failed());

        var remaining = await FetchAsync(options, client);

        using (var db = new AnimeTrackerDbContext(options))
            Assert.Equal([5001, 5003], (await db.TmdbMovieImageSets.Select(set => set.MovieId).ToListAsync()).Order());
        Assert.Equal((1, 1), (remaining, (await StoryAsync(options)).PicturesToFetch));

        client.Serve(FilmOf(2), [Image("/two.jpg")]);
        Assert.Equal(0, await FetchAsync(options, client));
        Assert.Equal([FilmOf(2)], client.Calls.Skip(3));
        Assert.Equal(0, (await StoryAsync(options)).PicturesToFetch);
    }

    // --- When there is nothing to ask ---

    [Fact]
    public async Task ASetStoredLongAgoIsLeftAsItIs()
    {
        var options = CreateOptions();
        using (var db = new AnimeTrackerDbContext(options))
        {
            db.AnimeIdMappings.AddRange(Mapping(1, tvId: 1001, season: 1), Mapping(2, movieId: 5002));
            db.TmdbTvImageSets.Add(TvSet(1001, TimeSpan.FromDays(60), Poster("/show.jpg", "ja"), Backdrop("/wide.jpg", null)));
            db.TmdbSeasonImageSets.Add(SeasonSet(1001, 1, TimeSpan.FromDays(149), Poster("/season.jpg", "ja")));
            db.TmdbMovieImageSets.Add(MovieSet(5002, TimeSpan.FromDays(60))); // TMDB had nothing then
            await SeedAsync(db, [Finished(Anime(1), 9), Finished(Anime(2, totalEpisodes: 2), null)]);
        }

        var before = await StoryAsync(options);
        var client = new FakeTmdbClient();

        Assert.Equal(0, before.PicturesToFetch);
        Assert.Equal(0, await FetchAsync(options, client));
        Assert.Empty(client.Calls);
        // And its pictures are used.
        var answer = before.Anime.Single(a => a.AnimeId == 1);
        Assert.Equal((2, 1), (answer.OtherPictures.Count, answer.Landscapes.Count));
    }

    [Fact]
    public async Task WithoutAKeyNothingIsAskedForAndNothingRemains()
    {
        var options = CreateOptions();
        await SeedFilmsAsync(options, 3);
        var client = new FakeTmdbClient();

        Assert.Equal(0, await FetchAsync(options, client, apiKey: ""));

        using var db = new AnimeTrackerDbContext(options);
        var artwork = ArtworkService(db, client, apiKey: "");
        Assert.Equal(0, (await StoryServiceOver(db, artwork: artwork).GetStoryAsync(2026, ScoresHidden)).PicturesToFetch);
        // Nor would anything be if there were a set to ask for.
        Assert.Equal(0, await artwork.FetchNeverFetchedAsync([FilmOf(1)], budget: 300));
        Assert.Empty(client.Calls);
        Assert.Empty(db.TmdbMovieImageSets);
    }

    [Fact]
    public async Task AYearWithNothingWatchedAsksForNothing()
    {
        var options = CreateOptions();
        using (var db = new AnimeTrackerDbContext(options))
        {
            db.AnimeIdMappings.Add(Mapping(1, movieId: 5001));
            await SeedAsync(db, [Entry(Anime(1, airedFrom: new DateOnly(2026, 1, 8)), 9, WatchStatus.Completed, new DateOnly(2027, 1, 1))]);
        }

        var client = new FakeTmdbClient();

        Assert.Equal(0, await FetchAsync(options, client));
        Assert.Empty(client.Calls);
    }

    // --- Two at once, and one that leaves ---

    [Fact]
    public async Task TwoCallsAtOnceMakeOneRequestPerSetAndShareOnePace()
    {
        var options = CreateOptions();
        await SeedFilmsAsync(options, 60);
        var (gate, pacer) = (new RefreshGate(), new TmdbRequestPacer(new SkippingClock()));
        var tmdb = new HeldTmdb();

        var first = FetchAsync(options, tmdb.Client, pacer: pacer, gate: gate);
        await tmdb.MadeAsync(6);
        var second = FetchAsync(options, tmdb.Client, pacer: pacer, gate: gate);
        await Task.Delay(200); // long enough for the second to reach the sets the first is at
        Assert.Equal(6, tmdb.Client.Calls.Count);
        tmdb.AnswerTheRest();

        Assert.Equal((0, 0), (await first, await second));
        Assert.Equal(60, tmdb.Client.Calls.Count);
        Assert.Equal(60, tmdb.Client.Calls.Distinct().Count());
        Assert.Equal(6, tmdb.MostUnderWay);
    }

    [Fact]
    public async Task WhenTheBrowserLeavesNothingMoreIsAskedForAndWhatIsStoredStays()
    {
        var options = CreateOptions();
        await SeedFilmsAsync(options, 60);
        var tmdb = new HeldTmdb();
        using var left = new CancellationTokenSource();

        var fetch = FetchAsync(options, tmdb.Client, ct: left.Token);
        await tmdb.MadeAsync(6);
        tmdb.Answer(0);
        await tmdb.MadeAsync(7);
        left.Cancel();
        tmdb.AnswerTheRest();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fetch);
        Assert.Equal(7, tmdb.Client.Calls.Count);
        Assert.Equal(59, (await StoryAsync(options)).PicturesToFetch);
    }
}
