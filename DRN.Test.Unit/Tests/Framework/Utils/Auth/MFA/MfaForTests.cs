using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Framework.Utils.Scope;

namespace DRN.Test.Unit.Tests.Framework.Utils.Auth.MFA;

public class MfaForTests
{
    [Theory]
    [DataInlineUnit(MfaClaimValues.MfaInProgress)]
    [DataInlineUnit(MfaClaimValues.MfaSetupRequired)]
    public void Pending_State_Should_Include_Secondary_Issuers_And_Clear_When_The_User_Changes(DrnTestContextUnit context, string state)
    {
        var primary = new ClaimsIdentity([new Claim("sub", "user"), new Claim("amr", "mfa")], "cookie");
        var secondary = new ClaimsIdentity([new Claim("sub", "user"),
            new Claim(ClaimTypes.AuthenticationMethod, state, ClaimValueTypes.String, "external")], "external");
        var principal = new ClaimsPrincipal([primary, secondary]);
        var user = ScopedUser.FromClaimsPrincipal(principal);
        ScopeContext.InitializeForTest(context, scopedUser: user);

        MfaFor.MfaInProgress.Should().Be(state == MfaClaimValues.MfaInProgress);
        MfaFor.MfaSetupRequired.Should().Be(state == MfaClaimValues.MfaSetupRequired);
        MfaFor.MfaCompleted.Should().BeFalse();

        secondary.RemoveClaim(secondary.FindFirst(ClaimTypes.AuthenticationMethod)!);
        MfaPrincipal.IsCompleted(principal, AuthenticationClaimConfig.Default).Should().BeTrue();
        MfaFor.MfaCompleted.Should().BeFalse();

        user.SetUser(principal);
        MfaFor.MfaInProgress.Should().BeFalse();
        MfaFor.MfaSetupRequired.Should().BeFalse();
        MfaFor.MfaCompleted.Should().BeTrue();
    }

    [Theory]
    [DataInlineUnit]
    public void Mixed_Accounts_Should_Not_Offer_Mfa_Renewal(DrnTestContextUnit context)
    {
        var principal = new ClaimsPrincipal(new[]
        {
            new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "first")], "cookie"),
            new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "second")], "bearer")
        });
        ScopeContext.InitializeForTest(context, scopedUser: ScopedUser.FromClaimsPrincipal(principal));
        MfaFor.MfaCompleted.Should().BeFalse();
        MfaFor.MfaRenewalRequired.Should().BeFalse();
    }

    [Theory]
    [DataInlineUnit]
    public void Exempt_User_Should_Not_Require_Renewal(DrnTestContextUnit context)
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "user-1")], "CustomApiKey"));
        var scopedUser = ScopedUser.FromClaimsPrincipal(principal);
        scopedUser.SetExemption("CustomApiKey", principal);
        ScopeContext.InitializeForTest(context, scopedUser: scopedUser);

        scopedUser.Authenticated.Should().BeTrue();
        scopedUser.HasExemptionScheme.Should().BeTrue();
        MfaFor.MfaCompleted.Should().BeFalse();
        MfaFor.MfaRenewalRequired.Should().BeFalse();
    }
}
