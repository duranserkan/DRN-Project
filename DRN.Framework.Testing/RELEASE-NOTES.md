Not every version includes changes, features or bug fixes. This project can increment version to keep consistency with other DRN.Framework projects.

## Version 0.11.0

### Breaking Changes

- Requires .NET 11.
- Await each application creation before starting another in the same test context. Overlapping creation throws `InvalidOperationException`. Existing applications can still run together.
- SharedKernel now checks test models for unclassified properties. Mark personal data with `[Personal]` and secrets with `[Sensitive]`. DRN scoped logs redact test credentials and container connection strings.
- The default PostgreSQL image is now `19.0-alpine3.25`. Recreate disposable PostgreSQL 18 containers when using `Reuse = true`. To keep existing data, [migrate the cluster](https://github.com/duranserkan/DRN-Project/blob/master/Docker/README.md#existing-data-and-migration) before reusing its storage.

### New Features

- Use `RazorPageForm` to select a rendered form, read its ASP.NET Core antiforgery token and post URL-encoded fields through the same HTTP client. Markup inside quoted attributes, HTML comments and textareas cannot close a form or supply a token.
- Use `IdentityManagerSubstitutes` to create ASP.NET Core Identity user and sign-in manager substitutes for unit tests. Supply a store or user options directly, or use `CreateUserManagerFromServices<TUser>(scope.ServiceProvider)` for registered token providers.
- Create client-side request cookies with `IdentityTicket.CookieHeader`. It preserves the DRN session start and uses the configured cookie manager for prefixes and chunks.
- Use `IdentityMailWorker.StopAndDrainAsync` after the last mail request to close the Identity queue and wait for the worker without stopping the host. Timed-out senders can outlive the worker.
- Share a PostgreSQL container across tests with `ContainerContext.Postgres.Shared.ApplyMigrationsAsync("orders")` or `ContainerContext.BindExternalDependenciesAsync("orders")`. Each key keeps its container and migration history for the test run. Bindings on one test context run in sequence. If container construction fails, retry the same key with corrected settings. Existing calls use `PostgresSharedContext.DefaultKey`.
- Start an isolated Mailpit inbox with `ContainerContext.Mailpit.StartAsync()`. The default image is pinned to `v1.35.1`. Use `WaitForMessageAsync` to wait for delivery, then read or clear messages. Development hosts can reuse an inbox through `LaunchExternalDependenciesAsync`.

### Changed

- RabbitMQ now defaults to `4.4.2-management-alpine`.
- Blank image names and tags use the defaults in effect when you created the settings. PostgreSQL clones retain the original image pin. Invalid digests fail before launch.

### Bug Fixes

- Generated substitutes respect the effective unkeyed registration mode and lifetime, including manual registrations and DRN utility defaults. Rebuilding a provider picks up new registrations without duplicating substitutes or changing keyed services.
- Hosted tests can bind database connections before startup checks resolve services such as Identity stores. Creating the factory no longer starts hosted services. Startup failures surface when the host starts.
- Shared and isolated PostgreSQL containers retry startup once with a fresh container when Docker assigns a busy host port. This applies only to unnamed containers with reuse disabled.
- Failed application creation restores prior service registrations, including when automatic binding or startup fails. The failed factory and its routes are removed immediately. Context disposal retries failed cleanup.
- `CreateApplication` uses the factory's content root or `UseContentRoot`/`UseWebRoot` overrides. Discovery and secondary program startup use `NullFileProvider` for missing web roots. Native startup of the default entry point can create the directory. Host configurators see `TemporaryApplication=true` during discovery and current test settings at startup. Secondary programs apply app configuration before service registration in both phases.

## Version 0.10.0

### Breaking Changes

*   **Client Creation**: `ApplicationContext.CreateClientAsync<TEntryPoint>` now takes `bool https = false` first; use named `outputHelper` and `clientOptions` arguments for formerly positional calls, or prepend `false`. `https: true` selects an HTTPS localhost address. Caller-provided options take precedence and are no longer modified; absent options default to HTTP localhost.
*   **Application Test Contexts**: Moved `ApplicationContext`, `DrnWebApplicationFactory<TEntryPoint>`, and `TestOutputTarget` to `DRN.Framework.Testing.Contexts.Application`. Update imports and recompile. Entry points must satisfy `TEntryPoint : DrnProgramBase<TEntryPoint>, IDrnProgram, new()`.

### New Features

*   **Development Settings**: `SettingsProvider.Development(...)` for AppId 0 and `Development<TApp>(...)` for a declared partition replace Utils' `AppSettings.Development(...)`. Both default AppInstanceId to 0, accept ordered overrides, reject conflicting AppIds, and return disposable `AppSettings`. `DevelopmentWithNexusSettings(...)` and `DevelopmentWithNexusSettings<TApp>(...)` support custom `NexusAppSettings` configurations with partition validation.
*   **Multi-Application Hosting and Routing**: One `ApplicationContext` can host applications concurrently, including programs in the same assembly. Use `ApplicationContextRouterHandler`, `CreateClientForServiceAsync<TEntryPoint>("service-alias")`, and `MapAddress<TEntryPoint>("address")` for in-memory calls between them. Addresses can also come from application configuration.

### Security

*   **Container Defaults**: Default PostgreSQL and RabbitMQ images are pinned by digest. Custom image/version overrides do not inherit the default digest; supply `Digest` to pin custom images.

## Version 0.9.8

Dependencies upgraded to dotnet 10.0.11

### Bug Fixes

*   **Application Host Disposal Retry**: Host shutdown now preserves both stop and disposal failures while retrying disposal without rerunning a failed stop operation.

## Version 0.9.7

### Breaking Changes

*   **ApplicationContext Logging API**: `ApplicationContext.LogToTestOutput` is no longer public. Application creation now resolves test-output logging automatically; the existing optional helper parameters remain compatibility overrides.
*   **Temporary Factory State**: `DrnWebApplicationFactory<TEntryPoint>.Temporary` is no longer public; temporary-factory state is now framework-owned implementation detail.
*   **TestOutputTarget Constructor**: `TestOutputTarget` now accepts an optional test name. Source callers remain compatible through the optional parameter, but existing compiled callers must recompile for the new constructor signature.

### Changed

*   **Test Output Log Identity**: Application test-output log boundaries now include the declaring test type and method name.
*   **Automatic xUnit v3 Test Output**: `ApplicationContext` now resolves `Xunit.TestContext.Current.TestOutputHelper` once per application and captures it in that factory's logging configuration. Resolution occurs only while a debugger is attached, null ambient output keeps logging disabled, direct `CreateApplication` calls participate, and existing optional helper arguments remain explicit compatibility overrides.
*   **Testing Dependencies**: Upgraded AwesomeAssertions to 9.5.0, NSubstitute to 6.0.0, and `xunit.v3.extensibility.core` to 4.0.0-pre.154. Removed explicit legacy `System.Net.Http` and `System.Text.RegularExpressions` package overrides.

### Bug Fixes

*   **Host Configuration Timing**: `ApplicationContext` now invokes caller `webHostConfigurator` delegates prior to DRN service-collection capture and substitution replacement, ensuring caller-registered `DbContext` services are captured for migration binding and interface substitutes apply consistently.
*   **Data Provider Path Resolution**: `DataProvider.GetDataPath` now uses pre-computed `TestDataDirectory` directly when resolving custom data folder paths, preventing path duplication (`folder/folder/Data`) and ensuring local fixture files take precedence over global fallbacks.
*   **Parallel Application Log Isolation**: `ApplicationContext` now clears logging providers for its temporary discovery host as well as the real test host, preventing parallel test lifecycle records from spilling into and interleaving on shared CI runner output.
*   **Temporary Discovery Host Disposal**: `ApplicationContext` now disposes its temporary discovery factory and any partially built host when host discovery fails.
*   **Derived Application Configuration Replay**: Derived `WebApplicationFactory` instances now reuse the context-owned configuration captured by their parent factory, preventing active host configuration sections from being flattened into invalid command-line overrides during startup.
*   **Application Service-Provider Ownership**: `DrnTestContext` now keeps its bootstrap providers separate from factory-owned host services, allowing isolated sequential application/client creation with current configuration, recovering from context-provider disposal failures, retaining failed factory shutdowns for disposal retry, and ensuring the active host and remaining context-owned providers are disposed by their owners in factory-first order.
*   **PostgreSQL Test-Session Lifetime**: Test-managed Postgres connection strings now disable Npgsql pooling, preventing parallel application hosts and delayed multi-row theories from retaining idle database sessions until factory disposal and exhausting PostgreSQL's client limit.
*   **Theory Row Metadata Preservation**: `DataInline*`, `DataMember*`, and `DataSelf*` now preserve xUnit row controls after AutoFixture reconstruction. Member-source row metadata overrides outer attributes, missing values inherit through the generated row and `[Theory]`, conditional skip settings move with their skip reason, and traits combine case-insensitively.

## Version 0.9.6

### New Features

*   **Test-Scoped Temp Paths**: `MethodContext` now owns `GetTempPath()` for created, method-scoped temporary directories under `AppConstants.TempPath`; `DrnTestContext` and `DrnTestContextUnit` expose convenience delegates.

### Changed

*   **Testcontainers Image Defaults**: Updated the PostgreSQL default to `18.4-alpine3.24` and the RabbitMQ default to `4.3.2-management-alpine`.

### Bug Fixes

*   **Unit Test Temp Isolation**: `DrnTestContextUnit` now enables the DRN test-environment flag during construction, preventing `IAppData` initialization in parallel unit tests from recreating the shared temp root and deleting active method-scoped directories.
*   **Temporary Path Disposal Protection**: `MethodContext.GetTempPath` now throws `ObjectDisposedException` if called after context disposal, preventing the leakage of temporary folders recreated after disposal.
*   **FlurlHttpTest Internal Lazy Access**: Exposed `FlurlHttpTestLazy` internally to prevent brittle reflection on private members during test validation.
*   **Robust Disposal Cleanup**: `DrnTestContext` and `DrnTestContextUnit` now aggregate cleanup exceptions, remain idempotent after disposal failures, and continue temporary folder cleanup even when other owned resources fail to dispose.

## Version 0.9.5

### Changed

*   **PostgreSQL Testcontainers Default**: `PostgresContainerSettings.DefaultVersion` now uses `18.4-alpine3.23`.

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

*   **DrnTestContext & DTT**
    *   **Full Integration Context**: `DrnTestContext` provides `ServiceCollection`, `ServiceProvider`, `Configuration`, and `FlurlHttpTest`.
    *   **Auto-Registration**: Automatically adds `DrnUtils` and executes `[StartupJob]`s for one-time setups.
    *   **Method Context**: Captures metadata for folder-based settings resolution.
    *   **DI Validation**: `ValidateServicesAsync()` for verifying service collection health and identifying missing dependencies early.
    *   **Lightweight Unit Context**: `DrnTestContextUnit` for pure unit tests without container overhead.
*   **Container Orchestration**
    *   **ContainerContext**: Integrated PostgreSQL Testcontainer binding for registered `DrnContext`s; RabbitMQ is available through an explicit opt-in helper.
    *   **Auto-Wiring**: Scans for `DrnContext`s, creates PostgreSQL containers, applies migrations, and injects connection strings automatically.
    *   **Modes**: Supports shared containers (fast) or `.Isolated` containers (independent data).
    *   **Rapid Prototyping**: `EnsureDatabaseAsync` for schema generation without migrations.
*   **Application Integration**
    *   **ApplicationContext**: Deep integration with `WebApplicationFactory`.
    *   **Helpers**: `CreateClientAsync` (starts app + migrations + auth client), `CreateApplicationAndBindDependenciesAsync`, `LogToTestOutput`.
*   **Local Development Experience**
    *   **Infrastructure Management**: `LaunchExternalDependenciesAsync` for `WebApplicationBuilder` to automatically start PostgreSQL containers when `IsDevelopmentEnvironment` is true; RabbitMQ tests call `RabbitMQContext.StartAsync()` explicitly.
*   **Data Attributes (Auto-Mocking)**
    *   **DataInline**: Replaces `[InlineData]`. Auto-mocks interfaces (NSubstitute), fills missing params (AutoFixture), provides `DrnTestContext`.
    *   **DataMember**: Replaces `[MemberData]`. Source data from properties with auto-mocking support.
    *   **DataSelf**: Self-contained test data classes inheriting `DataSelfAttribute` (using `AddRow`).
    *   **Debugger Attributes**: `[FactDebuggerOnly]` and `[TheoryDebuggerOnly]` for running tests only during debugging sessions.
*   **Providers & Utilities**
    *   **SettingsProvider**: Loads `settings.json` and overrides from `Settings/` folder or test-local folder.
    *   **DataProvider**: Loads test data files (e.g., `.json`, `.txt`) from `Data/` folder or test-local folder.
    *   **CredentialsProvider**: Generates unique, consistent usernames/passwords for test authentication.
    *   **JSON Utilities**: `ValidateObjectSerialization<T>()` for one-line JSON round-trip contract verification.

---

Documented with the assistance of [DiSC OS](https://github.com/duranserkan/DRN-Project/blob/develop/.agent/rules/DiSCOS.md)

---
**Semper Progressivus: Always Progressive**
