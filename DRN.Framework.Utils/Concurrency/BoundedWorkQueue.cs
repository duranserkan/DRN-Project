using System.Threading.Channels;

namespace DRN.Framework.Utils.Concurrency;

/// <summary>A single-consumer, in-memory queue with a shared limit for pending and active work.</summary>
public sealed class BoundedWorkQueue<T>(int capacity)
{
    private readonly Channel<T> _channel = Channel.CreateBounded<T>(new BoundedChannelOptions(capacity) { SingleReader = true });
    private int _available = capacity;
    private int _running;
    private Task _timeoutReport = Task.CompletedTask;
    private bool _completed;
    private readonly Action<T>? _onReleased;

    internal BoundedWorkQueue(int capacity, Action<T> onReleased) : this(capacity) => _onReleased = onReleased;

    /// <summary>Accepts an item immediately when a slot is available and the writer is open.</summary>
    public bool TryEnqueue(T item) => TryEnqueue(item, static value => value);

    /// <summary>Reserves capacity before calling the factory on the producer's thread.</summary>
    public bool TryEnqueue<TState>(TState state, Func<TState, T> createItem)
    {
        ArgumentNullException.ThrowIfNull(createItem);
        if (Volatile.Read(ref _completed) || !TryReserveSlot()) return false;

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
        var available = Volatile.Read(ref _available);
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
    public Task RunAsync(Func<T, CancellationToken, Task> handle, TimeSpan timeout,
        Func<T, TimeoutException, Task>? onTimeout = null, CancellationToken cancellationToken = default) =>
        RunCoreAsync(handle, timeout, onTimeout, null, cancellationToken);

    // Hosting coalesces timeout warnings while its diagnostic sink is busy.
    internal Task RunWithIsolatedTimeoutsAsync(Func<T, CancellationToken, Task> handle, TimeSpan timeout,
        Func<T, TimeoutException, Task> reportTimeout, CancellationToken cancellationToken) =>
        RunCoreAsync(handle, timeout, null, reportTimeout, cancellationToken);

    private async Task RunCoreAsync(Func<T, CancellationToken, Task> handle, TimeSpan timeout,
        Func<T, TimeoutException, Task>? onTimeout, Func<T, TimeoutException, Task>? isolatedTimeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (timeout != Timeout.InfiniteTimeSpan && timeout.TotalMilliseconds is < 1 or > uint.MaxValue - 1L)
            throw new ArgumentOutOfRangeException(nameof(timeout));
        if (!LockUtils.TryClaimLock(ref _running))
            throw new InvalidOperationException("The queue already has an active consumer.");

        try
        {
            var reader = _channel.Reader;
            var hasDeadline = timeout != Timeout.InfiniteTimeSpan;
            var canCancel = hasDeadline || cancellationToken.CanBeCanceled;
            while (await reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!reader.TryRead(out var item)) break;

                    var cancellation = canCancel ? new CancellationTokenSource() : null;
                    var work = StartItem(item, handle, cancellation?.Token ?? CancellationToken.None);
                    TimeoutException? deadline = null;
                    try
                    {
                        await (canCancel ? work.WaitAsync(timeout, cancellationToken) : work).ConfigureAwait(false);
                    }
                    catch (TimeoutException ex) when (hasDeadline && !ReferenceEquals(work.Exception?.InnerException, ex))
                    {
                        // WaitAsync also propagates the handler's own exception.
                        deadline = ex;
                        if (isolatedTimeout != null && _timeoutReport.IsCompleted)
                            _timeoutReport = ReportTimeoutAsync(isolatedTimeout, item, ex);
                    }
                    finally
                    {
                        _ = ReleaseWhenFinishedAsync(item, work, cancellation, deadline != null);
                    }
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

    private static async Task ReportTimeoutAsync(Func<T, TimeoutException, Task> report, T item, TimeoutException deadline) =>
        await Task.Run(() => report(item, deadline)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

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
