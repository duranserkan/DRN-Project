using DRN.Framework.Hosting.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using static DRN.Framework.Testing.Providers.IdentityManagerSubstitutes;

namespace DRN.Test.Unit.Tests.Framework.Testing.Providers;

public class IdentityManagerSubstitutesTests
{
    [Fact]
    public void Managers_Should_Preserve_The_Supplied_Store_And_User_Options()
    {
        var store = Substitute.For<IUserEmailStore<IdentityUser>>();
        var options = new IdentityOptions();
        using var users = CreateUserManager(store, options);
        var signIn = CreateSignInManager(users);

        signIn.UserManager.Should().BeSameAs(users);
        users.ServiceProvider.GetRequiredService<IUserStore<IdentityUser>>().Should().BeSameAs(store);
        users.Options.Should().BeSameAs(options);
        signIn.Options.Should().NotBeSameAs(options);
    }

    [Fact]
    public async Task Manager_Construction_Should_Resolve_Configured_Token_Providers_From_The_Test_Scope()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddScoped(_ => Substitute.For<IUserStore<IdentityUser>>());
        IServiceProvider? tokenProviderScope = null;
        services.AddScoped(resolver =>
        {
            tokenProviderScope = resolver;
            return Substitute.For<IUserTwoFactorTokenProvider<IdentityUser>>();
        });
        services.AddDrnIdentityApiEndpoints<IdentityUser>(identity =>
            identity.Tokens.ProviderMap["probe"] = new TokenProviderDescriptor(typeof(IUserTwoFactorTokenProvider<IdentityUser>)));
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var scoped = scope.ServiceProvider;
        var options = scoped.GetRequiredService<IOptions<IdentityOptions>>().Value;
        var store = scoped.GetRequiredService<IUserStore<IdentityUser>>();
        var providerType = options.Tokens.ProviderMap[options.Tokens.AuthenticatorTokenProvider].ProviderType;
        tokenProviderScope.Should().BeNull();

        using var users = CreateUserManagerFromServices<IdentityUser>(scoped);

        tokenProviderScope.Should().BeSameAs(scoped);
        users.Options.Should().BeSameAs(options);
        users.ServiceProvider.GetRequiredService<IUserStore<IdentityUser>>().Should().BeSameAs(store);
        users.ServiceProvider.GetRequiredService(providerType).Should().BeSameAs(scoped.GetRequiredService(providerType));

        var user = new IdentityUser();
        users.FindByIdAsync(user.Id).Returns(user);
        (await users.FindByIdAsync(user.Id)).Should().BeSameAs(user);
    }

    [Fact]
    public void Default_Managers_Should_Isolate_Stores_And_Options()
    {
        using var first = CreateUserManager<IdentityUser>();
        using var second = CreateUserManager<IdentityUser>();
        var store = first.ServiceProvider.GetRequiredService<IUserStore<IdentityUser>>();

        second.ServiceProvider.GetRequiredService<IUserStore<IdentityUser>>().Should().NotBeSameAs(store);
        second.Options.Should().NotBeSameAs(first.Options);
    }
}
