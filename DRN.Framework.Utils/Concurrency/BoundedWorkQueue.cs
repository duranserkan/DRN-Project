using System.Threading.Channels;

namespace DRN.Framework.Utils.Concurrency;

/// <summary>A single-consumer, in-memory queue with a shared limit for pending and active work.</summary>
public sealed class BoundedWorkQueue<T>(int capacity)
{
    private readonly Channel<T> _channel = Channel.CreateBounded<T>(new BoundedChannelOptions(capacity) { SingleReader = true });
    private int _available = capacity;
    private int _running;
    private bool _completed;
    private readonly Action<T>? _onReleased;

    internal BoundedWorkQueue(int capacity, Action<T> onReleased) : this(capacity) => _onReleased = onReleased;

    internal int AvailableSlots => Volatile.Read(ref _available);
    internal bool IsClosed => Volatile.Read(ref _completed);
    internal bool CanEnqueue => !IsClosed && AvailableSlots > 0;

    // A producer that must await a write before constructing the item keeps its slot across the await.
    internal Reservation? TryReserve() => TryReserveSlot() ? new Reservation(this) : null;

    internal sealed class Reservation(BoundedWorkQueue<T> queue) : IDisposable
    {
        private BoundedWorkQueue<T>? _owner = queue;

        internal bool TryEnqueue(T item) =>
            Interlocked.Exchange(ref _owner, null)?.TryWriteReserved(item, static value => value) == true;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _owner, null) is { } owner)
                Interlocked.Increment(ref owner._available);
        }
    }

    /// <summary>Accepts an item immediately when a slot is available and the writer is open.</summary>
    public bool TryEnqueue(T item) => TryEnqueue(item, static value => value);

    /// <summary>Reserves capacity before calling the factory on the producer's thread.</summary>
    public bool TryEnqueue<TState>(TState state, Func<TState, T> createItem)
    {
        ArgumentNullException.ThrowIfNull(createItem);
        return TryReserveSlot() && TryWriteReserved(state, createItem);
    }

    private bool TryWriteReserved<TState>(TState state, Func<TState, T> createItem)
    {
        var accepted = false;
        try
        {
            accepted = _channel.Writer.TryWrite(createItem(state));
            return accepted;
        }
        finally
        {
            if (!accepted) Interlocked.Increment(ref _available);
        }
    }

    private bool TryReserveSlot()
    {
        if (Volatile.Read(ref _completed)) return false;
        var available = AvailableSlots;
        while (available > 0)
        {
            var previous = Interlocked.CompareExchange(ref _available, available - 1, available);
            if (previous == available) return true;
            available = previous;
        }
        return false;
    }

    /// <summary>Closes admission. The consumer can drain all accepted items.</summary>
    public void Complete()
    {
        Volatile.Write(ref _completed, true);
        _channel.Writer.TryComplete();
    }

    /// <summary>
    /// Processes items in FIFO order. A deadline requests cancellation and allows the next item to start.
    /// A timed-out or canceled handler retains its slot until its work and cancellation callbacks finish.
    /// Handler failures observed during the wait and exceptions from the timeout observer propagate to the caller.
    /// The consumer waits for the timeout observer to return even if <paramref name="cancellationToken"/> is canceled.
    /// Buffered items remain available to a later consumer.
    /// </summary>
    public async Task RunAsync(Func<T, CancellationToken, Task> handle, TimeSpan timeout,
        Func<T, TimeoutException, Task>? onTimeout = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (timeout != Timeout.InfiniteTimeSpan && timeout.TotalMilliseconds is < 1 or > uint.MaxValue - 1L)
            throw new ArgumentOutOfRangeException(nameof(timeout));
        if (!LockUtils.TryClaimLock(ref _running))
            throw new InvalidOperationException("The queue already has an active consumer.");

        try
        {
            var reader = _channel.Reader;
            while (await reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!reader.TryRead(out var item)) break;

                    var deadline = await ProcessItemAsync(item, handle, timeout, cancellationToken).ConfigureAwait(false);
                    if (deadline != null && onTimeout != null)
                        await onTimeout(item, deadline).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            LockUtils.ReleaseLock(ref _running);
        }
    }

    // Isolate each invocation because a handler can block before returning its task.
    private static Task StartItem(T item, Func<T, CancellationToken, Task> handle, CancellationToken token) =>
        Task.Run(() => handle(item, token), token);

    private async Task<TimeoutException?> ProcessItemAsync(T item, Func<T, CancellationToken, Task> handle,
        TimeSpan timeout, CancellationToken cancellationToken)
    {
        var hasDeadline = timeout != Timeout.InfiniteTimeSpan;
        var cancellation = hasDeadline || cancellationToken.CanBeCanceled ? new CancellationTokenSource() : null;
        var work = StartItem(item, handle, cancellation?.Token ?? CancellationToken.None);
        TimeoutException? deadline = null;
        try
        {
            await (cancellation == null ? work : work.WaitAsync(timeout, cancellationToken)).ConfigureAwait(false);
        }
        catch (TimeoutException ex) when (hasDeadline && !ReferenceEquals(work.Exception?.InnerException, ex))
        {
            // WaitAsync also propagates the handler's own exception.
            deadline = ex;
        }
        finally
        {
            _ = ReleaseWhenFinishedAsync(item, work, cancellation, deadline != null);
        }
        return deadline;
    }

    private async Task ReleaseWhenFinishedAsync(T item, Task work, CancellationTokenSource? cancellation, bool deadlineReached)
    {
        try
        {
            await FinishWorkAsync(work, cancellation, deadlineReached).ConfigureAwait(false);
        }
        finally
        {
            ReleaseSlot(item);
        }
    }

    internal static async Task FinishWorkAsync(Task work, CancellationTokenSource? cancellation, bool deadlineReached)
    {
        using (cancellation)
        {
            // A handler can finish after WaitAsync times out but before cleanup starts.
            if (cancellation != null && (deadlineReached || !work.IsCompleted))
                await cancellation.CancelAsync().ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private void ReleaseSlot(T item)
    {
        try { _onReleased?.Invoke(item); }
        finally { Interlocked.Increment(ref _available); }
    }
}
