using DRN.Framework.EntityFramework.Context.Identity;
using Microsoft.AspNetCore.Identity;
using Sample.Domain.SampleIdentity.Users;
using Sample.Infra;
using Sample.Infra.Databases.SampleIdentity;

namespace DRN.Test.Integration.Tests.Sample.Infra;

public class SampleIdentityStoreTests
{
    [Theory]
    [DataInline]
    public async Task Sample_Should_Use_The_Protected_Store_And_Keep_The_Guid_For_Email_Lookups(DrnTestContext context)
    {
        context.ServiceCollection.AddSampleInfraServices();
        await context.ContainerContext.Postgres.Shared.ApplyMigrationsAsync(nameof(SampleIdentityContext));
        using var scope = context.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var email = CredentialsProvider.GenerateCredentials().EmailAddress;
        scope.ServiceProvider.GetRequiredService<IUserStore<SampleUser>>()
            .Should().BeOfType<DrnProtectedUserStore<SampleUser, IdentityRole, SampleIdentityContext, string>>();

        var account = new SampleUser { UserName = email, Email = email };
        var id = account.Id;
        Guid.TryParse(id, out _).Should().BeTrue();
        (await users.CreateAsync(account)).Succeeded.Should().BeTrue();

        using var verify = context.CreateScope();
        var persisted = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        (await persisted.FindByIdAsync(email)).Should().BeNull();
        (await persisted.FindByEmailAsync(email))!.Id.Should().Be(id);
        (await persisted.FindByNameAsync(email))!.Id.Should().Be(id);
    }
}
