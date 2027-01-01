---
name: drn-testing
description: "Choose DRN test types under Duran's Testing Technique (DTT), data attributes, contexts, fixtures, and MTP entry points."
last-updated: 2027-01-01
difficulty: intermediate
---

# DRN.Framework.Testing

Duran's Testing Technique (DTT) favors honest feedback with the least necessary test machinery. Use the installed `DRN.Framework.Testing` package README for provider APIs and project setup. [Locate the package](../overview-drn-framework/SKILL.md#documentation-and-source-references)

## DTT Principles And Test Selection

| Principle | Practice |
|---|---|
| Security first | Never leak secrets in fixtures, logs, snapshots, or generated data |
| Correctness over speed | Prefer real dependencies when mocks would hide behavior |
| Clarity over cleverness | One readable flow beats many tiny duplicate tests |
| Simplicity | Use `[Fact]` when no data, generation, or context is needed |
| Performance with proof | Benchmark only when a performance question is explicit |

| Change | Default test type | Why |
|---|---|---|
| Pure utility, domain invariant, deterministic logic | Unit | Use `[DataInlineUnit]` when data or generation helps |
| Attribute DI registration or isolated service wiring | Unit | `DrnTestContextUnit` validates wiring without Docker |
| Roslyn analyzer or generator rule | Analyzer (when present) | Dedicated compiler regression tests |
| Repository, EF mapping, query, transaction, concurrency | Integration DB | Real PostgreSQL is the useful signal |
| Controller, endpoint, auth, middleware, serialization | API integration | Full pipeline via `ApplicationContext` |
| [Razor Pages](../test-integration/SKILL.md#server-rendered-pages) | xUnit integration | Use `ApplicationContext` and `RazorPageForm` for form selection, antiforgery and POSTs |
| External HTTP client behavior | Integration/API | Use `FlurlHttpTest` against outbound URL patterns |
| Throughput, allocation, latency, load | Performance | BenchmarkDotNet or K6 only with explicit request |

## DTT Attribute And Context Matrix

| Data source | Unit | Integration |
|---|---|---|
| Inline rows or generated parameters | `[DataInlineUnit]` | `[DataInline]` |
| Static member | `[DataMemberUnit]` | `[DataMember]` |
| Custom attribute class | `DataSelfUnitAttribute` | `DataSelfAttribute` |

- Use `[Theory]` with these attributes, and `[Fact]` when no data, generation, or context is needed.
- Request a context only for services, settings, files, service validation, containers, or app startup. Put the optional context first, followed by attribute data. AutoFixture and NSubstitute fill missing parameters.
- Unit projects use `DrnTestContextUnit`. Full `DrnTestContext` belongs in integration projects and adds real dependencies and application hosting.
- For Identity unit tests, check the installed Testing README for `IdentityManagerSubstitutes` before rebuilding manager constructors. Configure authentication outcomes in the test. Keep application policy and framework-specific store behavior in their owning suites.
- Use `IdentityTicket.CookieHeader` for client-side tickets. Match the request scheme and path base. Use `SignInAsync` with a session store. Keep raw tickets for tests of missing session metadata.
- Use `IdentityMailWorker.StopAndDrainAsync` only after the last mail request. It closes admission permanently. Verify delivery separately and wait for timed-out senders before checking final counts.
- For one null inline value, use an explicit cast such as `[DataInlineUnit((string?)null)]`. Bare `null` can bind to the entire `params` array.
- Auto-mocked interface or abstract parameters can replace matching `ServiceCollection` registrations. Use substitutes for dependencies, never for concrete methods under test.
- Assertions use `AwesomeAssertions`.
- For [request failures](../drn-sharedkernel/SKILL.md#choosing-an-exception), call `ScopeContext.InitializeForTest(context)` before invoking scoped code directly. Reset between independent requests. Check the exception type and public detail separately. Keep deliberate native failures and `ExceptionFor` probes when testing distinct producers. Verify HTTP status, redaction or abort through the host.
- **Diagnostic classification (v0.11.0)**: `TestUserCredentials`, `PostgresContainerSettings`, `RabbitMQContainerSettings`, and `ExternalDependencyLaunchResult` carry explicit `[Personal]` and `[Sensitive]` classifications. Test models with catalog-matching property names require the same SharedKernel annotations as production models. [DRN Roslyn](../drn-roslyn/SKILL.md)
- Never bypass runtime invariants with environment branches for tests. Use explicit `TemporaryApplication`, `SkipValidation`, or dedicated contexts.

## Context Capabilities

Use `SettingsProvider.Development()` for AppId 0 or `Development<TApp>()` for a declared partition. Both default `AppInstanceId` to 0, reject conflicting AppIds, and return disposable `AppSettings`.

| Context | Use for | Notable members |
|---|---|---|
| `DrnTestContextUnit` | Unit tests without containers or host startup | `ServiceCollection`, `GetRequiredService<T>()`, `BuildConfigurationRoot()`, `GetData()`, `MethodContext.GetTempPath()`, `GetTempPath()`, `ValidateServicesAsync()` |
| `DrnTestContext` | Integration tests | All unit capabilities plus `ContainerContext`, `ApplicationContext`, `FlurlHttpTest` |
| `ContainerContext` | Real dependencies | `Postgres.ApplyMigrationsAsync()`, `Postgres.Shared`, `Postgres.Isolated`, `RabbitMq`, `BindExternalDependenciesAsync()` |
| `ApplicationContext` | API and E2E tests | `CreateClientAsync<T>()`, `CreateClientForServiceAsync<T>()`, `CreateApplicationAndBindDependenciesAsync<T>()`, `MapAddress<T>()`, `ApplicationContextRouterHandler`, debugger-gated `Xunit.TestContext.Current.TestOutputHelper` logging |
| `FlurlHttpTest` | Outbound HTTP mocks | `ForCallsTo(...).RespondWithJson(...)`, `ShouldHaveCalled(...)` |

- `DrnTestContext` owns its providers. Create applications sequentially in each context. `ApplicationContext` hosts one active factory per application type and routes service calls in memory. Re-creating a type replaces only its instance and routes using current configuration. Failed factory shutdown retries during disposal.
- `CreateClientAsync<TProgram>()` and `CreateApplicationAndBindDependenciesAsync<TProgram>()` start the default shared PostgreSQL container even with no registered contexts. Use `CreateApplication<TProgram>()` for a factory with application-owned dependency setup.
- `CreateClientAsync<TProgram>()` defaults to HTTP. Use `https: true` for HTTPS. Explicit `clientOptions` take precedence. Pass `outputHelper`, `clientOptions` and `additionalAddresses` by name when omitting `https`.
- `RabbitMQContext.StartAsync()` shares a broker. Use distinct queue names for independent tests. Call `ContainerContext.Mailpit.StartAsync()` before creating the host for an isolated, loopback SMTP inbox. Use `WaitForMessageAsync`, `GetMessagesAsync`, `GetMessageAsync`, and `ClearAsync` on the returned inbox. The Testing README owns port and image configuration.

```csharp
[Theory]
[DataInline("/health")]
public async Task Health_endpoint_succeeds(DrnTestContext context, string route)
{
    using var client = await context.ApplicationContext.CreateClientAsync<AppProgram>();
    using var response = await client.GetAsync(route);
    response.EnsureSuccessStatusCode();
}
```

### PostgreSQL containers

Prefer sharing for default and custom settings. Inspect existing keys, fixtures and parallel callers first. Choose the first safe option.

| Test needs | Call on `context.ContainerContext` |
|---|---|
| Compatible defaults and independently scoped rows | `Postgres.ApplyMigrationsAsync()` |
| A group with its own data or custom settings | `Postgres.Shared.ApplyMigrationsAsync(key, settings)` (`settings` optional) |
| Fresh database state on a compatible server | Use the profile's private database helper or `Postgres.Shared.StartAsync(key, settings)` and bind a unique database yourself |
| Exclusive server state, incompatible one-off settings or per-test teardown | `Postgres.Isolated.ApplyMigrationsAsync(settings)` |

Use unique identifiers and scope reads, writes and cleanup to each case. Use a private database for whole-table assertions, migration history changes or one-time grants. `Shared.StartAsync` only starts the server. Verify each context's target before schema changes and migrate private databases separately. Shared migrations run once per context type and key. Reserve a dedicated key for `Shared.EnsureDatabaseAsync<TContext>` without migrations.

Use a stable, nonblank, case-sensitive key per compatible group. A key per test keeps every container running until process exit. Configure `PostgresContext.PostgresContainerSettings` before default startup. Other keys use fresh defaults unless given settings. The first successful build fixes the settings for that key. Named keys require `Reuse = false`.

Keep `HostPort = 0`, `Reuse = false` and `ContainerName` blank for one automatic retry if Docker assigns a busy port. This works for shared and isolated containers. A shared key is independent of the Docker name.

For hosted tests, `CreateClientAsync<TProgram>()` binds the default database. For custom bindings, call `CreateApplication<TProgram>()`, await `context.ContainerContext.BindExternalDependenciesAsync(key, settings)` or the private database helper, then call `CreateClient()` on that factory. Accessing `Server` or `Services` also starts the host, so defer both until after binding.

## WebApplicationFactory Entry Points

- Point `WebApplicationFactory<TProgram>` at a real hosted program type from the application or a non-test SDK Web support project (`IsTestProject=false`). Keep the integration-test project focused on assertions, and do not define custom hosted `Program` entry points inside an MTP test executable.
- `DrnWebApplicationFactory<TProgram>` automatically resolves and binds secondary `IDrnProgram` entry points in multi-program support assemblies.

## Consolidation, Coverage, And Edge Cases

- Test [identifier traceability](../../../AGENTS.md#identifier-traceability) beside redacted personal data and credentials. Check both the event and scope for verified IDs and their absence on ambiguous or unknown accounts.
- Prefer one readable test exercising a coherent flow over duplicate tests with identical setup. Parameterize identical bodies with multiple data rows, and keep structurally distinct behaviors separate.
- Apply [Modified Condition/Decision Coverage (MC/DC)](../test-unit/SKILL.md#composed-decisions) for authorization, tenant isolation, soft-delete, repository filters, validation chains, and feature gates.
- For temporal ID filters, cover inclusive/exclusive edges, equal/distinct endpoints, reversed ranges, and ordering transitions in unit tests, and verify provider translation in DB integration tests.
- For Razor rendering helpers, cover `_ViewStart`, layouts, standalone pages, and scope disposal on success and failure.

## MTP Commands And Setup

- Resolve test projects and target frameworks from the profile, project files, or CI, and follow the command approval gate. Run MTP projects individually. Run unit and analyzer tests before integration tests (which require explicit permission). Benchmarks and load tests require an explicit request.
- Test projects are executable, non-packable, and enable `IsTestProject` and `UseMicrosoftTestingPlatformRunner`. Copy fixture `Settings` and `Data` folders to output when used.
- Both contexts select `Environment` before applying `AddToConfiguration`. See “Test settings” in the Testing README for the base `Settings/settings.json` and required application IDs.

## Related Skills

- [test-unit](../test-unit/SKILL.md)
- [test-integration](../test-integration/SKILL.md)
- [test-performance](../test-performance/SKILL.md)
- [DRN Roslyn](../drn-roslyn/SKILL.md)
