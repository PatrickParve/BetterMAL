namespace AnimeTracker.Api.Tests.Services.Tmdb;

/// <summary>A clock that skips every wait: one ends at once, and the clock has moved on by as
/// much. Otherwise it moves only when a test moves it, so what keeps a pace can be timed to the
/// millisecond without sitting through it.</summary>
internal sealed class SkippingClock : TimeProvider
{
    private long _ticks;

    /// <summary>How far the clock has moved since it was made.</summary>
    public TimeSpan Elapsed => TimeSpan.FromTicks(Interlocked.Read(ref _ticks));

    /// <summary>Off, a wait goes on until it is cancelled.</summary>
    public bool Skips { get; set; } = true;

    public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Interlocked.Read(ref _ticks);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        if (Skips)
        {
            Advance(dueTime);
            callback(state);
        }

        return new Timer();
    }

    private sealed class Timer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => false;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
