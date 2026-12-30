using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace DRN.Test.Integration.Helpers;

internal sealed class ReplaySaveFailure : SaveChangesInterceptor
{
    internal bool Armed { get; set; }
    internal bool Interrupted { get; private set; }

    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
        CancellationToken cancellationToken = default)
    {
        if (!Armed || Interrupted || !eventData.Context!.ChangeTracker.Entries<IdentityUserToken<string>>().Any(entry =>
                entry.Entity.LoginProvider == AuthenticatorReplay.Provider && entry.Entity.Name == AuthenticatorReplay.Name))
            return new(result);

        // EF has written the marker, but the Identity transaction has not committed.
        Interrupted = true;
        throw new DbUpdateConcurrencyException("Replay marker write interrupted.");
    }
}
