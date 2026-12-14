using DRN.Framework.EntityFramework.Context.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore.Storage;
using Sample.Domain.SampleIdentity.ProfilePictures;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace Sample.Infra.Databases.SampleIdentity;

internal enum UserUpdate { Registration, Profile, ProfilePicture }

[SampleIdentityContextNpgsqlDbContextOptions]
public class SampleIdentityContext : DrnContextIdentity<SampleIdentityContext, SampleUser>
{
    public SampleIdentityContext(DbContextOptions<SampleIdentityContext> options) : base(options)
    {
    }

    public SampleIdentityContext() : base(null)
    {
    }

    public DbSet<ProfilePicture> ProfilePictures { get; set; }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        var setup = builder.Entity<InitialAdminSetup>();
        setup.ToTable("initial_admin_setup", table => table.HasCheckConstraint("ck_initial_admin_setup_completed", "completed"));
        setup.HasKey(row => row.Completed);
    }

    internal async Task<IdentityResult> UpdateUserAsync(SampleUser user, UserUpdate change,
        Func<Task<IdentityResult>> update, CancellationToken cancellationToken)
    {
        await using var transaction = await Database.BeginTransactionAsync(cancellationToken);
        IdentityResult result;
        try
        {
            result = await update();
            if (result.Succeeded)
                await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await RollbackUserAsync(transaction, user, change, reloadUser: false);
            throw;
        }

        if (!result.Succeeded)
            await RollbackUserAsync(transaction, user, change, reloadUser: true);
        return result;
    }

    private async Task RollbackUserAsync(IDbContextTransaction transaction, SampleUser user, UserUpdate change, bool reloadUser)
    {
        try
        {
            await transaction.RollbackAsync(CancellationToken.None);
        }
        catch (Exception)
        {
            // Preserve the original failure if the connection is broken.
            reloadUser = false;
        }

        DetachUserEntries(user.Id, change);
        var entry = Entry(user);
        if (entry.State == EntityState.Detached) return;
        if (reloadUser)
        {
            try
            {
                await entry.ReloadAsync(CancellationToken.None);
                return;
            }
            catch (Exception)
            {
                // Do not leave a rolled-back update tracked for another save.
            }
        }
        entry.State = EntityState.Detached;
    }

    internal void DetachUserEntries(string userId, UserUpdate change)
    {
        var entries = ChangeTracker.Entries().Where(entry => entry.Entity switch
        {
            IdentityUserClaim<string> claim => claim.UserId == userId,
            ProfilePicture picture => change == UserUpdate.ProfilePicture && picture.UserId == userId,
            IdentityUserToken<string> token => change == UserUpdate.Registration && token.UserId == userId,
            IdentityUserLogin<string> login => change == UserUpdate.Registration && login.UserId == userId,
            IdentityUserPasskey<string> passkey => change == UserUpdate.Registration && passkey.UserId == userId,
            _ => false
        });
        foreach (var entry in entries.ToArray())
            entry.State = EntityState.Detached;
    }
}
