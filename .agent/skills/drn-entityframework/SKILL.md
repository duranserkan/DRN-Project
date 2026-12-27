---
name: drn-entityframework
description: "Configure DRN PostgreSQL contexts, identity tracking, migrations, prototype safety, repositories, and cancellation."
last-updated: 2026-12-20
difficulty: advanced
---

# DRN.Framework.EntityFramework

Read the installed `DRN.Framework.EntityFramework` package README for connection examples, attribute hooks, and provider defaults. [Locate the package](../overview-drn-framework/SKILL.md#documentation-and-source-references)

For EF convention diagnostics (`DRNPERSISTENCE*`, `DRNSTRUCTURE002`/`003`/`006`/`007`, `DRNREPOSITORY*`, `DRNOWNERSHIP002`/`003`) and IDE refactorings, see [DRN Roslyn](../drn-roslyn/SKILL.md).

## DrnContext Pattern

- Concrete application EF contexts implement `IDrnContext` (directly or through `DrnContext<TContext>` / `DrnContextIdentity`). `DrnContextIdentity<TContext, TUser>` also implements `IDrnContextIdentity : IDrnContext`.
- Place contexts and their custom options attributes directly in `Databases/<owner>/`. Use flat `Configurations/` (`*Config`), `Repositories/` (`*Repository`), and `Migrations/` directories underneath. Keep migrations and snapshots in the associated context assembly. Use model-building code or `[SourceKnownPersistence]` for entity membership evidence.
- Match context names to their inferred owner using `Context` or `DbContext` (`<Subdomain>Context`, `<Subdomain>DbContext`, or in `Folders` layout `<Domain><Subdomain>Context` / `<Domain><Subdomain>DbContext`).
- Expose only `AggregateRoot` descendants via instance `DbSet<TEntity>` properties on `DrnContext<TContext>` (excludes `DrnContextIdentity`). Keep child entities behind aggregate boundaries.
- Provide both `public OrdersContext(DbContextOptions<OrdersContext> options) : base(options)` and parameterless `public OrdersContext() : base(null)` for DRN design-time factories.
- For DI-configured contexts, match `PostgreSql:CompatibilityMajorVersion` to the deployed server's major version when it differs from the framework default (`19`). Set `PostgreSql__CompatibilityMajorVersion` in the environment for design-time `dotnet ef` parity when `IAppSettings` is unavailable.
- **Unique, sealed attributes (v0.11.0)**:
  - `DrnContextDefaultsAttribute` and `DrnContextPerformanceDefaultsAttribute` are `sealed`. Derive custom attributes from `NpgsqlDbContextOptionsAttribute` or `NpgsqlPerformanceSettingsAttribute`.
  - All four options/defaults attributes set `AllowMultiple = false`. Derived-context declarations replace inherited ones of the same type, and multiple instances of the same attribute type throw `ConfigurationException`.
  - Concrete closed DRN contexts must directly apply a custom `NpgsqlDbContextOptionsAttribute` descendant named `<ContextName>*Options[Attribute]` (recommended: `<ContextName>NpgsqlDbContextOptionsAttribute`).

```csharp
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class OrdersContextNpgsqlDbContextOptionsAttribute : NpgsqlDbContextOptionsAttribute
{
    // Empty keeps framework defaults. Override ConfigureNpgsqlOptions, ConfigureDbContextOptions, or SeedAsync as needed.
}

[OrdersContextNpgsqlDbContextOptions]
public class OrdersContext : DrnContext<OrdersContext>
{
    public OrdersContext(DbContextOptions<OrdersContext> options) : base(options) { }
    public OrdersContext() : base(null) { }
    public DbSet<OrderEntity> Orders { get; set; }
}
```

- Scan the context assembly via `services.AddServicesWithAttributes(typeof(OrdersContext).Assembly)`. Connection string key defaults to `ConnectionStrings:{ContextName}`. The default model scan discovers `IEntityTypeConfiguration<T>` in the context's assembly and exact or child namespace.
- Keep context registration inside `DrnContextServiceRegistrationAttribute`. At least one visible, concrete class in the scanned assembly must declare or inherit it to trigger discovery. Preserve assembly order in both the module descriptors and the application collection, including contexts without registration attributes.
- DRN Hosting runs startup validation automatically. Standalone hosts must invoke startup validation explicitly.

### Augmented Entity Behavior

| Feature | Public behavior |
|---|---|
| Identity and lifecycle | Tracking assigns missing internal IDs. Saving initializes external identity, conversion operations, timestamps, and lifecycle hooks. Queried entities support ID operations. An assigned ID does not prove persistence. |
| ID conversion | Entity and repository `ToSecure` / `ToPlain` are idempotent. |
| JSON models | Both DRN contexts require `IEntityWithModel<T>.Model` on the first mapped Source-Known entity exposing it publicly. The `jsonb` column defaults to `model` and is nullable in TPH when only a derived type maps the document. Use `ComplexProperty(e => e.Model).ToJson("payload")` for a custom column and leave `[Owned]` off document types. |
| Identity naming | ASP.NET Core Identity tables and columns use `snake_case`, including `user_passkeys` (`IdentitySchemaVersions.Version3+` required). Resolve duplicates before enforcing unique `users.normalized_email`. |
| Account IDs | Keep the generated GUID string on `IdentityUser`. Protected stores reject email addresses as new account IDs with `InvalidUserId`. Keep existing IDs stable. Custom stores must enforce the rule when assigning IDs. |
| Protected Identity stores | Use `AddDrnEntityFrameworkStores<TContext>()` in `DRN.Framework.EntityFramework.Context.Identity` (`where TContext : DbContext, IDrnContextIdentity`). Derive from `IdentityUserContext` or, with roles, `IdentityDbContext`. Match the builder's user and role types and use the default Identity entities. Keep `DrnAppFeatures:SeedKey` stable across processes. Protected stores reject plaintext authenticator keys and recovery codes. Arrange verified re-enrollment and replacement codes before switching stores. Resetting an unreadable key replaces it and clears its replay marker. |
| Identity attempts | Both stores implement `IIdentityAttemptStore<TUser>`. Use a clean scoped context, one writable database across instances and no outer transaction. Never retry a verification callback. Preserve replay markers in `user_tokens` when re-encrypting the same authenticator secret. Only replacing the secret clears its marker. Follow the EF README for retry boundaries and cutover. |
| Inheritance | TPH/TPT/TPC mappings share root keys and properties. Each concrete entity retains its own entity-type metadata. |
| Validation | Concrete non-private entities need unique `(EntityType, AppId)` pairs. Startup rejects multiple production partitions in one `DbContext`. |

Concurrent ID generators in the same partition need distinct `AppInstanceId` values. Pending model changes fail startup validation even when auto-migration is disabled, unless prototype recreation handles them.

## Connection String Conventions

| Environment | Connection source |
|---|---|
| Production or Staging | Explicit `ConnectionStrings:{ContextName}`. Development keys are ignored. |
| Local Development with Testcontainers | Enable `LaunchExternalDependencies` and invoke the launch hook. `PostgresContainerSettings` supplies container settings. |
| Containerized Development | `DrnContextDevelopmentConnection` builds the connection from `postgres-password` and `DrnContext_Dev*` settings. |
| Integration tests | Prefer [shared PostgreSQL](../drn-testing/SKILL.md#postgresql-containers) for default and custom settings. Isolate database state before dedicating a server. Start RabbitMQ explicitly when needed. |

In Development, an explicit named connection takes precedence. Without a named connection or development password, resolution fails.

## Migrations

- `DrnMigrationsScaffolder` uses the project's declared `RootNamespace` to locate context migrations even when the assembly name differs.
- Compose attribute `SeedAsync` after any custom EF seeding callback. Keep seeds idempotent on the same scoped context.
- Eligible automatic startups call `MigrateAsync` even with zero pending migrations so failed seeds can retry under EF's migration lock. Design-time contexts without DI omit attribute seeding. Prototype creation has no migration lock.
- Under EF Core 11, migration-free contexts running `MigrateAsync` throw unless `RelationalEventId.MigrationsNotFound` is ignored in context options.
- Resolve migration commands from the profile and follow the exact-command approval gate.

## Prototype Mode

Prototype recreation drops the database. It is allowed only in Development when all conditions hold:

- `AutoMigrateDevelopment`, `DrnDevelopmentSettings:Prototype`, and the context attribute's `UsePrototypeMode` are enabled.
- Pending model changes exist.
- No migrations have been applied, or the context enables `UsePrototypeModeWhenMigrationExists`.

Staging opts into migrations through `AutoMigrateStaging`. Production never auto-migrates. Neither environment permits prototype recreation.

## Entity Configuration

- Use `[SourceKnownPersistence(typeof(T))]` (default `Include`, or `Inclusion = SourceKnownPersistenceInclusion.Exclude`) to record context membership for convention analysis without altering the EF model. Use `Include` for same-subdomain child entities or fluent-only mappings, and `Exclude` for ignored entities in shared scans.
- Attribute-only mapping requires no `*Config` class or suppression. Prefer attributes for ordinary mappings and Fluent API for complex relationships.
- Configure relationships before navigation options such as `AutoInclude()`. [EF Core ordering example](https://github.com/dotnet/efcore/issues/31380)
- Check the installed EntityFramework README before overriding pooling, buffers, timeouts, or statement preparation via a custom `NpgsqlPerformanceSettingsAttribute`.

### RepositorySettings

- Implement one concrete `SourceKnownRepository<TContext, TEntity>` per aggregate assigned to an Infra context, implementing its Domain repository interface.
- Build custom queries from `EntitiesWithAppliedSettings()` to preserve named filters, tracking, and auto-include policy. Public CRUD, query, and pagination methods are virtual. Protected pagination overloads are not.
- GUID methods validate declared entity type and partition using `ConfiguredDefault` unless overridden. Keep `Plain`/`Auto` overrides under application control and accept parsed records only from trusted callers. Undefined formats throw even for null GUIDs and empty batches. Mixed-format batch deletes remain atomic on rejection. [SharedKernel validation](../drn-sharedkernel/SKILL.md#validation-approaches)

### Repository Cancellation

`Settings.ScopeKey` selects the cancellation group. The default `null` uses `Utils.Cancellation.Root`, so `CancelChanges()` affects all scope-wide operations. A `CancellationScopeKey` selects a child group shared by repositories with that key. `CancellationToken`, `CancelWhen(token)`, and `CancelChanges()` use the selected group.

```csharp
repository.Settings.ScopeKey = CancellationScopeKey.For<OrderRepository>("shared-writes");

using var operationSource =
    CancellationTokenSource.CreateLinkedTokenSource(
        repository.CancellationToken,
        operationToken);
```

Dispose local linked token sources after single operations complete. For group ownership, see [scoped cancellation](../drn-utils/SKILL.md#scoped-cancellation).

## Related Skills

- [SharedKernel](../drn-sharedkernel/SKILL.md)
- [Domain design](../drn-domain-design/SKILL.md)
- [DRN Roslyn](../drn-roslyn/SKILL.md)
- [DRN testing](../drn-testing/SKILL.md)
