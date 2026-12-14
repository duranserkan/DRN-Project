using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;

namespace DRN.Test.Unit.Tests.Framework.Utils.Auth.MFA;

public class MfaPrincipalTests
{
    [Fact]
    public void Transformed_Proof_Should_Require_Matching_Subject_And_Issuer()
    {
        MfaPrincipal.MatchesIdentity(new ClaimsIdentity("key"), new ClaimsIdentity("key")).Should().BeFalse();
        var identity = new ClaimsIdentity([new Claim("sub", "user", ClaimValueTypes.String, "issuer")], "key");
        var equivalent = new ClaimsIdentity([new Claim("sub", "user", ClaimValueTypes.String, "issuer")], "key");
        MfaPrincipal.MatchesIdentity(identity, equivalent).Should().BeTrue();

        var otherIssuer = new ClaimsIdentity([new Claim("sub", "user", ClaimValueTypes.String, "other-issuer")], "key");
        MfaPrincipal.MatchesIdentity(identity, otherIssuer).Should().BeFalse();
        var otherSubject = new ClaimsIdentity([new Claim("sub", "other-user", ClaimValueTypes.String, "issuer")], "key");
        MfaPrincipal.MatchesIdentity(identity, otherSubject).Should().BeFalse();
    }

    [Fact]
    public void SingleAccount_Should_Preserve_Anonymous_Single_And_Multiple_Identity_Boundaries()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity());
        MfaPrincipal.HasSingleAccount(principal).Should().BeFalse();

        var first = new ClaimsIdentity(authenticationType: "First");
        principal.AddIdentity(first);
        MfaPrincipal.HasSingleAccount(principal).Should().BeTrue();

        var second = new ClaimsIdentity(authenticationType: "Second");
        principal.AddIdentity(second);
        MfaPrincipal.HasSingleAccount(principal).Should().BeFalse();

        first.AddClaim(new Claim("account", "same", ClaimValueTypes.String, "issuer"));
        second.AddClaim(new Claim("account", "same", ClaimValueTypes.String, "issuer"));
        var mapping = new AuthenticationClaimConfig { Subject = new("account") };
        MfaPrincipal.HasSingleAccount(principal, mapping).Should().BeTrue();
        MfaPrincipal.HasSingleAccount(principal).Should().BeFalse();

        second.RemoveClaim(second.FindFirst("account")!);
        second.AddClaim(new Claim("account", "same", ClaimValueTypes.String, "other-issuer"));
        MfaPrincipal.HasSingleAccount(principal, mapping).Should().BeFalse();

        second.RemoveClaim(second.FindFirst("account")!);
        second.AddClaim(new Claim("account", "different", ClaimValueTypes.String, "issuer"));
        MfaPrincipal.HasSingleAccount(principal, mapping).Should().BeFalse();
    }

    [Theory]
    [DataMemberUnit(nameof(CompletionCases))]
    public void Completion_Should_Use_Authenticated_Unrestricted_Evidence(
        string scenario, ClaimsPrincipal principal, AuthenticationClaimConfig config, bool expected)
    {
        MfaPrincipal.IsCompleted(principal, config).Should().Be(expected, scenario);
        var user = new ScopedUser(config);
        user.SetUser(principal);
        MfaPrincipal.IsCompleted(user, config, out _).Should().Be(expected, scenario);
    }

    public static IEnumerable<object[]> CompletionCases()
    {
        var config = AuthenticationClaimConfig.Default;
        yield return ["anonymous", new ClaimsPrincipal(new ClaimsIdentity()), config, false];
        yield return ["password only", new ClaimsPrincipal(Identity("Password", "pwd")), config, false];
        yield return ["completed", new ClaimsPrincipal(Identity("Password", "pwd", MfaClaimValues.Amr)), config, true];
        yield return ["unauthenticated MFA claim", new ClaimsPrincipal([
            Identity("Password", "pwd"), Identity(null, MfaClaimValues.Amr)]), config, false];
        yield return ["authenticated secondary identity", new ClaimsPrincipal([
            Identity("Password", "pwd"), Identity("Federated", MfaClaimValues.Amr)]), config, true];
        yield return ["wrong marker casing", new ClaimsPrincipal(new ClaimsIdentity([new Claim("AMR", "mfa")], "cookie")), config, false];

        var setup = new ClaimsIdentity([new Claim(ClaimConventions.AuthenticationMethod, MfaClaimValues.MfaSetupRequired)]);
        yield return ["unauthenticated setup is ignored", new ClaimsPrincipal([
            Identity("Password", MfaClaimValues.Amr), setup]), config, true];

        foreach (var state in new[] { MfaClaimValues.MfaSetupRequired, MfaClaimValues.MfaInProgress })
        {
            var restricted = Identity("Password", MfaClaimValues.Amr);
            restricted.AddClaim(new Claim(ClaimConventions.AuthenticationMethod, state));
            yield return [state, new ClaimsPrincipal(restricted), config, false];
        }

        var customConfig = new AuthenticationClaimConfig { Mfa = new("acr", "urn:drn:test:mfa") };
        var customIdentity = new ClaimsIdentity([new Claim(customConfig.Mfa.ClaimType, customConfig.Mfa.ClaimValue)], "Federated");
        yield return ["configured MFA claim", new ClaimsPrincipal(customIdentity), customConfig, true];

        var multiValueConfig = new AuthenticationClaimConfig
        {
            Mfa = new("acr", ["urn:keycloak:loa:2", "urn:keycloak:loa:3"], ["https://idp.example.test/realms/drn"])
        };
        var trustedLoa = new ClaimsIdentity([
            new Claim("sub", "user", ClaimValueTypes.String, "https://idp.example.test/realms/drn"),
            new Claim("acr", "urn:keycloak:loa:3", ClaimValueTypes.String, "https://idp.example.test/realms/drn")
        ], "oidc");
        yield return ["multi-value trusted issuer", new ClaimsPrincipal(trustedLoa), multiValueConfig, true];

        var untrustedLoa = new ClaimsIdentity([
            new Claim("sub", "user", ClaimValueTypes.String, "https://untrusted.example.test"),
            new Claim("acr", "urn:keycloak:loa:3", ClaimValueTypes.String, "https://untrusted.example.test")
        ], "oidc");
        yield return ["multi-value untrusted issuer", new ClaimsPrincipal(untrustedLoa), multiValueConfig, false];

        var unacceptedLoa = new ClaimsIdentity([
            new Claim("sub", "user", ClaimValueTypes.String, "https://idp.example.test/realms/drn"),
            new Claim("acr", "urn:keycloak:loa:1", ClaimValueTypes.String, "https://idp.example.test/realms/drn")
        ], "oidc");
        yield return ["multi-value unaccepted value", new ClaimsPrincipal(unacceptedLoa), multiValueConfig, false];
    }

    [Fact]
    public void MfaClaimConfig_Should_Support_MultiValue_TrustedIssuers_And_ValueEquality()
    {
        var first = new MfaClaimConfig("amr", ["mfa", "hwk", "mfa"], ["https://idp.example", "https://idp.example"]);
        var equivalent = new MfaClaimConfig("amr", ["mfa", "hwk"], ["https://idp.example"]);
        var differentOrder = new MfaClaimConfig("amr", ["hwk", "mfa"], ["https://idp.example"]);
        var differentIssuer = new MfaClaimConfig("amr", ["mfa", "hwk"], ["https://other.example"]);

        first.ClaimValue.Should().Be("mfa");
        first.IssuedClaimValue.Should().BeNull();
        first.AcceptedValues.Should().Equal("mfa", "hwk");
        first.TrustedIssuers.Should().Equal("https://idp.example");
        first.Should().Be(equivalent);
        first.GetHashCode().Should().Be(equivalent.GetHashCode());
        first.Should().NotBe(differentOrder);
        first.Should().NotBe(differentIssuer);
        first.Matches(new Claim("amr", "hwk", ClaimValueTypes.String, "https://idp.example")).Should().BeTrue();
        first.Matches(new Claim("amr", "hwk", ClaimValueTypes.String, "https://other.example")).Should().BeFalse();
        first.Matches(new Claim("amr", "pwd", ClaimValueTypes.String, "https://idp.example")).Should().BeFalse();

        var explicitIssued = new MfaClaimConfig("amr", ["mfa", "hwk"], ["https://idp.example"], "mfa");
        explicitIssued.IssuedClaimValue.Should().Be("mfa");
        explicitIssued.Should().NotBe(first);
        new MfaClaimConfig("amr", "mfa").IssuedClaimValue.Should().Be("mfa");

        var emptyValues = () => new MfaClaimConfig("amr", []);
        emptyValues.Should().Throw<ArgumentException>();
        var emptyIssuers = () => new MfaClaimConfig("amr", ["mfa"], []);
        emptyIssuers.Should().Throw<ArgumentException>();
        var unacceptedIssued = () => new MfaClaimConfig("amr", ["mfa", "hwk"], issuedClaimValue: "otp");
        unacceptedIssued.Should().Throw<ArgumentException>();
        var blankValue = () => new MfaClaimConfig("amr", ["mfa", " "]);
        blankValue.Should().Throw<ArgumentException>();
        var blankIssuer = () => new MfaClaimConfig("amr", ["mfa"], [" "]);
        blankIssuer.Should().Throw<ArgumentException>();
    }

    [Theory]
    [DataInlineUnit(MfaClaimValues.MfaInProgress, MfaClaimValues.MfaSetupRequired)]
    [DataInlineUnit(MfaClaimValues.MfaSetupRequired, MfaClaimValues.MfaInProgress)]
    public void HasScopedState_Should_Support_Custom_ScopedUser_Fallbacks_And_Preserve_ScopedUser_Snapshots(
        string state, string otherState)
    {
        var authenticatedPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimConventions.AuthenticationMethod, state)], "cookie"));
        var principalOnlyUser = Substitute.For<IScopedUser>();
        principalOnlyUser.Principal.Returns(authenticatedPrincipal);
        MfaPrincipal.HasScopedState(principalOnlyUser, state).Should().BeTrue();
        MfaPrincipal.HasScopedState(principalOnlyUser, otherState).Should().BeFalse();

        var unauthenticatedPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimConventions.AuthenticationMethod, state)]));
        var unauthenticatedUser = Substitute.For<IScopedUser>();
        unauthenticatedUser.Principal.Returns(unauthenticatedPrincipal);
        MfaPrincipal.HasScopedState(unauthenticatedUser, state).Should().BeFalse();

        var methodOnlyUser = Substitute.For<IScopedUser>();
        methodOnlyUser.AuthenticationMethod.Returns(state);
        MfaPrincipal.HasScopedState(methodOnlyUser, state).Should().BeTrue();
        MfaPrincipal.HasScopedState(methodOnlyUser, otherState).Should().BeFalse();

        var groupIdentity = new ClaimsIdentity([new Claim(ClaimConventions.AuthenticationMethod, state)], "cookie");
        HashSet<Claim> groupClaims = [new Claim(ClaimConventions.AuthenticationMethod, state)];
        var claimGroupUser = Substitute.For<IScopedUser>();
        claimGroupUser.AuthenticationMethodClaim.Returns(new ClaimGroup(groupClaims, groupIdentity));
        MfaPrincipal.HasScopedState(claimGroupUser, state).Should().BeTrue();
        MfaPrincipal.HasScopedState(claimGroupUser, otherState).Should().BeFalse();

        var mutableIdentity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "user")], "cookie");
        var mutablePrincipal = new ClaimsPrincipal(mutableIdentity);
        var scoped = ScopedUser.FromClaimsPrincipal(mutablePrincipal);
        mutableIdentity.AddClaim(new Claim(ClaimConventions.AuthenticationMethod, state));
        MfaPrincipal.HasScopedState(scoped, state).Should().BeFalse();

        scoped.SetUser(mutablePrincipal);
        MfaPrincipal.HasScopedState(scoped, state).Should().BeTrue();
    }

    private static ClaimsIdentity Identity(string? authenticationType, params string[] methods) =>
        new(methods.Select(method => new Claim(ClaimConventions.AuthenticationMethodReference, method))
            .Append(new Claim(ClaimTypes.NameIdentifier, "same-user")), authenticationType);
}
