using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Utils.Auth;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace Sample.Hosted.Pages.User;

public class LoginModel(
    SignInManager<SampleUser> signInManager,
    IOptions<AuthorizationOptions> authorizationOptions,
    TimeProvider timeProvider,
    AuthenticationClaimConfig claimConfig)
    : LoginPageModel<SampleUser>(signInManager, authorizationOptions, timeProvider, claimConfig)
{
    protected override string HomePageName => Get.Page.Root.Home;
    protected override string MfaSetupPageName => Get.Page.User.Management.EnableAuthenticator;
    protected override string MfaChallengePageName => Get.Page.User.LoginWith2Fa;
    protected override ApiEndpoint ConfirmationEndpoint => Get.Endpoint.User.Identity.RegisterController.ConfirmEmail;
}
