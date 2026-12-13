using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Scope;
using Sample.Domain.SampleIdentity.Users;
using Sample.Hosted.Helpers;

namespace DRN.Test.Unit.Tests.Sample;

public class RequestHelperTests
{
    [Theory]
    [DataInlineUnit]
    public void Helpers_Should_Read_The_Current_User_After_A_Scope_Change(DrnTestContextUnit context)
    {
        var accountId = Guid.NewGuid();
        var identity = new ClaimsIdentity([
            new Claim(ClaimTypes.Role, UserRoles.SystemAdmin),
            new Claim(UserClaims.PPVersion, "7"),
            new Claim(UserClaims.SlimUI, "true"),
            new Claim(UserClaims.AccountId, accountId.ToString())
        ], "Test");
        ScopeContext.InitializeForTest(context, scopedUser: ScopedUser.FromClaimsPrincipal(new ClaimsPrincipal(identity)));

        Get.Role.System.Admin.Should().BeTrue();
        Get.Claim.Profile.PPVersion.Should().Be(7);
        Get.Claim.Profile.SlimUi.Should().BeTrue();
        Get.RateLimit.AccountPartition.Should().Be($"account:{accountId:N}");
        Get.RateLimit.TenantPartition.Should().BeNull();

        ScopeContext.InitializeForTest(context);

        Get.Role.System.Admin.Should().BeFalse();
        Get.Claim.Profile.PPVersion.Should().Be(0);
        Get.Claim.Profile.SlimUi.Should().BeFalse();
        Get.RateLimit.AccountPartition.Should().BeNull();
    }
}
