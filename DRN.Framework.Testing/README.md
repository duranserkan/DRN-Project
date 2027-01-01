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

# DRN.Framework.Testing

> Practical, effective testing helpers with data attributes, test context, and container orchestration for unit and integration tests.

SharedKernel checks test models for unclassified data. Use `[Sensitive]` for secrets, `[Personal]` for personal data and `[Sensitive(false)]` only for reviewed false positives.

## TL;DR

- **Unit tests** use `[DataInlineUnit]` with `DrnTestContextUnit`. **Integration tests** use `[DataInline]` with `DrnTestContext`. Both supply NSubstitute mocks for interface parameters.
- **Hosted tests** use `CreateClientAsync<TProgram>()` to share test services and configuration with the host.
- **Containers** require a Docker-compatible runtime. Automatic binding starts shared PostgreSQL even without a registered database context. RabbitMQ and Mailpit are opt-in.
- **Settings and data** resolve from the test's namespace-based output folder, then global folders.
- **[DTT](#testing-guide-and-dtt-approach)** starts with integration tests and uses AwesomeAssertions and Microsoft.Testing.Platform.

## Table of Contents

- [QuickStart: Beginner](#quickstart-beginner)
- [QuickStart: Advanced](#quickstart-advanced)
- [DrnTestContext](#drntestcontext)
- [ContainerContext](#containercontext)
  - [PostgreSQL Container](#postgresql-container)
    - [Share a container by key](#share-a-container-by-key)
- [ApplicationContext](#applicationcontext)
  - [Hosted test with a custom PostgreSQL key](#hosted-test-with-a-custom-postgresql-key)
- [Local Development Experience](#local-development-experience)
- [Connection String Resolution](#connection-string-resolution)
- [Data Attributes](#data-attributes)
- [Unit Testing](#unit-testing)
- [DebugOnly Tests](#debugonly-tests)
- [DI Health Validation](#di-health-validation)
- [JSON Utilities](#json-utilities)
- [FlurlHttpTest Integration](#flurlhttptest-integration)
- [Providers](#providers)
  - [RazorPageForm](#razorpageform)
- [Example Test Project](#example-test-project-csproj-file)
  - [Test settings](#test-settings)
- [Test Snippet](#test-snippet)
- [Testing Guide and DTT Approach](#testing-guide-and-dtt-approach)
- [Global Usings](#global-usings)
- [Telemetry Opt-Out](#telemetry-opt-out)
- [Related Packages](#related-packages)

---

## QuickStart: Beginner

For parameterless unit tests without context or generated parameters, standard `[Fact]` is preferred.

Set up the [test settings](#test-settings) before running either example. Both use the [models below](#testing-models-used-in-the-quickstart) and [global usings](#global-usings).

The hosted test needs Docker and a reference to the repository's `Sample.Hosted` project. Import `Sample.Hosted` for `SampleProgram`, or use your own [entry point](#applicationcontext) and endpoint.

```csharp
    // Unit test: uses DataInlineUnit with DrnTestContextUnit (lightweight, no container overhead)
    [Theory]
    [DataInlineUnit(100)]
    public void DataInlineUnitDemonstration(DrnTestContextUnit context, int maxLimit, IMockable autoInlinedDependency)
    {
        context.ServiceCollection.AddApplicationServices();
        autoInlinedDependency.Max.Returns(maxLimit);

        var dependentService = context.GetRequiredService<DependentService>();
        dependentService.Max.Should().Be(maxLimit);
    }

    // Integration test: uses DataInline with full DrnTestContext, ApplicationContext, and auto-mocking
    [Theory]
    [DataInline("/Api/Diagnostics/WeatherForecast", 100)]
    public async Task DataInlineIntegrationDemonstration(DrnTestContext context, string endpoint, int maxLimit, IMockable autoInlinedDependency)
    {
        context.ServiceCollection.AddApplicationServices();
        autoInlinedDependency.Max.Returns(maxLimit);

        using var client = await context.ApplicationContext.CreateClientAsync<SampleProgram>();
        var app = context.ApplicationContext.GetCreatedApplication<SampleProgram>();
        using var scope = app!.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<DependentService>().Max.Should().Be(maxLimit);

        using var response = await client.GetAsync(endpoint);
        response.IsSuccessStatusCode.Should().BeTrue();
    }
```

### Testing models used in the QuickStart

```csharp

public static class ApplicationModule
{
    public static void AddApplicationServices(this IServiceCollection serviceCollection)
    {
        // Context resolution prefers the test's substitute for IMockable.
        serviceCollection.AddTransient<IMockable, ToBeRemovedService>();
        serviceCollection.AddTransient<DependentService>();
    }
}

public interface IMockable
{
    public int Max { get; }
}

public class ToBeRemovedService : IMockable
{
    public int Max { get; set; }
}

public class DependentService : IMockable
{
    private readonly IMockable _mockable;

    public DependentService(IMockable mockable)
    {
        _mockable = mockable;
    }

    public int Max => _mockable.Max;
}
```

## QuickStart: Advanced

Combine explicit values, generated data and a substitute. See [Data Attributes](#data-attributes) for parameter ordering and row controls.

```csharp
[Theory]
[DataInlineUnit(99)]
public void TestContext_Should_Be_Created_From_DrnTestContextData(DrnTestContextUnit context, int inlineData, Guid autoInlinedData, IMockable autoInlinedMockable)
{
    inlineData.Should().Be(99);
    autoInlinedData.Should().NotBeEmpty();
    autoInlinedMockable.Max.Returns(int.MaxValue);

    context.ServiceCollection.AddApplicationServices();
    var serviceProvider = context.BuildServiceProvider();
    serviceProvider.GetRequiredService<IMockable>().Should().BeSameAs(autoInlinedMockable);

    var dependentService = serviceProvider.GetRequiredService<DependentService>();
    dependentService.Max.Should().Be(int.MaxValue);
}
```

## DrnTestContext

Choose the smallest context the test needs. Both contexts implement `IKeyedServiceProvider`; data attributes supply them only when requested as the first parameter.

| Capability | `DrnTestContextUnit` | `DrnTestContext` |
|---|---|---|
| Method metadata, row data and substitutes | `MethodContext` | `MethodContext` |
| Dependency injection (DI) and DRN utilities | `ServiceCollection`, `BuildServiceProvider()`, context service resolution | Same |
| Configuration | `BuildConfigurationRoot()`, `AddToConfiguration()`, `IConfiguration`, `IAppSettings` | Same |
| Settings/data files | `GetSettingsPath()`, `GetSettingsData()`, `GetData()` | Same |
| Temporary directory | `GetTempPath()` or `MethodContext.GetTempPath()` | Same |
| Attribute registration validation | `ValidateServicesAsync(ignore: ...)` | `ValidateServicesAsync()` |
| PostgreSQL, RabbitMQ and Mailpit | None | [ContainerContext](#containercontext) |
| Hosted applications | None | [ApplicationContext](#applicationcontext) |
| Flurl request mocking | None | [FlurlHttpTest](#flurlhttptest-integration) |
| One-time startup jobs | None | Runs `ITestStartupJob` implementations |

Register services and configuration before resolving them. Context-managed resolution applies generated substitutes to matching interface or abstract dependencies. Calling `context.ServiceCollection.BuildServiceProvider()` directly bypasses that step.

Generated substitutes follow the last unkeyed registration's lifetime, including manual registrations and DRN utility defaults. Without a registration, they use the scoped lifetime until you register the service and rebuild the provider.

When the effective unkeyed mode is `TryAdd` or `Replace`, the context replaces the unkeyed implementations with the substitutes. With `RegistrationMode.Add` or no unkeyed attribute, the context appends each substitute once, even when you rebuild the provider. Keyed services stay intact.

Implement `ITestStartupJob` in the test assembly with a public parameterless constructor. Jobs discovered in the assembly of the first test creating a `DrnTestContext` run during its initialization, once per process after successful completion. Unit contexts do not run startup jobs. Jobs in separate support assemblies are not discovered automatically.

`BuildServiceProvider()` replaces the previous context-owned provider. It adds DRN utilities, configuration and logging with no output providers. Services can resolve `ILogger<T>` without emitting logs through that default setup. Hosted logging has separate [debugger conditions](#test-output-logging).

xUnit disposes attribute-provided contexts after use. `DrnTestContext` disposes application factories before its own providers and containers. Factories own their host providers. Rebuilding a context-owned provider does not dispose an active host provider.

`GetTempPath()` creates a directory under `AppConstants.TempPath`, scoped by test type, method and a unique ID. Disposal attempts to delete it even if another cleanup step fails. Cleanup errors are reported; deletion is not guaranteed when the filesystem rejects it.

See [Providers](#providers) for file lookup rules and examples.

## ContainerContext

`ContainerContext` manages PostgreSQL dependencies and exposes RabbitMQ and Mailpit helpers. Container tests require a working Docker-compatible container runtime.

### PostgreSQL Container

| Database sharing | Call on `context.ContainerContext` |
|---|---|
| Default database for the test process | `Postgres.ApplyMigrationsAsync()` |
| Separate container for [one test group](#share-a-container-by-key) with optional custom settings | `Postgres.Shared.ApplyMigrationsAsync(key, settings)` |
| Private database on a shared server | `Postgres.Shared.StartAsync(key)`, then bind and migrate a unique database per test |
| [Fresh container](#isolated-containers) for each test | `Postgres.Isolated.ApplyMigrationsAsync()` |

```csharp
    [Theory]
    [DataInline]
    public async Task QAContext_Should_Add_Category(DrnTestContext context)
    {
        context.ServiceCollection.AddSampleInfraServices();
        await context.ContainerContext.Postgres.ApplyMigrationsAsync();
        var qaContext = context.GetRequiredService<QAContext>();

        var category = new CategoryEntity("dotnet");
        qaContext.Categories.Add(category);
        await qaContext.SaveChangesAsync();
        category.EntityId.Should().NotBe(Guid.Empty);
    }
```
Numeric Source-Known IDs can be negative. Their sign does not indicate validity.

Register the application's infrastructure module before binding. Discovery selects registered `DbContext` service types marked with `DrnContextServiceRegistrationAttribute`. Inheriting from `DrnContext` alone does not register a context for discovery.

Binding starts PostgreSQL on demand and injects named connection strings. Each binding refreshes the connection strings and disables Npgsql pooling so closed operations release physical sessions.

If Docker reports that an automatically assigned host port is already in use, the framework retries startup once with a fresh PostgreSQL container. This applies to shared and isolated containers with `HostPort = 0`, `Reuse = false` and no Docker name. Callers sharing a key use the same replacement. Migrations run after startup succeeds.

#### Share a container by key

Choose a stable, nonblank key for each test group. Tests using the same key share data and migration history within the test process. Keys are case-sensitive, so `"orders"` and `"Orders"` select different containers.

Disposing a `DrnTestContext` leaves shared containers running. Testcontainers cleans them up when the test process ends. Generating a unique key per test keeps one container running for every test. For per-test cleanup, use [isolated containers](#isolated-containers).

```csharp
context.ServiceCollection.AddSampleInfraServices();
var postgres = context.ContainerContext.Postgres;
var container = await postgres.Shared.ApplyMigrationsAsync("orders");
var qaContext = context.GetRequiredService<QAContext>();
```

- `Postgres.Shared.StartAsync("orders")` starts or retrieves the container without binding any contexts.
- `Postgres.Shared.ApplyMigrationsAsync("orders")` and `ContainerContext.BindExternalDependenciesAsync("orders")` bind the current test. Migrations run once per registered context type per key, even when tests bind concurrently. Bindings on the same `DrnTestContext` run one at a time across all keys.
- `Postgres.Shared.EnsureDatabaseAsync<QAContext>("qa-prototype")` creates a schema without migrations. Reserve a separate key for [one prototype context](#rapid-prototyping-no-migrations).

The existing `PostgresContext.Container`, `PostgresContext.StartAsync()`, `Postgres.ApplyMigrationsAsync()` and parameterless binding use `PostgresSharedContext.DefaultKey` (`"default"`). Use the container returned by startup. A reference captured before startup can point to a failed attempt. For a [hosted test with a custom key](#hosted-test-with-a-custom-postgresql-key), bind the key before creating the client.

### RabbitMQ Container

Start RabbitMQ with `RabbitMQContext.StartAsync()`. Neither client creation nor PostgreSQL binding starts it.

```csharp
[Fact]
public async Task RabbitMQ_Integration_Test()
{
    var container = await RabbitMQContext.StartAsync();
    var connectionString = container.GetConnectionString();
    
    connectionString.Should().NotBeNullOrWhiteSpace();
}
```

### Mailpit inbox

Start an isolated inbox before creating the test host. Mailpit uses dynamic loopback ports by default and requires a local Docker engine. The test context configures `Smtp` with `noreply@localhost` as the sender and disposes the container.

For queued mail, wait for the expected message before reading its body.

```csharp
var inbox = await context.ContainerContext.Mailpit.StartAsync();
// Create the host and trigger delivery here.
var summary = await inbox.WaitForMessageAsync(
    mail => mail.Subject == expectedSubject, TimeSpan.FromSeconds(10));
(summary.From?.Address).Should().Be("noreply@localhost");
var message = await inbox.GetMessageAsync(summary.Id);
message.To.Single().Address.Should().Be(expectedRecipient);
await inbox.ClearAsync();
```

`GetMessagesAsync(start, limit)` lists summaries newest first. Inbox requests bypass proxies and time out after ten seconds. Full messages expose `Html` and `Text`. For Bcc-only mail, `To` is empty. `ClearAsync()` deletes all messages in the inbox.

### Advanced Container Configuration

Set `PostgresContext.PostgresContainerSettings` before the default shared container is initialized. Other keys use fresh `PostgresContainerSettings` defaults. To customize a key, pass settings on first use, for example `await postgres.Shared.StartAsync("orders", new PostgresContainerSettings { Database = "orders" })`. Non-default keys require `Reuse = false` so Docker cannot reuse those containers across test runs.

If container construction fails, for example because of an invalid image digest, correct the settings and retry with the same key. Once constructed, the container keeps its settings even if Docker startup or migration fails.

For per-test customization, pass `PostgresContainerSettings` to an isolated container.

```csharp
[Theory]
[DataInline]
public async Task Custom_Container_Verification(DrnTestContext context)
{
    var settings = new PostgresContainerSettings
    {
        Database = "custom_db"
    };
    
    var container = await context.ContainerContext.Postgres.Isolated.ApplyMigrationsAsync(settings);
    container.GetConnectionString().Should().Contain("custom_db");
}
```

### Isolated Containers

By default, `DrnTestContext` shares a single Postgres container across tests for performance. For scenarios requiring complete isolation (e.g., changing global system state), use `PostgresContextIsolated`:

```csharp
[Theory]
[DataInline]
public async Task Isolated_Test_Run(DrnTestContext context)
{
    // Starts a FRESH, exclusive container for this test
    var container = await context.ContainerContext.Postgres.Isolated.ApplyMigrationsAsync();
    
    container.GetConnectionString().Should().NotBeNullOrWhiteSpace();
}
```

### Rapid Prototyping (No Migrations)

For rapid development where migrations are not yet created, register the target `DrnContext<TContext>` through its application
or infrastructure module, then use `EnsureDatabaseAsync` to create the schema directly from the model. It calls `EnsureCreatedAsync` for one selected registered context and does not apply migrations. It does not support creating multiple context schemas in the same database.

```csharp
    await context.ContainerContext.Postgres.Isolated.EnsureDatabaseAsync<MyDrnContext>();
```


## ApplicationContext

`ApplicationContext` synchronizes `DrnTestContext` service collections and configuration with `DrnWebApplicationFactory<TProgram>`.

`CreateApplication<TProgram>()` discovers service registrations without starting a host. Bind dependencies before accessing `Server`, `Services`, or `CreateClient()`. The first access starts the host and runs startup validation against the bound configuration. Registration errors can still surface during discovery.

- **Entry Point Constraints**: Hosted programs must satisfy `where TProgram : DrnProgramBase<TProgram>, IDrnProgram, new()`.
- **Host configuration**: `CreateApplication<TProgram>` calls the configurator during service discovery and again at startup. `builder.GetSetting("DrnDevelopmentSettings:TemporaryApplication")` returns `"true"` during discovery. Startup reads the configured value and any test settings added after discovery.
- **Service registration**: Secondary programs apply `ConfigureAppConfiguration` before registering services in both phases. For the assembly's default entry point, use `context.AddToConfiguration` before `CreateApplication` for settings needed during registration. The native host applies `ConfigureAppConfiguration` at build time.
- **Content files**. Discovery uses the same default content root as `WebApplicationFactory`. Use `UseContentRoot` or `UseWebRoot` (absolute or content-root-relative) to override them. Existing web-root files remain available through `WebRootFileProvider` in both phases. Discovery and secondary program startup use `NullFileProvider` for a missing web-root directory. Native startup of the default entry point can create the configured directory and use a physical provider.
- **Concurrent Multi-App Hosting**: Supports running multiple distinct applications concurrently (e.g. `SampleProgram` and `NexusProgram`) in a single test context.
- **Application lifetime**. Create applications one at a time in each context. Overlapping creation throws `InvalidOperationException`. Once created, different applications can run together. Re-creating an entry point disposes and replaces only its own factory and routes.
- **Creation failures**. If discovery, automatic binding or startup fails during creation, the context restores the previous service registrations and removes the failed factory and its routes. If cleanup also fails, the caller receives both errors in an `AggregateException`. Context disposal retries cleanup.
- **Factory & Client Access**:
  - *Pattern 1 (Recommended)*: `var client = await context.ApplicationContext.CreateClientAsync<T>();` then inspect DI via `var factory = context.ApplicationContext.GetCreatedApplication<T>();`.
  - *Pattern 2*: `var app = await context.ApplicationContext.CreateApplicationAndBindDependenciesAsync<T>();` and `var client = app.CreateClient();`.
- **In-Memory Routing**: `ApplicationContextRouterHandler` routes outbound calls made through the configured `IInternalRequest`, `IExternalRequest`, and `IHttpClientFactory` handlers. Requests with no matching route throw `InvalidOperationException`.
- **Custom DNS & Aliases**: Use `CreateClientForServiceAsync<TProgram>("service-alias")` or `ApplicationContext.MapAddress<TProgram>("service-alias")` for custom service routing.
- **HTTPS Client Option**: `CreateClientAsync<TProgram>` has one signature with an optional first parameter, `bool https = false`. Use `https: true` for `https://localhost`; omitted or false defaults to `http://localhost`. Explicit `clientOptions` take precedence over the flag and remain unchanged. Use named arguments when supplying `outputHelper`, `clientOptions`, or `additionalAddresses` without the flag.
- **Automatic binding** runs `ContainerContext.BindExternalDependenciesAsync()` in both `CreateClientAsync<TProgram>()` and `CreateApplicationAndBindDependenciesAsync<TProgram>()`. It starts the default shared PostgreSQL container before [discovering contexts to migrate](#postgresql-container). To [select a custom key](#hosted-test-with-a-custom-postgresql-key), bind the dependencies manually.
- **Test Output Logging**: Captures application lifecycle logs only when a debugger is attached and `Xunit.TestContext.Current.TestOutputHelper` is available.
- **Environment Isolation**: `TestEnvironment.DrnTestContextEnabled = true` prevents local development provisioning during integration tests.

### Hosted test with a custom PostgreSQL key

Create the factory first so the test can discover the application's database contexts. Bind the [group key](#share-a-container-by-key), then call `CreateClient()` on that factory. Calling `CreateClientAsync<TProgram>()` here would bind the default database again.

Reference `Sample.Hosted` and use the [test settings](#test-settings), including SMTP. Match the namespace to your test project. The key `"qa-api"` selects the container. The [container settings](#advanced-container-configuration) name the database `qa_api` so the test can verify the host's connection.

```csharp
using AwesomeAssertions;
using DRN.Framework.Testing.Contexts;
using DRN.Framework.Testing.Contexts.Postgres;
using DRN.Framework.Testing.DataAttributes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sample.Hosted;
using Sample.Hosted.Helpers;
using Sample.Infra.Databases.QA;
using Xunit;

namespace DRN.Test.Integration.Tests.Framework.Testing;

public class QaApiTests
{
    private const string PostgresKey = "qa-api";

    [Theory]
    [DataInline]
    public async Task Host_uses_the_group_database(DrnTestContext context)
    {
        var app = context.ApplicationContext.CreateApplication<SampleProgram>();
        var settings = new PostgresContainerSettings { Database = "qa_api" };
        await context.ContainerContext.BindExternalDependenciesAsync(PostgresKey, settings);
        using var client = app.CreateClient();

        using var response = await client.GetAsync(Get.Endpoint.Diagnostics.WeatherForecast.Get.RoutePattern);
        response.EnsureSuccessStatusCode();

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QAContext>();
        db.Database.GetDbConnection().Database.Should().Be(settings.Database);
    }
}
```

### Multi-Program Test Support Assemblies

Keep reusable test host programs in a separate Web SDK project with `IsTestProject=false`. Reference it from the Microsoft Testing Platform (MTP) test executable.

`DrnWebApplicationFactory<TProgram>` resolves secondary `IDrnProgram` entry points in support assemblies. Programs that meet its type constraints can be hosted with `CreateClientAsync<TProgram>()`.

### Multi-Application & In-Memory Service Routing

Run multiple applications and route HTTP calls between them in-memory without physical network sockets or port allocation:

```csharp
[Theory]
[DataInline]
public async Task MultiApp_Should_Route_Between_Services(DrnTestContext context)
{
    // Host Nexus and Sample concurrently with service aliases
    using var nexusClient = await context.ApplicationContext.CreateClientForServiceAsync<NexusProgram>("nexus-service");
    using var sampleClient = await context.ApplicationContext.CreateClientForServiceAsync<SampleProgram>("sample-service");

    // Access the underlying factory for DI inspection if needed
    var sampleApp = context.ApplicationContext.GetCreatedApplication<SampleProgram>();
    using var scope = sampleApp!.Services.CreateScope();

    // Map additional address aliases at any time:
    context.ApplicationContext.MapAddress<NexusProgram>("custom-nexus-host");

    // Outbound requests via IInternalRequest or HttpClient in SampleProgram route to NexusProgram in-memory
    var forecasts = await sampleClient.GetFromJsonAsync<WeatherForecast[]>("/Api/Diagnostics/WeatherForecast/Nexus");
    forecasts.Should().NotBeNull();
}
```

#### Address Resolution & Routing

Outbound HTTP calls through the configured `IHttpClientFactory`, `IInternalRequest`, and `IExternalRequest` use in-memory routes. Applications can be addressed through type and assembly aliases, configured addresses, or explicit `MapAddress` mappings:

```mermaid
flowchart TD
    Conventions["Type and assembly aliases"] --> Routes["Registered routes"]
    Config["Configuration addresses"] --> Routes
    Explicit["Explicit MapAddress"] --> Routes
    Routes --> Router{"Matching route?"}
    Req["Outbound request through DI handler"] --> Router
    Router -->|"Yes"| App["Target TestServer or mapped handler"]
    Router -->|"No"| Fail["InvalidOperationException"]

    %% Explicit styles keep labels readable in light and dark themes.
    classDef normal fill:#E8F5E9,stroke:#43A047,stroke-width:2px,color:#1B5E20
    classDef decision fill:#FFE0B2,stroke:#E65100,stroke-width:3px,color:#7A2900
    classDef error fill:#FFCDD2,stroke:#C62828,stroke-width:2px,color:#B71C1C
    class Conventions,Config,Explicit,Routes,Req,App normal
    class Router decision
    class Fail error
```

##### 1. Automatic Type & Assembly Conventions

When an application is created (e.g., `CreateApplication<NexusProgram>()`), the router automatically registers convention-based aliases:

| Convention | Rule | Input Example | Generated Route Aliases |
|---|---|---|---|
| **Simple Type Name** | Exact class name | `NexusProgram` | `http://NexusProgram/...` |
| **Short Name** | Strips suffixes `Program`, `App`, `Host`, `Hosted`, `Server`, `Service` | `NexusProgram`<br>`OrderService` | `http://nexus/...`<br>`http://order/...` |
| **Assembly Segments** | Registers meaningful assembly-name segments (filters out `DRN`, `Framework`, `Hosted`, `Host`, `App`, `Server`, `Service`, `Test`, `Utils`, `Integration`, `Unit`) | `DRN.Nexus.Hosted`<br>`Company.Billing.Service` | `http://Nexus/...`<br>`http://Company/...`, `http://Billing/...` |
| **Single-App Fallback** | When exactly one application is hosted, handles `localhost` / `127.0.0.1` if earlier routing rules do not match | `SampleProgram` | `http://localhost/...`, `http://127.0.0.1/...` |

##### 2. Configuration Discovery Rules

When an application starts, `ApplicationContext` inspects `IConfiguration` and binds configured endpoints to that application's handler:

1. **Kestrel Endpoints**: Any URL defined under `Kestrel:Endpoints:*:Url` (e.g., `http://localhost:5988`).
2. **Settings Keys**: Keys ending with `Address`, `Url`, or `Uri` where the key segment matches the target entry point type name or short name:

| Configuration Key | Config Value | Entry Point | Match Status | Bound Host / Port |
|---|---|---|---|---|
| `NexusAppSettings:NexusAddress` | `localhost:5988` | `NexusProgram` | **Match** (suffix `NexusAddress`) | `localhost:5988`, `127.0.0.1:5988`, `5988` |
| `Services:Nexus:Url` | `http://nexus-host` | `NexusProgram` | **Match** (parent segment `Nexus`) | `nexus-host` |
| `NexusProgram:Address` | `http://nexus-prog` | `NexusProgram` | **Match** (parent segment `NexusProgram`) | `nexus-prog` |
| `Custom:NexusUrl` | `http://nexus-custom` | `NexusProgram` | **Match** (suffix `NexusUrl`) | `nexus-custom` |
| `ExternalNexusAddress` | `http://ext-nexus` | `NexusProgram` | **No Match** (substring in segment) | Not registered by this key |
| `ExternalPaymentUrl` | `http://ext-pay` | `NexusProgram` | **No Match** (unrelated segment) | Not registered by this key |
| `Nexus:Name` | `nexus-instance` | `NexusProgram` | **No Match** (not an address/URL key) | Ignored |

##### 3. Address Normalization & Port Aliasing

When any address is registered (via discovery, conventions, or `MapAddress`), it is normalized:

* **Scheme and Path Stripping**: `https://custom-host:5988/api/v1` → normalized to `custom-host:5988`.
* **Port Aliasing**: Registering a port (e.g., `5988`) automatically registers `5988`, `localhost:5988`, `127.0.0.1:5988`, and `[::1]:5988`.
* **IPv6 Support**: IPv6 addresses (e.g., `[::1]:5988`) register bracketed and unbracketed host aliases.
* **Wildcard Hosts**: Bindings on `*`, `+`, or `0.0.0.0` (e.g., `http://*:5988`) register port aliases without mapping the wildcard literal as a host.

##### 4. Explicit Overrides (`MapAddress` & `CreateClientForServiceAsync`)

Use explicit mappings for custom service aliases or third-party provider simulation:

```csharp
// 1. Alias an in-memory application at creation
await context.ApplicationContext.CreateClientForServiceAsync<NexusProgram>("nexus-service");

// 2. Map an additional alias to an already-created application
context.ApplicationContext.MapAddress<NexusProgram>("custom-nexus-host");

// 3. Map a third-party host to an in-memory mock handler
context.ApplicationContext.MapAddress("api.stripe.com", mockStripeHandler);
```

##### 5. Router Resolution Priority

When an HTTP request is sent, `ApplicationContextRouterHandler` resolves the target in the following order:

1. **Exact Authority**: Matches `uri.Authority` (e.g. `localhost:5988` or `nexus:80`).
2. **Host + Port**: Matches `uri.Host:uri.Port`.
3. **Host Name**: Matches `uri.Host` (e.g. `nexus`, `sample-service`).
4. **Port Alone**: Matches non-default port `uri.Port` (e.g. `5988`).
5. **Host Header**: Matches HTTP `Host` header if present.
6. **Single-App Fallback**: Routes `localhost` / `127.0.0.1` to the single hosted app.
7. **No Matching Route**: Throws `InvalidOperationException` listing registered addresses and application types.

A hostname without its own mapping can still match a registered non-default port or `Host` header. Treat these as routing rules, not a hostname allowlist.

#### Handling External & Third-Party Requests

For outbound calls to external dependencies (e.g. `IExternalRequest`, payment gateways, OAuth providers, notification services), two testing approaches are supported:

1. **In-Memory Mock Applications (`ApplicationContext.MapAddress` / `CreateClientForServiceAsync`)**:
   - Host a lightweight mock application or Minimal API mapped directly to the external hostname (e.g. `api.stripe.com`).
   - Use this for stateful provider simulation, headers, status codes, payload negotiation and webhook callbacks. The example assumes an application-defined `MockPaymentProviderProgram` that satisfies the entry point constraints.
   ```csharp
   // Map an in-memory mock app directly to the third-party domain:
   await context.ApplicationContext.CreateClientForServiceAsync<MockPaymentProviderProgram>("api.stripe.com");
   // Outbound requests to "https://api.stripe.com/..." route in-memory to MockPaymentProviderProgram
   ```

2. **Declarative Flurl Mocking (`FlurlHttpTest`)**:
   - Intercept and stub responses declaratively via `context.FlurlHttpTest.ForCallsTo(...)`.
   - Use this for payload assertions, error responses and call counts without another application host.
   ```csharp
   context.FlurlHttpTest.ForCallsTo("https://api.stripe.com/*")
       .RespondWithJson(new { id = "ch_123", status = "succeeded" }, 200);
   ```

> [!NOTE]
> Requests through the configured router fail if no route matches. Direct `new HttpClient()` calls bypass this router. For standalone Flurl calls, use `context.FlurlHttpTest` to provide mock responses. These helpers do not intercept every network API in the process.

### Basic Usage

```csharp
    [Theory]
    [DataInline]
    public async Task ApplicationContext_Should_Provide_Configuration_To_Program(DrnTestContext context)
    {
        var webApplication = context.ApplicationContext.CreateApplication<SampleProgram>();
        await context.ContainerContext.Postgres.ApplyMigrationsAsync();
        
        using var client = webApplication.CreateClient();
        var forecasts = await client.GetFromJsonAsync<WeatherForecast[]>("/Api/Diagnostics/WeatherForecast");
        forecasts.Should().NotBeNull();

        var appSettingsFromWebApplication = webApplication.Services.GetRequiredService<IAppSettings>();
        var connectionString = appSettingsFromWebApplication.GetRequiredConnectionString(nameof(QAContext));
        connectionString.Should().NotBeNull();

        var appSettingsFromDrnTestContext = context.GetRequiredService<IAppSettings>();
        appSettingsFromWebApplication.Should().BeSameAs(appSettingsFromDrnTestContext);//resolved from same service provider
    }
```

### Test Output Logging

`ApplicationContext` automatically captures application logs only while a debugger is attached and
`Xunit.TestContext.Current.TestOutputHelper` is available. If either condition is false, automatic logging remains disabled.
No constructor injection or helper argument is required:

```csharp
    [Theory]
    [DataInline]
    public async Task Test_With_Logging(DrnTestContext context)
    {
        var app = await context.ApplicationContext
            .CreateApplicationAndBindDependenciesAsync<SampleProgram>();
        
        // Automatic logs appear only with a debugger and an available current xUnit output helper
    }
```

Do not declare `ITestOutputHelper` as a `[DataInline]` theory-method parameter for this purpose. AutoFixture creates an
NSubstitute value for interface parameters; that value is not xUnit's runner-owned helper. Existing callers may still
pass a real helper to the optional compatibility parameters. Those overrides still require an attached debugger. New callers should omit them.

## Local Development Experience

`LaunchExternalDependenciesAsync` starts local PostgreSQL. Set `ExternalDependencyLaunchOptions.MailpitContainerSettings` to reuse a Mailpit inbox and configure local SMTP. A blank `Smtp:FromAddress` defaults to `noreply@localhost`. Set `SmtpHostPort` and `WebHostPort` for stable ports. The launch result exposes `MailpitWebAddress`.

### Setup

Reference the testing package only in Debug builds of the host.

```xml
<ItemGroup Condition="'$(Configuration)' == 'Debug'">
    <PackageReference Include="DRN.Framework.Testing" Version="0.11.0" />
</ItemGroup>
```

### LaunchExternalDependenciesAsync

Call the extension from `DrnProgramActions.ApplicationBuilderCreatedAsync`.

```csharp
#if DEBUG
public override async Task ApplicationBuilderCreatedAsync<TProgram>(
    TProgram program, WebApplicationBuilder builder,
    IAppSettings appSettings, IScopedLog scopedLog)
{
    var launchOptions = new ExternalDependencyLaunchOptions
    {
        PostgresContainerSettings = new PostgresContainerSettings
        {
            Reuse = true, // Keep container running across restarts
            HostPort = 6432 // Bind to a specific port to avoid conflicts
        }
    };
    
    // Automatically starts containers if they are not already running
    await builder.LaunchExternalDependenciesAsync(scopedLog, appSettings, launchOptions);
}
#endif
```

### Launch Conditions

The extension launches containers only when all four conditions are met:
1. **Environment**: Must be `Development`.
2. **Launch Flag**: `AppSettings.DevelopmentSettings.LaunchExternalDependencies` must be `true`.
3. **Not in Test**: `TestEnvironment.DrnTestContextEnabled` must be `false` (prevents collision with test containers).
4. **Not Temporary**: `AppSettings.DevelopmentSettings.TemporaryApplication` must be `false`.

The default `ExternalDependencyLaunchOptions` uses `Reuse = true` and `HostPort = 5432`. The example chooses port `6432`. Ordinary `PostgresContainerSettings` defaults to `Reuse = false` and `HostPort = 0` for an assigned host port.

`LaunchExternalDependenciesAsync` supports at most one registered context with `UsePrototypeMode = true`. That context uses a separate PostgreSQL container on `HostPort + 1`; other contexts share the container on `HostPort`. Reserve both ports when using prototype provisioning. This restriction applies to the local launch helper, not to all testing or prototype APIs.

---

## Connection String Resolution

The framework uses different strategies for connection string resolution. See the current environment resolution table in [DRN.Framework.EntityFramework README](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.EntityFramework/README.md#connection-string-resolution-by-environment).

### Key Scenarios

| Scenario | Connection Source | Settings Used |
|----------|-------------------|---------------|
| **Production/Staging** | `ConnectionStrings:{ContextName}` | Explicit config only |
| **Local Debug** | `LaunchExternalDependenciesAsync()` | `PostgresContainerSettings` |
| **Development without a named connection** | `DrnContextDevelopmentConnection`, including Docker/Kubernetes deployments | `DrnContext_Dev*` and `postgres-password` |
| **DrnTestContext** | `ContainerContext.Postgres` | `PostgresContainerSettings` defaults |

In Development, `ConnectionStrings:{ContextName}` takes precedence over `DrnContext_Dev*` and `postgres-password`. Test binding and local launch inject these named strings using `PostgresContainerSettings`. They do not read the fallback keys to configure containers.

Setting `LaunchExternalDependencies = true` alone does not inject a connection string. The host must call the extension, and all [launch conditions](#launch-conditions) must pass.

---

### Configuration Settings Reference

#### Development Connection Fallback

`DrnContextDevelopmentConnection` uses these settings in Development when no named connection exists. `ContainerContext` and `LaunchExternalDependenciesAsync` use their own container settings.

| Setting | Default | Source |
|---------|---------|--------|
| `DrnContext_DevHost` | `drn` | DbContextConventions.DevHostKey |
| `DrnContext_DevPort` | `5432` | DbContextConventions.DevPortKey |
| `DrnContext_DevUsername` | `drn` | DbContextConventions.DevUsernameKey |
| `DrnContext_DevDatabase` | `drn` | DbContextConventions.DevDatabaseKey |
| `postgres-password` | *(required)* | DbContextConventions.DevPasswordKey |

#### Migration and Workflow Settings

Usually set by `appsettings.Development.json`, environment variables, or config maps.

| Setting | Default | Source | Purpose |
|---------|---------|--------|---------|
| `DrnDevelopmentSettings:AutoMigrateDevelopment` | `true` | DrnDevelopmentSettings.AutoMigrateDevelopment | Auto-migrate in Development |
| `DrnDevelopmentSettings:AutoMigrateStaging` | `false` | DrnDevelopmentSettings.AutoMigrateStaging | Auto-migrate in Staging; migrations only |
| `DrnDevelopmentSettings:Prototype` | `false` | DrnDevelopmentSettings.Prototype | Development-only DB recreation on model changes |
| `DrnDevelopmentSettings:LaunchExternalDependencies` | `false` | DrnDevelopmentSettings.LaunchExternalDependencies | Launch local PostgreSQL and any opted-in Mailpit container |
| `DrnDevelopmentSettings:TemporaryApplication` | `false` | DrnDevelopmentSettings.TemporaryApplication | Marks a temporary application; not a general test marker |

#### Container Defaults

Blank image names and versions use the defaults in effect when you created the settings. PostgreSQL clones keep the same defaults and image pin. To pin a custom image or tag, set `Digest` on the instance or update `DefaultDigest` with the static defaults. Use OCI `algorithm:encoded` format with 64 lowercase hexadecimal digits for SHA-256 or 128 for SHA-512.

DRN scoped logs redact test credentials and container connection strings. `HasUsername` remains visible.

PostgreSQL defaults used by `ContainerContext.Postgres` and `LaunchExternalDependencies`:

| Property | Default |
|----------|---------|
| `DefaultImage` | `"postgres"` |
| `DefaultVersion` | `"19.0-alpine3.25"` |
| `DefaultDigest` | `"sha256:6b82e2d3451fb17269ec8993e3aaad8e02f8d729c8c207a0a3cb83a3e938b6b8"` |
| `DefaultPassword` | `"drn"` |
| `Database` | `"drn"` |
| `Username` | `"drn"` |

RabbitMQ defaults used when a test explicitly calls `RabbitMQContext.StartAsync()`:

| Property | Default |
|----------|---------|
| `DefaultImage` | `"rabbitmq"` |
| `DefaultVersion` | `"4.4.2-management-alpine"` |
| `DefaultDigest` | `"sha256:edcee80e7b2a6c010fcd8b243e3b70b92fa1f2785abcaac73d54cee3f2028d3b"` |
| `Username` | unset |
| `Password` | unset |

Mailpit defaults used when a test explicitly calls `ContainerContext.Mailpit.StartAsync()`:

| Property | Default |
|----------|---------|
| `DefaultImage` | `"axllent/mailpit"` |
| `DefaultVersion` | `"v1.35.1"` |
| `DefaultDigest` | `"sha256:1f1a10999bb1ff72519f4d2693b1e08d878dd90f3beeb6abb5ecf1889f960721"` |
| `SmtpHostPort`, `WebHostPort` | `0` (dynamic loopback port) |

### Test Isolation Settings

`DrnTestContext` sets `TestEnvironment.DrnTestContextEnabled = true` before application hosts are built. This is the test
marker that prevents local development provisioning from colliding with tests.

`TemporaryApplication` defaults to `false` and is used only when an application is intentionally created as temporary.
Do not use it to detect general test execution.


See [DrnDevelopmentSettings.cs](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Utils/Settings/DrnDevelopmentSettings.cs) for the complete class definition.

## Data Attributes

The `Data` prefix groups these attributes in autocomplete. Use `[Fact]` when a test needs no row data, generated parameters or context.

| Data source | Unit attribute | Integration attribute | Usage |
|---|---|---|---|
| Inline constants | `[DataInlineUnit]` | `[DataInline]` | Like xUnit `InlineData`, with generated missing values |
| Static member | `[DataMemberUnit]` | `[DataMember]` | Like xUnit `MemberData`, including complex values |
| Custom attribute | Derive from `DataSelfUnitAttribute` | Derive from `DataSelfAttribute` | Call `AddRow(...)` in the constructor; at least one row is required |

Parameter order is optional context first, explicit row values next, then generated missing values. Unit attributes recognize `DrnTestContextUnit`; integration attributes recognize `DrnTestContext`. AutoFixture fills missing parameters and uses NSubstitute for interface or abstract dependencies.

Request a context only when the test uses it. Resolve through the context or `ApplicationContext` to apply generated substitutes. Instantiate the concrete class when its own implementation is the behavior under test.

### Theory Row Metadata

DRN data attributes preserve xUnit theory-row metadata. Metadata resolves in this order:

1. Non-null metadata on an `ITheoryDataRow` returned by a member source.
2. Metadata on the `DataInline*`, `DataMember*`, or `DataSelf*` attribute.
3. Metadata on the generated data row.
4. Remaining null values inherit from `[Theory]`.

This order applies to `DisableParallelization`, `Explicit`, `Label`, `Skip`, conditional skip settings, `TestDisplayName`, and `Timeout`. The first level with a non-null `Skip` owns `SkipType`, `SkipUnless`, and `SkipWhen` as one group, preventing conditions from different levels from being mixed. Traits combine across every level; trait names are case-insensitive and retain every distinct value. Integration and unit variants use the same rules, with or without their optional test context.

### Member Data

The example uses this model:

```csharp
public record ComplexInline(int Count);
```

```csharp
[Theory]
[DataMember(nameof(DrnTestContextInlineMemberData))]
public void DrnTestContextMember_Should_Inline_And_Auto_Generate_Missing_Test_Data(DrnTestContext testContext,
    int inline, ComplexInline complexInline, Guid autoGenerate, IMockable mock)
{
    testContext.Should().NotBeNull();
    testContext.MethodContext.TestMethod.Name.Should().Be(nameof(DrnTestContextMember_Should_Inline_And_Auto_Generate_Missing_Test_Data));
    inline.Should().BeGreaterThan(10);
    complexInline.Count.Should().BeLessThan(10);
    autoGenerate.Should().NotBeEmpty();
    mock.Max.Returns(75);
    mock.Max.Should().Be(75);
}

public static IEnumerable<object[]> DrnTestContextInlineMemberData => new List<object[]>
{
    new object[] { 11, new ComplexInline(8) },
    new object[] { int.MaxValue, new ComplexInline(-1) }
};
```

### Self Data

```csharp
public class DataSelfUnitAttributeTests
{
    [Theory]
    [DataSelfUnitTestData]
    public void DrnTestContextClassData_Should_Inline_And_Auto_Generate_Missing_Test_Data(DrnTestContextUnit testContext,
        int inline, ComplexInline complexInline, Guid autoGenerate, IMockable mock)
    {
        testContext.Should().NotBeNull();
        testContext.MethodContext.TestMethod.Name.Should().Be(nameof(DrnTestContextClassData_Should_Inline_And_Auto_Generate_Missing_Test_Data));
        inline.Should().BeGreaterThan(98);
        complexInline.Count.Should().BeLessThan(1001);
        autoGenerate.Should().NotBeEmpty();
        mock.Max.Returns(44);
        mock.Max.Should().Be(44);
    }
}

public class DataSelfUnitTestData : DataSelfUnitAttribute
{
    public DataSelfUnitTestData()
    {
        AddRow(99, new ComplexInline(100));
        AddRow(199, new ComplexInline(1000));
    }
}
```

See [QuickStart: Advanced](#quickstart-advanced) for inline values combined with generated data and substitutes.

## Unit Testing

For pure unit tests that do not need container orchestration or full application startup, use the corresponding **Unit**
attributes. Request `DrnTestContextUnit` only when the test needs its configuration, data, DI, temp-path, or metadata services.

Compare [data attributes](#data-attributes) and [test contexts](#drntestcontext).

### Test Consolidation

Combine tests when setup and behavior match and failure diagnosis remains clear.

#### Parameterized

When multiple test cases share identical test bodies and differ only in input/expected-output, consolidate them into a single `[Theory]` with multiple data attribute rows instead of writing separate methods.

One parameterized method can cover positive, negative, zero and cancellation cases:

```csharp
[Theory]
[DataInlineUnit(2, 3, 5)]     // positive + positive
[DataInlineUnit(-1, -2, -3)]  // negative + negative
[DataInlineUnit(0, 0, 0)]     // zeros
[DataInlineUnit(-1, 1, 0)]    // cancellation
public void Add_Should_Return_Correct_Sum(int a, int b, int expected)
{
    (a + b).Should().Be(expected);
}
```

#### Flow

Continue one coherent flow when assertions share container initialization, migrations and service registration. This avoids repeating setup. Keep structurally different behaviors separate.

**Reference**: [QAContextTagTests.cs](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Test.Integration/Tests/Sample/Infra/QA/QAContextTagTests.cs) validates IDs, JSON model queries, date filters and materialization with shared setup.

#### Guidelines

- Put the expected result last among explicit row values so each row states its expectation.
- Name the behavior under test rather than one input case.
- Comment inline values only when their meaning is unclear.
- Extract shared setup into private helpers when it improves readability.
- Omit values that AutoFixture/NSubstitute can generate.
- Omit the context parameter when unused.
- **Don't consolidate when** test bodies differ structurally or separate failure messages aid debugging more than parameterization


## DebugOnly Tests

`[FactDebuggerOnly]` and `[TheoryDebuggerOnly]` skip tests unless a debugger is attached. Debug or Release build configuration does not decide whether they run.

## DI Health Validation

`ValidateServicesAsync()` resolves attribute-registered services and runs their configured validation. Register the owning module first. The manually registered QuickStart model is not an attribute-registration example.

Validation returns without checking services when `DrnDevelopmentSettings:SkipValidation` is true. `DrnTestContextUnit` also accepts an optional `ignore` predicate for selected lifetime attributes.

```csharp
[Theory]
[DataInline]
public async Task Dependency_Injection_Should_Be_Healthy(DrnTestContext context)
{
    context.ServiceCollection.AddSampleInfraServices();
    await context.ContainerContext.Postgres.ApplyMigrationsAsync();
    await context.ValidateServicesAsync();
}
```

## JSON Utilities

`JsonObjectExtensions` checks object round-trip equivalence using the default `System.Text.Json` options.
It does not verify an API's JSON wire shape or production serializer configuration.

### ValidateObjectSerialization

The example supplies a DTO through AutoFixture, then checks serialization and deserialization:

```csharp
[Theory]
[DataInlineUnit]
public void Contract_Should_RoundTrip_Successfully(MyContractDto dto)
{
    // AutoFixture fills dto, then we verify round-trip
    dto.ValidateObjectSerialization();
}

public record MyContractDto(Guid Id, string Name);
```

## FlurlHttpTest Integration

`DrnTestContext` provides built-in support for mocking requests made through
[Flurl.Http](https://flurl.dev/docs/testable-http/). It does not intercept arbitrary `HttpClient` or
`IHttpClientFactory` traffic.

### Basic Usage

The following examples assume your application defines `IExternalApiClient` and `ExternalApiClient`, with a Flurl-based `GetStatusAsync()` method. Its response has a `Status` property. Register that application service before resolving it.

```csharp
[Theory]
[DataInline]
public async Task External_API_Should_Be_Mocked(DrnTestContext context)
{
    // Setup mock response
    context.FlurlHttpTest.RespondWith("{ \"status\": \"ok\" }", 200);
    
    context.ServiceCollection.AddSingleton<IExternalApiClient, ExternalApiClient>();
    var client = context.GetRequiredService<IExternalApiClient>();
    
    var result = await client.GetStatusAsync();
    
    result.Status.Should().Be("ok");
    
    // Verify the request was made
    context.FlurlHttpTest.ShouldHaveCalled("https://api.example.com/status")
        .WithVerb(HttpMethod.Get)
        .Times(1);
}
```

### Simulating Failures

```csharp
[Theory]
[DataInline]
public async Task Service_Should_Handle_API_Failure(DrnTestContext context)
{
    // Simulate server error
    context.FlurlHttpTest.RespondWith(status: 500);
    
    context.ServiceCollection.AddSingleton<IExternalApiClient, ExternalApiClient>();
    var client = context.GetRequiredService<IExternalApiClient>();
    
    var act = async () => await client.GetStatusAsync();
    
    await act.Should().ThrowAsync<FlurlHttpException>();
}
```

### Sequential Responses

```csharp
context.FlurlHttpTest
    .RespondWith(status: 503)
    .RespondWith("{ \"status\": \"ok\" }", 200);
```

This queues a failure followed by success. Invoke your application's retry operation, assert its result, and verify the call count. Queuing responses does not implement or exercise retry logic by itself.

## Providers

For context-assisted lookup, the test-local directory is derived from the test type's namespace relative to its assembly name, under the assembly output directory. It is not read from the source file's physical location. Keep namespaces, folders and copied files aligned.

| Lookup order | Settings | Data |
|---|---|---|
| 1 | File in the test-local directory | File in the test-local directory |
| 2 | Test-local `Settings/` | Test-local `Data/` |
| 3 | Current working directory's `Settings/` | Current working directory's `Data/` |

Copy fixture files to output as shown in the [project example](#example-test-project-csproj-file). These are selected-directory lookups, not a recursive search through parent folders.

### RazorPageForm

Use `DRN.Framework.Testing.Providers.RazorPageForm` with a cookie-aware test client and automatic redirects disabled. Use the same client for the GET and POST so the antiforgery cookie stays with its token.

```csharp
using var client = await context.ApplicationContext.CreateClientAsync<SampleProgram>(
    clientOptions: new() { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });
var cancellation = TestContext.Current.CancellationToken;
const string path = "/User/ForgotPassword";
var html = await client.GetStringAsync(path, cancellation);
var form = RazorPageForm.ReadForm(html, "name=\"Email\"");
var token = RazorPageForm.ReadAntiforgeryToken(form.Body);
var fields = new Dictionary<string, string> { ["Email"] = "reader@example.test" };
using var response = await RazorPageForm.PostAsync(client, path, fields, token, cancellation);
response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
```

`ReadForm` requires one form with the exact marker in its body. Markup inside quoted attributes, comments and textareas does not define forms or token inputs. `Attributes` and `Body` contain raw markup. Keep them, tokens and credential-bearing URLs out of diagnostics. These helpers target standard server-rendered Razor markup. Use browser tests for JavaScript, focus and live DOM changes.

Omit the token from `PostAsync` to GET the same path and use its first hidden `__RequestVerificationToken`. Supply a token explicitly for a different handler, a specific form or a rejection test. The helper replaces any token field in the URL-encoded submission and leaves the input collection untouched. Both requests must use the client's origin. For multipart requests, call `GetAntiforgeryTokenAsync` separately and include the token in your own content. Its optional `configureHeaders` callback applies to that GET only.

### IdentityManagerSubstitutes

Use these factories for unit tests of code that calls ASP.NET Core Identity managers. Configure the expected results explicitly.

```csharp
using Microsoft.AspNetCore.Identity;
using NSubstitute;
using static DRN.Framework.Testing.Providers.IdentityManagerSubstitutes;

using var users = CreateUserManager<IdentityUser>();
var signIn = CreateSignInManager(users);
var user = new IdentityUser();
signIn.CanSignInAsync(user).Returns(false);
```

Each call to `CreateUserManager<TUser>()` creates a fresh store substitute and options. Pass `store` or `options` to supply your own. Its service provider resolves only the store. The sign-in manager uses separate default options.

When Identity options reference registered token providers, use `CreateUserManagerFromServices<TUser>(scope.ServiceProvider)`. Identity resolves these providers during construction. Register the test store and Identity services together and keep the scope alive until you dispose the manager. Use a hosted test for real authentication or persistence.

### IdentityTicket

Use `IdentityTicket.CookieHeader` for client-side application tickets. The configured cookie manager handles naming and chunking. The default request uses HTTPS at the application root. Match the target request with `pathBase` and `scheme` when testing a forwarded prefix or HTTP. For example, use `IdentityTicket.CookieHeader(options, ticket, pathBase: "/gateway", scheme: "http")`.

The helper preserves a valid session start in the ticket properties. Otherwise it records the issue time or the configured clock before protecting the ticket. If `SessionStore` is configured, the helper throws `ConfigurationException`. Use `SignInAsync` to issue a server-backed session. Treat the header as a credential and keep it out of logs.

```csharp
using DRN.Framework.Testing.Providers;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

var options = application.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
    .Get(IdentityConstants.ApplicationScheme);
request.Headers.Add("Cookie", IdentityTicket.CookieHeader(options, ticket));
```

### IdentityMailWorker

Call `IdentityMailWorker.StopAndDrainAsync` after the final request that queues Identity mail. It permanently closes the queue and waits for the started worker to finish. Other hosted services keep running.

```csharp
using DRN.Framework.Testing.Providers;
using Xunit;

await IdentityMailWorker.StopAndDrainAsync(application.Services, TestContext.Current.CancellationToken);
```

Verify successful delivery separately. A sender that exceeds the delivery timeout can still be running when the worker stops. In timeout tests, wait for the sender to finish before asserting final message counts or disposing its dependencies.

An already canceled token leaves the queue open. Cancellation during shutdown can interrupt delivery and leaves the queue closed.

### SettingsProvider

`SettingsProvider.Development()` creates disposable settings with Environment `Development`, AppId `0`, and AppInstanceId `0`, without a settings file. `Development<TApp>()` uses `TApp.AppId`, where `TApp : IAppId`.

```csharp
using DRN.Framework.SharedKernel.Domain;
using DRN.Framework.Testing.Providers;

using var settings = SettingsProvider.Development<TestApp>(
    new { ApplicationName = "MyTestApplication" });
```

Both accept optional `params object[] settings`, applied through `AddObjectToJsonConfiguration` after the defaults. Later values override matching keys; AppId must match the selected partition. The example uses TestApp's AppId `127` and default AppInstanceId `0`.

Use `DevelopmentWithNexusSettings(nexusSettings, ...)` to supply an explicit `NexusAppSettings` object for AppId `0`, or `DevelopmentWithNexusSettings<TApp>(nexusSettings, ...)` for `TApp.AppId`. These factories support custom test key rings and instance settings. Later settings override matching keys, but the final AppId must match the selected partition. Dispose the returned settings after use.

For file-based settings, `SettingsProvider` uses the global `Settings/` folder unless a directory is supplied. The default base name is `settings`, passed to `AddDrnSettings`. Supply a base name without `.json` to `GetConfiguration`, `GetAppSettings` or context configuration methods. `GetSettingsPath` and `GetSettingsData` also accept the extension.

These examples assume `settings.json` contains `AllowedHosts`, `Bar` and the `Foo` connection string, and `secondaryAppSettings.json` contains the alternate values shown:
```csharp
    [Fact]
    public void SettingsProvider_Should_Return_IAppSettings_Instance()
    {
        var appSettings = SettingsProvider.GetAppSettings();

        appSettings.GetRequiredSection("AllowedHosts").Value.Should().Be("*");
        appSettings.TryGetSection("Bar", out _).Should().BeTrue();
        appSettings.TryGetSection("Foo", out _).Should().BeFalse();
        appSettings.GetRequiredConnectionString("Foo").Should().Be("Bar");
        appSettings.TryGetConnectionString("Bar", out _).Should().BeFalse();
    }

    [Fact]
    public void SettingsProvider_Should_Return_IConfiguration_Instance()
    {
        var configuration = SettingsProvider.GetConfiguration("secondaryAppSettings");

        configuration.GetRequiredSection("AllowedHosts").Value.Should().Be("*");
        configuration.GetSection("Foo").Exists().Should().BeTrue();
        configuration.GetSection("Bar").Exists().Should().BeFalse();
        configuration.GetConnectionString("Bar").Should().Be("Foo");
    }
```

### DataProvider

Without an explicit directory, `DataProvider` uses the global `Data/` folder. Include the file extension. `DataProviderResult` exposes `Data`, `DataExists` and path details; a missing file produces null data and `DataExists = false`.

For `Data/Test.txt` containing `Foo`:

```csharp
    [Fact]
    public void DataProvider_Should_Return_Data_From_Test_File()
    {
        DataProvider.Get("Test.txt").Data.Should().Be("Foo");
    }
```

Use the context for test-local fixtures. These rows assume the named files contain the expected text:

```csharp
[Theory]
[DataInlineUnit("data.txt", "Atatürk")]
[DataInlineUnit("alternateData.txt", "Father of Turks")]
public void Test_Local_Data_Should_Match(
    DrnTestContextUnit context, string path, string expected)
{
    context.GetData(path).Data.Should().Be(expected);
}
```

### CredentialsProvider

`GenerateCredentials()` creates a new test username and a 12-character password. `CredentialsProvider.Credentials` caches one generated pair. `TestUserCredentials.EmailAddress` uses the generated username at `example.com`.

```csharp
    [Fact]
    public void CredentialsProvider_Should_Generate_Test_User()
    {
        var credentials = CredentialsProvider.GenerateCredentials();
        credentials.Username.Should().StartWith("testuser_");
        credentials.Password.Length.Should().BeGreaterThanOrEqualTo(12);
    }
```

### xUnit Runner Configuration

Use an optional `xunit.runner.json` to configure xUnit diagnostics and parallelization. Copy it to output:

```json
{
  "$schema": "https://xunit.net/schema/current/xunit.runner.schema.json",
  "diagnosticMessages": true,
  "parallelizeAssembly": true,
  "parallelizeTestCollections": true
}
```

### MTP Execution

Run each test project as an executable with Microsoft Testing Platform (MTP). Keep hosted entry points in a [support assembly](#multi-program-test-support-assemblies).

## Example Test Project .csproj File

Use the .NET 11 SDK and the xUnit MTP runner. Reference the applications you test.

```xml
<Project Sdk="Microsoft.NET.Sdk">

    <PropertyGroup>
        <TargetFramework>net11.0</TargetFramework>
        <ImplicitUsings>enable</ImplicitUsings>
        <Nullable>enable</Nullable>
        <IsPackable>false</IsPackable>
        <IsTestProject>true</IsTestProject>
        <OutputType>Exe</OutputType>
        <UseMicrosoftTestingPlatformRunner>true</UseMicrosoftTestingPlatformRunner>
    </PropertyGroup>

    <ItemGroup>
        <PackageReference Include="DRN.Framework.Testing" Version="0.11.0" />
        <PackageReference Include="xunit.v3.mtp-v2" Version="4.0.4" />
    </ItemGroup>

    <ItemGroup>
        <None Update="Settings\settings.json">
            <CopyToOutputDirectory>Always</CopyToOutputDirectory>
        </None>
        <None Update="Data\Test.txt">
            <CopyToOutputDirectory>Always</CopyToOutputDirectory>
        </None>
        <None Update="Settings\secondaryAppSettings.json">
          <CopyToOutputDirectory>Always</CopyToOutputDirectory>
        </None>
        <None Update="xunit.runner.json">
            <CopyToOutputDirectory>Always</CopyToOutputDirectory>
        </None>
    </ItemGroup>

</Project>
```

### Test settings

Create `Settings/settings.json` in the test project. The [project example](#example-test-project-csproj-file) copies it to the output directory. Both test contexts load their own configuration, even when the web project already has `appsettings.json`.

```json
{
  "Environment": "Development",
  "NexusAppSettings": {
    "AppId": 0,
    "AppInstanceId": 0
  }
}
```

Set `Environment` in the base settings or through an environment variable. The context selects it before applying `AddToConfiguration` overrides. Use the application's partition ID and an instance ID appropriate for the test when resolving `IAppSettings`.

`SampleProgram` also validates SMTP at startup. For the weather forecast example, copy the `Smtp` section from the [integration test settings](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Test.Integration/Settings/settings.json). Its `smtp.invalid` host cannot deliver mail. For delivery tests, start [Mailpit](#mailpit-inbox) before creating the client.

## Test Snippet

**dtt** snippet for creating tests with a test context.
```csharp
[Theory]
[DataInline]
public async Task $name$(DrnTestContext context)
{
    $END$
}
```

## Testing Guide and DTT Approach

DTT (Duran's Testing Technique) is a **context-oriented testing** approach developed to make testing a natural part of software development. Instead of scattering setup across fixtures, factories, and lifecycle hooks, DTT places a single test context at the center of the test. The context adapts to the test's scope. It is lightweight for unit tests (`DrnTestContextUnit`), full-stack for integration tests (`DrnTestContext`).

DTT is built upon two core ideas:

* Writing unit or integration tests and supplying their settings and data should be as easy, effective, and encouraging as possible.
* Tests should reflect actual usage.

`DrnTestContext` supports these goals by:

- tracking test metadata and providing settings and data by convention;
- managing service registration, resolution, and validation;
- coordinating external dependencies through `ContainerContext`;
- hosting applications through `ApplicationContext`.

The context is opt-in: declare it as a parameter when the test needs it, omit it for pure logic tests that require no context. Data attributes inject the context only when the method signature requests it.

The test context supports the following integration-testing approaches:

1. Data attributes can supply NSubstitute mocks, which context-managed service resolution uses by default.
2. Test containers can be used as actual dependencies instead of mocking them.
3. With FactDebuggerOnly and TheoryDebuggerOnly attributes, cautiously written tests can use real databases and dependencies to debug production usage.

### Setup Responsibilities

| Responsibility | Manual setup | DTT equivalent and example |
|---|---|---|
| Row data and mocks | Create values and `Substitute.For<T>()` instances | [Data attributes](#data-attributes) provide rows and missing parameters |
| DI | Register mocks, build and dispose a provider | [QuickStart](#quickstart-beginner) registers the module and resolves through the context |
| Settings and files | Locate files and build configuration | [Providers](#providers) use test-local and global conventions |
| Database | Start a container, set connections, apply migrations, own cleanup | [ContainerContext](#containercontext) binds registered contexts to shared or isolated PostgreSQL |
| Application | Configure a factory and coordinate dependency startup | [ApplicationContext](#applicationcontext) creates clients after binding dependencies |
| Lifecycle | Dispose providers, factories and temporary resources | Attribute-provided contexts own their setup and cleanup |

Keep assertions focused on behavior. Use [test consolidation](#test-consolidation) when rows or a shared integration flow remove duplicate setup without obscuring failures.

## Global Usings

```csharp
global using Xunit;
global using Xunit.v3;
global using AutoFixture;
global using AutoFixture.AutoNSubstitute;
global using AutoFixture.Xunit3;
global using AwesomeAssertions;
global using Flurl.Http;
global using NSubstitute;
global using Microsoft.AspNetCore.Hosting;
global using Microsoft.AspNetCore.Mvc.Testing;
global using Microsoft.EntityFrameworkCore;
global using Microsoft.Extensions.DependencyInjection;
global using Microsoft.Extensions.DependencyInjection.Extensions;
global using Microsoft.Extensions.Configuration;
global using DRN.Framework.Testing;
global using DRN.Framework.Testing.Contexts;
global using DRN.Framework.Testing.Contexts.Application;
global using DRN.Framework.Testing.Contexts.Postgres;
global using DRN.Framework.Testing.Contexts.RabbitMQ;
global using DRN.Framework.Testing.DataAttributes;
global using DRN.Framework.Testing.Extensions;
global using DRN.Framework.Testing.Providers;
global using DRN.Framework.Testing.TestAttributes;
global using DRN.Framework.Utils.Extensions;
global using DRN.Framework.Utils.Settings;
global using DRN.Framework.SharedKernel;
global using DRN.Framework.Utils.DependencyInjection;
global using Testcontainers.PostgreSql;
global using System.Net.Http.Json;
global using System.Reflection;
global using System.IO;
global using System.Linq;
global using System.Collections;
```

## Telemetry Opt-Out

Add the following to your shell profile (e.g., `~/.zshrc` or `~/.bashrc`) to opt out of telemetry:

```bash
# Opt out of .NET CLI telemetry
export DOTNET_CLI_TELEMETRY_OPTOUT=1

# Opt out of .NET Testing Platform telemetry
export TESTINGPLATFORM_TELEMETRY_OPTOUT=1
```

**References:**

- [.NET SDK Telemetry](https://learn.microsoft.com/en-us/dotnet/core/tools/telemetry)
- [Microsoft.Testing.Platform Telemetry](https://learn.microsoft.com/en-us/dotnet/core/testing/microsoft-testing-platform-telemetry)

---

## Related Packages

- [DRN.Framework.SharedKernel](https://www.nuget.org/packages/DRN.Framework.SharedKernel/) - Domain primitives and exceptions
- [DRN.Framework.Utils](https://www.nuget.org/packages/DRN.Framework.Utils/) - Configuration and DI utilities
- [DRN.Framework.EntityFramework](https://www.nuget.org/packages/DRN.Framework.EntityFramework/) - EF Core integration
- [DRN.Framework.Hosting](https://www.nuget.org/packages/DRN.Framework.Hosting/) - Web application hosting

For complete examples, see [Sample.Hosted](https://github.com/duranserkan/DRN-Project/tree/master/Sample.Hosted).

---

Documented with the assistance of [DiSC OS](https://github.com/duranserkan/DRN-Project/blob/develop/.agent/rules/DiSCOS.md)

---
**Semper Progressivus: Always Progressive**
