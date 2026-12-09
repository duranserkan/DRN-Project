using System.Globalization;
using DRN.Framework.SharedKernel;
using DRN.Framework.SharedKernel.Extensions;
using DRN.Framework.SharedKernel.Json;
using DRN.Framework.Utils.Logging;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Npgsql;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

namespace DRN.Framework.EntityFramework.Attributes;

[AttributeUsage(AttributeTargets.Class, Inherited = true, AllowMultiple = false)]
public sealed class DrnContextDefaultsAttribute : NpgsqlDbContextOptionsAttribute
{
    public const int DefaultCompatibilityMajorVersion = 19;
    public const string CompatibilityMajorVersionKey = "PostgreSql:CompatibilityMajorVersion";
    public const string CompatibilityMajorVersionEnvironmentVariable = "PostgreSql__CompatibilityMajorVersion";

    public DrnContextDefaultsAttribute() => FrameworkDefined = true;

    public override void ConfigureNpgsqlOptions<TContext>(NpgsqlDbContextOptionsBuilder builder, IServiceProvider? serviceProvider) => builder
        .UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery)
        .MigrationsAssembly(typeof(TContext).Assembly.FullName)
        .MigrationsHistoryTable($"{typeof(TContext).Name.ToSnakeCase()}_history", "__entity_migrations")
        .SetPostgresVersion(GetCompatibilityMajorVersion(serviceProvider), 0);

    internal static int GetCompatibilityMajorVersion(IServiceProvider? serviceProvider) =>
        GetCompatibilityMajorVersion(serviceProvider, Environment.GetEnvironmentVariable);

    internal static int GetCompatibilityMajorVersion(IServiceProvider? serviceProvider, Func<string, string?> getEnvironmentVariable)
    {
        var appSettings = serviceProvider?.GetService<IAppSettings>();
        var raw = appSettings != null
            ? appSettings.GetValue<string>(CompatibilityMajorVersionKey)
            : getEnvironmentVariable(CompatibilityMajorVersionEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(raw)) return DefaultCompatibilityMajorVersion;
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var major) || major < 1)
            throw ExceptionFor.Configuration($"{CompatibilityMajorVersionKey} must be a positive integer (got '{raw}').");
        return major;
    }

    public override void ConfigureNpgsqlDataSource<TContext>(NpgsqlDataSourceBuilder builder, IServiceProvider? serviceProvider)
    {
        builder.EnableParameterLogging(false);
        builder.ConfigureJsonOptions(JsonConventions.DefaultOptions);

        var appSettings = serviceProvider?.GetService<IAppSettings>();
        var defaultApplicationName = appSettings != null
            ? $"{appSettings.ApplicationName}_{typeof(TContext).Name}"
            : typeof(TContext).Name;

        builder.ConnectionStringBuilder.ApplicationName ??= defaultApplicationName;
    }

    public override void ConfigureDbContextOptions<TContext>(DbContextOptionsBuilder builder, IServiceProvider? serviceProvider)
    {
        base.ConfigureDbContextOptions<TContext>(builder, serviceProvider);
        
        // Each integration test will create its own internal service provider
        //ManyServiceProvidersCreatedWarning is expected in integration tests
        //DrnContextServiceRegistrationAttribute.PostStartupValidationAsync will test this case on a normal startup
        if (TestEnvironment.DrnTestContextEnabled) 
            builder.ConfigureWarnings(warnings => { warnings.Log(CoreEventId.ManyServiceProvidersCreatedWarning); }); 

        var scopedLog = serviceProvider?.GetRequiredService<IScopedLog>();
        builder.UseSnakeCaseNamingConvention().LogTo(LogWarning, [DbLoggerCategory.Name], LogLevel.Warning);
        return;

        void LogWarning(string message)
        {
            if (scopedLog == null)
                Console.WriteLine(message);
            else
                scopedLog.AddWarning(message);
        }
    }
}
