using AnimeTracker.Api.Services.Tmdb;

namespace AnimeTracker.Api.Tests.Services.Tmdb;

// TmdbRequestPacer on its own (redesign-wrapped-data tasks.md 5.2, design.md D10; spec
// tmdb-artwork "A Wrapped keeps to a pace TMDB allows"): at most six requests under way, at
// most thirty started in any second. Timed on a clock that skips its waits.
public class TmdbRequestPacerTests
{
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

    [Fact]
    public async Task ASeventhRequestWaitsForOneOfTheSixUnderWayToEnd()
    {
        var pacer = new TmdbRequestPacer(new SkippingClock());
        var answers = Enumerable.Range(0, 7).Select(_ => new TaskCompletionSource<int>()).ToList();
        var seventhStarted = new TaskCompletionSource();
        var started = new List<int>();

        var requests = Enumerable.Range(0, 7)
            .Select(i => pacer.RunAsync(() =>
            {
                started.Add(i);
                if (i == 6)
                    seventhStarted.SetResult();
                return answers[i].Task;
            }))
            .ToList();

        Assert.Equal([0, 1, 2, 3, 4, 5], started);
        await Task.Delay(50);
        Assert.False(seventhStarted.Task.IsCompleted);

        answers[2].SetResult(42);
        Assert.Equal(42, await requests[2]);
        await seventhStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task EachStartsOnceTheThirtiethBeforeItIsASecondOldAndNoLater()
    {
        var clock = new SkippingClock();
        var pacer = new TmdbRequestPacer(clock);
        var starts = new List<TimeSpan>();

        for (var i = 0; i < 200; i++)
        {
            var asked = clock.Elapsed;
            await pacer.RunAsync(() =>
            {
                starts.Add(clock.Elapsed);
                return Task.FromResult(0);
            });

            // Never thirty-one in a second, and nothing waited longer than that takes.
            var allowed = i < 30 ? TimeSpan.Zero : starts[i - 30] + Second;
            Assert.Equal(asked > allowed ? asked : allowed, starts[i]);

            // Requests that come unevenly: 0, 20, 40 and now and then 900 milliseconds apart.
            clock.Advance(TimeSpan.FromMilliseconds(i % 50 == 49 ? 900 : i % 3 * 20));
        }

        Assert.Contains(Enumerable.Range(30, 170), i => starts[i] == starts[i - 30] + Second); // some did wait
        Assert.Contains(Enumerable.Range(30, 170), i => starts[i] > starts[i - 30] + Second);  // and some didn't have to
    }

    [Fact]
    public async Task ManyThreadsAskingAtOnceKeepThePaceToo()
    {
        var clock = new SkippingClock();
        var pacer = new TmdbRequestPacer(clock);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            for (var i = 0; i < 1500; i++)
                await pacer.RunAsync(() => Task.FromResult(0));
        }))).WaitAsync(TimeSpan.FromSeconds(20));

        // 12,000 requests, the first thirty of them at once.
        Assert.Equal(TimeSpan.FromSeconds(399), clock.Elapsed);
    }

    [Fact]
    public async Task AWaitOfAFractionOfAMillisecondIsRoundedUp()
    {
        var clock = new SkippingClock();
        var pacer = new TmdbRequestPacer(clock);
        var starts = new List<TimeSpan>();

        // On another thread, since rounded down it would wait for nothing over and over.
        await Task.Run(async () =>
        {
            for (var i = 0; i < 31; i++)
            {
                await pacer.RunAsync(() =>
                {
                    starts.Add(clock.Elapsed);
                    return Task.FromResult(0);
                });
                clock.Advance(TimeSpan.FromMicroseconds(10.3));
            }
        }).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.InRange(starts[30], Second, Second + TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public async Task ARequestThatFailsOrIsCancelledGivesItsPlaceBack()
    {
        var clock = new SkippingClock();
        var pacer = new TmdbRequestPacer(clock);

        for (var i = 0; i < 30; i++)
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => pacer.RunAsync<int>(() => throw new InvalidOperationException("No answer.")).WaitAsync(TimeSpan.FromSeconds(5)));

        // Thirty have started, so these wait for their start, and are cancelled there.
        clock.Skips = false;
        for (var i = 0; i < 7; i++)
        {
            using var cancel = new CancellationTokenSource();
            var waiting = pacer.RunAsync(() => Task.FromResult(0), cancel.Token);
            Assert.False(waiting.IsCompleted);
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        }

        clock.Skips = true;
        Assert.Equal(7, await pacer.RunAsync(() => Task.FromResult(7)).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(Second, clock.Elapsed);
    }
}
