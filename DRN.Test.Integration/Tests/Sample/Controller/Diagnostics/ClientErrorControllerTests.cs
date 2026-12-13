using System.Net.Http.Json;
using DRN.Framework.Hosting.Controllers;
using DRN.Test.Integration.Helpers;
using DRN.Test.Integration.Tests.Sample.Controller.Helpers;

namespace DRN.Test.Integration.Tests.Sample.Controller.Diagnostics;

public class ClientErrorControllerTests
{
    [Theory]
    [DataInline]
    public async Task Reports_Should_Require_Authentication_Validate_Payloads_And_Limit_Each_User(DrnTestContext context)
    {
        context.AddToConfiguration("DrnAppFeatures:DrnRateLimit:Disabled", "false");
        var inbox = await context.ContainerContext.Mailpit.StartAsync();
        var clock = new MfaTestClock();
        using var client = await clock.CreateClientAsync<SampleProgram>(context);
        var endpoints = AuthenticationEndpoints.ForSample(inbox, clock);
        const string path = "/Api/Diagnostics/ClientError/Report";
        var payload = new ClientErrorPayload { Message = "Browser test error", ClientErrorId = new string('a', 32) };
        using var anonymous = await client.PostAsJsonAsync(path, payload);
        anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        await AuthenticationHelper.AuthenticateClientAsync(client, CredentialsProvider.GenerateCredentials(), endpoints);
        for (var index = 0; index < 5; index++)
        {
            using var accepted = await client.PostAsJsonAsync(path, payload);
            accepted.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        using var rejected = await client.PostAsJsonAsync(path, payload);
        rejected.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);

        client.DefaultRequestHeaders.Authorization = null;
        await AuthenticationHelper.AuthenticateClientAsync(client, CredentialsProvider.GenerateCredentials(), endpoints);
        using var otherUser = await client.PostAsJsonAsync(path, new ClientErrorPayload
        {
            Message = "password=direct-client-probe", ClientErrorId = new string('b', 32),
            Url = "https://example.test/?token=direct-url-probe", DiagnosticRedacted = false, DiagnosticLimited = true
        });
        otherUser.StatusCode.Should().Be(HttpStatusCode.OK);

        using var invalid = await client.PostAsJsonAsync(path, payload with { ClientErrorId = "invalid" });
        invalid.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
