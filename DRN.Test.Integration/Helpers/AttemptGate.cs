using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Sample.Infra.Databases.SampleIdentity;

namespace DRN.Test.Integration.Helpers;

// One gate per race. Hold the first commit until the competing account lock is requested.
internal sealed class AttemptGate : DbTransactionInterceptor
{
    private readonly TaskCompletionSource _committing = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _competing = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _armed;

    internal void Register(IServiceCollection services) =>
        services.ConfigureDbContext<SampleIdentityContext>(options => options.AddInterceptors(this, new LockObserver(this)));

    internal async Task<T[]> CompeteAsync<T>(Func<Task<T>> first, Func<Task<T>> second)
    {
        Interlocked.Exchange(ref _armed, 1);
        var pending = first();
        await _committing.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var results = await Task.WhenAll(pending, second()).WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
        _competing.Task.IsCompletedSuccessfully.Should().BeTrue();
        return results;
    }

    public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
        TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _armed, 0) == 0) return result;
        _committing.SetResult();
        await _competing.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        return result;
    }

    private sealed class LockObserver(AttemptGate gate) : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (gate._committing.Task.IsCompleted && command.CommandText.Contains("FOR NO KEY UPDATE", StringComparison.Ordinal))
                gate._competing.TrySetResult();
            return new(result);
        }
    }
}
