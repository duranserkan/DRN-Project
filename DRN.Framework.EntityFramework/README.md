[![master](https://github.com/duranserkan/DRN-Project/actions/workflows/master.yml/badge.svg?branch=master)](https://github.com/duranserkan/DRN-Project/actions/workflows/master.yml)
[![develop](https://github.com/duranserkan/DRN-Project/actions/workflows/develop.yml/badge.svg?branch=develop)](https://github.com/duranserkan/DRN-Project/actions/workflows/develop.yml)
[![Quality Gate Status](https://sonarcloud.io/api/project_badges/measure?project=duranserkan_DRN-Project&metric=alert_status)](https://sonarcloud.io/summary/new_code?id=duranserkan_DRN-Project)

[![Security Rating](https://sonarcloud.io/api/project_badges/measure?project=duranserkan_DRN-Project&metric=security_rating)](https://sonarcloud.io/summary/new_code?id=duranserkan_DRN-Project)
[![Maintainability Rating](https://sonarcloud.io/api/project_badges/measure?project=duranserkan_DRN-Project&metric=sqale_rating)](https://sonarcloud.io/summary/new_code?id=duranserkan_DRN-Project)
[![Reliability Rating](https://sonarcloud.io/api/project_badges/measure?project=duranserkan_DRN-Project&metric=reliability_rating)](https://sonarcloud.io/summary/new_code?id=duranserkan_DRN-Project)
[![Vulnerabilities](https://sonarcloud.io/api/project_badges/measure?project=duranserkan_DRN-Project&metric=vulnerabilities)](https://sonarcloud.io/summary/new_code?id=duranserkan_DRN-Project)
[![Bugs](https://sonarcloud.io/api/project_badges/measure?project=duranserkan_DRN-Project&metric=bugs)](https://sonarcloud.io/summary/new_code?id=duranserkan_DRN-Project)
[![Lines of Code](https://sonarcloud.io/api/project_badges/measure?project=duranserkan_DRN-Project&metric=ncloc)](https://sonarcloud.io/summary/new_code?id=duranserkan_DRN-Project)
[![Coverage](https://sonarcloud.io/api/project_badges/measure?project=duranserkan_DRN-Project&metric=coverage)](https://sonarcloud.io/summary/new_code?id=duranserkan_DRN-Project)

# DRN.Framework.EntityFramework

> Convention-based Entity Framework Core integration with automatic configuration, migrations, and Source-Known entity lifecycle support.

## TL;DR

1. Define a [context and entity](#quickstart-beginner) and register the context assembly.
2. Configure the [connection](#connection-string-resolution-by-environment) and [migrations](#context-specific-migrations) for each environment.
3. Use [prototype mode](#prototype-mode) only with disposable data. **Recreation deletes the entire database.**

## Features

| Component | Behavior |
|---|---|
| `DrnContext<TContext>` | Attribute-based registration, model conventions and design-time migrations |
| Source-Known entities | Internal IDs during tracking, external identity and lifecycle hooks before saving |
| `SourceKnownRepository<TContext, TEntity>` | Validated lookups, filters, cancellation scopes and cursor pagination |
| Startup | Optional automatic migration in Development and Staging. Apply Production migrations manually. |

Your application is responsible for publishing collected domain events. SharedKernel checks public readable model properties for [data classification](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Utils/Logging/Diagnostics/README.md#compile-time-classification).

[DRN conventions](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.SharedKernel/CONVENTIONS.md) require concrete application contexts to implement `IDrnContext`. See [specialized contexts](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.SharedKernel/CONVENTION-DIAGNOSTICS.md#drnpersistence007-implement-the-application-persistence-context-contract) and [scaffolding](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.SharedKernel/SCAFFOLDING.md).

## Table of Contents

- [QuickStart: Beginner](#quickstart-beginner)
- [QuickStart: Advanced](#quickstart-advanced)
- [Identity System](#identity-system)
- [DrnContext](#drncontext)
- [Context-Specific Migrations](#context-specific-migrations)
- [Seeding](#seeding)
- [Identity Naming Conventions](#identity-naming-conventions)
- [SourceKnownRepository](#sourceknownrepository)
- [Entity Configuration](#entity-configuration)
- [Attributes & Configuration](#attributes--configuration)
- [Prototype Mode](#prototype-mode)
- [Connection String Resolution by Environment](#connection-string-resolution-by-environment)
- [Configuration Settings Reference](#configuration-settings-reference)
- [Global Usings](#global-usings)
- [Related Packages](#related-packages)

---

## QuickStart: Beginner

Define a DbContext and entity with automatic ID generation. DRNPERSISTENCE009 requires a directly applied custom attribute derived from `NpgsqlDbContextOptionsAttribute`, even when inherited defaults need no overrides. Name the attribute after the exact context name, ending in `Options` before the optional `Attribute` suffix:

```csharp
using DRN.Framework.EntityFramework.Context;
using DRN.Framework.EntityFramework.Attributes;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.SharedKernel.Domain;
using Microsoft.EntityFrameworkCore;

// 1. Define your application partition, internal Contract DTO, and entity
public readonly struct MyApp : IAppId
{
    public const byte Value = 1;
    public static byte AppId => Value;
}

[DomainOnly]
public enum DomainEntityTypes : byte { User = 1, Question = 2 }

[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class DomainEntityTypeAttribute(DomainEntityTypes kind)
    : EntityTypeAttribute<MyApp>((byte)kind);

public sealed class UserDto(SourceKnownEntity? entity = null) : Dto(entity)
{
    [Personal]
    public required string Username { get; init; }
}

[DomainEntityType(DomainEntityTypes.User)]
public class UserEntity : AggregateRoot
{
    [Personal]
    public string Username { get; set; } = "";
    public bool IsActive { get; set; } = true;

    public override UserDto ToDto() => new(this) { Username = Username };
}

// 2. Create your context inheriting from DrnContext
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public sealed class AppContextNpgsqlDbContextOptionsAttribute : NpgsqlDbContextOptionsAttribute
{
    // Empty keeps framework defaults. Override hooks such as ConfigureNpgsqlOptions, ConfigureDbContextOptions or SeedAsync to customize this context.
}

[AppContextNpgsqlDbContextOptions]
public class AppContext : DrnContext<AppContext>
{
    public AppContext(DbContextOptions<AppContext> options) : base(options) { }
    public AppContext() : base(null) { } // Required for migrations

    public DbSet<UserEntity> Users { get; set; }
}

// 3. Save a new entity
public class UserService(AppContext context)
{
    public async Task CreateUserAsync(string username)
    {
        var user = new UserEntity { Username = username };
        context.Users.Add(user); // Assigns the internal Id
        await context.SaveChangesAsync(); // Initializes external identity and lifecycle state
    }
}
```

Register the assembly containing the context during application startup. Configure `Environment`, the matching `AppId`, and an explicit `AppInstanceId` in `appsettings.json`:

```csharp
using DRN.Framework.Utils.DependencyInjection;

builder.Services.AddServicesWithAttributes(typeof(AppContext).Assembly);
```

```json
{
  "Environment": "Development",
  "NexusAppSettings": {
    "AppId": 1,
    "AppInstanceId": 0
  }
}
```

Assign distinct `AppInstanceId` values to concurrent instances generating IDs for the same application. Zero is valid. Staging and Production also require private seed and Nexus key configuration. See [Utils configuration](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Utils/README.md#configuration).

`DRN.Framework.Hosting` runs startup validation automatically. In a standalone host, call `await provider.ValidateServicesAddedByAttributesAsync()` on the built service provider. Migration and seeding follow the environment settings below.

Configure a connection using [Connection String Resolution by Environment](#connection-string-resolution-by-environment). The named key for this example is `ConnectionStrings:AppContext`. Use the additional imports in [Global Usings](#global-usings) for the examples below. Each example is an alternative or extension, not a second declaration to add to the same project.

## QuickStart: Advanced

Place internal `Dto` types and explicit public `*Request`/`*Response` contracts in the consuming application's `*.Contract` project. This example extends the beginner entity and context with an explicit response contract, a repository, and a controller:

```csharp
public sealed class UserResponse
{
    public Guid Id { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset ModifiedAt { get; init; }
    [Personal]
    public required string Username { get; init; }
}

// Repository with custom query methods
public interface IUserRepository : ISourceKnownRepository<UserEntity>
{
    Task<UserEntity[]> GetActiveUsersAsync();
}

[Scoped<IUserRepository>]
public class UserRepository(AppContext context, IEntityUtils utils)
    : SourceKnownRepository<AppContext, UserEntity>(context, utils), IUserRepository
{
    public async Task<UserEntity[]> GetActiveUsersAsync()
    {
        return await EntitiesWithAppliedSettings()
            .Where(u => u.IsActive)
            .ToArrayAsync(CancellationToken);
    }
}

// Controller with pagination
[ApiController, Route("api/users")]
public class UserController(IUserRepository repository) : ControllerBase
{
    [HttpGet]
    public async Task<PaginationResultModel<UserResponse>> GetAsync([FromQuery] PaginationRequest request)
    {
        var result = await repository.PaginateAsync(request);
        return result.ToModel(u => new UserResponse
        {
            Id = u.EntityId,
            CreatedAt = u.CreatedAt,
            ModifiedAt = u.ModifiedAt,
            Username = u.Username
        });
    }

    [HttpGet("{id:guid}")]
    public async Task<UserResponse> GetByIdAsync(Guid id)
    {
        var user = await repository.GetAsync(id); // Validates ID automatically
        return new UserResponse
        {
            Id = user.EntityId,
            CreatedAt = user.CreatedAt,
            ModifiedAt = user.ModifiedAt,
            Username = user.Username
        };
    }
}
```

Scan the repository assembly with `AddServicesWithAttributes` too if it differs from the context assembly. Apply your application's authorization policy to these endpoints. ID validation does not grant access to a record.

---

## Identity System

Use `Guid EntityId` for routes and external lookups. Map it to `Id` in public `*Request` and `*Response` contracts. Keep numeric keys and `SourceKnownEntityId` within the domain and infrastructure. Never return entities or internal `Dto` types from public APIs or in Contract messages.

Repositories validate external IDs against the entity type and application partition. Secure IDs still require authorization and rate limiting.

## DrnContext

Put repository implementations in `Repositories`, EF configurations in `Configurations` with names ending in `Config`, and DRN migrations/snapshots in `Migrations`. These are the immediate logical folders and final namespace segments. Domain repository interfaces stay beside their aggregates. Applied custom options names start with the context name and end in `Options`, before an optional `Attribute`, such as `QAContextNpgsqlDbContextOptionsAttribute`. Shared framework defaults are exempt. See DRNSTRUCTURE004, DRNSTRUCTURE006 and DRNSTRUCTURE007 in the [diagnostic reference](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.SharedKernel/CONVENTION-DIAGNOSTICS.md).

Each aggregate assigned to an Infra context needs a concrete `SourceKnownRepository<TContext,TEntity>` implementing its Domain subdomain repository interface. DRNREPOSITORY004 checks supported DbSet, explicit membership and configuration evidence. Unassigned aggregates from referenced Domain projects do not require implementations here. See [aggregate conventions](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.SharedKernel/CONVENTIONS.md).

Instance `DbSet<TEntity>` properties on `DrnContext<TContext>` descendants must expose entities derived from `AggregateRoot`. DRNPERSISTENCE008 checks inherited properties and closed generic substitutions. Child entities may remain mapped through their aggregate without a DbSet property. The separate Identity context hierarchy is outside this rule. See the [diagnostic reference](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.SharedKernel/CONVENTION-DIAGNOSTICS.md#drnpersistence008-expose-aggregate-roots-through-dbset-properties).

Derive from `DrnContext<TContext>` and provide both constructors shown in the beginner example. The options constructor is used by dependency injection; the public parameterless constructor supports `IDesignTimeDbContextFactory<TContext>`.

### Standard Attributes (Inherited)

`DrnContext` inherits the defaults below. Keep the inherited registration and apply a [custom options attribute](#quickstart-beginner) directly to each concrete, closed context, even when you keep all defaults.

| Attribute | Description |
| --- | --- |
| `DrnContextServiceRegistration` | Context registration after assembly scanning; startup validation and migration management |
| `DrnContextDefaults` | Npgsql defaults, JSON configuration, logging setup |
| `DrnContextPerformanceDefaults` | Connection pooling, auto-prepare, command timeouts |

### Model Conventions

- The context's short name selects the connection string, such as `ConnectionStrings:QAContext`.
- Its name converted to `snake_case` is the default schema.
- `IEntityTypeConfiguration<T>` classes are discovered in the context assembly when their namespace equals the context namespace or is a child namespace.
- `ExtendedProperties` is an optional `jsonb` column. [JSON models](#json-models) use a separate `jsonb` column.
- `DomainEvent` and `IDomainEvent` are excluded from the model.

### Entity ID Generation

Entities inheriting from `SourceKnownEntity` receive internal IDs when EF begins tracking them. Save processing supplies a fallback if the internal ID is still zero and initializes external identity and lifecycle state before persistence:

| Stage | Behavior |
|---|---|
| Added to tracking | Assigns a non-temporary internal `long` ID if it is zero |
| Saving an added entity | Supplies missing identity values, enables ID conversion operations, sets `ModifiedAt` to `CreatedAt`, and invokes the created hook |
| Saving a modified entity | Sets `ModifiedAt` to the current UTC time and invokes the modified hook |
| Saving a deleted entity | Invokes the deleted hook; this is not automatic soft deletion |
| Materializing a query result | Makes external identity and entity ID conversion operations available |

`CreatedAt` is derived from the Source-Known ID. It is not a separately assigned creation timestamp. Lifecycle hooks can collect domain events; this package does not publish them.

For mapped inheritance, the key and shared properties belong to the EF hierarchy root. This supports table-per-hierarchy (TPH), table-per-type (TPT), and table-per-concrete-type (TPC) mappings. Derived entities inherit the key and ID generator. Each concrete entity still declares its own entity-type metadata. Abstract bases need no attribute, and ordinary CLR inheritance with an unmapped base retains the same conventions.

### Startup Validation

Context and host assembly discovery follow the same [container selection rules as service validation](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Utils/README.md#validation--testing). With Microsoft DI, an open-generic `IEnumerable<>` registration cannot hide attribute-registered contexts or assemblies. An explicit `IEnumerable<DrnServiceContainer>` takes precedence, even when empty.

Prefer a closed `IEnumerable<T>` registration for the collection you want to customize. An open-generic override can also hide EF Core's `IDbContextOptionsConfiguration<TContext>` registrations. Startup fails if this leaves a context without a database provider.

When the framework startup validation lifecycle runs, registered contexts are validated:

- All discovered contexts must resolve from dependency injection before DRN reads migration history for the first context.
- Concrete, non-private Source-Known entities require unique `(EntityType, AppId)` pairs. A different application partition may reuse the entity byte.
- A single context cannot contain multiple non-test `AppId` partitions. `NexusAppSettings:AppId` must match its partition or another registered host partition.
- Abstract and effectively private entities are excluded from model and assembly discovery. An entity is effectively private if it or any enclosing type is private, matching analyzer eligibility.
- Pending model changes fail validation even when auto-migration is disabled, unless the [prototype recreation conditions](#prototype-mode) are satisfied.
- Eligible automatic migration runs invoke [seeding](#seeding), including when no migrations remain.

Invalid entity mappings, conflicting partitions and assembly type discovery failures throw `ConfigurationException`. For a type load failure, inspect the inner `ReflectionTypeLoadException` for loader diagnostics.

## Context-Specific Migrations

`DrnMigrationsScaffolder` uses the context's namespace relative to the project's declared root namespace. For example, `Sample.Infra.Databases.QA.QAContext` uses `Databases/QA/Migrations`. Assemblies without DRN project metadata use their assembly name as the root. An explicit output directory overrides the default location.

Use the project containing the context as the startup project and put the context under its root namespace. From the repository root:

```bash
dotnet ef migrations add AddUsers --context QAContext --project Sample.Infra --startup-project Sample.Infra
dotnet ef database update --context QAContext --project Sample.Infra --startup-project Sample.Infra -- "<connection-string>"
```

The design-time factory accepts the connection string as its first forwarded argument. Its options hooks receive a null service provider, and it does not install attribute seeding without application DI. Replace the connection placeholder with the target database connection.

## Seeding

Override `NpgsqlDbContextOptionsAttribute.SeedAsync` to seed a DI-configured context. See the [custom options example](#npgsqldbcontextoptionsattribute).

| Initialization path | Attribute seeding |
|---|---|
| Eligible automatic startup migration | Runs under EF's migration lock, including when no migrations remain; a later eligible startup can retry a failed seed |
| Explicit `Migrate` / `MigrateAsync` | Runs through EF callbacks for DI-configured contexts |
| Explicit `EnsureCreated` / `EnsureCreatedAsync`, including prototype creation | Runs through EF creation callbacks; does not provide the migration path's concurrency guarantee |
| Design-time options without an application service provider | Does not install attribute seeding |
| Test helpers | Seeds when the helper performs a migration or creation operation; shared migration helpers can skip already-migrated context types |

Custom EF callbacks run before attribute seeding. Synchronous initialization waits for `SeedAsync`. Each path prefers its matching custom callback and falls back to the other callback when only one is configured.

Seeds must tolerate repeated or partially completed runs and use the same scoped context for database work. The attribute hook has no cancellation-token parameter. Cancellation is checked before each attribute but cannot interrupt an attribute already running.

See [EF Core Data Seeding Guidance](https://learn.microsoft.com/en-us/ef/core/modeling/data-seeding) for the underlying EF callbacks.

## Identity Naming Conventions

`DrnContextIdentity<TContext, TUser>` supports ASP.NET Core Identity users derived from `IdentityUser`. It inherits registration and provider defaults, applies the model conventions, and renames these tables:

| Original Table | DRN Table Name |
|---|---|
| `AspNetUsers` | `users` |
| `AspNetUserLogins` | `user_logins` |
| `AspNetUserClaims` | `user_claims` |
| `AspNetRoles` | `roles` |
| `AspNetUserRoles` | `user_roles` |
| `AspNetRoleClaims` | `role_claims` |
| `AspNetUserTokens` | `user_tokens` |
| `AspNetUserPasskeys` | `user_passkeys` |

`DrnContextIdentity` implements `IDrnContextIdentity` and requires the same two constructors as `DrnContext`. It omits `DrnContextPerformanceDefaults` and requires `IdentitySchemaVersions.Version3` or later.

Before migrating an existing database, back it up and check the following.

- Resolve duplicate non-null `users.normalized_email` values before adding the unique index. Custom contexts must also enforce unique normalized emails for email login.
- Check `users.phone_number` against the 256-character limit. Check `user_tokens.name`, `user_tokens.login_provider`, `user_logins.provider_key` and `user_logins.login_provider` against the 128-character limit.
- For oversized values, map the affected columns to unrestricted PostgreSQL `text` and regenerate the unapplied migration and snapshot. Never truncate provider names or login keys.
- The v3 migration adds `user_passkeys`. Rolling it back deletes stored passkeys.

### Protected Identity Stores (`AddDrnEntityFrameworkStores`)

Call `AddDrnEntityFrameworkStores<TContext>()` from `DRN.Framework.EntityFramework.Context.Identity` in place of `AddEntityFrameworkStores<TContext>()`. The `DbContext` must implement `IDrnContextIdentity` and derive from `IdentityUserContext` or, when roles are enabled, `IdentityDbContext`. The builder's user and optional role types must match the context. Use the default Identity claim, login, token, passkey, user-role and role-claim entity types for the context key. `DrnContextIdentity<TContext, TUser>` supplies these defaults.

An incompatible context, user, role or Identity entity type raises `ConfigurationException` during registration.

```csharp
using DRN.Framework.EntityFramework.Context.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

services.AddIdentityCore<AppUser>()
    .AddRoles<IdentityRole>()
    .AddDrnEntityFrameworkStores<AppIdentityContext>();
```

Registration replaces the default EF user store and preserves custom stores. DRN stores implement `IStagedIdentityStore<TUser>` for atomic account and token updates. They encrypt authenticator keys and hash recovery codes.

Keep the GUID string generated by `IdentityUser` as the account ID. An email address can still serve as both `UserName` and `Email`. Both protected stores return a failed `IdentityResult` with code `InvalidUserId` if a new account uses an email address as its ID. This applies even when the address differs from the login email.

The check runs only in the protected stores' `CreateAsync`. Enforce the same rule in custom stores and direct EF inserts. Existing IDs and updates are unaffected. No schema migration is required.

Both protected stores implement `IIdentityAttemptStore<TUser>`. Use the scoped store and a clean relational context without an ambient or enclosing transaction. PostgreSQL serializes attempts for the same account. Avoid unrelated work inside verification. Each account uses at most one replay marker in `user_tokens` under provider `DRN.Identity` and name `AuthenticatorSteps`. It tracks spent time steps and contains no codes. Re-encrypting the same secret preserves spent steps, including changes to Base32 case or padding. Rotating the secret clears the marker in the same save. Keep this row with the account during backups and replication.

[Administrator-assisted recovery](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Hosting/README.md#administrator-assisted-recovery) requires the store with roles. Register `AddRoles<TRole>()` before `AddDrnEntityFrameworkStores<TContext>()` as shown above. Each pending account uses one additional protected `DRN.Identity` token named `AuthenticatorRecovery`. No schema change is required. Restoring an earlier database can restore spent grants. Invalidate pending grants or wait ten minutes plus clock skew before resuming recovery.

With `EnableRetryOnFailure()`, EF can retry transaction setup and account locking. Once verification starts, DRN never repeats the decision automatically. If commit confirmation is lost, the operation may have taken effect. Check account status before retrying with a fresh code.

Sample and Nexus need no extra migration for replay protection on the existing Identity schema. Use one writable Identity database per application across all its instances. Keep clocks synchronized and the application seed stable. Drain every old instance and wait at least 150 seconds plus maximum clock skew after the last old verification before opening traffic. Apply the same wait after a restore that loses recent markers. Mixed deployments and rollback to a stateless verifier cannot guarantee single use. Verify authenticator access and account lockout eligibility before upgrading.

PostgreSQL account lock waits are capped at two seconds per attempt. A shorter database timeout takes precedence. A verification that cannot acquire the lock fails without charging the account for an incorrect code.

Standalone hosts must register `IAppSecuritySettings`. Outside Development, call `AppSecuritySettings.RequirePrivateSeed()` at startup if the host does not use DRN Identity startup checks. Register the configured `DrnAppFeatures` for [MFA key rotation](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Utils/README.md#mfa-secret-protection-iidentitymfasecretprotector). Protected stores reject plaintext authenticator keys and recovery codes. Arrange verified re-enrollment for affected users before switching stores. Explicitly resetting an unreadable key replaces it and clears its replay marker.

## SourceKnownRepository

`SourceKnownRepository<TContext, TEntity>` implements `ISourceKnownRepository<TEntity>`. The context must implement `IDrnContext`, and the entity must derive from `AggregateRoot`.

Public CRUD, query, and pagination methods are virtual; protected pagination overloads are not.

### IEntityUtils

The repository constructor takes [`IEntityUtils`](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Utils/Entity/EntityUtils.cs) from `DRN.Framework.Utils`:

| Member | Purpose |
|---|---|
| `Id` | Numeric identity generation and parsing |
| `EntityId` | `Guid` and `SourceKnownEntityId` conversion, including `ToSecure` and `ToPlain` |
| `Cancellation` | Root cancellation and child scopes |
| `Pagination` | Pagination helpers |
| `DateTime`, `UtcNow` | Entity date operations and the captured UTC time |
| `ScopedLog` | Operation timing and diagnostics |

### Repository Cancellation

Repository cancellation scope is configured via `Settings.ScopeKey`:

- When `Settings.ScopeKey` is `null` (default), repository cancellation uses `Utils.Cancellation.Root`. `CancelChanges()` cancels `Root`, affecting all scope-wide operations.
- When `Settings.ScopeKey` is set to a `CancellationScopeKey`, operations use that child scope:
  - `CancellationToken` returns the child scope token.
  - `CancelWhen(token)` links a lifetime token to the repository group.
  - `CancelChanges()` cancels only repositories sharing that scope key.

```csharp
repository.Settings.ScopeKey = CancellationScopeKey.For<UserRepository>("shared-writes");

// For one operation, use this token in the custom EF query.
using var operationSource = CancellationTokenSource.CreateLinkedTokenSource(
    repository.CancellationToken, operationToken);
```

Names are optional, case-sensitive developer-defined constants limited to 128 characters. Use one only when a type owns multiple intentional groups.

Never derive keys from request data, user input, instance IDs, or operation IDs. For operation-only cancellation, link the operation token locally instead of adding it to the repository group. See [Scoped Cancellation](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Utils/README.md#scoped-cancellation) for key and lifetime rules.

### RepositorySettings

Configure repository behavior through `Settings`:

| Property | Default | Effect |
|---|---|---|
| `AsNoTracking` | `false` | Disables tracking for retrieval queries |
| `IgnoreAutoIncludes` | `false` | Suppresses model-configured automatic includes for retrieval queries |
| `ScopeKey` | `null` | Selects a child cancellation scope; null uses the root |
| `Filters` | Empty | Read-only dictionary of named predicates; modify with `AddFilter`, `RemoveFilter`, and `ClearFilters` |

The tenant and soft-delete predicates below assume your entity defines `TenantId` and nullable `DeletedAt`. Neither property is supplied by `AggregateRoot`:

```csharp
// Read-only queries
repository.Settings.AsNoTracking = true;
repository.Settings.IgnoreAutoIncludes = true;

// Applies to repository reads and ID-based bulk deletes
repository.Settings.AddFilter("TenantId", 
    entity => entity.TenantId == currentTenantId);

// Soft delete filter
repository.Settings.AddFilter("NotDeleted", 
    entity => entity.DeletedAt == null);

// Remove a filter
repository.Settings.RemoveFilter("TenantId");

// Clear all filters
repository.Settings.ClearFilters();
```

### Pagination

Use `PaginateAsync` for cursor-based pagination:

```csharp
// Basic pagination
var request = PaginationRequest.DefaultWith(size: 20);
var result = await repository.PaginateAsync(request);

// Access results
foreach (var user in result.Items)
{
    Console.WriteLine(user.Username);
}

// Navigate to next page
if (result.Info.HasNext)
{
    var nextRequest = result.Info.RequestNextPage();
    var nextPage = await repository.PaginateAsync(nextRequest);
}

// Navigate to previous page
if (result.Info.HasPrevious)
{
    var prevRequest = result.Info.RequestPreviousPage();
    var prevPage = await repository.PaginateAsync(prevRequest);
}

// Filter by creation date
var filter = EntityCreatedFilter.After(DateTimeOffset.UtcNow.AddDays(-7));
var recentUsers = await repository.PaginateAsync(request, filter);

// Map to internal DTOs while preserving pagination
var dtoResult = result.ToModel(user => user.ToDto());
```

### Query Composition

Use `EntitiesWithAppliedSettings()` for custom retrieval queries, as in the advanced quickstart. The protected pagination overload accepts a composed query. This example assumes your `UserEntity` entity also defines a string `Role` property:

```csharp
public class UserRepository(AppContext context, IEntityUtils utils)
    : SourceKnownRepository<AppContext, UserEntity>(context, utils)
{
    public async Task<PaginationResultModel<UserEntity>> GetUsersByRoleAsync(
        string role, 
        PaginationRequest request)
    {
        var query = EntitiesWithAppliedSettings()
            .Where(u => u.Role == role);
            
        return await PaginateAsync(query, request);
    }
}
```

### Customizing Retrieval Queries

Override `EntitiesWithAppliedSettings` to customize repository retrieval queries, such as adding explicit navigation loading.

> [!IMPORTANT]
> Use `Settings.Filters` for constraints that must also apply to ID-based bulk deletes. An `EntitiesWithAppliedSettings` override customizes retrieval queries only.

This override assumes your model defines `UserEntity.Posts`, `Post.Comments`, and `UserEntity.Profile`. Add it to the repository from the advanced quickstart:

```csharp
protected override IQueryable<UserEntity> EntitiesWithAppliedSettings(string? caller = null)
{
    return base.EntitiesWithAppliedSettings(caller)
        .Include(u => u.Posts)
            .ThenInclude(p => p.Comments)
        .Include(u => u.Profile);
}
```

### Reads and Writes

| Operation | Behavior |
|---|---|
| `AnyAsync`, `AllAsync`, `CountAsync` | Evaluate retrieval queries with repository settings |
| `GetAsync(id)` | Returns one entity or throws `NotFoundException` |
| `GetOrDefaultAsync(id)` | Returns null when no matching entity exists; validates the ID by default |
| `GetAsync(ids)` | Returns matching entities; an empty input returns an empty array |
| `GetAllAsync()` | Loads every matching entity; use only for bounded result sets |
| `Add`, `Remove` | Change tracking state; require a later save |
| `CreateAsync(entities)`, `DeleteAsync(entities)` | Add or remove tracked entities, then save |
| `DeleteAsync(ids)` | Executes a database delete immediately with `Settings.Filters`, without fetching entities or invoking tracked lifecycle hooks. An empty ID collection throws `ValidationException`. |
| `SaveChangesAsync()` | Saves all pending changes in the context, including changes outside this repository |

Filters do not authorize tracked writes. Validate ownership and access before adding, modifying, or removing entities. ID-based bulk deletes bypass retrieval overrides and tracked lifecycle hooks. `CancelChanges()` cancels operations; it does not clear the change tracker or undo completed writes.

### Validation

Repositories check the parsed ID's validity and the target entity's declared `(EntityType, AppId)` before querying, including secondary partitions. `GetEntityId<TOtherEntity>` uses that entity's declaration.

All `GetEntityId`, `GetEntityIds` and `GetEntityIdsAsEnumerable` overloads on `ISourceKnownRepository<TEntity>` accept a non-nullable `SourceKnownEntityIdFormat`, including generic and nullable-ID forms. `ConfiguredDefault` selects the ID utility's immutable `DefaultFormat`. Override it with `Secure`, `Plain` or `Auto` (both forms).

| Input or operation | Behavior |
|---|---|
| Nullable IDs and empty batches | Null IDs stay null. Undefined formats always throw, even for null IDs or empty batches. |
| `validate: false` | Still parses with the selected format. Returns the result without throwing for an invalid ID or mismatched identity. |
| `GetEntityIdsAsEnumerable` | Checks the format immediately and parses IDs during enumeration. |
| GUID reads and deletes | `GetAsync`, `GetOrDefaultAsync` and `DeleteAsync` use the default unless overridden. For deletion, pass a GUID collection to `DeleteAsync(ids, format)`. The GUID `params` overload uses `ConfiguredDefault`. |
| Parsed records | Reads and deletes accept either form and check stored validity and identity without reauthenticating the GUID. Pass only trusted records. Parse external GUIDs first. |
| Entity inputs | Add, create and delete take no format parameter. |

Secure-only defaults block direct plaintext MAC guessing. Keep `Plain`/`Auto` overrides under application control. Conversion helpers use `Auto`, so validate external GUIDs with the endpoint's required format before conversion or record-input operations. See [the security rationale](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Utils/README.md#parse--validation).

```csharp
// Throws ValidationException for an invalid ID or a mismatched entity type/partition
var userId = repository.GetEntityId(someGuid, validate: true);
var user = await repository.GetAsync(userId);

// Validate multiple IDs
var userIds = repository.GetEntityIds(guidList, validate: true);
var users = await repository.GetAsync(userIds);

// Accept both representations explicitly before querying
var mixedIds = repository.GetEntityIds(guidList, format: SourceKnownEntityIdFormat.Auto);
var mixedUsers = await repository.GetAsync(mixedIds);
// Or query GUIDs directly with the same explicit policy
var mixedUsersFromGuids = await repository.GetAsync(guidList, SourceKnownEntityIdFormat.Auto);
```

### Secure ↔ Plain Conversion

Repositories expose idempotent conversion between encrypted and plaintext entity IDs:

```csharp
var secureId = repository.ToSecure(entityId);
var plainId = repository.ToPlain(secureId);
```

---

## Entity Configuration

The framework supports both attribute-based and Fluent API configuration.

### Attribute-Based Configuration (Preferred)

Use attributes for constraints and indexes that they can express. This is an alternative definition of the beginner `UserEntity` entity:

```csharp
[DomainEntityType(DomainEntityTypes.User)]
[Table("users")]
[Index(nameof(Username), IsUnique = true)]
public class UserEntity : AggregateRoot
{
    [Personal]
    [MaxLength(100)]
    [Required]
    public string Username { get; set; } = string.Empty;

    [Personal]
    [MaxLength(255)]
    public string Email { get; set; } = string.Empty;

    public bool IsActive { get; set; } = true;

    public override UserDto ToDto() => new(this) { Username = Username };
}
```

### Fluent API Configuration (Complex Cases)

Use `IEntityTypeConfiguration<T>` for relationships, complex properties, or conditional mapping. This example assumes an application model with `Posts`, `Author`, `AuthorId`, `TenantId`, and an `Address` with `Street` and `City` properties.

```csharp
public class UserConfig : IEntityTypeConfiguration<UserEntity>
{
    public void Configure(EntityTypeBuilder<UserEntity> builder)
    {
        // Complex relationships
        builder.HasMany(u => u.Posts)
               .WithOne(p => p.Author)
               .HasForeignKey(p => p.AuthorId)
               .OnDelete(DeleteBehavior.Cascade);
        
        // Composite indexes
        builder.HasIndex(u => new { u.TenantId, u.Username })
               .IsUnique();
        
        // Store the address in columns on the user table.
        builder.ComplexProperty(u => u.Address, address =>
        {
            address.Property(a => a.Street).HasMaxLength(200);
            address.Property(a => a.City).HasMaxLength(100);
        });
    }
}
```

### Auto-Discovery

Configurations are automatically discovered and applied if they:

- Reside in the same assembly as the context
- Share the context's namespace (or a sub-namespace)

The application convention places each configuration directly in the context owner's `Configurations/` folder. Repository implementations use the sibling `Repositories/` folder. Migrations, their designers and the model snapshot share `Migrations/`.

```text
Sample.Infra/Databases/QA/
├── QAContext.cs
├── Configurations/
│   ├── QuestionConfig.cs
│   └── UserConfig.cs
├── Repositories/
│   ├── QuestionRepository.cs
│   └── UserRepository.cs
└── Migrations/
    ├── 20251216173905_InitialMigration.cs
    ├── 20251216173905_InitialMigration.Designer.cs
    └── QAContextModelSnapshot.cs
```

### JSON Models

`DrnContext` and `DrnContextIdentity` map the public `Model` of Source-Known entities implementing `IEntityWithModel<TModel>` as a complex property with `ToJson()`. In a mapped hierarchy, the first entity that exposes a public `Model` owns the mapping. Use `SourceKnownEntity<TModel>` for an entity or `AggregateRoot<TModel>` for an aggregate root. Assign `Model` before saving.

EF requires the document on every entity that maps `Model`. PostgreSQL stores it in a `jsonb` column named `model` by default. When only a derived type maps `Model` in a table-per-hierarchy (TPH) mapping, the shared column is nullable so rows for other types can omit the document.

To use an existing column such as `payload`, configure `builder.ComplexProperty(e => e.Model).ToJson("payload")` in your entity configuration. The document remains required.

EF tracks changes to document members on the containing entity. Query members directly, for example `context.Questions.Where(q => q.Model.Title == title)`. When upgrading, remove `[Owned]` from document types and move custom `OwnsOne` configuration to `ComplexProperty`. Check the migration diff and existing JSON member names before deployment.

```csharp
public sealed class QuestionDto(SourceKnownEntity? entity = null) : Dto(entity)
{
    public QuestionModel Model { get; init; } = new();
}

[DomainEntityType(DomainEntityTypes.Question)]
public class QuestionEntity : AggregateRoot<QuestionModel>
{
    public QuestionEntity() => Model = new QuestionModel();

    public override QuestionDto ToDto() => new(this) { Model = Model };
}

public class QuestionModel
{
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public List<string> Tags { get; set; } = [];
}
```

## Attributes & Configuration

### DrnContextServiceRegistrationAttribute

Call `AddServicesWithAttributes()` from the context assembly or pass the assembly explicitly. To trigger context discovery, at least one visible, concrete class in that assembly must declare or inherit `[DrnContextServiceRegistration]`.

`DrnContext` and `DrnContextIdentity` subclasses inherit the attribute. Do not reapply it. If the assembly contains only unattributed contexts that implement `IDrnContext` directly, add `[DrnContextServiceRegistration]` to one visible, concrete context.

DRN then registers all visible, concrete `IDrnContext` classes in assembly discovery order, including those without the attribute. The attribute also participates in [startup validation](#startup-validation).

### DrnContextDefaultsAttribute

`DrnContext` inherits these conventions. The attribute is sealed. Derive a custom attribute from [NpgsqlDbContextOptionsAttribute](#npgsqldbcontextoptionsattribute) to add conventions. Custom attributes run after framework defaults.

| Setting | Default |
|---|---|
| Query splitting | `SplitQuery` |
| Migrations assembly | Context's assembly |
| Migration history | `__entity_migrations.{context_name}_history`, with the context name in `snake_case` |
| PostgreSQL compatibility version | 19.0 by default (`DrnContextDefaultsAttribute.DefaultCompatibilityMajorVersion`). Set `PostgreSql:CompatibilityMajorVersion` for DI-configured contexts, or `PostgreSql__CompatibilityMajorVersion` in the environment when `IAppSettings` is unavailable (such as `dotnet ef` design-time execution). |
| Parameter logging | Disabled |
| JSON options | `JsonConventions.DefaultOptions` |
| Application name | Preserves an existing value; otherwise `{ApplicationName}_{ContextName}` with DI or `{ContextName}` without it |
| Table and column naming | `snake_case` |
| EF logging | Warning level and above to `IScopedLog`; console output when no scoped log is available |

### DrnContextPerformanceDefaultsAttribute

`DrnContext` inherits these Npgsql connection settings. Reapply `[DrnContextPerformanceDefaults(...)]` on a context to replace the inherited default attribute, or derive a custom attribute from [NpgsqlPerformanceSettingsAttribute](#npgsqlperformancesettingsattribute) to overlay selected settings on top of the inherited defaults. The attribute is sealed.

| Constructor parameter | Default |
|---|---|
| `maxAutoPrepare` | `200` |
| `autoPrepareMinUsages` | `5` |
| `minPoolSize` | `1` |
| `maxPoolSize` | `15` |
| `readBufferSize` | `8192` bytes |
| `writeBufferSize` | `8192` bytes |
| `commandTimeout` | `30` seconds |

### NpgsqlDbContextOptionsAttribute

Derive an attribute to configure provider options, data-source options, general EF options, or seeding. Framework-defined attributes run before custom attributes. Options hooks must handle a null service provider at design time.

A context can combine different options attribute types. When an attribute type uses `AllowMultiple = false`, a declaration on a derived context replaces the inherited attribute of the same type. Options discovery throws `ConfigurationException` if it finds multiple instances of the same type. For custom types with `AllowMultiple = true`, duplicates can come from repeated declarations on one context or from declarations across its inheritance chain.

```csharp
using Npgsql;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class MyDbContextOptions : NpgsqlDbContextOptionsAttribute
{
    public override void ConfigureNpgsqlOptions<TContext>(
        NpgsqlDbContextOptionsBuilder builder, 
        IServiceProvider? serviceProvider)
    {
        builder.CommandTimeout(60);
        builder.UseQuerySplittingBehavior(QuerySplittingBehavior.SingleQuery);
    }

    public override void ConfigureNpgsqlDataSource<TContext>(
        NpgsqlDataSourceBuilder builder,
        IServiceProvider? serviceProvider)
    {
        builder.ConnectionStringBuilder.ApplicationName = typeof(TContext).Name;
    }

    public override void ConfigureDbContextOptions<TContext>(
        DbContextOptionsBuilder builder,
        IServiceProvider? serviceProvider)
    {
        base.ConfigureDbContextOptions<TContext>(builder, serviceProvider);
        // The base method configures the EF warning used by prototype mode.
    }

    public override async Task SeedAsync(
        IServiceProvider serviceProvider, 
        IAppSettings appSettings)
    {
        var context = serviceProvider.GetRequiredService<MyDbContext>();
        if (!await context.Users.AnyAsync(user => user.Username == "example-user"))
        {
            context.Users.Add(new UserEntity { Username = "example-user" });
            await context.SaveChangesAsync();
        }
    }
}
```

Apply the attribute to a context with both required constructors:

```csharp
[MyDbContextOptions(UsePrototypeMode = true)]
public class MyDbContext : DrnContext<MyDbContext>
{
    public MyDbContext(DbContextOptions<MyDbContext> options) : base(options) { }
    public MyDbContext() : base(null) { }

    public DbSet<UserEntity> Users { get; set; }
}
```

The seed inserts an application record, not an authenticated account. See [Seeding](#seeding) for callback ordering, retries, concurrency, and cancellation limits.

### NpgsqlPerformanceSettingsAttribute

Create a custom performance attribute and apply `[MyDbContextHighThroughputOptions]` to your context. These example values are overrides, not workload recommendations:

```csharp
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class MyDbContextHighThroughputOptions : NpgsqlPerformanceSettingsAttribute
{
    public MyDbContextHighThroughputOptions() : base(
        maxAutoPrepare: 500,
        autoPrepareMinUsages: 3,
        minPoolSize: 10,
        maxPoolSize: 100,
        readBufferSize: 16384,
        writeBufferSize: 16384,
        commandTimeout: 60)
    {
    }
}
```

### SourceKnownPersistenceAttribute

Apply `[SourceKnownPersistence]` to a `DbContext` or `IDrnContext` class when analyzers or IDE refactorings cannot infer entity membership. It leaves the EF model unchanged. You can repeat it on a context. Derived contexts do not inherit it.

| Member | Type / Default | Purpose |
|---|---|---|
| `Entity` | `Type` (constructor) | Concrete, closed entity type whose membership is declared. |
| `Inclusion` | `SourceKnownPersistenceInclusion` (`Include` default) | `Include` declares membership evidence. `Exclude` declares intentional exclusion from the context. |
| `Reason` | `string?` (`null`) | Optional note documenting why the entity is included or excluded. |

- **Include** a same-subdomain child entity mapped through its aggregate, or an entity whose fluent mapping the tooling cannot infer. This records membership while keeping child entities behind their aggregate as required by `DRNPERSISTENCE008`.
- **Custom sets.** `DRNPERSISTENCE005` and `DRNREPOSITORY004` already recognize a property whose type derives from `DbSet<T>`. If that property is the only membership evidence, add `Include` when using the optional entity configuration or repository pair refactoring. Both look for an exact `DbSet<T>` property or explicit inclusion.
- **Exclude** an entity that a helper removes from the model when a shared configuration scan would otherwise imply membership. This lets `DRNREPOSITORY001` flag an incompatible repository binding and prevents configuration and repository obligations for that entity in this context.

An ordinary `DbSet<T>` property for an aggregate already establishes membership. Cross-subdomain entity references still require a separate, narrowly justified `DRNOWNERSHIP002` exception.

```csharp
using DRN.Framework.EntityFramework.Attributes;
using DRN.Framework.EntityFramework.Context;
using Microsoft.EntityFrameworkCore;

[SalesContextNpgsqlDbContextOptions]
[SourceKnownPersistence(typeof(OrderLineEntity))]
[SourceKnownPersistence(typeof(DraftOrderEntity), Inclusion = SourceKnownPersistenceInclusion.Exclude,
    Reason = "Draft orders belong to a separate context.")]
public class SalesContext : DrnContext<SalesContext>
{
    public SalesContext(DbContextOptions<SalesContext> options) : base(options) { }
    public SalesContext() : base(null) { }

    public DbSet<OrderEntity> Orders { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        ConfigureOrders(modelBuilder);
    }

    private static void ConfigureOrders(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<OrderLineEntity>();
        modelBuilder.Ignore<DraftOrderEntity>();
    }
}
```

Declaring both `Include` and `Exclude` for the same entity on one concrete, closed Infra context reports `DRNPERSISTENCE004`. Undefined enum values report `DRNCONVENTIONINPUT001`.

## Prototype Mode

Prototype mode creates or recreates a Development database from the current model during startup validation. It avoids temporary migrations while prototyping.

> [!CAUTION]
> Prototype mode deletes the configured database. Use it only with a disposable, isolated Development database. Staging auto-migration never enables prototype recreation.

### Conditions and Configuration

All conditions must hold:

1. The application runs in Development.
2. `DrnDevelopmentSettings:AutoMigrateDevelopment = true`.
3. Pending model changes exist.
4. A context options attribute has `UsePrototypeMode = true`.
5. `DrnDevelopmentSettings:Prototype = true`.
6. No migrations have been applied, or `UsePrototypeModeWhenMigrationExists = true` permits recreation despite applied migrations.

Apply `[MyDbContextOptions(UsePrototypeMode = true)]` as shown above, then configure `appsettings.Development.json`:

```json
{
  "DrnDevelopmentSettings": {
    "AutoMigrateDevelopment": true,
    "Prototype": true
  }
}
```

If any condition is false, this startup path does not recreate the database. `LaunchExternalDependencies` provides container isolation but is not a recreation condition. Isolate prototyping to one context and a disposable database; deletion affects the whole configured database.

For an existing database with tables, the workflow calls `EnsureDeletedAsync` before `EnsureCreatedAsync`. A missing or empty database is created without that deletion step. Creation invokes the [EF seed callback](#seeding).

Applied migrations are read from the target database independently of the local migration assembly. If migration files or the model snapshot are missing while the database still contains migration history, the database is treated as migrated and prototype recreation remains blocked unless `UsePrototypeModeWhenMigrationExists = true`.

### Prototype Mode with Applied Migrations

Declared migrations that have not been applied do not block prototyping. To override the applied-migration guard, replace the attribute on `MyDbContext` with:

```csharp
[MyDbContextOptions(
    UsePrototypeMode = true,
    UsePrototypeModeWhenMigrationExists = true
)]
// Keep the MyDbContext declaration and constructors shown above.
```

---

## Connection String Resolution by Environment

Connection strings vary by environment. The startup schema behavior below occurs when the framework startup validation lifecycle runs; `DRN.Framework.Hosting` invokes it automatically.

| Environment | Connection string | Startup schema behavior |
|---|---|---|
| Production | Explicit `ConnectionStrings:{ContextName}` | Never auto-migrates |
| Staging | Explicit `ConnectionStrings:{ContextName}` | Applies pending migrations only when `AutoMigrateStaging=true` |
| Development | Explicit named connection string, an injected Testcontainers connection, or generation from `postgres-password` and `DrnContext_Dev*` settings | Applies pending migrations when `AutoMigrateDevelopment=true`; prototype mode may recreate the database |
| `DrnTestContext` | Injected container connection | Migration and database-creation helpers perform only the requested operation |

Startup rejects pending model changes in every environment unless the prototype path handles them. Disabling automatic migration does not disable this validation. When automatic migration is enabled and no pending model changes exist, startup calls `MigrateAsync` even with zero pending migrations. See [Seeding](#seeding) for the callback behavior.

> [!NOTE]
> Set `Environment` in base configuration, an environment variable, mounted configuration, or a command-line argument. An environment-specific settings file cannot select itself.

### Multiple PostgreSQL Hosts

List hosts in the context's connection string. Npgsql supports multiple hosts without additional DRN registration.

```json
{
  "ConnectionStrings": {
    "QAContext": "Host=db1,db2;Database=qa;Target Session Attributes=read-write"
  }
}
```

For contexts that write to a replicated cluster, use `Target Session Attributes=read-write` to select a writable server. Omit this setting for a single host. Npgsql tries hosts in order by default. Add `Load Balance Hosts=true` to rotate the starting host.

Your PostgreSQL infrastructure manages replication and server promotion. Connection failover does not automatically replay failed commands or transactions. See [Npgsql failover and load balancing](https://www.npgsql.org/doc/failover-and-load-balancing.html).

### Non-Development (Production/Staging)

Supply `ConnectionStrings:{ContextName}` through configuration. Replace `<password>` with the database secret.

```json
{
  "ConnectionStrings": {
    "QAContext": "Host=prod-db.example.com;Port=5432;Database=qa_prod;Username=qa_user;Password=<password>"
  }
}
```

> [!CAUTION]
> `postgres-password` and all `DrnContext_Dev*` settings are **ignored** in non-Development environments. Missing connection strings will throw `ConfigurationException`.

#### Staging

`IAppSettings.IsStagingEnvironment` is derived from `Environment=Staging`; it is not a separate configuration switch. `AutoMigrateStaging` defaults to `false` and enables migrations only, never prototype recreation.

**Example** `appsettings.Staging.json`, assuming Staging was selected by base configuration or an override:

```json
{
  "ConnectionStrings": {
    "QAContext": "Host=staging-db;Port=5432;Database=qa_staging;Username=qa_user;Password=<password>"
  },
  "DrnDevelopmentSettings": {
    "AutoMigrateStaging": true
  }
}
```

---

### Local Debug with LaunchExternalDependencies

In Development, call `LaunchExternalDependenciesAsync` with `DrnDevelopmentSettings:LaunchExternalDependencies = true` to start PostgreSQL through Testcontainers. The helper skips temporary applications and applications running inside `DrnTestContext`.

**Setup**: Add a Debug-only `DRN.Framework.Testing` package reference and keep all DRN Framework package versions aligned:

```xml
<ItemGroup Condition="'$(Configuration)' == 'Debug'">
    <PackageReference Include="DRN.Framework.Testing" Version="0.11.0" />
</ItemGroup>
```

**Implementation** (see [SampleProgramActions.cs](https://github.com/duranserkan/DRN-Project/blob/master/Sample.Hosted/SampleProgramActions.cs)):

```csharp
#if DEBUG
using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.Testing.Contexts.Postgres;
using DRN.Framework.Testing.Extensions;
using DRN.Framework.Utils.Logging;
using DRN.Framework.Utils.Settings;
using Microsoft.AspNetCore.Builder;

public class SampleProgramActions : DrnProgramActions
{
    public override async Task ApplicationBuilderCreatedAsync<TProgram>(
        TProgram program, WebApplicationBuilder builder,
        IAppSettings appSettings, IScopedLog scopedLog)
    {
        var launchOptions = new ExternalDependencyLaunchOptions
        {
            PostgresContainerSettings = new PostgresContainerSettings
            {
                Reuse = true,      // Keep container across restarts
                HostPort = 6432    // Avoid port conflicts
            }
        };
        await builder.LaunchExternalDependenciesAsync(scopedLog, appSettings, launchOptions);
    }
}
#endif
```

**Example** `appsettings.Development.json`, assuming Development was selected by base configuration or an override:

```json
{
  "DrnDevelopmentSettings": {
    "LaunchExternalDependencies": true,
    "AutoMigrateDevelopment": true,
    "Prototype": true
  }
}
```

Containers use `PostgresContainerSettings` rather than `postgres-password` or `DrnContext_Dev*`. The default password is `"drn"`. The launch helper injects named connection strings into configuration. `Reuse = true` keeps the container running across application restarts.

`LaunchExternalDependenciesAsync` supports at most one registered context with `UsePrototypeMode = true`. That context uses a separate PostgreSQL container on `HostPort + 1`; other contexts share the container on `HostPort`. Reserve both ports when using prototype provisioning. This restriction applies to the local launch helper, not to prototype mode in general.

---

### Containerized Development (Docker Compose / Kubernetes)

For development with external database containers (Docker Compose, Kubernetes, Podman), use `postgres-password` to trigger auto-connection string generation.

**Docker Compose Example**:

```yaml
services:
  app:
    build: .
    environment:
      - Environment=Development
      - postgres-password=dev-password
      - DrnContext_DevHost=postgres
      - DrnDevelopmentSettings__AutoMigrateDevelopment=true
    depends_on:
      postgres:
        condition: service_healthy
      
  postgres:
    image: postgres:19.0-alpine3.25@sha256:6b82e2d3451fb17269ec8993e3aaad8e02f8d729c8c207a0a3cb83a3e938b6b8
    environment:
      POSTGRES_USER: drn
      POSTGRES_PASSWORD: dev-password
      POSTGRES_DB: drn
      PGDATA: /data/postgres
    ports:
      - "5432:5432"
    volumes:
      - postgres-data:/data/postgres
    healthcheck:
      test: ["CMD-SHELL", "pg_isready -U drn -d drn"]
      interval: 5s
      timeout: 5s
      retries: 10

volumes:
  postgres-data:
```

**Kubernetes ConfigMap/Secret**:

Inject these values as environment variables from the ConfigMap and Secret.

```yaml
apiVersion: v1
kind: ConfigMap
metadata:
  name: app-config
data:
  Environment: "Development"
  DrnContext_DevHost: "postgres-service"
  DrnDevelopmentSettings__AutoMigrateDevelopment: "true"
---
apiVersion: v1
kind: Secret
metadata:
  name: app-secrets
stringData:
  postgres-password: "dev-password"
```

An explicit `ConnectionStrings:{ContextName}` value takes precedence in Development. Otherwise, `postgres-password` enables generation from the `DrnContext_Dev*` settings. Missing both a named connection and a password causes `ConfigurationException`.

---

### DrnTestContext (Integration Tests)

For integration tests, `ContainerContext` manages Postgres containers automatically. This method fragment uses the repository's `Sample.Infra` module; add your database assertions after resolving the context:

Use `DRN.Framework.Testing.Contexts`, `DRN.Framework.Testing.DataAttributes`, `Sample.Infra`, `Sample.Infra.Databases.QA`, and `Xunit` imports in the test file.

```csharp
[Theory]
[DataInline]
public async Task Integration_Test(DrnTestContext context)
{
    context.ServiceCollection.AddSampleInfraServices();
    await context.ContainerContext.Postgres.ApplyMigrationsAsync();
    
    var dbContext = context.GetRequiredService<QAContext>();
    // Add assertions for the operation under test.
}
```

The example uses the default shared database. To share a separate database within a test group, replace the migration call with `await context.ContainerContext.Postgres.Shared.ApplyMigrationsAsync("orders");`. See the [Testing guide to default, keyed and isolated PostgreSQL containers](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Testing/README.md#postgresql-container).

Container connections are injected automatically. These tests use [PostgresContainerSettings](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Testing/Contexts/Postgres/PostgresContainerSettings.cs), not `DrnContext_Dev*` settings. See [Seeding](#seeding) for helper callbacks and the shared migration skip behavior.

---

## Configuration Settings Reference

### Generated Development Connection Settings

These settings provide the Development fallback when no explicit named connection string or Testcontainers connection is available.

| Setting | Default | Purpose |
|---------|---------|---------|
| `DrnContext_DevHost` | `drn` | Database host |
| `DrnContext_DevPort` | `5432` | Database port |
| `DrnContext_DevUsername` | `drn` | Database username |
| `DrnContext_DevDatabase` | `drn` | Database name |
| `postgres-password` | *(none)* | Enables generated connection strings |

### Migration and Prototype Settings

These keys are under `DrnDevelopmentSettings`:

| Setting | Default | Purpose |
|---------|---------|---------|
| `AutoMigrateDevelopment` | `true` | Auto-migrate in Development |
| `AutoMigrateStaging` | `false` | Auto-migrate in Staging; migrations only, no prototype recreation |
| `Prototype` | `false` | Enables Development-only database recreation on model changes |
| `LaunchExternalDependencies` | `false` | Launches local PostgreSQL Testcontainers |

### Testcontainers Defaults

`LaunchExternalDependenciesAsync` and `ContainerContext` use the [Testing package's PostgreSQL defaults](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Testing/README.md#container-defaults). Set `Digest` to pin a custom image or tag.

The complete [prototype conditions](#prototype-mode) apply regardless of how the Development connection is supplied.

---

### DrnDevelopmentSettings Class

```csharp
public class DrnDevelopmentSettings
{
    public bool SkipValidation { get; init; }
    public bool TemporaryApplication { get; init; }
    public bool LaunchExternalDependencies { get; init; }
    public bool AutoMigrateDevelopment { get; init; } = true;
    public bool AutoMigrateStaging { get; init; } = false;
    public bool Prototype { get; init; }
    public bool BreakForUserUnhandledException { get; init; }
}
```


## Global Usings

Common imports for the entity, repository, configuration, and controller examples:

```csharp
global using System.ComponentModel.DataAnnotations;
global using System.ComponentModel.DataAnnotations.Schema;
global using DRN.Framework.EntityFramework.Attributes;
global using DRN.Framework.EntityFramework.Context;
global using DRN.Framework.EntityFramework.Domain;
global using DRN.Framework.SharedKernel.Attributes;
global using DRN.Framework.SharedKernel.Cancellation;
global using DRN.Framework.SharedKernel.Domain;
global using DRN.Framework.SharedKernel.Domain.Pagination;
global using DRN.Framework.SharedKernel.Domain.Repository;
global using DRN.Framework.Utils.DependencyInjection;
global using DRN.Framework.Utils.DependencyInjection.Attributes;
global using DRN.Framework.Utils.Entity;
global using DRN.Framework.Utils.Settings;
global using Microsoft.AspNetCore.Mvc;
global using Microsoft.EntityFrameworkCore;
global using Microsoft.EntityFrameworkCore.Metadata.Builders;
global using Microsoft.Extensions.DependencyInjection;
```

---

## Related Packages

- [DRN.Framework.SharedKernel](https://www.nuget.org/packages/DRN.Framework.SharedKernel/) - Domain primitives and exceptions
- [DRN.Framework.Utils](https://www.nuget.org/packages/DRN.Framework.Utils/) - Configuration and DI utilities
- [DRN.Framework.Hosting](https://www.nuget.org/packages/DRN.Framework.Hosting/) - Web application hosting
- [DRN.Framework.Testing](https://www.nuget.org/packages/DRN.Framework.Testing/) - Testing utilities

For persistence examples, see [Sample.Infra](https://github.com/duranserkan/DRN-Project/tree/master/Sample.Infra); for hosting setup, see [Sample.Hosted](https://github.com/duranserkan/DRN-Project/tree/master/Sample.Hosted).

---

Documented with the assistance of [DiSC OS](https://github.com/duranserkan/DRN-Project/blob/develop/.agent/rules/DiSCOS.md)

---
**Semper Progressivus: Always Progressive**
