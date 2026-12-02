# SourceKnown application conventions

Application projects receive ownership, placement and boundary warnings by default. Conventions do not configure EF, allocate entity IDs, register services or authorize endpoints. Existing SourceKnown identity, classification and authorization diagnostics remain independent of convention activation.

Provider and composition analysis are bounded. Quiet analysis does not establish model, registration, authorization or performance correctness. Validate those properties through the application's runtime and model checks.

## Terminology

The SharedKernel README defines [project and ownership terminology](README.md#project-and-ownership-terminology), including the meaning of `<owner>` in paths, with examples for both domain layouts.

## Project identity by convention

Name participating projects `<organization alias>.<layer>[.<module>]`. The analyzer recognizes seven DDD layers by whole, case-insensitive name segments.

| Layer | Responsibility |
|---|---|
| `Application` | Coordinates use cases and repository calls. |
| `Domain` | Owns aggregates, value objects, pure domain services and repository contracts. |
| `Contract` | Defines public requests, responses and shared contract enums. |
| `Utils` | Supplies reusable technical utilities. |
| `Hosted` | Hosts endpoints and composes application and infrastructure services. |
| `Infra` | Implements repositories, database contexts and other infrastructure adapters. |
| `SharedKernel` | Supplies common primitives and abstractions shared across layers. |

All segments before the layer form the organization alias. The layer can be followed by one module. Use valid C# namespace identifiers for the segments. In `DRN.Nexus.Application.Orders`, the alias is `DRN.Nexus`, the layer is `Application` and the module is `Orders`. The same solution can contain `DRN.Nexus.Application.Campaign`, `DRN.Nexus.Hosted` and `Sample.Hosted`.

Set `RootNamespace` to the exact project name, including letter case. The SDK default normally supplies it. The assembly name may differ. DRNCONVENTIONINPUT001 reports a missing alias (`Domain.Orders`), ambiguous layers (`Shop.Domain.Infra`), extra module segments (`Shop.Domain.Orders.EU`) and mismatched root namespaces. A name without any recognized layer, such as `Acme.Telemetry` or `Acme.Hosting`, falls outside the project naming and root namespace convention.

Layer-bearing framework, test and tooling projects also follow the naming and root namespace convention. Whole segments `Framework`, `Test`, `Tests`, `Testing`, `Analyzer`, `Analyzers`, `CodeFixes`, `Generator` and `Generators` exclude these projects from application architecture and placement analysis.

Build targets supply convention inputs and basic project metadata for C# projects. The analyzer uses inferred identity to decide which application rules apply. The input fragment's `Version("1")` is a data schema version, independent of project identity. Existing identity, classification and authorization analyzers remain active independently.

Review new warnings when upgrading, particularly with warnings-as-errors. Use standard `.editorconfig` diagnostic severity settings or narrow reasoned suppressions for intentional exceptions. No custom activation or identity property is needed.

Split roles use `DrnConventionRole` items with nonoverlapping `NamespacePrefix` and `LogicalPathPrefix`. Review direct edges against each applicable role, without combining permissions.

Placement uses `Compile`/`Link` logical paths, ordinal case and normalized separators. Physical source paths inside the project are normalized to project-relative paths. Unlinked files under intermediate-output directories do not produce logical-path records, regardless of whether those directories are relative, rooted or parent-relative. They remain compiled and supply semantic evidence. Explicit `Link` metadata is preserved for validation. Absolute logical paths, traversal and external source without a valid link are invalid. Missing paths defer path checks. Organization warnings target handwritten code. Cross-owner checks include inherited signatures and generated uses when a handwritten partial/member or exact ownership input provides an actionable location. Fully generated consumers without such a location remain unreported. Migration identity checks include generated artifacts.

## Ownership and persistence

Concrete application-owned EF `DbContext` subclasses must implement `IDrnContext` when conventions are enabled. An inherited implementation counts. No particular `DrnContext` base is required, and abstract bases receive no duplicate interface-policy warning. A specialized context can use a narrow, justified DRNPERSISTENCE007 exception. External context declarations are not rewritten or certified. Implementing the interface alone does not establish provider setup, model validation, lifecycle hooks or every DRN runtime safeguard.

Business subdomain checks apply to Domain types and entities, persistence contexts/configurations, repository and service bindings, DI-registered Application/Infra services, and SourceKnown controllers. Nested helper types retain their owning type's boundary. Ordinary MVC controllers, Razor page models, tag helpers and unclassified helpers do not acquire business ownership from navigation or utility namespaces. Razor page models may use domain entities; their folders represent navigation. Public API contract checks still apply to MVC controllers, and project dependency and implementation-role checks remain independent. Existing DRNAUTHORIZATION001 enforcement still applies to SourceKnown controllers.

The first business folder beneath the role supplies the subdomain in single-domain projects (`DrnDomainLayout=Project`, the default). Hosted may first use `Controllers` or `Pages`, Application may use `Services`, and Infra uses `Databases` for persistence. For single-domain projects, the project stem (or explicit `<DrnDomain>`) supplies the domain name. `QA.Domain.Ecommerce.Order.OrderEntity` owns `(QA, Ecommerce)`, `QA.Domain.QA.Order.OrderEntity` owns `(QA, QA)`, and `QA.Domain.Order.OrderEntity` lacks a subdomain. For multi-domain projects, set `<DrnDomainLayout>Folders</DrnDomainLayout>` so the first two segments declare `<Domain>/<Subdomain>`. `Sample.Domain.QA.Common.Order.OrderEntity` and `Sample.Domain.Billing.Common.Invoice.InvoiceEntity` have distinct `(Domain, Subdomain)` owners. Combining `DrnDomainLayout=Folders` with `DrnDomain` reports DRNCONVENTIONINPUT001. In Project layout an explicit domain must match a named project module.

For source types, the analyzer uses the project-relative logical directory, including an explicit `Compile Link`. Match the namespace to that directory. Folder ownership requires all handwritten declarations to agree on the owner and the role mapping selected by the namespace. Otherwise the analyzer uses the namespace and checks each known source placement. Reference assemblies expose the namespace and project layout.

To migrate, remove type-level and assembly-level `[SourceKnownSubdomain]` attributes. Remove `Domain` and `Subdomain` metadata from `DrnConventionOwnership` and `DrnConventionContext` items. A nonempty value for either retired field reports DRNCONVENTIONINPUT001 in convention-enabled projects and blocks generation from that input. Delete items used solely to assign ownership. Keep any entity/value classification or EF destination settings you still use. Align the type's logical folder and namespace in its declaring project.

Domain grouping folders (`<Subdomain>/` in Project layout or `<Domain>/` and `<Domain>/<Subdomain>/` in Folders layout) may contain only folders (DRNSTRUCTURE008). Every Domain project must contain at least one populated subdomain folder (DRNOWNERSHIP004). Only root zero-type files (such as `Usings.cs` and assembly attributes) and application identity declarations (`EntityTypeAttribute<TApp>`, `IAppId`, and `[DomainOnly]` `byte` enums referenced as a parameter of a local `EntityTypeAttribute` subclass) may live at the Domain project root. An optional subdomain-scoped `<Subdomain>/_Shared/` (or `<Domain>/<Subdomain>/_Shared/`) folder is reserved strictly for shared value objects (non-static classes, records, or structs) and may never contain entities, repositories, services, enums, interfaces, delegates, static classes, or persistence types.

Ownership retains the declaring assembly, domain, subdomain and named module. Infra, Application and Hosted projects can use Domain entities across organization aliases. Orders and Campaign modules keep distinct owners even when both contain a Sales subdomain. Cross-layout ownership checks compare the resolved domain and subdomain. Two unmodular Project-layout projects without explicit domains can share a subdomain across aliases.

`[SourceKnownPersistence(typeof(OrderEntity))]` declares context membership evidence without adding a `DbSet<T>` (for example, child entities under DRNPERSISTENCE008 or fluent-only mappings). `Inclusion = SourceKnownPersistenceInclusion.Exclude` declares exclusion (for example, entities ignored inside helper methods). Neither changes EF's model, inherits to derived contexts, or suppresses DRNOWNERSHIP002. Missing DbSets do not prove exclusion. Attribute-only mappings need no configuration class or suppression. See [SourceKnownPersistenceAttribute](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.EntityFramework/README.md#sourceknownpersistenceattribute).

Name each context for its inferred subdomain using a `Context` or `DbContext` suffix, such as `SalesContext` or `SalesDbContext` in `Databases/Sales/`. In Folders layout, the context name may also include the domain prefix, such as `BillingSalesContext` or `BillingSalesDbContext`.

## Enums and strict public contracts

Application enums live once in Contract by default, and Domain uses that exact type. Domain-declared enums require `[DomainOnly]` (DRNENUM001). `[DomainOnly]` is invalid outside Domain (DRNENUM002), and `[DomainOnly]` enums cannot appear on public Contract shapes or controller endpoints, including nested or generic wrappers (DRNENUM003). Domain identity `byte` enums may remain CLR-public for attribute constructors.

Contract and Domain enums may define a `0` member only when marked with `[AllowZero]` (DRNENUM004), and `[AllowZero]` requires a named zero member (DRNENUM005). Both rules inspect every resolved member value, including implicit, computed, aliased, later, `[Flags]`, and `[DomainOnly]` zeros. `JsonStringEnumConverter` and default MVC model binding still accept numeric `0` and undefined integer enum values at runtime, so operations must explicitly validate allowed values (for example with allowlist checks or `Enum.IsDefined`).

Endpoint checks include `[ProducesResponseType]` on actions, controllers, and their bases. An action's declarations take precedence over controller declarations for the same HTTP status code.

Declare the generic HTTP models of `SourceKnownReadOnlyController<TEntity, TResponse>`, `SourceKnownController<TEntity, TResponse, TCreateRequest>`, and `SourceKnownWriteOnlyController<TEntity, TResponse, TCreateRequest>` as explicit Contract `*Response` and `*Request` types (never `Dto`s). DRNDTO006 checks the concrete arguments through intermediate generic bases, including when the corresponding actions are disabled.

Public endpoints and Contract messages must not return, accept, inherit from, or nest a `Dto` (DRNDTO005, excluding `[FromServices]` and `[FromKeyedServices]` parameters and inspecting referenced `Application` wrappers and `[ProducesResponseType]` metadata). Public operations returning aggregate data or accepting business payloads use explicit Contract `*Request` and `*Response` types across return types, `[ProducesResponseType]`, and complex `[FromQuery]` parameters (DRNDTO006), while route-only GETs, `StatusCodeResult` (including 204 `NoContentResult`), and untyped `IActionResult`/`ActionResult`/`IResult` need no empty wrappers. `DRNDTO003` verifies `[Personal]` and `[Sensitive]` preservation on both entity `ToDto()` projections and Contract `*Response` object initializers and positional/constructor projections (including nested entity/DTO reads and `abstract` or generic mappers). Apply `[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]` on strict Request types to reject unexpected caller fields while keeping shared `JsonConventions` compatible with EF JSONB and upstream HTTP payloads.

When a response includes a collection of Contract models, classify each projected field on the model that receives it. DRNDTO003 also checks construction of these models in helpers and locals. See the [DTO diagnostic guide](CONVENTION-DIAGNOSTICS.md#entity-dtos-and-public-contracts).

## Declared inputs

| Item | Required relationship and optional evidence |
|---|---|
| `DrnConventionContext` | Exact context metadata name. Conventional `Repositories` and `Migrations` destinations are inferred from namespace and logical source homes. Declare destinations for alternate or ambiguous layouts, with `Reason` for alternatives. Optional `MigrationsAssembly`, `Factory`, `Provider`, `Reason`. Custom construction/provider declarations need a review reason and runtime/model evidence. |
| `DrnConventionOwnership` | Exact type and `Kind` (`Entity` or `Value`) for classification. Ownership follows project layout. Persistence types cannot become neutral values. |
| `DrnSubdomainAlias` | In shared `Directory.Build.props`, set `Include` to the forbidden subdomain segment and `Subdomain` to its canonical spelling. See [subdomain positions by layer](CONVENTION-DIAGNOSTICS.md#drnstructure009-use-the-canonical-subdomain-name). |
| `DrnContractMessage` | In the declaring Contract project, use the exact message metadata name and either its `Dto` metadata name or `Shared="true"`. See [entity-owned and shared messages](CONVENTION-DIAGNOSTICS.md#entity-dtos-and-public-contracts). |
| `DrnConventionConfiguration` | Exact configuration type and `Context`. Records intended association without requiring a configuration class for every entity. |
| `DrnConventionRegistration` | Exact implementation and `Service`, optional `Key`. `Reason` documents a reviewed custom/external path whose runtime behavior still needs validation. |
| `DrnConventionException` | Exact diagnostic, `SymbolTarget`, `Reason`, `Owner`, `Review` (`yyyy-MM-dd`). Optional exact `Entity` and `Context` narrow an exception further. |

Track destinations before repositories/migrations exist, without fake files. When the context has no inferred owner, each explicit destination must be a project-relative path with a `Reason`. Separate migration assemblies require association and compatibility review.

Convention input is a bounded data-only assembly-attribute fragment, with at most 1,048,576 characters and 16,384 records. It must contain exactly one `Version("1")`. Literal strings, parentheses and literal-string concatenation are supported. Identical non-version records are idempotent. Contradictory records for the same unique target are invalid. Malformed or unsupported supplied input prevents refactorings from choosing default convention paths.

Producers export project identity, layout and declared type classifications as assembly metadata. Referencing consumers infer roles from exported project names, falling back to the actual resolved assembly name when that metadata is absent. Package IDs do not establish project roles. Declaring-assembly facts survive reference assemblies. A consumer cannot relabel an established producer entity/value classification. Contradictory exported facts are incomplete input, not a reason to select the first value. Each consumer's own project name determines which application checks apply.

## Progressive dependency rules

Each participating layer has the following minimum dependency requirements.

| Existing layer | Minimum required references |
|---|---|
| Hosted | Direct project references to at least one Application and one Infra |
| Infra | A direct project reference to at least one Domain |
| Domain | A direct project reference to at least one recognized Contract project |
| Application, Contract, SharedKernel, Utils | No additional required layer |

Declare at least one Contract `ProjectReference` in each Domain project, even before Domain code uses a Contract type. Additional contracts may come from other projects, NuGet packages, or transitive dependencies.

Domain can consume contracts published by another repository. The analyzer recognizes the Contract role from the resolved assembly's exported project identity or, when absent, its assembly name. There is no naming-prefix restriction, ordering requirement or upper limit. Multiple Hosted projects may share Infra, Infra may reference multiple Domain projects, and Domain may reference multiple Contract assemblies. Every direct reference must obey the allowed direction. DRNARCHITECTURE006 identifies a missing required role when the reference inventory is complete and valid.

Every Infra project must reference Domain projects that collectively contain at least one populated subdomain namespace. For example, a type in `Shop.Domain.Sales` establishes Sales in that declaring assembly. Subdomain evidence is collected across directly referenced Domain projects. Concrete Infra contexts and repositories must have a matching Domain subdomain. Same-named subdomains in different assemblies retain distinct ownership identities. DRNOWNERSHIP003 reports missing Domain subdomain evidence. An empty directory or namespace with no types is insufficient compiler evidence. Missing required references are reported before dependent subdomain checks.

Allowed references remain separate from required references. Domain may reference Contract, Utils and SharedKernel. Contract may reference SharedKernel. Infra may reference Domain, Contract, Utils and SharedKernel. Application may additionally reference Infra. Hosted may additionally reference Application. Utils may reference SharedKernel. SharedKernel has no outward application-layer dependencies.

SharedKernel is a foundation role for shared contracts and abstract entity, DTO and service bases. It does not become an alternative home for concrete application entities, services, persistence implementations or transport. Existing semantic placement and public-contract rules still apply.

## Service registration evidence

DRNDEPENDENCYINJECTION001 checks explicit implementation/service/key demands and eligible services on an observed `AddServicesWithAttributes()` or `AddServicesWithAttributes(typeof(Marker).Assembly)` path. Ordinary Application orchestration and Infra repository implementations need no SourceKnown base or explicit registration item.

The supported implicit boundary is a concrete, closed Application or Infra implementation of a paired `I{ImplementationName}` interface with a recognized role: Application, Domain, Infra, SharedKernel, Utils, Contract or Hosted. The framework also recognizes the exact `Microsoft.Extensions.Hosting.IHostedService` interface for a class named `HostedService`. Role recognition does not waive DRNARCHITECTURE003's project-reference direction rules. The interface must declare or inherit instance operations, or inherit a recognized service/repository contract. Required parameters of a single public constructor on these implementations, lifetime-attributed services and MVC/Razor transports also establish service relationships when exactly one eligible implementation is available. This includes concrete self-services and literal string `[FromKeyedServices]` selectors. Optional parameters and ambiguous constructor or implementation choices do not establish exact demands. Entities, declared neutral values, DTOs, EF configurations, contexts and configuration-bound types are excluded from implicit implementation discovery.

A paired interface without an observed key demand needs a matching registration under any supported key. Explicit demands and observed constructor dependencies require their exact key or unkeyed registration. A keyed empty string differs from unkeyed registration; the optional project-item `Key` is unkeyed when omitted or empty. Effective inherited lifetime attributes count according to DRN scan behavior. Supported manual registrations are direct generic `AddScoped`, `AddTransient`, `AddSingleton` and their keyed counterparts with implementation types, including concrete self-registration. Factory delegates, non-string keys, custom modules/helpers and unobserved composition are not absence proofs. Unknown composition defers the warning.

Names alone, data-only interfaces, unpaired unused interfaces and arbitrary helper classes do not establish service intent. Such cases need explicit demands or runtime composition review. The analyzer cannot infer every intended service. Use a narrow justified suppression when registration is intentionally unnecessary, and do not add duplicate manual registrations for attributed services.

Eligible `HostedServiceAttribute` implementations satisfy unkeyed `IHostedService` demands and DRNDEPENDENCYINJECTION002's matching lifetime requirement for an `IHostedService` pair. This includes implementations named `HostedService` and descendants of `BackgroundService`. Keyed demands remain separate. Unrelated external calls such as `Math.Abs` beside a scan do not make composition unknown.

Custom nongeneric lifetime bindings can be proven through source-visible explicit constructor chains forwarding `typeof(...)` or type-valued attribute arguments to `LifetimeAttribute`'s service type parameter. Arbitrary expressions and unavailable bodies remain unproven. DRNDEPENDENCYINJECTION001 still defers custom key semantics.

When DRNDEPENDENCYINJECTION002 reports a binding failure, DRNDEPENDENCYINJECTION001 does not repeat it for the same implementation/interface pair. DRNDEPENDENCYINJECTION001 still checks other service demands and key mismatches after a valid binding. Neither rule proves that an attribute scan is called at runtime; DRNDEPENDENCYINJECTION001 defers when no supported scan is observed.

DRNDEPENDENCYINJECTION003 requires Hosted, Application, Infra and Utils projects to declare a public top-level nongeneric static `*Module` class. A public static nongeneric method must accept and return `IServiceCollection` and directly call the DRN attribute scan on that parameter for its own assembly. Parameterless scans and explicit `typeof(LocalType).Assembly` scans count. Nested callbacks and scans of other assemblies do not count. Domain, Contract, SharedKernel, framework and test projects are excluded. This checks the module's structure, not whether the host invokes it.

DRNDEPENDENCYINJECTION002 independently requires one lifetime attribute bound to the matching interface on concrete, closed Application/Infra service implementations paired by exact interface name (`AnswerRepository : IAnswerRepository`). Generic and keyed lifetime derivatives count, including custom derivatives. Direct attributes take precedence over inherited attributes. The binding must match the exact interface symbol and generic arguments; self-registration, other service bindings and multiple selected lifetime attributes fail the rule. Use `[Scoped<IAnswerRepository>]`, `[Transient<IAnswerRepository>]` or `[Singleton<IAnswerRepository>]` according to dependency lifetime requirements. Manual registration and unknown composition do not waive this binding rule. Existing service eligibility exclusions keep entities, DTOs, neutral values, contexts, configurations, bound options, controllers and page models outside its scope. Exact justified convention exceptions remain available.

## Diagnostic catalog

The [full diagnostic reference](CONVENTION-DIAGNOSTICS.md) provides exact messages, applicability, examples, remedies, exceptions and fix risks for every rule.

Convention rules default to Warning in enabled application projects, affecting warning-as-error consumers. No fix renames contexts, moves configurations or rewrites migrations.

| ID | Why and ordinary remedy | Valid / invalid example | Exception and limit |
|---|---|---|---|
| DRNARCHITECTURE001 | Review incomplete public contract inspection. | Public model fits the analysis budget / a member's nested model exhausts it. | Review the named member or reduce its public shape. |
| DRNDTO001 | Each concrete, closed Domain SourceKnownEntity overrides public `ToDto()` returning its Contract DTO from the matching entity-stem group. | `public class CategoryEntity : AggregateRoot` with `public override CategoryDto ToDto() => new(this) { Name = Name };` | Metadata-only and partial projections are supported. |
| DRNDTO002 | Put the DTO in its subdomain and entity-stem folder. | QA/Category/CategoryDto.cs | DRNSTRUCTURE001 checks logical source placement. |
| DRNDTO003 | Preserve each mapped Personal or Sensitive property classification on DTO and Contract `*Response` properties. | A renamed personal property still requires Personal. | Omitted fields need no destination member. |
| DRNDTO004 | Place entity-owned requests and responses beside their DTO. | QA/Category/CreateCategoryRequest.cs | An exact mapping takes precedence over the longest matching entity stem. Shared messages may stay at subdomain scope. |
| DRNDTO005 | Keep `Dto` types out of public Contract messages and controller endpoints. | `CategoryResponse` with explicit fields / `OrderResponse : OrderDto` or endpoint returning `OrderDto`. | Honors `[NonAction]` and `[NonController]`. |
| DRNDTO006 | Use explicit Contract `*Request` and `*Response` types on public endpoints. | `TagController` returning `TagResponse` / endpoint returning raw Contract model. | Route-only GET, `NoContentResult` (204), scalars, and pagination types are exempt. |
| DRNENUM001 | Define application enums in Contract or mark internal Domain enums `[DomainOnly]`. | `TagType` in Contract, `[DomainOnly] SampleEntityTypes` in Domain / unmarked Domain enum. | Single definition per enum vocabulary. |
| DRNENUM002 | Restrict `[DomainOnly]` to Domain enums. | Remove `[DomainOnly]` when moving an enum to Contract. | Prevents public Contract enums from carrying `[DomainOnly]`. |
| DRNENUM003 | Keep `[DomainOnly]` enums off public Contract shapes and controller endpoints. | `SampleEntityTypeAttribute` constructor in Domain / `List<SampleEntityTypes?>` on a Response. | Bounded public-shape graph walk. |
| DRNENUM004 | Require `[AllowZero]` on any Contract or Domain enum with a zero member. | `[AllowZero] TagType { System = 0, User }` / implicit, computed, aliased, later, or `[Flags]` zero without `[AllowZero]`. | Compile-time enum convention. Operations validate runtime input. |
| DRNENUM005 | Require a named zero member whenever `[AllowZero]` is applied. | Remove `[AllowZero]` or declare an explicit `= 0` member. | Prevents misleading opt-ins. |
| DRNOWNERSHIP004 | Ensure every Domain project contains at least one populated subdomain folder. | Domain project with `QA/Tag/TagEntity.cs` / Domain project with only root files. | Project-level exception target `<AssemblyName>:Domain`. |
| DRNSTRUCTURE008 | Keep Domain grouping folders folders-only and `_Shared` subdomain-scoped for value objects. | `QA/Tag/TagEntity.cs`, `QA/_Shared/Money.cs`, root `Usings.cs` and `SampleEntityTypes.cs` / file directly under `QA/`. | Generated files are ignored; partial declarations are checked per file. |
| DRNSTRUCTURE009 | Use the canonical subdomain in folders and namespaces. | With `Dispatch` mapped to `Shipments`, place Application services in `Services/Shipments/`. | The rule checks each handwritten declaration at the [subdomain position for its layer](CONVENTION-DIAGNOSTICS.md#drnstructure009-use-the-canonical-subdomain-name). |
| DRNARCHITECTURE002 | Keep external contracts free of persistence objects. | Contract Request/Response or Guid / public collection containing an entity. | Approved neutral value model. Dto mapping constructors may accept their source entity. Complex or external graphs remain bounded. |
| DRNARCHITECTURE003 | Respect direct application-role edges. | Application to Infra / Domain to Infra. | Exact reasoned integration edge. Direct provenance and resolved assembly/project identity are required. Package IDs do not establish roles. |
| DRNARCHITECTURE004 | Place the implementation in its owning layer. | Context in Infra, controller in Hosted / DTO declared in Domain. | Exact reasoned role exception. |
| DRNARCHITECTURE005 | Remove a forbidden layer dependency. | Domain uses an EF mapping attribute / Domain uses DbContext or EntityTypeBuilder. | Reports independently of implementation placement. |
| DRNARCHITECTURE006 | Supply the required direct project references. | Domain directly references Contract and consumes another Contract package / Domain has only a packaged Contract. | Absence checks require complete, valid inventory. |
| DRNCONVENTIONEXCEPTION001 | Keep observable exceptions exact and reviewable. | Exact target with reason / wildcard, blank reason or due review. | Standard channels below. Source fingerprints bind reviewed content. External switches cannot be universally audited. |
| DRNCONVENTIONINPUT001 | Supply unambiguous project identity and consistent facts. | `Shop.Europe.Infra.Orders` / `Shop.Domain.Infra`, conflicting classifications, non-conventional context names or invalid logical path. | Names without a recognized layer skip project naming checks. |
| DRNDEPENDENCYINJECTION001 | Establish effective registration for explicit or inferred service relationships. | Matching supported registration / eligible service on an observed scan without matching lifetime binding. | Reasoned custom registration. Eligibility and unknown composition limits are described above. |
| DRNOWNERSHIP001 | Give relevant entities and bound services a clear owner. | `Domain.Sales.Order.OrderEntity` / unowned `Domain.OrderEntity`. | Use a subdomain folder and matching namespace, including for technical Identity. Abstract/open intermediates are excluded. |
| DRNOWNERSHIP002 | Make intentional cross-subdomain entity coupling visible. | Same-owner CQRS membership / Sales code uses an Inventory entity without a narrow exception. | Use owning contracts or identifiers, correct misplaced ownership/code, or justify the exact reuse. Membership alone is not an exception. |
| DRNOWNERSHIP003 | Establish Domain subdomains for Infra. | Domain has Sales types and Infra Sales contexts/repositories / empty Domain or unmatched Infra owner. | Types in child namespaces establish subdomains. Empty folders do not. |
| DRNPERSISTENCE001 | Provide the options constructor for a supported construction path. | Public `DbContextOptions<SalesContext>` constructor / DRN context with only a parameterless constructor. | Reasoned custom factory. Existing equivalent generic constraint errors are not duplicated. Guarded additive fix only. |
| DRNPERSISTENCE002 | Preserve Npgsql on the selected construction path. | Forwarded convention options / direct DRN options constructor discards them for null or fresh empty options. | Custom OnConfiguring/factory/helper paths remain unknown. Empty local options delegates do not prove absence. |
| DRNPERSISTENCE003 | Retain required base model setup. | `base.OnModelCreating(model)` / empty override. | Reasoned replacement with integration evidence. Current proof covers straight-line bodies and bounded local forwarding. Arbitrary flow/helpers remain unknown. |
| DRNPERSISTENCE004 | Resolve contradictory persistence declarations. | One explicit inclusion / simultaneous include and exclude. | Shared/external membership is valid. No complete EF model inference or missing-DbSet warning. |
| DRNPERSISTENCE005 | Make intended configurations discoverable. | Same assembly, exact/child context namespace / declared sibling configuration with a proven default scan. | Explicit associations and unambiguous context-area/membership evidence count. Ambiguous CQRS associations need selection. Attribute-only code is valid. |
| DRNPERSISTENCE006 | Preserve declared migration/context association. | Matching context/assembly/destination / known artifact in conflicting destination. | Explicit separate migration assembly. No EF schema equivalence claim or historical rewrite. |
| DRNPERSISTENCE007 | Require IDrnContext on concrete application persistence contexts. | Inherited interface implementation / concrete DbContext without IDrnContext. | Narrow specialized-context exception. Abstract bases are excluded. No runtime-safeguard certification. |
| DRNPERSISTENCE008 | Expose aggregate roots through DrnContext DbSet properties. | DbSet of an AggregateRoot descendant / DbSet of a child entity or keyless row. | Includes inherited instance properties. Unresolved generic entities are deferred. Plain DbContext and DrnContextIdentity are outside this rule. |
| DRNREPOSITORY001 | Keep repository binding compatible with persistence. | Repository uses included OrderEntity / repository targets explicitly excluded OrderEntity. | Exact intentional exception with model evidence. Current reporting focuses on explicit exclusion and supported Ignore evidence. |
| DRNREPOSITORY002 | Keep service and repository aggregate bindings consistent. | OrderService returns OrderRepository / resolved incompatible repository expression. | Exact reviewed adaptation. Current proof is bounded to supported repository expressions. |
| DRNSTRUCTURE001 | Align namespace and logical source home. | `Sales/Order/OrderEntity.cs` under `Domain.Sales.Order` / divergent partial home. | Exact placement exception or split-role mapping. No automatic move. |
| DRNSTRUCTURE002 | Make context names recognizable without changing ownership. | `SalesContext` or `SalesDbContext` / `Store` or `Context`. | Narrow legacy operational exception. Plain DbContext subclasses count; unrelated name lookalikes do not. |
| DRNSTRUCTURE003 | Infer conventional repository and migration destinations. Require explicit destinations for alternate or ambiguous layouts. Validate explicit destinations even without artifacts. | `Databases/Sales/Repositories`, `Databases/Sales/Migrations` without metadata / conflicting logical homes without a declaration. | Reasoned alternate output. No directory scanning or fake initial migration. |

## Aggregate names and repository pairs

Implement `IDomainService` for a business rule that spans domain objects. Pass entities or values to the rule. Put repository reads, writes, application orchestration and infrastructure operations in an Application service or its infrastructure dependencies. A repository property, constructor parameter or method parameter on a domain service violates this boundary. Register Domain services and implementations of `ISourceKnownService<TEntity>`, including its derived service contracts, with a transient lifetime.

Concrete aggregates use an `Entity` suffix. Put the stem folder directly inside its owning subdomain. For example, `OrderEntity` belongs in `QA/Order/OrderEntity.cs` under `<DomainRoot>.QA.Order`. Partial declarations share that directory. The rule applies to concrete, closed aggregates. Repository classes and interfaces end in `Repository`, semantic application services and their contracts end in `Service`, and MVC controllers end in `Controller`. Each suffix needs a nonempty stem. DRNSTRUCTURE002 covers context naming.

Each concrete Domain aggregate requires an interface derived from `ISourceKnownRepository<TEntity>` in the same Domain assembly, namespace and logical folder. For example, `OrderEntity.cs` and `IOrderRepository.cs` both belong in `QA/Order`. Infra must provide a concrete `SourceKnownRepository<TContext,TEntity>` implementing that interface for aggregates assigned to its contexts. Assignment evidence includes DbSets, explicit persistence inclusion and supported configuration application/default discovery. Explicit exclusion or Ignore removes the obligation for that context. An aggregate used by multiple contexts needs one implementation in that Infra project. Merely referencing a Domain assembly does not require repositories for all its aggregates.

| Diagnostic | Requirement |
|---|---|
| DRNDEPENDENCYINJECTION002 | Register each concrete, closed Application/Infra service implementing an exact I{Name} interface through one matching LifetimeAttribute. |
| DRNDEPENDENCYINJECTION003 | Expose a public static *Module class in Hosted, Application, Infra and Utils projects with an IServiceCollection method calling AddServicesWithAttributes() for its assembly. |
| DRNDEPENDENCYINJECTION004 | Register implementations of domain and SourceKnown service contracts as transient. |
| DRNARCHITECTURE007 | Move repository access, infrastructure calls and application orchestration out of domain services. |
| DRNARCHITECTURE008 | Identify concrete Domain service classes with `IDomainService`. |
| DRNPERSISTENCE009 | Directly apply a custom NpgsqlDbContextOptionsAttribute descendant to each concrete, closed DRN context. Inherited options alone do not satisfy this requirement. |
| DRNREPOSITORY003 | Declare the aggregate's repository interface in the same Domain namespace and logical folder. |
| DRNREPOSITORY004 | Implement the assigned aggregate's Domain repository interface through SourceKnownRepository in Infra. |
| DRNSTRUCTURE004 | Use a nonempty Entity, Repository, Service, Controller or Config name for the corresponding semantic role. |
| DRNSTRUCTURE005 | Put each top-level, concrete SourceKnown Domain entity in its stem folder directly below its subdomain and use the matching namespace. |
| DRNSTRUCTURE006 | Place contexts and their options directly in `Databases/<owner>/`. Put EF configurations, repository implementations, and EF migrations and snapshots directly in `Configurations/`, `Repositories/`, and `Migrations/` respectively. Match the namespace to the logical directory. |
| DRNSTRUCTURE007 | Start custom options names with the applied context name and end with Options, before an optional Attribute suffix. |

For example, QA uses `Databases/QA/Configurations/OrderConfig.cs` and `Databases/QA/Repositories/OrderRepository.cs`. Domain and Contract share the same entity-stem group folder directly below the owning subdomain. For `OrderEntity` in subdomain `Sales`, Domain uses `Sales/Order/OrderEntity.cs` (`<DomainRoot>.Sales.Order`) and `Sales/Order/IOrderRepository.cs`. Contract uses `Sales/Order/OrderDto.cs` and `Sales/Order/CreateOrderRequest.cs` (`<ContractRoot>.Sales.Order`). Former plural Contract entity folders such as `Sales/Orders` are rejected by `DRNDTO002` and `DRNDTO001`. A plural subdomain such as `Orders/Order` remains valid because the subdomain and entity group are checked independently.

When migrating downstream solutions from plural Contract entity folders:

1. Move Contract DTOs, entity-owned `*Request`/`*Response` types, and entity-scoped value models from the plural folder (such as `Sales/Orders/`) into the entity-stem group folder (`Sales/Order/`). Leave shared messages at subdomain scope (`Sales/`).
2. Rename namespaces to match the new entity-stem folder (for example, `Sample.Contract.Sales.Orders` to `Sample.Contract.Sales.Order`).
3. Update `using` imports and fully qualified type references across Domain, Application, Infra, Hosted, and test projects.
4. Update explicit CLR metadata names where applicable, including `DrnContractMessage`, `DrnConventionException`, `DrnConventionOwnership`, and explicit type-name strings. Do not hand-edit historical EF Core migrations or model snapshots.

Place SourceKnown application services under `Services/<owner>/` and controllers under `Controllers/<owner>/`. An owner is the subdomain in project layout or the domain and subdomain in folder layout. `Services/QA/OrderService.cs` and `Controllers/QA/OrderController.cs` are valid. Add an optional entity or use-case folder when it helps, such as `Controllers/QA/Moderation/ReviewController.cs`. The full namespace must match the logical directory, including any optional folders and linked files. Forwarding services generated from repository methods go directly into the owner folder.

Concrete, closed DRN contexts must directly declare custom options. Prefer `QAContextNpgsqlDbContextOptionsAttribute`, applied as `[QAContextNpgsqlDbContextOptions]`. `NpgsqlDbContext` is recommended within the name. Shared framework defaults are exempt from naming checks but do not replace this direct declaration.

## Narrow exceptions

Correct real violations first. Standard suppression covers the named diagnostic on one symbol. Use pair-specific project evidence to exempt only one consumer/entity relationship.

```csharp
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "DRN.Conventions.Ownership", "DRNOWNERSHIP002",
    Justification = "This reconciliation reads the existing inventory aggregate inside the reviewed transaction boundary.")]
public void ReconcileInventory() { }
```

This illustrates suppression placement, not an operation template. Project exceptions use resolvable documentation-comment targets or project-level target tokens:

- `DRNARCHITECTURE006`: `SymbolTarget="<AssemblyName>:Application"`, `<AssemblyName>:Infra`, `<AssemblyName>:Domain`, or `<AssemblyName>:Contract` (for example, `Shop.Domain:Contract`).
- `DRNOWNERSHIP003`: `SymbolTarget="<AssemblyName>:Domain"` when no populated Domain subdomain exists, or the unresolved context/repository `T:...` symbol target.
- `DRNOWNERSHIP004`: `SymbolTarget="<AssemblyName>:Domain"`.
- `DRNSTRUCTURE008`: `SymbolTarget="<LogicalPath>"` for zero-type files, or the type's documentation comment ID.
- `DRNDEPENDENCYINJECTION003`: `SymbolTarget="<AssemblyName>:Module"`.
- `DRNREPOSITORY004`: optionally qualify with `Context="Shop.Infra.Sales.SalesContext"` alongside `SymbolTarget` and `Entity`.

```xml
<DrnConventionException Include="DRNOWNERSHIP002"
                        SymbolTarget="M:Shop.Application.Sales.InventoryReconciler.ReconcileInventory"
                        Entity="Shop.Domain.Inventory.Stock"
                        Reason="Reviewed cross-domain reconciliation in one transaction."
                        Owner="Sales team"
                        Review="2027-01-15" />
```

`Review` must be later than today's UTC date. Due reviews refuse the waiver with DRNCONVENTIONEXCEPTION001. No wildcards or unresolved targets. Optional lowercase SHA-256 `Fingerprint` requires valid logical paths for all source parts. Hash each normalized path + LF + exact declaration text including trivia, sorted by path/span and joined with LF. Moves/edits invalidate it. Obtain fingerprints through authorized review, not unapproved helper scripts.

For locations that cannot take an attribute, use a named `#pragma warning disable DRNOWNERSHIP002` with a concrete adjacent comment and a matching restore in the same file. Broad editorconfig, command-line and CI disabling remain organizational review responsibilities. The analyzer cannot guarantee their absence. Suppressions never relax runtime identity, authorization or database safeguards.

## Editing and adoption

DRNPERSISTENCE001 offers a public forwarding constructor only with an accessible exact base constructor and editable partials. Primary/generated/linked ambiguity, conflicting overloads and nontrivial initialization prevent the fix. No Fix All. Workspace changes invalidate the preview. Review before applying.

See [editable assistance](SCAFFOLDING.md) for configuration, repository pairs, combined repository/configuration, selected-property DTO and forwarding-service actions. Aggregate/context and controller actions produce review plans only. Configuration is optional. Its action is a refactoring, never a fabricated warning. Multi-file actions return one solution change, reject stale snapshots and add no project references. The IDE host must support preview and application of that solution change.

Review diagnostics and models when upgrading application projects. Preserve IDs, context/storage identities and authorization. User namespace moves require consumer inventory and model/snapshot evidence. Use standard diagnostic severity settings for reviewed exceptions independently of runtime safeguards. Validate source and package distribution in the intended compiler and IDE hosts.
