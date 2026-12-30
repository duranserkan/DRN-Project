Not every version includes changes, features or bug fixes. This project can increment version to keep consistency with other DRN.Framework projects.

## Version 0.11.0

### Breaking Changes

- Requires .NET 11.
- **Configuration failures.** Catch `ConfigurationException` for invalid entity metadata, conflicting application partitions, assembly type discovery failures and incompatible `AddDrnEntityFrameworkStores` registrations. Update handlers for `UnprocessableEntityException` or `InvalidOperationException` on these paths. Loader exceptions remain available as the inner exception.
- **JSON models.** Both DRN contexts now track `IEntityWithModel<TModel>.Model` as a required complex property on the entity. Replace custom `OwnsOne` mappings with `ComplexProperty` and remove `[Owned]` from document types. The `jsonb` column defaults to `model`. Use `ToJson("payload")` to keep a custom column named `payload`.
- **Identity schema.** `DrnContextIdentity` requires Identity schema v3 or later. Resolve duplicate normalized emails before adding the unique `EmailIndex`. Migrate to add `user_passkeys`. Rolling back drops stored passkeys.
- **Account IDs.** Protected stores reject new email-based account IDs with `InvalidUserId`. Keep the default GUID string for new users. Existing IDs need no migration.
- **Column widths.** Check phone numbers (256 characters) and login and token keys (128) before [applying the migration](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.EntityFramework/README.md#identity-naming-conventions). Keep oversized columns as unrestricted `text` and regenerate the unapplied migration and snapshot. Never truncate login keys.
- **Protected stores.** Plaintext authenticator keys and recovery codes from v0.10.0 cannot be used with DRN protected stores. Arrange verified re-enrollment and replacement codes before switching. A key reset can replace an unreadable secret. PostgreSQL account lock waits are limited to two seconds per attempt.
- **Identity attempts.** Both protected stores serialize attempts on the account and use existing Identity tokens for replay protection. Re-encrypting the same authenticator secret preserves spent codes. Use a clean scoped relational context without an enclosing transaction. With `EnableRetryOnFailure()`, automatic retries stop once verification starts. Drain older verifiers and wait for outstanding codes to expire before resuming traffic. No extra replay migration is required.
- **Context options.** `DrnContextDefaultsAttribute` and `DrnContextPerformanceDefaultsAttribute` are sealed. Derive custom attributes from `NpgsqlDbContextOptionsAttribute` or `NpgsqlPerformanceSettingsAttribute`. Each type can appear only once. A derived declaration replaces the inherited one. Duplicate instances throw `ConfigurationException`.
- **Build checks.** SharedKernel checks data classification and persistence conventions transitively. Apply a custom options attribute directly to each concrete DRN context (`DRNPERSISTENCE009`).

### New Features

- The protected Identity store with roles supports atomic administrator-assisted authenticator replacement using the existing `user_tokens` table.
- `AddDrnEntityFrameworkStores<TContext>()` encrypts authenticator keys, hashes recovery codes and supports atomic account and token updates. Register `IAppSecuritySettings` in standalone hosts. Keep `DrnAppFeatures:SeedKey` stable across processes.
- Use `[SourceKnownPersistence]` to include or exclude entities in convention checks without changing the EF model.

### Changed

- Npgsql now targets PostgreSQL 19 by default. For older servers, set `PostgreSql:CompatibilityMajorVersion` at runtime and `PostgreSql__CompatibilityMajorVersion` for design-time tools.

### Bug Fixes

- Startup validation includes contexts and host assemblies hidden by an open-generic `IEnumerable<>` registration in Microsoft DI. DRN requires all discovered contexts to resolve and checks their partitions before reading migration history for any context.
- Missing Development connections now identify Release builds and explain how to use a Debug-only Testcontainers launcher or configure an external PostgreSQL server.
- Migration scaffolding respects `RootNamespace` when it differs from the assembly name.
- Protected stores return Identity errors for concurrent duplicate email or username writes against PostgreSQL's `EmailIndex` or `UserNameIndex`.

## Version 0.10.0

### Breaking Changes

*   **Repository ID Formats**: GUID helpers and GUID-input `GetAsync`/`GetOrDefaultAsync` add `SourceKnownEntityIdFormat format = SourceKnownEntityIdFormat.ConfiguredDefault`. GUID `DeleteAsync` retains its params overload and adds an `(ids, format)` collection overload. The default follows secure/plain configuration; explicit `Auto` accepts both forms. Parsed-record reads, deletes, and the protected record-ID `Filter` take no format argument and validate stored validity plus entity/application identity without reauthenticating GUIDs. Undefined formats throw even for null GUIDs and empty GUID batches; enumeration remains lazy. Rebuild consumers and update GUID overrides, custom interfaces, and method-group bindings.
*   **Entity Partitions**: Startup validation uses `(EntityType, AppId)` for uniqueness and rejects multiple production partitions in one `DbContext`. `NexusAppSettings.AppId` must match the context's partition or a recognized registered host partition. Split multi-partition contexts and align configuration with the registered partition.

### Changed

*   **Repository Overrides**: Made public CRUD, query, and pagination methods virtual.
*   **PostgreSQL Defaults**: Updated Npgsql context defaults to PostgreSQL 18.6.

### Bug Fixes

*   **Mapped Entity Inheritance**: Source-Known entities support TPH, TPT, and TPC inheritance without duplicate key configuration on derived types.
*   **Seeding and Recovery**: DI-configured contexts invoke attribute `SeedAsync` through EF seeding callbacks. Migration callbacks run under EF's migration lock, including when no migrations are pending, so later startups can retry failed seeds. Custom callbacks are preserved; seeds must remain idempotent. Prototype database creation does not acquire the migration lock.
*   **Startup Schema Validation**: Pending model changes are checked even when auto-migration is disabled. Prototype checks read applied migrations directly from the database, tolerate missing databases, and protect databases with migration history even when no local migrations exist.
*   **Design-Time Data-Source Hooks**: `DbContextExtensions.CreateDbContext` invokes `ConfigureNpgsqlDataSource` with safe null fallback when running outside DI.
*   **Visible DbContext Discovery**: `AddDbContextsWithConventions` filters domain scanning to public/visible `DbContext` types (`IsVisible: true`).

## Version 0.9.8

Dependencies upgraded to dotnet 10.0.11

## Version 0.9.7

### Breaking Changes

*   **Repository Cancellation Scope Key Override Removed**: Removed protected virtual `RepositoryCancellationScopeKey` from `SourceKnownRepository`. Configure `Settings.ScopeKey` instead. A `null` key now uses `Utils.Cancellation.Root`, so `CancelChanges()` and `CancelWhen(token)` affect every operation linked to the root cancellation scope; set an explicit key to isolate a repository group.

### Changed

*   **Package Documentation**: Corrected Entity Framework setup, identity boundaries, repository filtering, prototype safety, migration and seeding, environment configuration, and container guidance.

### Bug Fixes

*   **DbContext Configuration Discovery**: `DbContextExtensions.ModelCreatingDefaults` now matches entity configurations using exact-or-ordinal-child namespace matching (`Equals` or `StartsWith` with dot delimiter) and safely handles `null` namespaces, preventing accidental configuration discovery from prefix-sibling namespaces (e.g. `Acme.Database` for `Acme.Data`) or `NullReferenceException`.
*   **Repository Entity-ID Cross-Entity Substitution**: Fixed `GetOrDefaultAsync` in `SourceKnownRepository` so querying with `validate: false` for a `SourceKnownEntityId` or `Guid` of a different entity type returns `null` instead of querying by internal numeric ID.
*   **Auto-Migration Seeding**: Fixed `DrnContextServiceRegistrationAttribute.PostStartupValidationAsync` so `SeedData` is invoked whenever pending migrations are applied, regardless of whether previous migrations were already applied to the database. Documented that duplicate seed prevention/idempotency is the responsibility of `SeedAsync` implementations, not `DRN.Framework.EntityFramework`.


## Version 0.9.6

### Breaking Changes

*   **NexusKey BLAKE3 Derivation**: `NexusKey` now derives both `MacKey` and `EncryptionKey` from decoded 32-byte key material through BLAKE3 derive-key mode with distinct DRN Framework context strings. This replaces the previous custom hash-chain derivation and changes generated secure IDs; existing IDs may require migration, regeneration, or an explicit compatibility strategy.
*   **Repository Cancellation API**: `SourceKnownRepository.CancellationToken` is now read-only and `MergeCancellationTokens` was replaced by the explicit `CancelWhen(token)` lifetime-linking method. `CancelChanges` no longer cancels `ICancellationUtils.Root`; callers that relied on cancel-all behavior must migrate to `cancellation.Root.Cancel()` or `cancellation.Root.Merge(token)`.

### New Features

*   **Repository Cancellation Scopes**: The default repository implementation groups cancellation by concrete repository type within the current DI scope. Instances of the same type cancel together; override the non-nullable protected virtual `RepositoryCancellationScopeKey` to select another shared group.

### Bug Fixes

*   **Repository Query Correctness**: `SourceKnownRepository.CountAsync` now preserves its 64-bit contract with `LongCountAsync`, and generated queries retain both repository and caller SQL tags.

## Version 0.9.5

### Breaking Changes

*   **Npgsql Multiplexing Removal**: Deprecated Npgsql multiplexing configuration has been removed from performance attributes and generated development connection strings. Consumers passing the `multiplexing` constructor argument to `NpgsqlPerformanceSettingsAttribute` or `DrnContextPerformanceDefaultsAttribute` must remove it.

### Changed

*   **PostgreSQL Defaults**: DRN's Npgsql context defaults now target PostgreSQL 18.4 instead of 18.2 when configuring provider compatibility.

### Bug Fixes

*   **Repository Entity-ID Validation**: `SourceKnownRepository` now validates collection `SourceKnownEntityId` inputs against the repository entity type before query/delete filters, preventing cross-entity IDs from matching by internal source ID.

## Version 0.9.4

Dependencies upgraded to dotnet 10.0.8

## Version 0.9.3

Dependencies upgraded to dotnet 10.0.7

## Version 0.9.2

Dependencies upgraded to dotnet 10.0.6

## Version 0.9.1

My family celebrates the enduring legacy of Mustafa Kemal Atatürk's enlightenment ideals and is proud to inherit his spiritual legacy: 'I am not leaving behind any definitive text, any dogma, any frozen, rigid rule as my spiritual legacy. My spiritual wealth is science and reason. Those who wish to embrace me after my death will become my spiritual heirs if they accept the guidance of reason and science on this fundamental axis.'

## Version 0.9.0

My family celebrates the enduring legacy of Mustafa Kemal Atatürk's enlightenment ideals and stands behind his remarkable words: 'Peace at home, peace in the world.'

## Version 0.8.0

My family celebrates the enduring legacy of Mustafa Kemal Atatürk's enlightenment ideals, rooted in his timeless words that 'science is the truest guide in life.' In that spirit, and to honor the 14 March Scientists Day, this release is dedicated to the researchers working for the benefit of humanity, and to the rejection of my first academic paper :) ([JOSS #10176](https://github.com/openjournals/joss-reviews/issues/10176)).

## Version 0.7.0

My family celebrates the enduring legacy of Mustafa Kemal Atatürk's enlightenment ideals and honors 8 March, International Women's Day, a cause inseparable from his vision of equality. This release is dedicated to freedom of speech, democracy, women's rights, and Prof. Dr. Ümit Özdağ, a defender of Mustafa Kemal Atatürk’s enlightenment ideals.

> [!WARNING]
> Since v0.6.0 (released 10 November 2024), substantial changes have occurred. This release notes file has been reset to reflect the current state of the project as of 08 March 2026. Previous history has been archived to maintain a clean source of truth based on the current codebase.

### New Features

*   **DrnContext & Convention Pattern**
    *   **Zero-Config Registration**: `DrnContext<T>` automatically handles service registration, connection string resolution (`ConnectionStrings:ContextName`), and configuration discovery.
    *   **Design-Time Support**: Implements `IDesignTimeDbContextFactory<T>` and `IDesignTimeServices` for seamless migration generation in context-specific folders.
    *   **Startup Validation**: `[DrnContextServiceRegistration]` validates entity types and scopes at startup.
    *   **Custom Migration Scaffolding**: `DrnMigrationsScaffolder` automatically organizes migrations into context-specific `Migrations/` folders, keeping the project structure clean.
    *   **Identity Table Conventions**: `DrnContextIdentity` maps standard Identity tables to clean snake_case names (e.g., `users`, `user_logins`, `role_claims`, `user_tokens`).
*   **Augmented Entity Behavior**
    *   **Auto-Tracking & Lifecycle**:
        - Automatic `CreatedAt`/`ModifiedAt` management.
        - Injection of `ISourceKnownEntityIdOperations` (`EntityIdOps`) during materialization/save for type-safe ID operations.
    *   **Domain Events**: Entity lifecycle events are collected on entities; dispatching/publishing is not performed by this package.
*   **SourceKnownRepository**
    *   **Complete Implementation**: `SourceKnownRepository<TContext, TEntity>` providing standard CRUD, identity validation, and logging.
    *   **Repository Settings**: `AsNoTracking`, `IgnoreAutoIncludes`, and custom `Filters` support via `RepositorySettings`.
    *   **Advanced Pagination**: Cursor-based pagination (`PaginateAsync`) and infinite scrolling (`PaginateAllAsync`) with `EntityCreatedFilter`.
    *   **Secure ↔ Plain Conversion**: `ToSecure` / `ToPlain` methods for converting between encrypted and plaintext entity IDs at the repository level.
*   **Database Configuration**
    *   **Npgsql Optimization**: `[DrnContextPerformanceDefaults]` configures pooling, batching, query splitting, command timeouts, and other Npgsql performance defaults.
    *   **Extensive Defaults**: `[DrnContextDefaults]` configures snake_case naming, JSON options, and places migration history in `__entity_migrations` schema.
    *   **Customizable Options**: `NpgsqlDbContextOptionsAttribute` allows overriding Npgsql (`ConfigureNpgsqlOptions`) and generic DbContext settings.
*   **Development Experience**
    *   **Auto-Connection Strings**: Automatically generates connection strings for local Docker containers (e.g., `Host=postgresql;Port=5432...`) if missing.
    *   **Configurable Keys**: Supports overrides via `DrnContext_DevHost`, `DrnContext_DevUsername`, `DrnContext_DevDatabase`.
    *   **Prototype Mode**: Development-only database recreation on model changes when `UsePrototypeMode=true`, `DrnDevelopmentSettings:Prototype=true`, and `AutoMigrateDevelopment=true`.
    *   **Auto-Migration**: `DrnDevelopmentSettings:AutoMigrateDevelopment` (default `true`) and `AutoMigrateStaging` (default `false`) apply pending migrations per environment at startup.

---

Documented with the assistance of [DiSC OS](https://github.com/duranserkan/DRN-Project/blob/develop/.agent/rules/DiSCOS.md)

---
**Semper Progressivus: Always Progressive**
