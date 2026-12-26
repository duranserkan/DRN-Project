using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DRN.Framework.Testing.Providers;

/// <summary>Creates independent NSubstitute managers for ASP.NET Core Identity unit tests.</summary>
public static class IdentityManagerSubstitutes
{
    /// <summary>
    /// Creates a disposable manager with the supplied store and options or fresh defaults.
    /// Its service provider resolves only the store. For options that require registered token providers,
    /// use <see cref="CreateUserManagerFromServices{TUser}"/>.
    /// </summary>
    public static UserManager<TUser> CreateUserManager<TUser>(IUserStore<TUser>? store = null, IdentityOptions? options = null)
        where TUser : class
    {
        store ??= Substitute.For<IUserStore<TUser>>();
        var services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(IUserStore<TUser>)).Returns(store);
        return CreateManager(store, Options.Create(options ?? new IdentityOptions()), services);
    }

    /// <summary>Creates a substitute using the store, Identity options and token providers from one test scope.</summary>
    public static UserManager<TUser> CreateUserManagerFromServices<TUser>(IServiceProvider services) where TUser : class
    {
        ArgumentNullException.ThrowIfNull(services);
        return CreateManager(services.GetRequiredService<IUserStore<TUser>>(),
            services.GetRequiredService<IOptions<IdentityOptions>>(), services);
    }

    private static UserManager<TUser> CreateManager<TUser>(IUserStore<TUser> store, IOptions<IdentityOptions> options, IServiceProvider services)
        where TUser : class =>
        Substitute.For<UserManager<TUser>>(store, options, new PasswordHasher<TUser>(),
            Array.Empty<IUserValidator<TUser>>(), Array.Empty<IPasswordValidator<TUser>>(), new UpperInvariantLookupNormalizer(),
            new IdentityErrorDescriber(), services, NullLogger<UserManager<TUser>>.Instance);

    /// <summary>Uses the supplied user manager and independent default sign-in options. Configure authentication results in the test.</summary>
    public static SignInManager<TUser> CreateSignInManager<TUser>(UserManager<TUser> users) where TUser : class
    {
        ArgumentNullException.ThrowIfNull(users);
        return Substitute.For<SignInManager<TUser>>(users, Substitute.For<IHttpContextAccessor>(),
            Substitute.For<IUserClaimsPrincipalFactory<TUser>>(), Options.Create(new IdentityOptions()),
            NullLogger<SignInManager<TUser>>.Instance, Substitute.For<IAuthenticationSchemeProvider>(),
            Substitute.For<IUserConfirmation<TUser>>());
    }
}
