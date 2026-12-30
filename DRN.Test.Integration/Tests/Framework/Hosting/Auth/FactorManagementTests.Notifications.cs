using DRN.Framework.Hosting.Identity;
using DRN.Test.Integration.Helpers;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.EntityFrameworkCore;
using Sample.Domain.SampleIdentity.Users;
using Sample.Infra.Databases.SampleIdentity;
using EmailTransport = Microsoft.AspNetCore.Identity.UI.Services.IEmailSender;

namespace DRN.Test.Integration.Tests.Framework.Hosting.Auth;

public partial class FactorManagementTests
{
    [Theory]
    [DataInline(true)]
    [DataInline(false)]
    public async Task Only_Committed_Factor_Changes_Should_Send_Opted_In_Notices(DrnTestContext context, bool notify)
    {
        var clock = new MfaTestClock();
        var transport = Substitute.For<EmailTransport>();
        var app = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
        {
            clock.Register(services);
            services.AddSingleton(transport);
            if (!notify) services.PostConfigure<DrnIdentityOptions>(options => options.NotifyFactorChanges = false);
        }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var scope = app.Services.CreateScope();
        var services = scope.ServiceProvider;
        var users = services.GetRequiredService<UserManager<SampleUser>>();
        var (user, key) = await CreateSetupUserAsync(users);
        var controller = await CreateControllerAsync(services, user);
        var code = clock.Next(key);
        var request = new TwoFactorRequest { Enable = true, TwoFactorCode = code };
        var database = services.GetRequiredService<SampleIdentityContext>();
        void InterruptEnrollment(object? sender, SavedChangesEventArgs args)
        {
            if (user.TwoFactorEnabled) FailWrite();
        }
        database.SavedChanges += InterruptEnrollment;
        AssertUnavailable(await controller.TwoFactorAuth(request));
        database.SavedChanges -= InterruptEnrollment;

        user = (await users.FindByIdAsync(user.Id))!;
        user.TwoFactorEnabled.Should().BeFalse();
        controller = await CreateControllerAsync(services, user);
        var enrollment = await controller.TwoFactorAuth(request);
        enrollment.Should().BeOfType<Ok<TwoFactorResponse>>();

        controller = await CreateControllerAsync(services, user);
        var replay = await controller.TwoFactorAuth(new TwoFactorRequest { ResetRecoveryCodes = true, TwoFactorCode = code });
        replay.Should().BeOfType<ValidationProblem>();
        var verify = await controller.TwoFactorAuth(new TwoFactorRequest { Enable = true, TwoFactorCode = clock.Next(key) });
        verify.Should().BeOfType<Ok<TwoFactorResponse>>();
        var replacement = await controller.TwoFactorAuth(new TwoFactorRequest { ResetRecoveryCodes = true, TwoFactorCode = clock.Next(key) });
        replacement.Should().BeOfType<Ok<TwoFactorResponse>>();
        var removal = await controller.TwoFactorAuth(new TwoFactorRequest { Enable = false, TwoFactorCode = clock.Next(key) });
        removal.Should().BeOfType<Ok<TwoFactorResponse>>();

        await IdentityMailWorker.StopAndDrainAsync(app.Services, TestContext.Current.CancellationToken);
        await transport.Received(notify ? 3 : 0).SendEmailAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>());
        if (!notify) return;
        const string body = "The two-factor settings for your account changed. If you did not make this change, contact support immediately.";
        await transport.Received(1).SendEmailAsync(user.Email!, "Authenticator enabled", body);
        await transport.Received(1).SendEmailAsync(user.Email!, "Recovery codes replaced", body);
        await transport.Received(1).SendEmailAsync(user.Email!, "Authenticator removed", body);
    }
}
