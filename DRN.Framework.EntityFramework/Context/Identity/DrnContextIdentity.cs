using DRN.Framework.EntityFramework.Attributes;
using DRN.Framework.EntityFramework.Extensions;
using DRN.Framework.SharedKernel;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations.Design;
using Microsoft.Extensions.Options;

namespace DRN.Framework.EntityFramework.Context.Identity;

/// <summary>
/// Marker contract for DRN ASP.NET Core Identity <see cref="DbContext"/> types.
/// Implemented by <see cref="DrnContextIdentity{TContext, TUser}"/>.
/// </summary>
public interface IDrnContextIdentity : IDrnContext;

/// <summary>
///     <list type="table">
///         <listheader>
///             <term>Constraints</term>
///             <description>Constructor</description>
///         </listheader>
///         <item>
///             <term>Derived class should have a constructor with options parameter</term>
///             <description>
///                 * Options will be used by attribute based dependency injection with conventions. <br/>
///                 * <b>Requires a connection string with a key named as derived class's short name by convention</b>
///             </description>
///         </item>
///         <item>
///             <term>Derived class should have a parameterless constructor</term>
///             <description>Context needs to be created in design time as a factory for migrations <see cref="IDesignTimeDbContextFactory{TContext}"/></description>
///         </item>
///     </list>
/// <br/>
/// <a href="https://learn.microsoft.com/en-us/aspnet/core/security/authentication/customize-identity-model">Identity model customization docs</a>
/// </summary>
///<example>
/// <b>EF Tool Usage</b>
///<code>
/// dotnet tool install --global dotnet-ef
/// dotnet tool update
///</code>
/// </example>
///<example>
///<b>From Project Root to add new migration</b>
///<code>
/// dotnet ef migrations add --context [ContextName] [MigrationName]
///</code>
///<b>From Project Root to update database(can be used to revert applied migrations)</b>
///<code>
/// dotnet ef database update --context [ContextName] [MigrationName] -- "connectionString"
///</code>
///<b>From Project Root to list migration and changes</b>
///<code>
/// dotnet ef migrations list --context [ContextName]
/// dotnet ef migrations has-pending-model-changes --context [ContextName]
/// dotnet ef migrations script --context [ContextName]
///</code>
///<b>From Project Root to remove unapplied migrations</b>
///<code>
/// dotnet ef migrations remove --context [ContextName]  -- "connectionString"
///</code>
/// </example>
[DrnContextServiceRegistration, DrnContextDefaults]
public abstract class DrnContextIdentity<TContext, TUser> : IdentityDbContext<TUser>, IDrnContext<TContext>, IDrnContextIdentity
    where TContext : DrnContextIdentity<TContext, TUser>, new()
    where TUser : IdentityUser
{

    /// Initializes a new instance of the <see cref="DrnContextIdentity{TContext, TUser}"/> class.
    protected DrnContextIdentity(DbContextOptions<TContext>? options) : base(options ?? new DbContextOptions<TContext>())
    {
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        base.OnConfiguring(optionsBuilder);
        if (optionsBuilder.Options.FindExtension<CoreOptionsExtension>()?.ApplicationServiceProvider == null)
            optionsBuilder.UseApplicationServiceProvider(IdentitySchemaV3ServiceProvider.Instance);
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        if (builder.Model.FindEntityType(typeof(IdentityUserPasskey<string>)) == null)
            throw ExceptionFor.Configuration(
                $"'{GetType().Name}' requires IdentityOptions.Stores.SchemaVersion >= IdentitySchemaVersions.Version3.");

        this.ModelCreatingDefaults(builder);
        builder.Entity<TUser>().ToTable("users");
        builder.Entity<TUser>().HasIndex(user => user.NormalizedEmail).IsUnique();
        builder.Entity<IdentityUserToken<string>>().ToTable("user_tokens");
        builder.Entity<IdentityUserLogin<string>>().ToTable("user_logins");
        builder.Entity<IdentityUserClaim<string>>().ToTable("user_claims");
        builder.Entity<IdentityRole>().ToTable("roles");
        builder.Entity<IdentityUserRole<string>>().ToTable("user_roles");
        builder.Entity<IdentityRoleClaim<string>>().ToTable("role_claims");
        builder.Entity<IdentityUserPasskey<string>>().ToTable("user_passkeys");
    }
    
    public DbSet<TEntity> GetEntities<TEntity>() where TEntity : SourceKnownEntity => Set<TEntity>();

    public TContext CreateDbContext(string[] args) => args.CreateDbContext<TContext>();

    public void ConfigureDesignTimeServices(IServiceCollection serviceCollection) =>
        serviceCollection.AddSingleton<IMigrationsScaffolder, DrnMigrationsScaffolder>();
}

file sealed class IdentitySchemaV3ServiceProvider : IServiceProvider
{
    internal static readonly IdentitySchemaV3ServiceProvider Instance = new();
    private static readonly IOptions<IdentityOptions> IdentityOptions = Options.Create(new IdentityOptions
    {
        Stores = { SchemaVersion = IdentitySchemaVersions.Version3 }
    });

    public object? GetService(Type serviceType) =>
        serviceType == typeof(IOptions<IdentityOptions>) ? IdentityOptions : null;
}
