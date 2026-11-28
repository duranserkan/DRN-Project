using DRN.Framework.EntityFramework.Attributes;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Sample.Infra.Databases.DrnDataProtection;

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class DrnDataProtectionContextOptionsAttribute() : NpgsqlPerformanceSettingsAttribute()
{
    public override bool UsePrototypeMode { get; set; } = false;
    public override bool UsePrototypeModeWhenMigrationExists { get; set; } = false;

    public override void ConfigureDbContextOptions<TContext>(DbContextOptionsBuilder builder, IServiceProvider? serviceProvider)
    {
        base.ConfigureDbContextOptions<TContext>(builder, serviceProvider);
        builder.ConfigureWarnings(warnings => warnings.Ignore(CoreEventId.NoEntityTypeConfigurationsWarning));
    }
}
