using DRN.Framework.Hosting.Identity;
using Microsoft.AspNetCore.Identity;
using Sample.Hosted.Identity;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace Sample.Hosted.Pages.User;

public sealed class ConfirmEmailModel(InitialAdminRegistration initialAdmin) : ConfirmEmailPageModel<SampleUser>
{
    protected override Task<IdentityResult> ConfirmAccountEmailAsync(UserManager<SampleUser> users, SampleUser user, string code, string? changedEmail) =>
        initialAdmin.ConfirmAccountEmailAsync(HttpContext, user, code, changedEmail);
}
