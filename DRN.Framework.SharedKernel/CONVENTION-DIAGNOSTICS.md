# DRN diagnostic reference

Each prefix identifies the requirement that needs attention. Use the full ID for a per-rule severity setting. The Roslyn category controls category-wide settings and can span several prefixes.

```ini
[*.cs]
dotnet_diagnostic.DRNARCHITECTURE005.severity = error
dotnet_analyzer_diagnostic.category-DRN.Conventions.Architecture.severity = error
```

The rules from Architecture through Convention exceptions default to Warning in recognized application projects. Their messages below show placeholders for the relevant symbols or inputs. DRNPERSISTENCE001 offers an individual constructor code fix. See [terminology](CONVENTIONS.md#terminology), [project identity and exceptions](CONVENTIONS.md), and [editable assistance](SCAFFOLDING.md).

## Entity DTOs and public contracts

| ID | Category | Requirement |
|---|---|---|
| DRNDTO001 | DRN.Conventions.Contract | A concrete, closed Domain `SourceKnownEntity` overrides public parameterless instance `ToDto()` returning its matching public Contract DTO from the owning `(Domain, Subdomain)` and entity-stem group. Return the DTO directly with `new(this)` or the equivalent explicit constructor. |
| DRNDTO002 | DRN.Conventions.Structure | Place the DTO under the owning `(Domain, Subdomain)` and entity-stem folder, for example `Sales/Order/OrderDto.cs` or `QA/Category/CategoryDto.cs`. DRNSTRUCTURE001 checks the logical path against the namespace. |
| DRNDTO003 | DRN.Conventions.Contract | Preserve each positive Personal and Sensitive classification on the corresponding DTO or Contract `*Response` property. Checks object initializers, record `with`-expressions, positional/constructor arguments matched to destination properties, nested entity/DTO property chains (such as `entity.Model.StringValue`, `dto.Contact.Email`, and LINQ extension chains such as `entity.Contacts.First().Email`), and projections inside `abstract`, generic, and nested-in-generic types across `Application`, `Contract`, `Domain`, `Hosted`, and `Infra`. Unassigned DTO properties use the same-name entity property when one exists. |
| DRNDTO004 | DRN.Conventions.Structure | Place an entity-owned `*Request` or `*Response` in its DTO's namespace and logical compile folder. Shared messages may live at subdomain scope. |
| DRNDTO005 | DRN.Conventions.Contract | Do not return, accept, inherit from, or nest a `Dto` in public Contract messages or controller endpoints. Checks inherited bases (including closed-generic, non-Contract, and referenced bases), implemented generic interfaces, generic containing types, referenced `Application`, `Contract`, `Domain`, `Hosted`, and `Infra` wrappers, write-only public properties, and `[ProducesResponseType]` metadata on untyped `IActionResult`/`ActionResult`/`IResult` actions. Honors `[NonAction]` and `[NonController]`, and excludes `[FromServices]` and `[FromKeyedServices]` parameters. Bounded to static signatures and metadata. See [DRNARCHITECTURE001](#drnarchitecture001-review-incomplete-public-contract-inspection) for the shared traversal limit. |
| DRNDTO006 | DRN.Conventions.Contract | Use explicit Contract `*Request` and `*Response` types on public endpoints across return types (including standard collection wrappers such as `IAsyncEnumerable<T>` and `ImmutableArray<T>`), `[ProducesResponseType]` metadata, and request parameters (including complex `[FromQuery]` models and inferred JSON bodies on `[ApiController]` actions). Parameters injected with `[FromServices]` or `[FromKeyedServices]` are exempt. On ordinary `ControllerBase` controllers, `Contract`, `Application`, `object`, and `dynamic` payloads require explicit Contract messages while `Hosted`-local operational models (such as `ClientErrorPayload`) remain exempt. Route-only GETs, status-only `StatusCodeResult` subclasses (such as `OkResult` and 204 `NoContentResult`), untyped `IActionResult`/`ActionResult`/`IResult`, allowlisted scalar types, files, `ProblemDetails`, and pagination models are exempt. |

To escalate `DRNDTO001` (or any convention diagnostic) to a build error in projects without `TreatWarningsAsErrors`, add an `.editorconfig` entry:

```ini
[*.cs]
dotnet_diagnostic.DRNDTO001.severity = error
```

DRNDTO004 matches public request and response names against public entity DTOs in the same Contract project, domain and subdomain. Configured subdomain aliases share their canonical root for this lookup. The longest DTO stem at a PascalCase word boundary wins. If there is no leading match, the rule tries the name after `Create`, `Get`, `Update` or `Delete`. For example, `GetProductBatchRequest` belongs beside `ProductBatchDto` when both `ProductDto` and `ProductBatchDto` exist. `OrderingRequest` does not match `OrderDto`. DTOs with the same stem, namespace and logical folder share one destination. A message may stay at subdomain scope when its name has no match or its longest matches have different destinations.

Use `DrnContractMessage` in the defining Contract project to declare the owner by exact CLR metadata name, or mark a message as shared. The explicit declaration takes precedence over the name convention and also supports internal messages. A DTO target must be a local, public, concrete `*Dto` derived from the framework `Dto`. Invalid or contradictory declarations report `DRNCONVENTIONINPUT001`.

```xml
<ItemGroup>
  <DrnContractMessage Include="Freight.Contract.Shipping.ReleaseWindowRequest"
                      Dto="Freight.Contract.Shipping.Parcel.ParcelDto" />
  <DrnContractMessage Include="Freight.Contract.Shipping.ParcelOverviewResponse" Shared="true" />
</ItemGroup>
```

The placement check follows the DTO's actual namespace and logical `Compile` or `Link` folder. A separate file in the same folder is valid. If a handwritten DTO declaration uses a forbidden subdomain alias, move the DTO to the canonical location first. DRNDTO004 resumes checking its inferred and explicitly mapped messages after the move. Update explicit CLR metadata names when moving types between namespaces. DRNDTO002 governs the DTO's own entity folder. DRNSTRUCTURE009 still checks shared messages for a forbidden subdomain alias.

These conventions default to Warning. A projection can expose only the inherited DTO metadata. Domain members can be omitted. A name-rule exemption such as `[Sensitive(false)]` does not preserve a positive classification.

A partial mapper can supply its body in the implementing declaration. The DTO constructor can have additional optional parameters when the mapper calls `new(this)`. The DTO, its containing types and all their type arguments must be public. For an array argument, this includes its element type.

DRNDTO003 checks property reads in dictionary keys and values against the enclosing DTO property. In `Extra = { [Email] = Secret }`, a personal email and a sensitive secret require both annotations on `Extra`. For `Display = Format(new Options { Prefix = Name })`, the classification of `Name` belongs on `Display`. The analyzer checks inputs visible at the call site. Review any additional data read inside the helper body.

In `Contacts = new() { new ContactDto { Label = Email } }`, a personal `Email` requires `[Personal]` on `ContactDto.Label`. In a scalar list initialized with `{ Email }`, the collection property carries the classification. An expression such as `nameof(Email)` exposes only the property name.

The same rules apply to bracket collection expressions. If a custom `Add` or `Collection<T>.InsertItem` extracts the label and stores it as a scalar, classify the collection property. Visible inputs to a collection constructor or a user-defined conversion, including conversions in `??` and spread expressions, contribute to the classification of the property receiving the result.

Contract DTO folders and namespaces use the Domain entity stem directly, without pluralization. For `OrderEntity` (stem `Order`), Domain uses `Sales/Order/OrderEntity.cs` (`<DomainRoot>.Sales.Order`) and Contract uses `Sales/Order/OrderDto.cs` (`<ContractRoot>.Sales.Order`). Former plural entity folders such as `Sales/Orders` fail `DRNDTO002` and `DRNDTO001`. A plural subdomain such as `Orders/Order` remains valid because the subdomain and entity group are checked independently. The IDE action requires the entity stem to be a valid namespace segment. See [aggregate and Contract layout migration](CONVENTIONS.md#aggregate-names-and-repository-pairs) for downstream migration steps.

For DRNDTO003, copy each positive source property annotation to the mapped DTO property, including a nested destination such as `Contact.Email`. An inherited annotation on an override counts. When the concrete receiver is known, annotations on its selected virtual override or interface implementation also count, including through `?.`. A class annotation alone cannot satisfy a source property annotation. When protection comes solely from a source type, an equivalent destination type or property classification preserves it. Classification checks on the initializer remain active whether DRNDTO001 reports a problem or an approved exception covers the DTO's name, namespace, accessibility or constructor arguments.

| ID | Message template | Exception target |
|---|---|---|
| DRNDTO001 | `'{0}' must override public ToDto() returning {1} from its Contract subdomain and constructing it with this.` | Entity type |
| DRNDTO002 | `Place '{0}' under its subdomain in the '{1}' folder and matching namespace.` | DTO type |
| DRNDTO003 | `Projected property '{0}' requires [{1}] from mapped property '{2}'.` | Entity or projecting type |
| DRNDTO004 | `Place '{0}' in '{1}' with namespace '{2}' alongside its entity DTO.` | Request or response type |
| DRNDTO005 | `Public contract or endpoint '{0}' exposes DTO type '{1}'; use an explicit Contract Request or Response without inheriting or nesting a DTO.` | Public member, message type, or controller |
| DRNDTO006 | `Public endpoint '{0}' must use an explicit Contract {1} type instead of '{2}'.` | Action method or controller |

When a local public interface exposes a DTO as a generic interface argument, DRNDTO005 reports on the handwritten interface declaration. If the interface is entirely generated, the warning appears on the handwritten contract that implements it. A message that inherits a public method or event from a DTO base is also checked for DTOs in that member's signature.

DRNDTO005 reports each distinct DTO definition exposed by a type declaration, public member, or controller action, including nested DTOs reachable through public DTO members and generic arguments on DTO-inheriting Contract messages. For example, `EnvelopeDto<OrderDto>` exposes both DTOs, and multiple closed constructions of `EnvelopeDto<T>` report `EnvelopeDto` once per target while inspecting every argument. A declared member has its own diagnostic target even when its type also appears in the declaration's base list. Inherited exposures reported on the same type share one warning per DTO definition. A project exception scoped to one target and DTO leaves the other warnings active.

DRNDTO003 follows values and branch conditions governing returns or returned locals in standard LINQ `Select` selectors through selector locals (including tuple deconstructions, pattern variables, `out`/`ref` arguments, outer-local writes, and direct property or collection storage mutations) and element-preserving sequence operators (such as `Take`, `Where`, `OrderBy`, `Concat`, `DefaultIfEmpty`, `ToArray`, and `ImmutableArray<T>.Select`). In `Contacts = entity.Contacts.Select(c => new ContactResponse { Email = c.Email }).Take(10).ToArray()`, the classification on `c.Email` belongs on `ContactResponse.Email`. Reads inside audit calls, read-only queries, or nested lambdas that do not contribute to the returned value do not trigger a warning. Mutations applied only through a separate alias local or inside external helper bodies remain outside local projection tracking. A Contract model referenced by a response property or generic constraint is also checked when constructed in a local variable or helper, even if its name has no `Response` suffix.

For example, `var added = seen.Add(c.Email)` maps `Email` into the returned collection even when the selector uses `added` separately. Writes such as `row.Extra["email"] = c.Email` require the classification on `Extra`. A `foreach` variable carries the classification of its element. A named tuple field or a nested positional pattern follows the selected element. A conditional write to a response member affects that member, including when the condition occurs inside a loop or a `try` block. In straight-line selector code, a later direct assignment to the same captured local or a later direct auto-property assignment to the same response property supersedes its earlier direct assignment. For a local query, the analyzer considers the captured values at each known enumeration site.

If two selector branches return `new ContactResponse { Display = "Contact", Label = ... }` using auto-properties, only the changing `Label` inherits the branch condition's classification. This also applies to a single ternary expression and to multiple return statements that assign the same constant on every path. With chained ternaries, the analyzer can warn on `Display` even when every arm assigns `"Contact"`. Returning the same unchanged local on both paths adds no classification.

Each enumeration that constructs a response counts, including when the caller discards the resulting collection. If a LINQ callback writes a captured value, the response property receiving that value can depend on which query was selected and whether the callback's source had any elements. Parameterless `Any()` can obtain a count or enumerate, depending on its source. The analyzer considers selector writes possible in that case.

When a source getter directly returns another property on the same object, a selector can follow the full read. For example, if `Summary => Data`, reading `holder.Summary.Name` maps `Data.Name`. A classified `Data.Email` can be projected separately. For a local with a known concrete type, the analyzer uses that type's getter even when the selector reads through a base class or interface. When the getter's inputs cannot be determined, writes to sibling properties can contribute to the warning.

For inherited application actions, DRNDTO006 reports on the concrete controller and names each affected action. Inherited standard SourceKnown actions that share an invalid request or response type produce one warning per type and direction on that controller.

### DRNDTO003 coverage and limits

`DRNDTO003` checks that a DTO or response property preserves the source property's `[Personal]` and `[Sensitive]` annotations. It follows direct and nested initializers, constructor arguments matched to properties, record `with` expressions, and supported LINQ `Select` projections. Inside a selector, this includes locals and branch conditions that affect the returned value.

In an ordinary response mapper, `Label = entity.Primary.Email` exposes the source directly. If the mapper first assigns `entity.Primary.Email` to a local and then uses `Label = email`, the analyzer can miss the mapping. A helper that reads the email internally or a write through a separate alias can also hide where the value goes.

The rule accepts some missed warnings to keep analysis bounded in the IDE and during builds. Guessing from every read in a mapper would also flag unrelated fields, for example when an email is read only for an audit call. Review indirect mappings by tracing the value to the property that receives it. If `Email` carries `[Personal]`, `Label` still requires `[Personal]` even when the analyzer emits no warning.

## Enum conventions

Roslyn category: `DRN.Conventions.Contract`. All five rules default to Warning in recognized application projects.

| ID | Message template | Requirement |
|---|---|---|
| DRNENUM001 | `Enum '{0}' is declared in Domain without [DomainOnly]. Move it to Contract for shared vocabularies or mark it [DomainOnly].` | Declare shared application enums once in Contract. Mark internal Domain enums with `[DomainOnly]`. |
| DRNENUM002 | `Enum '{0}' cannot carry [DomainOnly] outside a Domain project; remove [DomainOnly] from public Contract vocabularies.` | Remove `[DomainOnly]` from any enum outside Domain. |
| DRNENUM003 | `Public contract or endpoint '{0}' exposes [DomainOnly] enum '{1}'; move the enum to Contract and remove [DomainOnly] before exposing it.` | Rejects `[DomainOnly]` enums anywhere in public Contract or endpoint graphs, including nested models, generic wrappers (such as `List<SampleEntityTypes?>`), closed generic bases and implemented interfaces, generic containing types, arrays, `ValueTuple`s, referenced `Application`, `Contract`, `Domain`, `Hosted`, and `Infra` wrappers, `[ProducesResponseType]` metadata, and write-only properties. Excludes `[FromServices]` and `[FromKeyedServices]` parameters and valid `Dto` mapping constructors. Reports each distinct exposed enum per target so a scoped exception for one enum does not hide another. Bounded to static signatures and metadata. See [DRNARCHITECTURE001](#drnarchitecture001-review-incomplete-public-contract-inspection) for the shared traversal limit. |
| DRNENUM004 | `Enum '{0}' defines zero member '{1}' without [AllowZero]. Start members at a nonzero value or mark the enum with [AllowZero].` | Checks all resolved zero values across Contract and Domain enums, including implicit, computed, aliased, later, `[Flags]`, and `[DomainOnly]` zeros. |
| DRNENUM005 | `Enum '{0}' is marked with [AllowZero] but defines no named member with value 0. Remove [AllowZero] or define a named zero member.` | Rejects `[AllowZero]` when no named member resolves to `0`. |

## Entity identity

Roslyn category: `DRN.Domain`. For examples of entity declarations, partitions, repository type arguments and metadata calls, see the [entity guide](README.md#compile-time-roslyn-analyzers).

| ID | Default | Requirement |
|---|---|---|
| DRNENTITY001 | Error | Declare an entity type attribute on each eligible concrete entity. |
| DRNENTITY002 | Error | Give each entity a unique type value within its application partition. |
| DRNENTITY003 | Error | Apply entity type attributes only to eligible concrete entities. |
| DRNENTITY004 | Warning | Give each entity a unique class name within its partition. |
| DRNENTITY005 | Error | Use a single application partition unless the compilation permits multiple partitions. |
| DRNENTITY006 | Error | Publish a constant partition ID and return it from the application ID getter. |
| DRNENTITY007 | Error | Keep the declared application partition in the range 0 through 127. |
| DRNENTITY008 | Error | Apply a derived entity attribute that forwards one byte-backed enum value unchanged to its base constructor. |
| DRNENTITY009 | Error | Use a supported constant partition value in an entity identity expression. |
| DRNENTITY010 | Error | Use a defined constant entity ID format. |
| DRNENTITY011 | Warning | Preserve inherited entity identity members. |
| DRNENTITY012 | Warning | Declare separate concrete entity types for distinct identities in a generic family. |
| DRNENTITY013 | Error | Use a concrete entity type in metadata operations, explicit aliases and repository bindings. |
| DRNENTITY014 | Error | Initialize entity ID operations before calling them on a fresh entity. |

## Data classification

Roslyn category: `DRN.Classification`. See [classification examples, code fixes and runtime boundaries](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Utils/Logging/Diagnostics/README.md#compile-time-classification).

| ID | Default | Requirement |
|---|---|---|
| DRNCLASSIFICATION001 | Error | Classify matching model properties or declare a reviewed false positive. |
| DRNCLASSIFICATION002 | Error | Apply name exemptions to eligible properties and correct invalid attribute forwarding. |
| DRNCLASSIFICATION003 | Error | Protect classified capture paths or acknowledge an eligible exact-name match. |
| DRNCLASSIFICATION004 | Error | Use a supported classification attribute. |
| DRNCLASSIFICATION005 | Error | Move matching anonymous properties to a named, annotated model. |
| DRNCLASSIFICATION006 | Error | Classify a dictionary key or acknowledge an eligible exact-name match. |
| DRNCLASSIFICATION007 | Error | Supply a readable, valid, unambiguous classification catalog. |
| DRNCLASSIFICATION008 | Error | Remove or redact sensitive logging values. |
| DRNCLASSIFICATION009 | Error | Put the exact name and a nonempty justification in the exemption comment immediately above the logging statement. |
| DRNCLASSIFICATION010 | Warning | Remove or correct an unused name exemption comment. |
| DRNCLASSIFICATION011 | Error | Reduce the captured model or classify sensitive subtrees when model traversal reaches its work limit. |
| DRNCLASSIFICATION012 | Error | Remove or redact the capture, or classify its property or type directly, when interface classification reaches its 256-property limit. |

## Controller authorization

**DRNAUTHORIZATION001** is an Error in `DRN.Security`. Declare a nonblank named policy on the SourceKnown controller or exposed action. The message identifies a missing policy or an anonymous-access declaration that bypasses authorization. See [Source-Known controllers](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Hosting/README.md#source-known-controllers).

## Hosting

Both diagnostics are Errors in the Roslyn category `Hosting`. See the [Hosting guide](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Hosting/README.md#automatic-hosted-accessors).

| ID | Requirement |
|---|---|
| DRNHOSTING001 | Correct the hosted accessor declaration, input or name collision identified by the generator. |
| DRNHOSTING002 | Give every class derived from `DrnProgramBase<TProgram>` a name ending in `Program`. |

## Architecture

### DRNARCHITECTURE001: Review incomplete public contract inspection

Roslyn category: `DRN.Conventions.Configuration`.

> Inspection of public contract member '{0}' reached the analysis limit before verifying that its public model is free of persistence and domain types.

Review the named member's public signature and nested model. A smaller Request or Response model can make the contract fully inspectable. `DRNARCHITECTURE001` is reported once per member when persistence (`DRNARCHITECTURE002`), DTO (`DRNDTO005`), or `[DomainOnly]` enum (`DRNENUM003`) public-shape traversal exceeds 4,096 nodes. A contract's base types, traversed interfaces (including internal interfaces), and the public types they expose share this limit.

### DRNARCHITECTURE002: Keep external contracts free of persistence types

Roslyn category: `DRN.Conventions.Contract`.

> Public contract member '{0}' exposes persistence/domain type '{1}'; expose an explicit Contract Request/Response or value model.

Public Contract and MVC API shapes should expose explicit Contract Request/Response or value models rather than entities, contexts or repository objects. Razor page models are presentation models and are excluded from this API-shape check. Dto Guid/timestamp mapping is valid. A nested array/tuple/generic wrapper containing Order is invalid. An unrelated value class named Entity is not a persistence type.

Public `DbSet<T>` properties expose persistence even when `T` is an ordinary class.

An exact Dto constructor forwarding its source entity is allowed. Private nonserialized framework state is not external API. Approved neutral values and referenced `Application`, `Contract`, `Domain`, `Hosted`, and `Infra` wrapper types remain eligible for public-shape inspection rather than hiding nested entities or persistence types. Each distinct exposed persistence or domain type definition is reported per target so a scoped exception for one type does not hide another. A Contract type deriving from `DrnContext<Self>` reports its persistence bases and interfaces without redundantly reporting itself. Models exceeding the analysis limit report incomplete evidence and require review. Object/dynamic/custom serialization requires application review. Any DTO/API rewrite needs explicit compatibility and field decisions.

### DRNARCHITECTURE003: Remove a forbidden direct reference

Roslyn category: `DRN.Conventions.Architecture`.

> Direct {0} reference from '{1}' to '{2}' violates the declared role matrix; remove it or document the exact exception.

Direct provenance distinguishes declared dependencies from transitive compiler availability. Application to Infra is valid. Domain to Infra is not. All application roles may depend inward on SharedKernel, which cannot depend outward on application layers. Roles come from exported project names or, when absent, actual resolved assembly names. Package IDs do not establish project roles. Exact known framework packages retain their documented restrictions. See the [dependency rules](CONVENTIONS.md#progressive-dependency-rules).

Remove the actual direct edge or justify its exact project/package target. Split roles do not gain a union of privileges. Missing direct-reference provenance remains incomplete evidence even when the resolved assembly has an inferred role. No fix changes package/project references.

### DRNARCHITECTURE004: Place the implementation in its owning layer

Roslyn category: `DRN.Conventions.Architecture`.

> Implementation '{0}' ({1}) belongs to role '{2}'.

Contexts, configurations and repository implementations belong in Infra, entities and repository contracts in Domain, DTOs in Contract, services in Application and transport in Hosted.

SharedKernel may contain shared contracts and abstract entity, DTO and service bases. Concrete application entities and service implementations still belong in their owning layers. SharedKernel is not a persistence or transport layer.

Correct the role/placement or justify an exact exceptional implementation. Utils cannot hide application implementation types. A SourceKnown controller composes `ISourceKnownService<TEntity>` and remains transport even when it also implements a service interface. Semantic lookalikes are excluded. Moves are not automated because assembly discovery and public contracts can change.

### DRNARCHITECTURE005: Remove a forbidden layer dependency

Roslyn category: `DRN.Conventions.Architecture`.

> Type '{0}' in layer '{1}' uses {2} APIs. Remove this dependency.

A Domain class that uses `DbContext` or `ModelBuilder` must remove that persistence dependency. Lightweight EF mapping attributes such as `Owned` remain valid. Repeated uses of the same dependency family appear as evidence on one finding per type. A misplaced DTO can also report DRNARCHITECTURE004. Moving it into Contract resolves placement, while any forbidden persistence dependency still requires a separate fix.

### DRNARCHITECTURE006: Add a required direct reference

Roslyn category: `DRN.Conventions.Architecture`.

> Project '{0}' requires a direct project reference to its '{1}' layer.

Hosted projects require at least one direct Application and one direct Infra project reference. Infra requires at least one direct Domain project reference. Each Domain project requires a direct `ProjectReference` to at least one recognized Contract project. Additional Contract packages and transitive Contract references are allowed. A Domain project with only those references triggers this diagnostic. These requirements apply even before code uses the dependency. Naming prefixes do not constrain references. Every direct reference must still obey DRNARCHITECTURE003's allowed direction.

Add the missing direct project reference or correct a misidentified project name. See the [dependency guidance](CONVENTIONS.md#progressive-dependency-rules).

Intentional project exceptions use `SymbolTarget="<AssemblyName>:Application"`, `<AssemblyName>:Infra`, `<AssemblyName>:Domain`, or `<AssemblyName>:Contract`. The analyzer defers the warning when the inventory is incomplete or invalid, including when it cannot match a declared direct project reference to a compilation assembly.

### DRNARCHITECTURE007: Keep domain services pure

Roslyn category: `DRN.Conventions.Architecture`.

> Domain service '{0}' uses {1}. Move the operation to an Application service and pass domain values to the rule.

Keep repositories out of constructors, properties, method parameters and business-rule bodies. Load the inputs in Application and pass entities or value objects to the domain service. Roslyn can identify bound dependencies and known I/O APIs. A design review determines whether the service represents a business concept.

### DRNARCHITECTURE008: Identify concrete domain services

Roslyn category: `DRN.Conventions.Architecture`.

> Domain service '{0}' must implement IDomainService directly or through its service contract.

Implement `DRN.Framework.SharedKernel.Domain.IDomainService` on a concrete Domain service or its business interface.

## Ownership

### DRNOWNERSHIP001: Declare business subdomain ownership

Roslyn category: `DRN.Conventions.Ownership`.

> '{0}' needs an unambiguous subdomain in its namespace and logical folder.

Concrete Domain entities, including authentication users, and relevant bound repositories/application services need ownership. `Shop.Domain.Sales.Order` has Sales ownership. `Shop.Domain.Order` does not. Ordinary unbound helpers are excluded. Application orchestration can remain independent of `ISourceKnownService<T>`.

Use a subdomain folder and matching namespace in the declaring project. Identity is a valid technical owner. Referenced types use the layout and namespace of their declaring assembly. Review CLR compatibility before moving public types.

### DRNOWNERSHIP002: Justify cross-subdomain entity use

Roslyn category: `DRN.Conventions.Ownership`.

> '{0}' in subdomain '{1}' references entity '{2}' from '{3}'. Use the entity's identifier or a contract from '{3}'.

Same-owner entity use across CQRS contexts is valid. Sales consuming an Inventory entity without a justified exception is reported. Strings, comments, using directives and unrelated same-named classes do not establish use. Bound signatures, inherited generic shapes and generated uses count when a handwritten declaration or exact input supplies an actionable location.

Consumers are scoped to Domain types, entities, persistence contexts/configurations, repository/service bindings, DI-registered Application/Infra services and SourceKnown controllers, including nested helpers. Page models, ordinary MVC controllers and unclassified navigation/utility types do not acquire subdomain ownership from namespaces. Page models may use domain entities. API contract exposure, project dependencies and implementation-role checks are separate rules.

Declaring assembly and symbol preserve ownership identity. Infra, Application and Hosted can use a referenced Domain entity in the same subdomain across naming prefixes. A Domain assembly using another Domain assembly's entity does not become the same owner merely because both subdomains share a name.

Use the owning contract/identifier, correct genuinely misplaced code/ownership, or justify the smallest exact reuse. Standard symbol suppressions cover that symbol. Pair-specific project exceptions additionally identify Entity/Context. Membership or ownership declarations alone never suppress cross-owner use. Fully generated consumers without a user anchor remain unreported. There is no automatic suppression-reason fix.

### DRNOWNERSHIP003: Establish the infrastructure's Domain subdomain

Roslyn category: `DRN.Conventions.Architecture`.

> Infrastructure '{0}' requires populated Domain subdomain '{1}'.

Every Infra project needs at least one populated subdomain namespace across its directly referenced Domain projects. Concrete Infra contexts and repositories must match a directly referenced Domain owner. Matching compares `(Domain, Subdomain)` pairs when either side uses `Folders` layout, a named project module, or an explicit domain declaration, requires matching modules when both projects declare one, and matches unmodular, unannotated `Project`-layout owners by subdomain only. A type in `Shop.Domain.Sales` (Project layout) or `Platform.Domain.QA.Common` (Folders layout) establishes its owner in its declaring assembly. Same-named subdomains in different assemblies or different domains remain distinct owners. An empty directory or namespace with no types does not establish a subdomain. The message uses `<any>` when no populated Domain subdomain is available.

Place real Domain types under the owning subdomain or correct misplaced Infra ownership. Intentional project exceptions use `SymbolTarget="<AssemblyName>:Domain"` (or the reported symbol's documentation comment ID). Do not add placeholder types or empty folders merely to silence the diagnostic. Missing required references are reported first, and incomplete reference evidence does not prove a missing subdomain. No automatic namespace move or project-reference fix is offered.

### DRNOWNERSHIP004: Establish at least one Domain subdomain

Roslyn category: `DRN.Conventions.Ownership`.

> Domain project '{0}' requires at least one populated subdomain folder.

Every project carrying the Domain role (standalone Domain projects and split-role projects with a `Domain` role override) must contain at least one compiled non-generated type inside a valid subdomain folder (`<Subdomain>/<Folder>/` in Project layout or `<Domain>/<Subdomain>/<Folder>/` in Folders layout). Root zero-type files (such as `Usings.cs`) and root identity declarations (`EntityTypeAttribute<TApp>`, `IAppId`, `[DomainOnly]` `byte` enums) do not populate a subdomain on their own. Intentional project exceptions use `SymbolTarget="<AssemblyName>:Domain"`.

## Structure

### DRNSTRUCTURE001: Align namespace and logical placement

Roslyn category: `DRN.Conventions.Structure`.

> '{0}' belongs in '{1}' with namespace '{2}'; current logical placement conflicts.

Relevant handwritten declarations should agree with their role, owner and Compile/Link logical home. `Sales/Order.cs` in `Shop.Domain.Sales` is valid. A partial declaration in `Other/Order.More.cs` conflicts and is attached as additional evidence. Unclassified helpers are excluded. Ordinal case matters, while separator styles normalize.

For SourceKnown controllers and application services, check the owner immediately below `Controllers` or `Services`. Further folders are optional and each must match its namespace segment. For example, a QA controller in `Controllers/QA/Moderation/` uses the namespace `Shop.Hosted.Controllers.QA.Moderation`.

Correct the reviewed namespace/path or use an exact justified placement exception. Split-role prefixes and Link paths are supported. Missing logical paths do not become physical-path guesses. No automatic move is offered because persisted context names, shared configuration discovery and routes can be affected.

### DRNSTRUCTURE002: Context name must have a nonempty Context stem

Roslyn category: `DRN.Conventions.Context`.

> Context '{0}' must have a nonempty name ending in 'Context'.

Concrete usable Infra contexts need a nonempty stem. Both `DbContext` subclasses and `IDrnContext` implementations are recognized. `SalesContext`, `SalesDbContext`, `BillingSalesContext` and `BillingSalesDbContext` (the domain-prefixed forms in Folders layout) are valid. `Store` and `Context` violate the suffix rule. An unrelated lookalike class is excluded, as are abstract/open intermediates.

Use an exact legacy exception when operational identity prevents renaming. No rename fix is provided. Review connection keys, schema and migration identity before changing a persisted context.

### DRNSTRUCTURE003: Declare conventional context destinations

Roslyn category: `DRN.Conventions.Structure`.

> Context '{0}' has no valid {1} destination. {2}

For a context in `Sample.Infra.Databases.Sales`, the inferred directories are `Databases/Sales/Repositories` and `Databases/Sales/Migrations`. All handwritten context partials must agree on the logical home. The checks use Compile/Link paths and respect split-role path prefixes.

Repository inference applies to contexts exposing aggregate DbSets, including inherited sets. Migration inference applies when associated migration/snapshot artifacts exist. Explicit repository and migration destinations are validated even without artifacts. A context without an inferred owner may omit these destinations unless it declares a separate migrations assembly. Each explicit destination on such a context needs a valid project-relative path and a `Reason`.

Alternate, conflicting or unavailable logical homes require an explicit destination. Alternate destinations require a `Reason`. A separate migrations assembly requires explicit migration destination metadata. For example, set `Migrations="Databases/Sales/Migrations"` on its `DrnConventionContext` item, or supply a project-relative path and a `Reason` for an alternate or unowned destination. Explicit overrides do not waive folder, ownership or migration-association checks. No analyzer action generates migrations or changes a database.

### DRNSTRUCTURE004: Use the semantic role suffix

Roslyn category: `DRN.Conventions.Structure`.

> Rename '{0}' to end with '{1}' and include a name before the suffix.

Concrete aggregates end in Entity. Repository contracts and implementations end in Repository. SourceKnown services, entity-bound application services/contracts and eligible attribute-registered application services end in Service. MVC controllers end in Controller. IEntityTypeConfiguration implementations end in Config. The interface prefix I alone is not a name stem. Abstract classes, open generic helpers, Razor PageModels and unrelated lookalikes are excluded. Context names retain DRNSTRUCTURE002.

### DRNSTRUCTURE005: Place Domain entities directly under their owner

Roslyn category: `DRN.Conventions.Structure`.

> Place entity '{0}' in '{1}' and use the corresponding namespace '{2}'.

Place each top-level, concrete SourceKnown entity in its stem folder immediately below its owning subdomain. For example, use `QA/Order/OrderEntity.cs` and `<DomainRoot>.QA.Order`. An extra folder such as `QA/Archive/Order/` violates this rule. For child entities without an `Entity` suffix, use the complete type name as the stem. Every handwritten partial declaration uses the same logical directory, including linked files. Missing logical paths produce DRNCONVENTIONINPUT001.

### DRNSTRUCTURE006: Keep database artifacts under their owner

Roslyn category: `DRN.Conventions.Structure`.

> Place '{0}' in '{1}' and use the corresponding namespace '{2}'.

Place the context and its custom options directly in `Databases/<owner>/`. Under that owner, use three flat directories. Put each EF configuration in `Configurations/`, each repository implementation in `Repositories/`, and each associated migration, designer and snapshot in `Migrations/`. For example, `Databases/QA/Configurations/OrderConfig.cs` belongs in `Sample.Infra.Databases.QA.Configurations`. An extra `Order/` segment in either the logical path or the namespace violates this rule. Domain repository interfaces live alongside their aggregates. DRNPERSISTENCE006 checks the context and migration destination.

Roslyn identifies configurations by `IEntityTypeConfiguration<T>`. It recognizes repository implementations through `ISourceKnownRepository<T>` or a Domain or SharedKernel interface whose name ends in `Repository`. These checks cover concrete, closed classes and structs.

### DRNSTRUCTURE007: Name options for their context

Roslyn category: `DRN.Conventions.Context`.

> Rename options '{0}' to start with '{1}' and end with 'Options'. An 'Attribute' suffix may follow. Recommended name: '{1}NpgsqlDbContextOptionsAttribute'.

Custom NpgsqlDbContextOptionsAttribute descendants, including performance options, use the applied DRN context's exact name as their prefix. QAContextOptions and QAContextNpgsqlDbContextOptionsAttribute are valid for QAContext. Inherited custom attributes are checked against the receiving context too. Framework-provided shared defaults are exempt. Unapplied classes and arbitrary same-named options are not guessed to belong to a context. This rule does not require an Options folder or rename runtime settings automatically.

Prefer `QAContextNpgsqlDbContextOptionsAttribute`, applied as `[QAContextNpgsqlDbContextOptions]`. The `NpgsqlDbContext` portion is recommended, not mandatory.

### DRNSTRUCTURE008: Keep Domain grouping folders folders-only

Roslyn category: `DRN.Conventions.Structure`.

> '{0}' violates Domain folder rules: {1}.

Enforces the folders-only Domain grouping, project-root, and subdomain `_Shared` value-object rules in [ownership and persistence](CONVENTIONS.md#ownership-and-persistence). Placement is verified through logical `Compile`/`Link` paths across handwritten files and partial declarations, including split-role projects with a `Domain` `LogicalPathPrefix`. `_Shared` matching is case-insensitive and allows only canonical `_Shared` at the single subdomain level. Generated files are ignored. Intentional exceptions use the type's documentation comment ID, or the file's logical path (`SymbolTarget="<LogicalPath>"`) for zero-type files.

### DRNSTRUCTURE009: Use the canonical subdomain name

Roslyn category: `DRN.Conventions.Structure`.

> Type '{0}' uses a noncanonical subdomain. Its {1}.

Declare each alias in the application's shared `Directory.Build.props`. Use one case-sensitive C# identifier for the alias and one for its canonical subdomain.

```xml
<ItemGroup>
  <DrnSubdomainAlias Include="Dispatch" Subdomain="Shipments" />
</ItemGroup>
```

Several aliases can point directly to `Shipments`. `DRNCONVENTIONINPUT001` flags invalid identifiers, self-aliases, and any mapping whose target is itself a declared alias, including cycles. IDE generation requires every alias in the supplied inputs to point directly to a canonical subdomain. Repeating an identical mapping is valid. Giving the same alias two different targets reports `DRNCONVENTIONINPUT001` and rejects the entire input file.

Each handwritten declaration using an alias receives a warning at its type name. An unrecognized `DrnDomainLayout` reports `DRNCONVENTIONINPUT001` and defers alias placement checks until the layout is valid. The same mapping applies to these folder and namespace positions in each layer.

| Layer | Subdomain position in project layout | Valid example |
|---|---|---|
| Contract | `<subdomain>/` | `Shipments/Shipment/ShipmentDto.cs` |
| Domain | `<subdomain>/` | `Shipments/Dispatch/DispatchEntity.cs` |
| Application | `Services/<subdomain>/` | `Services/Shipments/BookingService.cs` |
| Infra | `Databases/<subdomain>/` | `Databases/Shipments/Repositories/ParcelRepository.cs` |
| Hosted | `Controllers/<subdomain>/` | `Controllers/Shipments/ParcelController.cs` |

In `Folders` layout, the domain immediately precedes the subdomain. For example, `Services/Freight/Dispatch/` reports the alias and `Services/Dispatch/Shipments/` is valid. Entity folders, type names, URL templates and Razor Pages route folders such as `Pages/Dispatch/` retain their own naming conventions. DRNDTO002 and DRNDTO004 continue to govern DTO and related message placement.

Folder and namespace are checked independently against their role prefixes, including split-role mappings. The folder comes from the logical `Compile` path relative to `MSBuildProjectDirectory`, including any explicit `Link`. A missing logical path still allows a namespace warning. A declaration using an alias in both places gets one warning identifying both.

SharedKernel supplies the analyzer to direct and transitive NuGet consumers through its `buildTransitive` targets. Source consumers use the shared `Directory.Build.targets` import for direct and transitive project references. External source checkouts need that import at their own common build root.

The default severity is Warning. In warnings-as-errors projects, append `DRNSTRUCTURE009` to `WarningsNotAsErrors` during migration, then remove that ID to enforce the rule. Projects with other warning policies can set `dotnet_diagnostic.DRNSTRUCTURE009.severity = error` under `[*.cs]` in their `.editorconfig`.

## EF Core persistence

### DRNPERSISTENCE001: Provide supported context construction

Roslyn category: `DRN.Conventions.Context`.

> Context '{0}' needs the options constructor required by its declared registration/design-time path.

DRN context bases require a public options-only `DbContextOptions<ActualContext>` constructor for their design-time factory. A public forwarding constructor is valid. A conventional context with only a parameterless constructor is not. For contexts without a DRN base, observed `AddDbContext` and `AddDbContextWithConventions` registrations accept public constructors taking `DbContextOptions<ActualContext>` or non-generic `DbContextOptions`, with optional additional injected dependencies. This does not establish that those dependencies are registered. Unselected custom construction paths are not guessed, and equivalent generic/new() compiler failures are not duplicated.

A reasoned exact Factory declaration can identify an alternate path, with runtime validation still required. The code fix adds only a known forwarding constructor. Primary constructors, conflicting overloads, nontrivial initialization or generated/linked/unedited partial ambiguity prevent the offer. Preview it before applying. It changes no settings, context identity or migrations.

### DRNPERSISTENCE002: Establish effective Npgsql convention

Roslyn category: `DRN.Conventions.Context`.

> Context '{0}' has no established Npgsql setup on its declared DRN configuration path; provide or declare the supported setup.

The bounded check recognizes a selected direct DRN options constructor that discards supplied options for null or fresh providerless options. Forwarding the configured options is valid. An empty local options callback does not prove provider absence. Arbitrary factories, helpers and custom OnConfiguring paths remain unknown.

Preserve the selected provider path. A reasoned custom Factory declaration identifies an alternative construction path whose behavior still needs validation. A Provider declaration records intent but does not waive proven discarded options. Do not add an empty customization attribute or invent connection strings to silence this rule. No automatic provider/settings fix is offered.

### DRNPERSISTENCE003: Preserve required base model configuration

Roslyn category: `DRN.Conventions.Context`.

> Override '{0}' has a proven path that omits the required base model configuration.

A real override must preserve required DRN/Identity setup. `base.OnModelCreating(model)` is valid. An empty override provably omits it. A hidden same-name method does not replace the EF virtual path. Supported straight-line forwarding helpers count, while arbitrary control flow/helpers remain unknown.

Restore required base setup or justify an exact intentional replacement with model evidence. No automatic base-call insertion is offered because order and replacement semantics matter. Quiet analysis is not a model-equivalence claim.

### DRNPERSISTENCE004: Make persistence assignment consistent

Roslyn category: `DRN.Conventions.Persistence`.

> Assignment of '{0}' to context '{1}' conflicts with '{2}'; resolve or declare the intended relationship.

Explicit `[SourceKnownPersistence(typeof(T))]` inclusion and `Inclusion = SourceKnownPersistenceInclusion.Exclude` declarations for the same entity/context pair conflict. One inclusion is valid, and the same owner can include an entity in multiple read/write contexts. Missing DbSets, navigation-only entities and unrelated aggregates do not establish exclusion. A same-named nonentity is not assigned automatically.

Resolve contradictory `[SourceKnownPersistence]` declarations or document the exact intended relationship. Membership metadata describes convention evidence and does not modify EF. Cross-owner use still needs its separate DRNOWNERSHIP002 exception. No fix selects membership or storage topology.

### DRNPERSISTENCE005: Make declared configuration discoverable

Roslyn category: `DRN.Conventions.Persistence`.

> Configuration '{0}' for '{1}' is not discoverable by context '{2}'; use its configuration namespace/assembly or an explicit supported application path.

Present/intended `IEntityTypeConfiguration<T>` mappings must be discoverable through supported evidence. The normal DRN scan includes exact/child context namespaces in its assembly. A sibling configuration associated with that context is invalid under a proven default scan. Explicit application and composed mappings can be valid. Unrelated Configure-named classes are excluded.

For a class implementing multiple `IEntityTypeConfiguration<T>` bindings, `ApplyConfiguration<TEntity>` applies only the selected entity's mapping. Other bindings still require supported discovery or application unless their entities are ignored or excluded with `[SourceKnownPersistence(typeof(TEntity), Inclusion = SourceKnownPersistenceInclusion.Exclude)]`.

An override that forwards the unchanged model builder to the framework base retains that default scan evidence, including an expression-bodied override. A straight-line override can begin with that single base call and then call `ApplyConfiguration<TEntity>(configuration)`, `Ignore<TEntity>()` or `Entity<TEntity>()` directly on the same builder. Unknown helper calls, callbacks and conditional setup do not establish the default scan.

Composed mappings support same-type, nonvirtual, nongeneric helper calls that forward the builder unchanged, including explicitly invoked local functions. Uninvoked helpers and deferred lambdas do not establish application.

Attribute-only mapping is valid with no configuration warning. Correct actual discovery, select an explicit supported association or justify an exact exceptional relationship. Unknown custom discovery is not declared broken. Never move shared mapping automatically. The separate Add entity configuration action preserves annotations and adds no invented relationships.

### DRNPERSISTENCE006: Align migrations and snapshot context identity

Roslyn category: `DRN.Conventions.Migrations`.

> Migration artifact '{0}' identifies context '{1}' inconsistently with declared destination '{2}'.

Known migrations and snapshots must match their declared context, assembly, directory and namespace. Each partial, including the generated designer, belongs directly in the declared directory. Unrelated classes with migration-like names are excluded.

Declare an intentional separate migration assembly/output path and review its compatibility. Do not rewrite historical migrations or snapshots to hide discrepancies. Compiler checks do not establish schema equivalence. EF-generated reconciliation and database actions retain separate execution/review gates.

### DRNPERSISTENCE007: Implement the application persistence context contract

Roslyn category: `DRN.Conventions.Context`.

> Application context '{0}' must implement IDrnContext or declare a narrow, justified exception.

Concrete application-owned EF DbContext subclasses must implement `IDrnContext` when conventions are enabled. An inherited implementation satisfies this policy. `DrnContext` inheritance is optional. Abstract bases are not reported, but their concrete descendants are checked. Concrete generic declarations are checked even though construction diagnostics require closed types. Referenced external context declarations are not application-owned source.

Implement the interface or use an exact reasoned suppression for an intentionally specialized or external integration context. The exception must explain why DRN persistence is intentionally unnecessary. A Factory or Provider reason does not waive this separate policy. Interface implementation alone does not certify provider setup, model configuration, ID validation, authorization or other DRN runtime safeguards. Context placement, public exposure and construction checks remain independent. No automatic inheritance or suppression fix is offered.

### DRNPERSISTENCE008: Expose aggregate roots through DbSet properties

Roslyn category: `DRN.Conventions.Persistence`.

> DbSet property '{0}' on context '{1}' exposes '{2}', which must derive from AggregateRoot.

Instance `DbSet<TEntity>` properties on `DrnContext<TContext>` descendants must expose framework `AggregateRoot` descendants. This includes inherited properties and closed generic substitutions. Child entities, ordinary classes and keyless rows do not qualify merely because EF can map them. Keep child entities behind their aggregate instead of exposing a context set, or document a narrow intentional exception. To declare convention-analysis and scaffolding membership for a same-subdomain child entity without adding a `DbSet<T>`, apply `[SourceKnownPersistence(typeof(ChildEntity))]` on the context.

The rule checks resolved framework symbols, including derived DbSet types. Static properties, unrelated lookalikes, plain DbContext and DrnContextIdentity are excluded. Open or erroneous entity types are deferred until resolved. Navigation-only entities and calls to Set/GetEntities are not DbSet property declarations. The rule changes neither EF mapping nor runtime generic constraints.

### DRNPERSISTENCE009: Declare context options on the context

Roslyn category: `DRN.Conventions.Context`.

> Context '{0}' must directly declare a custom attribute derived from NpgsqlDbContextOptionsAttribute. Recommended name: '{0}NpgsqlDbContextOptionsAttribute'.

Each concrete, closed `DrnContext` or `DrnContextIdentity` descendant must directly apply a custom attribute derived from `NpgsqlDbContextOptionsAttribute`. An attribute on another partial declaration counts. Inherited custom options and framework defaults do not satisfy the direct declaration requirement. Unrelated same-named attributes do not count. DRNSTRUCTURE007 independently checks the names of applied custom options.

Abstract bases, open generic contexts, plain EF contexts and unrelated classes are excluded. This rule requires a declaration, not a particular configuration override or runtime setting. Use the normal exact, justified exception channels for intentional departures.

## Repositories

### DRNREPOSITORY001: Align repository aggregate and context

Roslyn category: `DRN.Conventions.Repository`.

> Repository '{0}' binds aggregate '{1}' inconsistently with contract or context '{2}'.

Closed semantic repository bindings must agree with established persistence evidence. A repository for included Order is valid. Binding Order to a context that provably ignores it or excludes it with `[SourceKnownPersistence(typeof(Order), Inclusion = SourceKnownPersistenceInclusion.Exclude)]` is invalid. A class named OrderRepository without the contract is excluded. Missing DbSets alone do not prove incompatibility.

Correct the actual binding or use an exact justified adapter/storage exception. Multiple aggregate interfaces are allowed when their bindings are valid. Unknown custom adapters are not assigned a guessed context. C# constraint and concrete-entity validity remain independent. No automatic aggregate/context substitution is offered.

### DRNREPOSITORY002: Align SourceKnown service binding

Roslyn category: `DRN.Conventions.Application`.

> Service '{0}' has inconsistent aggregate/repository binding '{1}'.

Supported `ISourceKnownService<T>` implementations must expose a repository for the same aggregate. Order service returning the Order repository is valid. A provably incompatible bound repository is invalid. Ordinary orchestration across aggregates without that contract remains valid, as do Hosted SourceKnown controllers in their transport role.

Correct the real member/constructor binding or justify an exact adapter contract. Properly typed explicit multi-interface implementations are supported. Arbitrary factories and method bodies remain unknown. No empty service or mandatory framework base is introduced.

### DRNREPOSITORY003: Declare the aggregate repository interface

Roslyn category: `DRN.Conventions.Repository`.

> Aggregate '{0}' has no matching repository interface in Domain subdomain '{1}'. Declare or move an interface extending ISourceKnownRepository<{0}> into the same namespace and folder as '{0}'.

Each concrete, closed Domain aggregate needs a dedicated interface derived directly or indirectly from ISourceKnownRepository of that exact aggregate, in its own assembly, namespace and logical folder. An interface for another aggregate, namespace or folder does not satisfy the rule. Every handwritten partial declaration must share the folder. Compile/Link paths determine logical placement. Missing or invalid paths are handled by ownership input diagnostics without guessing physical paths. Referenced assemblies expose namespace identity, so producer folder validation occurs in the Domain compilation. Abstract/open generic aggregates are excluded. An unresolved owner receives separate placement feedback. It still requires a matching repository contract.

### DRNREPOSITORY004: Implement the aggregate repository in infrastructure

Roslyn category: `DRN.Conventions.Repository`.

> Aggregate '{0}' has no matching repository in Infra subdomain '{1}'. Add a concrete SourceKnownRepository implementation of its Domain repository interface.

Checks only aggregates assigned to this Infra project's concrete contexts through DbSets, `[SourceKnownPersistence(typeof(T))]` inclusion, or supported configuration evidence. Requires a concrete, closed SourceKnownRepository descendant implementing the exact Domain interface in the aggregate's subdomain. An unrelated same-named class, an abstract repository, or an implementation of only the framework interface is insufficient. One implementation can satisfy multiple contexts in that Infra. Entities excluded with `[SourceKnownPersistence(..., Inclusion = SourceKnownPersistenceInclusion.Exclude)]`, ignored in `OnModelCreating`, or unassigned do not create an obligation. Reports at a context with the exact Entity property (and optional `Context` qualifier) for narrow exceptions. This is bounded source evidence, not execution of arbitrary model-building code.

## Dependency injection

### DRNDEPENDENCYINJECTION001: Establish effective service/repository registration

Roslyn category: `DRN.Conventions.Registration`.

> '{0}' has no effective registration for declared service '{1}' on the supported composition path.

Explicit registration demands must match their implementation, service and key on a supported observed path. Coverage also includes eligible ordinary services and repositories without explicit demands. The [service eligibility boundary](CONVENTIONS.md#service-registration-evidence) covers paired behavioral interfaces and unambiguous required constructor dependencies. Inherited `[Scoped<IOrderService>]` and a matching supported direct registration are valid. An eligible service in a proven attribute scan without an effective binding is invalid. A user-defined Scoped lookalike does not count.

Ordinary Application orchestration and repositories need no SourceKnown base. Data-only interfaces and arbitrary helpers do not establish service intent. Missing local attributes alone do not establish missing registration. Unknown custom modules/helpers defer absence claims. Exact demands distinguish unkeyed and keyed registrations, including empty-string keys. An exact reasoned custom registration or suppression remains a runtime verification obligation. Use the application's established composition path rather than duplicating attributed registration. No fix guesses lifetime, interface or key.

### DRNDEPENDENCYINJECTION002: Declare a DI lifetime for paired implementations

Roslyn category: `DRN.Conventions.Registration`.

> '{0}' must register '{1}' through a matching LifetimeAttribute. Choose [Scoped<{1}>], [Transient<{1}>], or [Singleton<{1}>] for its intended lifetime.

DRNDEPENDENCYINJECTION002 takes precedence over DRNDEPENDENCYINJECTION001 for the same implementation/interface binding failure. Other service demands and key mismatches remain eligible for DRNDEPENDENCYINJECTION001. A missing attribute scan is not diagnosed by either rule.

Concrete, closed Application/Infra service implementations of an exact `I{Name}` interface require one lifetime attribute bound to that exact interface, including its generic arguments. Generic lifetime derivatives establish the binding through their service type argument. Custom nongeneric derivatives also count when source-visible explicit constructor chains forward a statically known type to LifetimeAttribute's serviceType parameter. Supported evidence includes typeof expressions, type-valued attribute arguments, parameter forwarding, named arguments, primary constructors and explicit base/this initializers. Arbitrary expressions and unavailable constructor bodies remain unproven. A nongeneric attribute name alone does not establish a binding. Direct lifetime attributes take precedence over inherited ones, matching runtime scanning. Multiple selected lifetime attributes, self-registration and other interface bindings do not satisfy the rule. Partial declarations are checked once. Choose a lifetime appropriate to the implementation's dependencies. The examples are alternatives, not interchangeable recommendations.

The paired interface can come from a recognized DDD layer. The analyzer also pairs a class named `HostedService` with `Microsoft.Extensions.Hosting.IHostedService`. Other external interfaces, including `System.IDisposable`, are outside this naming convention. Project-reference rules still apply. `[HostedService]` registers eligible implementations under the unkeyed hosting contract. A keyed consumer requires a matching keyed registration.

This binding rule applies without an observed attribute scan. Manual registrations and unknown custom composition do not waive it. Keyed matching bindings count. DRNDEPENDENCYINJECTION001 independently checks required keys and supported registration paths. DRNDEPENDENCYINJECTION002 does not certify runtime registration or lifetime safety. Abstract/open generic classes, entities, neutral values, DTOs, contexts, EF configurations, bound options and transport types such as Razor page models and controllers are excluded. Use an exact, justified convention exception for intentional departures.

### DRNDEPENDENCYINJECTION003: Declare a project module with an attribute scan

Roslyn category: `DRN.Conventions.Registration`.

> Project '{0}' needs a public static *Module class with a public static method accepting and returning IServiceCollection. Call services.AddServicesWithAttributes() on that parameter to scan this project's assembly.

Hosted, Application, Infra and Utils projects need a public, top-level, nongeneric static class whose name ends in `Module`. It must expose a public static nongeneric method accepting and returning `IServiceCollection`, with a direct `services.AddServicesWithAttributes()` call on its service-collection parameter. A static call to the same DRN API also counts. An explicit `typeof(LocalType).Assembly` argument is supported when the type belongs to this assembly.

Calls scanning another assembly, lookalike APIs, calls on unrelated collections and calls inside lambdas or local functions do not satisfy the rule. Framework/test projects remain excluded by project-role discovery. Domain, Contract and SharedKernel roles do not require DI modules. The diagnostic reports with `Location.None` and accepts project-level exceptions using `SymbolTarget="<AssemblyName>:Module"` (for example, `Shop.Application:Module`). This is a structural check. It does not prove host invocation, reachability or execution on every path.

```csharp
public static class ApplicationModule
{
    public static IServiceCollection AddApplicationServices(this IServiceCollection services)
    {
        services.AddServicesWithAttributes();
        return services;
    }
}
```

### DRNDEPENDENCYINJECTION004: Register domain and SourceKnown services as transient

Roslyn category: `DRN.Conventions.Registration`.

> Service '{0}' requires a transient registration. Use a matching transient lifetime for this service.

Register each domain service and SourceKnown service as transient. For example, use `[Transient<IOrderService>]` for a repository-backed application service. The repository can stay scoped. Roslyn checks supported keyed and ordinary registrations. Domain projects that do not reference `DRN.Framework.Utils` defer attribute checks to the composition project's registrations. When a compiled custom attribute hides the selected lifetime, DRN validates its value during attribute-based registration. Runtime resolution through a custom DI container needs separate verification.

A controller implementing a SourceKnown service contract can use normal MVC activation. If it has a lifetime attribute, use a transient binding to the controller itself, an implemented interface, or an assignable base class other than `object`. A user-defined conversion cannot supply a DI binding.

## Convention inputs

### DRNCONVENTIONINPUT001: Invalid or incomplete convention input

Roslyn category: `DRN.Conventions.Configuration`.

> Convention input '{0}' is {1}. {2}.

Align the context name, namespace and folder using a `Context` or `DbContext` suffix. For example, use `DataProtectionContext` or `DataProtectionDbContext` in `Databases/DataProtection/`, or `BillingSalesContext` or `BillingSalesDbContext` in `Databases/Billing/Sales/` under Folders layout.

For a `DrnSubdomainAlias` error, check both identifiers and map each alias directly to its canonical subdomain. See the [alias declaration rules](#drnstructure009-use-the-canonical-subdomain-name).

Use `<organization alias>.<layer>[.<module>]` and set `RootNamespace` to the exact project name. For example, `DRN.Nexus.Infra` and `Acme.Infra.Orders` may coexist. A layer needs a preceding alias and allows one optional module. Multiple recognized layers and mismatched root namespaces are invalid. Projects such as `Acme.Telemetry` have no recognized layer and skip this convention. The analyzer also reports conflicting classifications, invalid layout metadata or context names, overlapping role mappings, invalid logical paths and missing reference evidence. See [project identity by convention](CONVENTIONS.md#project-identity-by-convention).

Use an unambiguous conventional project name or correct the reported compiler input. Custom activation/root/role properties do not establish identity. Unknown dependent facts remain unavailable. Input locations identify the declaration, while messages omit physical source paths. No automatic input fix is offered.

## Convention exceptions

### DRNCONVENTIONEXCEPTION001: Make observable exceptions narrow and reasoned

Roslyn category: `DRN.Conventions.Exceptions`.

> Exception for '{0}' is {1}; provide an exact target, meaningful reason and required ownership metadata.

A project exception needs an exact target, meaningful reason, owner and future review date. Standard symbol SuppressMessage declarations need an exact diagnostic and justification but do not require project owner/date fields. Wildcards, namespace-wide assembly or module suppressions, blank reasons, due project review dates and changed fingerprints are invalid. Unrelated diagnostic suppressions are left alone. Named paired pragmas need a concrete adjacent reason and a narrow region.

For an ordinary C# property named `Item`, place `[SuppressMessage]` directly on the property or use a `DrnConventionException` with its exact property ID. Roslyn interprets `Item` as an indexer name when resolving an assembly or module suppression by documentation ID.

Correct or remove the exception. Never fabricate a justification. Optional fingerprints bind reviewed declaration text and logical paths, so moves/edits need review. CI/editorconfig/command-line disabling cannot be universally audited. This rule is not a tamper-proof security boundary, and suppressing it does not make an invalid exception valid.
