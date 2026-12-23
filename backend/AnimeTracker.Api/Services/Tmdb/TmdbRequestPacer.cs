namespace AnimeTracker.Api.Services.Tmdb;

/// <summary>The pace every request to TMDB keeps (redesign-wrapped-data design.md D10): at
/// most <see cref="MostUnderWay"/> at once, and at most <see cref="MostPerSecond"/> started in
/// any second. TMDB allows "somewhere in the 40 requests per second range". It is there for a
/// year's Wrapped, which can ask for hundreds. A page asks for a few, one after another. There
/// is one pace for the whole app, so two Wrappeds opened together keep to it as well. The one
/// retry <see cref="TmdbClient"/> makes when TMDB says it was too much keeps its request's
/// place and isn't counted as a start.</summary>
public class TmdbRequestPacer(TimeProvider? clock = null)
{
    public const int MostUnderWay = 6;
    public const int MostPerSecond = 30;

    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

    // Its timestamps and not its date, which can be set back.
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly SemaphoreSlim _underWay = new(MostUnderWay);
    private readonly SemaphoreSlim _nextStart = new(1, 1);

    // When the last requests started, the oldest first, as many as may start in a second.
    private readonly Queue<long> _starts = new();

    /// <summary>Makes the request as soon as the pace allows, and returns its answer.</summary>
    public async Task<T> RunAsync<T>(Func<Task<T>> request, CancellationToken ct = default)
    {
        await _underWay.WaitAsync(ct);
        try
        {
            await WaitForAStartAsync(ct);
            return await request();
        }
        finally
        {
            _underWay.Release();
        }
    }

    // One may start once the one MostPerSecond before it did so a whole second ago.
    private async Task WaitForAStartAsync(CancellationToken ct)
    {
        await _nextStart.WaitAsync(ct);
        try
        {
            if (_starts.Count == MostPerSecond)
            {
                // A delay counts in whole milliseconds and can end a little early, so it is
                // rounded up and the time looked at again.
                while (Second - _clock.GetElapsedTime(_starts.Peek()) is var left && left > TimeSpan.Zero)
                    await Task.Delay(TimeSpan.FromMilliseconds(Math.Ceiling(left.TotalMilliseconds)), _clock, ct);
                _starts.Dequeue();
            }

            _starts.Enqueue(_clock.GetTimestamp());
        }
        finally
        {
            _nextStart.Release();
        }
    }
}
