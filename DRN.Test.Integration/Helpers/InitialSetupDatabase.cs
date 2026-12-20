using DRN.Framework.Testing.Contexts.Postgres;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Sample.Domain.SampleIdentity.Users;

namespace DRN.Test.Integration.Helpers;

internal static class InitialSetupDatabase
{
    internal static async Task PrepareAsync(DrnTestContext context, WebApplicationFactory<SampleProgram> app, bool grantsAdmin)
    {
        // Completion survives deletion of the account and role. Only non-granting cases may share a database.
        if (grantsAdmin)
        {
            var target = await PrivatePostgresDatabase.MigrateSampleAsync(context);
            using var scope = app.Services.CreateScope();
            var contexts = PostgresContext.GetDbContextCollection(context.ServiceCollection);
            target.VerifySample(contexts.GetDbContexts(scope.ServiceProvider));
        }
        else
            await context.ContainerContext.BindExternalDependenciesAsync("unclaimed-admin-setup");

        await AssertUnclaimedAsync(app.Services);
    }

    internal static async Task AssertUnclaimedAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var admins = scope.ServiceProvider.GetRequiredService<IUserAdminRepository>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        (await admins.IsInitialSetupCompleteAsync()).Should().BeFalse();
        (await roles.RoleExistsAsync(UserRoles.SystemAdmin)).Should().BeFalse();
    }
}
