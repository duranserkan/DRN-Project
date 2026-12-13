using DRN.Framework.Utils.Settings;
using Microsoft.AspNetCore.Identity;
using Sample.Domain.SampleIdentity.Users;

namespace Sample.Hosted.Identity;

internal static class SampleAuthorizationPolicies
{
    internal static void AddSampleAuthorizationPolicies(this IServiceCollection services, IAppSettings settings)
    {
        services.AddAuthorizationBuilder()
            .AddPolicy(Get.Policy.QaApi, policy => policy
                .AddAuthenticationSchemes(IdentityConstants.BearerScheme)
                .RequireAuthenticatedUser())
            .AddPolicy(Get.Policy.SwaggerAccess, policy => RequireDeveloperToolAccess(policy, UserClaims.SwaggerAccess))
            .AddPolicy(Get.Policy.TestPagesAccess, policy => RequireDeveloperToolAccess(policy, UserClaims.TestPagesAccess));

        void RequireDeveloperToolAccess(AuthorizationPolicyBuilder policy, string claimType) => policy
            .RequireAuthenticatedUser()
            .RequireAssertion(context => settings.IsDevelopmentEnvironment ||
                context.User.IsInRole(UserRoles.SystemAdmin) ||
                context.User.HasClaim(claim => claim.Type == claimType &&
                    bool.TryParse(claim.Value, out var enabled) && enabled));
    }
}
