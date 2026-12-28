---
name: drn-sharedkernel
description: "DRN domain primitives, Source-Known identity and time, repository and service contracts, pagination, exceptions, and attributes."
last-updated: 2026-12-28
difficulty: intermediate
---

# DRN.Framework.SharedKernel

Contract and Domain projects can reference `DRN.Framework.SharedKernel` directly. Use its installed README, `CONVENTIONS.md`, and XML documentation for full signatures and rules. [Locate the package](../overview-drn-framework/SKILL.md#documentation-and-source-references)

Consumers infer layer and ownership from the producing project’s name, root namespace, domain layout and CLR types. For Roslyn warnings, errors, `.editorconfig` severity settings, MSBuild convention inputs, and IDE refactorings, see [DRN Roslyn](../drn-roslyn/SKILL.md).

## Entity Base Class

- Derive an entity from `SourceKnownEntity` or an aggregate from `AggregateRoot`, and covariantly override `public abstract Dto ToDto()` to return the owning Contract DTO via `new(this)`.
- Use `SourceKnownEntity<TModel>` or `AggregateRoot<TModel>` for a [JSON document](../drn-entityframework/SKILL.md#augmented-entity-behavior). Assign `Model` before saving.
- Enforce invariants through domain constructors and operations. Use internal `long Id` for persistence and `Guid EntityId` externally.
- EF supplies identity operations on saved and queried entities. Use injected ID utilities on fresh entities (`DRNENTITY014`). An assigned ID does not prove persistence.
- `EntityCreated`, `EntityModified`, and `EntityDeleted` domain events collect lifecycle transitions without dispatching them. [EF lifecycle](../drn-entityframework/SKILL.md#augmented-entity-behavior)

### Application Partitions And Entity Types

- Declare a domain attribute inheriting `EntityTypeAttribute<TApp>` with one constructor forwarding one `byte`-backed enum unchanged. Direct `[EntityType<TApp>(byte)]`, `[TestEntityType(byte)]`, and raw-byte wrappers fail `DRNENTITY008`.
- Assign each concrete, effectively non-private entity a unique byte within its `IAppId` partition (`0` to `127`). Generic abstract bases need closed concrete descendants. Keep `Id`, `EntityId`, and `EntityIdSource` unshadowed.
- Concrete `IAppId` implementations must publish a constant partition in `0..127` and return it from `IAppId.AppId` even in projects without entities (`DRNENTITY006`/`007`). Built-in partitions: `DefaultApp` (`0`), `NexusApp` (`126`), and `TestApp` (`127`).
- Define an enum-based fixture attribute derived from `EntityTypeAttribute<TestApp>` for test entities. Different partitions may reuse an entity byte.

## Source-Known Identity System

The epoch and minimum UTC have built-in defaults. To override them, call `SourceKnownGenerationTime.Initialize(minimumUtc, defaultEpoch)` before startup or first ID/epoch use. An explicit epoch requires a minimum in the same call. The minimum rounds up to a 250 ms boundary relative to the epoch. First use freezes both values even if validation fails. Historical conversion freezes them without enforcing the generation floor. Preserve the origin across services and restarts because persisted IDs omit it.

### Validation Approaches

- Validate external GUIDs through injected `ISourceKnownEntityIdOperations` (such as `ids.Validate<OrderEntity>(externalGuid)`) or `ISourceKnownRepository<OrderEntity>.GetEntityId(externalGuid)`.
- Parsed `SourceKnownEntityId` records are caller-constructible and validate stored metadata only. Use records only within trusted code.
- `Validate<TEntity>()` and `EntityTypeId(entityType, appId)` verify both identity components. Supply both even when one is zero. `ValidateId()` checks validity alone.
- GUID helpers default to `SourceKnownEntityIdFormat.ConfiguredDefault` (resolving to the immutable Secure or Plain default). Explicit `Auto` accepts both. Conversions reauthenticate using `Auto`, so enforce the required input format first. Undefined formats throw even for null GUIDs and empty batches. [Utils ID formats](../drn-utils/SKILL.md#id-generation)

## Repository Contract

- Place each top-level concrete Domain entity in its singular entity-stem folder directly below its subdomain, such as `Sales/Order/OrderEntity.cs` (`<DomainRoot>.Sales.Order`). Contract DTOs and entity-owned `*Request`/`*Response` messages share that singular stem folder (`Sales/Order/OrderDto.cs`, `<ContractRoot>.Sales.Order`). Former plural entity folders like `Sales/Orders` fail `DRNDTO001`/`002`, while plural subdomains like `Orders/Order` remain valid.
- Declare one `ISourceKnownRepository<TEntity>` interface per concrete aggregate in the same Domain assembly, namespace, and folder (`Sales/Order/IOrderRepository.cs`).
- `IDomainService` marks pure, transient domain services (`DRNARCHITECTURE007`/`008`).
- `ISourceKnownService<TEntity>` exposes `Repository`. `ISourceKnownService<TEntity, TResponse>` adds `CreateResponseAsync` and `CreateResponsesAsync`. `ISourceKnownService<TEntity, TResponse, in TCreateRequest>` adds `CreateEntityAsync`. Matching `SourceKnownService` abstract bases enforce argument, cancellation, and projection invariants around protected `CreateResponseCoreAsync`, virtual batched `CreateResponsesCoreAsync`, and `CreateEntityCoreAsync`.
- Keep internal DTOs derived from `Dto` in Contract, keep public HTTP models explicit (`*Request`/`*Response`), and use GUID overloads at external boundaries. See [domain design](../drn-domain-design/SKILL.md) and [repository cancellation](../drn-entityframework/SKILL.md#repository-cancellation).

### Pagination

- `PaginationRequest.From()` defaults to 10 items, max 100, ascending. Bind flat first-page query or JSON inputs via `PaginationOptions` and `PaginationRequest.DefaultWith(options)`.
- Changing page size, effective max (capped at 1,000), or direction resets the cursor to page one. `PaginationRequest.From(resultInfo, jumpTo: n)` limits movement to 10 pages in either direction. Direct `resultInfo.RequestPage(n)` has no such limit.
- Refresh detects a next page from an extra fetched row without a total or caller hint. Null JSON `PageSize` or `PageCursor` members fall back to defaults.
- Use `PaginateAsync` for interactive pages, `PaginateAllAsync` for streaming, and `ToModel(...)` for projection.

## Exceptions, JSON, And Paths

### Choosing An Exception

- In a DRN request, prefer the throwing helpers on `ScopeContext.Problem` (`ScopeProblem` in `DRN.Framework.Utils.Scope`). Call `ScopeContext.Problem.NotFound("Order missing")` directly. The helper throws immediately and leaves public defaults unchanged. Set only client-safe fields explicitly. [Request scope](../drn-utils/SKILL.md#http-and-ambient-context)
- Use `throw ExceptionFor.NotFound("Order missing")` in SharedKernel, startup, workers, repositories and other code that can run outside a request. Use the factory when an exception value is needed for a throw expression, diagnostic `Data`, or a faulted task. Avoid direct construction of built-in DRN exceptions. Keep lower layers independent of ambient request state.
- Choose `Configuration` (500) for invalid server settings, registrations and mappings. Use `Validation` (400) for invalid submitted data. Preserve argument checks, cancellation, disposal, operational failures and provider-specific exceptions when their native behavior matters. Check callers, catch filters and tests before changing a type.
- Keep inner exceptions, categories and diagnostic data private. Preserve intentional HTTP results, authentication challenges, aborts and form errors. Custom subclasses inherit status. Direct `DrnException` subclasses default to 500. [Hosting error handling](../drn-hosting/SKILL.md#error-responses)

### JSON And Paths

- `JsonConventions.DefaultOptions` uses camelCase, string enums, trailing commas and max depth 32. It writes `long` values as numbers within JavaScript's safe integer range and strings outside it. Conversion errors omit the submitted input.
- DRN initializes process-wide JSON defaults. When a consumer compares exact bytes or requires stricter parsing, use dedicated reusable options for that contract. Verify casing, order and encoding with an independent consumer fixture. A round trip through the same serializer can hide mismatches.
- Use `GetPathWithinDirectory()` to reject parent traversal and symbolic links. It accepts missing child paths while checking existing ancestors for symlinks. [Utils app data](../drn-utils/SKILL.md#registration-and-configuration)

## Attributes

- Preserve [identifier traceability](../../../AGENTS.md#identifier-traceability) through entity and DTO projections. Keep internal keys out of public JSON. `[JsonIgnore]` controls serialization independently of logging.
- Mark protected members with `[Sensitive]`, `[Personal]` or derived attributes. Mapped interface classifications propagate to concrete and nested captures. `[IgnoreLog]` skips capture without waiving declaration checks. Direct `[Sensitive(false)]` requires a built-in name collision and [explicit approval](../../../AGENTS.md#convention-exceptions). It cannot override positive classifications or configured URL/path rules.
- **Project catalog**: Register at most one `data-classification-rules.json` (or `diagnostic-rules.json`) per project as `EmbeddedResource` or `AdditionalFiles`. Backend runtime capture still requires explicit classifications.
- **Enums**: Shared application enums live in Contract. Domain-only enums require `[DomainOnly]` and cannot appear in public contracts. Any enum with a zero-valued member requires `[AllowZero]`.
- **Diagnostics**: See [DRN Roslyn](../drn-roslyn/SKILL.md) for all `DRNENTITY*`, `DRNCLASSIFICATION*`, `DRNAUTHORIZATION001`, and convention diagnostic IDs, severities, and exemptions.
