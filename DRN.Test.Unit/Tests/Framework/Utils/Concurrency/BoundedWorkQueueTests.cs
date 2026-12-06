using DRN.Framework.Utils.Concurrency;

namespace DRN.Test.Unit.Tests.Framework.Utils.Concurrency;

public class BoundedWorkQueueTests
{
    [Fact]
    public async Task Concurrent_Producers_Should_Construct_Only_Items_That_Fit()
    {
        const int capacity = 8;
        var queue = new BoundedWorkQueue<int>(capacity);
        var constructed = 0;
        var accepted = 0;
        Func<int, int> createItem = value =>
        {
            Interlocked.Increment(ref constructed);
            return value;
        };
        Parallel.For(0, 64, item =>
        {
            if (queue.TryEnqueue(item, createItem)) Interlocked.Increment(ref accepted);
        });
        constructed.Should().Be(capacity);
        accepted.Should().Be(capacity);
        queue.Complete();
        var drained = new HashSet<int>();
        await queue.RunAsync((item, _) =>
        {
            drained.Add(item).Should().BeTrue();
            return Task.CompletedTask;
        }, Timeout.InfiniteTimeSpan);
        drained.Should().HaveCount(capacity);
    }

    [Fact]
    public async Task Active_And_Queued_Items_Should_Share_Capacity_And_Drain_In_Order()
    {
        var queue = new BoundedWorkQueue<int>(2);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var processed = new List<int>();
        queue.TryEnqueue(1).Should().BeTrue();
        queue.TryEnqueue(2).Should().BeTrue();

        var consumer = queue.RunAsync(async (item, _) =>
        {
            processed.Add(item);
            if (item == 1)
            {
                started.SetResult();
                await release.Task;
            }
            if (item == 2)
            {
                queue.TryEnqueue(3).Should().BeTrue();
                queue.Complete();
            }
        }, Timeout.InfiniteTimeSpan);

        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            queue.TryEnqueue(4, static _ => throw new InvalidOperationException("Full queue called the factory.")).Should().BeFalse();
            var secondConsumer = () => queue.RunAsync((_, _) => Task.CompletedTask, Timeout.InfiniteTimeSpan);
            await secondConsumer.Should().ThrowAsync<InvalidOperationException>();
        }
        finally
        {
            release.TrySetResult();
            await consumer.WaitAsync(TimeSpan.FromSeconds(5));
        }
        processed.Should().Equal(1, 2, 3);
        queue.TryEnqueue(4, static _ => throw new InvalidOperationException("Closed queue called the factory.")).Should().BeFalse();
    }

    [Fact]
    public async Task Deadline_Should_Cancel_The_Handler_And_Keep_Its_Slot_While_Processing_The_Next_Item()
    {
        var queue = new BoundedWorkQueue<int>(2);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var timedOut = new List<int>();
        queue.TryEnqueue(1).Should().BeTrue();
        queue.TryEnqueue(2).Should().BeTrue();

        var consumer = queue.RunAsync(async (item, token) =>
        {
            if (item == 1)
            {
                started.SetResult(token);
                await release.Task;
                return;
            }
            (await started.Task).IsCancellationRequested.Should().BeTrue();
            queue.TryEnqueue(3).Should().BeFalse();
            queue.Complete();
        }, TimeSpan.FromSeconds(1), (item, _) =>
        {
            timedOut.Add(item);
            return Task.CompletedTask;
        });

        try
        {
            await consumer.WaitAsync(TimeSpan.FromSeconds(5));
            timedOut.Should().Equal(1);
        }
        finally
        {
            release.TrySetResult();
            queue.Complete();
        }
    }

    [Fact]
    public async Task Deadline_Should_Cancel_Registered_Callbacks_Even_If_Work_Finished_Before_Cleanup()
    {
        using var cancellation = new CancellationTokenSource();
        var callbacks = 0;
        using var registration = cancellation.Token.Register(() => Interlocked.Increment(ref callbacks));

        await BoundedWorkQueue<int>.FinishWorkAsync(Task.CompletedTask, cancellation, deadlineReached: true);

        callbacks.Should().Be(1);
    }

    [Fact]
    public async Task Deadline_Should_Wait_For_Cancellation_Callbacks_Before_Releasing_Its_Slot()
    {
        var queue = new BoundedWorkQueue<int>(1);
        var callbackStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCallback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var onTimeoutObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timedOut = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handlerFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.TryEnqueue(1).Should().BeTrue();

        var consumer = queue.RunAsync(async (item, token) =>
        {
            if (item != 1) return;
            token.Register(() =>
            {
                callbackStarted.TrySetResult();
                releaseCallback.Task.Wait(TimeSpan.FromSeconds(5));
            });
            await timedOut.Task;
            handlerFinished.TrySetResult();
        }, TimeSpan.FromMilliseconds(50), (_, _) =>
        {
            onTimeoutObserved.TrySetResult();
            return Task.CompletedTask;
        });

        try
        {
            await Task.WhenAll(callbackStarted.Task, onTimeoutObserved.Task).WaitAsync(TimeSpan.FromSeconds(5));
            timedOut.TrySetResult();
            await handlerFinished.Task.WaitAsync(TimeSpan.FromSeconds(5));
            queue.TryEnqueue(2).Should().BeFalse();

            releaseCallback.TrySetResult();
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!queue.TryEnqueue(2)) await Task.Delay(10, limit.Token);
            queue.Complete();
            await consumer.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            timedOut.TrySetResult();
            releaseCallback.TrySetResult();
            queue.Complete();
        }
    }

    [Fact]
    public async Task Finished_Work_Should_Release_Its_Slot_While_Timeout_Diagnostics_Are_Pending()
    {
        var queue = new BoundedWorkQueue<int>(2);
        var diagnosticStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDiagnostic = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.TryEnqueue(1).Should().BeTrue();
        queue.TryEnqueue(2).Should().BeTrue();
        var consumer = queue.RunWithIsolatedTimeoutsAsync(async (item, token) =>
        {
            if (item == 1)
            {
                try { await Task.Delay(Timeout.Infinite, token); }
                finally { firstFinished.TrySetResult(); }
                return;
            }
            secondStarted.TrySetResult();
            await releaseSecond.Task;
        }, TimeSpan.FromSeconds(1), (_, _) =>
        {
            diagnosticStarted.TrySetResult();
            return releaseDiagnostic.Task;
        }, CancellationToken.None);
        try
        {
            await Task.WhenAll(diagnosticStarted.Task, firstFinished.Task, secondStarted.Task).WaitAsync(TimeSpan.FromSeconds(5));
            // The first handler's finally runs before the queue can observe its completion and release the slot.
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!queue.TryEnqueue(3)) await Task.Delay(10, limit.Token);
            queue.Complete();
            releaseSecond.TrySetResult();
            await consumer.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            releaseDiagnostic.TrySetResult();
            releaseSecond.TrySetResult();
            queue.Complete();
        }
    }

    [Fact]
    public async Task Concurrent_Timeouts_Should_Share_One_Warning_While_The_Reporter_Is_Busy()
    {
        var queue = new BoundedWorkQueue<int>(2);
        var warningStarted = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseWarning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reports = 0;
        queue.TryEnqueue(1).Should().BeTrue();
        var consumer = queue.RunWithIsolatedTimeoutsAsync((_, token) => Task.Delay(Timeout.Infinite, token),
            TimeSpan.FromMilliseconds(100), (item, _) =>
            {
                Interlocked.Increment(ref reports);
                warningStarted.TrySetResult(item);
                return releaseWarning.Task;
            }, CancellationToken.None);

        try
        {
            (await warningStarted.Task.WaitAsync(TimeSpan.FromSeconds(5))).Should().Be(1);
            queue.TryEnqueue(2).Should().BeTrue();
            queue.Complete();
            await consumer.WaitAsync(TimeSpan.FromSeconds(5));
            Volatile.Read(ref reports).Should().Be(1);
        }
        finally
        {
            releaseWarning.TrySetResult();
            queue.Complete();
        }
    }

    [Fact]
    public async Task Canceling_The_Consumer_Should_Leave_Buffered_Items_For_A_Later_Run()
    {
        var queue = new BoundedWorkQueue<int>(2);
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = new CancellationTokenSource();
        queue.TryEnqueue(1).Should().BeTrue();
        queue.TryEnqueue(2).Should().BeTrue();
        var consumer = queue.RunAsync((item, token) =>
        {
            item.Should().Be(1);
            started.SetResult(token);
            return release.Task;
        }, Timeout.InfiniteTimeSpan, cancellationToken: stop.Token);

        try
        {
            var activeToken = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await stop.CancelAsync();
            var wait = () => consumer.WaitAsync(TimeSpan.FromSeconds(5));
            await wait.Should().ThrowAsync<OperationCanceledException>();
            activeToken.IsCancellationRequested.Should().BeTrue();
            queue.TryEnqueue(3).Should().BeFalse();
            queue.Complete();
            var remaining = new List<int>();
            await queue.RunAsync((item, _) =>
            {
                remaining.Add(item);
                return Task.CompletedTask;
            }, Timeout.InfiniteTimeSpan);
            remaining.Should().Equal(2);
        }
        finally
        {
            release.TrySetResult();
            queue.Complete();
        }
    }

    [Fact]
    public async Task Factory_And_Handler_Failures_Should_Return_Capacity_And_Preserve_Queued_Items()
    {
        var queue = new BoundedWorkQueue<int>(2);
        var error = new TimeoutException("Handler timeout");
        Action failedFactory = () => queue.TryEnqueue(0, _ => throw error);
        failedFactory.Should().Throw<TimeoutException>().Which.Should().BeSameAs(error);
        queue.TryEnqueue(1).Should().BeTrue();
        queue.TryEnqueue(2).Should().BeTrue();
        var consumer = () => queue.RunAsync((_, _) => Task.FromException(error), Timeout.InfiniteTimeSpan,
            (_, _) => throw new InvalidOperationException("Only queue deadlines should invoke this callback."));

        (await consumer.Should().ThrowAsync<TimeoutException>()).Which.Should().BeSameAs(error);
        queue.TryEnqueue(3).Should().BeTrue();
        queue.Complete();
        var remaining = new List<int>();
        await queue.RunAsync((item, _) =>
        {
            remaining.Add(item);
            return Task.CompletedTask;
        }, Timeout.InfiniteTimeSpan);
        remaining.Should().Equal(2, 3);
    }

    [Fact]
    public async Task Mid_Burst_Cancellation_Should_Stop_Before_Reading_Next_Item_And_Unbounded_Run_Should_Pass_None_Token()
    {
        var queue = new BoundedWorkQueue<int>(3);
        queue.TryEnqueue(1).Should().BeTrue();
        queue.TryEnqueue(2).Should().BeTrue();
        queue.TryEnqueue(3).Should().BeTrue();
        using var stop = new CancellationTokenSource();

        var firstRun = () => queue.RunAsync((item, token) =>
        {
            item.Should().Be(1);
            token.CanBeCanceled.Should().BeTrue();
            stop.Cancel();
            return Task.CompletedTask;
        }, Timeout.InfiniteTimeSpan, cancellationToken: stop.Token);

        await firstRun.Should().ThrowAsync<OperationCanceledException>();

        queue.Complete();
        var remaining = new List<int>();
        await queue.RunAsync((item, token) =>
        {
            token.CanBeCanceled.Should().BeFalse();
            remaining.Add(item);
            return Task.CompletedTask;
        }, Timeout.InfiniteTimeSpan);
        remaining.Should().Equal(2, 3);
    }
}
