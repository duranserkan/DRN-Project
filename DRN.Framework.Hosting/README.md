[![master](https://github.com/duranserkan/DRN-Project/actions/workflows/master.yml/badge.svg?branch=master)](https://github.com/duranserkan/DRN-Project/actions/workflows/master.yml)
[![develop](https://github.com/duranserkan/DRN-Project/actions/workflows/develop.yml/badge.svg?branch=develop)](https://github.com/duranserkan/DRN-Project/actions/workflows/develop.yml)
[![Quality Gate Status](https://sonarcloud.io/api/project_badges/measure?project=duranserkan_DRN-Project&metric=alert_status)](https://sonarcloud.io/summary/new_code?id=duranserkan_DRN-Project)

[![Security Rating](https://sonarcloud.io/api/project_badges/measure?project=duranserkan_DRN-Project&metric=security_rating)](https://sonarcloud.io/summary/new_code?id=duranserkan_DRN-Project)
[![Maintainability Rating](https://sonarcloud.io/api/project_badges/measure?project=duranserkan_DRN-Project&metric=sqale_rating)](https://sonarcloud.io/summary/new_code?id=duranserkan_DRN-Project)
[![Reliability Rating](https://sonarcloud.io/api/project_badges/measure?project=duranserkan_DRN-Project&metric=reliability_rating)](https://sonarcloud.io/summary/new_code?id=duranserkan_DRN-Project)
[![Vulnerabilities](https://sonarcloud.io/api/project_badges/measure?project=duranserkan_DRN-Project&metric=vulnerabilities)](https://sonarcloud.io/summary/new_code?id=duranserkan_DRN-Project)
[![Bugs](https://sonarcloud.io/api/project_badges/measure?project=duranserkan_DRN-Project&metric=bugs)](https://sonarcloud.io/summary/new_code?id=duranserkan_DRN-Project)
[![Lines of Code](https://sonarcloud.io/api/project_badges/measure?project=duranserkan_DRN-Project&metric=ncloc)](https://sonarcloud.io/summary/new_code?id=duranserkan_DRN-Project)

# DRN.Framework.Hosting

> Application shell for DRN web applications with security-first design, structured lifecycle, and type-safe routing.

## TL;DR

- **Security defaults**: `DrnDefaults` enforces MFA, nonce-based script CSP, and HSTS outside Development.
- **Startup**: `DrnProgramBase` provides hooks for registration, middleware, and validation.
- **Routing**: Typed controller endpoint accessors bind to mapped routes; page accessors generate Razor paths.
- **Local infrastructure**: `DRN.Framework.Testing` provides opt-in Postgres provisioning.
- **Frontend**: Razor TagHelpers handle Vite manifests, CSP nonces, and HTMX CSRF headers.

Use the `Hosted` layer for application entry points. The seven DDD project layers are `Application`, `Domain`, `Contract`, `Utils`, `Hosted`, `Infra` and `SharedKernel`. For example, `DRN.Nexus.Hosted.Orders` hosts the Orders module for the `DRN.Nexus` organization alias and uses that exact project name as its root namespace. A host can also omit the module, as in `Sample.Hosted`. Projects without a recognized layer skip this naming rule. See the [project conventions](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.SharedKernel/CONVENTIONS.md#project-identity-by-convention).

## Table of Contents

- [QuickStart: Beginner](#quickstart-beginner)
- [QuickStart: Advanced](#quickstart-advanced)
- [Lifecycle & Execution Flow](#lifecycle--execution-flow)
- [DrnProgramBase Deep Dive](#drnprogrambase-deep-dive)
- [Configuration](#configuration)
- [Security Features](#security-features)
- [Source-Known Controllers](#source-known-controllers)
- [Endpoint Management](#endpoint-management)
- [Razor TagHelpers](#razor-taghelpers)
- [Developer Diagnostics](#developer-diagnostics)
- [Browser Error Reports](#browser-error-reports)
- [API Failure Responses](#api-failure-responses)
- [Modern HTTP Standards](#modern-http-standards)
- [Static Asset Compression](#static-asset-compression)
- [Local Development](#local-development-infrastructure)
- [Hosting Utilities](#hosting-utilities)
- [Global Usings](#global-usings)
- [Related Packages](#related-packages)

---

## QuickStart: Beginner

Use a .NET 11 web project with a `DRN.Framework.Hosting` package reference. Inherit from `DrnProgramBase<TProgram>` and register application services. Configure `Environment`, `NexusAppSettings:AppId`, `NexusAppSettings:AppInstanceId`, and `NLog` before calling `RunAsync`; see [Configuration](#configuration).

```csharp
using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.Hosting.HealthCheck;
using DRN.Framework.Utils.DependencyInjection;
using DRN.Framework.Utils.Logging;
using DRN.Framework.Utils.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;

namespace Sample.Hosted;

public class Program : DrnProgramBase<Program>, IDrnProgram
{
    public static async Task Main(string[] args) => await RunAsync(args);

    protected override Task AddServicesAsync(
        WebApplicationBuilder builder,
        IAppSettings appSettings,
        IScopedLog scopedLog)
    {
        builder.Services.AddServicesWithAttributes();
        return Task.CompletedTask;
    }
}

// WeatherForecastControllerBase supplies [AllowAnonymous] and [HttpGet].
[Route("[controller]")]
public class WeatherForecastController : WeatherForecastControllerBase;
```

## QuickStart: Advanced

Use `DRN.Framework.Testing` for integration tests that create the application pipeline and its configured database dependencies. Place tests using `DrnTestContext` in an integration test project.

```csharp
public class WeatherForecastTests
{
    [Theory, DataInline]
    public async Task WeatherForecast_Should_Return_Data(DrnTestContext context)
    {
        var client = await context.ApplicationContext.CreateClientAsync<Program>();
        var response = await client.GetAsync("WeatherForecast");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = await response.Content.ReadFromJsonAsync<IEnumerable<WeatherForecast>>();
        data.Should().NotBeEmpty();
    }
}
```

`ApplicationContext` automatically uses the active xUnit v3 output helper when each application is created, but only
while a debugger is attached to preserve the log privacy gate. Do not request `ITestOutputHelper` as a `[DataInline]`
theory parameter for application logging: AutoFixture supplies an interface substitute, not xUnit's runner-owned
helper.

## Lifecycle & Execution Flow

Use configuration hooks for services and options, pipeline hooks for middleware, and `DrnProgramActions` for startup integration. The diagram shows startup order; the [pipeline table](#2-pipeline-hooks-application-phase) lists the complete request sequence.

```mermaid
flowchart TD
    Start(["RunAsync: settings and bootstrap logging"])
    Start --> Time["Validate configured ID generation time"]
    Time --> Builder["ConfigureSwaggerOptions; create builder and load settings"]
    Builder --> Configure["ConfigureApplicationBuilder; AddServicesAsync"]
    Configure --> Callback["Optional configureBuilder callback"]
    Callback --> Created["ApplicationBuilderCreatedAsync"]
    Created --> Build["Build; ConfigureApplication"]
    Build --> Built["ApplicationBuiltAsync"]
    Built --> Validate["ValidateEndpoints; ValidateServicesAsync"]
    Validate --> Validated["ApplicationValidatedAsync"]
    Validated --> Temporary{"Temporary application?"}
    Temporary -->|"Yes"| Return(["Return without starting"])
    Temporary -->|"No"| Run["StartAsync; WaitForShutdownAsync"]
    Run --> Dispose(["Dispose application"])

    %% Phase and decision styles
    classDef step fill:#FFFFFF,stroke:#37474F,stroke-width:2px,color:#263238
    classDef decision fill:#FFE0B2,stroke:#E65100,stroke-width:3px,color:#263238
    class Start,Time,Builder,Configure,Callback,Created,Build,Built,Validate,Validated,Return,Run,Dispose step
    class Temporary decision
```

The four-argument `CreateApplicationAsync(args, appSettings, scopeLog, configureBuilder)` overload invokes its builder callback after `AddServicesAsync` and before `ApplicationBuilderCreatedAsync`. The three-argument overload omits that callback. Both return a configured application without starting it; `RunAsync` owns startup and shutdown.

Host creation validates Source-Known generation time before program/actions constructors and hooks. Read-only hosts, temporary applications, and `SkipValidation` do not bypass this check. The default minimum is `2026-09-09T00:00:00Z`; `SourceKnownIdSettings:MinimumUtc` can replace it with an earlier or later UTC value.

Optional `DefaultEpoch` changes the origin used by generation, decoding, and date filters; supplying it requires an explicit `MinimumUtc`. For example:

```json
{
  "SourceKnownIdSettings": {
    "DefaultEpoch": "2026-01-01T00:00:00Z",
    "MinimumUtc": "2026-09-09T00:00:00Z"
  }
}
```

Configure before startup or first ID/epoch use, including historical reads. Both values then freeze, even if the generation-time check fails. Keep the epoch unchanged across every service and restart using the dataset: IDs do not store their origin. See the [Utils time contract](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Utils/README.md#trusted-minimum-utc) for input formats, rounding, and historical reads.

Define at most one concrete `DrnProgramActions` subclass in the application assembly, with a public parameterless constructor. Its three callbacks run at the points shown above. See [local development](#local-development-infrastructure) for an example.

Temporary applications build and configure the request pipeline, then enter the service-validation phase, which honors `DrnDevelopmentSettings:SkipValidation`. They skip endpoint validation and endpoint-accessor population, and return before the host calls `StartAsync`.

## DrnProgramBase Deep Dive

Override these hooks to customize startup and request processing. Preserve base calls when extending defaults; replacing a hook makes the application responsible for the behavior it removes.

### 1. Configuration Hooks (Builder Phase)

These hooks register services or customize configuration. Options callbacks run when their options are created. Security-header callbacks run when the policy provider builds its policies.

| Category | Method | Purpose |
| :--- | :--- | :--- |
| **Builder** | `ConfigureApplicationBuilder` | Register hosting services and callbacks before `AddServicesAsync`. Call base to retain DRN wiring. |
| **Logging** | `ConfigureLoggingBuilder` | Clear default providers, apply logging configuration, and register NLog when its section exists. See [NLog](#nlog-logging) for bootstrap requirements. |
| **WebHost** | `ConfigureWebHostBuilder` | Configure Kestrel options (suppresses Server header, applies optional Kestrel section, registers static web assets). |
| **OpenAPI** | `ConfigureSwaggerOptions` | Customize Swagger UI title, version, and visibility settings. |
| **MVC** | `ConfigureMvcBuilder` | Add `ApplicationParts`, custom formatters, or MVC/Razor options. See [Razor Development](#razor-development). |
| **MVC** | `ConfigureMvcOptions` | Add global filters, conventions, or customize model binding. |
| **Auth** | `ConfigureAuthorizationOptions` | Define policies; both default and fallback policies require MFA. |
| **Security** | `ConfigureDefaultSecurityHeaders` | Define global headers (HSTS, CSP, FrameOptions). |
| **Security** | `ConfigureDefaultCsp` | Customize CSP directives (Script, Image, Style sources). |
| **Security** | `ConfigureDefaultCspBase` | Customize shared CSP directives such as base URI, form actions, and frame ancestors. |
| **Security** | `ConfigureSecurityHeaderPolicyBuilder` | Advanced conditional security policies (e.g., per-route CSP). |
| **Cookies** | `ConfigureCookiePolicy` | Set GDPR consent logic and security attributes for all cookies. |
| **Cookies** | `ConfigureCookieTempDataProvider` | Configure TempData cookie settings (HttpOnly, IsEssential). |
| **Pages** | `ConfigurePages` | Configure app-owned browser error pages (`BadRequestPage`, `NotFoundPage`, `ServerErrorPage`) and Swagger favicon via `DrnPageOptions`. |
| **Identity** | `ConfigureIdentityOptions` | Configure grouped `DrnIdentityOptions` (`RequireConfirmedEmail`, `EnableMfaPolicies`, `IdentityApiScheme`, `ConfigureIdentity`, `EmailConfirmation`, `Renewal`). Runs only when DRN Identity is registered (during `AddDrnIdentity` registration and options resolution). |
| **Infras.** | `ConfigureStaticFileOptions` | Customize static-file serving and public cache headers. |
| **Infras.** | `ConfigureForwardedHeadersOptions` | Configure proxy/load-balancer header forwarding. |
| **Infras.** | `ConfigureRequestLocalizationOptions` | Configure culture providers and supported cultures. |
| **Infras.** | `ConfigureHostFilteringOptions` | Configure allowed hosts for host header validation. |
| **Infras.** | `ConfigureResponseCachingOptions` | Set cache limits; defaults to a 16 MiB maximum body size and case-insensitive paths. |
| **Global** | `AddServicesAsync` | Required application service registration hook. |

### Razor Development

DRN uses Razor SDK build-time and publish-time compilation. For local `.cshtml` iteration, use IDE Hot Reload or `dotnet watch` instead of `Microsoft.AspNetCore.Mvc.Razor.RuntimeCompilation`; runtime compilation is obsolete in .NET 10 and disables Hot Reload.

References:

- [Razor runtime compilation is obsolete](https://learn.microsoft.com/en-us/aspnet/core/breaking-changes/10/razor-runtime-compilation-obsolete)
- [.NET Hot Reload support for ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/test/hot-reload)

### 2. Pipeline Hooks (Application Phase)

With `DrnDefaults`, `ConfigureApplication` installs the following sequence. Rows without a hook name are framework middleware between hooks.

| Order | Hook or middleware | Default behavior |
| :--- | :--- | :--- |
| 1 | `ConfigureApplicationPipelineStart` | Forwarded headers, host filtering, cookie policy, security headers, and HSTS outside Development. |
| 2 | `ConfigureApplicationPreScopeStart` | Response caching followed by static-file serving, including prebuilt Brotli assets. |
| 3 | `HttpScopeMiddleware` | Request scope, logging, buffering, exception handling, and response controls. |
| 4 | `ConfigureApplicationPostScopeStart` | Empty hook for middleware needing the request scope before routing. |
| 5 | `UseRouting` | Select the endpoint and its metadata. |
| 6 | `PreAuthRateLimitingMiddleware` | Pre-auth rules when rate limiting is enabled. |
| 7 | `ConfigureApplicationPreAuthentication` | Request localization when enabled. |
| 8 | `UseAuthentication`, then `ScopedUserMiddleware` | Authenticate and populate the scoped user. |
| 9 | `UseRateLimiter` | Post-auth rules and named policies when rate limiting is enabled. |
| 10 | `ConfigureApplicationPostAuthentication` | MFA exemption middleware, then MFA redirection middleware, each when configured. |
| 11 | `UseAuthorization` | Enforce endpoint authorization. |
| 12 | `ConfigureApplicationPostAuthorization` | Map Swagger and add its UI when enabled. |
| 13 | `MapApplicationEndpoints` | Map controllers and Razor Pages. Override to add other endpoints, such as hubs. |

Static files served at step 2 bypass the request scope, authentication, authorization, and rate limiting. Serve only public assets through this stage.

### 3. Verification Hooks

| Hook | Purpose |
| :--- | :--- |
| `ConfigureEndpointCollection` | Returns the program's typed endpoint singleton for startup binding. Defaults to no typed controller accessors. |
| `ValidateEndpoints` | Binds and validates controller endpoint accessors against mapped routes, records mapped page endpoints, and verifies any configured `DrnPageOptions` and `IdentityConfirmationOptions.ResultPage` Razor pages exist with assignable `PageModel` types. |
| `ValidateServicesAsync` | Scans the container for `[Attribute]` based registrations and ensures they are resolvable at startup via `ValidateServicesAddedByAttributesAsync`. |

For MFA hooks and examples, see [MFA](#mfa).

### 4. Properties

| Property | Default | Purpose |
|----------|---------|---------|
| `AppBuilderType` | `DrnDefaults` | `DrnDefaults` applies the complete DRN hosting and security pipeline. `Empty`, `Slim`, and `Default` are advanced opt-out modes; the application must configure its required services, middleware, and endpoints. |
| `DrnProgramSwaggerOptions` | (Object) | Toggles Swagger generation. Defaults to `IsDevelopmentEnvironment`. |
| `NLogOptions` | (Object) | Controls NLog bootstrapping (e.g., replace logger factory). |

Swagger serves OpenAPI 3.2 documents by default. If a client generator or validator requires 3.1, set `options.ConfigureSwaggerEndpointOptionsAction = endpoint => endpoint.OpenApiVersion = Microsoft.OpenApi.OpenApiSpecVersion.OpenApi3_1;` in `ConfigureSwaggerOptions`.

When `AddSwagger` is enabled, set `AddSwaggerUI = false` to expose only the OpenAPI document. `AddSwagger = false` disables both.

Swagger UI resolves its default document URL from the configured OpenAPI route and preserves deployment prefixes. An explicit URL list supplied through `ConfigureSwaggerUIOptionsAction` takes precedence.

The browser-tab title defaults to the API title and version, for example `DRN Sample (v1)`. Set `Title` to override it. Swagger UI preserves Swashbuckle's default caching behavior. `ConfigureSwaggerUIOptionsAction` can override `DocumentTitle`, `CacheLifetime` and the route prefix. Set `CacheLifetime = null` in that callback to disable UI caching explicitly. Prefixes accept nonempty segments of ASCII letters, digits, hyphens and underscores. Surrounding slashes are trimmed. Root mounts are rejected.

Set `DrnPageOptions.FaviconUrl` to a host-served application-root-relative image path, such as `/images/icon.svg`, to customize the Swagger UI tab icon. Deployment prefixes and nested UI routes are preserved. Remote URLs, query strings and traversal segments are rejected. Null keeps the default icon.

For controller actions that accept `[FromQuery] PaginationRequest` or `[FromQuery] PaginationResultInfo`, Swagger omits calculated fields and marks defaulted page size and cursor inputs as optional. Continuation requests retain their outer total-count fields. Both cursor ID descriptions explain when to supply the first and last IDs from the previous page. JSON bodies preserve required members. Result descriptions distinguish the returned page's outer IDs from the previous-page cursor in its request.

Hosting adds generic operation guidance for query and body pagination inputs and `PaginationResultModel<T>` responses. Query fields retain explicit prefixes, such as `previous.FirstId`. Body guidance uses the actual names of any query parameters, including renamed parameters. Existing endpoint descriptions are preserved before the shared guidance. Keep application-specific ceilings, ignored settings and jump limits in the controller's `EndpointDescription`. Hosting does not infer those policies from a parameter type or HTTP method.

DRN JSON APIs accept the full signed 64-bit range as JSON integers or decimal strings, including quoted small values such as `"42"`. DRN writes a number within JavaScript's safe integer range (inclusive) and a string outside it. Nullable values also allow JSON null, including controller parameters declared as `[FromBody] long?` in the generated request schema. Required validation metadata, such as `[Required]`, excludes null from those body schemas.

The default bearer security requirement excludes operations marked with `[AllowAnonymous]` on the action or controller.

`DrnProgramBase` also automatically registers the public `IEndpointAccessor` dependency-injection contract as a singleton. Consumers can inject `IEndpointAccessor` to query the endpoint collections (`Endpoints`, `ApiEndpoints`, `PageEndpoints`, and `PageEndpointByPaths`) populated by `ValidateEndpoints` before service validation (`ValidateServicesAsync`) runs.

### Swagger Access Outside Development

Override `ConfigureSwaggerOptions`, call base, then set `AddSwagger = true` and `AuthorizationPolicy` to an application-owned named policy. Register that policy with `RequireAuthenticatedUser()` and the appropriate administrative role. The default MFA enforcement also applies.

`AuthorizationPolicy` protects Swagger UI, its assets, and JSON/YAML documents, including a document route outside the UI prefix. When null, all documentation endpoints use the application's fallback authorization policy. Empty or whitespace policy names are rejected. The framework still enables Swagger only in Development by default.


## Configuration

Set `NexusAppSettings:AppId` and `NexusAppSettings:AppInstanceId` explicitly in every environment, including when either value is zero. AppId accepts 0 through 127 and must match the application's entity partition. AppInstanceId accepts 0 through 63. Assign distinct values to concurrent instances generating IDs for that application. Staging and Production require private `DrnAppFeatures:SeedKey` and Nexus keys. See [Utils configuration](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Utils/README.md#configuration) for key requirements.

### Layering

Later sources override earlier ones. Keep local connection strings in User Secrets rather than committed settings files.

1.  `appsettings.json`
2.  `appsettings.{Environment}.json`
3.  **User Secrets** when the application assembly can be loaded
4.  **Environment Variables** (`ASPNETCORE_`, `DOTNET_`, then unprefixed)
5.  **Mounted Directories** (default: `/appconfig`)
6.  **Command Line Arguments**

`Environment` is required and must be `Development`, `Staging`, or `Production`. Bootstrap resolves it from `appsettings.json`, environment variables, mounted settings, or command-line arguments before loading environment-specific settings or User Secrets. Missing, `NotDefined`, or unknown values fail startup with `ConfigurationException`.

### Host Filtering

`AllowedHosts` must be configured outside Development and cannot be `*`. Development may fall back to `*` for local convenience; production and staging should use explicit host names such as `example.com;api.example.com`.

### Reference Configurations

#### NLog (Logging)

Minimal NLog configuration for console output. Add and route a Graylog target if your deployment uses Graylog. Logging providers are cleared and NLog is added during host construction only when the `NLog` configuration section exists, while `RunAsync` still requires the section for bootstrap logging.

```json
{
  "NLog": {
    "throwConfigExceptions": true,
    "targets": {
      "async": true,
      "console": {
        "type": "Console",
        "layout": "${longdate}|${level:uppercase=true}|${logger}|${message} ${exception:format=tostring}"
      }
    },
    "rules": [
      { "logger": "*", "minLevel": "Info", "writeTo": "console" }
    ]
  }
}
```

#### Kestrel (Server)

```json
{
  "Kestrel": {
    "EndpointDefaults": { "Protocols": "Http1" },
    "Endpoints": {
      "All": { "Url": "http://*:5988" }
    }
  }
}
```

#### Forwarded Headers (Reverse Proxy & Gateway)

`ConfigureForwardedHeadersOptions` configures ASP.NET Core `ForwardedHeadersOptions` for reverse proxy, load balancer, and gateway header forwarding.

When a trusted proxy strips a deployment prefix, forward it with `X-Forwarded-Prefix` to populate `Request.PathBase`. Generate URLs from processed request properties, as Swagger does, rather than raw forwarding headers.

#### Application URLs

Keep routes independent of deployment prefixes. Under `/gateway`, the route `/Api/Items` becomes `/gateway/Api/Items`.

| Context | Convention |
|---|---|
| Razor Pages navigation | Prefer `asp-page` and `RedirectToPage`. |
| Razor URLs | Use `~/...` in `href`, `src`, `action`, `formaction`, and HTMX request attributes. Import `@addTagHelper *, DRN.Framework.Hosting` for `ApplicationUrlTagHelper`. |
| C# URL generation | Use MVC page/action routing or request-aware `LinkGenerator`. Use `Url.Content("~/...")` for application-relative paths. |
| Endpoint accessors | Import `DRN.Framework.Hosting.Extensions` and use `Url.Endpoint(Get.Endpoint.QA.Tag.GetAsync, new { id })`. |
| Sample navigation | Use `ForPage(pageName, title)` for pages and `ForUrl(href, title)` for URLs. Shared views render `asp-page` or `href` accordingly. |
| Configured destinations | Use `Request.ApplicationUrl(path)` from `DRN.Framework.Hosting.Extensions` for application-owned `/...`, `~/...`, or `~` root paths, such as MFA destinations. Queries and fragments are retained. Other URLs are unchanged. |
| Sample browser code | Use `DRN.App.url('~/Api/Items')`. It resolves only `~/` using the layout's `drn-app-base` metadata. |

Validate return URLs with `Url.IsLocalUrl` and redirect unchanged. Never pass resolved URLs through `ApplicationUrl`. Deployment prefixes and route segments are separate, even when both are `/api`. Literal `/...` HTML and JavaScript URLs remain origin-root-relative.

Configure MFA destinations without the deployment prefix. Redirects add `PathBase` and retain the public return path and query.

`IPageUtils.RenderPageAsync` supports two overloads:

- **`RenderPageAsync<TModel>(pagePath, model, parentContext)`**: Validates that the caller-supplied `model` is assignable to the Razor page's declared `@model` type and renders it. The caller retains ownership of `model`, and `IPageUtils` never disposes it.
- **`RenderPageAsync<TModel>(pagePath, configureModel, parentContext)`**: Activates the Razor page's declared `@model` type (or `TModel` when no model is declared) from the render's child DI scope, resolving constructor dependencies through DI and verifying assignability to `TModel`. `PageContext` and typed `ViewData` are initialized on the model before `configureModel` runs. `IPageUtils` disposes the framework-created model in a `finally` block even when `configureModel` or rendering throws, awaiting `IAsyncDisposable.DisposeAsync()` if implemented or calling `IDisposable.Dispose()` otherwise.

Pass `parentContext` to either overload to retain the request's `TraceIdentifier`, `PathBase`, and CSP nonce. Standard `_ViewStart` files and layouts follow normal Razor rendering. Page links use endpoint routing, including when the original request has no matching endpoint. Each render owns a separate DI scope and awaits its disposal on success or failure. The parent request scope remains owned by its caller.

`Url.Endpoint` requires metadata populated by DRN startup validation. It uses MVC's effective action name and destination area without modifying supplied route values. Missing or ambiguous metadata and failed generation throw `InvalidOperationException`. Existing `ApiEndpoint.Path(...)` methods remain available. Keep static `Get` accessors request-independent.

#### Proxy Trust Configuration

DRN defaults to `ForwardedHeaders = XForwardedFor | XForwardedProto | XForwardedPrefix` (`X-Forwarded-Host` is not processed by default), `ForwardLimit = 1`, and loopback-only trust (`127.0.0.0/8`, `::1/128`) with empty `KnownProxies`. Omitting `TrustPrivateNetworks` no longer trusts RFC 1918 private networks.

- **Opt into private-network defaults** (RFC 1918: `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`) only when every private-network peer is trusted:

  ```json
  {
    "ForwardedHeaders": {
      "TrustPrivateNetworks": true,
      "ForwardLimit": 2
    }
  }
  ```

- **Configure explicit networks and proxies** (recommended for Kubernetes or multi-hop ingress):
  ```json
  {
    "ForwardedHeaders": {
      "ForwardLimit": 2,
      "KnownIPNetworks": [
        "10.244.0.0/16",
        { "BaseAddress": "192.168.1.0", "PrefixLength": 24 }
      ],
      "KnownProxies": [ "10.0.0.100" ]
    }
  }
  ```

  A nonempty `KnownIPNetworks` list replaces the default loopback networks without retaining ASP.NET Core's implicit loopback `KnownProxies`. `KnownProxies` adds individual proxies without clearing configured networks. To process `X-Forwarded-Host`, configure `ForwardedHeaders:ForwardedHeaders` (or override `ConfigureForwardedHeadersOptions`) to add `XForwardedHost` alongside explicit trusted proxies and strict `AllowedHosts`, or configure the reverse proxy to preserve the `Host` header. Without trusted forwarding, proxied requests share the proxy IP and its rate-limit quota. For a proxy-IP-only allowlist without default loopback networks, override `ConfigureForwardedHeadersOptions` and clear both collections before adding trusted entries.

## Security Features

The defaults in this section apply to `AppBuilderType.DrnDefaults` when the base lifecycle hooks are preserved. Other builder modes require the application to configure its complete security and middleware pipeline.

### MFA

The two-factor management API returns the authenticator setup key during enrollment. Once enabled, `TwoFactorResponse.SharedKey` is empty. Disabling or resetting the authenticator creates a new setup key and invalidates the old recovery codes.

MFA is required by default, including endpoints with role or named policies.

Use `[AllowAnonymous]` for public endpoints such as login. Authenticated endpoints have two separate MFA exemption paths:

| Path | Requirement |
| --- | --- |
| `AuthPolicy.MfaExempt` | Authentication without MFA. Add a scheme restriction if required. |
| `ConfigureMFAExemption` | An eligible scheme must also be selected by the endpoint policy or default authentication scheme. |

For restricted enrollment or challenge access, use the Identity policies below. They add scheme and credential-state checks.

Sample and Nexus register `Identity.BearerAndApplication` as their default through `AddIdentityApiEndpoints`. It tries bearer authentication first, then application cookies when no bearer token is present. An invalid bearer token does not fall back to cookies. See the [ASP.NET Core implementation](https://github.com/dotnet/aspnetcore/blob/v11.0.0/src/Identity/Core/src/IdentityServiceCollectionExtensions.cs).

#### Configuration

Configure MFA behavior by overriding these hooks in your `DrnProgramBase` implementation:

```csharp
// Page accessors from Sample.Hosted.
protected override MfaRedirectionConfig ConfigureMFARedirection()
    => new(
        mfaSetupUrl: Get.Page.User.Management.EnableAuthenticator,
        mfaLoginUrl: Get.Page.User.LoginWith2Fa,
        loginUrl: Get.Page.User.Login,
        logoutUrl: Get.Page.User.Logout,
        appPages: Get.Page.All
    );

// Optional; ordinary Identity applications need no claim override.
protected override AuthenticationClaimConfig ConfigureAuthenticationClaims()
    => AuthenticationClaimConfig.Default;

// Eligible schemes must also be selected for authentication.
protected override MfaExemptionConfig ConfigureMFAExemption()
    => new() { ExemptAuthSchemes = ["ApiKey", "Certificate"] };
```

`ConfigureAuthenticationClaims` defaults to Identity claim types and `amr=mfa`. See [Renewal and assurance](#renewal-and-assurance) for custom mappings and their requirements.

For example, register `ApiKey`, add it to the exemption list, and select it in an API policy that requires an API scope. Listing `ApiKey` alone does not let it access default endpoints using `Identity.BearerAndApplication`. Programmatic MFA checks without an HTTP policy context require completed MFA.

Shared MFA authorization works without ASP.NET Core Identity or its database. `AddDrnHosting` alone does not register the Identity resend worker or email delivery checks. Every host can register `IDrnStartupCheck` implementations. DRN awaits them after service validation and propagates failures before returning the application. External providers can configure `MfaClaimConfig` with multiple values and `TrustedIssuers`, apply `[NoReferrer]` on callbacks and emit correlated events through `AuthAuditLogging`. Return `null` from `ConfigureMFARedirection` to omit local browser redirection.

#### Step-up challenges (`IMfaChallengeHandler`) and claim preservation (`MfaClaimPreservation`)

Register an `IMfaChallengeHandler` (`DRN.Framework.Hosting.Auth.Policies`) in DI (for example with `[Scoped<IMfaChallengeHandler>]`, `[Singleton<IMfaChallengeHandler>]`, or `services.AddScoped<IMfaChallengeHandler, ...>()`) to handle MFA-required authorization denials with a provider-specific step-up flow.

`MfaEnforcingAuthorizationMiddlewareResultHandler` resolves `IMfaChallengeHandler` per request from `HttpContext.RequestServices`. It invokes `TryHandleChallengeAsync(HttpContext, AuthorizationPolicy, PolicyAuthorizationResult)` only when global MFA is enforced, the request is authenticated, MFA is not satisfied, and the failure is an MFA-only `Forbid` (either `MfaRequirement` failed with no other unmet non-MFA requirements, or a non-exempt policy succeeded while MFA remained unsatisfied). `MfaAuthorizationForbid` (`7402`, reason `"mfa_required"`) is audited before the handler runs. The handler is not invoked for unauthenticated challenges, `AuthPolicy.MfaExempt` policies, combined authorization and MFA failures (such as a missing role alongside missing MFA, which remain standard 403 `"authorization"` forbids), or when global MFA is disabled.

Return `true` when the handler writes or initiates the response to skip ASP.NET Core's default forbid handling. Return `false` (or register no handler) to fall back to ASP.NET Core's standard `AuthorizationMiddlewareResultHandler` forbid handling.

```csharp
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Utils.DependencyInjection.Attributes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;

[Scoped<IMfaChallengeHandler>]
public sealed class OidcMfaStepUpHandler : IMfaChallengeHandler
{
    public async Task<bool> TryHandleChallengeAsync(
        HttpContext context,
        AuthorizationPolicy policy,
        PolicyAuthorizationResult authorizeResult)
    {
        if (!HttpMethods.IsGet(context.Request.Method))
            return false; // Fall back to standard 403 forbid handling.

        var returnUrl = context.Request.PathBase + context.Request.Path + context.Request.QueryString;
        var properties = new AuthenticationProperties { RedirectUri = returnUrl };
        properties.SetParameter("acr_values", "urn:example:mfa"); // Replace with your IdP's MFA ACR value.
        await context.ChallengeAsync("OpenIdConnect", properties); // Replace with your OIDC scheme name.
        return true;
    }
}
```

Use public `MfaClaimPreservation` (`DRN.Framework.Hosting.Auth`) when rebuilding principals during custom cookie or session refresh:

- **`MfaClaimPreservation.RemoveCeremonyClaims(ClaimsIdentity target, MfaClaimConfig config)`**: Removes ceremony claims (`auth_time`, `amr`, `ClaimTypes.AuthenticationMethod`, and configured MFA value claims) from a newly constructed identity so account factories never mint unearned MFA evidence.
- **`MfaClaimPreservation.Preserve(ClaimsPrincipal source, ClaimsPrincipal target, AuthenticationClaimConfig config)`** (and its `ClaimsIdentity` overload): Calls `RemoveCeremonyClaims` on each target identity first, then verifies that every authenticated identity in `source` has the same canonical subject and issuer as the target. Returns `false` (leaving ceremony claims stripped) if subjects do not match. When matched, copies transferable MFA claims (honoring `MfaClaimConfig.TrustedIssuers` when configured, plus `amr` and `ClaimTypes.AuthenticationMethod`) without duplicates, and preserves a valid `auth_time` only when all source timestamps agree and remain paired with MFA evidence from the same issuer.

#### Absent or incomplete authentication configuration

DRN Identity is opt-in. A host can use `DrnProgramBase` or `AddDrnHosting` and omit both `AddDrnIdentity<TUser>()` and `AddDrnIdentityApiEndpoints<TUser>()` from service registration. For protected endpoints, register the host's authentication scheme with `AddAuthentication`. Overriding `ConfigureIdentityOptions` alone only supplies settings.

Startup skips email confirmation validation unless the host registers the Identity resend queue. Both DRN Identity registration methods include the queue. Calling `IdentityEmailDelivery.RegisterResendQueue` or `RegisterFallback` also enables that validation independently.

Register an effective authentication, challenge, and forbid scheme through `AddAuthentication` or endpoint policies. With multiple schemes, select them explicitly. A missing challenge/forbid scheme causes a server configuration error (HTTP 500), not an authentication response. An app can start and serve `[AllowAnonymous]` endpoints without schemes.

References: [MVC registration](https://github.com/dotnet/aspnetcore/blob/v11.0.0/src/Mvc/Mvc.Core/src/DependencyInjection/MvcCoreMvcCoreBuilderExtensions.cs), [scheme selection](https://github.com/dotnet/aspnetcore/blob/v11.0.0/src/Http/Authentication.Core/src/AuthenticationSchemeProvider.cs), [authentication errors](https://github.com/dotnet/aspnetcore/blob/v11.0.0/src/Http/Authentication.Core/src/AuthenticationService.cs).

#### Add DRN Identity to a host

Register the app's user store, then call `AddDrnIdentity<TUser>()` in the host's service registration. For a role-based app with a registered DRN Identity database context, Sample and Nexus use this pattern.

```csharp
using DRN.Framework.EntityFramework.Context.Identity;
using DRN.Framework.Hosting.Identity;
using Microsoft.AspNetCore.Identity;

services.AddIdentityCore<AppUser>()
    .AddRoles<IdentityRole>()
    .AddDrnEntityFrameworkStores<AppIdentityContext>();

services.AddDrnIdentity<AppUser>();
```

If the infrastructure module already registers the user store, only the final call belongs in the host. Use the same user type in both layers. Registration enables confirmed email and MFA policies by default and registers the resend queue. Configure SMTP for the fallback sender or register an `IEmailSender<AppUser>` for confirmation and recovery messages. See [protected Identity store requirements](../DRN.Framework.EntityFramework/README.md#protected-identity-stores-adddrnentityframeworkstores).

#### Renewal and assurance

For lower-level wiring without grouped options defaults, call `AddDrnIdentityApiEndpoints<AppUser>()` and `AddDrnIdentityMfaPolicies()`. `AddDrnIdentity` accepts an optional `Action<DrnIdentityOptions>` callback and also applies `DrnProgramBase.ConfigureIdentityOptions(DrnIdentityOptions)`.

`AddDrnIdentityMfaPolicies` is in `DRN.Framework.Hosting.Identity`. `IdentityMfaPolicy.Enrollment` uses the Identity cookie/bearer composite (`DrnIdentityOptions.IdentityApiScheme`, default `"Identity.BearerAndApplication"`). `BrowserEnrollment` and `Challenge` use application cookies only. Restricted cookies with `AllowRefresh = false` keep their fixed expiry even when a host's scoped cookie events request renewal. Pass `identityApiScheme` to select an equivalent application-owned composite.

Use `ConfigureApplicationCookie` to set host callbacks or a scoped `EventsType`. Startup validation rejects a later `PostConfigure` that replaces the events required by MFA or confirmed-email authentication.

`IdentityLoginControllerBase<TUser>`, `IdentityManagementControllerBase<TUser>`, `IdentityRegisterControllerBase<TUser>`, and `IdentityPasswordControllerBase<TUser>` constrain `TUser : class` (with `new()` on register) and resolve services from `HttpContext.RequestServices`. `IdentityManagementControllerBase` and `IdentityPasswordControllerBase` use API controller behavior and require attribute routes on derived controllers. Invalid requests return HTTP 400 validation Problem Details. Management endpoints return 401 or 403 on cookie authentication failures and audit email-change requests. Override `IdentityManagementControllerBase<TUser>.CanSendEmailChangeAsync(address)` to suppress change-email delivery for reserved addresses while keeping the normal `InfoResponse`.

Disabling or resetting an enrolled factor signs out a matching application cookie only if bearer authentication did not succeed. An explicit recovery-code reset that produces no codes returns the `RecoveryCodeGenerationFailed` validation error. Initial enrollment can succeed without new codes.

`IdentityPasswordControllerBase.Forgot` and `Reset` allow anonymous requests. Additional actions on derived controllers follow their own authorization policies. Scoped request logs omit the body. Detailed exception models can include buffered form values such as reset codes and new passwords under the [request diagnostics policy](#request-body-buffering).

Registration, confirmation resends, and password recovery send to the stored address returned by `GetEmailAsync(user)`. Registration, resends, `Forgot` and email changes validate a single email address up to 256 characters. Resends deliver only to unconfirmed accounts. `Forgot` shares the browser recovery queue and returns an empty HTTP 200 before account lookup. Only confirmed accounts receive reset codes (including direct `IdentityPasswordRecovery.SendCodeAsync(..., TUser)` calls). Invalid addresses receive HTTP 400 and unavailable queue capacity returns HTTP 503. Registration reports `MissingEmail` if the store creates a user without an address.

Sample and Nexus use `services.AddDrnIdentity<TUser>()` to register DRN Identity with `DrnIdentityDefaults` (unique email, 8-character complex passwords, 5-attempt 5-minute lockout, and `IdentitySchemaVersions.Version3`), confirmed email, MFA policies, cookie renewal, event capture, and fallback email delivery with startup validation (`IDrnStartupCheck`). The two-type overload selects a custom `DrnSignInManager<TUser>`. Explicit `IEmailSender<TUser>` or `IEmailSender` registrations retain precedence. `IdentityEmailDelivery.RegisterFallback<TUser>(services)` validates email delivery at startup and registers the fallback email sender and resend queue. `IdentityEmailDelivery.RegisterFallback(services)` registers the fallback sender and resend queue without typed startup validation. Standalone hosts supplying their own email services can register just the queue with `IdentityEmailDelivery.RegisterResendQueue(services)`.

The resend API and app-owned resend forms share one in-memory queue per host. The API's empty HTTP 200 and form acknowledgements precede account lookup and delivery. While capacity is available, duplicate pending requests and requests suppressed by the caller limit receive the same acknowledgement. When all 128 slots are occupied, both entry points return HTTP 503 for every valid submission, including a pending duplicate.

Both entry points share a limit of five admissions per processed client IP per one-minute window. The host tracks up to 1,024 callers per window and suppresses additional callers until the next window. Configure trusted forwarding so the host sees the intended client IP. Pending resends coalesce by user type, processed host, deployment prefix, tenant and normalized email. For route-based tenants sharing a host and prefix, set `IdentityConfirmationOptions.ResendTenantRouteParameter` to the tenant route parameter used by both endpoints. A missing tenant value suppresses the request. Delivery restores the route values before resolving the user store.

Standalone hosts using the password controller also need the resend queue. Call `IdentityEmailDelivery.QueuePasswordResetCode<TUser>(context, email)` for confirmed-account password reset codes and `IdentityEmailDelivery.QueueRegistrationInstructions<TUser>(context, email, confirmationEndpoint)` for registration or resend confirmation links. Check `admission == IdentityEmailAdmission.Acknowledged` and handle `InvalidEmail` and `QueueUnavailable` separately. Call `IdentityEmailDelivery.ReserveCallerAdmission(context)` before account checks when a submission may finish without queuing mail, so non-sending paths share the same caller quota and `QueueUnavailable` result.

Deployment prefixes are distinct by case by default. Set `IdentityConfirmationOptions.IgnoreResendPathBaseCase` only when your router maps case variants to the same store. Links retain the submitted prefix. The scoped log field `IdentityMailSuppressionReason` records `MissingTenant`, `CallerLimit`, or `CallerWindowFull` without recording the submitted address.

Queued email delivery preserves the submitting request's endpoint, route values, processed scheme, host, `PathBase`, and formatting and UI cultures for custom `IEmailSender<TUser>` implementations. Delivery runs in its own service scope with its own cancellation token and can continue after the HTTP request ends.

To find SMTP failures for password recovery and queued confirmation resends, filter scoped logs by `SmtpDeliveryStage`.

The worker waits up to 30 seconds per resend, including account lookup. Set `IdentityConfirmationOptions.ResendDeliveryTimeout` to change the deadline. On timeout or shutdown the worker requests cancellation and stops waiting. An uncooperative sender can still deliver the message later and occupies a slot until its work ends. Timeout warnings run separately and coalesce while the previous warning is being reported. Retries are manual. Users can resubmit after a restart or delivery failure.

The default security policy (`INoReferrerMetadata` / `[NoReferrer]`) and `IdentityRegisterControllerBase.ConfirmEmail` send `Referrer-Policy: no-referrer` and `Cache-Control: no-store` on confirmation responses, including redirects and invalid queries. Method-rejected queries also send `Referrer-Policy: no-referrer`. By default, `ConfirmEmail` returns plain text on success (`200 OK`) and Problem Details JSON on invalid or expired tokens (`401 Unauthorized`) and incomplete queries (`400 Bad Request`). If browser confirmation-page rendering fails after database confirmation commits, `ConfirmEmail` falls back to plain text (`200 OK`).

#### Configure confirmation UI in a consuming app

`DRN.Framework.Hosting` ships only developer exception pages and provides no end-user Identity Razor views or stylesheets. Consuming apps own their HTML, CSS framework, branding, and localization.

To render an app-owned browser confirmation result page, create a Razor page under `Pages/` using `@model DRN.Framework.Hosting.Identity.ConfirmationResultModel` (or a subclass with DI constructor injection), keep `<meta name="referrer" content="no-referrer" />` in its layout or head section, and configure `DrnIdentityOptions.EmailConfirmation` in `ConfigureIdentityOptions`:

```csharp
protected override void ConfigureIdentityOptions(DrnIdentityOptions options)
{
    options.EmailConfirmation.ResultPage = Get.Page.User.ConfirmationResult;
    options.EmailConfirmation.Subject = "Confirm your email address for Contoso";
    options.EmailConfirmation.SuccessRedirectUrl = "/Account/Welcome"; // Optional local redirect on success.
    options.EmailConfirmation.FailureRedirectUrl = "/Account/ConfirmFailed"; // Optional local redirect on failure.
}
```

All settings are optional. `ConfirmationResultModel` exposes `Confirmed` and `IsAddressChange`, allows anonymous access, disables caching, and rejects direct `GET`, `POST`, and `OPTIONS` requests with `404 Not Found`. When `ConfirmEmail` renders `ResultPage` through `IPageUtils.RenderPageAsync`, Hosting activates the page's declared `ConfirmationResultModel` (or subclass) from the render scope on a synthetic `HttpContext`. Keep the page and its layout independent of `HttpContext.User`, `Request.Path`, and request headers. Configuring `ResultPage` requires a resolvable `IPageUtils` service (registered by `AddDrnHosting` and `DrnProgramBase`, or a custom host registration). Startup validation fails with `ConfigurationException` if `ResultPage` is configured and `IPageUtils` cannot be resolved. On `DrnProgramBase` hosts, `ValidateEndpoints` also verifies that the configured `ResultPage` exists and uses an assignable model type. Optional local `SuccessRedirectUrl` and `FailureRedirectUrl` override `ResultPage` for browser requests, receive no query values from the confirmation request, and do not require Razor Pages or `IPageUtils`. Apps using standard service registration can configure `DrnIdentityOptions` or `IdentityConfirmationOptions` with `services.Configure<...>(...)`.

To provide a browser resend form, create a Razor page in the consuming app (for example `/Pages/User/ResendConfirmationEmail.cshtml`) whose `PageModel` derives from `ResendConfirmationEmailPageModel<TUser>` and overrides `ConfirmationEndpoint` (and optionally `RedirectPageName`). The base model handles `[AllowAnonymous]`, `no-store` caching, `[Personal]`/`[IdentityEmailAddress]` validation, HTTP 503 when the resend queue is full, and Post-Redirect-Get state (`ResendRequested`).

The fallback `IEmailSender<TUser>` sends concise inline HTML for confirmation links, password-reset links, and password-reset codes. To localize or customize email markup (including Razor email templates), register your own `IEmailSender<TUser>` (and optionally inject the non-generic `IEmailSender` if you want to reuse DRN's SMTP transport).

Sample and Nexus require confirmed email for sign-in in every environment. Nexus leaves `Identity:RequireConfirmedPhoneNumber` off by default because it has no phone verification flow. Its MFA policy still applies.

`AddConfirmedEmailAuthentication<TUser>()` checks the current account when authenticating an Identity cookie or bearer access token. Startup fails if later configuration disables `RequireConfirmedEmail` or configures `ForwardAuthenticate`, `ForwardDefault`, or `ForwardDefaultSelector` on `Identity.Application`. Hosts forwarding only challenges should use `ForwardChallenge`. Operation-specific `ForwardSignIn` and `ForwardSignOut` still pass startup validation. Application cookie validation runs with deferred sliding renewal so rejected unconfirmed or revoked tickets clear locally (removing any configured `SessionStore` entry and deleting the local cookie) without premature renewal or following `ForwardSignOut`. Explicit host sign-outs continue to follow `ForwardSignOut`. The DRN refresh endpoint applies the same email, phone number and account confirmation rules as sign-in before issuing fresh tokens. Existing unconfirmed accounts can obtain a confirmation link through the resend endpoint or by signing in on the Sample login page.

Hosts can register scoped `IConfirmedEmailTicketValidator<TUser>` implementations for account-specific checks. Cookie authentication, bearer authentication and bearer refresh require every registered validator to accept the issued credential. A rejection stops validation. Application cookies are checked after host validation. If the host replaces or edits the principal, both the issued and current credentials must pass, including actor chains and serialized `BootstrapContext` strings.

Sliding renewal waits for validation and uses the issued principal, persistence setting and ticket lifetime. Set `ShouldRenew = true` during host validation to renew with the validated replacement and edited properties. If confirmed-email lookup or validation throws, the exception propagates and the client retains the existing application cookie without renewal or deletion. Explicit host cookie writes are preserved.

| SMTP setting | Configuration |
|---|---|
| `Smtp:Enabled` | Set to `true` to deliver mail even when sign-in permits unconfirmed accounts. A configured SMTP host also activates the fallback when confirmation is required. |
| `Smtp:Host`, `Smtp:Port` | Supply the server name and port explicitly. Valid ports are 1 through 65535. |
| `Smtp:FromAddress` | One bare mailbox such as `accounts@example.org`, without a display name, quotes or whitespace. Required when `Smtp:Enabled` is `true` or DRN's fallback `SmtpEmailSender` handles confirmation delivery. |
| `Smtp:Security` | Defaults to `StartTls`, which requires a successful upgrade. Use `SslOnConnect` for implicit TLS. `None` is accepted only for unauthenticated loopback SMTP in Development. |
| `Smtp:Username`, `Smtp:Password` | Supply both through secret configuration when the relay requires authentication. |

Staging and Production validate `SmtpEmailSettings` (including a non-local sender domain and encrypted relay) only when `Smtp:Enabled` is `true` or the resolved `IEmailSender<TUser>` uses DRN's fallback `IdentityMessageSender<TUser>` backed by `SmtpEmailSender`. Hosts supplying a custom non-SMTP `IEmailSender<TUser>` (such as SendGrid or SES) can run in Staging and Production without configuring SMTP. Domains ending in `.local` are accepted only in Development. The Development Mailpit launcher and explicit test inboxes supply `noreply@localhost` when the configured sender is blank.

The built-in SMTP sender accepts a single bare recipient address. Delivery observes `IdentityConfirmationOptions.ResendDeliveryTimeout` (default 30 seconds), request cancellation, and host shutdown. Once the relay accepts the message, a disconnect failure does not change the delivery result.

Password recovery preserves its empty HTTP 200 response on a built-in or custom sender failure. Resend delivery failures are logged by the worker after admission. Registration propagates a sanitized delivery error. Hosts that handle `SmtpDeliveryException` can record its `Stage` to identify the failed operation without capturing a server reply or message data. Cancellation due to a disconnected request or host shutdown propagates to the caller for request-bound delivery.

Scoped request logs record query parameter names with empty values by default. Apply `[LogQueryParams("page", "sort")]` from `DRN.Framework.Hosting.Middlewares` to a controller or action to include those values. For example, `?page=2&verbose&code=example` is logged as `page=2&verbose=&code=`. Names match case-insensitively. An action's list replaces the controller's list, and `[LogQueryParams]` clears it. If an unselected name has invalid encoding, the log can still capture the selected parameters. A raw query larger than `MaxFieldBytes` records the diagnostic capture-limit marker. SourceKnown pagination GET actions select page size, sort direction, the count-update flag and, on the collection GET, page number.

The exception model captures the full matched-route query within diagnostic limits. On confirmation requests it can include the user ID, confirmation code and new email address. Unmatched and method-rejected requests omit the query.

Under global MFA, `DrnSignInManager` ignores existing remembered-client cookies and skips issuing new ones. Password sign-in for an enrolled account requires a usable second-factor provider before Identity can start a challenge. The login API rejects recovery codes longer than 64 characters before redemption. Recovery-code sign-in checks account eligibility and counts failed attempts toward lockout when enabled. With `AddDrnIdentityMfaPolicies`, a non-refreshable setup or challenge cookie keeps its original expiry through security-stamp checks.

`DrnSignInManager` strips ceremony evidence from stored profile claims. Local two-factor sign-in retains the native `amr=mfa` claim. To issue a mapped claim with a multi-value `MfaClaimConfig`, set `issuedClaimValue` to an accepted value. If you restrict `TrustedIssuers`, the native marker's issuer must also be trusted.

`AddDrnIdentityApiEndpoints<TUser>()` selects `DrnSignInManager<TUser>`. Standalone hosts get the default authentication claim mapping unless they register their own `AuthenticationClaimConfig`. For a derived manager, use `AddDrnIdentityApiEndpoints<AppUser, AppSignInManager>()`. Its constructor can pass `DrnSignInManagerServices<AppUser>` and `ILogger<AppSignInManager>` to the base constructor and inject its own dependencies. Both overloads accept an Identity options callback.

To customize cookie renewal or security-stamp validation, configure `options.Renewal.Enabled` and `options.Renewal.ConfigureSecurityStampValidator` inside `ConfigureIdentityOptions(DrnIdentityOptions)`.

During requests handled by `HttpScopeMiddleware`, `IdentityScopedLoggerProvider` (registered automatically via `AddIdentityEventCapture()`) captures enabled events from `*UserManager`, `*RoleManager`, and `*SignInManager` categories into `IdentityUserEvents`, `IdentityRoleEvents`, and `IdentitySignInEvents` in the request log without wrapping or replacing DI manager registrations. Each entry contains the numeric `EventId`, optional `EventName`, and `Level`. If appending a manager event fails, the provider records `IdentityEventCaptureUnavailable` in the request log. Use `AuthAuditLogging` (provider-neutral, for OIDC/Keycloak or Identity) or `IdentityManagerLogging` helpers (`LogIdentityEventAsync`, `LogIdentityEvent`, `LogSignInFailureAsync`, and `LogSignInResultFailureAsync`) to emit correlated `HostingLogEvents` (`7404` to `7408`) with `ScopeEvent`, `TraceId`, `CorrelationId`, and the first non-empty `IdentityAuditUserId` without recording email addresses or credentials. If scope audit capture fails, `AuthAuditLogging` best-effort records `IdentityAuditCaptureUnavailable` and a warning on the request scope. `DrnSignInManager<TUser>` audits password and two-factor sign-in failures directly. Pages and controllers using `DrnSignInManager` do not need duplicate failure-audit calls.

Register roles before or after DRN Identity registration via `.AddRoles<AppRole>()`. Because `IdentityScopedLoggerProvider` captures by logger category, late and custom role types require no extra registration hook.

Override `OnTwoFactorSignInVerifiedAsync` to act after Identity verifies an authenticator, another two-factor provider, or a recovery code and before it builds the cookie or bearer principal. Role changes made here apply to that sign-in. Password-only sign-in, enrollment, direct `SignInWithClaimsAsync`, principal reissuance and session refresh skip this hook.

Refresh preserves the original authentication age; it does not count as fresh MFA. `MfaPrincipal.IsRecent` and `IsPhishingResistant` are opt-in checks requiring supporting evidence from the authentication provider.

For a provider with custom claim names:

```csharp
protected override AuthenticationClaimConfig ConfigureAuthenticationClaims() => new()
{
    Subject = new("sub"), Name = new("preferred_username"), Email = new("email"),
    Roles = new("roles"), Mfa = new("acr", "urn:example:mfa")
};
```

Replace the example MFA value with one guaranteed by your provider. Custom subject, name, email, role, and MFA mappings also replace their corresponding aliases. Configure the validating handler to issue these claims and native name/role mappings. This hook does not implement provider login or refresh.

Use this hook rather than changing `IdentityOptions.ClaimsIdentity` separately. Changing subject types may require reauthentication. See [the Utils claim contract](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Utils/README.md#scope--ambient-context-scopecontext).

#### Audit events

These `HostingLogEvents` support log filters and alerts. Authorization events (`7401` to `7403`) emit at `Information` when global MFA is enabled. Identity lifecycle events (`7404` to `7408`) emit at `Warning` for failures, lockouts, rejections, factor disables or key resets, recovery-code redemptions, and forced security sign-outs. They emit at `Information` for factor enable, initial key generation, recovery-code generation, password-reset dispatch or completion, password change, email-change initiation or completion, explicit sign-out, and enrollment or recovery-code sign-out.

| Event name | ID | Meaning |
| --- | --- | --- |
| `MfaAuthorizationChallenge` | 7401 | Authentication challenge. |
| `MfaAuthorizationForbid` | 7402 | Access denied. |
| `MfaAuthorizationExemption` | 7403 | Effective policy or scheme exemption. |
| `IdentitySignInFailed` | 7404 | Sign-in failure (`failed` + stage, reason, attempt count). |
| `IdentityAccountLockedOut` | 7405 | Account lockout (`locked_out` / `account_locked_out`). |
| `IdentityFactorChanged` | 7406 | Authenticator enable, disable, key reset/generation, setup failure, or client forget. |
| `IdentityRecovery` | 7407 | Recovery-code generation/redemption/failure, password-reset dispatch/completion/failure, and email confirmation/change failure (`email_confirmation_failed`, `email_change_failed`). |
| `IdentityRevocation` | 7408 | Bearer refresh rejection, password change, email-change request/completion (`email_change_requested`, `email_changed`), explicit sign-out, or forced sign-out. |

`HostingLogEvents` in `DRN.Framework.Hosting.Logging` exposes these public `EventId` fields. Factor enable/disable, shared-key reset/generation, password change, and password reset rotate the security stamp. Recovery-code generation, recovery-code redemption, and sign-outs do not. See [Logging conventions](#logging-conventions) for consumer catalogs and filtering.

MFA decisions use the shared scope-event API:

```csharp
scopedLog.WithEvent(new ScopeEvent(
    HostingLogEvents.MfaAuthorizationForbid,
    Outcome: "forbid",
    Reason: "mfa_required"));
```

`ScopeEvent` comes from `DRN.Framework.Utils.Logging`. Filter audit events by logger category and event ID. Use scoped logs for request diagnostics. Request logs may contain identifiers, so configure retention accordingly.

#### Identity Revocation Contract

Under the default Identity handlers, credential revocation depends on the credential type:

| Credential | After a persisted security-stamp change |
| --- | --- |
| Refresh token | The next `/Refresh` request rejects it; expiration is checked independently. |
| Application cookie | Rejected on the next request eligible for stamp validation: elapsed time since ticket issuance must be **greater than** `SecurityStampValidatorOptions.ValidationInterval`. This is request-driven, not a background deadline. |
| Opaque bearer access token | Remains usable until its own expiration, unless the application adds rejection checks. Stamp rotation alone does not invalidate it. |

Cookie timing follows [SecurityStampValidator](https://github.com/dotnet/aspnetcore/blob/v11.0.0/src/Identity/Core/src/SecurityStampValidator.cs); access-token timing follows [BearerTokenHandler](https://github.com/dotnet/aspnetcore/blob/v11.0.0/src/Security/Authentication/BearerToken/src/BearerTokenHandler.cs). Configured handlers, stores, validation intervals and token lifetimes can change these bounds.

`UpdateSecurityStampAsync`, factor enable/disable, authenticator-key reset, and password reset rotate the stamp. Recovery-code generation and redemption do **not**. To revoke sessions after recovery, rotate the stamp and account for outstanding access-token lifetime. See [UserManager](https://github.com/dotnet/aspnetcore/blob/v11.0.0/src/Identity/Extensions.Core/src/UserManager.cs).

#### Identity API MFA Setup Flow

With global MFA enabled, password login without an enrolled factor issues a five-minute `MfaSetupRequired` credential:

*   **Cookie requests**: Return an empty HTTP 200 response and set a non-persistent cookie with refresh disabled.
*   **Bearer requests**: Return an HTTP 200 `AccessTokenResponse` containing the setup access token, `ExpiresIn = 300`, and an empty `RefreshToken`.

Use the credential with `IdentityManagementControllerBase.TwoFactorAuth` to retrieve a shared key and enroll with a valid code. Discard it after enrollment. Call `Login` again with the password and an authenticator or recovery code to obtain completed MFA.

A setup credential does not grant normal MFA-protected access.

With global MFA disabled, users without a factor can enroll using an ordinary login credential. After enrollment, factor management requires completed MFA; denied operations return HTTP 403. Other management endpoints retain normal MFA requirements. Register the Identity policies as shown in [Renewal and assurance](#renewal-and-assurance).

#### Remaining MFA work

Fresh step-up/replay protection, admin/lost-factor recovery workflows, passkeys, and provider-specific OIDC integrations are not complete (future implementations will hook into `HostingLogEvents`). See the [implementation roadmap](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Hosting/Auth/Policies/MFA.cs) before relying on these capabilities.

#### Disabling global MFA

In your existing `DrnProgramBase` subclass, replace both default policies with an authenticated-user policy. Explicit MFA policies still apply. Remove any redirection or exemption overrides, or return `null` from them.

```csharp
protected override void ConfigureAuthorizationOptions(AuthorizationOptions options)
{
    base.ConfigureAuthorizationOptions(options);
    var policy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
    options.DefaultPolicy = policy;
    options.FallbackPolicy = policy;
}
```

### Browser security

DRN generates a request-specific cryptographic nonce.

*   **Baseline**: `default-src 'none'`; script elements require the request nonce. Other directives permit same-origin styles, images, fonts, connections, media, manifests, and workers, plus inline style attributes, `data:` images and fonts, and `blob:` workers.
*   **Automatic Protection**: Inline scripts and inline style elements without a matching nonce are blocked. Inline style attributes remain allowed by the default policy.
*   **Usage**: Activate and use the `NonceTagHelper` below to add the request nonce.

Standard security headers are injected into responses:

*   **HSTS**: Strict-Transport-Security (2 years, includes subdomains) outside Development.
*   **FrameOptions**: `DENY` (prevents clickjacking).
*   **ContentTypeOptions**: `nosniff`.
*   **ReferrerPolicy**: `strict-origin-when-cross-origin`.
*   **Cross-Origin**: COOP `same-origin`, COEP `credentialless`, and CORP `same-site`.
*   **PermissionsPolicy**: Secure default directives with fullscreen limited to self.

### Cookies and consent

Cookies use `SameSite=Strict`. `Secure` is `Always` outside Development and `SameAsRequest` in Development. Antiforgery and TempData cookies are `HttpOnly`; the global policy does not force it for client-readable cookies.

`CheckConsentNeeded = true` withholds nonessential response cookies until consent is granted. `ConsentContext` exposes the current request's preferences. Applications decide which scripts need consent and which cookies are essential.

For example, load an application-owned analytics entry only after analytics consent:

```razor
@using DRN.Framework.Hosting.Consent

@if (ConsentContext.ConsentCookie.Values.AnalyticsConsent == true)
{
    <script src="buildwww/app/js/analytics.js"
            crossorigin="anonymous"></script>
}
```

### Route-specific security headers

Leading and trailing slashes are removed from the configured Swagger UI prefix before both middleware routing and CSP selection; `/docs/` becomes `docs`.

When Swagger is enabled, its UI `RoutePrefix` must be nonempty after trimming slashes, for example `swagger`, `docs/swagger`, or `api-docs`. Validation runs after `ConfigureSwaggerUIOptionsAction`. A null, empty, or slash-only prefix fails startup with `ConfigurationException`: a root mount would apply Swagger CSP across the application.

The complete configured subtree is reserved for `CspFor.CspPolicySwagger`, including application endpoints beneath it. Matching is case-insensitive and respects path segment boundaries. Keep ordinary application pages outside that subtree. Disabling Swagger leaves application policies unchanged.

The Swagger policy allows scripts from `'self'` and styles from `'self' 'unsafe-inline'` to support inline SVG styles without changing the generated document or its caching. It replaces the shared `style-src` directive. Self/inline endpoint policies retain their nonce-based styles. Replace `CspFor.CspPolicySwagger` through `builder.AddPolicy` after calling base to customize Swagger independently; selecting that name through `CspPolicyName` does not opt unrelated endpoints into it.

Customize security headers for specific routes by overriding `ConfigureSecurityHeaderPolicyBuilder`. This example replaces the base policy selector: routes outside `/legacy` receive the default policy, including Swagger routes. Preserve the base selection rules too if the application uses Swagger or endpoint-selected CSP policies.

```csharp
protected override void ConfigureSecurityHeaderPolicyBuilder(
    SecurityHeaderPolicyBuilder builder,
    IServiceProvider serviceProvider,
    IAppSettings appSettings)
{
    base.ConfigureSecurityHeaderPolicyBuilder(builder, serviceProvider, appSettings);
    
    // Allow legacy inline scripts on /legacy routes.
    var legacyPolicy = new HeaderPolicyCollection();
    ConfigureDefaultSecurityHeaders(legacyPolicy, serviceProvider, appSettings);
    legacyPolicy.Remove("Content-Security-Policy");
    legacyPolicy.AddContentSecurityPolicy(csp =>
    {
        ConfigureDefaultCspBase(csp);
        csp.AddFrameAncestors().Self();
        csp.AddScriptSrc().Self().UnsafeInline(); // Only for selected legacy routes
    });
    builder.AddPolicy("legacy-inline-csp", legacyPolicy);
    builder.SetPolicySelector(selector =>
        selector.HttpContext.Request.Path.StartsWithSegments("/legacy")
            ? selector.ConfiguredPolicies["legacy-inline-csp"]
            : selector.DefaultPolicy);
}
```

### Rate Limiting

DRN Hosting adds two composable limiter phases:

- **Pre-auth** runs after routing and before authentication. It evaluates singleton rules only and uses a coarse IP default to reject obvious abuse before auth and MFA work. Add a custom singleton rule for trusted-header partitioning behind a correctly configured edge proxy.
- **Post-auth** runs after `ScopedUserMiddleware`. It can use singleton and scoped rules, including user, tenant, account, claim, or endpoint partitions.

Defaults are token buckets: 2,500 tokens/minute per pre-auth IP partition and 250 tokens/minute per post-auth user partition. Post-auth uses the authenticated subject and authentication type; requests without a usable authenticated subject fall back to IP. Rejections return `429 Too Many Requests`; `Retry-After` is included only when the rejecting limiter supplies retry metadata.

> [!IMPORTANT]
> DRN's built-in limiter state is process-local. In horizontally scaled production deployments, enforce coarse limits at the edge (WAF/CDN/API gateway/load balancer) or add a distributed/custom limiter for quotas that must hold across every application instance.

Endpoint metadata behavior:

- `[DisableRateLimiting]` bypasses DRN pre-auth and post-auth limiting, plus ASP.NET Core post-auth policies.
- `[EnableRateLimiting("policy-name")]` selects ASP.NET Core named post-auth policies. DRN pre-auth remains global; DRN rules with matching `PolicyName` compose with the named policy.
- Static files served before routing are naturally outside the limiter path.

When many users share an edge IP, raise the pre-auth quota or use a trusted-header rule. Use scoped post-auth rules for account or tenant quotas, as shown below.

#### Settings Quick Reference

Configure defaults under `DrnAppFeatures:DrnRateLimit`. Read them through `IAppSettings.Features.RateLimit`. Changes require restart. Shared bucket values must be positive; phase overrides can be `0` to inherit them.

| Setting group | Default | Used by | Meaning |
|---|---:|---|---|
| `Disabled` | `false` | Both phases | Disables DRN pre-auth and post-auth rate limiting. |
| `PartitionLogMode` | `KeyedHash` | Both phases | Controls rejected IP and partition logging. See [Telemetry](#telemetry) for hash format and privacy limits. |
| `TokenLimit`, `ReplenishmentSeconds`, `TokensPerPeriod` | `250`, `60`, `250` | Shared fallback | Base token bucket values for both phases. |
| `PreAuthTokenLimit`, `PreAuthReplenishmentSeconds`, `PreAuthTokensPerPeriod` | `2500`, `60`, `2500` | Pre-auth | Coarse IP limits before authentication. `0` inherits the shared value. |
| `PostAuthTokenLimit`, `PostAuthReplenishmentSeconds`, `PostAuthTokensPerPeriod` | `0`, `0`, `0` | Post-auth | Authenticated user or anonymous IP limits after `ScopedUserMiddleware`. `0` inherits the shared value. |
| `ClientErrorPermitLimit`, `ClientErrorWindowSeconds` | `5`, `60` | Post-auth | Shared per-user sliding-window quota for [browser error reports](#browser-error-reports). Both values must be positive. |

#### Rule Extension Points

Add rules by deriving from `SingletonRateLimitRule` or `ScopedRateLimitRule`; the base classes include attribute-based DI registration. Direct interface implementations must opt into multi-registration with `[Singleton<ISingletonRateLimitRule>(tryAdd: false)]` or `[Scoped<IScopedRateLimitRule>(tryAdd: false)]`.

Rules run by ascending `Order`; framework defaults run last. Matching rules compose through .NET's chained limiter, so tenant + user + IP policies can all apply to one request. `ScopedRateLimitRule` is post-auth only.

| Return value | Effect |
|---|---|
| `null` | Rule does not apply. |
| `RateLimitRuleResult.TokenBucket(key, ...)` | Applies a token bucket to this partition. |
| `RateLimitRuleResult.AllowRequest("partition-key")` | Skips later rules in this phase. Earlier limits and native policies still apply. |
| `RateLimitRuleResult.DenyRequest("partition-key")` | Rejects immediately with 429. |
| Any result with `stopRemainingRules: true` | Applies this result and skips later rules. |

Partition helpers include `TokenBucket`, `FixedWindow`, `SlidingWindow`, `ConcurrencyLimiter`, and `CustomPartition`. `RateLimitRuleResult.Action` is `Limit`, `Allow`, or `Deny`; `StopRemainingRules` only controls whether later rules compose after this result.

Set `PolicyName` to match `[EnableRateLimiting("policy-name")]`, or leave it `null` for a global rule. Empty names are invalid. Native policies registered through `AddRateLimiter` run alongside DRN rules. A rejecting DRN rule receives `OnRejectedAsync`; native policy rejections use the ASP.NET Core callback.

Use `ShortCircuitOnMatch` and lower `Order` for allow/deny rules that must bypass quota checks. Rules with the same `Order` evaluate short-circuit rules first; if a short-circuit rule returns `null`, later rules still evaluate.

> [!WARNING]
> Partition option factories are cached by .NET per partition key. Do not capture `HttpContext` or scoped services inside factory lambdas; pass only immutable values.

Dynamic tenant plans belong in rules, not global settings. Rule evaluation is synchronous, so do not perform database, Redis, or `HybridCache` I/O inside `EvaluatePreAuth` / `EvaluatePostAuth`. Load plan data earlier in the request or maintain an in-memory snapshot refreshed in the background. `HybridCache` and `IDistributedCache` can share policy data, but they are not hard distributed counters by themselves.

```csharp
// Sample.Hosted/Helpers/RateLimitFor.cs
public class RateLimitFor
{
    public string? AccountPartition => Get.Claim.Account.Id == null ? null : $"account:{Get.Claim.Account.Id:N}";
    public string? TenantPartition => Get.Claim.Tenant.Id == null ? null : $"tenant:{Get.Claim.Tenant.Id:N}";
}

public class AccountRateLimitRule(DrnAppFeatures features) : ScopedRateLimitRule
{
    public override RateLimitRuleResult? EvaluatePostAuth(HttpContext context)
    {
        var partitionKey = Get.RateLimit.AccountPartition;
        if (partitionKey == null)
            return null;

        var tokenLimit = features.RateLimit.TokenLimit;
        var period = TimeSpan.FromSeconds(features.RateLimit.ReplenishmentSeconds);
        var tokensPerPeriod = features.RateLimit.TokensPerPeriod;
        return RateLimitRuleResult.TokenBucket(partitionKey, _ => new TokenBucketRateLimiterOptions
        {
            TokenLimit = tokenLimit,
            ReplenishmentPeriod = period,
            TokensPerPeriod = tokensPerPeriod,
            QueueLimit = 0,
            AutoReplenishment = true
        });
    }
}
```

#### Telemetry

DRN emits metrics through the `DRN.Framework.Hosting.RateLimiting` meter:

| Metric | DRN coverage |
|--------|--------------|
| `drn.rate_limiting.requests` | Pre-auth lease acquisition attempts |
| `drn.rate_limiting.rejections` | Pre-auth and post-auth rejections |
| `drn.rate_limiting.active_request_leases` | Active pre-auth leases |
| `drn.rate_limiting.request_lease.duration` | Pre-auth lease duration in seconds |

All instruments use `drn.rate_limiting.phase`, `aspnetcore.rate_limiting.policy`, `aspnetcore.rate_limiting.result`, and `drn.rate_limiting.action`. The action is `limit`, `allow`, `deny`, or `unknown`. `drn.rate_limiting.rule` is added when a DRN rule is known; native policy rejections have no DRN rule tag. ASP.NET Core supplies post-auth request and lease metrics.

Subscribe to this meter through the host's metrics exporter to derive requests per second from counter deltas. A rate averaged over a collection interval is not an exact count for the preceding second. `drn.rate_limiting.requests` counts pre-auth acquisition outcomes, excluding endpoints that bypass limiting; it is not total application traffic. Do not add pre-auth and post-auth counts together, since a request can pass through both phases.

Use actual `drn.rate_limiting.rejections` with action `limit` to identify limiter rejections. Treat `deny` as an explicit rule decision and `unknown` as unattributed, not proof of token exhaustion. Rejection logs expose the same action as `PreAuthRateLimitRejectedAction` or `PostAuthRateLimitRejectedAction`. A rejection alone does not prove abusive traffic. Keep phase, rule, policy, and application instance distinct when investigating; use the redacted partition in logs for bucket correlation rather than adding partition identifiers as metric tags.

Do not compare one-second traffic to `TokensPerPeriod / ReplenishmentSeconds` to declare a limit exceeded. Token buckets allow bursts up to their available capacity and replenish on their configured schedule. Fleet-wide or cross-partition traffic is not one bucket's usage. Limiter leases remain the source of truth, including custom rules and algorithms; use `Retry-After` only when the rejecting lease supplies it.

By default, rate-limit-specific IP and partition fields are written as deterministic keyed hashes with a `blake3-keyed:` prefix. This supports correlation but does not anonymize the complete request log; standard request and user fields may still contain raw identifiers. Treat logs as sensitive, and enable `PlainText` only for controlled development or a dedicated encrypted audit sink.

#### Overriding Defaults

Override `CreatePreAuthRateLimiter` or `ConfigurePostAuthRateLimiterOptions` in `DrnProgramBase` to change global algorithms, add named policies, or preserve custom `RateLimiterOptions` callbacks:

```csharp
protected override void ConfigurePostAuthRateLimiterOptions(
    RateLimiterOptions options,
    IServiceProvider serviceProvider,
    IAppSettings appSettings)
{
    base.ConfigurePostAuthRateLimiterOptions(options, serviceProvider, appSettings);
    options.AddTokenBucketLimiter("strict", opt =>
    {
        opt.TokenLimit = 10;
        opt.ReplenishmentPeriod = TimeSpan.FromSeconds(60);
        opt.TokensPerPeriod = 10;
        opt.QueueLimit = 0;
    });
}
```

#### References

- [ASP.NET Core rate limiting middleware](https://learn.microsoft.com/en-us/aspnet/core/performance/rate-limit?view=aspnetcore-10.0)
- [RateLimiterOptions API](https://learn.microsoft.com/en-us/dotnet/api/microsoft.aspnetcore.ratelimiting.ratelimiteroptions)
- [RateLimitPartition API](https://learn.microsoft.com/en-us/dotnet/api/system.threading.ratelimiting.ratelimitpartition)
- [HybridCache library in ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/performance/caching/hybrid?view=aspnetcore-10.0)
- [Distributed caching in ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/performance/caching/distributed?view=aspnetcore-10.0)
- [Redis token bucket rate limiter with .NET](https://redis.io/docs/latest/develop/use-cases/rate-limiter/dotnet/)
- [RFC 6585 Section 4: 429 Too Many Requests](https://www.rfc-editor.org/rfc/rfc6585#section-4)
- [RFC 9110: Retry-After header](https://www.rfc-editor.org/rfc/rfc9110#field.retry-after)

## Source-Known Controllers

Use `DRN.Framework.Hosting.Controllers` to expose a service-backed `ISourceKnownRepository<TEntity>` through explicit Contract `*Response` types. See [conventions terminology](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.SharedKernel/CONVENTIONS.md#terminology) for Domain, Subdomain, project stem, and role stem definitions.

Put a SourceKnown controller directly under its owner, as in `Controllers/QA/TagController.cs`, or use a feature subfolder. Include the full folder path in the namespace.

| Base | Behavior |
|---|---|
| `SourceKnownReadOnlyController<TEntity, TResponse>` | Exposes only bounded read actions using `ISourceKnownService<TEntity, TResponse>`. |
| `SourceKnownController<TEntity, TResponse, TCreateRequest>` | Combines **all read actions** with create/delete actions using `ISourceKnownService<TEntity, TResponse, TCreateRequest>`. |
| `SourceKnownWriteOnlyController<TEntity, TResponse, TCreateRequest>` | Exposes only create/delete HTTP actions using `ISourceKnownService<TEntity, TResponse, TCreateRequest>`. |

Define the response and create-request types of combined and write-only controllers in Contract projects. This also applies when an intermediate base supplies the type arguments or the concrete controller disables an inherited action.

All three variants expose the backing service and its repository through the protected `Service` and `Repository` properties. Built-in actions call `Service.CreateResponseAsync` and `Service.CreateResponsesAsync` directly. `SourceKnownService<TEntity, TResponse>` validates projection results. Custom implementations must return a non-null response for each entity and preserve input order in batches.

`TEntity` derives from `AggregateRoot`. Use explicit public Contract classes for `TResponse` and `TCreateRequest`. DRNDTO005, DRNDTO006, and DRNARCHITECTURE002 check the public endpoint signatures and nested models.

The combined controller inherits the read-only controller and adds writes using `ISourceKnownService<TEntity, TResponse, TCreateRequest>`. The write-only controller inherits the combined controller and seals `[NonAction]` overrides for all reads. Those methods remain callable from C#, but are excluded from HTTP routing and API discovery.

Concrete controllers supply `[Route]` and explicit named authorization policies. DRNAUTHORIZATION001 rejects exposed actions without a nonblank `[Authorize(Policy = "...")]` on the controller or action, including inherited policies. Bare `[Authorize]` and roles alone do not satisfy this rule. `[AllowAnonymous]` is rejected. DRN host MFA and rate-limiting policies still apply.

Register each named policy with ASP.NET Core authorization. Roslyn checks declarations, while ASP.NET Core enforces policies for HTTP requests. The analyzer cannot verify policy registration or resource permissions. Direct C# action calls do not execute MVC authorization. Applications must enforce tenant/resource visibility through repository filters and application code, including for counts and existence checks.

For custom attributes derived from `AuthorizeAttribute`, set the inherited `Policy` property explicitly. Constructor-inferred policies, hidden or remapped policy properties, and conditional attributes do not satisfy DRNAUTHORIZATION001. The rule also checks generated controllers. Use standard `[Authorize(Policy = "...")]` when a custom attribute cannot provide a statically verifiable declaration.

### Read endpoints

Routes below are relative to the concrete controller route.

| Method | Route | Action | Result |
|---|---|---|---|
| GET | `{id:guid}` | `GetAsync` | One `TResponse`. Missing records follow repository not-found behavior. |
| POST | `Lookup` | `GetManyAsync` | `TResponse` array for a nonempty JSON GUID array. Missing IDs and ordering follow repository behavior. |
| GET | `Any` | `AnyAsync` | Whether any visible entity exists. |
| GET | `Count` | `CountAsync` | Number of visible entities. |
| GET | root | `PaginateAsync` | Page from query-bound `PaginationRequest`. Omit it for the first page. |
| GET | `Paginate` | `PaginateWithOptionsAsync` | First page from flat `PaginationOptions`. |
| POST | `Paginate` | `PaginateWithBodyAsync` | Page from a JSON `PaginationRequest`, including continuation cursors. |

Pagination and batch sizes default to a server ceiling of 100. Override protected `MaxPageSize` and `MaxBatchSize` to change it within 1..1000. Callers cannot raise those ceilings. Pagination discards caller totals and refresh hints. `UpdateTotalCount` requests a server count. First requests start at page one, and continuation jumps are limited to ten pages from the supplied cursor. Use the returned `Info` navigation helpers to construct continuation requests. GUID operations retain the repository's configured format and validation. Every base action links request cancellation to the scoped repository before repository work.

Refresh results derive next-page availability from an extra fetched row. JSON `null` page-size or cursor members use the pagination defaults before the controller applies its limits.

### Disable inherited endpoints

Every exposed action is virtual. Override it with MVC `[NonAction]` to remove it from routing and API discovery. For example, using the Sample application's tag types:

```csharp
using DRN.Framework.Hosting.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Sample.Application.Services.QA;
using Sample.Contract.QA.Tag;
using Sample.Domain.QA.Tag;

[Route("api/tags")]
[Authorize(Policy = "Tags.Read")]
public class ReadOnlyTagController(ITagService service)
    : SourceKnownReadOnlyController<TagEntity, TagResponse>(service)
{
    [NonAction]
    public override Task<long> CountAsync(CancellationToken cancellationToken = default)
        => base.CountAsync(cancellationToken);
}
```

`[NonAction]` prevents HTTP invocation, not direct C# calls. `[ApiExplorerSettings(IgnoreApi = true)]` only hides documentation and does not disable routing. A public override cannot be changed to `internal`. When using DRN typed endpoint accessors, omit `ApiEndpoint` properties for disabled actions so startup validation does not look for missing routes.

MVC can discover a public method on your controller even when it has no `[Http*]` attribute. A controller-level `[Route]` can make that method reachable. Keep helpers private or protected, move them to the backing service, or mark public helpers with `[NonAction]`.

When most of the standard actions fit, use a read-only, combined, or write-only controller and disable individual actions with `[NonAction]` overrides, as in the Sample application's `CategoryController`.

### Opt in to writes

Derive from `SourceKnownController<TEntity, TResponse, TCreateRequest>` to combine reads and writes, or `SourceKnownWriteOnlyController<TEntity, TResponse, TCreateRequest>` for mutation endpoints alone. Both accept `ISourceKnownService<TEntity, TResponse, TCreateRequest>`, expose protected `Service` for response projection (`Service.CreateResponseAsync` / `Service.CreateResponsesAsync`), and provide a virtual `CreateEntityAsync` hook delegating to the service. Implement entity creation, domain validation, and response projection in the service (override `CreateResponsesCoreAsync` on `SourceKnownService` to batch asynchronous enrichment for collections and pagination). Override `CreateEntityAsync` or the virtual action methods on the controller only when transport-specific orchestration or shaping is required.

Use controller policies for common permissions and action policies for additional write permissions. Inherited controller and action policies combine. For resource-specific checks, override the action and call an application authorization service before calling the base action. Pass the request cancellation token to that service. Reject forbidden access with `Forbid()` where the result type permits, `ExceptionFor.Forbidden(...)`, or `ScopeContext.Problem.Forbidden(...)` after setting public problem defaults. Request-dependent creation checks may also live in application mapping/domain services. The framework does not supply mandatory authorization hooks.

`PostAsync` calls `CreateEntityAsync`, persists via the repository's `CreateAsync`, and returns HTTP 201 with the mapped `TResponse`. It does not generate a Location header, so disabling `GetAsync` does not break creation. `DeleteAsync` calls the GUID delete overload and returns HTTP 204 even when no matching record exists. The default EF repository performs a direct delete with repository filters and does not invoke entity deletion lifecycle hooks.

The base API actions do not require antiforgery tokens. For SPA APIs, explicitly select the application's registered bearer scheme in the named policies and require authentication. Do not add cookie or cookie/bearer composite schemes to their combined policies. The framework does not choose a handler name, and DRNAUTHORIZATION001 does not verify policy registration. For example, when using ASP.NET Core Identity bearer tokens:

```csharp
builder.Services.AddAuthorizationBuilder()
    .AddPolicy("Tags.Read", policy => policy
        .AddAuthenticationSchemes(IdentityConstants.BearerScheme)
        .RequireAuthenticatedUser())
    .AddPolicy("Tags.Write", policy => policy
        .AddAuthenticationSchemes(IdentityConstants.BearerScheme)
        .RequireAuthenticatedUser()
        .RequireClaim("permission", "tags.write"));
```

`IdentityConstants` is in `Microsoft.AspNetCore.Identity`; register the corresponding bearer handler in the application. Use the actual registered scheme for other bearer handlers. Send the token through the `Authorization` header. Cookie-authenticated Razor Pages and htmx requests retain antiforgery protection. If an application intentionally enables cookies for these API controllers, it must add antiforgery validation to mutations, for example with `[AutoValidateAntiforgeryToken]` on the concrete controller, and supply request tokens.

Overrides inherit MVC attributes. An override that does not call the base must preserve mapping, cancellation and persistence rules itself. Use `[NonAction]` on either write action to remove it independently. `IgnoreApi` actions still require a named policy because they remain routable.

Repository settings, raw identity conversion, expression predicates, staged Add/Remove, SaveChanges and cancellation-control methods are not HTTP endpoints. Unbounded `GetAllAsync` and `PaginateAllAsync` are not exposed. Updates and exports remain application-specific operations with their own domain and authorization rules.

## Endpoint Management

DRN provides typed accessor members for controller endpoints and Razor Page identities. Controller endpoint accessors are bound to mapped routes and validated at startup. Razor Page accessors construct identity strings from member names and folders; keep them synchronized with page identities. A custom `@page` route does not change the page identity. For example, `/HomeAnonymous` can generate the URL `/`.

`ApiEndpoint.EndpointName` is an accessor label, not a registered route name. Use named-route generation only when the application's routing metadata actually registers that name. An action may have several route selectors; `RouteEndpoints` and `RoutePatterns` retain them all, while `RoutePattern` exposes the first pattern. Missing accessor bindings fail startup with a diagnostic pointing to application-part registration, action names and `[NonAction]` exclusions.

`Url.Endpoint` and `GetUriByEndpoint` reject MVC addresses shared by different controller types or CLR methods. A concrete signature binding does not make the controller/action/area address unique. Use distinct MVC names or areas, or generate links through explicitly registered route names. Multiple selectors for the same action remain supported, and link-suppressed routes do not introduce competing destinations.

### Automatic hosted accessors

SDK Web hosts receive generated helpers automatically for eligible DRN programs. The generator is included with Hosting. Its `buildTransitive` target exposes it to direct and transitive package consumers. In this repository, the shared `Directory.Build.targets` import provides it to project-reference consumers, including transitive ones. Hosts do not need a separate generator reference. Source projects outside this shared build tree must import Hosting's build target once at their common build root, since MSBuild does not propagate analyzer items through project references.

The generator targets `net10.0` because IDE compiler hosts can run on .NET 10 independently of a `net11.0` application. It requires a .NET 10 or newer compiler host with compatible Roslyn 5.12 APIs. This does not lower the application target or change the solution SDK. If Rider cannot resolve generated roots, inspect its Roslyn worker logs for assembly-load errors and its Dependencies / Source Generators output. After rebuilding the generator, reload the solution so the IDE can load the updated assembly.

Generation requires SDK Web and a public, concrete, non-generic, top-level DRN program declared in that same project. Its inherited `DrnProgramBase<TProgram>` argument must be the program itself. For example, `AppProgram : DrnProgramBase<AppProgram>` qualifies, while a subclass of that closed program does not create another root. Referenced programs do not create roots in the consuming project. Non-Web projects do not generate helpers.

Every class deriving directly or indirectly from `DrnProgramBase<TProgram>` must end with the case-sensitive suffix `Program`. Diagnostic `DRNHOSTING002` reports an error otherwise, including abstract, generic and nested descendants.

Return the generated singleton from the program's startup hook:

```csharp
protected override EndpointCollection<AppProgram> ConfigureEndpointCollection()
    => Helpers.EndpointFor.AppEndpointFor.EndpointCollection;
```

Generated endpoint roots inherit `EndpointCollectionBase<AppProgram, AppEndpointFor>`. Their inherited `EndpointCollection` property creates the typed singleton directly. Page roots expose their typed `PageCollection` property in the same way. Reuse those singletons: generated group, page and endpoint properties return initialized values directly without a lookup or a new allocation on each access. Construction and startup binding still allocate. Keep the endpoint hook configured so startup binds and validates the generated controller accessors.

The namespace is always the program namespace plus `.Helpers` (`Helpers` for a global-namespace program). Roots are `<ProgramStem>EndpointFor` and `<ProgramStem>PageFor`, under `.EndpointFor` and `.PageFor`. Removing the final `Program` suffix gives the stem, so `SampleProgram` generates `SampleEndpointFor` and `SamplePageFor`. `Program` alone uses the stem `App`. Both roots are always generated. Razor Pages are detected automatically from `@page` directives in Razor AdditionalFiles using logical TargetPath metadata. Views, partials and Razor comments do not create page members. With no page inputs, the page root is empty and its `PageCollection.All` is empty.

Discovery uses compiler inputs, not a filesystem scan. Keep Razor compilation and AdditionalFiles enabled for hosts with pages. Missing inputs yield an empty collection; invalid logical paths on supplied pages still report `DRNHOSTING001`.

Programs in the same namespace share identical generated group and leaf type definitions. Each program keeps its own roots and accessor instances. Duplicate root names or conflicting definitions report `DRNHOSTING001` before any sources for the conflicting program are emitted. Customize controller or group type names when programs need different definitions in the same namespace.

Local public, concrete, top-level, non-generic controllers deriving from `ControllerBase` and their eligible inherited actions are discovered automatically. MVC controllers without that ancestor are skipped because `ControllerForBase<TController>` requires it. Explicit mappings to unsupported controllers report `DRNHOSTING001`. Source-Known generic read/write bases are supported. Most-derived `[NonAction]` overrides exclude actions; `IgnoreApi` does not. Action members keep CLR method names, including `Async`; runtime metadata supplies effective MVC action names, areas and routes. Generated bindings include the concrete controller and CLR parameter types, independently of member aliases. No default route names are registered.

Generated accessors omit `IDisposable.Dispose` and `IAsyncDisposable.DisposeAsync` implementations, including inherited implementations and overrides. Separate methods with those names remain eligible. This does not change MVC routing. Apply `[NonAction]` to a public `DisposeAsync` implementation to exclude it from MVC actions as well.

Preserve host-specific groups with assembly declarations:

```csharp
[assembly: AccessorGroup(typeof(AppProgram), "User.Identity", "UserIdentityFor")]
[assembly: AccessorController(typeof(AppProgram), typeof(ExceptionController),
    TypeName = "ExceptionControllerFor")]
[assembly: AccessorController(typeof(AppProgram), typeof(RegisterController),
    "User.Identity.RegisterController", TypeName = "UserIdentityRegisterFor")]
[assembly: AccessorMember(typeof(AppProgram), "Endpoint.User.Identity.RegisterController.ConfirmEmail", Name = "Confirm")]
```

`AccessorController` also explicitly includes referenced controllers. Omit its path when only a type name, route override or exclusion is needed. The path then follows the controller's relative Controllers namespace with a terminal `Controller` suffix removed. Explicit paths retain precedence. Its optional `RouteTemplate` preserves the legacy `ControllerRoute` property; runtime MVC still owns actual routes. `Exclude = true` on controller/member declarations retains manual control. Member paths start with `Endpoint.` or `Page.`. Group mappings apply to endpoint groups. Overloaded method names require exclusion and manual signature-bound accessors; unsupported declarations, collisions and stale configuration report `DRNHOSTING001` with a remedy.

When `RouteTemplate` is omitted, legacy `ControllerRoute` metadata uses one distinct standard MVC `[Route]` template from the controller or its base classes. Multiple distinct templates, custom route providers or no template produce empty metadata. An explicit override wins, including `RouteTemplate = ""`. Runtime routing remains authoritative. Keep repeated route templates in handwritten controller-owned constants and retain shared contract constants. Do not reference generator-produced constants from routing declarations.

Generated types are public partial classes. Keep custom members in authored partials. Explicitly exclude a generated member before replacing it manually. Keep `Get` handwritten to preserve other host helpers and initialization order. Generated hint paths are `Helpers/PageFor/<full type name>.g.cs` and `Helpers/EndpointFor/<full type name>.g.cs`. Generated code belongs to the compiler, not the physical project source directory. Optional compiler output belongs under `obj`; do not check it in.

Endpoint accessor paths support up to five group segments followed by the controller member, such as `A.B.C.D.E.Items`. Deeper paths report `DRNHOSTING001`; use a shorter `AccessorController` alias. Pages in folders or areas that are not C# identifiers can be excluded using their original path, such as `Page.user-profile.Edit`, and handled manually. Exclusions in valid groups preserve those groups for handwritten partial replacements.

Pages use file identities, not custom `@page` URLs. Root files group under `Root`; folders form nested groups. Area pages group under `Areas.<Area>` and the leaf group declares a static `Area` constant. Pass that area explicitly to `Url.Page` or tag helpers. Referenced Razor inputs must be explicitly supplied with their logical TargetPath. Generated page strings self-initialize; controller metadata binds during the existing per-program startup validation. Runtime-only MVC conventions remain usable through manual accessors and normal MVC routing. A generated action missing at runtime fails binding clearly.

Typed parameter/constraint generation remains a TODO. Continue passing route/query values to `Url.Endpoint`; runtime constraints and encoding remain authoritative. For absolute identity links use `LinkGenerator.GetUriByEndpoint(HttpContext, endpoint, values)`, which shares effective-action and destination-area validation with `Url.Endpoint` and uses the processed request origin and PathBase.

### Usage in Code

Expose generated singletons through an authored `Get` facade alongside the `ConfigureEndpointCollection` override shown in [Automatic hosted accessors](#automatic-hosted-accessors):

```csharp
namespace Example.Hosted;

public static class Get
{
    public static Helpers.EndpointFor.AppEndpointFor Endpoint { get; } =
        Helpers.EndpointFor.AppEndpointFor.EndpointCollection;

    public static Helpers.PageFor.AppPageFor Page { get; } =
        Helpers.PageFor.AppPageFor.PageCollection;
}
```

To replace a generated action or page member with an authored member, exclude it with `AccessorMember` and declare the replacement in a matching partial class:

```csharp
using DRN.Framework.Hosting.Endpoints;
using Example.Hosted;

[assembly: AccessorMember(typeof(AppProgram), "Page.User.Login", Exclude = true)]

namespace Example.Hosted.Helpers.PageFor;

public partial class UserPageFor
{
    public string Login { get; init; } = "/User/Login";
}
```

Exclusions require a matching input and use page identity paths even when `@page` defines a custom route. Exclusions affect accessor generation only, not MVC routing or authorization. Additional authored members need no exclusion. Access runtime endpoint lists through `IEndpointAccessor`, or construct `DrnEndpointSource` from `IEndpointAccessor.EndpointHelper.EndpointDataSource`.

Use the typed accessor members with IDE completion:

```csharp
// Get the typed endpoint object
ApiEndpoint endpoint = Get.Endpoint.User.Login;

// Generate a URL in the current request, including deployment prefixes.
string url = Url.Endpoint(endpoint);

// Supply route and query values to MVC, which applies routing constraints and encoding.
Guid userId = Guid.NewGuid();
string profileUrl = Url.Endpoint(Get.Endpoint.User.Profile, new { id = userId });
```

```razor
<a asp-page="@Get.Page.User.Login">Log in</a>
```

The legacy `Path(...)` overloads remain literal template formatters. `Path(id, "{userId:guid}")` replaces that exact placeholder, using the GUID's `N` format. These methods do not apply request prefixes, encode values, select among routes or validate constraints. Prefer `Url.Endpoint` for links. Static accessors must not retain generated request URLs, users, authorization results or scoped services.

## Razor TagHelpers

Activate the framework TagHelpers in `Pages/_ViewImports.cshtml`:

```razor
@addTagHelper *, Microsoft.AspNetCore.Mvc.TagHelpers
@addTagHelper *, DRN.Framework.Hosting
```

Without the DRN directive, Vite resolution, CSP nonces, HTMX CSRF headers, active-page marking, and visibility helpers do not run.

| TagHelper | Target | Purpose |
| :--- | :--- | :--- |
| `ViteScriptTagHelper` | `<script src="buildwww/...">` or `<script src="node_modules/...">` | Resolves Vite manifest entries and adds subresource integrity (SRI). |
| `ViteLinkTagHelper` | `<link href="buildwww/...">` or `<link href="node_modules/...">` | Resolves Vite manifest entries for CSS assets, adds SRI. |
| `NonceTagHelper` | `<script>`, `<style>`, `<link>`, `<iframe>` | Automatically injects the request-specific CSP nonce. |
| `CsrfTokenTagHelper` | `hx-post`, `hx-put`, `hx-delete`, `hx-patch`, or `add-csrf-token` | Adds `RequestVerificationToken` to `hx-headers`. On matched elements, `disable-csrf-token` opts out. |
| `AuthorizedOnlyTagHelper` | `*[authorized-only]` | Renders the element only if the user is authenticated. |
| `AnonymousOnlyTagHelper` | `*[anonymous-only]` | Renders the element only if the user is **not** authenticated. |
| `PolicyOnlyTagHelper` | `*[policy-only="PolicyName"]` | Renders the element only when the current request user satisfies the named authorization policy. Accepts an optional `policy-resource`. |
| `PageAnchorAspPageTagHelper` | `<a asp-page="...">` | Adds `active fw-bold` and `aria-current="page"` when the link matches the current page. |
| `PageAnchorHrefTagHelper` | `<a href="...">` | On Razor Pages, adds `active fw-bold` and `aria-current="page"` when the resolved root-relative href path matches the public request path, including custom routes and deployment prefixes. Ignores queries and fragments. Absolute, protocol-relative, fragment-only, and relative links are not marked active. Use `asp-page` for page-identity matching. |
| `ScriptDefaultsTagHelper` | `<script>` | Modern defaults: `defer` for external scripts, `type="module"` for inline scripts. Opt-out via `defer="false"` or explicit `type`. |

`CsrfTokenTagHelper` supplies tokens; it does not enable server-side validation for controller or minimal endpoints. Preserve Razor Pages' antiforgery conventions and configure appropriate validation for cookie-authenticated state-changing endpoints.

Set `disable-nonce="true"` to suppress nonce injection on an element. This does not change the Content Security Policy (CSP), so the browser can still block the element. Active-link helpers accept `active-class` to customize their CSS classes and `mark-when-active="false"` to disable class marking. A matching link still receives `aria-current="page"` when class marking is disabled.

### Authorization Visibility

Use named policies for claim, role, or resource requirements instead of duplicating authorization rules in markup:

```razor
<a policy-only="ManageUsers" asp-page="/Admin/Users">Manage users</a>
<button policy-only="EditDocument" policy-resource="@Model.Document">Edit</button>
<nav authorized-only>Signed-in navigation</nav>
<a anonymous-only asp-page="/User/Login">Sign in</a>
```

`policy-only` checks a registered policy against the current user. Invalid policy names raise errors; denied elements are hidden. Supply `policy-resource` when the policy requires one. The helper does not sign users in or check the linked endpoint; ordinary named policies retain the default MFA requirement.

`authorized-only` checks `ScopeContext.Authenticated`; `anonymous-only` checks its inverse. Both are presence-only markers, so even `"false"` activates the filter. Write them without values, remove them to omit filtering, and use Razor conditionals for dynamic rendering. Both markers are removed from rendered HTML. If several visibility helpers apply, any one can suppress the element.

These markers do not require completed MFA. On anonymous or MFA-exempt pages, `authorized-only` can render for users with pending MFA or incomplete setup. Use `policy-only` for policy-specific visibility. All three helpers control HTML rendering only; enforce endpoint access through server authorization policies.

### Vite Manifest Publish Support

Vite manifests under `wwwroot/**/.vite/manifest.json` are included automatically in publish output.

`ViteManifest` uses `IWebHostEnvironment.WebRootPath`, falling back to `Path.Combine(environment.ContentRootPath, "wwwroot")` when it is unset or whitespace.

When publishing with a custom web root, build targets do not automatically capture manifests outside `wwwroot/**`; applications must separately include manifests and referenced assets in publish items.

Stock Vite omits the `hash` field that DRN tag helpers require for subresource integrity. Add a build step that hashes each manifest entry's final uncompressed `file` bytes with SHA-256 and writes standard Base64 to `hash`, even when deploying only original files. Deploy the manifests together with their assets. See the [Sample Vite plugin](https://github.com/duranserkan/DRN-Project/blob/master/Sample.Hosted/vite.config.plugin.ts) and its [build configuration](https://github.com/duranserkan/DRN-Project/blob/master/Sample.Hosted/vite.config.ts).

If using the Sample plugin, `precompressAssets([])` keeps every original and emits a Brotli sidecar when compression reduces its size. For a Brotli-only deployment, set `brotliOnly` to `true` on each entry whose original you omit and deploy `<file>.br`. Other entries require the original `file`.

During loading, `ViteManifest` rejects manifests outside the resolved root and assets outside their output directory or missing from disk with `ConfigurationException`. Deploy manifests, originals, and sidecars as regular files. Their paths below the web root must be free of symbolic links and reparse points. Normal startup loads manifests during pipeline configuration. Temporary hosts and `SkipValidation` skip that eager check.

Keep manifests and referenced assets under the application's web root, and verify CSS and JavaScript loading after publish.

Missing manifests or unmatched entry names do not by themselves fail startup. An unresolved Vite script or stylesheet entry is omitted and replaced with an HTML comment in every environment, including Production. Verify that each referenced entry exists after the frontend build.

Disable the publish item injection when an application owns this behavior itself:

```xml
<PropertyGroup>
  <DrnHostingViteManifestPublishItemsEnabled>false</DrnHostingViteManifestPublishItemsEnabled>
</PropertyGroup>
```

## Developer Diagnostics

Request logging and diagnostic buffering apply wherever `HttpScopeMiddleware` runs. Detailed exception pages and startup reports are Development features.

Detailed HTTP exception responses require completed MFA and either the `SystemAdmin` role or a `TestPagesAccess` claim set to `true`, including failures on anonymous endpoints. The same check protects the diagnostic JSON fallback. Both responses set `Cache-Control: no-store`. Apply `[DeveloperExceptionPreview]` to preview endpoints and use `DeveloperExceptionAccess.AllowsAsync(settings, httpContext)` for their navigation links.

Hosts can configure `DeveloperExceptionAccess.Policy` with additional requirements or authentication schemes. Replacing the named policy preserves the built-in checks on attributed endpoints. Navigation evaluates the policy against the current page request. If policy evaluation fails during exception handling, the viewer receives a redacted response.

The role check accepts the exact claim types configured in `AuthenticationClaimConfig.Roles`, including its aliases. The role value `SystemAdmin` and permission claim type `TestPagesAccess` are case-sensitive.

Development exception pages opt out of redaction for their log viewer and request details, including headers, cookies, URLs, route values, and buffered bodies. The log viewer uses `ScopedLog.GetLogs(redact: false)`. Emitted diagnostics remain redacted, while scope events retain their contents. Diagnostic capture limits, `[IgnoreLog]`, HTML encoding, access rules, and configuration debug-view protections remain active. Keep these pages and saved startup reports private.

Failures while generating startup reports record the exception type, stack trace, and fixed `ReportGenerationFailed` category in scoped diagnostics. Their exception messages are omitted.

### Logging conventions

`EventId` is provided by .NET's `Microsoft.Extensions.Logging`. It holds a numeric ID and an optional name. Use it with a public static `<Module>LogEvents` catalog. For example, `HostingLogEvents.MfaAuthorizationChallenge` carries ID `7401` and name `MfaAuthorizationChallenge`.

- Define events as `public static readonly EventId` fields in the owning module's `Logging` namespace.
- Give each event a descriptive name and an ID unique within its module. Do not renumber, rename, or reuse published events for different meanings.
- Filter dedicated logs by logger category and event ID. Numeric IDs are not globally unique across applications or libraries.
- Use `ScopeEvent` and `IScopedLog.WithEvent` instead of event dictionaries. Standard fields are `EventId`, `EventName`, `EventOutcome`, and `EventReason`.
- Consumers can define a companion catalog, such as `SampleLogEvents`. Reuse Hosting definitions only for the same event meaning.

Use `IScopedLog` for request and operation diagnostics. Direct `ILogger` calls are appropriate for scope flushing, bootstrap failures, and dedicated audit events. Keep request audit decisions in the scoped log too. Dedicated audit events must not include the full request log.

Every `ScopedLog` has a stable `CorrelationId`. Its `TraceId` is captured from an active W3C activity, or left absent. HTTP `TraceIdentifier` remains separate. `LogScoped` emits the primary event ID with the aggregate. Dedicated audit records use `EventOutcome`, `EventReason`, nullable `TraceId`, and `CorrelationId`. See [Utils OpenTelemetry correlation](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Utils/README.md#opentelemetry-correlation).

### Startup Exception Reports

In Development, if the application fails during `RunAsync`, DRN Hosting attempts to write `StartupExceptionReport.html` beside the application assembly. Report generation is best effort; when no report can be created, use the startup logs. Production and staging use normal startup logs only.

When generated, the report can include:
-   Full stack traces with source code highlighting (if symbols available).
-   Environment details and configuration snapshots.
-   Scoped logs leading up to the crash.

### Browser Error Reports

Derive an application controller from `ClientErrorControllerBase` in `DRN.Framework.Hosting.Controllers` and define its route prefix. The base supplies `[Authorize]`, `[ApiController]` model validation, and `POST Report`. Override `Report` to customize handling and call `base.Report(payload)` to retain the default processing.

Hosting applies a 3,600-byte request body limit to `Report` before model binding. Set the positive integer `DrnAppFeatures:ClientErrorMaxRequestBodyBytes` and restart the app to change it. Explicit request-size metadata on an action override takes precedence.

With [DRN rate limiting](#rate-limiting) enabled, derived controllers share a sliding-window quota per authenticated user, per application instance. It defaults to five requests per 60 seconds. Set `ClientErrorPermitLimit` and `ClientErrorWindowSeconds` under `DrnAppFeatures:DrnRateLimit` and restart the app to change the quota. Excess requests receive HTTP 429 immediately.

The handler requires a scoped user ID and writes accepted reports to the scoped `ClientError` log group. `clientErrorId` correlates browser feedback with the server log independently of the request trace ID. For `url` and URL-valued `source`, capture retains the HTTP(S) origin only and substitutes a redaction marker when no supported origin is available. Ordinary source labels, messages, and stacks use bounded text capture.

#### `ClientErrorPayload` JSON fields

String length limits count UTF-16 code units. The request body limit counts bytes for the whole JSON payload.

| Field | JSON type | Validation |
| --- | --- | --- |
| `clientErrorId` | string or null | Optional. A nonempty value must contain exactly 32 lowercase hexadecimal characters. |
| `message` | string | Required and nonblank. Maximum 500. |
| `source` | string | Defaults to empty. Maximum 200. |
| `line` | integer or null | Optional signed 32-bit integer. |
| `column` | integer or null | Optional signed 32-bit integer. |
| `stack` | string | Defaults to empty. Maximum 2,000. |
| `url` | string | Defaults to empty. Maximum 500. |
| `userAgent` | string | Defaults to empty. Maximum 300. |
| `timestamp` | string | Defaults to empty. Maximum 30. |
| `diagnosticRedacted` | boolean or null | Optional. Indicates that the browser redacted diagnostic values. |
| `diagnosticLimited` | boolean or null | Optional. Indicates that the browser applied diagnostic limits. |

```json
{
  "clientErrorId": "0123456789abcdef0123456789abcdef",
  "message": "The save action failed.",
  "source": "user-action",
  "line": null,
  "column": null,
  "stack": "Error: The save action failed.",
  "url": "https://example.test/profile",
  "userAgent": "Example Browser",
  "timestamp": "2026-11-28T12:00:00Z",
  "diagnosticRedacted": false,
  "diagnosticLimited": false
}
```

Override the protected `CapturePolicy` property to supply application-authored review metadata. The default policy records the exemption for `ClientError.ClientErrorId`. Use a predefined policy authored in code. Explicit classifications control runtime redaction. See the [diagnostic capture contract](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Utils/Logging/Diagnostics/README.md).

### API Failure Responses

DRN Hosting returns `application/problem+json` for API failures with any 4xx or 5xx status (400 through 599). This covers MVC and typed problems, validation, exceptions, and empty authentication, authorization, rate-limit, and missing-route responses. The format applies in every environment, regardless of the Accept header.

Responses include `type`, `title`, numeric `status`, `instance`, and `requestId`. The status matches the HTTP status. `requestId` comes from `HttpContext.TraceIdentifier` and matches the request reference in scoped logs. `instance` defaults to `PathBase + Path`, without the query string. Validation keeps its `errors` dictionary. Explicit problem details and extensions are preserved. Generic exception responses omit exception messages, stack traces, headers, and request bodies.

`[ApiController]` endpoints and endpoints with ASP.NET Core API metadata use this format. For minimal endpoints without inferred API metadata, add `.DisableCookieRedirect()`. Configure path prefixes to identify unmatched API routes and routing-generated 405 responses:

```csharp
using DRN.Framework.Hosting.Middlewares.ApiErrors;

services.Configure<DrnApiErrorOptions>(options => options.PathPrefixes = ["/Api"]);
```

Prefixes default to an empty array. Matching is case-insensitive, respects `PathBase`, and follows path segments: `/Api` does not match `/Apiary`. Prefixes cannot contain a trailing slash, query, fragment, or relative segment. Invalid prefixes fail startup validation. Prefixes and Accept headers do not reclassify matched browser endpoints. Sample and Nexus configure `/Api`.

Authentication, cookie redirects, and fallback authorization remain unchanged. Responses preserve `WWW-Authenticate`, cookies, and `Retry-After`. Use `AddProblemDetails(options => options.CustomizeProblemDetails = ...)` to customize MVC-generated and typed problems. This callback does not run for DRN's generic exception or empty-error responses; use `ScopeContext.Problem` for defaults shared across those paths. Include only public information in custom fields.

API Problem Details use SharedKernel `JsonConventions.DefaultOptions`, including camelCase properties, string enums, and precision-safe 64-bit integers. MVC `AddJsonOptions` and `ConfigureHttpJsonOptions` overrides do not apply to these responses.

Leave `Type` unset for routine failures. Both `throw ExceptionFor.NotFound(...)` and `ScopeContext.Problem.NotFound(...)` produce `NotFoundException.Status = 404`. Hosting sets that HTTP status and infers ASP.NET Core's standard problem type and title. Type precedence is existing response, scoped value, status default, then `about:blank`. Define a stable custom type only when clients need to distinguish a condition beyond HTTP status; changing it changes the public contract.

| Failure | HTTP status | Default problem type |
|---|---|---|
| `ScopeContext.Problem.NotFound(...)` | 404 | `https://tools.ietf.org/html/rfc9110#section-15.5.5` |
| `ScopeContext.Problem.Conflict(...)` | 409 | `https://tools.ietf.org/html/rfc9110#section-15.5.10` |
| Unmapped exception | 500 | `https://tools.ietf.org/html/rfc9110#section-15.6.1` |

Prefer an existing semantic base for custom exceptions. `ConflictException` subclasses inherit 409. Direct `DrnException` subclasses use the supplied status or default to 500. See [inheritance examples](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.SharedKernel/README.md#exceptions).

`HttpScopeMiddleware` selects the status from the caught exception in this order:

| Exception matched | HTTP status |
|---|---|
| `DrnException`, including subclasses | Its declared `Status` |
| `FlurlHttpException`, including subclasses | Uses the upstream HTTP status mapping below |
| `BadHttpRequestException`, including subclasses | Preserves its `StatusCode` exactly: 400 when constructed without an explicit status, otherwise the constructor-supplied status |
| Any other exception | 500 |

For incoming request errors, `new BadHttpRequestException("Invalid request")` yields 400; supplying 413 or 500 preserves that exact status. Server-level rejections outside DRN middleware need not use DRN formatting.

For Flurl, "upstream" is the service called by the outbound request. `GetGatewayStatusCode()` maps `exception.StatusCode` as follows:

| Upstream status on the exception | Application response status |
|---|---|
| Any status from 400 through 499 | The same status, including 401, 403, 404, 408, and 429 |
| 503 Service Unavailable | 503 Service Unavailable |
| 504 Gateway Timeout | 504 Gateway Timeout |
| Any other status, including 500, 501, and 502 | 502 Bad Gateway |
| No status (`null`), such as a connection failure or timeout without an HTTP response | 502 Bad Gateway |

Thus a timeout without an upstream response maps to 502, not 504. Only the status is preserved, not upstream bodies or headers.

Mapping uses the caught exception, not its name, message, `Category`, or inner exception. An ordinary wrapper around a DRN exception therefore defaults to 500. Setting `Type` alone does not change status. Exception messages remain private.

These rules apply before the response starts, with cancellation handled separately. Invalid statuses, including `MaliciousRequestException`, abort. Problem formatting requires eligible API or opted-in HTMX requests and respects endpoint opt-outs; ordinary browser navigation uses HTML errors.

Set only the public error defaults that need additional context before returning an error or throwing a DRN exception:

```csharp
using DRN.Framework.SharedKernel;
using DRN.Framework.Utils.Scope;

ScopeContext.Problem.Detail = "A tag with this name already exists.";
ScopeContext.Problem.Extensions["code"] = "tag_already_exists";
ScopeContext.Problem.Conflict("Duplicate tag detected during creation.");
// same as: throw ExceptionFor.Conflict("Duplicate tag detected during creation.");
```

The same shorthand is available for every `ExceptionFor` factory. Helpers throw immediately and hide their frames from formatted stack traces.

This returns **409 Conflict** with the public detail and `code`. The exception message stays private. `Type`, `Title`, and `Instance` can also be set on `ScopeContext.Problem`. Existing response fields and extension keys take precedence, including titles and types already generated by ASP.NET Core. Scoped defaults fill only null fields and missing extension keys. Standard field names and `errors` are reserved extension keys. This lazy, request-wide object holds one error context. Do not use it for separate concurrent errors. See [scope usage](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Utils/README.md#scope--ambient-context-scopecontext).

Swagger adds one representative 400 response as `application/problem+json` with required `requestId`. Its description explains that the same contract covers all 4xx and 5xx statuses. Other statuses are shown only when declared by the endpoint. Declared validation schemas and custom response types are preserved. Declare custom error bodies with `ProducesResponseType` or minimal API response metadata so Swagger can describe them accurately. Browser and HEAD operations are unchanged.

Apply `[DisableDrnProblemDetails]` from `DRN.Framework.Hosting.Middlewares.ApiErrors` to a controller class or individual action to disable DRN formatting and automatic Swagger error metadata. The attribute is inherited. ASP.NET Core may still produce native Problem Details, including validation responses, without DRN's `requestId`. Exceptions use the existing development diagnostics or production fallback. Authentication and authorization remain unchanged. Unmatched routes still use the configured path prefixes because no endpoint attribute is available.

Custom nonempty bodies are not rewritten. Empty-response handling respects declared content type and length, and disabled status-code pages. HEAD responses have no body. Responses that have started, aborted requests, and errors produced before the application pipeline are outside this contract.

### HTMX Partial Requests

Opt in to the same public Problem Details contract for failed HTMX requests, including Razor page handlers:

```csharp
services.Configure<DrnApiErrorOptions>(options => options.HandleHtmxRequests = true);
```

`HandleHtmxRequests` defaults to `false`. When enabled, requests with exactly one `HX-Request: true` header receive the [API failure contract](#api-failure-responses) for exceptions, eligible empty 4xx/5xx responses, and explicit Problem Details in every environment. This includes preserved status codes, request references, public validation errors, and redacted exception responses.

Authentication, cookie redirects, endpoint opt-outs, and custom non-problem bodies retain their existing behavior. Normal navigation uses browser error pages and Development diagnostics. Opted-in HTMX exceptions return Problem Details instead of invoking `WriteProductionErrorResponseAsync` or displaying the Development exception page.

Razor handlers choose validation representation explicitly. `Page()` with invalid ModelState retains HTML. To select JSON, return an `ObjectResult` containing `ValidationProblemDetails(ModelState)` with status 400 or 422. Use safe public messages, exact posted field names, and an empty key for form-level errors. The browser client must present Problem Details as data and explicitly support any HTML validation swaps. See the [Sample error handling conventions](https://github.com/duranserkan/DRN-Project/blob/master/Sample.Hosted/README.md#error-handling-conventions) for examples.

#### HTMX Toast Notifications

Import `DRN.Framework.Hosting.Extensions` and call `Response.SendToastSuccess("Saved.")` before the response starts. Use `SendToast` to choose a `ToastType` and optionally set the duration in milliseconds.

The extension writes a `showToast` event to `HX-Trigger`. Each call replaces the previous toast and preserves the other events and their inherited targets. Malformed trigger JSON is replaced with a header containing only the toast. The app supplies a browser listener that renders the event. See [Sample notifications](https://github.com/duranserkan/DRN-Project/blob/master/Sample.Hosted/README.md#notification-history) for a client example.

### Custom Error Pages

The framework includes built-in Razor Pages for developer-time exception handling:
-   **RuntimeExceptionPage**: Detailed breakdown of unhandled exceptions with request state and logs.
-   **CompilationExceptionPage**: Visualizes Razor or code compilation errors with line-specific highlighting.

Requests from viewers without diagnostic access and eligible API/HTMX Problem Details skip diagnostic model collection when no post-creation exception filter needs the model. Pre-creation filters run before response selection. Registered post-creation filters receive the populated model in their existing order, unless a pre-filter sets `SkipPostCreationFilter`. Authorized Development HTML diagnostics and explicit `GetExceptionPageModel` calls create the model.

Configure application-owned browser pages by overriding `DrnProgramBase.ConfigurePages(DrnPageOptions)` (or calling `services.Configure<DrnPageOptions>(...)`):

```csharp
protected override void ConfigurePages(DrnPageOptions options)
{
    options.ServerErrorPage = Get.Page.Root.SomethingWentWrong;
    options.NotFoundPage = Get.Page.Root.NotFound;
    options.BadRequestPage = Get.Page.Root.BadRequest;
}
```

`DrnPageOptions` is in `DRN.Framework.Hosting` and configures host-level error pages and `FaviconUrl` (configure Identity confirmation pages on `DrnIdentityOptions.EmailConfirmation.ResultPage`). Error page models are in `DRN.Framework.Hosting.Middlewares.ExceptionHandler`. Use Razor page names under `Pages`, without `.cshtml`. Each page option defaults to `null`, independently disabling that custom page. Startup validation (`ValidateEndpoints`) verifies both syntax and that each configured Razor page exists with an assignable `PageModel` type.

The application's Razor page uses `@model DRN.Framework.Hosting.Middlewares.ExceptionHandler.ServerErrorPageModel` (or a subclass). This anonymous, non-cacheable model exposes `RequestId` and returns HTTP 500 on direct GET requests. Keep its content generic and use a layout that does not require authentication or depend on application data.

Hosting renders the configured page for browser 5xx exceptions when the viewer lacks diagnostic access, and for bodyless HTML 5xx responses. This includes Development requests. Rendering requires an explicit `text/html` Accept value and preserves the status, request reference, and deployment prefix. If rendering the configured page fails before the response starts, viewers without diagnostic access receive redacted plain text.

`NotFoundPage` uses `@model DRN.Framework.Hosting.Middlewares.ExceptionHandler.NotFoundPageModel` (or a subclass). This anonymous, non-cacheable model returns 404 on direct GET. Hosting renders it for bodyless browser HTML 404 responses and for browser exceptions mapped to 404 when the viewer lacks diagnostic access. It preserves the status and request reference. API failures use Problem Details JSON. Missing routes pass through the application's authorization and fallback policies before they can return 404.

`BadRequestPage` uses `BadRequestPageModel` (or a subclass) and follows the same HTML rendering rules for bodyless browser 400 responses and browser exceptions mapped to 400. Direct GET requests return 400. API validation retains its errors and includes the common request reference.

All three models expose `RequestId` from `HttpContext.TraceIdentifier` and a virtual `OnInitialize()` hook invoked on both direct GET requests and `ErrorPageRenderer` renders (after `RequestId` is populated). Internally rendered pages retain the original request's reference. Direct visits use the page request's reference. Display it as a request reference for support, without exception details. `ErrorPageRenderer` activates each page's declared `PageModel` (including subclasses with DI constructor injection) inside the render's child DI scope on a synthetic `HttpContext`, with `ViewData` and `PageContext` initialized before the configure callback runs. Keep their layouts independent of `HttpContext.User` and `Request.Path`.

For other browser response formats, derive from `DrnExceptionHandler`, register it for `IDrnExceptionHandler`, and override `WriteProductionErrorResponseAsync(HttpContext)`. Preserve the HTTP status and omit exception details. Supported API failures use the shared JSON contract described above.

For a 403 page, use `@model DRN.Framework.Hosting.Middlewares.ExceptionHandler.AccessDeniedPageModel` (or a subclass overriding `OnGet()`). It allows anonymous access and disables caching. To preserve the denied request's reference across a cookie redirect, configure the application cookie after registering Identity and assigning other redirect callbacks:

```csharp
services.ConfigureApplicationCookie(options =>
{
    options.AccessDeniedPath = "/AccessDenied";
    options.Events.PreserveAccessDeniedRequestId();
});
```

`PreserveAccessDeniedRequestId()` is in the same namespace and requires MVC TempData services. It preserves the existing callback and stores the reference only for 302 redirects, leaving API 401/403 responses unchanged. `AccessDeniedPageModel` returns 403 on GET and consumes the stored reference once. Direct visits otherwise use their own `HttpContext.TraceIdentifier`. This is separate from `DrnPageOptions` status-page rendering. If the cookie scheme uses `EventsType`, call the extension on that events instance instead of `options.Events`.

### Request Body Buffering

Diagnostic capture retains HTTP status, authentication outcome, and rate-limit metadata. `Request_IpAddress` records the remote IP as text or an empty string. Nonempty `l5d-client-id` headers are logged directly. Backend runtime does not match names or configured paths, including request query/form names. Explicit classifications and capture bounds remain authoritative. Rate-limit rejection identifiers retain separate protection. SharedKernel analyzers check statically known names and project paths. Scoped logs preserve classification metadata for redacted reads. See the [diagnostic contract](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Utils/Logging/Diagnostics/README.md).

Request diagnostics buffer POST, PUT, and PATCH bodies only when `Content-Length` is known and within the configured limit. Kestrel request-size limits still apply.

Scoped request logs omit the incoming request body. Detailed exception models use the buffered body subject to the diagnostic content-type and size limits.

Apply the [application responsibilities for dynamic data](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Utils/Logging/Diagnostics/README.md) when capturing request values.

Scoped HTTP diagnostics, startup reports, and developer-page copies use the [central diagnostic policy](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Utils/Logging/Diagnostics/README.md). Explicit classifications control redaction. Explicit URLs still remove credentials. Text remains bounded without content scanning. Original exception/context objects remain available to filters and DiagnosticSource subscribers, which own their export policy. Classify typed members and dictionary entries explicitly. This does not add body capture or change public Problem Details.

**Configuration** via `DrnAppFeatures` (in `appsettings.json`):

| Key                       | Type   | Default        | Effect                                               |
|---------------------------|--------|----------------|------------------------------------------------------|
| `DisableRequestBuffering` | `bool` | `false`        | Disables this diagnostic buffering feature |
| `MaxRequestBufferingSize` | `int`  | `0` (uses 30,000) | Max bytes to buffer. Values below 10,000 use the 30,000-byte fallback |

```json
{
  "DrnAppFeatures": {
    "DisableRequestBuffering": false,
    "MaxRequestBufferingSize": 50000
  }
}
```

> [!NOTE]
> Skipped reads return a reason, such as an unknown Content-Length or a length above the configured byte limit.

## Modern HTTP Standards

`HttpScopeMiddleware` applies these defaults to responses passing through the request scope:

-   **303 See Other**: Middleware converts `302 Found` to `303 See Other`. For example, a redirect after form submission uses GET for the destination. Use `307` or `308` when the destination must preserve the request method.
-   **Secure Caching Default**: Dynamic responses that do not set their own `Cache-Control` receive `no-store, no-cache, must-revalidate`. Explicit response caching directives take precedence, while static assets opt into public caching.

## Static Asset Compression

DRN does not compress responses at runtime. Compress static assets during the frontend build and deploy the generated files with their Vite manifests. Original assets, Razor HTML and API JSON are served uncompressed on HTTP and HTTPS.

Static files default to one-year public caching. `/robots.txt` requires cache revalidation by default, with no application configuration needed. Add or customize response headers at startup:

```csharp
using DRN.Framework.Hosting.DrnProgram;
using Microsoft.Net.Http.Headers;

builder.Services.Configure<DrnStaticFileHeaderOptions>(options =>
{
    options.Set(new DrnStaticFileHeaderRule("/downloads/guide.pdf", HeaderNames.ContentDisposition,
        "attachment", DrnStaticFileHeaderBehavior.IfMissing));
});
```

`Set` adds or updates a rule by path and header name. `Override` replaces the response header and is the default. `IfMissing` preserves an existing header. Use `Remove("/robots.txt", HeaderNames.CacheControl)` to remove the default exception and restore normal static-file caching.

Paths match exactly and case-insensitively, excluding query strings, deployment prefixes, and `StaticFileOptions.RequestPath`. Wildcards are unsupported. Invalid paths and headers are rejected. Header values are validated at startup against Kestrel's `ResponseHeaderEncodingSelector`, which defaults to ASCII. Custom encodings remain supported, but unrepresentable values are rejected instead of replaced. Rules apply to public static files and do not change access control.

Deploy the files declared by each Vite manifest. Use `ViteManifestItem.BrowserPath` for the deployed URL and `Path` for the logical original path. Script, stylesheet and preload TagHelpers link directly to the Brotli file when present at manifest load, or to the original otherwise. Direct Brotli URLs require a Brotli-capable browser. The URL includes the request path base, and subresource integrity uses the build-time hash of the decoded bytes. ASP.NET Core static files serve the compressed bytes with `Content-Encoding: br` and the original media type.

The Sample Vite build uses Brotli quality 11. Original and Brotli assets have separate URLs and can be cached independently.

## Local Development Infrastructure

Use `DRN.Framework.Testing` to provision Postgres during local Development without manual Docker management. The following setup keeps Testcontainers dependencies in Debug builds and explicitly enables local dependency launch.

### 1. Add the Debug-Only Package

NuGet consumers should reference the `DRN.Framework.Testing` version matching `DRN.Framework.Hosting`:

```xml
<ItemGroup Condition="'$(Configuration)' == 'Debug'">
    <!-- Replace VERSION with the DRN.Framework.Hosting version in use. -->
    <PackageReference Include="DRN.Framework.Testing" Version="VERSION" />
</ItemGroup>
```

Repository contributors may use the sibling project reference instead.

### 2. Enable External Dependency Launch

Add the explicit opt-in to `appsettings.Development.json`:

```json
{
  "DrnDevelopmentSettings": {
    "LaunchExternalDependencies": true
  }
}
```

External dependencies launch only for a Development host with this setting enabled. Test and temporary hosts are excluded.

### 3. Configure Startup Actions

Implement `DrnProgramActions` to launch the configured local dependencies.

```csharp
#if DEBUG
using DRN.Framework.Testing.Extensions;

public class SampleProgramActions : DrnProgramActions
{
    public override async Task ApplicationBuilderCreatedAsync<TProgram>(
        TProgram program, WebApplicationBuilder builder,
        IAppSettings appSettings, IScopedLog scopedLog)
    {
        var options = new ExternalDependencyLaunchOptions
        {
            PostgresContainerSettings = new() 
            { 
                Reuse = true, // Faster restarts
                HostPort = 6432 // Avoid conflicts with local Postgres
            }
        };

        // When enabled, starts missing containers and updates AppSettings.
        await builder.LaunchExternalDependenciesAsync(scopedLog, appSettings, options);
    }
}
#endif
```

## Hosting Utilities

### IAppStartupStatus

Singleton gate for background services that need to wait until the host has fully started before executing.

```csharp
using DRN.Framework.Hosting.Utils;
using DRN.Framework.Utils.DependencyInjection.Attributes;
using Microsoft.Extensions.Hosting;

[HostedService]
public sealed class MyWorker(IAppStartupStatus startupStatus) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!await startupStatus.WaitForStartAsync(stoppingToken))
            return;

        // The application has started.
    }
}
```

`[HostedService]` is discovered when the worker's assembly is registered with `AddServicesWithAttributes()`.

### IServerSettings

Resolves bound server addresses from Kestrel. Normalizes wildcard hosts (`0.0.0.0`, `[::]`, `+`, `*`) to `localhost` for internal self-requests. Prefers HTTP over HTTPS to avoid TLS overhead.

```csharp
using DRN.Framework.Hosting.Utils;

public class MyService(IServerSettings server)
{
    public void LogAddresses()
    {
        var loopback = server.GetLoopbackAddress();   // e.g. "http://localhost:5988"
        var all = server.GetAllAddresses();            // All normalized bound addresses
    }
}
```

## Global Usings

Suggested global usings for Hosted applications to reduce boilerplate:
```csharp
global using DRN.Framework.Hosting.DrnProgram;
global using DRN.Framework.Hosting.Endpoints;
global using DRN.Framework.Utils.DependencyInjection;
global using DRN.Framework.Utils.Logging;
global using DRN.Framework.Utils.Settings;
global using Microsoft.AspNetCore.Mvc;
```

---

## Related Packages

- [DRN.Framework.SharedKernel](https://www.nuget.org/packages/DRN.Framework.SharedKernel/) - Domain primitives and exceptions
- [DRN.Framework.Utils](https://www.nuget.org/packages/DRN.Framework.Utils/) - Configuration and DI utilities
- [DRN.Framework.EntityFramework](https://www.nuget.org/packages/DRN.Framework.EntityFramework/) - EF Core integration
- [DRN.Framework.Testing](https://www.nuget.org/packages/DRN.Framework.Testing/) - Testing utilities

For complete examples, see [Sample.Hosted](https://github.com/duranserkan/DRN-Project/tree/master/Sample.Hosted).

---

Documented with the assistance of [DiSC OS](https://github.com/duranserkan/DRN-Project/blob/develop/.agent/rules/DiSCOS.md)

---
**Semper Progressivus: Always Progressive**
