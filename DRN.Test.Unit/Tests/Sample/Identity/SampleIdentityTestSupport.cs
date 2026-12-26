using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace DRN.Test.Unit.Tests.Sample.Identity;

internal static class SampleIdentityTestSupport
{
    internal static IOptions<AuthorizationOptions> CreateAuthorizationOptions() => Options.Create(new AuthorizationOptions
    {
        DefaultPolicy = new AuthorizationPolicyBuilder().AddRequirements(new MfaRequirement()).Build()
    });

    internal static ClaimsPrincipal CreatePrincipal(string? mfaState = null)
    {
        var method = mfaState == null
            ? new Claim(AuthClaimTypes.AuthenticationMethods, MfaClaimValues.Amr)
            : new Claim(ClaimTypes.AuthenticationMethod, mfaState);
        return new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, "user-1"), method], IdentityConstants.ApplicationScheme));
    }

    internal static async Task CompleteMailAsync(IServiceProvider provider, Func<Task>? beforeShutdown = null)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var worker = IdentityMailWorker.GetWorker(provider);
        await worker.StartAsync(cancellationToken);
        try
        {
            if (beforeShutdown != null) await beforeShutdown();
        }
        finally
        {
            await worker.StopAsync(cancellationToken);
        }
        cancellationToken.ThrowIfCancellationRequested();
    }
}
