using DRN.Framework.Hosting.Identity;
using DRN.Framework.Utils.Auth.MFA;
using static DRN.Framework.Testing.Providers.IdentityManagerSubstitutes;
using static DRN.Test.Unit.Tests.Sample.Identity.SampleIdentityTestSupport;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Routing;
using Sample.Hosted.Helpers;
using Sample.Hosted.Pages.User;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;
using IdentitySignInResult = Microsoft.AspNetCore.Identity.SignInResult;

namespace DRN.Test.Unit.Tests.Sample.Pages.User;

public class LoginWith2FaTests
{
    [Theory]
    [DataInlineUnit(null, 1)]
    [DataInlineUnit("0", 1)]
    [DataInlineUnit("1", 2)]
    [DataInlineUnit("not-a-number", 1)]
    [DataInlineUnit("-1", 1)]
    [DataInlineUnit("2147483647", 1)]
    public void TrackInvalidCodeAttempt_Should_Write_Incremented_Or_Reset_Attempt_Cookie(string? cookieValue, int expectedAttempts)
    {
        var context = new DefaultHttpContext();
        if (cookieValue != null)
            context.Request.Headers.Cookie = $"InvalidCodeAttempts={Uri.EscapeDataString(cookieValue)}";

        var attempts = LoginWith2Fa.TrackInvalidCodeAttempt(context);

        attempts.Should().Be(expectedAttempts);
        var setCookie = context.Response.Headers.SetCookie.ToString();
        setCookie.Should().Contain($"InvalidCodeAttempts={expectedAttempts}");
        setCookie.Should().Contain("httponly");
        setCookie.Should().Contain("samesite=strict");
        setCookie.Should().Contain("max-age=300");
    }

    [Fact]
    public void Attempt_Cookie_Should_Be_Essential_And_Bounded_By_The_Mfa_Lifetime()
    {
        var cookies = Substitute.For<IResponseCookies>();
        var context = new DefaultHttpContext();
        context.Request.Scheme = "https";
        var feature = Substitute.For<IResponseCookiesFeature>();
        feature.Cookies.Returns(cookies);
        context.Features.Set(feature);

        LoginWith2Fa.TrackInvalidCodeAttempt(context).Should().Be(1);

        cookies.Received(1).Append("InvalidCodeAttempts", "1", Arg.Is<CookieOptions>(options =>
            options.IsEssential && options.HttpOnly && options.Secure && options.SameSite == SameSiteMode.Strict &&
            options.MaxAge == IdentityMfaPolicy.PartialMfaLifetime));
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Invalid_Code_Should_Show_Retry_Guidance_Only_After_The_First_Attempt(bool repeated)
    {
        using var users = CreateUserManager<SampleUser>();
        var page = CreateChallenge(users, IdentitySignInResult.Failed);
        if (repeated) page.Request.Headers.Cookie = "InvalidCodeAttempts=1";

        (await page.OnPostAsync()).Should().BeOfType<PageResult>();

        page.Response.Headers.SetCookie.ToString().Should().Contain(repeated ? "InvalidCodeAttempts=2" : "InvalidCodeAttempts=1");
        const string guidance = "Invalid code again? Try logging out and back in.";
        if (repeated)
            page.ModelState[string.Empty]!.Errors.Should().ContainSingle(error => error.ErrorMessage == guidance);
        else
            page.ModelState.Values.SelectMany(entry => entry.Errors).Should().NotContain(error => error.ErrorMessage == guidance);
    }

    [Theory]
    [DataInlineUnit("expired")]
    [DataInlineUnit("locked")]
    [DataInlineUnit("success")]
    public async Task Challenge_End_Should_Clear_Attempts_And_Use_The_Host_Destination(string outcome)
    {
        using var users = CreateUserManager<SampleUser>();
        var page = CreateChallenge(users, outcome switch
        {
            "expired" => null,
            "locked" => IdentitySignInResult.LockedOut,
            _ => IdentitySignInResult.Success
        });

        var result = await page.OnPostAsync();

        var expected = outcome switch
        {
            "expired" => Get.Page.User.Login,
            "locked" => Get.Page.User.Lockout,
            _ => Get.Page.Root.Home
        };
        result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be(expected);
        page.Response.Headers.SetCookie.ToString().Should().Contain("InvalidCodeAttempts=;");
    }

    private static LoginWith2Fa CreateChallenge(UserManager<SampleUser> users, IdentitySignInResult? result)
    {
        var signIn = CreateSignInManager(users);
        var http = new DefaultHttpContext { User = CreatePrincipal(MfaClaimValues.MfaInProgress) };
        var user = new SampleUser { Id = "user-1" };
        signIn.GetTwoFactorAuthenticationUserAsync().Returns(result == null ? null : user);
        users.GetUserId(http.User).Returns(user.Id);
        users.GetUserIdAsync(user).Returns(user.Id);
        if (result != null) signIn.TwoFactorRecoveryCodeSignInAsync("abcde-fghij").Returns(result);
        return new LoginWith2Fa(signIn)
        {
            Login2FaModel = new Login2FaModel { UseRecoveryCode = true, TwoFactorCode = "abcde-fghij" },
            PageContext = new PageContext { HttpContext = http },
            Url = new UrlHelper(new ActionContext { RouteData = new() })
        };
    }
}
