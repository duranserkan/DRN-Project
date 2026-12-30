using DRN.Framework.Hosting.Identity;
using DRN.Framework.Utils.Auth;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using QRCoder;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace Sample.Hosted.Pages.User.Management;

public class EnableAuthenticator(SignInManager<SampleUser> signInManager,
    IOptions<AuthorizationOptions> authorization, AuthenticationClaimConfig claims)
    : EnableAuthenticatorPageModel<SampleUser>(signInManager, authorization, claims)
{
    protected override string LoginPageName => Get.Page.User.Login;
    protected override string LogoutPageName => Get.Page.User.Logout;

    public static string GenerateQrCodeImageAsBase64(string uri)
    {
        using var qrGenerator = new QRCodeGenerator();
        using var qrCodeData = qrGenerator.CreateQrCode(uri, QRCodeGenerator.ECCLevel.Q);
        using var qrCode = new Base64QRCode(qrCodeData);
        return qrCode.GetGraphic(20);
    }
}
