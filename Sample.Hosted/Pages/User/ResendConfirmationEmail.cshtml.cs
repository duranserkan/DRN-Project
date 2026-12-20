using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity;
using Sample.Domain.SampleIdentity.Users;

namespace Sample.Hosted.Pages.User;

public class ResendConfirmationEmailModel : ResendConfirmationEmailPageModel<SampleUser>
{
    protected override ApiEndpoint ConfirmationEndpoint => Get.Endpoint.User.Identity.RegisterController.ConfirmEmail;
    protected override string RedirectPageName => Get.Page.User.ResendConfirmationEmail;
    protected override bool IncludeAccountSetup => true;
}
