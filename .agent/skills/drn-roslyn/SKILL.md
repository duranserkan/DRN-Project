---
name: drn-roslyn
description: "DRN Roslyn warnings, errors, .editorconfig severity controls, MSBuild convention inputs, code fixes, and IDE refactorings."
last-updated: 2026-12-15
difficulty: intermediate
---

# DRN Roslyn Diagnostics And Tooling

Consumer guide for DRN Roslyn analyzers, generators, code fixes, IDE refactorings, and `.editorconfig` controls. Verify exact installed rules in `CONVENTION-DIAGNOSTICS.md`, `CONVENTIONS.md`, and `SCAFFOLDING.md`. [Locate the package](../overview-drn-framework/SKILL.md#documentation-and-source-references)

## Tooling Runtime And EditorConfig

For changes to the tooling itself, follow the [analyzer and generator authoring guidance](references/authoring.md).

- Packaged analyzer, code-fix, and generator assemblies target `net10.0` (Roslyn 5.12 APIs) for IDE host compatibility while runtime packages and apps target `net11.0`. Reload the IDE solution if tooling fails to load after an upgrade.
- Respect the repository's `.editorconfig` and build enforcement (`TreatWarningsAsErrors`, `EnforceCodeStyleInBuild`). Apply the [convention exception rule](../../../AGENTS.md#convention-exceptions) before lowering severities or suppressing rules.
- Configure per-rule or category severities in `.editorconfig` under `[*.cs]`:

```ini
[*.cs]
dotnet_diagnostic.DRNDTO001.severity = error
dotnet_analyzer_diagnostic.category-DRN.Conventions.Architecture.severity = error
```

- Under `TreatWarningsAsErrors`, default-Warning DRN rules and `.editorconfig` `IDE*` warnings fail builds. During an approved migration, temporarily narrow `WarningsNotAsErrors` to the exact ID and remove it afterward.
- **v0.11.0 breaking rename**: Replace `DRN0001` to `DRN0014` with `DRNENTITY001` to `DRNENTITY014` in `.editorconfig`, `NoWarn`, `WarningsAsErrors`, `#pragma warning`, and `[SuppressMessage]`.

## Core Diagnostics (Transitive, 29 Rules)

These run across referencing projects independently of convention activation.

### Entity Identity (`DRN.Domain`, default Error except `004`/`011`/`012` Warning)

- `DRNENTITY001`: Concrete non-private `SourceKnownEntity` must declare a derived entity type attribute.
- `DRNENTITY002`: Unique `EntityType` byte per `AppId` across local and transitive project/DRN references.
- `DRNENTITY003`: Apply entity type attributes only to concrete non-private `SourceKnownEntity` classes.
- `DRNENTITY004` *(Warning)*: Unique unqualified entity class names per `AppId`.
- `DRNENTITY005`: Single non-test `AppId` per compilation unless `AllowMultipleAppIds`, `IsTestProject`, or `UseMicrosoftTestingPlatformRunner` is `true` (`TestApp` 127 excluded).
- `DRNENTITY006`: Concrete `IAppId` publishes a constant partition and returns it from `AppId` (checked without entities too).
- `DRNENTITY007`: Declared `AppId` partition must be in `0..127` (checked without entities too).
- `DRNENTITY008`: Derived attribute inherits `EntityTypeAttribute<TApp>` forwarding one `byte`-backed enum unchanged. Direct `[EntityType<TApp>(n)]`, `[TestEntityType(n)]`, and raw-byte wrappers fail.
- `DRNENTITY009`: Constant `EntityTypeId` `AppId` (including nullable numeric casts) must be in `0..127`.
- `DRNENTITY010`: Constant `SourceKnownEntityIdFormat` (including nullable numeric casts) must be defined.
- `DRNENTITY011` *(Warning)*: Do not hide `Id`, `EntityId`, or `EntityIdSource`.
- `DRNENTITY012` *(Warning)*: Concrete entities cannot be generic or nested in generic types.
- `DRNENTITY013`: Rejects abstract entities in metadata APIs, `typeof` lookups, method groups, and repository bindings.
- `DRNENTITY014`: Rejects `GetEntityId`, `ToSecure`, or `ToPlain` on fresh entities. Use injected ID utilities.

### Data Classification (`DRN.Classification`, default Error except `010` Warning)

Check [identifier traceability](../../../AGENTS.md#identifier-traceability) before applying fixes. Test name collisions against both opaque and credential IDs. Never exempt an ID suffix.

- `DRNCLASSIFICATION001`: Matching public readable instance properties need `[Personal]`, `[Sensitive]`, derived positive attribute, or direct `[Sensitive(false)]`.
- `DRNCLASSIFICATION002`: `[Sensitive(false)]` applies only to eligible properties. Derived `SensitiveAttribute` cannot forward `false`.
- `DRNCLASSIFICATION003`: Protect matched `IScopedLog`/`IDiagnosticSanitizer` captures or add adjacent `// DiagnosticNameExemption: ExactName | Justification` (cannot waive `sensitiveFieldPaths`).
- `DRNCLASSIFICATION004`: Use DRN `Sensitive`/`Personal` attributes instead of unverified custom Microsoft classification attributes.
- `DRNCLASSIFICATION005`: Move matching anonymous properties to named annotated models (EF migration selectors exempt).
- `DRNCLASSIFICATION006`: Classify statically known matching dictionary keys via `AddDictionary`/`SanitizeDictionary` or adjacent comment.
- `DRNCLASSIFICATION007`: Register at most one valid `data-classification-rules.json` (or `diagnostic-rules.json`) per project (`EmbeddedResource`/`AdditionalFiles`, max 65,536 chars and 256 rules).
- `DRNCLASSIFICATION008`: Remove or redact sensitive `ILogger` placeholders, scope keys, and directly captured classified properties.
- `DRNCLASSIFICATION009`: Exemption comments sit directly above the statement with exact name and justification (no wildcards).
- `DRNCLASSIFICATION010` *(Warning)*: Remove or fix unused `DiagnosticNameExemption` comments.
- `DRNCLASSIFICATION011`: Reduce captured model size or classify subtrees when traversal hits its work limit.
- `DRNCLASSIFICATION012`: Reduce or directly classify captures hitting the 256 interface-property scan limit.

### Authorization And Hosting (Default Error)

- `DRNAUTHORIZATION001` (`DRN.Security`): Exposed `SourceKnown*Controller` actions require nonblank `[Authorize(Policy = "...")]`. `[AllowAnonymous]`, bare `[Authorize]`, and roles-only fail (`[NonAction]` exempt, `IgnoreApi` checked).
- `DRNHOSTING001` (`Hosting`): Fix invalid hosted accessor declarations, unsupported controller/Razor paths, >5 group depth, or name collisions.
- `DRNHOSTING002` (`Hosting`): Every `DrnProgramBase<TProgram>` descendant must end with case-sensitive `Program`.

## Application Convention Warnings (51 Rules)

All 51 rules default to **Warning** on `<organization>.<layer>[.<module>]` projects whose `RootNamespace` matches `MSBuildProjectName` exactly (excluding `Framework`, `Test`, `Tests`, `Testing`, `Analyzer`, `Analyzers`, `CodeFixes`, `Generator`, `Generators`).

| Prefix (`DRN.Conventions.*`) | IDs | Public rules |
|---|---|---|
| `DRNARCHITECTURE` (`.Configuration`, `.Contract`, `.Architecture`) | `001` to `008` | `001` 4,096-node contract limit. `002` No entities/`DbContext`/`DbSet`/repos in public contracts. `003` Layer reference matrix. `004` Implementation in owning layer. `005` No forbidden layer APIs. `006` Required direct `ProjectReference`s (Hosted->App+Infra, Infra->Domain, Domain->Contract). `007` Pure Domain services. `008` Concrete Domain services implement `IDomainService`. |
| `DRNOWNERSHIP` (`.Ownership`, `.Architecture`) | `001` to `004` | `001` Unambiguous `(Domain, Subdomain)` namespace/folder. `002` No cross-subdomain entity use (PageModels and ordinary MVC controllers excluded). `003` Infra contexts/repos match populated Domain subdomain. `004` Domain project has a compiled type in a valid subdomain folder. |
| `DRNSTRUCTURE` (`.Structure`, `.Context`) | `001` to `009` | `001` Namespace matches `Compile`/`Link` path. `002` Context ends in `Context`/`DbContext`. `003` Conventional `Repositories`/`Migrations` destinations. `004` Suffixes `*Entity`, `*Repository`, `*Service`, `*Controller`, `*Config`. `005` Entities in `<owner>/<EntityStem>/`. `006` Context+options in `Databases/<owner>/`, flat `Configurations/`, `Repositories/`, `Migrations/`. `007` Options `<ContextName>*Options[Attribute]`. `008` Folders-only Domain grouping, `_Shared/` value objects only. `009` Rejects `DrnSubdomainAlias` across layers. |
| `DRNPERSISTENCE` (`.Context`, `.Persistence`, `.Migrations`) | `001` to `009` | `001` Required `DbContextOptions<T>` ctor. `002` Keep options in DRN ctor. `003` Preserve `base.OnModelCreating`. `004` No conflicting `[SourceKnownPersistence]` include/exclude. `005` Discoverable `*Config`. `006` Migration/snapshot matches context destination. `007` Concrete app `DbContext` implements `IDrnContext`. `008` `DrnContext<T>` `DbSet<T>` exposes `AggregateRoot` only. `009` Concrete DRN context directly applies custom `NpgsqlDbContextOptionsAttribute`. |
| `DRNREPOSITORY` (`.Repository`, `.Application`) | `001` to `004` | `001` Repository aggregate matches non-excluded context. `002` `ISourceKnownService<T>` binds matching repository. `003` Domain aggregate has `ISourceKnownRepository<T>` in same assembly/namespace/folder. `004` Assigned Infra aggregate has concrete `SourceKnownRepository`. |
| `DRNDEPENDENCYINJECTION` (`.Registration`) | `001` to `004` | `001` Effective registration on `AddServicesWithAttributes` paths and keyed demands. `002` Concrete App/Infra `I{Name}` (or `HostedService`) has one matching `LifetimeAttribute`. `003` Hosted/App/Infra/Utils declare static `*Module` calling `AddServicesWithAttributes()`. `004` `IDomainService` and `ISourceKnownService<T>` register `Transient`. |
| `DRNDTO` (`.Contract`, `.Structure`) | `001` to `006` | `001` Concrete entity overrides `ToDto()` via `new(this)`. `002` DTO in singular entity-stem folder (`Sales/Order/OrderDto.cs`). `003` Preserve `[Personal]`/`[Sensitive]` on DTO and `*Response` projections (initializers, `with`, ctors, nested/LINQ `Select`). `004` Entity `*Request`/`*Response` beside DTO (`DrnContractMessage` overrides/shared). `005` Never return, accept, inherit, or nest `Dto` publicly. `006` Public endpoints use explicit Contract `*Request`/`*Response`. |
| `DRNENUM` (`.Contract`) | `001` to `005` | `001` Domain enums need `[DomainOnly]` or move to Contract. `002` No `[DomainOnly]` outside Domain. `003` No `[DomainOnly]` publicly. `004` Zero member needs `[AllowZero]`. `005` `[AllowZero]` needs named `0` member. |
| `DRNCONVENTIONINPUT` (`.Configuration`) | `001` | Invalid project name, `RootNamespace`, `DrnDomainLayout`, chained/cyclic `DrnSubdomainAlias`, invalid `DrnContractMessage`, or non-conventional context names. |
| `DRNCONVENTIONEXCEPTION` (`.Exceptions`) | `001` | `DrnConventionException` needs exact diagnostic, `SymbolTarget`, `Reason`, `Owner`, and future UTC `Review` (`yyyy-MM-dd`). Rejects wildcards, namespace-wide suppressions, and stale fingerprints. |

## MSBuild Inputs, Code Fixes, And Refactorings

- `DrnDomainLayout` selects `Project` (default) or `Folders`. Project identity, layout and build-generated logical paths and references supply the analyzer evidence.
- The three convention items are `DrnSubdomainAlias`, `DrnContractMessage` and `DrnConventionException`. Use a justified `[SuppressMessage]` for symbol exceptions. `AllowMultipleAppIds` and `DrnHostingViteManifestPublishItemsEnabled` are separate settings.
- **Convention first**: Align names, namespaces, and folders before adding overrides or narrow `DrnConventionException` entries.
- **Code fixes**: `DRNCLASSIFICATION001` (`[Personal]`/`[Sensitive]` FixAll or single `[Sensitive(false)]`), `DRNCLASSIFICATION002` (`Use Sensitive(true)`), `DRNCLASSIFICATION004` (FixAll), `DRNPERSISTENCE001` (options ctor).
- **IDE refactorings** (`SCAFFOLDING.md`): Optional `*Config`, scoped repository pair (and pair + config), selected-property Contract DTO + `ToDto()`, transient forwarding service in `Services/<owner>/` (async requires `CancellationToken`), and Markdown-only aggregate/controller review plans.

## Related Skills

- [DRN framework overview](../overview-drn-framework/SKILL.md)
- [SharedKernel](../drn-sharedkernel/SKILL.md)
- [EntityFramework](../drn-entityframework/SKILL.md)
- [Hosting](../drn-hosting/SKILL.md)
- [Code review](../basic-code-review/SKILL.md#diagnostic-suppressions)
