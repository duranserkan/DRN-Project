using DRN.Framework.Hosting.Auth;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Auth;

public class MfaClaimPreservationTests
{
    [Fact]
    public void Direct_Preservation_Should_Require_Independent_Single_Identities()
    {
        var identity = Account("user", "issuer");
        var source = new ClaimsPrincipal(identity);
        var target = new ClaimsPrincipal(Account("user", "issuer"));
        var multiple = new ClaimsPrincipal([identity, Account("user", "issuer", "secondary")]);

        MfaClaimPreservation.CanPreserveDirectly(source, target).Should().BeTrue();
        MfaClaimPreservation.CanPreserveDirectly(source, new ClaimsPrincipal(identity)).Should().BeFalse();
        MfaClaimPreservation.CanPreserveDirectly(multiple, target).Should().BeFalse();
        MfaClaimPreservation.CanPreserveDirectly(target, multiple).Should().BeFalse();

        identity.Actor = Account("delegate", "issuer");
        MfaClaimPreservation.CanPreserveDirectly(source, target).Should().BeFalse();
        MfaClaimPreservation.CanPreserveDirectly(target, source).Should().BeFalse();
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public void Preserve_Should_Retain_Restrictions_When_Identities_Are_Shared(bool samePrincipal)
    {
        var identity = Account("user", "issuer");
        identity.AddClaim(new Claim(ClaimTypes.AuthenticationMethod, MfaClaimValues.MfaSetupRequired));
        var source = new ClaimsPrincipal(identity);

        var preserved = samePrincipal
            ? MfaClaimPreservation.Preserve(source, source, AuthenticationClaimConfig.Default)
            : MfaClaimPreservation.Preserve(source, identity, AuthenticationClaimConfig.Default);

        preserved.Should().BeTrue();
        MfaPrincipal.HasState(source, MfaClaimValues.MfaSetupRequired).Should().BeTrue();
    }

    [Theory]
    [DataInlineUnit("issuer", true)]
    [DataInlineUnit("different", false)]
    public void Renewal_Should_Bind_Each_Target_Identity_To_The_Original_Account(string secondIssuer, bool accepted)
    {
        var original = Account("user", "issuer");
        original.AddClaim(new Claim("amr", "mfa", ClaimValueTypes.String, "issuer"));
        original.AddClaim(new Claim("auth_time", "1700000000", ClaimValueTypes.Integer64, "issuer"));
        var first = Account("user", "issuer");
        first.AddClaim(new Claim("auth_time", "1800000000"));
        var second = Account("user", secondIssuer, "secondary");
        second.AddClaim(new Claim("auth_time", "1800000000"));
        var third = Account("user", "issuer", "tertiary");
        third.AddClaim(new Claim("amr", "mfa"));
        third.AddClaim(new Claim("auth_time", "1800000000"));
        var renewed = new ClaimsPrincipal([first, second, third]);

        MfaClaimPreservation.Preserve(new ClaimsPrincipal(original), renewed, AuthenticationClaimConfig.Default).Should().Be(accepted);

        ClaimsIdentity[] targets = [first, second, third];
        foreach (var target in targets)
        {
            target.HasClaim("auth_time", "1800000000").Should().BeFalse();
            target.HasClaim("amr", "mfa").Should().Be(accepted);
            target.HasClaim("auth_time", "1700000000").Should().Be(accepted);
        }
        MfaPrincipal.IsCompleted(renewed, AuthenticationClaimConfig.Default).Should().Be(accepted);
    }

    [Fact]
    public void Renewal_Should_Strip_All_Targets_When_Source_Ceremony_Is_Invalid()
    {
        var invalidSource = new ClaimsPrincipal([
            Account("user", "issuer"),
            Account("other-user", "issuer", "secondary")
        ]);
        var first = Account("user", "issuer");
        first.AddClaim(new Claim("amr", "mfa"));
        first.AddClaim(new Claim("auth_time", "1800000000"));
        var second = Account("user", "issuer", "secondary");
        second.AddClaim(new Claim("amr", "mfa"));
        second.AddClaim(new Claim("auth_time", "1800000000"));
        var renewed = new ClaimsPrincipal([first, second]);

        MfaClaimPreservation.Preserve(invalidSource, renewed, AuthenticationClaimConfig.Default).Should().BeFalse();

        ClaimsIdentity[] targets = [first, second];
        foreach (var target in targets)
        {
            target.FindAll("amr").Should().BeEmpty();
            target.FindAll("auth_time").Should().BeEmpty();
        }
    }

    [Theory]
    [DataInlineUnit("matching", true)]
    [DataInlineUnit("different-account", false)]
    [DataInlineUnit("different-issuer", false)]
    [DataInlineUnit("missing-source", false)]
    [DataInlineUnit("missing-target", false)]
    [DataInlineUnit("ambiguous-source", false)]
    [DataInlineUnit("ambiguous-target", false)]
    [DataInlineUnit("unconfigured-subject", true)]
    [DataInlineUnit("conflicting-case-variant", false)]
    [DataInlineUnit("conflicting-secondary", false)]
    public void Renewal_Should_Validate_Configured_Subject_Claim(string scenario, bool expected)
    {
        var sourceIdentity = new ClaimsIdentity([
            new Claim("uid", scenario == "different-account" ? "other" : "user", ClaimValueTypes.String,
                scenario == "different-issuer" ? "other-issuer" : "issuer"),
            new Claim("amr", "mfa"),
            new Claim("auth_time", "1700000000")
        ], "cookie");
        var target = new ClaimsIdentity([new Claim("uid", "user", ClaimValueTypes.String, "issuer")], "cookie");
        target.AddClaim(new Claim("auth_time", "1800000000"));
        var source = new ClaimsPrincipal(sourceIdentity);
        if (scenario == "missing-source")
            sourceIdentity.RemoveClaim(sourceIdentity.FindFirst("uid")!);
        if (scenario == "missing-target")
            target.RemoveClaim(target.FindFirst("uid")!);
        if (scenario == "ambiguous-source")
            sourceIdentity.AddClaim(new Claim("uid", "other", ClaimValueTypes.String, "issuer"));
        if (scenario == "ambiguous-target")
            target.AddClaim(new Claim("uid", "other", ClaimValueTypes.String, "issuer"));
        if (scenario == "unconfigured-subject")
            sourceIdentity.AddClaim(new Claim("sub", "other", ClaimValueTypes.String, "issuer"));
        if (scenario == "conflicting-case-variant")
            sourceIdentity.AddClaim(new Claim("UID", "other", ClaimValueTypes.String, "issuer"));
        if (scenario == "conflicting-secondary")
            source.AddIdentity(new ClaimsIdentity([new Claim("uid", "other", ClaimValueTypes.String, "issuer")], "secondary"));

        MfaClaimPreservation.Preserve(source, target, new AuthenticationClaimConfig { Subject = new("uid") }).Should().Be(expected);

        target.HasClaim("amr", "mfa").Should().Be(expected);
        target.HasClaim("auth_time", "1700000000").Should().Be(expected);
        target.HasClaim("auth_time", "1800000000").Should().BeFalse();
    }

    [Theory]
    [DataInlineUnit("amr", "mfa", "other-user", "issuer", false, false)]
    [DataInlineUnit("amr", "mfa", "user", "other-issuer", false, false)]
    [DataInlineUnit("completed", "yes", "other-user", "issuer", false, false)]
    [DataInlineUnit("completed", "yes", "user", "other-issuer", false, false)]
    [DataInlineUnit("amr", "mfa", "other-user", "issuer", true, false)]
    [DataInlineUnit("completed", "yes", "other-user", "issuer", true, false)]
    [DataInlineUnit("amr", "mfa", "user", "issuer", false, true)]
    [DataInlineUnit("completed", "yes", "user", "issuer", false, true)]
    [DataInlineUnit("amr", "mfa", "user", "issuer", true, true)]
    [DataInlineUnit("completed", "yes", "user", "issuer", true, true)]
    public void Renewal_Should_Bind_Mfa_To_The_Renewed_Account(
        string claimType, string claimValue, string subject, string issuer, bool hasTimestamp, bool expected)
    {
        var config = new AuthenticationClaimConfig { Mfa = new(claimType, claimValue) };
        var primary = Account("user", "issuer");
        var secondary = Account(subject, issuer, "secondary");
        secondary.AddClaim(new Claim(claimType, claimValue));
        if (hasTimestamp)
            secondary.AddClaim(new Claim("auth_time", "1700000000"));
        var source = new ClaimsPrincipal([primary, secondary]);
        var target = Account("user", "issuer", "renewed");

        MfaPrincipal.IsCompleted(source, config).Should().Be(expected);
        MfaClaimPreservation.Preserve(source, target, config);

        target.HasClaim(claimType, claimValue).Should().Be(expected);
        target.HasClaim("auth_time", "1700000000").Should().Be(hasTimestamp && expected);
        var renewed = new ClaimsPrincipal(target);
        MfaPrincipal.IsCompleted(renewed, config).Should().Be(expected);

        var nextTarget = Account("user", "issuer", "renewed-again");
        MfaClaimPreservation.Preserve(renewed, nextTarget, config);
        MfaPrincipal.IsCompleted(new ClaimsPrincipal(nextTarget), config).Should().Be(expected);
        nextTarget.HasClaim(claimType, claimValue).Should().Be(expected);
        nextTarget.HasClaim("auth_time", "1700000000").Should().Be(hasTimestamp && expected);
    }

    [Theory]
    [DataInlineUnit("different-target")]
    [DataInlineUnit("missing-source")]
    [DataInlineUnit("missing-target")]
    [DataInlineUnit("ambiguous-source")]
    [DataInlineUnit("ambiguous-target")]
    [DataInlineUnit("anonymous-target")]
    [DataInlineUnit("conflicting-secondary")]
    public void Renewal_Should_Not_Copy_Markers_When_Account_Binding_Is_Invalid(string scenario)
    {
        var identity = Account("user", "issuer");
        identity.AddClaim(new Claim("amr", "mfa"));
        var source = new ClaimsPrincipal(identity);
        var target = Account(scenario == "different-target" ? "other-user" : "user", "issuer",
            scenario == "anonymous-target" ? null : "renewed");
        target.AddClaim(new Claim("auth_time", "1800000000"));

        if (scenario == "missing-source")
            identity.RemoveClaim(identity.FindFirst(ClaimTypes.NameIdentifier)!);
        if (scenario == "missing-target")
            target.RemoveClaim(target.FindFirst(ClaimTypes.NameIdentifier)!);
        if (scenario == "ambiguous-source")
            identity.AddClaim(new Claim("sub", "other-user", ClaimValueTypes.String, "issuer"));
        if (scenario == "ambiguous-target")
            target.AddClaim(new Claim("sub", "other-user", ClaimValueTypes.String, "issuer"));
        if (scenario == "conflicting-secondary")
            source.AddIdentity(Account("other-user", "issuer", "secondary"));

        MfaClaimPreservation.Preserve(source, target, AuthenticationClaimConfig.Default);

        target.FindAll("amr").Should().BeEmpty();
        target.FindAll("auth_time").Should().BeEmpty();
        MfaPrincipal.IsCompleted(new ClaimsPrincipal(target), AuthenticationClaimConfig.Default).Should().BeFalse();
    }

    [Fact]
    public void Renewal_Should_Bind_Sub_Claims_And_Ignore_Unauthenticated_Accounts()
    {
        var identity = new ClaimsIdentity([
            new Claim("sub", "user", ClaimValueTypes.String, "issuer"),
            new Claim("amr", "mfa")
        ], "cookie");
        var source = new ClaimsPrincipal([identity, Account("other-user", "other-issuer", null)]);
        var target = Account("user", "issuer", "renewed");

        MfaClaimPreservation.Preserve(source, target, AuthenticationClaimConfig.Default);

        MfaPrincipal.IsCompleted(new ClaimsPrincipal(target), AuthenticationClaimConfig.Default).Should().BeTrue();
    }

    [Theory]
    [DataInlineUnit("amr", "mfa", "paired", true, ClaimsIdentity.DefaultIssuer)]
    [DataInlineUnit("amr", "mfa", "split", false, ClaimsIdentity.DefaultIssuer)]
    [DataInlineUnit("amr", "mfa", "factory", false, ClaimsIdentity.DefaultIssuer)]
    [DataInlineUnit("amr", "mfa", "untrusted-marker", false, ClaimsIdentity.DefaultIssuer)]
    [DataInlineUnit("completed", "yes", "paired", true, ClaimsIdentity.DefaultIssuer)]
    [DataInlineUnit("completed", "yes", "split", false, ClaimsIdentity.DefaultIssuer)]
    [DataInlineUnit("completed", "yes", "factory", false, ClaimsIdentity.DefaultIssuer)]
    [DataInlineUnit("completed", "yes", "untrusted-marker", false, ClaimsIdentity.DefaultIssuer)]
    [DataInlineUnit("amr", "mfa", "paired", true, "trusted-provider")]
    [DataInlineUnit("amr", "mfa", "split", false, "trusted-provider")]
    [DataInlineUnit("amr", "mfa", "factory", false, "trusted-provider")]
    [DataInlineUnit("amr", "mfa", "untrusted-marker", false, "trusted-provider")]
    [DataInlineUnit("completed", "yes", "paired", true, "trusted-provider")]
    [DataInlineUnit("completed", "yes", "split", false, "trusted-provider")]
    [DataInlineUnit("completed", "yes", "factory", false, "trusted-provider")]
    [DataInlineUnit("completed", "yes", "untrusted-marker", false, "trusted-provider")]
    public void Renewal_Should_Not_Promote_Unpaired_Evidence_To_Recent_Mfa(
        string claimType, string claimValue, string scenario, bool expected, string issuer)
    {
        var config = new AuthenticationClaimConfig { Mfa = new(claimType, claimValue) };
        var now = DateTimeOffset.FromUnixTimeSeconds(1700000000);
        var identity = Account("user", issuer);
        identity.AddClaim(new Claim("auth_time", "1700000000", ClaimValueTypes.Integer64, issuer));
        var secondary = Account("user", issuer, "secondary");
        var target = Account("user", issuer, "renewed");
        var markerIdentity = scenario == "split" ? secondary : scenario == "factory" ? target : identity;
        markerIdentity.AddClaim(new Claim(claimType, claimValue, ClaimValueTypes.String,
            scenario == "untrusted-marker" ? "other-issuer" : issuer));
        var source = new ClaimsPrincipal([identity, secondary]);

        MfaPrincipal.IsRecent(source, config, issuer, TimeSpan.Zero, now).Should().Be(expected);

        MfaClaimPreservation.Preserve(source, target, config);

        var renewed = new ClaimsPrincipal(target);
        MfaPrincipal.IsCompleted(renewed, config).Should().Be(scenario != "factory");
        MfaPrincipal.IsRecent(renewed, config, issuer, TimeSpan.Zero, now).Should().Be(expected);
        target.HasClaim("auth_time", "1700000000").Should().Be(expected || scenario == "factory");
        if (scenario == "factory")
            target.FindAll(claimType).Should().BeEmpty();
        else
            target.FindAll(claimType).Should().ContainSingle().Which.Issuer.Should()
                .Be(scenario == "untrusted-marker" ? "other-issuer" : issuer);

        var nextTarget = Account("user", issuer, "renewed-again");
        MfaClaimPreservation.Preserve(renewed, nextTarget, config);
        MfaPrincipal.IsRecent(new ClaimsPrincipal(nextTarget), config, issuer, TimeSpan.Zero, now)
            .Should().Be(expected);
    }

    [Theory]
    [DataInlineUnit("issuer")]
    [DataInlineUnit("other-issuer")]
    public void Renewal_Should_Prefer_The_Account_Issuers_Paired_Ceremony(string firstIssuer)
    {
        var first = Account("user", "issuer");
        first.AddClaim(new Claim("amr", "mfa", ClaimValueTypes.String, firstIssuer));
        first.AddClaim(new Claim("amr", "otp", ClaimValueTypes.String, firstIssuer));
        var paired = Account("user", "issuer", "secondary");
        paired.AddClaim(new Claim("amr", "mfa", ClaimValueTypes.String, "issuer"));
        paired.AddClaim(new Claim("auth_time", "1700000000", ClaimValueTypes.Integer64, "issuer"));
        var target = Account("user", "issuer");
        var config = AuthenticationClaimConfig.Default;

        MfaClaimPreservation.Preserve(new ClaimsPrincipal([first, paired]), target, config).Should().BeTrue();

        target.FindAll("amr").Should().ContainSingle().Which.Issuer.Should().Be("issuer");
        MfaPrincipal.IsRecent(new ClaimsPrincipal(target), config, "issuer", TimeSpan.Zero,
            DateTimeOffset.FromUnixTimeSeconds(1700000000)).Should().BeTrue();
    }

    [Theory]
    [DataInlineUnit(MfaClaimValues.MfaSetupRequired, MfaClaimValues.MfaInProgress, false)]
    [DataInlineUnit(MfaClaimValues.MfaInProgress, MfaClaimValues.MfaSetupRequired, false)]
    [DataInlineUnit(MfaClaimValues.MfaSetupRequired, MfaClaimValues.MfaSetupRequired, true)]
    [DataInlineUnit(MfaClaimValues.MfaInProgress, MfaClaimValues.MfaInProgress, true)]
    public void Renewal_Should_Require_A_Consistent_Pending_State(string firstState, string secondState, bool accepted)
    {
        var first = Account("user", "issuer");
        var second = Account("user", "issuer", "secondary");
        first.AddClaim(new Claim(ClaimTypes.AuthenticationMethod, firstState));
        second.AddClaim(new Claim(ClaimTypes.AuthenticationMethod, secondState));
        var target = Account("user", "issuer");

        MfaClaimPreservation.Preserve(new ClaimsPrincipal([first, second]), target, AuthenticationClaimConfig.Default)
            .Should().Be(accepted);

        target.HasClaim(ClaimTypes.AuthenticationMethod, firstState).Should().Be(accepted);
        MfaPrincipal.IsRestricted(new ClaimsPrincipal(target)).Should().Be(accepted);
    }

    [Fact]
    public void Renewal_Should_Preserve_The_Issued_Restriction_When_Method_Type_Casing_Differs()
    {
        var method = ClaimTypes.AuthenticationMethod.ToUpperInvariant();
        var original = Account("user", "issuer");
        original.AddClaim(new Claim(method, MfaClaimValues.MfaSetupRequired));
        original.AddClaim(new Claim("amr", "mfa"));
        var target = Account("user", "issuer");
        target.AddClaim(new Claim(method, MfaClaimValues.MfaInProgress));
        var source = new ClaimsPrincipal(original);
        var config = AuthenticationClaimConfig.Default;

        MfaPrincipal.IsRestricted(source).Should().BeTrue();
        MfaClaimPreservation.Preserve(source, target, config).Should().BeTrue();

        target.HasClaim(ClaimTypes.AuthenticationMethod, MfaClaimValues.MfaSetupRequired).Should().BeTrue();
        target.HasClaim(ClaimTypes.AuthenticationMethod, MfaClaimValues.MfaInProgress).Should().BeFalse();
        MfaPrincipal.IsCompleted(new ClaimsPrincipal(target), config).Should().BeFalse();
    }

    [Theory]
    [DataInlineUnit("amr", "mfa")]
    [DataInlineUnit("completed", "yes")]
    public void Renewal_Should_Discard_Factory_Markers_And_Preserve_Original_Provenance(string claimType, string claimValue)
    {
        const string issuer = "trusted-provider";
        var config = new AuthenticationClaimConfig { Mfa = new(claimType, claimValue) };
        var now = DateTimeOffset.FromUnixTimeSeconds(1700000000);
        var original = new Claim(claimType, claimValue, ClaimValueTypes.String, issuer, "original-provider");
        original.Properties.Add("provenance", "validated");
        var identity = Account("user", issuer);
        identity.AddClaim(original);
        identity.AddClaim(new Claim("auth_time", "1700000000", ClaimValueTypes.Integer64, issuer));
        var source = new ClaimsPrincipal(identity);
        var target = Account("user", issuer, "renewed");
        target.AddClaim(new Claim(claimType, claimValue));

        MfaClaimPreservation.Preserve(source, target, config);
        MfaClaimPreservation.Preserve(source, target, config);

        target.FindAll(claimType).Should().ContainSingle();
        var preserved = target.FindAll(claimType).Single(claim => claim.Issuer == issuer);
        preserved.ValueType.Should().Be(original.ValueType);
        preserved.Value.Should().Be(original.Value);
        preserved.Issuer.Should().Be(original.Issuer);
        preserved.OriginalIssuer.Should().Be(original.OriginalIssuer);
        preserved.Properties.Should().BeEquivalentTo(original.Properties);
        preserved.Subject.Should().BeSameAs(target);
        MfaPrincipal.IsRecent(new ClaimsPrincipal(target), config, issuer, TimeSpan.Zero, now).Should().BeTrue();
    }

    [Fact]
    public void Renewal_Should_Preserve_Original_Time_And_Provenance_Without_Duplicates()
    {
        var original = new Claim("auth_time", "1700000000", ClaimValueTypes.Integer64, "issuer", "original-issuer");
        original.Properties.Add("provenance", "validated");
        var identity = Account("user", "issuer");
        identity.AddClaim(original);
        identity.AddClaim(original.Clone());
        var source = new ClaimsPrincipal(identity);
        var target = Account("user", "issuer", "renewed");
        target.AddClaim(new Claim("auth_time", "1800000000"));

        MfaClaimPreservation.Preserve(source, target, AuthenticationClaimConfig.Default);
        MfaClaimPreservation.Preserve(source, target, AuthenticationClaimConfig.Default);

        var preserved = target.FindAll("auth_time").Should().ContainSingle().Which;
        preserved.Value.Should().Be(original.Value);
        preserved.ValueType.Should().Be(original.ValueType);
        preserved.Issuer.Should().Be(original.Issuer);
        preserved.OriginalIssuer.Should().Be(original.OriginalIssuer);
        preserved.Properties.Should().BeEquivalentTo(original.Properties);
        preserved.Subject.Should().BeSameAs(target);
    }

    [Theory]
    [DataInlineUnit((string?)null)]
    [DataInlineUnit("")]
    [DataInlineUnit("-1")]
    [DataInlineUnit("1.5")]
    [DataInlineUnit(" 1700000000")]
    [DataInlineUnit("253402300800")]
    [DataInlineUnit("9999999999999999999999999")]
    public void Renewal_Should_Not_Create_Time_When_Original_Is_Missing_Or_Invalid(string? value)
    {
        var identity = Account("user", "issuer");
        if (value != null)
            identity.AddClaim(new Claim("auth_time", value));
        var target = Account("user", "issuer");
        target.AddClaim(new Claim("auth_time", "1800000000"));

        // A custom MFA mapping must not bypass timestamp validation.
        MfaClaimPreservation.Preserve(new ClaimsPrincipal(identity), target,
            new AuthenticationClaimConfig { Mfa = new("auth_time", string.IsNullOrWhiteSpace(value) ? "missing" : value) });

        target.FindAll("auth_time").Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("other-user", "issuer", true)]
    [DataInlineUnit("user", "other-issuer", true)]
    [DataInlineUnit("user", "issuer", false)]
    [DataInlineUnit("", "issuer", true)]
    public void Renewal_Should_Reject_Time_From_Unbound_Identity(string subject, string issuer, bool authenticated)
    {
        var identity = Account(subject, issuer, authenticated ? "cookie" : null);
        identity.AddClaim(new Claim("auth_time", "1700000000"));
        var target = Account("user", "issuer");

        MfaClaimPreservation.Preserve(new ClaimsPrincipal(identity), target, AuthenticationClaimConfig.Default);

        target.FindAll("auth_time").Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("1700000001", "issuer", "issuer", "user")]
    [DataInlineUnit("1700000000", "other-issuer", "issuer", "user")]
    [DataInlineUnit("1700000000", "issuer", "other-original", "user")]
    [DataInlineUnit("1700000000", "issuer", "issuer", "other-user")]
    public void Renewal_Should_Reject_Conflicting_Authenticated_Evidence(string value, string issuer, string originalIssuer, string subject)
    {
        var identity = Account("user", "issuer");
        identity.AddClaim(new Claim("auth_time", "1700000000", ClaimValueTypes.Integer64, "issuer"));
        var secondary = Account(subject, "issuer");
        secondary.AddClaim(new Claim("auth_time", value, ClaimValueTypes.Integer64, issuer, originalIssuer));
        var target = Account("user", "issuer");

        MfaClaimPreservation.Preserve(new ClaimsPrincipal([identity, secondary]), target, AuthenticationClaimConfig.Default);

        target.FindAll("auth_time").Should().BeEmpty();
    }

    private static ClaimsIdentity Account(string subject, string issuer, string? authenticationType = "cookie") =>
        new([new Claim(ClaimTypes.NameIdentifier, subject, ClaimValueTypes.String, issuer)], authenticationType);

    [Fact]
    public void Renewal_Should_Ignore_Unauthenticated_Time_And_Reject_Ambiguous_Target()
    {
        var identity = Account("user", "issuer");
        identity.AddClaim(new Claim("auth_time", "1700000000"));
        var secondary = Account("other", "other-issuer", null);
        secondary.AddClaim(new Claim("auth_time", "1800000000"));
        var source = new ClaimsPrincipal([identity, secondary]);
        var target = Account("user", "issuer");

        MfaClaimPreservation.Preserve(source, target, AuthenticationClaimConfig.Default);
        target.FindAll("auth_time").Should().ContainSingle().Which.Value.Should().Be("1700000000");

        target.AddClaim(new Claim("sub", "another-user", ClaimValueTypes.String, "issuer"));
        MfaClaimPreservation.Preserve(source, target, AuthenticationClaimConfig.Default);
        target.FindAll("auth_time").Should().BeEmpty();

        var anonymousTarget = Account("user", "issuer", null);
        MfaClaimPreservation.Preserve(source, anonymousTarget, AuthenticationClaimConfig.Default);
        anonymousTarget.FindAll("auth_time").Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("acr", "urn:test:mfa")]
    [DataInlineUnit("amr", "mfa")]
    public void Preserve_Should_Copy_Only_The_Methods_Of_The_Completing_Identity(string claimType, string claimValue)
    {
        var config = new AuthenticationClaimConfig { Mfa = new(claimType, claimValue) };
        var source = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, "user"),
            new Claim("amr", "pwd"),
            new Claim("amr", "mfa"),
            new Claim(claimType, claimValue),
            new Claim("permission", "admin")
        ], "cookie"));
        var secondary = Account("user", ClaimsIdentity.DefaultIssuer, "secondary");
        secondary.AddClaim(new Claim("amr", "otp"));
        source.AddIdentity(secondary);
        var target = Account("user", ClaimsIdentity.DefaultIssuer);
        target.AddClaim(new Claim("amr", "pwd"));

        MfaClaimPreservation.Preserve(source, target, config);
        MfaClaimPreservation.Preserve(source, target, config);

        target.FindAll("amr").Select(c => c.Value).Should().BeEquivalentTo("pwd", "mfa");
        var assurance = new MfaClaimConfig("amr", "otp");
        MfaPrincipal.IsPhishingResistant(source, config, ClaimsIdentity.DefaultIssuer, assurance).Should().BeFalse();
        MfaPrincipal.IsPhishingResistant(new ClaimsPrincipal(target), config, ClaimsIdentity.DefaultIssuer, assurance).Should().BeFalse();
        target.FindAll(claimType).Count(c => c.Value == claimValue).Should().Be(1);
        target.HasClaim("permission", "admin").Should().BeFalse();
    }

    [Theory]
    [DataInlineUnit(true, "mfa", true)]
    [DataInlineUnit(false, "mfa", false)]
    [DataInlineUnit(true, "admin", false)]
    public void Preserve_Should_Require_Authenticated_Exact_Custom_Marker(bool authenticated, string value, bool expected)
    {
        var source = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, "user"),
            new Claim("permission", value),
            new Claim("amr", "pwd")
        ], authenticated ? "cookie" : null));
        var target = Account("user", ClaimsIdentity.DefaultIssuer);

        MfaClaimPreservation.Preserve(source, target, new AuthenticationClaimConfig { Mfa = new("permission", "mfa") });

        target.HasClaim("permission", "mfa").Should().Be(expected);
        target.HasClaim("permission", "admin").Should().BeFalse();
        target.HasClaim("amr", "pwd").Should().Be(authenticated);
    }

    [Fact]
    public void Preserve_Should_Gate_MultiValue_And_Amr_Markers_By_TrustedIssuers_And_Clean_Ceremony_Claims()
    {
        var config = new AuthenticationClaimConfig
        {
            Mfa = new("amr", ["mfa", "hwk"], ["https://trusted.idp"])
        };
        var source = new ClaimsPrincipal([
            new ClaimsIdentity([
                new Claim(ClaimTypes.NameIdentifier, "user", ClaimValueTypes.String, "https://trusted.idp"),
                new Claim("amr", "pwd", ClaimValueTypes.String, "https://other.idp"),
                new Claim("amr", "mfa", ClaimValueTypes.String, "https://other.idp"),
                new Claim("amr", "hwk", ClaimValueTypes.String, "https://trusted.idp")
            ], "oidc")
        ]);
        var target = Account("user", "https://trusted.idp");
        target.AddClaim(new Claim("amr", "hwk"));
        target.AddClaim(new Claim("auth_time", "1800000000"));
        target.AddClaim(new Claim(ClaimTypes.AuthenticationMethod, "legacy"));

        MfaClaimPreservation.Preserve(source, target, config).Should().BeTrue();

        target.FindAll("amr").Should().HaveCount(2)
            .And.Contain(c => c.Value == "pwd" && c.Issuer == "https://other.idp")
            .And.Contain(c => c.Value == "hwk" && c.Issuer == "https://trusted.idp");
        target.FindAll("auth_time").Should().BeEmpty();
        target.FindAll(ClaimTypes.AuthenticationMethod).Should().BeEmpty();

        MfaClaimPreservation.RemoveCeremonyClaims(target, config.Mfa);
        target.FindAll("amr").Should().BeEmpty();

        var nullSource = () => MfaClaimPreservation.Preserve((ClaimsPrincipal)null!, target, config);
        nullSource.Should().Throw<ArgumentNullException>().WithParameterName("source");
        var nullTarget = () => MfaClaimPreservation.RemoveCeremonyClaims(null!, config.Mfa);
        nullTarget.Should().Throw<ArgumentNullException>().WithParameterName("target");
    }

    [Fact]
    public void Preserve_Should_Reject_CaseVariant_Mfa_Markers_And_Strip_CaseVariant_Custom_Markers()
    {
        var trustedConfig = new AuthenticationClaimConfig
        {
            Mfa = new("amr", ["mfa", "hwk"], ["https://trusted.idp"])
        };
        var trustedSource = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, "user", ClaimValueTypes.String, "https://trusted.idp"),
            new Claim("amr", "pwd", ClaimValueTypes.String, "https://other.idp"),
            new Claim("AMR", "mfa", ClaimValueTypes.String, "https://other.idp"),
            new Claim("AMR", "hwk", ClaimValueTypes.String, "https://trusted.idp")
        ], "oidc"));
        var trustedTarget = Account("user", "https://trusted.idp");

        MfaClaimPreservation.Preserve(trustedSource, trustedTarget, trustedConfig).Should().BeTrue();

        var preserved = trustedTarget.FindAll("amr").Should().ContainSingle().Which;
        preserved.Type.Should().Be("amr");
        preserved.Value.Should().Be("pwd");
        preserved.Issuer.Should().Be("https://other.idp");
        trustedTarget.HasClaim("amr", "mfa").Should().BeFalse();
        trustedTarget.HasClaim("amr", "hwk").Should().BeFalse();
        var trustedScoped = ScopedUser.FromClaimsPrincipal(new ClaimsPrincipal(trustedTarget));
        trustedScoped.Amr.Should().Be("pwd");
        trustedScoped.ValueExists("amr", "mfa").Should().BeFalse();
        MfaPrincipal.IsCompleted(new ClaimsPrincipal(trustedTarget), trustedConfig).Should().BeFalse();

        var defaultSource = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, "user", ClaimValueTypes.String, "issuer"),
            new Claim("AMR", "mfa", ClaimValueTypes.String, "issuer")
        ], "cookie"));
        var defaultTarget = Account("user", "issuer");

        MfaClaimPreservation.Preserve(defaultSource, defaultTarget, AuthenticationClaimConfig.Default).Should().BeTrue();

        defaultTarget.FindAll("amr").Should().BeEmpty();
        ScopedUser.FromClaimsPrincipal(new ClaimsPrincipal(defaultTarget)).Amr.Should().BeNull();

        var customConfig = new AuthenticationClaimConfig { Mfa = new("acr", "urn:test:mfa") };
        var customSource = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, "user", ClaimValueTypes.String, "issuer"),
            new Claim("ACR", "urn:test:mfa", ClaimValueTypes.String, "issuer")
        ], "oidc"));
        var customTarget = Account("user", "issuer");
        customTarget.AddClaim(new Claim("ACR", "urn:test:mfa", ClaimValueTypes.String, "issuer"));

        MfaClaimPreservation.Preserve(customSource, customTarget, customConfig).Should().BeTrue();

        customTarget.FindAll("acr").Should().BeEmpty();
        MfaPrincipal.IsCompleted(new ClaimsPrincipal(customTarget), customConfig).Should().BeFalse();
    }

    [Theory]
    [DataInlineUnit("uppercase-only", false)]
    [DataInlineUnit("conflicting-uppercase", false)]
    [DataInlineUnit("matching-uppercase-first", true)]
    public void Preserve_Should_Require_Exact_AuthenticationTime_And_Fail_Closed_On_CaseVariant_Conflicts(
        string scenario, bool expectTimestamp)
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1700000000);
        var identity = Account("user", "issuer");
        if (scenario == "uppercase-only")
            identity.AddClaim(new Claim("AUTH_TIME", "1700000000", ClaimValueTypes.Integer64, "issuer"));
        if (scenario == "conflicting-uppercase")
        {
            identity.AddClaim(new Claim("amr", "mfa", ClaimValueTypes.String, "issuer"));
            identity.AddClaim(new Claim("auth_time", "1700000000", ClaimValueTypes.Integer64, "issuer"));
            identity.AddClaim(new Claim("AUTH_TIME", "1800000000", ClaimValueTypes.Integer64, "issuer"));
        }
        if (scenario == "matching-uppercase-first")
        {
            identity.AddClaim(new Claim("amr", "mfa", ClaimValueTypes.String, "issuer"));
            identity.AddClaim(new Claim("AUTH_TIME", "1700000000", ClaimValueTypes.Integer64, "issuer"));
            identity.AddClaim(new Claim("auth_time", "1700000000", ClaimValueTypes.Integer64, "issuer"));
        }

        var target = Account("user", "issuer");

        MfaClaimPreservation.Preserve(new ClaimsPrincipal(identity), target, AuthenticationClaimConfig.Default).Should().BeTrue();

        if (expectTimestamp)
        {
            var preserved = target.FindAll("auth_time").Should().ContainSingle().Which;
            preserved.Type.Should().Be("auth_time");
            preserved.Value.Should().Be("1700000000");
            MfaPrincipal.IsRecent(new ClaimsPrincipal(target), AuthenticationClaimConfig.Default, "issuer", TimeSpan.Zero, now)
                .Should().BeTrue();
        }
        else
        {
            target.FindAll("auth_time").Should().BeEmpty();
            MfaPrincipal.IsRecent(new ClaimsPrincipal(target), AuthenticationClaimConfig.Default, "issuer", TimeSpan.Zero, now)
                .Should().BeFalse();
        }
    }
}
