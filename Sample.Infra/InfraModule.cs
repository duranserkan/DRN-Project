using DRN.Framework.EntityFramework.Context.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;
using Sample.Infra.Databases.SampleIdentity;
using Sample.Utils;

namespace Sample.Infra;

public static class InfraModule
{
    public static IServiceCollection AddSampleInfraServices(this IServiceCollection sc)
    {
        sc.AddServicesWithAttributes();
        sc.AddSampleUtils();

        sc.AddIdentityCore<SampleUser>()
            .AddRoles<IdentityRole>()
            .AddDrnEntityFrameworkStores<SampleIdentityContext>();

        return sc;
    }
}
