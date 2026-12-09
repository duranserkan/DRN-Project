using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Utils.Auth;
using Microsoft.AspNetCore.Authorization;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Auth;

public class MfaAuthorizationTests
{
    [Fact]
    public void IsMfaEnforced_Should_Require_MfaRequirement_In_Default_Policy()
    {
        var withoutMfa = new AuthorizationOptions
        {
            DefaultPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build()
        };
        var withMfa = new AuthorizationOptions
        {
            DefaultPolicy = new AuthorizationPolicyBuilder().AddRequirements(new MfaRequirement()).Build()
        };

        MfaAuthorization.IsMfaEnforced(withoutMfa).Should().BeFalse();
        MfaAuthorization.IsMfaEnforced(withMfa).Should().BeTrue();
    }

    [Theory]
    [DataInlineUnit(null, false)]
    [DataInlineUnit(null, true)]
    [DataInlineUnit("", true)]
    [DataInlineUnit("   ", true)]
    [DataInlineUnit("CustomApiKey", false)]
    public void Exemption_Should_Require_Both_Scheme_And_Principal(string? scheme, bool hasPrincipal)
    {
        var options = new MfaExemptionOptions();
        options.MapFromConfig(new MfaExemptionConfig { ExemptAuthSchemes = ["CustomApiKey"] });
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("scope", "api")], "CustomApiKey"));

        MfaAuthorization.IsMfaSatisfied(principal, AuthenticationClaimConfig.Default, options, scheme,
            hasPrincipal ? principal : null).Should().BeFalse();
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public void AuthAuditLogging_Should_Retry_Only_When_The_Failed_UserId_Write_Stored_Nothing(bool storedBeforeFailure)
    {
        const string key = "IdentityAuditUserId";
        var scopedLog = Substitute.For<IScopedLog>();
        var http = new DefaultHttpContext();
        http.Features.Set(scopedLog);
        Dictionary<string, object> fields = [];
        scopedLog.GetLogs().Returns(fields);
        scopedLog.Add(key, Arg.Any<string>()).Returns(call =>
        {
            var subject = call.ArgAt<string>(1);
            if (subject != "first" || storedBeforeFailure)
                fields[key] = subject;
            if (subject == "first")
                throw new InvalidOperationException("Scope write failed.");
            return scopedLog;
        });

        DRN.Framework.Hosting.Auth.AuthAuditLogging.LogSignInFailure(null, "first", "Password", "failed", httpContext: http);
        DRN.Framework.Hosting.Auth.AuthAuditLogging.LogSignInFailure(null, "second", "Password", "failed", httpContext: http);

        fields[key].Should().Be(storedBeforeFailure ? "first" : "second");
        scopedLog.Received(1).Add("IdentityAuditCaptureUnavailable", true);
    }

    [Fact]
    public void AuthAuditLogging_Should_Attach_Failure_Details_Only_To_The_First_Registered_Event()
    {
        var scopedLog = Substitute.For<IScopedLog>();
        var http = new DefaultHttpContext();
        http.Features.Set(scopedLog);
        ScopeEvent? primary = null;
        scopedLog.Event.Returns(_ => primary);
        var firstCall = true;
        scopedLog.WithEvent(Arg.Any<ScopeEvent>()).Returns(call =>
        {
            if (firstCall)
            {
                firstCall = false;
                DRN.Framework.Hosting.Auth.AuthAuditLogging.LogSignInFailure(null, null, "Authenticator", "failed", 2, http);
            }
            primary ??= call.Arg<ScopeEvent>();
            return scopedLog;
        });

        DRN.Framework.Hosting.Auth.AuthAuditLogging.LogSignInFailure(null, null, "Password", "failed", 1, http);

        scopedLog.Received(1).Add("IdentitySignInFailureStage", "Authenticator");
        scopedLog.Received(1).Add("IdentityAccessFailedCount", 2);
        scopedLog.DidNotReceive().Add("IdentitySignInFailureStage", "Password");
        scopedLog.DidNotReceive().Add("IdentityAccessFailedCount", 1);
    }
}
