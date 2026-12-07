using DRN.Framework.Hosting.Endpoints;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

public static class DrnIdentityRegistration
{
    public static IdentityBuilder AddConfirmedIdentityApiEndpoints<TUser>(this IServiceCollection services, ApiEndpoint confirmationEndpoint)
        where TUser : class, new() => services.AddConfirmedIdentityApiEndpoints<TUser, DrnSignInManager<TUser>>(confirmationEndpoint);

    public static IdentityBuilder AddConfirmedIdentityApiEndpoints<TUser, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TSignInManager>(
        this IServiceCollection services, ApiEndpoint confirmationEndpoint)
        where TUser : class, new() where TSignInManager : DrnSignInManager<TUser>
    {
        IdentityEmailDelivery.RegisterFallbackWithConfirmationViews<TUser>(services, confirmationEndpoint);
        var identity = services.AddDrnIdentityApiEndpoints<TUser, TSignInManager>(DrnIdentityDefaults.ApplyDefaults);
        services.AddConfirmedEmailAuthentication<TUser>();
        services.AddDrnIdentityMfaPolicies();
        return identity;
    }

    /// <summary>Register Identity API services with DRN sign-in behavior and request diagnostics.</summary>
    public static IdentityBuilder AddDrnIdentityApiEndpoints<TUser>(this IServiceCollection services, Action<IdentityOptions>? configure = null)
        where TUser : class, new() => services.AddDrnIdentityApiEndpoints<TUser, DrnSignInManager<TUser>>(configure);

    /// <summary>Use a host-specific DRN sign-in manager with the same Identity API services and diagnostics.</summary>
    public static IdentityBuilder AddDrnIdentityApiEndpoints<TUser, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TSignInManager>(
        this IServiceCollection services, Action<IdentityOptions>? configure = null)
        where TUser : class, new() where TSignInManager : DrnSignInManager<TUser>
    {
        if (configure == null)
            services.AddIdentityApiEndpoints<TUser>();
        else
            services.AddIdentityApiEndpoints<TUser>(configure);
        services.TryAddSingleton(AuthenticationClaimConfig.Default);
        services.TryAddScoped<DrnSignInManagerServices<TUser>>();
        services.AddUserManagerEventCapture<TUser>();
        IdentityManagerLogging.CaptureRegisteredRoleManagers(services);
        return new DrnIdentityBuilder(typeof(TUser), services).AddSignInManager<TSignInManager>();
    }

    private sealed class DrnIdentityBuilder(Type userType, IServiceCollection services) : IdentityBuilder(userType, services)
    {
        public override IdentityBuilder AddRoles<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TRole>()
        {
            base.AddRoles<TRole>();
            Services.AddRoleManagerEventCapture<TRole>();
            return this;
        }
    }

    // A DRN host can also register roles through an independent IdentityBuilder in a later module.
    internal static void CompleteRoleEventCapture(IServiceCollection services)
    {
        if (services.Any(service => service.ServiceType.IsConstructedGenericType &&
                                    service.ServiceType.GetGenericTypeDefinition() == typeof(DrnSignInManagerServices<>)))
            IdentityManagerLogging.CaptureRegisteredRoleManagers(services);
    }
}

/// <summary>Common Identity dependencies for a derived DRN sign-in manager.</summary>
public sealed class DrnSignInManagerServices<TUser>(UserManager<TUser> users, IHttpContextAccessor accessor,
    IUserClaimsPrincipalFactory<TUser> claimsFactory, IOptions<IdentityOptions> options, IAuthenticationSchemeProvider schemes,
    IUserConfirmation<TUser> confirmation, AuthenticationClaimConfig claims) where TUser : class
{
    internal UserManager<TUser> Users { get; } = users;
    internal IHttpContextAccessor Accessor { get; } = accessor;
    internal IUserClaimsPrincipalFactory<TUser> ClaimsFactory { get; } = claimsFactory;
    internal IOptions<IdentityOptions> Options { get; } = options;
    internal IAuthenticationSchemeProvider Schemes { get; } = schemes;
    internal IUserConfirmation<TUser> Confirmation { get; } = confirmation;
    internal AuthenticationClaimConfig Claims { get; } = claims;
}
