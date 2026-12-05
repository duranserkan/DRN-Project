---
name: drn-domain-design
description: "Model DRN aggregates, repository boundaries, contract DTOs, mapping, and paginated APIs."
last-updated: 2026-12-04
difficulty: advanced
---

# Domain Design Patterns

Model DRN applications across `Domain`, `Contract`, `Application`, `Infra`, and `Hosted` using installed package APIs. [Resolve the package version](../overview-drn-framework/SKILL.md#documentation-and-source-references)

For compiler enforcement, diagnostic IDs, and IDE refactorings covering these rules, see [DRN Roslyn](../drn-roslyn/SKILL.md).

## Entity And Aggregate Design

- Derive entities from `SourceKnownEntity`, repository roots from `AggregateRoot`, and JSON document aggregates from `AggregateRoot<TModel>`.
- Annotate each concrete entity with the domain's derived enum-backed entity attribute (`EntityTypeAttribute<TApp>`). Keep an EF materialization constructor, restrict setters, and enforce invariants in constructors and domain methods. [SharedKernel entity contract](../drn-sharedkernel/SKILL.md#entity-base-class)
- Place each concrete entity and its Domain repository interface together in the singular entity-stem folder below its subdomain (for example `Sales/Order/OrderEntity.cs` and `Sales/Order/IOrderRepository.cs`).
- In `Project` layout the module, or the last organization segment, supplies the domain. In `Folders` layout the first business folder supplies it. Keep Domain grouping folders (`<Subdomain>/` or `<Domain>/<Subdomain>/`) folders-only. Use `<owner>/_Shared/` strictly for shared value objects.
- Declare at least one direct `ProjectReference` from each Domain project to a recognized Contract project.

## EF Core Configuration

- Expose only `AggregateRoot` descendants through instance `DbSet<T>` properties on `DrnContext<TContext>`. Keep child entities behind aggregate boundaries and use `[SourceKnownPersistence(typeof(ChildEntity))]` when convention analysis needs membership without a `DbSet<T>`.
- Prefer attributes for ordinary mappings. Place optional `IEntityTypeConfiguration<T>` (`*Config`) classes in `Databases/<owner>/Configurations/`.
- Define relationships before navigation options such as `AutoInclude()`. Let `DrnContext` manage internal IDs, external identity, timestamps, and lifecycle events. Keep computed external identity properties unmapped. [DRN context layout](../drn-entityframework/SKILL.md#drncontext-pattern)

## Services And Repositories

- Mark pure, transient domain services with `IDomainService`. Keep repositories and I/O out of domain services. Load inputs in Application and pass domain values inward.
- Register `IDomainService` and `ISourceKnownService<TEntity>` implementations as `Transient` (enforced by compiler and runtime). Repositories stay `Scoped`.
- Place forwarding or use-case application services under `Services/<owner>/` (or a feature subfolder with matching namespace).
- Implement Domain `ISourceKnownRepository<TAggregate>` contracts in `Infra/Databases/<owner>/Repositories/` using `SourceKnownRepository<TContext, TAggregate>`. Start custom queries from `EntitiesWithAppliedSettings()` to preserve filters, tracking, and includes.

```csharp
public interface IOrderRepository : ISourceKnownRepository<OrderEntity> { }

[Scoped<IOrderRepository>]
public class OrderRepository(OrdersContext context, IEntityUtils utils)
    : SourceKnownRepository<OrdersContext, OrderEntity>(context, utils), IOrderRepository
{
    protected override IQueryable<OrderEntity> EntitiesWithAppliedSettings([CallerMemberName] string? caller = null) =>
        base.EntitiesWithAppliedSettings(caller)
            .Include(o => o.Lines);
}
```

- Validate external GUIDs against the entity type and application partition at the repository boundary. [Validation approaches](../drn-sharedkernel/SKILL.md#validation-approaches)

## Contract Layer And DTO Mapping

- Keep Contract projects dependent only on `DRN.Framework.SharedKernel`. Put internal `Dto` classes, value models, explicit public `*Request`/`*Response` contracts, shared constants, and shared enums in Contract. Keep `[DomainOnly]` enums in Domain.
- Place each `Dto` and its entity-owned `*Request`/`*Response` messages in the owning singular entity-stem folder (`Sales/Order/OrderDto.cs`). Put cross-entity messages at subdomain scope and declare overrides or shared messages with `DrnContractMessage`.
- Pass the optional entity to the `Dto` base constructor for GUID identity and timestamps, and use `required` init properties for entity-specific data:

```csharp
// Contract
public sealed class OrderDto(SourceKnownEntity? entity = null) : Dto(entity)
{
    public required string Number { get; init; }
}
```

- In Domain, covariantly override `SourceKnownEntity.ToDto()` (`public override OrderDto ToDto() => new(this) { Number = Number };`). Metadata-only mappers may return `new(this)`.
- Derive read services from `SourceKnownService<TEntity, TResponse>` and implement `CreateResponseCoreAsync`. Override `CreateResponsesCoreAsync` to batch enrichment. The write-capable `SourceKnownService<TEntity, TResponse, TCreateRequest>` also requires `CreateEntityCoreAsync`.
- Preserve every positive `[Personal]` and `[Sensitive]` classification on projected `Dto` and Contract `*Response` properties, including renamed fields and nested/LINQ projections. Review indirect local/helper mappings manually because static tracking is bounded.
- Map writable request fields through domain constructors or operations so invariants execute on every path.

## API Integration

- Use explicit Contract `*Request` and `*Response` types on public endpoints. Never return, accept, inherit from, or nest a `Dto` or persistence type. Route-only GETs and 204 responses need no empty wrappers.
- Apply `[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]` on strict Request types to reject unexpected caller fields. Explicitly validate enum inputs (for example via allowlist or `Enum.IsDefined`) because JSON and model binding still accept undefined integers.
- Use paged collection endpoints by default: accept `PaginationOptions` for flat initial GET (`GET Paginate`) and `PaginationRequest` for query or POST continuation. Delegate item projection through `ISourceKnownService<TEntity, TResponse>` in a `SourceKnown*Controller` and map custom pages with `result.ToModel(...)` or `CreateResponsesAsync`.
- Use `EntityCreatedFilter.After`, `Before`, `Between`, or `Outside` for creation-date filtering (inclusive by default) to preserve 250 ms ID tick precision.

## Related Skills

- [SharedKernel](../drn-sharedkernel/SKILL.md)
- [EntityFramework](../drn-entityframework/SKILL.md)
- [Hosting](../drn-hosting/SKILL.md)
- [DRN Roslyn](../drn-roslyn/SKILL.md)
