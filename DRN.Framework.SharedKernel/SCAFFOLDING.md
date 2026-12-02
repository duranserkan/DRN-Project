# SourceKnown editable assistance

Use selected artifacts to add a subdomain or aggregate without changing identity, storage or authorization by accident. Configuration classes, custom repositories and application services are optional. Attribute-only entity mapping is normal. See [terminology](CONVENTIONS.md#terminology) for Domain, Subdomain, project stem, and role stem definitions.

The IDE offers bounded configuration, repository-pair, selected-property DTO and selected-operation service refactorings. Actions preview selected files together and decline outdated previews. Plan-only actions help review aggregate/context and controller changes that need more input or unsupported project edits. Full source/project transactions require host support. These snippets provide a manual review fallback. The guarded DRNPERSISTENCE001 constructor fix is separate. Templates run no scripts, generators or database/package operations.

## Record the requested change

Before producing files, record these explicit selections:

| Input | Required decision |
|---|---|
| Application | Application root, loaded projects, project roles and namespace roots. |
| Ownership | Subdomain and optional feature. Use the project layout and matching namespace. |
| Aggregate | Existing exact type, or user-supplied identity allocation plus business constructor/invariants for a new type. Never choose the next local EntityType byte. |
| Persistence | Exact target context and established inclusion. Conventional names use `<Subdomain>Context` or `<Subdomain>DbContext`. Folders layout also accepts `<Domain><Subdomain>Context` or `<Domain><Subdomain>DbContext`. Other additional same-subdomain context names require an explicit `DRNCONVENTIONINPUT001` exception. Cross-owner reuse needs a separate narrow DRNOWNERSHIP002 exception. |
| Artifacts | Select context, configuration, repository contract/implementation, actual use-case service, DTO/request, controller and destination metadata individually. |
| Service | Requested use case, repository binding, service contract, lifetime and implemented business operation. No empty service solely to connect layers. |
| Transport | Exact routes, operations, request/response fields, mapping, creation/deletion behavior, named policies, authentication transport and resource-authorization rules. |

Infer only unambiguous facts. Missing required choices keep the selected transaction unapplied. Do not invent business logic, relationships, credentials, settings, policies or throw-only endpoints.

## Preview and apply contract

The preview lists every new file and existing-file edit, exact destination paths, symbols, project metadata and preimage content. Include all inherited HTTP actions, not only methods written by the template. Record unresolved choices explicitly.

Before application, verify:

1. Every target is within the selected project boundary. Reject traversal, external destinations and symlink escapes. Check case-insensitive as well as exact path collisions.
2. Existing files, symbols, members, partial declarations and linked documents do not conflict. Generated leaf names must not collide with types or namespaces, including case variants. Every namespace segment must be free of a same-parent type collision. Never overwrite a colliding file or append a duplicate project item.
3. Configuration discovery is valid for every affected context. Moving or adding a shared mapping must not silently alter another context's scan.
4. All previewed preimages still match. Any intervening source, project or reference change invalidates the preview.
5. The host can apply all selected source and project edits atomically. If it cannot include project metadata, retain the reviewable plan and apply nothing through that action.

Cancellation before application leaves the workspace unchanged. A repeated operation is a no-op or reports an existing matching artifact. It never duplicates declarations. No Fix All is available for identity, membership, ownership, policy or multi-file scaffold decisions. A manual template plan requires the same review and conflict checks. It does not claim atomic workspace support that the host has not demonstrated.

Supplied convention input must pass the shared version, size, record-count and data-only syntax checks described in [conventions](CONVENTIONS.md#declared-inputs). Generation also validates structural field values, including logical paths and reference provenance. Invalid or unsupported input prevents default-path generation. Identical records are idempotent, while contradictory unique-target records are rejected. These checks and symbol preflight run again before applying the solution change. Analyzers validate declared type relationships and exception targets and fingerprints. Refactorings do not use exceptions as generation authority.

Each `DrnSubdomainAlias` must point directly to a canonical subdomain. An alias chain or cycle blocks generation even for an unrelated destination. With valid inputs, the DTO, forwarding service, repository pair and EF configuration actions check the subdomain of each new file in its target project. If any destination uses an alias, the IDE withholds that action. Align the destination owner with the canonical subdomain to enable the offer.

For a selected Domain entity, the configuration, repository, DTO, service, and aggregate review actions validate the producer's assembly metadata against the loaded project. Invalid or ambiguous project identities, explicit project-name, root-namespace, or layout contradictions, assembly-level `DRN.Conventions.Domain` on folder-layout owners, conflicting type classifications, and unsupported role overrides prevent an offer. A loaded project layout fallback applies only when explicit identity and layout metadata are absent. Valid assembly-level `DRN.Conventions.Domain` metadata enforces cross-layer domain matching during target selection. Forwarding a repository operation also requires the repository interface and aggregate to belong to the same Domain assembly.

## Context and tracked destinations

Select an existing Domain aggregate identifier to request **Create aggregate review plan only**. Eligible Infra projects that reference the selected Domain project and their existing contexts are separate choices. Project-name prefixes do not restrict selection. Without an existing context in that owner area, the action explicitly proposes the conventional owner-plus-Context name. Existing contexts must follow the naming convention for their owner. Every partial declaration must also belong to the owner's logical context folder, including files with an explicit `Compile Link`. The action adds only the Markdown `AdditionalFiles` review plan, which records current source fingerprints, existing identity declarations, known inputs and proposed destinations. It creates no C# context, membership, ID, reference or project item. Reconcile the plan with the required business and project-system decisions before implementation.

This example assumes the explicitly selected application is `Shop`, subdomain Sales, Infra namespace `Shop.Infra`, and new context `SalesContext`. Replace these values with the reviewed selection. Do not apply it to rename an existing persisted context.

File `Shop.Infra/Databases/Sales/SalesContext.cs`:

```csharp
using DRN.Framework.EntityFramework.Context;
using DRN.Framework.EntityFramework.Attributes;
using Microsoft.EntityFrameworkCore;

namespace Shop.Infra.Databases.Sales;

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class SalesContextNpgsqlDbContextOptionsAttribute : NpgsqlDbContextOptionsAttribute
{
    // Empty keeps framework defaults. Override hooks such as ConfigureNpgsqlOptions, ConfigureDbContextOptions or SeedAsync to customize this context.
}

[SalesContextNpgsqlDbContextOptions]
public class SalesContext : DrnContext<SalesContext>
{
    public SalesContext() : base(null) { }

    public SalesContext(DbContextOptions<SalesContext> options) : base(options) { }
}
```

The existing DRN base supplies its normal convention/default path. It is an example, not a mandatory base class. Enabled application conventions require concrete application contexts to implement `IDrnContext`, including inherited implementations. The interface alone is not proof of runtime safeguards. Concrete DRN contexts must directly apply a custom options attribute. Prefer a name such as `SalesContextNpgsqlDbContextOptionsAttribute`. Add configuration overrides only for actual selected values.

The context's logical home supplies the default repository and migration directories. When an explicit declaration is needed to resolve ambiguity, use the complete paths.

```xml
<ItemGroup>
  <DrnConventionContext Include="Shop.Infra.Databases.Sales.SalesContext"
                        Repositories="Databases/Sales/Repositories"
                        Migrations="Databases/Sales/Migrations" />
</ItemGroup>
```

IDE actions use the same DDD layer and optional module as the analyzer. For example, `DRN.Nexus.Infra.Orders` can target the Orders module through a direct Domain project reference. Reuse existing context items. Empty destinations need no placeholder files. Infra must reference at least one Domain project directly. The referenced Domain projects collectively supply populated subdomain namespaces matching concrete Infra contexts and repositories. Record existing alternate destinations with explicit metadata and a reason. DRNSTRUCTURE006 independently checks source placement. EF tooling owns generated migrations. Same-owner read/write membership is valid. Verify read-only behavior at runtime. See [project identity by convention](CONVENTIONS.md#project-identity-by-convention).

## Optional entity configuration

Select the existing entity and target context. This example assumes `Shop.Domain.Sales.Order.OrderEntity` uses attribute-based mapping. The action creates `Shop.Infra/Databases/Sales/Configurations/OrderConfig.cs`.

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Shop.Domain.Sales.Order;

namespace Shop.Infra.Databases.Sales.Configurations;

public sealed class OrderConfig : IEntityTypeConfiguration<OrderEntity>
{
    public void Configure(EntityTypeBuilder<OrderEntity> builder)
    {
    }
}
```

The deliberately empty body is the explicitly requested editable configuration starting point. It is not a model-correctness claim or required boilerplate. Preserve all existing annotations and Fluent bodies. Do not introduce inferred keys, relationships, column types or delete behavior.

Confirm the selected context's real discovery path before adding this file. The action recognizes DRN's exact/child default scan, exact base forwarding, and straight-line local-assembly scans using a constant namespace equality predicate. When multiple contexts discover the same configuration file, one action previews that file and names every affected context. Each context must include the entity through an exact `DbSet<T>` property or `[SourceKnownPersistence(typeof(T))]` (not `Inclusion = SourceKnownPersistenceInclusion.Exclude`), follow the owner's naming convention and have every declaration in its logical context folder. Same-subdomain child entities or fluent-only mappings can use `[SourceKnownPersistence(typeof(T))]` to qualify without violating DRNPERSISTENCE008. For a source entity, its handwritten declarations establish its logical home. Unknown local or dependent-project discovery prevents the offer. Arbitrary predicates, external scans and custom destinations still need separate review. The lightbulb is a refactoring on valid code, with no fabricated missing-configuration warning.

Contexts in the global namespace are not configuration-generation candidates.

An intended association can be declared explicitly:

```xml
<DrnConventionConfiguration Include="Shop.Infra.Databases.Sales.Configurations.OrderConfig"
                            Context="Shop.Infra.Databases.Sales.SalesContext" />
```

## Optional repository

On an existing Domain aggregate, the Add scoped repository pair action offers each eligible Infra context separately through the existing project-reference graph. It previews the Domain interface and Infra implementation together. The Infra project must already reference the selected Domain project and include the entity through an exact `DbSet<T>` property or `[SourceKnownPersistence(typeof(T))]` (without `Inclusion = SourceKnownPersistenceInclusion.Exclude`). The action infers `Databases/<owner>/Repositories/` when the context namespace and logical directory agree. For a source entity, its handwritten declarations establish its logical home. An explicit repository destination must resolve to that directory for the action to be offered. Naming prefixes do not have to match. Existing repository bindings, conflicting ownership, unsafe destinations or unsupported discovery prevent the offer. It adds no project reference or destination metadata. The selected action requests scoped registration and names both files in its title.

Choose **Add scoped repository pair and entity configuration** to request those two files plus the optional configuration in one solution change. Its title names the selected context and all three paths. The combined action is offered only when configuration discovery identifies that same single context. A shared configuration scan needs the separate configuration action with its all-context preview. An existing mapping or configuration collision prevents the combined action while an independently valid repository pair can remain available. Cancellation or a changed workspace invalidates the entire combined action. It never applies only part of the three-file selection.

The new interface and implementation must have compatible owners under their respective project layouts.

Give each concrete aggregate a domain repository contract. Add custom repository operations when a use case needs them. This example assumes the existing `OrderEntity` aggregate is included in `SalesContext` and the requested service type is `IOrderRepository`.

File `Shop.Domain/Sales/Order/IOrderRepository.cs`:

```csharp
using DRN.Framework.SharedKernel.Domain.Repository;

namespace Shop.Domain.Sales.Order;

public interface IOrderRepository : ISourceKnownRepository<OrderEntity>;
```

The implementation goes in `Shop.Infra/Databases/Sales/Repositories/OrderRepository.cs`.

```csharp
using DRN.Framework.EntityFramework.Domain;
using DRN.Framework.Utils.DependencyInjection.Attributes;
using DRN.Framework.Utils.Entity;
using Shop.Domain.Sales.Order;

namespace Shop.Infra.Databases.Sales.Repositories;

[Scoped<IOrderRepository>]
public class OrderRepository(SalesContext context, IEntityUtils utils)
    : SourceKnownRepository<SalesContext, OrderEntity>(context, utils), IOrderRepository;
```

Preserve the application's existing registration path. Attribute registration requires the application's real assembly composition path. Do not add duplicate manual registration. Do not guess query filters, tracking settings, keyed selection or a new transaction boundary. Verify effective DI when execution is authorized.

## Entity DTO, optional service and request

A requested repository-backed service may derive from `SourceKnownService<TEntity>`, `SourceKnownService<TEntity, TResponse>`, or `SourceKnownService<TEntity, TResponse, TCreateRequest>`, or implement the corresponding `ISourceKnownService` interface. Supply the actual requested operation and domain behavior before writing it. If the request only needs repository access, no service is required. A service skeleton with a hidden TODO or `NotImplementedException` is not an acceptable output.

For an explicitly requested forwarding use case, select one complete method declaration on an existing Domain repository interface. The action generates a transient service directly in the Application project's `Services/<owner>/` folder, for example `Services/QA/OrderCountVisibleService.cs`. In folder-based domain layout the path includes both domain and subdomain. An existing forwarding service may also live in a feature folder under the owner.

The service forwards the selected method to the repository. Asynchronous (`Task`/`ValueTask`) methods require a `CancellationToken` parameter to qualify. Unsupported signatures, unavailable types, ownership conflicts or a missing existing Domain reference prevent the offer. Use this action when forwarding the existing operation is the intended use case. Implement any additional business validation, queries or writes explicitly.

For DTO and public contract assistance, list each external field, its type, classification, validation owner and mapping source first. Keep internal Contract DTOs separate from explicit public `*Request` and `*Response` contracts. Internal DTOs derive from `Dto` in Contract, preserve `Id`, `CreatedAt` and `ModifiedAt` mapping, and are produced by overriding public parameterless `ToDto()` on the Domain entity. Public HTTP endpoints expose explicit Contract `*Request` and `*Response` models that never inherit or nest a `Dto`. Do not introduce a Contract-to-Domain reference just to simplify mapping.

To request the bounded DTO action, select the complete declarations of the public readable scalar properties to expose on an existing Domain entity. The action offers a loaded Contract project only when the selected Domain project already references it, regardless of naming prefix. Preview includes a Contract DTO in the owning `(Domain, Subdomain)` entity-stem folder plus a `public override {Stem}Dto ToDto()` method on the selected entity. The DTO constructor forwards the source entity to Dto, preserving identity and timestamps. The mapper initializes every selected field. Nonnullable reference fields are required init properties, without invented defaults. Known classification attributes are retained. Internal numeric *Id properties (long or long?), `[DomainOnly]` enum properties, partial properties, unsupported types or unprojected classification metadata prevent the action. This does not generate a creation request, validation, endpoint or authorization behavior.

The selected entity file must exist inside its Domain project. A symbolic link at the file, its project root or an intervening directory prevents the edit. If the path becomes unsafe after preview, both project edits are discarded. An existing instance overload callable without arguments prevents the action. The action also checks extension calls in the loaded solution, including dependent projects. A call that would bind to the new mapper prevents the action.

Conditional compilation around the selected properties, the mapper insertion point or type classifications can prevent the action. This includes inactive partial declarations of the entity or a base class. The action checks for new compiler errors throughout the edited projects and their loaded dependents, including warnings promoted to errors.

Enum properties require an accessible matching enum in the Contract project. Enums nested inside generic containing types are declined.

For example, only after the user selects a public `Number` field, a Contract DTO may be:

```csharp
using DRN.Framework.SharedKernel.Domain;

namespace Shop.Contract.Sales.Order;

public sealed class OrderDto(SourceKnownEntity? entity = null) : Dto(entity)
{
    public required string Number { get; init; }
}
```

The operation's real mapping must populate Number and inherited identity/timestamps from the established entity. This guide does not invent that entity's business members. A creation request requires explicit allowed fields and real domain construction/validation. Existing authorization and input-validation rules remain active.

## Optional controller and exposure inventory

Ordinary MVC controllers and Razor Pages are supported without SourceKnown controller inheritance. Their architecture and public persistence-exposure checks remain active. SourceKnown controller actions retain DRNAUTHORIZATION001 authorization enforcement.

On an existing SourceKnown controller identifier, **Create controller review plan only** adds one Markdown review plan. It inventories inherited SourceKnown and application methods, route/policy/NonAction declarations, source fingerprints and unresolved exposure/mapping/resource decisions. Exact MVC NonAction helpers are summarized. It changes no runnable controller, route, policy, reference or project item. The plan is not a runtime authorization proof or a substitute for explicit choices.

Both review-plan actions require an IDE that supports adding Markdown review plans. They decline colliding destinations, linked or generated selected source and outdated previews. The aggregate plan also requires supported ownership. They add only the selected Markdown plan, with no executable scaffolding or project metadata. Repeating the action at the same existing plan destination declines instead of overwriting it. A saved plan is a review snapshot. Recheck its source fingerprints and decisions before any later implementation. Aggregate entity fingerprints cover handwritten declarations only. Review any generated entity members separately.

Do not emit a controller until every requested operation has a real mapping, named policy and resource-authorization decision. Inheriting a controller base can expose operations immediately.

| Selected base | Inherited HTTP surface to review |
|---|---|
| `SourceKnownReadOnlyController<TEntity,TResponse>` | GetAsync, GetManyAsync, AnyAsync, CountAsync, PaginateAsync, PaginateWithOptionsAsync, PaginateWithBodyAsync. POST lookup/pagination are still reads. |
| `SourceKnownController<TEntity,TResponse,TCreateRequest>` | All read actions plus PostAsync and DeleteAsync. Delegates creation and response projection to `ISourceKnownService<TEntity, TResponse, TCreateRequest>`. |
| `SourceKnownWriteOnlyController<TEntity,TResponse,TCreateRequest>` | PostAsync and DeleteAsync. Inherited reads are sealed NonAction overrides. |

Recheck the installed base's full inheritance chain when creating the preview. For each exposed action record route, verb, selected/enabled state, named policy, resource scope, input/output mapping and cancellation behavior. Disable unselected overridable actions with `[NonAction]`. Include public methods on the concrete controller in the inventory even when they have no `[Http*]` attribute. `IgnoreApi` hides documentation but does not disable routing. Do not use `AllowAnonymous` as a fallback.

Inherited DeleteAsync uses repository direct-delete semantics and does not invoke entity deletion lifecycle hooks. The user's required deletion behavior must be compatible before selecting it. Creation delegates to the injected service's `CreateEntityAsync` implementation (overridable on the controller when needed). Repository filters must enforce the application's data visibility. A named policy alone does not establish per-resource access.

Controller review plans leave application operations, policies and resource decisions for explicit selection. They do not generate throw-only endpoints. Resolve those decisions before implementing the plan.

## Compatibility and evidence

Keep context CLR names, connection keys, schemas, migration history, entity IDs, authentication behavior and public routes stable. Namespace normalization of existing users requires a full consumer inventory and model/snapshot compatibility evidence. Do not hand-edit historical migrations/designers to make the diff appear compatible.

Validate compiler and package behavior in the intended host. Review IDE previews and multi-project application before adoption. Static assistance does not prove model equivalence or runtime authorization. See [conventions](CONVENTIONS.md) for supported rule coverage and exception channels.
