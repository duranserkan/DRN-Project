namespace DRN.Test.Utils.Testing;

public sealed class TestTimeProvider(DateTimeOffset start) : TimeProvider
{
    private long _elapsed;
    private int _timestampCalls;

    public TestTimeProvider() : this(DateTimeOffset.UnixEpoch) { }
    public int TimestampCalls => Volatile.Read(ref _timestampCalls);
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public DateTimeOffset UtcNow
    {
        get => start.AddTicks(Interlocked.Read(ref _elapsed));
        set => Interlocked.Exchange(ref _elapsed, (value - start).Ticks);
    }

    public override DateTimeOffset GetUtcNow() => UtcNow;

    public override long GetTimestamp()
    {
        Interlocked.Increment(ref _timestampCalls);
        return Interlocked.Read(ref _elapsed);
    }

    public void Advance(TimeSpan interval) => Interlocked.Add(ref _elapsed, interval.Ticks);
}
