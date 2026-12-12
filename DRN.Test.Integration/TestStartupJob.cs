using DRN.Framework.Testing.Contexts.Postgres;
using DRN.Framework.Testing.Contexts.Startup;
using DRN.Nexus.Hosted;
using DRN.Test.Integration.Tests.Sample.Controller.Helpers;

namespace DRN.Test.Integration;

public class TestStartupJob : ITestStartupJob
{
    public async Task RunAsync(StartupContext context)
    {
        PostgresContainerSettings.DefaultPassword = "drn";
        PostgresContext.PostgresContainerSettings = new();

        var dataResult = context.GetData("StartUpData.txt");
        dataResult.Data.Should().Be("Peace at Home, Peace in the World");

        await SetSampleTestUser(context);
        await SetNexusTestUser(context);
    }

    private async Task SetSampleTestUser(StartupContext context)
    {
        var methodInfo = typeof(TestStartupJob).GetMethod(nameof(SetSampleTestUser), BindingFlag.InstanceNonPublic)!;
        using var testContext = context.CreateNewContext(methodInfo);
        var inbox = await testContext.ContainerContext.Mailpit.StartAsync();
        var sampleClient = await testContext.ApplicationContext.CreateClientAsync<SampleProgram>();

        var identity = Sample.Hosted.Helpers.Get.Endpoint.User.Identity;
        var endpoints = new AuthenticationEndpoints(inbox,
            identity.LoginController.Login.RoutePattern!,
            identity.RegisterController.Register.RoutePattern!,
            identity.ManagementController.TwoFactorAuth.RoutePattern!, identity.PasswordController.Reset.RoutePattern!);

        await AuthenticationHelper<SampleProgram>.AuthenticateClientAsync(sampleClient, endpoints);
    }

    private async Task SetNexusTestUser(StartupContext context)
    {
        var methodInfo = typeof(TestStartupJob).GetMethod(nameof(SetNexusTestUser), BindingFlag.InstanceNonPublic)!;
        using var testContext = context.CreateNewContext(methodInfo);
        var inbox = await testContext.ContainerContext.Mailpit.StartAsync();
        var nexusClient = await testContext.ApplicationContext.CreateClientAsync<NexusProgram>();

        var identity = Nexus.Hosted.Helpers.Get.Endpoint.User.Identity;
        var endpoints = new AuthenticationEndpoints(inbox,
            identity.LoginController.Login.RoutePattern!,
            identity.RegisterController.Register.RoutePattern!,
            identity.ManagementController.TwoFactorAuth.RoutePattern!, identity.PasswordController.Reset.RoutePattern!);

        await AuthenticationHelper<NexusProgram>.AuthenticateClientAsync(nexusClient, endpoints);
    }
}
