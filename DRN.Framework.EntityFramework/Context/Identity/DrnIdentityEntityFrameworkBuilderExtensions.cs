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
        var identityUserContext = FindRootGenericBaseType(contextType, "IdentityUserContext`")
            ?? throw new InvalidOperationException(
                $"{nameof(AddDrnEntityFrameworkStores)} can only be called with a context deriving from IdentityUserContext.");

        var userContextArgs = identityUserContext.GenericTypeArguments;
        var contextUserType = userContextArgs[0];
        var keyType = userContextArgs[1];

        var userType = builder.UserType;
        if (userType != contextUserType)
            throw new InvalidOperationException(
                $"The IdentityBuilder user type '{userType.FullName}' does not match '{contextType.FullName}' user type '{contextUserType.FullName}'.");

        ValidateDefaultUserContextEntityTypes(contextType, keyType, userContextArgs);

        builder.Services.TryAddSingleton<IIdentityMfaSecretProtector, DrnIdentityMfaSecretProtector>();

        var userStoreServiceType = typeof(IUserStore<>).MakeGenericType(userType);
        Type protectedStoreType;
        if (builder.RoleType is { } roleType)
        {
            var identityDbContext = FindRootGenericBaseType(contextType, "IdentityDbContext`")
                ?? throw new InvalidOperationException(
                    $"{nameof(AddDrnEntityFrameworkStores)} with roles requires '{contextType.FullName}' to derive from IdentityDbContext.");

            var dbContextArgs = identityDbContext.GenericTypeArguments;
            var contextRoleType = dbContextArgs[1];
            if (roleType != contextRoleType)
                throw new InvalidOperationException(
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
        if (implementationType is null || !implementationType.IsGenericType)
            return false;

        var definition = implementationType.GetGenericTypeDefinition();
        if (definition.Assembly != typeof(UserStore<,,,>).Assembly ||
            definition.Namespace != typeof(UserStore<,,,>).Namespace)
            return false;

        var args = implementationType.GenericTypeArguments;
        if (args.Length == 0 || args[0] != userType)
            return false;

        if (definition.Name.StartsWith("UserStore`", StringComparison.Ordinal))
        {
            if (args.Length == 1)
                return true;

            return args.Length >= 3 &&
                   (roleType == null || args[1] == roleType) &&
                   args[2] == contextType;
        }

        if (definition.Name.StartsWith("UserOnlyStore`", StringComparison.Ordinal))
        {
            return args.Length == 1 ||
                   (args.Length >= 2 && args[1] == contextType);
        }

        return false;
    }

    private static Type? FindRootGenericBaseType(Type contextType, string genericTypeNamePrefix)
    {
        var identityAssembly = typeof(IdentityDbContext).Assembly;
        var identityNamespace = typeof(IdentityDbContext).Namespace;
        Type? match = null;

        for (var type = contextType; type != null && type != typeof(DbContext); type = type.BaseType)
        {
            if (!type.IsGenericType)
                continue;

            var definition = type.GetGenericTypeDefinition();
            if (definition.Assembly == identityAssembly &&
                definition.Namespace == identityNamespace &&
                definition.Name.StartsWith(genericTypeNamePrefix, StringComparison.Ordinal))
                match = type;
        }

        return match;
    }

    private static void ValidateDefaultUserContextEntityTypes(Type contextType, Type keyType, Type[] args)
    {
        if (args.Length < 5 ||
            args[2] != typeof(IdentityUserClaim<>).MakeGenericType(keyType) ||
            args[3] != typeof(IdentityUserLogin<>).MakeGenericType(keyType) ||
            args[4] != typeof(IdentityUserToken<>).MakeGenericType(keyType) ||
            (args.Length >= 6 && args[5] != typeof(IdentityUserPasskey<>).MakeGenericType(keyType)))
        {
            throw new InvalidOperationException(
                $"{nameof(AddDrnEntityFrameworkStores)} requires '{contextType.FullName}' to use default Identity user entity types for key '{keyType.FullName}'.");
        }
    }

    private static void ValidateDefaultRoleContextEntityTypes(Type contextType, Type keyType, Type[] args)
    {
        if (args.Length < 8 ||
            args[4] != typeof(IdentityUserRole<>).MakeGenericType(keyType) ||
            args[6] != typeof(IdentityRoleClaim<>).MakeGenericType(keyType))
        {
            throw new InvalidOperationException(
                $"{nameof(AddDrnEntityFrameworkStores)} requires '{contextType.FullName}' to use default Identity role entity types for key '{keyType.FullName}'.");
        }
    }
}
