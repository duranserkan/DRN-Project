using Microsoft.AspNetCore.Identity;
using DRN.Test.Integration.Helpers;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;
using DRN.Test.Integration.Tests.Sample.Controller.Helpers;

namespace DRN.Test.Integration.Tests.Sample.Controller.User;

public class ProfilePictureControllerTests
{
    [Theory]
    [DataInline]
    public async Task Profile_Picture_Should_Return_Image_With_User_Id_And_Reject_No_User_Id_Route(DrnTestContext context)
    {
        var inbox = await context.ContainerContext.Mailpit.StartAsync();
        var clock = new MfaTestClock();
        using var client = await clock.CreateClientAsync<SampleProgram>(context);
        var endpoints = AuthenticationEndpoints.ForSample(inbox, clock);
        var currentCredentials = CredentialsProvider.GenerateCredentials();
        var currentUser = await AuthenticationHelper.AuthenticateClientAsync(client, currentCredentials, endpoints);
        using var scope = context.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var user = await userManager.FindByEmailAsync(currentUser.Email);
        user.Should().NotBeNull();

        var profilePicturePath = $"{Get.Endpoint.User.Profile.ProfilePicture.ControllerRoute}/{user.Id}";

        var ownResponse = await client.GetAsync(profilePicturePath);
        ownResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        ownResponse.Headers.CacheControl.Should().NotBeNull();
        ownResponse.Headers.CacheControl!.Private.Should().BeTrue();
        ownResponse.Headers.CacheControl.MaxAge.Should().Be(TimeSpan.FromSeconds(31536000));
        ownResponse.Headers.Vary.Should().Contain(["Cookie", "Authorization"]);

        var otherCredentials = CredentialsProvider.GenerateCredentials();
        var otherUser = new SampleUser
        {
            UserName = otherCredentials.EmailAddress,
            Email = otherCredentials.EmailAddress,
            EmailConfirmed = true
        };
        (await userManager.CreateAsync(otherUser)).Succeeded.Should().BeTrue();

        using var otherExistingResponse = await client.GetAsync($"{Get.Endpoint.User.Profile.ProfilePicture.ControllerRoute}/{otherUser.Id}");
        otherExistingResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);

        using var otherResponse = await client.GetAsync($"{Get.Endpoint.User.Profile.ProfilePicture.ControllerRoute}/other-account");
        otherResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var noUserIdResponse = await client.GetAsync(Get.Endpoint.User.Profile.ProfilePicture.ControllerRoute);
        noUserIdResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
