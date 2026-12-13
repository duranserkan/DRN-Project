using DRN.Framework.Utils.Auth;

namespace DRN.Test.Unit.Tests.Framework.Utils.Auth;

public class ClaimGroupTests
{
    private const string ClaimType = "permission";
    private const string PrimaryIssuer = "primary";
    private const string SecondaryIssuer = "secondary";

    [Fact]
    public void ClaimLookups_Should_Resolve_Primary_And_Explicit_Issuers()
    {
        var primary = new ClaimsIdentity(
            [new Claim(ClaimType, "read", ClaimValueTypes.String, PrimaryIssuer)],
            authenticationType: "Primary");
        var secondary = new ClaimsIdentity(
            [new Claim(ClaimType, "write", ClaimValueTypes.String, SecondaryIssuer)],
            authenticationType: "Secondary");
        var claims = primary.Claims.Concat(secondary.Claims).ToHashSet();
        var group = new ClaimGroup(claims, primary);

        group.GetValue().Should().Be("read");
        group.GetValue(SecondaryIssuer).Should().Be("write");
        group.ClaimExists().Should().BeTrue();
        group.ClaimExists(SecondaryIssuer).Should().BeTrue();
        group.ClaimExists("absent").Should().BeFalse();
        group.FindClaim("read").Should().BeSameAs(primary.Claims.Single());
        group.FindClaim("write", SecondaryIssuer).Should().BeSameAs(secondary.Claims.Single());
    }

    [Fact]
    public void Empty_Claim_Value_Should_Count_Only_For_The_Supplying_Issuer()
    {
        var primary = new ClaimsIdentity("Primary");
        var group = new ClaimGroup(new HashSet<Claim> { new(ClaimType, "", ClaimValueTypes.String, SecondaryIssuer) }, primary);
        group.ClaimExists().Should().BeFalse();
        group.ClaimExists(SecondaryIssuer).Should().BeTrue();
        group.GetValue(SecondaryIssuer).Should().BeEmpty();
    }
}
