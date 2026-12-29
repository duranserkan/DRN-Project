using System.Security.Claims;
using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;

namespace DRN.Framework.Hosting.Identity;

/// <summary>Checks a host's application cookies and bearer credentials, including the original principal during refresh.</summary>
public interface IConfirmedEmailTicketValidator<TUser> where TUser : class
{
    Task<bool> IsCurrentAsync(TUser user, ClaimsPrincipal principal);
}

/// <summary>The account and claim check from a single cookie lookup. A missing user always fails.</summary>
public readonly record struct CookieUserCheck<TUser>([property: Sensitive, IgnoreLog] TUser? User, bool IsCurrent) where TUser : class;

/// <summary>
/// Validates a user and the first value of one claim. Equal inputs may share a check within one cookie authentication.
/// Use <see cref="IConfirmedEmailTicketValidator{TUser}"/> directly when other ticket evidence matters.
/// </summary>
public abstract class ClaimValueTicketValidator<TUser>(string claimType) : IConfirmedEmailTicketValidator<TUser> where TUser : class
{
    public Task<bool> IsCurrentAsync(TUser user, ClaimsPrincipal principal) =>
        IsValueCurrentAsync(user, ReadValue(principal));

    internal string? ReadValue(ClaimsPrincipal principal) => principal.FindFirstValue(claimType);

    internal Task<bool> ValidateSnapshotAsync(TUser user, string? value) => IsValueCurrentAsync(user, value);

    internal bool HasSameValue(ClaimsPrincipal issued, ClaimsPrincipal current) =>
        ReadValue(issued) == ReadValue(current);

    /// <summary>Check the account even when the ticket has no value for the selected claim.</summary>
    protected abstract Task<bool> IsValueCurrentAsync(TUser user, string? value);
}

/// <summary>Load the Identity account and verify the selected claim in one fresh cookie lookup.</summary>
public abstract class CookieUserTicketValidator<TUser>(string claimType) : ClaimValueTicketValidator<TUser>(claimType) where TUser : class
{
    /// <summary>Return null to use standard user lookup and validation. Return a failed check for a missing
    /// account or revoked credential. Never reuse a result across authentications.</summary>
    protected internal abstract ValueTask<CookieUserCheck<TUser>?> CheckCookieUserAsync(UserManager<TUser> users, string userId,
        string? value, CancellationToken cancellationToken);
}

internal sealed class IdentitySessionValidator<TUser>(SignInManager<TUser> signIn)
    : ClaimValueTicketValidator<TUser>(signIn.UserManager.Options.ClaimsIdentity.SecurityStampClaimType) where TUser : class
{
    protected override async Task<bool> IsValueCurrentAsync(TUser user, string? value)
    {
        var users = signIn.UserManager;
        if (users.SupportsUserLockout && await users.IsLockedOutAsync(user)) return false;
        if (!users.SupportsUserSecurityStamp) return true;
        return !string.IsNullOrEmpty(value) && await signIn.ValidateSecurityStampAsync(user, value);
    }
}

public static class ConfirmedEmailAuthentication
{
    /// <summary>Require confirmed email for sign-in and previously issued Identity credentials.</summary>
    public static IServiceCollection AddConfirmedEmailAuthentication<TUser>(this IServiceCollection services) where TUser : class
    {
        ApplicationCookieStampValidator.Register(services);
        services.AddOptions<IdentityOptions>()
            .Configure(options => options.SignIn.RequireConfirmedEmail = true)
            .Validate(options => options.SignIn.RequireConfirmedEmail, "A confirmed email is required for authentication.")
            .ValidateOnStart();
        services.AddOptions<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme)
            .PostConfigure(options => IdentityApplicationCookieEvents.Wrap(options).Capture = IssuedCookie<TUser>.Capture)
            .Validate(options => options.EventsType == null && options.Events is IdentityApplicationCookieEvents events &&
                                 events.Capture == IssuedCookie<TUser>.Capture,
                "Confirmed email authentication requires its application cookie events. Set host events with ConfigureApplicationCookie.")
            .Validate(options => options.ForwardAuthenticate == null &&
                                 options.ForwardDefault == null &&
                                 options.ForwardDefaultSelector == null,
                "Confirmed email authentication does not allow ForwardAuthenticate, ForwardDefault, or ForwardDefaultSelector on Identity.Application.")
            .ValidateOnStart();
        return services.PostConfigure<AuthenticationOptions>(options =>
            WrapIdentityScheme<TUser>(options, IdentityConstants.BearerScheme));
    }

    // Both refresh paths have already validated the stamp and checked lockout through Identity.
    internal static Task<bool> ValidateHostTicketsAsync<TUser>(IServiceProvider services, TUser user, ClaimsPrincipal principal) where TUser : class =>
        IsTicketCurrentAsync(services.GetServices<IConfirmedEmailTicketValidator<TUser>>(), user, principal, skipSessionValidator: true);

    internal static Task<bool> IsTicketCurrentAsync<TUser>(IServiceProvider services, TUser user, ClaimsPrincipal principal) where TUser : class =>
        IsTicketCurrentAsync(services.GetServices<IConfirmedEmailTicketValidator<TUser>>(), user, principal);

    internal static async Task<bool> IsTicketCurrentAsync<TUser>(IEnumerable<IConfirmedEmailTicketValidator<TUser>> validators,
        TUser user, ClaimsPrincipal principal, bool skipSessionValidator = false) where TUser : class
    {
        foreach (var validator in validators)
        {
            if (skipSessionValidator && validator is IdentitySessionValidator<TUser>) continue;
            if (!await validator.IsCurrentAsync(user, principal)) return false;
        }
        return true;
    }

    private static void WrapIdentityScheme<TUser>(AuthenticationOptions options, string name) where TUser : class
    {
        if (!options.SchemeMap.TryGetValue(name, out var scheme) || scheme.HandlerType is not { } handlerType)
            return;

        // Identity's bearer handler is internal and lacks an OnTokenValidated event. Retain the host's registered handler and its named options.
        if (!handlerType.IsGenericType || handlerType.GetGenericTypeDefinition() != typeof(ConfirmedEmailHandler<,>))
            scheme.HandlerType = typeof(ConfirmedEmailHandler<,>).MakeGenericType(typeof(TUser), handlerType);
    }
}
