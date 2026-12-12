using DRN.Framework.Hosting.DrnProgram.Configurators;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

public static class DrnIdentityRegistration
{
    /// <summary>Register DRN ASP.NET Core Identity with grouped options, defaults, email delivery, MFA policies, and event capture.</summary>
    public static IdentityBuilder AddDrnIdentity<TUser>(this IServiceCollection services, Action<DrnIdentityOptions>? configure = null)
        where TUser : class, new() => services.AddDrnIdentity<TUser, DrnSignInManager<TUser>>(configure);

    /// <summary>Register DRN ASP.NET Core Identity with a host-specific sign-in manager and grouped options.</summary>
    public static IdentityBuilder AddDrnIdentity<TUser, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TSignInManager>(
        this IServiceCollection services, Action<DrnIdentityOptions>? configure = null)
        where TUser : class, new() where TSignInManager : DrnSignInManager<TUser>
    {
        var registrationOptions = new DrnIdentityOptions();
        foreach (var descriptor in services)
        {
            if (descriptor.IsKeyedService || descriptor.ServiceType != typeof(IConfigureOptions<DrnIdentityOptions>))
                continue;

            if (descriptor.ImplementationInstance is IConfigureNamedOptions<DrnIdentityOptions> named)
                named.Configure(Options.DefaultName, registrationOptions);
            else if (descriptor.ImplementationInstance is IConfigureOptions<DrnIdentityOptions> plain)
                plain.Configure(registrationOptions);
            else
                throw new InvalidOperationException(
                    "AddDrnIdentity requires DrnIdentityOptions to be configured via DrnProgramBase.ConfigureIdentityOptions, services.Configure<DrnIdentityOptions>(...), or the AddDrnIdentity callback rather than a DI-activated IConfigureOptions<DrnIdentityOptions> service.");
        }

        configure?.Invoke(registrationOptions);
        if (configure != null)
            services.Configure(configure);

        var requireConfirmedEmail = registrationOptions.RequireConfirmedEmail;
        var enableMfaPolicies = registrationOptions.EnableMfaPolicies;
        var identityApiScheme = registrationOptions.IdentityApiScheme;

        services.AddOptions<DrnIdentityOptions>()
            .Validate(options => !string.IsNullOrWhiteSpace(options.IdentityApiScheme), "IdentityApiScheme must be non-empty.")
            .Validate(options => options.RequireConfirmedEmail == requireConfirmedEmail,
                "DrnIdentityOptions.RequireConfirmedEmail cannot be changed after AddDrnIdentity registration. Set it in ConfigureIdentityOptions or the AddDrnIdentity callback.")
            .Validate(options => options.EnableMfaPolicies == enableMfaPolicies,
                "DrnIdentityOptions.EnableMfaPolicies cannot be changed after AddDrnIdentity registration. Set it in ConfigureIdentityOptions or the AddDrnIdentity callback.")
            .Validate(options => string.Equals(options.IdentityApiScheme, identityApiScheme, StringComparison.Ordinal),
                "DrnIdentityOptions.IdentityApiScheme cannot be changed after AddDrnIdentity registration. Set it in ConfigureIdentityOptions or the AddDrnIdentity callback.")
            .ValidateOnStart();

        IdentityEmailDelivery.RegisterFallback<TUser>(services);
        var identity = services.AddDrnIdentityApiEndpoints<TUser, TSignInManager>(DrnIdentityDefaults.ApplyDefaults);
        services.AddOptions<IdentityOptions>()
            .Validate(options => options.Stores.SchemaVersion >= IdentitySchemaVersions.Version3,
                "DRN Identity requires IdentityOptions.Stores.SchemaVersion >= IdentitySchemaVersions.Version3.")
            .ValidateOnStart();
        if (requireConfirmedEmail)
            services.AddConfirmedEmailAuthentication<TUser>();
        if (enableMfaPolicies)
            services.AddDrnIdentityMfaPolicies(identityApiScheme);
        return identity;
    }

    /// <summary>Register Identity API services with DRN sign-in behavior, claim alignment, cookie renewal, resend queue, and event capture.</summary>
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
        services.AddOptions<IdentityOptions>()
            .Configure<IOptions<DrnIdentityOptions>>((options, drnOptions) => drnOptions.Value.ConfigureIdentity?.Invoke(options))
            .PostConfigure<AuthenticationClaimConfig>(DrnSecurityConfigurator.ConfigureIdentityClaims);
        services.AddOptions<SecurityStampValidatorOptions>()
            .PostConfigure<IOptions<DrnIdentityOptions>, AuthenticationClaimConfig>((options, drnOptions, claims) =>
            {
                var renewal = drnOptions.Value.Renewal;
                if (!renewal.Enabled)
                    return;
                renewal.ConfigureSecurityStampValidator?.Invoke(options, claims);
                DrnSecurityConfigurator.ConfigureSecurityStampValidatorOptions(options, claims);
            });
        IdentityEmailDelivery.RegisterResendQueue(services);
        services.AddIdentityEventCapture();
        return new IdentityBuilder(typeof(TUser), services).AddSignInManager<TSignInManager>();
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
