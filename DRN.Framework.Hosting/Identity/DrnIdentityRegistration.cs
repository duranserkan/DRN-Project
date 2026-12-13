using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.DrnProgram;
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
        if (configure != null)
            services.Configure(configure);

        IdentityEmailDelivery.RegisterFallback<TUser>(services);
        var identity = services.AddDrnIdentityApiEndpoints<TUser, TSignInManager>(DrnIdentityDefaults.ApplyDefaults);
        services.AddOptions<IdentityOptions>()
            .Validate(options => options.Stores.SchemaVersion >= IdentitySchemaVersions.Version3,
                "DRN Identity requires IdentityOptions.Stores.SchemaVersion >= IdentitySchemaVersions.Version3.")
            .ValidateOnStart();
        services.AddConfirmedEmailAuthentication<TUser>();
        services.Configure<DataProtectionTokenProviderOptions>(options => options.TokenLifespan = TimeSpan.FromHours(1));
        services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.FromMinutes(5));
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IConfirmedEmailTicketValidator<TUser>, IdentitySessionValidator<TUser>>());
        services.AddDrnIdentityMfaPolicies();
        DrnApplicationCookieConfigurator.Register(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAuthorizationHandler, RequireMfaHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAuthorizationMiddlewareResultHandler, MfaEnforcingAuthorizationMiddlewareResultHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAuthorizationPolicyProvider, MfaEnforcingAuthorizationPolicyProvider>());
        // Install standalone defaults before the host's explicit authorization choices.
        services.Insert(0, ServiceDescriptor.Singleton<IConfigureOptions<AuthorizationOptions>>(
            new ConfigureOptions<AuthorizationOptions>(DrnSecurityConfigurator.ConfigureAuthorizationOptions)));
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
        services.AddAntiforgery();
        if (!services.Any(service => service.ServiceType == typeof(IdentityStorageCheck<TUser>)))
        {
            services.AddSingleton<IdentityStorageCheck<TUser>>();
            services.AddSingleton<IDrnStartupCheck>(provider => provider.GetRequiredService<IdentityStorageCheck<TUser>>());
            services.AddHostedService(provider => provider.GetRequiredService<IdentityStorageCheck<TUser>>());
        }
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAuthorizationHandler, PendingMfaHandler>());
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<DrnAuthenticatorTokenProvider<TUser>>();
        services.AddIdentityApiEndpoints<TUser>(options =>
        {
            options.User.RequireUniqueEmail = true;
            configure?.Invoke(options);
        });

        // Leave host validators in place, including any additional validators registered before Identity.
        var standard = services.FirstOrDefault(descriptor => descriptor.ServiceType == typeof(IUserValidator<TUser>) &&
            !descriptor.IsKeyedService && descriptor.ImplementationType == typeof(UserValidator<TUser>));
        if (standard != null)
            services[services.IndexOf(standard)] = ServiceDescriptor.Scoped<IUserValidator<TUser>, IdentityStoreUserValidator<TUser>>();
        services.TryAddSingleton(AuthenticationClaimConfig.Default);
        services.TryAddScoped<DrnSignInManagerServices<TUser>>();
        services.AddOptions<IdentityOptions>()
            .Configure<IOptions<DrnIdentityOptions>>((options, drnOptions) => drnOptions.Value.ConfigureIdentity?.Invoke(options))
            .PostConfigure<AuthenticationClaimConfig>(DrnSecurityConfigurator.ConfigureIdentityClaims)
            .PostConfigure(options =>
            {
                var name = options.Tokens.AuthenticatorTokenProvider;
                if (name != TokenOptions.DefaultAuthenticatorProvider && options.Tokens.ProviderMap.ContainsKey(name))
                    throw new InvalidOperationException("The authenticator provider name is already in use.");
                var provider = new TokenProviderDescriptor(typeof(DrnAuthenticatorTokenProvider<TUser>));
                options.Tokens.ProviderMap[TokenOptions.DefaultAuthenticatorProvider] = provider;
                options.Tokens.ProviderMap[name] = provider;
            })
            .Validate(DrnAuthenticatorTokenProvider<TUser>.IsConfigured, "DRN Identity requires single-use authenticator verification.")
            .Validate(options => options.Lockout.MaxFailedAccessAttempts > 0 && options.Lockout.DefaultLockoutTimeSpan > TimeSpan.Zero,
                "DRN Identity requires a positive lockout threshold and duration.")
            .Validate(options => options.User.RequireUniqueEmail, "DRN Identity requires unique email addresses for sign-in.")
            .ValidateOnStart();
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
        var identity = new IdentityBuilder(typeof(TUser), services).AddSignInManager<TSignInManager>();
        // AddSignInManager registers the stamp validator that DRN must wrap.
        ApplicationCookieStampValidator.Register(services);
        return identity;
    }
}

internal sealed class IdentityStoreUserValidator<TUser>(IdentityErrorDescriber errors) : UserValidator<TUser>(errors)
    where TUser : class
{
    public override async Task<IdentityResult> ValidateAsync(UserManager<TUser> manager, TUser user)
    {
        ArgumentNullException.ThrowIfNull(manager);
        ArgumentNullException.ThrowIfNull(user);
        if (manager.SupportsUserEmail) return await base.ValidateAsync(manager, user);

        // The framework validator otherwise requests an email store even for a lockout counter update.
        var name = await manager.GetUserNameAsync(user);
        var allowed = manager.Options.User.AllowedUserNameCharacters;
        if (string.IsNullOrWhiteSpace(name) || (!string.IsNullOrEmpty(allowed) && name.Any(c => !allowed.Contains(c))))
            return IdentityResult.Failed(Describer.InvalidUserName(name));

        var owner = await manager.FindByNameAsync(name);
        return owner != null && await manager.GetUserIdAsync(owner) != await manager.GetUserIdAsync(user)
            ? IdentityResult.Failed(Describer.DuplicateUserName(name))
            : IdentityResult.Success;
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
