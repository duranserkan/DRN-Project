using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Test.Utils.Testing;

namespace DRN.Test.Integration.Helpers;

internal sealed class MfaTestClock
{
    // Anchor to the host's ticket clock once. Only the test advances authenticator time.
    private readonly TestTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly HashSet<string> _issued = [];

    internal void Register(IServiceCollection services) => services.AddSingleton<TimeProvider>(_clock);

    internal async Task<HttpClient> CreateClientAsync<TProgram>(DrnTestContext context)
        where TProgram : DrnProgramBase<TProgram>, IDrnProgram, new()
    {
        var app = context.ApplicationContext.CreateApplication<TProgram>(builder => builder.ConfigureServices(Register));
        await context.ContainerContext.BindExternalDependenciesAsync();
        return app.CreateClient();
    }

    internal string Next(string key)
    {
        string code;
        do
        {
            _clock.Advance(TimeSpan.FromSeconds(TotpUtils.DefaultTimeStepSeconds));
            code = TotpUtils.GenerateTotpCode(key, _clock.GetUtcNow());
        } while (!_issued.Add(code));
        return code;
    }
}
