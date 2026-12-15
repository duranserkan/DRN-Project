using DRN.Framework.SharedKernel;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DRN.Framework.EntityFramework.Context.Identity;

public static class DrnIdentityEntityFrameworkBuilderExtensions
{
    public static IdentityBuilder AddDrnEntityFrameworkStores<TContext>(this IdentityBuilder builder)
        where TContext : DbContext, IDrnContextIdentity
    {
        ArgumentNullException.ThrowIfNull(builder);

        var contextType = typeof(TContext);
        var identityUserContext = FindGenericBaseType(contextType, typeof(IdentityUserContext<,,,,,>))
            ?? throw ExceptionFor.Configuration(
                $"{nameof(AddDrnEntityFrameworkStores)} can only be called with a context deriving from IdentityUserContext.");

        var userContextArgs = identityUserContext.GenericTypeArguments;
        var contextUserType = userContextArgs[0];
        var keyType = userContextArgs[1];

        var userType = builder.UserType;
        if (userType != contextUserType)
            throw ExceptionFor.Configuration(
                $"The IdentityBuilder user type '{userType.FullName}' does not match '{contextType.FullName}' user type '{contextUserType.FullName}'.");

        ValidateDefaultUserContextEntityTypes(contextType, keyType, userContextArgs);

        builder.Services.TryAddSingleton<IIdentityMfaSecretProtector, DrnIdentityMfaSecretProtector>();

        var userStoreServiceType = typeof(IUserStore<>).MakeGenericType(userType);
        Type protectedStoreType;
        if (builder.RoleType is { } roleType)
        {
            var identityDbContext = FindGenericBaseType(contextType, typeof(IdentityDbContext<,,,,,,,,>))
                ?? throw ExceptionFor.Configuration(
                    $"{nameof(AddDrnEntityFrameworkStores)} with roles requires '{contextType.FullName}' to derive from IdentityDbContext.");

            var dbContextArgs = identityDbContext.GenericTypeArguments;
            var contextRoleType = dbContextArgs[1];
            if (roleType != contextRoleType)
                throw ExceptionFor.Configuration(
                    $"The IdentityBuilder role type '{roleType.FullName}' does not match '{contextType.FullName}' role type '{contextRoleType.FullName}'.");

            ValidateDefaultRoleContextEntityTypes(contextType, keyType, dbContextArgs);
            protectedStoreType = typeof(DrnProtectedUserStore<,,,>).MakeGenericType(userType, roleType, contextType, keyType);
        }
        else
        {
            protectedStoreType = typeof(DrnProtectedUserOnlyStore<,,>).MakeGenericType(userType, contextType, keyType);
        }

        builder.Services.AddOptions<IdentityOptions>()
            .Configure(options =>
            {
                if (options.Stores.SchemaVersion < IdentitySchemaVersions.Version3)
                    options.Stores.SchemaVersion = IdentitySchemaVersions.Version3;
            })
            .Validate(options => options.Stores.SchemaVersion >= IdentitySchemaVersions.Version3,
                "DRN Identity requires IdentityOptions.Stores.SchemaVersion >= IdentitySchemaVersions.Version3.");

        for (var i = 0; i < builder.Services.Count; i++)
        {
            var descriptor = builder.Services[i];
            if (!descriptor.IsKeyedService &&
                descriptor.ServiceType == userStoreServiceType &&
                IsDefaultEntityFrameworkUserStore(descriptor.ImplementationType, userType, builder.RoleType, contextType))
            {
                builder.Services[i] = ServiceDescriptor.Scoped(userStoreServiceType, protectedStoreType);
            }
        }

        builder.Services.TryAddScoped(userStoreServiceType, protectedStoreType);
        return builder.AddEntityFrameworkStores<TContext>();
    }

    private static bool IsDefaultEntityFrameworkUserStore(Type? implementationType, Type userType, Type? roleType, Type contextType)
    {
        // Never replace a host's derived store.
        if (implementationType is not { IsConstructedGenericType: true } || implementationType.Assembly != typeof(UserStore<,,,>).Assembly)
            return false;

        var unscoped = implementationType.GenericTypeArguments.Length == 1;
        if (FindGenericBaseType(implementationType, typeof(UserStore<,,,,,,,,,>)) is { } store)
        {
            var args = store.GenericTypeArguments;
            return args[0] == userType && (unscoped || (args[2] == contextType && (roleType == null || args[1] == roleType)));
        }
        var userOnly = FindGenericBaseType(implementationType, typeof(UserOnlyStore<,,,,,,>));
        return userOnly != null && userOnly.GenericTypeArguments[0] == userType &&
               (unscoped || userOnly.GenericTypeArguments[1] == contextType);
    }

    private static Type? FindGenericBaseType(Type implementation, Type definition)
    {
        for (var type = implementation; type != null; type = type.BaseType)
            if (type.IsGenericType && type.GetGenericTypeDefinition() == definition)
                return type;
        return null;
    }

    private static void ValidateDefaultUserContextEntityTypes(Type contextType, Type keyType, Type[] args)
    {
        if (args[2] != typeof(IdentityUserClaim<>).MakeGenericType(keyType) ||
            args[3] != typeof(IdentityUserLogin<>).MakeGenericType(keyType) ||
            args[4] != typeof(IdentityUserToken<>).MakeGenericType(keyType) ||
            args[5] != typeof(IdentityUserPasskey<>).MakeGenericType(keyType))
        {
            throw ExceptionFor.Configuration(
                $"{nameof(AddDrnEntityFrameworkStores)} requires '{contextType.FullName}' to use default Identity user entity types for key '{keyType.FullName}'.");
        }
    }

    private static void ValidateDefaultRoleContextEntityTypes(Type contextType, Type keyType, Type[] args)
    {
        if (args[4] != typeof(IdentityUserRole<>).MakeGenericType(keyType) ||
            args[6] != typeof(IdentityRoleClaim<>).MakeGenericType(keyType))
        {
            throw ExceptionFor.Configuration(
                $"{nameof(AddDrnEntityFrameworkStores)} requires '{contextType.FullName}' to use default Identity role entity types for key '{keyType.FullName}'.");
        }
    }
}
