using DRN.Framework.Utils.Concurrency;

namespace DRN.Test.Unit.Tests.Framework.Utils.Concurrency;

public class BoundedWorkQueueTests
{
    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Reservation_Should_Transfer_Or_Release_Exactly_One_Slot(bool closeBeforeWrite)
    {
        var queue = new BoundedWorkQueue<int>(1);
        using var slot = queue.TryReserve()!;
        queue.TryReserve().Should().BeNull();
        queue.TryEnqueue(2).Should().BeFalse();
        if (closeBeforeWrite) queue.Complete();

        slot.TryEnqueue(1).Should().Be(!closeBeforeWrite);
        slot.TryEnqueue(2).Should().BeFalse();
        slot.Dispose();
        queue.AvailableSlots.Should().Be(closeBeforeWrite ? 1 : 0);
        queue.Complete();
        queue.TryReserve().Should().BeNull();
        var processed = new List<int>();
        await queue.RunAsync((item, _) =>
        {
            processed.Add(item);
            return Task.CompletedTask;
        }, Timeout.InfiniteTimeSpan);
        if (closeBeforeWrite) processed.Should().BeEmpty();
        else processed.Should().Equal(1);
        queue.AvailableSlots.Should().Be(1);
    }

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
    public async Task Deadline_Cleanup_Should_Wait_For_Registered_Callbacks_Even_When_Work_Has_Finished()
    {
        using var cancellation = new CancellationTokenSource();
        var callbackStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseCallback = new ManualResetEventSlim();
        using var registration = cancellation.Token.Register(() =>
        {
            callbackStarted.SetResult();
            releaseCallback.Wait();
        });

        var cleanup = Task.Run(() => BoundedWorkQueue<int>.FinishWorkAsync(Task.CompletedTask, cancellation, deadlineReached: true));
        try
        {
            await callbackStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cleanup.IsCompleted.Should().BeFalse();
        }
        finally
        {
            releaseCallback.Set();
            await cleanup.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task Cancellation_Should_Wait_For_Registered_Callbacks_Before_Releasing_The_Slot()
    {
        var queue = new BoundedWorkQueue<int>(1);
        using var stop = new CancellationTokenSource();
        var registered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callbackStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callbackFinished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseCallback = new ManualResetEventSlim();
        var finishWork = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.TryEnqueue(1).Should().BeTrue();

        var consumer = queue.RunAsync((_, token) =>
        {
            token.Register(() =>
            {
                callbackStarted.TrySetResult();
                callbackFinished.TrySetResult(releaseCallback.Wait(TimeSpan.FromSeconds(5)));
            });
            registered.SetResult();
            return finishWork.Task;
        }, Timeout.InfiniteTimeSpan, cancellationToken: stop.Token);

        try
        {
            await registered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await stop.CancelAsync();
            await callbackStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            finishWork.SetResult();
            Func<Task> canceled = () => consumer.WaitAsync(TimeSpan.FromSeconds(5));
            await canceled.Should().ThrowAsync<OperationCanceledException>();
            queue.TryEnqueue(2).Should().BeFalse();

            releaseCallback.Set();
            (await callbackFinished.Task.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!queue.TryEnqueue(2)) await Task.Delay(10, limit.Token);
        }
        finally
        {
            finishWork.TrySetResult();
            releaseCallback.Set();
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
        queue.TryEnqueue(1).Should().BeTrue();
        queue.TryEnqueue(2).Should().BeTrue();
        var consumer = queue.RunAsync(async (item, token) =>
        {
            if (item != 1) return;
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { firstFinished.TrySetResult(); }
        }, TimeSpan.FromSeconds(1), (_, _) =>
        {
            diagnosticStarted.TrySetResult();
            return releaseDiagnostic.Task;
        }, CancellationToken.None);
        try
        {
            await Task.WhenAll(diagnosticStarted.Task, firstFinished.Task).WaitAsync(TimeSpan.FromSeconds(5));
            // The first handler's finally runs before the queue can observe its completion and release the slot.
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!queue.TryEnqueue(3)) await Task.Delay(10, limit.Token);
            queue.Complete();
            releaseDiagnostic.TrySetResult();
            await consumer.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            releaseDiagnostic.TrySetResult();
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
