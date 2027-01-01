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
- Use [`ScopeContext.Cookies`](#cookies-and-consent) for application preferences. Most pages need no [CSP configuration](#route-specific-security-headers).
- **Startup**: `DrnProgramBase` provides hooks for registration, middleware, and validation.
- **Routing**: Typed controller endpoint accessors bind to mapped routes; page accessors generate Razor paths.
- **Local infrastructure**: `DRN.Framework.Testing` can start PostgreSQL and Mailpit in Development.
- **Frontend**: Razor TagHelpers handle Vite manifests, CSP nonces, and HTMX CSRF headers.

Under [DRN project conventions](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.SharedKernel/CONVENTIONS.md#project-identity-by-convention), put the entry point in `<organization>.Hosted[.<module>]` and match the root namespace to the project name.

## Table of Contents

- [QuickStart: Beginner](#quickstart-beginner)
- [QuickStart: Advanced](#quickstart-advanced)
- [Lifecycle & Execution Flow](#lifecycle--execution-flow)
- [DrnProgramBase Deep Dive](#drnprogrambase-deep-dive)
- [Configuration](#configuration)
- [Security Features](#security-features)
  - [Identity registration](#add-drn-identity-to-a-host) · [Application cookies](#application-cookie-defaults) · [Sign-in](#registration-and-sign-in) · [Pending accounts](#upgrading-pending-registrations)
  - [Email delivery](#queued-email) · [Renewal](#renewal-and-assurance) · [Revocation](#identity-revocation-contract)
  - [Browser security](#browser-security) · [Cookies and consent](#cookies-and-consent) · [Endpoint CSP](#route-specific-security-headers) · [Rate limiting](#rate-limiting)
- [Source-Known Controllers](#source-known-controllers)
- [Endpoint Management](#endpoint-management)
- [File Upload Validation](#file-upload-validation)
- [Razor TagHelpers](#razor-taghelpers)
- [Developer Diagnostics](#developer-diagnostics)
- [Browser Error Reports](#browser-error-reports)
- [API Failure Responses](#api-failure-responses)
- [Custom Error Pages](#custom-error-pages) · [Confirmation UI](#configure-confirmation-ui-in-a-consuming-app)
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

Reference the beginner web project from a [DRN integration test project](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Testing/README.md#example-test-project-csproj-file). Add [test settings](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Testing/README.md#test-settings) to the test project and copy them to its output directory. `CreateClientAsync` starts shared PostgreSQL even for this endpoint, so Docker must be available.

```csharp
using System.Net;
using System.Net.Http.Json;
using AwesomeAssertions;
using DRN.Framework.Testing.Contexts;
using DRN.Framework.Testing.DataAttributes;
using DRN.Framework.Utils.Models.Sample;
using Xunit;

public class WeatherForecastTests
{
    [Theory, DataInline]
    public async Task WeatherForecast_Should_Return_Data(DrnTestContext context)
    {
        using var client = await context.ApplicationContext.CreateClientAsync<Sample.Hosted.Program>();
        using var response = await client.GetAsync("WeatherForecast");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = await response.Content.ReadFromJsonAsync<IEnumerable<WeatherForecast>>();
        data.Should().NotBeEmpty();
    }
}
```

`ApplicationContext` writes to the current xUnit output helper only with a debugger attached. Omit `ITestOutputHelper` from `[DataInline]` parameters for application logging.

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

Omit `SourceKnownIdSettings` to use the built-in defaults. Supply any overrides before startup or first ID/epoch use, including historical reads. Both values then freeze, even if the generation-time check fails. Keep the epoch unchanged across every service and restart using the dataset because IDs do not store their origin. See the [Utils time contract](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Utils/README.md#trusted-minimum-utc) for input formats, rounding, and historical reads.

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
| **Security** | [`ConfigureCspPolicies`](#route-specific-security-headers) | Add a named variation of the default CSP for specific endpoints. |
| **Security** | `ConfigureSecurityHeaderPolicyBuilder` | Advanced conditional security policies (e.g., per-route CSP). |
| **Cookies** | [`ConfigureCookies`](#cookies-and-consent) | Customize application cookies by purpose. Ordinary preferences need no setup. |
| **Cookies** | `ConfigureCookiePolicy` | Set GDPR consent logic and security attributes for all cookies. |
| **Cookies** | `ConfigureCookieTempDataProvider` | Configure TempData cookie settings (HttpOnly, IsEssential). |
| **Pages** | `ConfigurePages` | Configure browser error pages, the favicon, confirmation responses and MFA navigation via `DrnPageOptions`. |
| **Identity** | `ConfigureIdentityOptions` | Customize password policy, confirmation email delivery, [application cookies](#application-cookie-defaults) and renewal. |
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
| `ValidateEndpoints` | Binds controller accessors, validates configured pages and resolves defaults from mapped Razor pages. Confirmation page checks require confirmation services. |
| `ValidateServicesAsync` | Checks that services registered by attribute resolve at startup. |
| `IDrnStartupCheck` | Register additional checks to run after service validation and before `ApplicationValidatedAsync`. A failed check stops startup. |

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

Set `DrnPageOptions.FaviconUrl` to a local asset such as `/images/icon.svg` or `~/images/icon.svg` to customize the Swagger UI tab icon. Both forms read back as `/images/icon.svg`. Omit the deployment prefix. Swagger UI preserves it even under nested routes. Remote URLs, query strings and traversal segments are rejected. Null keeps the default icon.

In a Razor layout, import the [DRN TagHelpers](#razor-taghelpers) and inject `IOptions<DrnPageOptions>` as `PageOptions`. The configured icon receives the deployment prefix automatically.

```razor
@if (PageOptions.Value.FaviconUrl is { } faviconUrl)
{
    <link rel="icon" href="@faviconUrl"/>
}
```

Swagger documents pagination cursors, counts and `PaginationResultModel<T>` responses. Query schemas omit calculated fields, preserve prefixes and mark defaulted inputs as optional. JSON bodies keep their required members. Document application-specific page sizes and jump limits in `EndpointDescription`.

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

DRN shuts down its isolated bootstrap and host logging factories on disposal by default. Keep `NLogOptions.ShutdownOnDispose` enabled when replacing the options. If you register an existing `NLogLoggerProvider` instance, you retain responsibility for its disposal. If application configuration or validation fails after the build, DRN disposes the application before propagating the startup error.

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
| Razor assets | Slash-prefixed paths are application-relative by default. Use `drn-asset="false"` for an asset served from the origin root. |
| C# URL generation | Use MVC page/action routing or request-aware `LinkGenerator`. Use `Url.Content("~/...")` for application-relative paths. |
| Endpoint accessors | Import `DRN.Framework.Hosting.Extensions` and use `Url.Endpoint(Get.Endpoint.QA.Tag.GetAsync, new { id })`. |
| Configured paths | Use `Request.ApplicationUrl(path)` from `DRN.Framework.Hosting.Extensions` for application-owned `/...`, `~/...`, or `~` root paths, including assets and MFA destinations. Queries and fragments are retained. Other URLs are unchanged. |

Validate return URLs with `Url.IsLocalUrl` and redirect unchanged. Never pass resolved URLs through `ApplicationUrl`. Deployment prefixes and route segments are separate, even when both are `/api`. A leading `/` refers to the origin root in JavaScript, navigation links and form actions. See [Razor TagHelpers](#razor-taghelpers) for asset handling.

Configure local MFA destinations without the deployment prefix. Redirects add `PathBase` and preserve the destination's query and fragment. Only a login redirect triggered by a downstream HTTP 401 adds the original public path and query as `ReturnUrl`.

Choose an `IPageUtils.RenderPageAsync<TModel>` overload by who owns the model.

- Pass `model` to render a compatible instance you own and dispose.
- Pass `configureModel` to let DRN create the declared page model through DI. The callback receives initialized `PageContext` and `ViewData`. DRN disposes the model and render scope even on failure, awaiting asynchronous disposal.

Pass `parentContext` to preserve the request's `TraceIdentifier`, `PathBase` and CSP nonce. Both overloads support `_ViewStart`, layouts and endpoint links, even on unmatched requests.

`Url.Endpoint` requires metadata populated by DRN startup validation. It uses MVC's effective action name and destination area without modifying supplied route values. Missing endpoint bindings and missing or ambiguous MVC action metadata throw `ConfigurationException`. When MVC cannot generate a URL or URI for the supplied values, `Url.Endpoint` and `LinkGenerator.GetUriByEndpoint` throw `InvalidOperationException`. Existing `ApiEndpoint.Path(...)` methods remain available. Keep static `Get` accessors request-independent.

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

  A nonempty `KnownIPNetworks` list replaces the loopback defaults, including ASP.NET Core's implicit loopback proxies. `KnownProxies` adds individual proxies while retaining configured networks.

  - To trust **individual proxies only**, override `ConfigureForwardedHeadersOptions` and clear both collections before adding trusted entries.
  - Preserve the original `Host` at the proxy, or add `XForwardedHost` through `ForwardedHeaders:ForwardedHeaders` or `ConfigureForwardedHeadersOptions`. Use explicit trusted proxies and strict `AllowedHosts`.
  - Without trusted forwarding, proxied requests share the proxy IP and its **rate limit**.

## Security Features

The defaults in this section apply to `AppBuilderType.DrnDefaults` when the base lifecycle hooks are preserved. Other builder modes require the application to configure its complete security and middleware pipeline.

### MFA

Multi-factor authentication (MFA) is required by default, including on endpoints with role or named policies.

Use `[AllowAnonymous]` for public endpoints such as login. Authenticated endpoints have two separate MFA exemption paths:

| Path | Requirement |
| --- | --- |
| `AuthPolicy.MfaExempt` | Authentication without MFA. Add a scheme restriction if required. |
| `ConfigureMFAExemption` | An eligible scheme must also be selected by the endpoint policy or default authentication scheme. |

For restricted enrollment or challenge access, use the Identity policies below. They add scheme and credential-state checks.

`AddDrnIdentity` uses the [ASP.NET Core composite scheme](https://github.com/dotnet/aspnetcore/blob/v11.0.1/src/Identity/Core/src/IdentityServiceCollectionExtensions.cs) by default. It tries bearer authentication first. It only checks application cookies when the request has no bearer token.

#### Configuration

Enable browser redirects in [`ConfigurePages`](#custom-error-pages). If each [Identity MFA page](#identity-mfa-razor-pages) has a unique static route and the generated identities match your browser paths, only `options.MfaRedirection.Enabled = true;` is needed. The following host uses custom routes for its dashboard and challenge.

```csharp
protected override void ConfigurePages(DrnPageOptions options)
{
    options.AppPages = ["/workspace", "/account/verify"];
    options.MfaRedirection.Enabled = true;
    options.MfaRedirection.MfaLoginUrl = "/account/verify";
}
```

Select exact application paths. [Generated Razor identities](#automatic-hosted-accessors) can differ from URLs for custom routes, Areas and aliases. Assigning `AppPages` replaces the entire selection. Unmatched requests and known API endpoints keep their usual HTTP responses. An authenticated user on an MFA-exempt policy still has to satisfy its other requirements. Pending credentials remain restricted.

Treat MFA destinations as trusted configuration. Prefer local paths. A downstream 401 can send the public return path and query to a configured external login. Keep sensitive callback URLs outside the selection. Configure cookie login and logout paths to point to actual handlers. Supply explicit URLs when using a different authentication scheme.

Override `ConfigureMFAExemption()` only for eligible schemes selected by the policy or default authentication scheme.

`ConfigureAuthenticationClaims` defaults to Identity claim types and `amr=mfa`. See [Renewal and assurance](#renewal-and-assurance) for custom mappings and their requirements.

Use `IScopedUser` for repeated claim reads in an authorized endpoint. `DrnSignInManager` updates the built-in `ScopedUser` after successful sign-in, refresh and sign-out. Read the new snapshot after each transition. A policy can select a different principal from the default authentication scheme. Evaluate `context.User` in authorization handlers and the original ticket during renewal. Check mutable account state against the store.

For example, register `ApiKey`, add it to the exemption list, and select it in an API policy that requires an API scope. Listing `ApiKey` alone does not let it access default endpoints using `Identity.BearerAndApplication`. Programmatic MFA checks without an HTTP policy context require completed MFA.

MFA works without ASP.NET Core Identity. For external providers, configure `MfaClaimConfig` with accepted values and `TrustedIssuers`. Apply `[NoReferrer]` to sensitive callbacks and use `AuthAuditLogging` for correlated events.

#### Step-up challenges (`IMfaChallengeHandler`) and claim preservation (`MfaClaimPreservation`)

Register `IMfaChallengeHandler` to request additional verification from your identity provider. With global MFA enabled, the handler runs when an authenticated user meets every requirement except MFA. A missing role or another failed requirement still produces the usual denial.

Return `true` after starting the challenge. Return `false` to use the default forbid response. Verify the provider's returned evidence before granting access.

For OpenID Connect, configure the provider's assurance parameters in the outgoing authorization request. Check correlation and nonce cookie settings against the callback method and host SameSite policy. Validate the returned issuer, account and assurance claims before accepting the step-up.

Use `MfaClaimPreservation.RemoveCeremonyClaims` to remove unverified MFA claims and timestamps. During refresh, reject the ticket if `MfaClaimPreservation.Preserve` returns `false`. It requires a matching account and issuer and rejects conflicting setup and challenge states. It prefers an identity with both the MFA marker and `auth_time` from the subject issuer.

#### Absent or incomplete authentication configuration

Identity is optional. `ConfigureIdentityOptions` alone supplies settings. Register authentication, challenge and forbid schemes for protected endpoints. Select them explicitly when several are available. A missing challenge or forbid scheme can cause HTTP 500. Anonymous endpoints can run without a scheme.

Startup validates email confirmation when you register the mail queue through either DRN Identity method, `RegisterResendQueue` or `RegisterFallback`.

#### Add DRN Identity to a host

Register the user store once. If your infrastructure module already provides it, only call `AddDrnIdentity<AppUser>()` in the host. DRN Hosting binds the [SMTP settings](#smtp-delivery) automatically.

For standalone ASP.NET Core, register `AppIdentityContext` and supply `IAppSecuritySettings` for the protected store. Load a stable, randomly generated seed of at least 58 characters from a secret provider. Never use the default or sample seed. Before calling `AddDrnIdentity`, register the concrete `SmtpEmailSettings` as shown below or replace that registration with your own `IEmailSender<AppUser>`.

```csharp
using DRN.Framework.EntityFramework.Context.Identity;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.SharedKernel;
using DRN.Framework.Utils.Settings;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

var features = configuration.GetSection(nameof(DrnAppFeatures)).Get<DrnAppFeatures>()
    ?? throw ExceptionFor.Configuration("Configure the Identity store seed.");
var security = new AppSecuritySettings(features);
security.RequirePrivateSeed();
services.AddSingleton(features);
services.AddSingleton<IAppSecuritySettings>(security);

services.AddIdentityCore<AppUser>()
    .AddRoles<IdentityRole>()
    .AddDrnEntityFrameworkStores<AppIdentityContext>();

services.AddSingleton(configuration.GetSection(SmtpEmailSettings.Section).Get<SmtpEmailSettings>()
    ?? throw ExceptionFor.Configuration("Configure SMTP delivery."));
services.AddDrnIdentity<AppUser>();
```

Use the same user type in both registrations. See the [protected store requirements](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.EntityFramework/README.md#protected-identity-stores-adddrnentityframeworkstores).

DRN reports invalid Identity setup with `ConfigurationException`. Check the registered user store, authenticator provider name, application cookie handler, antiforgery header and token, confirmation route and MFA destinations. ASP.NET Core options validators continue to throw `OptionsValidationException`.

`AddDrnIdentity` requires Identity schema v3 or later and confirmed email. It sets MFA as the default and fallback policy and includes enrollment, challenges, cookie renewal, audits and email delivery. Passwords require at least eight characters, uppercase and lowercase letters, a digit and a symbol. Five failed attempts lock the account for five minutes by default.

In a standalone host, add controllers, call `UseAuthentication()` before `UseAuthorization()`, and map the controllers. Give the confirmation route the name in `EmailEndpoint.EndpointName`. For example, use `AccountsController.ConfirmEmail` with `new ApiEndpoint(typeof(AccountsController), nameof(AccountsController.ConfirmEmail))` in both registration and management controllers. Configure `AllowedHosts` and trusted proxies for the public origin and path prefix used in email links.

Use `ConfigureIdentityOptions` or the `AddDrnIdentity` callback to customize these settings. Use `AddDrnIdentity<AppUser, AppSignInManager>()` for a custom sign-in manager.

#### Production storage

Outside Development both DRN Identity registrations check for an encrypted, persistent ASP.NET Core Data Protection key ring and a scoped user store supporting staged writes and serialized attempts. Use a stable application name and the same key ring across replicas of one application. Isolate unrelated apps and environments. Mount the directory privately and give the service account access to the certificate and its private key.

```csharp
services.AddDataProtection()
    .SetApplicationName("Contoso.Accounts.Production")
    .PersistKeysToFileSystem(new DirectoryInfo("/var/lib/contoso/shared-keys"))
    .ProtectKeysWithCertificate(certificate);
```

Keep prior decryption certificates available through key rotation. The default check rejects ASP.NET Core's implicit local-profile key directory (`FileSystemXmlRepository.DefaultKeyStorageDirectory`), Windows `RegistryXmlRepository`, and Windows `DpapiXmlEncryptor` fallbacks alongside unconfigured or ephemeral providers. If the platform manages a local or default key ring, configure `DrnIdentityOptions.ValidateDataProtection` to verify persistence and encryption and throw on failure. Operators must verify storage survives replacement and recovery.

Nexus reads `DataProtection:KeyDirectory` (absolute non-default path), `DataProtection:CertificateThumbprint` and an optional `DataProtection:ApplicationName` (default `DRN.Nexus.Identity`). Outside Development, Nexus requires `DataProtection:KeyDirectory` unless another persistent key repository or `DrnIdentityOptions.ValidateDataProtection` is configured. Sample persists keys in PostgreSQL. Both hosts default to Production. Set `AllowedHosts` to the public host names and explicitly select Development for local use.

#### Application cookie defaults

With `AddDrnIdentity`, application tickets default to `SameSite=Strict`. A browser following a link from another site omits the ticket on the first request. Use the [login continuation](#identity-mfa-razor-pages) to check for an existing session before showing the password form.

The protected browser ticket carries the original sign-in time and any per-ticket Strict restriction. Hosting requires neither ASP.NET Core Session nor a server-side ticket store. Requests can move between replicas without load balancer affinity. Share the Identity database, application seed, Data Protection key ring, decryption material and application name within a deployment. Keep clocks synchronized and cookie settings consistent.

To let external links open authenticated pages on the initial top-level GET, opt into `SameSite=Lax` for completed sign-ins. Keep the global minimum Strict.

```csharp
services.ConfigureApplicationCookie(options => options.Cookie.SameSite = SameSiteMode.Lax);
```

You can set `Cookie.SameSite` before or after `AddDrnIdentity`. Later host settings take precedence. Restricted MFA tickets stay Strict.

Register cookie events such as `OnSigningIn` **after** `AddDrnIdentity` with `ConfigureApplicationCookie`, or use `ApplicationCookie.Configure` in `ConfigureIdentityOptions`. [ASP.NET Core Identity replaces earlier event delegates](https://github.com/dotnet/aspnetcore/blob/v11.0.1/src/Identity/Core/src/IdentityCookiesBuilderExtensions.cs#L43-L53). On a Lax scheme, setting `context.CookieOptions.SameSite = SameSiteMode.Strict` in `OnSigningIn` keeps that ticket Strict through sliding and security stamp renewals.

Changing the scheme affects new and renewed cookies. An existing Lax cookie can still accompany an external link until replacement or expiry. An existing Strict cookie can still be absent on first entry. For an immediate cutover, change the application cookie name on all replicas together and require a fresh sign-in.

| Cookie owner and purpose | Effective SameSite in the default DRN pipeline | HttpOnly | Lifetime |
|---|---|---|---|
| Identity completed application ticket, including renewal and chunks | Strict or explicit Lax | Yes | Session or persistent, subject to ticket expiry |
| Restricted application ticket for setup or challenge | Strict | Yes | Five minutes maximum, no refresh |
| Identity two-factor user ID and temporary external ticket | Strict | Yes | Five-minute tickets |
| Identity remembered browser, when allowed | Strict | Yes | Persistent, 14-day scheme default |
| Antiforgery and MVC TempData | Strict | Yes | Browser session by default |
| DRN application cookies and other server writes | Strict | DRN defaults to yes, others choose | DRN defaults to session, others choose |
| Server consent and Sample browser preferences | Strict for server writes, Lax for Sample's browser write | No | 365 days |

Server cookies through the default policy require Secure outside Development and follow the request scheme in Development. Browser scripts bypass that policy. Sample uses Secure on HTTPS. The default policy keeps expired chunks and deletions Strict. Host append callbacks can further restrict each write.

The Lax exception requires DRN's application cookie handler and either its default manager or the built-in `ChunkingCookieManager`. Replacing the handler or using a custom manager, including a subclass, keeps the Strict minimum for sign-in and renewal through the default pipeline.

DRN's handler caps a renewed persistent cookie's expiry at the original session deadline. A replacement handler must enforce that browser expiry itself. With DRN's validation events intact, the server still rejects the ticket at the original deadline even if the browser continues sending it.

Keep GET and HEAD free of account changes. Protect every cookie-authenticated mutation, including HTMX and API requests, with antiforgery or a verified equivalent. Razor Pages validates form POSTs automatically. Review MVC and Minimal API endpoints individually. Sample and Nexus require the request token for cookie-authenticated Identity management POSTs. See [ASP.NET Core antiforgery](https://learn.microsoft.com/en-us/aspnet/core/security/anti-request-forgery?view=aspnetcore-11.0) and [OWASP CSRF prevention](https://cheatsheetseries.owasp.org/cheatsheets/Cross-Site_Request_Forgery_Prevention_Cheat_Sheet.html).

External provider correlation and OIDC nonce cookies are separate from the Identity external ticket. The Strict minimum can block a callback that needs `SameSite=None; Secure`. Verify the actual provider callback, scope any exception to that protocol and retain Strict for unrelated writes. See [ASP.NET Core SameSite defaults](https://learn.microsoft.com/en-us/aspnet/core/security/samesite?view=aspnetcore-11.0).

`AddDrnIdentity` sets a 24-hour ticket lifetime for `Identity.Application`. Sliding expiration, `HttpOnly`, essential status and the `ReturnUrl` query parameter retain their ASP.NET Core defaults. With `IAppSettings`, DRN sets the cookie name with [`settings.GetCookieName("Identity")`](#cookies-and-consent) and uses the PascalCase application name for the claims issuer. Changing the cookie name requires existing users to sign in again.

Outside Development the default Identity application, challenge and remembered-client cookies require HTTPS. Root deployments add a `__Host-` prefix when the cookie is secure, scoped to `/` without a domain, and not already prefixed with `__Host-` or `__Secure-`. A forwarded path prefix, custom domain or path, or lowered `SecurePolicy` over HTTP keeps the unprefixed name. Configure these settings on the scheme. Per-request overrides that invalidate a generated `__Host-` prefix throw before the cookie is written.

`AddDrnIdentity` installs a 24-hour absolute session cap. To change it, call `AddDrnIdentityMfaPolicies(maxSessionLifetime)` **after** `AddDrnIdentity`. An earlier cap is overwritten. This ordering requirement does not apply to `AddDrnIdentityApiEndpoints`, which leaves MFA policies to the host. Choose a cap from one second through 365 days.

The original deadline limits tickets and persistent cookie expiry through sign-in callbacks, sliding renewal and stamp renewal. Callbacks may shorten the session. Users with cookies that lack a session start must sign in again. Confirmation and password setup or reset tokens have a separate one-hour default lifetime.

In a `DrnProgramBase` host, mark the login and logout Razor page models with `[IdentityLoginPage]` and `[IdentityLogoutPage]` from `DRN.Framework.Hosting.Identity`. Use `AccessDeniedPageModel` or a subclass for access denied. Each destination needs one model and one linkable static GET path under `Pages/`. The markers select destinations only. Set anonymous access explicitly where required. Missing, ambiguous or parameterized-only destinations keep the Identity defaults. Startup rejects an inferred path that becomes ambiguous or disappears during endpoint mapping.

Use `ApplicationCookie.Configure` in `ConfigureIdentityOptions` to override defaults, or call `services.ConfigureApplicationCookie` after registration for final host settings. Startup skips the mapped page check for each `LoginPath`, `LogoutPath` or `AccessDeniedPath` you set explicitly, even when it matches the discovered path. Use application paths without a deployment prefix. MFA navigation reads the resulting login and logout paths.

Inferred cookie paths match the decoded request path for `ReturnUrl` handling. A literal `sign%20in` route matches `/sign%20in` on the server and redirects browsers to `/sign%2520in`. A space in `sign in` produces `/sign%20in` in the browser.

```csharp
protected override void ConfigureIdentityOptions(DrnIdentityOptions options)
{
    options.ApplicationCookie.Configure = cookie =>
    {
        cookie.LoginPath = "/sign-in";
        cookie.LogoutPath = "/sign-out";
        cookie.ExpireTimeSpan = TimeSpan.FromHours(8);
    };
}
```

The lower-level `AddDrnIdentityApiEndpoints` registration leaves these defaults to the host.

#### Custom Identity registration

For custom authentication policies, use `AddDrnIdentityApiEndpoints<AppUser>()`. It provides email-based sign-in, claim mapping, cookie renewal, audit events and the mail queue. Supply your own email sender or call `IdentityEmailDelivery.RegisterFallback<AppUser>(services)` first.

With `AddDrnIdentityApiEndpoints`, choose the registrations your host needs. `AddDrnIdentity` includes both by default.

| Removed `DrnIdentityOptions` member | Replacement registration | Behavior |
|---|---|---|
| `RequireConfirmedEmail` | `AddConfirmedEmailAuthentication<AppUser>()` | Require confirmed email for sign-in and active credentials. |
| `EnableMfaPolicies` | `AddDrnIdentityMfaPolicies()` | Register enrollment and challenge policies, keep restricted-cookie deadlines fixed, and cap all `Identity.Application` sessions (default 24 hours, or pass `maxSessionLifetime` up to 365 days). |
| `IdentityApiScheme` | `AddDrnIdentityMfaPolicies(identityApiScheme)` | Use a custom scheme for API enrollment. |
| `DefaultIdentityApiScheme` | `AddDrnIdentityMfaPolicies()` | Omit the argument to accept cookies and bearer tokens for API enrollment. |

Choose one MFA registration. Browser enrollment and challenges use application cookies.

Use `ConfigureApplicationCookie` for callbacks or a scoped `EventsType`. DRN validates the security stamp before custom callbacks. Register a custom `ISecurityStampValidator` before DRN Identity or its confirmed-email and MFA policies. Replacing required cookie events in a later `PostConfigure` fails startup.

#### Registration and sign-in

Use attribute routes on Identity controllers. Both registration methods require `RequireUniqueEmail = true`. Email-capable stores use email for login. In Development, a username-only store can accept usernames in `email` with the lower-level registration when global MFA and email confirmation are off. Outside Development the [storage requirements](#production-storage) include email support through `IStagedIdentityStore<TUser>`.

1. Send `{ "email": "user@example.org" }` to `Register`. The address must also satisfy the configured username character rules. The account starts without a password.
2. Open the confirmation link and select **Confirm email address**. GET only displays a form. Submit its hidden fields and antiforgery cookie to the form action with a form-encoded POST. The `ApplyConfirmation` route shares the GET path by default. First confirmation queues password setup instructions for the stored address.
3. When the email contains a link, use it to set the password in the browser. For code-based delivery, send `email`, `resetCode` (up to 8,192 characters) and `newPassword` (up to 1,024 characters) to `Reset`. Sign in with the new password.

Use `ResendConfirmationEmail` before confirmation or `Forgot` afterwards if a message is missing. An email address change does not trigger password setup. Override `CanSendEmailChangeAsync` to reserve addresses without revealing them to the caller.

Send `oldPassword` with either `newEmail` or `newPassword` to `PostInfo`. Failed checks count toward lockout. Login and password changes accept passwords up to 1,024 characters. The DRN pipeline applies a separate limit of 20 Identity POST requests per client IP per minute per instance. Configure `DrnAppFeatures:DrnRateLimit:IdentityPermitLimit` for shared networks. Mark custom account pages with `[IdentityRequest]` to apply this limit and omit request bodies and query values from diagnostics.

Custom registration flows can use `IdentityApiHelper.IsValidAccountEmail` before account creation and `GetPublicRegistrationResult` to prepare the response. Duplicate identifiers alone receive the usual acknowledgement. Other validation errors remain visible. Send registration mail only when account creation succeeds.

Confirmed email changes update the username and email together. The default email change and factor removal implementations require a scoped `IStagedIdentityStore<TUser>` shared with the user manager. Implement `DiscardChanges` so a later save cannot persist a failed write. Custom stores can override `ConfirmAccountEmailAsync` and `DisableTwoFactorAsync` to provide atomic writes. For an enrolled account, the removal override runs after [fresh proof](#fresh-authenticator-proof) inside the store's verification transaction. Disable MFA, rotate the key and clear recovery codes together.

##### Upgrading pending registrations

Drain old instances and back up the Identity database. Before upgrading, check every stored address, including confirmed accounts, with `IdentityApiHelper.IsValidEmail`. Correct invalid addresses and verify mailbox ownership. Login, recovery and confirmation require a single address of at most 256 characters with no whitespace, control characters or display name. Resolve duplicate normalized emails and enforce a unique index.

Review accounts with `EmailConfirmed = false`. The default controller rejects first confirmation when a password already exists. Resending a link leaves that password in place.

* If a pending account has no credentials or privileges, it can follow the normal confirmation flow.
* For a disposable registration, verify it has no dependent records or required audit history before removing it through the host's account deletion flow. Have the owner register again.
* To retain an account ID with legacy credentials, review role grants and remove any unauthorized access. In one transaction clear the old password, phone number and phone confirmation, MFA settings, tokens (including authenticator keys and recovery codes), external logins, passkeys and untrusted claims. Rotate the security stamp and leave the email unconfirmed.

If old instances allowed sign-in before confirmation, [revoke existing sessions](#identity-revocation-contract) before reactivating accounts. For hosts that do not check security stamps on bearer authentication, reject outstanding access tokens or wait for them to expire.

For retained accounts, use `ResendConfirmationEmail` to send a fresh link to the stored address. Never set `EmailConfirmed` manually. Have the mailbox owner confirm, set a new password with `Reset` and enroll MFA again. Verify that old credentials no longer work. Use `Forgot` if the setup code expires after confirmation.

##### Managing an account

After each cookie sign-in, including initial MFA setup, send a same-origin GET to the management controller's `GetAntiforgeryToken` action. Keep the antiforgery cookie and send the returned `requestToken` in the header named by `headerName` (default `RequestVerificationToken`) on `PostInfo` and `TwoFactorAuth`. The response disables caching. The action requires the `IdentityMfaPolicy.BrowserEnrollment` policy and an enabled antiforgery header.

When present, `Sec-Fetch-Site` must be `same-origin` and `Origin` must match the request scheme, host, and effective port. Empty, repeated or mismatched values return HTTP 403.

Missing or invalid antiforgery tokens return HTTP 400. The bearer exemption requires bearer authentication for the authorized subject and issuer. A bearer header alone does not exempt a cookie request.

When MFA is optional, a password login through `DrnSignInManager` prepares a missing authenticator key before issuing a bearer token on stores that support authenticators and security stamps. Creating the key invalidates earlier sessions. Use the same bearer token to retrieve the key and enable MFA, then sign in again.

Display `TwoFactorResponse.SharedKey` before enabling MFA. It is empty after enrollment. Send `Enable = true` with the code from the new key in `TwoFactorCode`. Including `ResetRecoveryCodes = true` in that request returns 400.

Check `IsTwoFactorEnabled` to confirm enrollment. Enrollment can succeed without issuing new recovery codes. If counting fails and the transaction can continue, `TwoFactorAuth` preserves existing codes and reports `RecoveryCodesLeft = 0`. A database error while counting or generating codes fails the whole attempt. If initial issuance fails, enrollment can continue only when the store confirms that no new codes were saved.

To request a new set, sign in with MFA and send `ResetRecoveryCodes = true` with an unused authenticator code. If verification succeeds but the store rejects replacement, `TwoFactorAuth` returns `RecoveryCodeGenerationFailed`. The transaction rolls back and the previous codes remain valid.

Disabling or resetting an enrolled factor rotates the key and invalidates recovery codes. Cookie requests clear the matching local session even with `ForwardSignOut`. Bearer requests leave browser cookies alone. If the store rejects a factor change, the transaction rolls back the key, enrollment, recovery codes and failed-attempt count together. The session stays active.

##### Fresh authenticator proof

For both Sample and Nexus, send a new six-digit `TwoFactorCode` in the same `TwoFactorAuth` request as `Enable = false`, `ResetSharedKey = true` or `ResetRecoveryCodes = true` for an enrolled account. Use the current authenticator. A completed session, renewed cookie, refreshed bearer token, original authentication time or recovery code cannot supply this proof. A status request with an empty object and forgetting a remembered client need no extra code.

Missing proof returns HTTP 400 with `RequiresTwoFactor`. Rejected proof returns HTTP 400 with `InvalidTwoFactorCode`. Never include a code in a URL or log. After a timeout, check status and use a new code for any retry.

`DrnSignInManager` returns `UnavailableSignInResult` when verification or provisioning is unavailable. Before password verification succeeds, the login API returns the same HTTP 401 and the login page shows the same invalid attempt as for an unknown account. After password verification, the API and sign-in pages return HTTP 503 for unavailable verification or provisioning. This includes failed authenticator provisioning before optional MFA bearer sign-in. Wait for service recovery before trying again.

`TwoFactorAuth` returns HTTP 503 when key provisioning or verification is unavailable. Keep the setup session and retry later with a fresh code if required. Rejected proof returns HTTP 400 with `InvalidTwoFactorCode`. During a browser challenge, `DrnSignInManager` waits for the store to confirm success before clearing challenge cookies and issuing the application cookie.

Each committed verification spends the code across enrollment, login, changes and direct Identity authenticator verification. Wait for the next code before another operation. DRN accepts 30-second steps with two steps of drift in either direction. Distinct unused steps can arrive out of order. A server clock behind the last recorded verification step must catch up. Clock rollback, corrupt replay state and failed recovery-code writes deny verification without adding a failed guess.

Identity applies the account's failed-attempt limit across password, authenticator and recovery login, enrollment and management. DRN defaults to five failures and a five-minute lockout. A submitted malformed, invalid, expired or reused authenticator code counts once. Missing input, rejected request combinations and attempts during lockout do not extend it. Correct passwords during mandatory MFA setup or challenge preserve the count. Successful sign-in or fresh management or enrollment verification clears it. Keep lockout enabled with a positive threshold and duration. DRN rejects authenticator verification when account lockout is unavailable. Limit abusive traffic separately and monitor repeated failures and lockouts. A stolen session can still cause lockout.

Use the DRN Identity registrations with a scoped `IIdentityAttemptStore<TUser>`, such as the [protected EF stores](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.EntityFramework/README.md#protected-identity-stores-adddrnentityframeworkstores). The request, user manager and authenticator provider must share the same store instance. An unavailable attempt store or disabled account lockout blocks authenticator verification without charging a failed guess.

DRN owns the default authenticator provider and any custom name selected for it. A custom name must be unused. Do not replace the provider or wrap verification in another transaction. Start sign-in and factor changes outside an active store attempt. DRN rejects nested sign-in and fresh-proof operations. A direct `VerifyTwoFactorTokenAsync` check consumes a valid code. Do not call it before sign-in.

All instances need the same transactional Identity database, stable seed and synchronized clocks. No additional schema migration is needed on the current Identity schema. Before enabling traffic, drain all old writers and allow at least 150 seconds plus clock skew after the last old verification. Older builds have no replay history. Do the same after restoring older state. Rolling back to a stateless build removes replay protection.

Saved recovery codes allow one sign-in each. Password reset leaves MFA in place. For a lost authenticator, see [administrator-assisted recovery](#administrator-assisted-recovery).

`IdentityPasswordControllerBase.Forgot` and `Reset` allow anonymous requests. Additional actions follow their own policies. DRN excludes form bodies and Identity request queries from [detailed diagnostics](#request-body-buffering).

`IdentityPasswordRecovery.ResetAsync` returns an invalid-token result for malformed reset codes. A `FormatException` from the store or token provider propagates to the caller.

#### Administrator-assisted recovery

`AddDrnIdentity<TUser>()` registers `AuthenticatorRecovery<TUser>`. To enable it, set `DrnIdentityOptions.AuthenticatorRecoveryRole` to a dedicated administrator role. Use the [protected EF store with roles](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.EntityFramework/README.md#protected-identity-stores-adddrnentityframeworkstores) or an equivalent scoped store implementing `IUserRoleStore<TUser>`, `IIdentityAttemptStore<TUser>` and `IStagedIdentityStore<TUser>`. Without role support, approval returns `Unavailable` before consuming the administrator's code.

Share Data Protection keys across instances. For recovery or `NotifyFactorChanges`, `AddDrnIdentity` and `AddDrnIdentityApiEndpoints` require `Microsoft.AspNetCore.Identity.UI.Services.IEmailSender` at startup. Built-in SMTP qualifies. The no-op sender and `IEmailSender<TUser>` alone do not.

Use antiforgery-protected POSTs, `[IdentityRequest]` and no-store responses throughout. Keep credentials out of URLs and logs. Never replay submissions automatically.

1. Verify the requester's identity independently. Restrict `IssueAsync(email, twoFactorCode)` to a different administrator with completed MFA, current role membership and an unused authenticator code. Only the target's confirmed address receives the email code.
2. Call `RedeemAsync(code)` during a password challenge. Redemption and replacement reject external sign-ins. Show the QR code and manual key once. Keep the `Ticket` in the form.
3. Pass six digits from the new app (one optional space or hyphen) to `ReplaceAsync(ticket, twoFactorCode)`.

| Replacement result | Action |
|---|---|
| `LockedOut` is true | The challenge ended. Show the lockout page. |
| `Rejected` without lockout | Retry only with a returned `Ticket`. |
| `Unavailable` with `Ticket` | Save rolled back. Return HTTP 503 with the ticket and a blank code field. |
| `Unavailable` without `Ticket` | Sign in again. Request another approval if needed. |
| `Replaced` | DRN replaces the key, spends the proof in all formats, invalidates saved codes, rotates the security stamp and ends the challenge. Sign in again and generate new recovery codes. |

The old factor stays active until replacement commits. A grant expires after ten minutes, five failed attempts across both steps, a security stamp change or a new approval. An incorrect email code or ticket counts against the grant alone. With a valid ticket, an incorrect replacement authenticator code counts against both the grant and the account's lockout limit. A grant never extends the five-minute browser challenge. If delivery fails, check the audit and issue a new approval. Keep a second administrator available.

Recovery queues a security notice after replacement. Set `NotifyFactorChanges = true` for enrollment, removal and recovery-code replacement too. The bounded [mail queue](#queued-email) keeps notices separate even during resend cooldown. Supply any configured tenant route value. Monitor address lookup, queue and delivery failures. Missed notices cannot undo changes.

See the [Sample approval page](https://github.com/duranserkan/DRN-Project/blob/master/Sample.Hosted/Pages/System/RecoverAuthenticator.cshtml.cs) and [challenge handlers](https://github.com/duranserkan/DRN-Project/blob/master/Sample.Hosted/Pages/User/LoginWith2Fa.cshtml.cs).

#### Queued email

Registration, resends, password recovery and email changes accept one email address of up to 256 characters. Registration and resends use the account's stored address. Only confirmed accounts receive password setup or recovery instructions. Email changes send a link to the proposed address if it is available. A security-stamp change before dispatch invalidates a queued email change on stores that support stamps. A new request for the same address can proceed while the invalidated request is still pending.

`Register`, `ResendConfirmationEmail`, `Forgot` and email changes through `PostInfo` acknowledge requests before delivery. Duplicate registrations and suppressed messages receive the same acknowledgement. A full or closed queue at admission returns HTTP 503 before account creation or a combined password change. Delivery failures leave committed account changes in place. Retry missing mail after a failure or restart.

The 128 slots per host cover reservations, queued messages and active deliveries. In each one-minute window, the first 1,024 client IPs each receive five requests. All additional IPs share five requests until the window resets. A registration suppressed at admission does not create an account. First-time email confirmation queues the password setup code without charging this IP quota again. Queue capacity, tenant checks and recipient cooldowns still apply. Configure trusted proxies so the host sees the correct IP.

Matching requests coalesce while pending and for one minute after successful delivery. When first confirmation overlaps an active `Forgot` request, a successful delivery satisfies both. If the lookup fails or finds no confirmed account, the worker checks again within the same deadline. A confirmation arriving after cancellation or timeout needs a fresh slot. Registration, password recovery and email changes have separate cooldowns. Email changes match only for the same account, destination and security stamp. Delivery times out after 30 seconds by default. Use `EmailConfirmation.ResendDeliveryTimeout` to adjust it. A sender that ignores cancellation can still deliver a message later.

The queue runs in memory. The worker drains pending messages during graceful shutdown. A crash or shutdown timeout can lose pending mail. The built-in SMTP transport retries an explicit temporary rejection twice within the delivery deadline. It sends both text and HTML and notifies the original address after sending an email change link. Custom senders should provide their own change notifications.

Set `EmailConfirmation.ResendTenantRouteParameter` for tenants sharing a host and deployment prefix. A missing tenant value suppresses delivery. Set `IgnoreResendPathBaseCase` only when your router treats case variants as the same store.

Both DRN Identity registrations include the queue and confirmation service. Other hosts can call `IdentityEmailDelivery.RegisterResendQueue(services)` with a user store, sender and named confirmation route. Use `QueuePasswordResetCode<TUser>` or `QueueRegistrationInstructions<TUser>` for custom flows. Reserve caller capacity with `ReserveCallerAdmission` before account checks when a request can finish without sending mail.

In custom registration flows, call `using var reservation = IdentityEmailDelivery.ReserveRegistration(context);` before writing. Keep the reservation alive through the write and the call to `QueueRegistrationInstructions` on the same request. Return HTTP 503 for `QueueUnavailable`. If `Suppressed` is true, return the normal acknowledgement without creating an account. Disposal releases any unused slot.

Check the request log's `IdentityMailSuppressionReason` for caller limits, missing tenants and recipient cooldowns. A registration cooldown can suppress mail after account creation without emitting a separate audit event. Custom flows can use the queue overloads with `out bool suppressed` to audit that outcome without changing the public response.

When `PostInfo` suppresses an email change due to caller limits, a missing tenant, `CanSendEmailChangeAsync`, or a recipient cooldown, it emits `email_change_suppressed`. A queue rejection or exception produces `email_change_dispatch_failed` and records the reason in `IdentityMailFailure`. For later SMTP failures, check `SmtpDeliveryStage` and `SmtpStatusCode` when available.

Match a delivery warning's `OriginCorrelationId` to the originating request's `CorrelationId`. The worker keeps its own scope ID. Coalesced messages use the first request's origin. When a separate password setup delivery starts, its warnings use the confirmation request's origin. Hosts without a request log feature have no origin ID.

For an email change, match the worker's `ChangeUserId` to the `UserId` on the request's `email_change_requested` audit event. Both come from the loaded account. The queue omits blank IDs and IDs containing `@` from diagnostics. It preserves other IDs exactly, including numeric and hyphenated keys. Recipient addresses and security stamps stay out of delivery warnings.

Confirmation responses disable caching and referrer sharing. The Razor confirmation form uses the configured browser result or redirect. For controller requests, a configured page or redirect applies only when `Accept` explicitly lists `text/html` with the highest positive priority. A tie qualifies. A wildcard alone does not.

Otherwise, the controller returns plain text on success, HTTP 401 for invalid or expired tokens and HTTP 400 for incomplete queries.

If the result page fails to render, both the controller and the Razor form return plain text with HTTP 200 after successful confirmation. The Razor form also returns plain text with HTTP 401 for a rejected link. Malformed requests keep their original HTTP 400 result.

#### Configure confirmation UI in a consuming app

`DRN.Framework.Hosting` ships only developer exception pages and provides no end-user Identity Razor views or stylesheets. Consuming apps own their HTML, CSS framework, branding, and localization.

To send people to a browser form, set `Confirmation.FormPage` in `ConfigurePages`. Derive the [form model](https://github.com/duranserkan/DRN-Project/blob/master/Sample.Hosted/Pages/User/ConfirmEmail.cshtml.cs) from `ConfirmEmailPageModel<TUser>`. Use the same `ConfirmAccountEmailAsync` policy as your registration controller. On GET, show a [confirmation form](https://github.com/duranserkan/DRN-Project/blob/master/Sample.Hosted/Pages/User/ConfirmEmail.cshtml) that posts `userId`, `code` and any `changedEmail` as hidden fields to the same page with an antiforgery token. Leaving `FormPage` unset keeps controller links.

If no result page or redirect applies, the form receives `Confirmed` and `IsAddressChange`. When `Confirmed` has a value, hide the form. For a failed address change, direct users back to their account to request the change again. For a failed registration confirmation, offer another confirmation email.

Set `Confirmation.ResetPasswordPage` to send password setup and recovery links with the built-in sender. Both settings take Razor page names such as `/User/ConfirmEmail` and `/User/ResetPassword` without a deployment prefix. At startup, `DrnProgramBase` requires at least one mapped GET route that allows link generation for each configured form. The directly rendered `ResultPage` needs no outbound link. Leaving the reset page unset keeps code-based delivery.

The reset URL contains a time-limited, protected `ticket` covering the stored email and reset code. Treat the entire link as a credential. Keep it out of logs, caches and referrers. Follow the [Sample reset page](https://github.com/duranserkan/DRN-Project/blob/master/Sample.Hosted/Pages/User/ResetPassword.cshtml.cs) to read the ticket with `PasswordResetLink.ReadTicket<TUser>`, validate it with `IsValidAsync` on GET and post it as a hidden field with antiforgery protection to a clean URL. On POST, read it again and call `IdentityPasswordRecovery.ResetAsync` with the extracted email and code. Custom senders can use `PasswordResetLink.CreateTicket<TUser>`.

Apply `[EmailLinkAntiforgery]` only to forms where the emailed credential alone determines which account changes. A browser opening a link from webmail can omit its Strict sign-in cookie on GET and send it on POST. The attribute accepts the anonymous preview's antiforgery token with its matching cookie in that case. It rejects missing tokens and tokens issued to another signed-in user. `ConfirmEmailPageModel<TUser>` already includes this protection. Keep ordinary antiforgery validation on forms that act on the current session.

Create a Razor page under `Pages/` with `@model DRN.Framework.Hosting.Identity.ConfirmationResultModel` or a derived model. Include `<meta name="referrer" content="no-referrer" />` in the layout.

```csharp
protected override void ConfigureIdentityOptions(DrnIdentityOptions options)
{
    options.EmailConfirmation.Subject = "Confirm your email address for Contoso";
}

protected override void ConfigurePages(DrnPageOptions options)
{
    options.Confirmation.FormPage = "/User/ConfirmEmail";
    options.Confirmation.ResetPasswordPage = "/User/ResetPassword";
}
```

Use `Confirmed` and `IsAddressChange` to choose the message. Direct requests to the result page return HTTP 404. Keep the view independent of request headers and the signed-in user. Standalone hosts need `IPageUtils` to render the page.

With confirmation services registered, `DrnProgramBase` discovers a unique result page. Set `Confirmation.ResultPage` in [`ConfigurePages`](#custom-error-pages) to select one or assign `null` to disable it. Local `Confirmation.SuccessRedirectUrl` and `Confirmation.FailureRedirectUrl` take precedence. Redirects omit confirmation query values and work without Razor Pages.

For a resend form, derive your page model from `ResendConfirmationEmailPageModel<TUser>` and override `ConfirmationEndpoint`. Set `RedirectPageName` to select the destination after submission. Use `ResendRequested` to display the acknowledgement after the redirect. A failed submission clears an unread acknowledgement. Display model-level errors so users see retry guidance when the queue returns HTTP 503. Custom pages can use `this.EmailQueueUnavailable()` to return the form with that status or let the configured HTMX error handler format the failure.

Override `IncludeAccountSetup` to return `true` to also send setup instructions to confirmed accounts without a password. These resends share the password recovery cooldown and keep their setup request when combined with a pending confirmation resend.

#### Confirmed email

`AddConfirmedEmailAuthentication<TUser>()` checks the current account for Identity cookies and bearer tokens. Refresh applies the same email, phone and account confirmation rules as sign-in.

Keep `IdentityOptions.SignIn.RequireConfirmedEmail` enabled. Startup rejects `ForwardAuthenticate`, `ForwardDefault` and `ForwardDefaultSelector` on `Identity.Application`. Use `ForwardChallenge`, `ForwardSignIn` or `ForwardSignOut` for individual operations. With the standard application cookie handler, a failed Identity stamp check or confirmed-email rejection removes the local cookie and stored session. Host callbacks that reject a principal control their own cleanup. Explicit sign-outs still follow `ForwardSignOut`.

Register scoped `IConfirmedEmailTicketValidator<TUser>` implementations for additional checks. Every validator must accept the issued credential for cookie authentication, bearer authentication and bearer refresh. If a cookie callback changes the principal, both the issued and current credentials must pass.

For a check that depends only on the account and the first value of one claim, derive from `ClaimValueTicketValidator<TUser>` and implement `IsValueCurrentAsync`. Handle a missing claim as a null value. When all validators use this contract, the same account and equal claim values share one validation pass within a cookie authentication. Each new authentication checks the account again. Use the full interface for checks that depend on issuers, claim properties, multiple values or other principal data.

If your store can load the Identity account and check that claim together, derive from `CookieUserTicketValidator<TUser>` as the sole host validator after `AddDrnIdentity<TUser>()`. Implement `CheckCookieUserAsync` with a fresh lookup that preserves the user manager's account selection rules. DRN can use it for ordinary requests, sliding renewal and security stamp renewal for the same account. Return `new CookieUserCheck<TUser>(user, false)` for a revoked credential or a missing user. Return `null` only to delegate to the standard lookup. A mismatched account is rejected without attributing the rejection to that account. Keep `IsValueCurrentAsync` equivalent for changed claims, other credentials and custom configurations. DRN still checks confirmed email, lockout and the security stamp.

DRN diagnostic property capture skips `CookieUserCheck<TUser>.User` and keeps `IsCurrent` available.

Sliding renewal waits for validation and uses the issued principal, persistence setting and ticket lifetime. Set `ShouldRenew = true` during host validation to renew with the validated replacement and edited properties. If confirmed-email lookup or validation throws, the exception propagates and the client retains the existing application cookie without renewal or deletion. Explicit host cookie writes are preserved.

#### SMTP delivery

| SMTP setting | Configuration |
|---|---|
| `Smtp:Enabled` | Set to `true` to deliver mail even when sign-in permits unconfirmed accounts. A configured SMTP host also activates the fallback when confirmation is required. |
| `Smtp:Host`, `Smtp:Port` | Supply the server name and port explicitly. Valid ports are 1 through 65535. |
| `Smtp:FromAddress` | One bare mailbox such as `accounts@example.org`, without a display name, quotes or whitespace. Required when `Smtp:Enabled` is `true` or DRN's fallback `SmtpEmailSender` handles confirmation delivery. |
| `Smtp:Security` | Defaults to `StartTls`, which requires a successful upgrade. Use `SslOnConnect` for implicit TLS. `None` is accepted only for unauthenticated loopback SMTP in Development. |
| `Smtp:Username`, `Smtp:Password` | Supply both through secret configuration when the relay requires authentication. |

In Staging and Production, enabling SMTP or using the fallback sender requires an encrypted relay and a non-local sender domain. A custom `IEmailSender<TUser>` can run without SMTP when `Smtp:Enabled` is off. Only Development accepts `.local` domains.

The built-in sender accepts one bare recipient address. A disconnect after relay acceptance still counts as success. If a setup message fails after confirmation, request a new code through `Forgot`.

#### Request logging

Scoped request logs record query names with empty values by default. Apply `[LogQueryParams("page", "sort")]` from `DRN.Framework.Hosting.Middlewares` to a controller or action to include those values. For example, `?page=2&verbose&code=example` becomes `page=2&verbose=&code=`.

- Names match case-insensitively. An action's list replaces the controller's list. `[LogQueryParams]` clears it.
- Invalid encoding in an unselected name still allows capture of selected parameters. A raw query larger than `MaxFieldBytes` records the diagnostic capture-limit marker.
- SourceKnown pagination GET actions select page size, sort direction and the count-update flag. The collection GET also selects page number.

The exception model captures matched-route queries within diagnostic limits. It omits queries for `[SensitiveRequestBody]` and `[IdentityRequest]` endpoints, including email confirmation, and for unmatched or method-rejected requests.

#### Renewal and assurance

Under global MFA, `DrnSignInManager` ignores existing remembered-client cookies and skips issuing new ones. Password sign-in for an enrolled account requires a usable second-factor provider before Identity can start a challenge. The login API rejects recovery codes longer than 64 characters before redemption. Recovery-code sign-in checks account eligibility and counts failed attempts toward lockout when enabled. With `AddDrnIdentityMfaPolicies`, all `Identity.Application` sessions obey the configured absolute lifetime cap (default 24 hours, clamping issued expiry at sign-in), and non-refreshable setup or challenge cookies keep their original expiry through security-stamp checks.

`DrnSignInManager` strips ceremony evidence from stored profile claims. Renewal preserves pending restrictions from the issued ticket even if the authentication method claim type differs in casing. Custom MFA mappings still require exact claim types and values. Local two-factor sign-in retains the native `amr=mfa` claim. To issue a mapped claim with a multi-value `MfaClaimConfig`, set `issuedClaimValue` to an accepted value. If you restrict `TrustedIssuers`, the native marker's issuer must also be trusted.

`AddDrnIdentityApiEndpoints<TUser>()` selects `DrnSignInManager<TUser>`. Standalone hosts get the default authentication claim mapping unless they register their own `AuthenticationClaimConfig`. For a derived manager, use `AddDrnIdentityApiEndpoints<AppUser, AppSignInManager>()`. Its constructor can pass `DrnSignInManagerServices<AppUser>` and `ILogger<AppSignInManager>` to the base constructor and inject its own dependencies. Both overloads accept an Identity options callback.

To customize cookie renewal or security-stamp validation, configure `options.Renewal.Enabled` and `options.Renewal.ConfigureSecurityStampValidator` inside `ConfigureIdentityOptions(DrnIdentityOptions)`.

Request logs include `IdentityUserEvents`, `IdentityRoleEvents` and `IdentitySignInEvents`. Use `AuthAuditLogging` for external providers. `DrnSignInManager` already audits password and two-factor failures. Avoid logging the same failure again in a page or controller. For forced sign-outs, call `DrnSignInManagerExtensions.SignOutForRevocationAsync` (or a `DrnSignInManager<TUser>.SignOutAsync` revocation overload) so the request emits one correlated `IdentityRevocation` event instead of an extra `sign_out` audit. Custom login flows can call `IdentityApiHelper.PerformMissingAccountCheck<TUser>` when a failure skips password verification so the registered `IPasswordHasher<TUser>` still runs.

If you override parameterless `SignOutAsync()` on `DrnSignInManager`, call `await base.SignOutAsync()` exactly once. Both revocation overloads invoke this override. Use `IsForcedSignOut` to skip ordinary logout redirects or remote logout during revocation. Leave the audit to DRN and avoid calling a revocation overload from the override. Forced cleanup removes the local session even when ordinary logout is forwarded.

Override `OnTwoFactorSignInVerifiedAsync` to act after Identity verifies an authenticator, another two-factor provider, or a recovery code and before it builds the cookie or bearer principal. Role changes made here apply to that sign-in. Password-only sign-in, enrollment, direct `SignInWithClaimsAsync`, principal reissuance and session refresh skip this hook.

Custom principal factories must issue the configured Identity user ID claim for the supplied account. Explicit cookie refresh verifies the original ticket, security stamp and current sign-in eligibility. Sign in again after stamp rotation. Checks such as `MfaPrincipal.IsRecent` and `IsPhishingResistant` require evidence from the authentication provider.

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

These `HostingLogEvents` support log filters and alerts. Authorization events (`7401` to `7403`) emit at `Information` when global MFA is enabled. Identity lifecycle events (`7404` to `7409`) emit at `Warning` for failures, lockouts, rejections, factor disables or key resets, recovery-code redemptions, and forced security sign-outs. Other successful operations emit at `Information`.

| Event name | ID | Meaning |
| --- | --- | --- |
| `MfaAuthorizationChallenge` | 7401 | Authentication challenge. |
| `MfaAuthorizationForbid` | 7402 | Access denied. |
| `MfaAuthorizationExemption` | 7403 | Effective policy or scheme exemption. |
| `IdentitySignInFailed` | 7404 | Sign-in failure (`failed` + stage, reason, attempt count). |
| `IdentityAccountLockedOut` | 7405 | Account lockout (`locked_out` / `account_locked_out`). |
| `IdentityFactorChanged` | 7406 | Authenticator enable, disable, replacement, key reset/generation, setup failure, or client forget. |
| `IdentityRecovery` | 7407 | Recovery-code generation/redemption/failure, password-reset dispatch/completion/failure, registration dispatch failure (`registration_dispatch_failed`) and email confirmation/change failure (`email_confirmation_failed`, `email_change_failed`). |
| `IdentityRevocation` | 7408 | Rejected credentials (`cookie_rejected`, `bearer_rejected`), bearer refresh rejection, denied account updates (`account_update_denied`), password change, email changes (`email_change_requested`, `email_change_suppressed`, `email_change_dispatch_failed`, `email_changed`), explicit sign-out, or forced sign-out. |
| `IdentitySignInSucceeded` | 7409 | Completed two-factor or recovery-code sign-in. |

For administrator-assisted recovery, correlate the administrator’s `recovery_administrator_verified` event with the target’s `recovery_issued` event using the request correlation ID. Approval, issuance, delivery failure, cancellation, redemption, rejection and replacement use `IdentityRecovery` at Warning. A `recovery_delivery_canceled` event means the grant was saved but delivery is uncertain. A new approval invalidates the previous code.

Use the event's `UserId` to identify its account. Identity events use `"unknown"` when no unambiguous subject is available and `"unavailable"` when the ID lookup fails. MFA authorization events can use `null`. Exclude all three from account correlation.

Use opaque, nonsecret account IDs that cannot collide with these placeholders. Request logs, audits and background workers can include account IDs verbatim. Custom stores should keep phone numbers, email addresses and other personal data out of account IDs. The framework does not infer phone numbers from the shape of an ID.

The scoped log retains the first verified audit ID in `IdentityAuditUserId`, even if an earlier event had no subject. `User_Id` records the account from default authentication before policy selection. Either can differ from the account targeted by a later event. Correlate events with `CorrelationId` and the W3C `TraceId` when present.

A failed password reset can identify a stored account without proving who submitted the request. Pass only a loaded account's ID or an unambiguous authenticated subject to explicit `AuthAuditLogging` overloads. Never substitute submitted addresses, tokens or form values.

Filter by [logger category and event ID](#logging-conventions). An MFA denial uses `mfa_required`. A sign-in storage failure produces one `IdentitySignInFailed` event with the affected stage and reason `verification_unavailable`. Transactional sign-in emits `IdentityAccountLockedOut` only after commit. Check `IdentityAuditCaptureUnavailable` for incomplete data. Request logs can contain identifiers, so set retention accordingly.

#### Identity Revocation Contract

`AddDrnIdentity` checks lockout and the security stamp on each application cookie and opaque bearer authentication and on refresh. The default five-minute stamp validator interval governs principal renewal. A locked account cannot use existing credentials during lockout. Rotating its stamp also invalidates them after lockout ends. Custom registrations must supply equivalent checks through `IConfirmedEmailTicketValidator<TUser>`.

Password changes and resets, factor changes and authenticator key resets rotate the stamp. Generating or using recovery codes and signing out leave it unchanged. Call `UpdateSecurityStampAsync` to revoke all sessions. Resetting a setup key renews the matching application cookie (including setup cookies and optional MFA sessions) without extending its deadline and rejects invalid cookie resets with `InvalidToken` before modifying the key. Bearer clients must sign in again after resetting the key.

#### Identity API MFA Setup Flow

With global MFA enabled, password login without an enrolled factor issues a five-minute `MfaSetupRequired` credential:

*   **Cookie requests**: Return an empty HTTP 200 response and set a non-persistent cookie with refresh disabled.
*   **Bearer requests**: Return an HTTP 200 `AccessTokenResponse` containing the setup access token, `ExpiresIn = 300`, and an empty `RefreshToken`.

Use `IdentityManagementControllerBase.TwoFactorAuth` to retrieve a shared key and enroll with a valid code. If key creation returns `InvalidToken`, sign in again. A replacement setup cookie is issued only after the new key commits. Keep it until enrollment completes. The original deadline and restrictions still apply. Then call `Login` with the password and an authenticator or recovery code to complete MFA.

Setup and challenge credentials work only with their respective Identity policies, even when global MFA is disabled.

With global MFA disabled, users can enroll with an ordinary login credential. Once enrolled, they must sign in with MFA to manage their factors. Otherwise the API returns HTTP 403. See [Custom Identity registration](#custom-identity-registration) for policy setup.

#### Identity MFA Razor Pages

Use the [Identity MFA policies](#custom-identity-registration) and supply your own Razor views. The page models and helpers are in `DRN.Framework.Hosting.Identity`.

When `LoginPageModel<TUser>.RequiresSameSiteEntry` is true, show a **Continue** link in place of the credential form. Use `asp-page-handler="Continue"` and `asp-route-returnUrl="@Model.Input.ReturnUrl"`. Disable boosted navigation on this link. The login page prompts on cross-site entry and when `Sec-Fetch-Site` is missing. The Continue handler accepts a missing header so the prompt does not repeat.

The same-site GET checks for a returning Strict cookie. A completed session resumes at the validated local destination or home. Otherwise the view can render a fresh antiforgery token for the current identity. Post credentials to the default login handler. See [Sample's login view](https://github.com/duranserkan/DRN-Project/blob/master/Sample.Hosted/Pages/User/Login.cshtml).

After password verification, issue a five-minute non-refreshable, non-persistent application cookie with `IdentityMfaPolicy.CreatePartialMfaCookieProperties(timeProvider)` (duration `IdentityMfaPolicy.PartialMfaLifetime`), `DrnSignInManagerExtensions.SignInForMfaSetupAsync` / `SignInForMfaChallengeAsync`, or `IdentityPageModelExtensions.RedirectToMfaSetupAsync` / `RedirectToMfaChallengeAsync`. Use `IdentityPageModelExtensions.AddIdentityErrors` and `PageWithIdentityErrors` to copy `IdentityResult` errors into `ModelState` with an optional field selector.

Keep the sign-in manager on the local `Identity.Application` cookie scheme for these helpers. If a default selector forwards other operations, pin `ForwardSignIn` to `IdentityConstants.ApplicationScheme`. `RedirectToMfaChallengeAsync` uses ASP.NET Core's local URL check and clears missing or nonlocal return URLs. Challenge redirects replace any configured `ReturnUrl` and `RememberMe` values with the validated login inputs and preserve other parameters and the fragment.

- **Enrollment.** When MFA is enforced and the user has no factor, require a successful `CheckPasswordSignInAsync` before issuing the restricted cookie with `MfaClaimValues.MfaSetupRequired`.
- **Challenge.** When `PasswordSignInAsync` returns `RequiresTwoFactor`, keep Identity's pending two-factor session and issue the restricted cookie with `MfaClaimValues.MfaInProgress` for the same account. The API `Login` endpoint clears that pending session if the second factor is missing.

MFA navigation uses one enrollment destination and one challenge destination per host. Multiple paths in `AppPages` can redirect to the same destination. If several pages serve the same step, select one with `MfaSetupUrl` or `MfaLoginUrl`.

For each model, `DrnProgramBase` looks for one page under `Pages` with a single static URL that supports link generation and GET requests. Startup checks for competing literal GET paths, including inbound-only aliases of the same page, Areas and non-page endpoints. Routes that differ only by case or a trailing slash can conflict. Remove duplicate routes or supply an explicit unambiguous URL when navigation is enabled. Parameterized routes, including optional parameters, require a concrete URL unless there is also a unique static route.

| Page model | What the application supplies |
|---|---|
| [`LoginPageModel<TUser>`](https://github.com/duranserkan/DRN-Project/blob/master/Sample.Hosted/Pages/User/Login.cshtml.cs) | Override `HomePageName` (and `ConfirmationEndpoint` for unconfirmed-email resends). `MfaSetupPageName` and `MfaChallengePageName` default to discovered or configured MFA destinations when omitted. Render `Input.Email`, `Input.Password`, `Input.RememberMe`, and `Input.ReturnUrl`. |
| [`EnableAuthenticatorPageModel<TUser>`](https://github.com/duranserkan/DRN-Project/blob/master/Sample.Hosted/Pages/User/Management/EnableAuthenticator.cshtml.cs) | `LoginPageName` and `LogoutPageName` default to the unique `[IdentityLoginPage]` and `[IdentityLogoutPage]` pages in `DrnProgramBase` hosts (override explicitly in standalone hosts). GET displays the setup form. Post to `Start` with antiforgery protection to provision or retrieve the key. Render the QR code from `AuthenticatorUri` and post `QrCodeVerify.Code` to `Verify`. |
| [`LoginWith2FaPageModel<TUser>`](https://github.com/duranserkan/DRN-Project/blob/master/Sample.Hosted/Pages/User/LoginWith2Fa.cshtml.cs) | Override `LockoutPageName` and `HomePageName` (`LoginPageName` defaults to the discovered `[IdentityLoginPage]`). Post `Login2FaModel.TwoFactorCode` to the default handler. Set `Login2FaModel.UseRecoveryCode` for recovery codes. Preserve `Login2FaModel.ReturnUrl` and `Login2FaModel.RememberMe` in the form. |

All three pages require antiforgery-protected form posts and disable response caching. Keep code inputs blank on failed submissions. The login base constructor takes `SignInManager<TUser>`, `IOptions<AuthorizationOptions>`, `TimeProvider` and `AuthenticationClaimConfig`. The enrollment base constructor takes `SignInManager<TUser>`, `IOptions<AuthorizationOptions>` and `AuthenticationClaimConfig`. Use the sign-in manager's user manager for account operations. The authenticator issuer comes from `IAppSettings.ApplicationName` or, when DRN settings are absent, `IHostEnvironment.ApplicationName`.

Enrollment and successful recovery code replacement sign the user out locally, even if ordinary logout is forwarded. Wait for a new code to sign in again. Sign in again after an expired challenge or lockout. Check `SetupCompleted` separately from `HasRecoveryCodes`. Initial enrollment keeps any existing recovery codes and can succeed without issuing new ones. Offer replacement only when `CanGenerateCodes` is true. Post an unused authenticator code in `QrCodeVerify.Code` for [fresh proof](#fresh-authenticator-proof). Failed replacement shows a retry error and does not report completion.

For the challenge page, override `LockoutPageName` and `HomePageName` (and `LoginPageName` when not discovered). A successful sign-in uses a local return URL when available and falls back to `HomePageName`.

```csharp
using DRN.Framework.Hosting.Identity;
using Microsoft.AspNetCore.Identity;

public class LoginWith2Fa(SignInManager<AppUser> manager) : LoginWith2FaPageModel<AppUser>(manager)
{
    protected override string LoginPageName => "/User/Login";
    protected override string LockoutPageName => "/User/Lockout";
    protected override string HomePageName => "/Home";
}
```

Override `OnInvalidCode()` for additional feedback and `OnChallengeEnded()` to clear it after success, lockout or an expired challenge.

#### Remaining MFA work

Hosts must verify identity before approving [authenticator recovery](#administrator-assisted-recovery) and enforce fresh verification for other sensitive operations. Passkeys and provider-specific OIDC integration remain application responsibilities.

#### Disabling global MFA

In your existing `DrnProgramBase` subclass, replace both default policies with an authenticated-user policy. Explicit MFA policies still apply. Leave `MfaRedirection.Enabled` false and remove any `ConfigureMFAExemption` override or return `null` from it.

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

Use `ScopeContext.Cookies` during a DRN HTTP request. A session preference needs no registration. With the [global usings](#global-usings), an antiforgery-protected POST handler can toggle a theme directly.

```csharp
const string theme = "Ui.Theme";
var cookies = ScopeContext.Cookies;
if (cookies.Get(theme) == "dark")
    cookies.Delete(theme);
else
    cookies.Append(theme, "dark");
```

`Get` reads the incoming string or returns null. Calling `Append` or `Delete` only changes the response, so a second read in the same request returns the original value. Treat incoming values as untrusted.

`Append` withholds nonessential writes without tracking permission. Check `cookies.CanTrack` only when the UI needs to explain why a preference cannot be saved. Deletion still works after consent is withdrawn.

The default is a nonessential, host-only session cookie with `HttpOnly`, `SameSite=Strict` and `Path=/`. It requires `Secure` outside Development, on HTTPS and with `SameSite=None`. Write or delete before the response starts. You can reuse `cookies` across `await` within the same request.

To persist a preference, change only the lifetime in your program. Use `Program.ThemeCookie` in handlers to share the registered spelling. A host can also register a frequently used purpose with `cookies.Add("Ui.Layout")` to reuse the defaults.

```csharp
public const string ThemeCookie = "Ui.Theme";

protected override void ConfigureCookies(DrnCookieOptions cookies) =>
    cookies.Add(ThemeCookie, options => options.MaxAge = TimeSpan.FromDays(30));
```

Each callback runs once at startup. Keep `IsEssential` for required cookies. Use a path starting with `/` and the same definition for deletion. Cookie policy enforces Strict for application preferences. See [effective cookie defaults](#application-cookie-defaults) for transport and the Identity exception.

Use a distinct, application-controlled purpose and put variable data in the value. ASP.NET Core looks up incoming cookie names case-insensitively. Never distinguish purposes by case alone. Duplicate registrations, case variants of a registered purpose and reserved purposes throw `ConfigurationException`. Use the registered spelling for all three operations.

Accessing `ScopeContext.Cookies` without a DRN HTTP request throws `InvalidOperationException`. The scoped API takes purpose names and honors host registration. If you own the definition and have an explicit `HttpContext`, create an `AppCookie` once and reuse it directly. Give it a distinct purpose because it does not consult the host registry.

```csharp
using DRN.Framework.Hosting;

var density = new AppCookie(settings, "Ui.Density");
density.Append(context, "compact");
```

ASP.NET Core escapes strings for transport. Protect sensitive data separately and leave sign-in cookies to the authentication scheme.

`AppCookie` rejects `Identity`, `Challenge`, `RememberClient`, `Antiforgery`, `CookieConsent` and `Culture` in any casing. It uses `settings.GetCookieName(purpose)` from `DRN.Framework.Hosting.Extensions`. This method requires a nonempty HTTP token and throws `ArgumentException` for spaces, non-ASCII characters or separators such as `=` and `/`.

Application names can contain Unicode. The extension preserves valid cookie names from `GetAppSpecificName` and converts invalid names to stable ASCII names. A blank name from custom settings raises `ConfigurationException`.

Keep `UseCookiePolicy` in custom pipelines. The default grant matches Sample's Base64Url encoding of `{"AnalyticsConsent":true,"MarketingConsent":true}` exactly, including property order and case. Partial choices remain available through `ConsentContext` for individual scripts. Malformed JSON, duplicate or unknown fields and double-encoded grants convey no preferences. Ask for consent again after upgrading from a double-encoded grant.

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

Ordinary pages already use a fresh script nonce. Make no policy call for those pages. If an endpoint needs an exception, select it before writing the response.

- `ScopeContext.Csp.UseSelf()` allows same-origin external scripts and blocks inline scripts even when they carry a nonce.
- `ScopeContext.Csp.UseInline()` also allows inline scripts. Reserve it for pages that require this exception.

Both policies keep nonce-based styles and block inline event handlers. Neither supplies a script nonce in the policy. Keep the default for Sample's inline startup script and [HTMX navigation](https://github.com/duranserkan/DRN-Project/blob/master/Sample.Hosted/README.md#htmx-navigation).

Override `ConfigureCspPolicies` to register custom policies at startup. Each callback starts with the host's default CSP. This example lets the reports page request same-origin frames while retaining script nonces. Each framed page must also allow embedding.

```csharp
public const string ReportsPolicy = "Reports";

protected override void ConfigureCspPolicies(DrnCspOptions policies) =>
    policies.Add(ReportsPolicy, csp => csp.AddFrameSrc().Self());
```

Select the policy only in the handler that needs it.

```csharp
ScopeContext.Csp.Use(Program.ReportsPolicy);
```

With an explicit context, use `CspFor.Use(HttpContext, Program.ReportsPolicy)`, `UseSelf` or `UseInline` from `DRN.Framework.Hosting.Endpoints`. The scoped adapter can span an `await` within the same request. Access outside an active DRN HTTP request or selection after the response starts throws `InvalidOperationException`.

Names are case-sensitive and local to the host. Blank or duplicate names, null callbacks and the reserved names `CspPolicySelf`, `CspPolicyInline` and `CspPolicySwagger` fail configuration. DRN's replacement HTML error pages use the default policy even if an endpoint selects a policy in `OnStarting`. Application-rendered errors keep their selection. Swagger path precedence still applies.

The selector accepts custom names and the exact Self and Inline names in `HttpContext.Items[CspFor.CspPolicyName]`, including Sample's `Get.Csp.SelfPolicy` and `Get.Csp.InlinePolicy`. Never select a policy from client input. Missing, unknown or restricted selections fall back to the default policy. The Swagger UI path takes precedence.

Leading and trailing slashes are removed from the configured Swagger UI prefix before both middleware routing and CSP selection; `/docs/` becomes `docs`.

When Swagger is enabled, its UI `RoutePrefix` must be nonempty after trimming slashes, for example `swagger`, `docs/swagger`, or `api-docs`. Validation runs after `ConfigureSwaggerUIOptionsAction`. A null, empty, or slash-only prefix fails startup with `ConfigurationException`: a root mount would apply Swagger CSP across the application.

The complete configured subtree is reserved for `CspFor.CspPolicySwagger`, including application endpoints beneath it. Matching is case-insensitive and respects path segment boundaries. Keep ordinary application pages outside that subtree. Disabling Swagger leaves application policies unchanged.

The Swagger policy allows scripts from `'self'` and styles from `'self' 'unsafe-inline'` to support inline SVG styles without changing the generated document or its caching. It replaces the shared `style-src` directive. Selecting `CspFor.CspPolicySwagger` through `CspPolicyName` cannot opt unrelated endpoints into it.

Use `ConfigureDefaultSecurityHeaders` for shared headers, `ConfigureDefaultCspBase` for shared directives and `ConfigureDefaultCsp` for directives inherited by the default and custom policies. Call base first to preserve the other protections.

To replace a built-in policy, call base in `ConfigureSecurityHeaderPolicyBuilder`, then call `builder.AddPolicy` with the same name and a complete header collection. The last registration wins for that application. Other `AddPolicy` registrations stay separate from the selectable custom CSPs. Replacing the selector makes the host responsible for Swagger precedence, endpoint selection and replacement HTML errors.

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
| `IdentityPermitLimit` | `20` | Pre-auth | Per-IP sliding-window limit per minute for `[IdentityRequest]` POST submissions. Must be positive. |
| `PostAuthTokenLimit`, `PostAuthReplenishmentSeconds`, `PostAuthTokensPerPeriod` | `0`, `0`, `0` | Post-auth | Authenticated user or anonymous IP limits after `ScopedUserMiddleware`. `0` inherits the shared value. |
| `ClientErrorPermitLimit`, `ClientErrorWindowSeconds` | `5`, `60` | Post-auth | Shared per-user sliding-window quota for [browser error reports](#browser-error-reports). Both values must be positive. |

#### Rule Extension Points

Add rules by deriving from `SingletonRateLimitRule` or `ScopedRateLimitRule`. The base classes include attribute-based DI registration. Direct interface implementations must opt into multi-registration with `[Singleton<ISingletonRateLimitRule>(RegistrationMode.Add)]` or `[Scoped<IScopedRateLimitRule>(RegistrationMode.Add)]`.

Rules run by ascending `Order`; framework defaults run last. Matching rules compose through .NET's chained limiter, so tenant + user + IP policies can all apply to one request. `ScopedRateLimitRule` is post-auth only.

| Return value | Effect |
|---|---|
| `null` | Rule does not apply. |
| `RateLimitRuleResult.TokenBucket(key, ...)` | Applies a token bucket to this partition. |
| `RateLimitRuleResult.AllowRequest("partition-key")` | Skips later rules in this phase. Earlier limits and native policies still apply. |
| `RateLimitRuleResult.DenyRequest("partition-key")` | Rejects immediately with 429. |
| Any result with `stopRemainingRules: true` | Applies this result and skips later rules. |

Partition helpers include `TokenBucket`, `FixedWindow`, `SlidingWindow`, `ConcurrencyLimiter`, and `CustomPartition`. `RateLimitRuleResult.Action` is `Limit`, `Allow`, or `Deny`; `StopRemainingRules` only controls whether later rules compose after this result.

Set `PolicyName` to match `[EnableRateLimiting("policy-name")]`, or leave it `null` for a global rule. Empty or whitespace names raise `ConfigurationException`. Native policies registered through `AddRateLimiter` run alongside DRN rules. A rejecting DRN rule receives `OnRejectedAsync`. Native policy rejections use the ASP.NET Core callback.

Use `ShortCircuitOnMatch` and lower `Order` for allow/deny rules that must bypass quota checks. Rules with the same `Order` evaluate short-circuit rules first; if a short-circuit rule returns `null`, later rules still evaluate.

> [!WARNING]
> Partition option factories are cached by .NET per partition key. Do not capture `HttpContext` or scoped services inside factory lambdas; pass only immutable values.

Dynamic tenant plans belong in rules, not global settings. Rule evaluation is synchronous, so do not perform database, Redis, or `HybridCache` I/O inside `EvaluatePreAuth` / `EvaluatePostAuth`. Load plan data earlier in the request or maintain an in-memory snapshot refreshed in the background. `HybridCache` and `IDistributedCache` can share policy data, but they are not hard distributed counters by themselves.

Sample's [partition helpers](https://github.com/duranserkan/DRN-Project/blob/master/Sample.Hosted/Helpers/RateLimitFor.cs) read the current account or tenant ID on each access. A missing or malformed ID returns `null` so the rule can skip that partition.

```csharp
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

Rejection logs use deterministic keyed hashes with a `blake3-keyed:` prefix for IP and partition fields by default. Use an opaque key ID or a keyed hash for API key quotas. Never log raw API keys or other credentials. `PlainText` writes the partition value directly to the request log. Use it only for nonsecret partitions in controlled development or a dedicated encrypted audit sink.

Redacted diagnostics for `RateLimitRuleResult` mask `PartitionKey` and skip the native `Partition` that also holds the key. Development's unredacted log viewer can show `PartitionKey`. Standard request and user fields may also contain raw identifiers. Treat logs as sensitive.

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

`TEntity` must derive from `AggregateRoot`. Define public `TResponse` and `TCreateRequest` classes in Contract projects, even for inherited or disabled actions. DRNDTO005, DRNDTO006 and DRNARCHITECTURE002 check signatures and nested models.

All three controllers expose protected `Service` and `Repository` properties. Custom services must return one non-null response per entity in input order. Write-only controllers exclude reads from HTTP routing and API discovery. Direct C# calls remain possible.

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

Use `SourceKnownController<TEntity, TResponse, TCreateRequest>` for reads and writes or `SourceKnownWriteOnlyController<TEntity, TResponse, TCreateRequest>` for writes alone. Both accept `ISourceKnownService<TEntity, TResponse, TCreateRequest>`.

- Implement creation, domain validation and response projection in the service. Override `SourceKnownService.CreateResponsesCoreAsync` to batch asynchronous enrichment for collections and pages.
- The controller exposes `Service.CreateResponseAsync` and `Service.CreateResponsesAsync` through its protected `Service` property. Its virtual `CreateEntityAsync` delegates to the service. Override it or an action only for transport-specific behavior.

Use controller policies for common permissions and action policies for additional write permissions. Inherited controller and action policies combine. For resource-specific checks, override the action and call an application authorization service before calling the base action. Pass the request cancellation token to that service. Return `Forbid()` where the result type permits. To throw in the request, prefer `ScopeContext.Problem.Forbidden(...)`. Request-dependent creation checks may also live in application mapping/domain services. The framework does not supply mandatory authorization hooks.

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

The Hosting package supplies the generator to Web SDK projects, including transitive consumers. It requires a .NET 10 or newer compiler host with Roslyn 5.12 APIs. When using project references, import Hosting's build target once at the common build root.

Declare a public, concrete, non-generic, top-level program in the web project. Use the program itself as the type argument, as in `AppProgram : DrnProgramBase<AppProgram>`. Referenced programs and subclasses of a closed program do not generate new roots.

Every class deriving directly or indirectly from `DrnProgramBase<TProgram>` must end with the case-sensitive suffix `Program`. Diagnostic `DRNHOSTING002` reports an error otherwise, including abstract, generic and nested descendants.

Return the generated singleton from the program's startup hook:

```csharp
protected override EndpointCollection<AppProgram> ConfigureEndpointCollection()
    => Helpers.EndpointFor.AppEndpointFor.EndpointCollection;
```

Use `EndpointCollection` and `PageCollection` on the generated roots. For `SampleProgram`, the roots are `Helpers.EndpointFor.SampleEndpointFor` and `Helpers.PageFor.SamplePageFor` under the program namespace. A class named `Program` uses the stem `App`.

Inject `IEndpointAccessor` to read mapped endpoints. To inspect route bindings, use `new DrnEndpointSource(accessor.EndpointHelper.EndpointDataSource)`.

Keep Razor compilation and `AdditionalFiles` enabled. Only Razor files with an `@page` directive create page members. Without page inputs, `PageCollection.All` is empty. Invalid logical paths, duplicate root names and conflicting definitions report `DRNHOSTING001`.

`PageCollection.All` is a read-only, case-insensitive set of identities and authored shortcuts. The flat set omits Area names. Use the group's `Area` when generating links. Host instances of the same program can have different Razor mappings. Keep typed controller routes identical across those instances. Read the current host's `IEndpointAccessor` mappings after base `ValidateEndpoints` completes.

Local public, concrete, top-level, non-generic `ControllerBase` subclasses include eligible inherited actions. `[NonAction]` excludes an action from generation. `IgnoreApi` only hides documentation. Accessors keep CLR names, including `Async`. MVC determines action names, areas and routes.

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

`AccessorController` also includes referenced controllers. Omit the path when you only need a type name, route override or exclusion. The default path follows the relative `Controllers` namespace and drops the final `Controller` suffix. An explicit path takes precedence.

- Member paths start with `Endpoint.` or `Page.`. Group mappings apply to endpoint groups.
- Set `Exclude = true` on a controller or member to manage it manually. Overloaded actions require exclusion and signature-bound accessors.
- `DRNHOSTING001` reports unsupported declarations, collisions and stale configuration with a suggested fix.

When `RouteTemplate` is omitted, legacy `ControllerRoute` metadata uses one distinct standard MVC `[Route]` template from the controller or its base classes. Multiple distinct templates, custom route providers or no template produce empty metadata. An explicit override wins, including `RouteTemplate = ""`. Runtime routing remains authoritative. Keep repeated route templates in handwritten controller-owned constants and retain shared contract constants. Do not reference generator-produced constants from routing declarations.

Add custom members in partial classes. Exclude a generated member before replacing it. For an overloaded action, bind the replacement property with `[EndpointAction(nameof(ItemsController.Read), typeof(Guid))]`, listing parameter types in declaration order.

Endpoint accessor paths support up to five group segments followed by the controller member, such as `A.B.C.D.E.Items`. Deeper paths report `DRNHOSTING001`; use a shorter `AccessorController` alias. Pages in folders or areas that are not C# identifiers can be excluded using their original path, such as `Page.user-profile.Edit`, and handled manually. Exclusions in valid groups preserve those groups for handwritten partial replacements.

Page identities follow file paths regardless of custom `@page` URLs. Top-level files appear under `Root`, folders form nested groups and area pages appear under `Areas.<Area>`. Pass the group's `Area` constant to `Url.Page` or tag helpers. Supply a logical `TargetPath` for referenced Razor inputs.

Pass route and query values to `Url.Endpoint`. For an absolute link with the request origin and deployment prefix, use `LinkGenerator.GetUriByEndpoint(HttpContext, endpoint, values)`.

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

Exclusions require a matching input and use page identity paths even when `@page` defines a custom route. They affect accessor generation only. MVC routing and authorization stay unchanged. Additional authored members need no exclusion.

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

## File Upload Validation

Apply `[FileUpload]` directly to an `IFormFile` property. Supply the maximum size in bytes and the allowed extensions, including the dots. Use `[Required]` to make the file mandatory.

```csharp
using System.ComponentModel.DataAnnotations;
using DRN.Framework.Hosting.Validation;
using Microsoft.AspNetCore.Http;

public class PictureInput
{
    [Required]
    [FileUpload(100 * 1024, ".jpg", ".jpeg", ".png")]
    public IFormFile? Picture { get; init; }
}
```

The annotation rejects empty and oversized files and checks the final extension without regard to case. Use `asp-validation-for="Picture"` on the same field. The check never opens the stream. Apply request body and multipart section limits before model binding. Limit simultaneous requests for expensive processing. Bound the bytes read and validate the actual content in the upload service before saving.

Use `ErrorMessage` for one message, or set `ErrorMessageResourceType` to a resource class with static string properties. Select an optional shared `ErrorMessageResourceName` and override individual reasons with `EmptyFileResourceName`, `TooLargeResourceName` and `InvalidExtensionResourceName`. Unspecified reasons use the shared message or the built-in English text. Use `{0}` for the field display name. The size and extension overrides also accept `{1}` for the maximum in bytes and the list of extensions respectively.

## Razor TagHelpers

Activate the framework TagHelpers in `Pages/_ViewImports.cshtml`:

```razor
@addTagHelper *, Microsoft.AspNetCore.Mvc.TagHelpers
@addTagHelper *, DRN.Framework.Hosting
```

Without the DRN directive, Vite resolution, CSP nonces, HTMX CSRF headers, active-page marking, and visibility helpers do not run.

| TagHelper | Target | Purpose |
| :--- | :--- | :--- |
| `AssetUrlTagHelper` | `link[href]`, `script[src]`, `img[src]`, `audio[src]`, `video[src]`, `video[poster]`, `source[src]`, `track[src]` | Applies the deployment prefix to local slash-prefixed paths. Use `drn-asset="false"` to opt out on an element. |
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

Under `/gateway`, both `/images/logo.svg` and `~/images/logo.svg` render as `/gateway/images/logo.svg`. An existing deployment prefix is preserved on a whole segment boundary. Use `~/gateway/logo.svg` if the application's own asset directory is also named `gateway`. The configured favicon is always an application path. Relative paths, external URLs, protocol-relative URLs and data URLs stay unchanged. For a `srcset` list, resolve each application path separately.

```razor
<img src="/images/logo.svg" alt="Logo"/>
<video src="/media/intro.mp4" poster="/images/intro.jpg" controls></video>
<link rel="stylesheet" href="/shared/site.css" drn-asset="false"/>
```

`drn-asset="false"` keeps `/shared/site.css` at the origin root and skips Vite lookup for that element. Razor still resolves an explicit `~/` path. The attribute is omitted from rendered HTML.

Vite script and link helpers and `ViteManifest.GetManifestItem` accept `buildwww/` and `node_modules/` entries with an optional `/` or `~/` prefix. For example, `/buildwww/app/ts/appPreload.ts`, `~/buildwww/app/ts/appPreload.ts` and `buildwww/app/ts/appPreload.ts` use the same manifest entry. The rendered URL includes the request's deployment prefix once. Icon links (`rel="icon"`) starting with `/` or `~/` always refer to static files.

For resolved entries, the helpers replace any existing `integrity` attribute with the manifest digest. Use the exact casing of the manifest key.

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

Publishing includes `wwwroot/**/.vite/manifest.json` automatically. If you set `IWebHostEnvironment.WebRootPath` outside `wwwroot`, include the manifests and assets in your publish items.

Stock Vite omits the `hash` field that DRN tag helpers require for subresource integrity. Add a build step that hashes each manifest entry's final uncompressed `file` bytes with SHA-256 and writes standard Base64 to `hash`, even when deploying only original files. Deploy the manifests together with their assets. See the [Sample Vite plugin](https://github.com/duranserkan/DRN-Project/blob/master/Sample.Hosted/vite.config.plugin.ts) and its [build configuration](https://github.com/duranserkan/DRN-Project/blob/master/Sample.Hosted/vite.config.ts).

For a Brotli-only entry, set `brotliOnly` to `true` and deploy `<file>.br`. All other entries require the original `file`.

During loading, `ViteManifest` rejects manifests outside the resolved root and assets outside their output directory or missing from disk with `ConfigurationException`. Deploy manifests, originals, and sidecars as regular files. Their paths below the web root must be free of symbolic links and reparse points. Normal startup loads manifests during pipeline configuration. Temporary hosts and `SkipValidation` skip that eager check.

Use unique JSON properties and unique source keys across all manifests after removing optional Vite source prefixes. Aliases for the same output must agree on `hash` and `brotliOnly`. Each output reserves its `.br` URL. Use relative file paths with forward slashes and no empty or dot segments, URL escapes, queries or fragments. The host checks hash format at load time. Verify decoded asset bytes against the manifest during deployment.

Missing manifests or unmatched entry names do not by themselves fail startup. An unresolved Vite script or stylesheet entry is omitted and replaced with an HTML comment in every environment, including Production. Verify that each referenced entry exists after the frontend build. With deferred validation, a failed load can retry on the next lookup after repair. A successful load, including an empty result, stays cached until restart.

Disable the publish item injection when an application owns this behavior itself:

```xml
<PropertyGroup>
  <DrnHostingViteManifestPublishItemsEnabled>false</DrnHostingViteManifestPublishItemsEnabled>
</PropertyGroup>
```

## Developer Diagnostics

Request logging and diagnostic buffering apply wherever `HttpScopeMiddleware` runs. Detailed exception pages and startup reports are Development features.

On developer exception pages, expand **Show exception details** or **Show compilation source** with Enter, Space or a click. These disclosures work without JavaScript.

Detailed HTTP exception responses require completed MFA and either the `SystemAdmin` role or a `TestPagesAccess` claim set to `true`, including failures on anonymous endpoints. The same check protects the diagnostic JSON fallback. Both responses set `Cache-Control: no-store`. Apply `[DeveloperExceptionPreview]` to preview endpoints and use `DeveloperExceptionAccess.AllowsAsync(settings, httpContext)` for their navigation links.

Hosts can configure `DeveloperExceptionAccess.Policy` with additional requirements or authentication schemes. Replacing the named policy preserves the built-in checks on attributed endpoints. Navigation evaluates the policy against the current page request. If policy evaluation fails during exception handling, the viewer receives a redacted response.

The role check accepts the exact claim types configured in `AuthenticationClaimConfig.Roles`, including its aliases. The role value `SystemAdmin` and permission claim type `TestPagesAccess` are case-sensitive.

Development exception pages opt out of redaction for their log viewer and request details, including headers, cookies, URLs, route values, and buffered bodies. The log viewer uses `ScopedLog.GetLogs(redact: false)`. Emitted diagnostics remain redacted, while scope events retain their contents. Diagnostic capture limits, `[IgnoreLog]`, HTML encoding, access rules, and configuration debug-view protections remain active. Keep these pages and saved startup reports private.

Failures while generating startup exception reports record the exception type, stack trace, and fixed `ReportGenerationFailed` category in scoped diagnostics. Their exception messages are omitted.

### Application startup report

In Development, `DrnProgramBase` captures one in-memory report per application after `ApplicationValidatedAsync` completes and before the server starts. Read it from the returned application or inject `ApplicationStartupReportProvider` in a host using `AddDrnHosting`.

```csharp
using DRN.Framework.Hosting.DrnProgram;

if (app.GetApplicationStartupReport() is { } report)
{
    foreach (var item in report.Pipeline.MiddlewareDetails)
        Console.WriteLine($"{item.Order}. {item.Stage}  {item.Name}");
}
```

Both `GetApplicationStartupReport()` and the provider's `Report` return null before publication and outside Development. The snapshot identifies the host assembly and environment, records `TemporaryApplication` and `SkipValidation`, and lists completed `StartupChecks`. A failed startup produces no successful snapshot.

In Sample, open **Startup** on [the protected developer preview](https://github.com/duranserkan/DRN-Project/blob/master/Sample.Hosted/README.md#swagger-and-test-pages). Hosting adds no report endpoint. To include the panel in your own authorized HTML preview, supply the provider through `RuntimeExceptionPage.Startup`. Require Development, completed MFA and an explicit developer permission. Disable response caching. Keep the inventory out of ordinary errors, APIs and shared logs.

| Section | What to inspect |
|---|---|
| `Stages` | Elapsed time for builder creation, build, pipeline setup, endpoint and service validation, startup checks as a group and any program action hooks. `CreationDuration` ends at the last completed stage. It excludes report generation and server start. |
| `Pipeline` | Startup filter types and top-level middleware in registration order. Each registration has a one-based order, name and hook or framework stage. `Unattributed` means DRN did not observe the registration at a stage boundary. Startup filters can wrap this pipeline when the server starts. |
| `Dependencies` | Expand each dependency type to inspect its names and versions. Framework declarations, .NET libraries and locked npm packages have separate availability indicators. |
| `Endpoints` | Selectors bound by endpoint validation, including aliases, patterns, order, methods, names, areas, pages and controller actions. Check `SuppressMatching` and `SuppressLinkGeneration` before treating a selector as reachable or usable for links. Compare with the separate `PageFor` identities and shortcuts and `EndpointFor` action labels. |

Temporary hosts and overrides that skip binding the DRN endpoint accessor report `Endpoints.IsAvailable == false`. A validated host with no routes reports an available, empty list. The report leaves pending route conventions alone and excludes changes made after binding.

You can call `app.GetRequestPipelineSummary()` and `app.GetApplicationDependencySummary()` explicitly in any environment. These calls resolve startup filters or reread the manifests without refreshing the snapshot. Check `StartupFiltersAvailable` and `MiddlewaresAvailable` independently. Outside Development, automatic stage tracking is off and explicit pipeline inspection shows `Unattributed`.

Development startup logs contain registration names and availability under `RequestPipelineSummary`, plus duration and counts under `ApplicationStartupReport`. Unavailable counts are null. DRN scoped logging ignores the full report, provider and route and dependency inventories even in the unredacted viewer. Keep serialized copies private. If capture or provider publication fails, check `StartupReportFailure.Category` for `CaptureFailed` or `ProviderFailed`. You can still read the application snapshot if only the provider failed.

If a diagnostic log write throws, `report.DiagnosticWriteFailed` is true and the Startup tab shows a warning. Remaining writes still run. The report retains no exception details and does not retry the failed write.

#### Dependency groups

| Member of `report.Dependencies` | Source and meaning |
|---|---|
| `Frameworks` | The host's `.runtimeconfig.json` declares framework names and versions. The runtime can select a different installed patch. |
| `LibraryGroups` | The host's `.deps.json` groups packages, projects, reference assemblies and other declared types. `Libraries` remains the flat list ordered by name and version. `IsAvailable` and the startup log's library count refer to this source. |
| `Frontend` | The host's npm lockfile separates direct packages (`npm`), direct development tools (`npm-dev`), transitive packages (`npm-transitive`) and transitive development packages (`npm-dev-transitive`). Each group lists a name and version pair once. Optional platform packages can appear even when the browser bundle omits them. |

The .NET files live in the application base directory. For frontend reporting, keep `package.json` and npm lockfile v2 or v3 in the host's content root. The npm project name must match the application name ignoring case. Root application, optional and development dependencies must agree with the lockfile and use exact versions. Root `optionalDependencies` count as direct packages and take precedence over matching `dependencies` entries.

The report checks unconditional exact npm `overrides` against locked versions, including `.` entries and references to direct pins such as `$ui`. For ranges, version selectors and nested overrides, it displays npm's locked resolution without independently resolving the dependency tree. No package manager or installed modules are needed.

In groups with overrides, **Requested** lists distinct version requests for that package name across the tree. **Override target** shows the configured versions or ranges, with direct references expanded. **Resolved** is the locked version for that row. Read these values through `library.Override?.Requested`, `library.Override?.Target` and `library.Version`. **Overridden** identifies a global rule, even if the version stayed the same. **Conditional override** means a nested or version-qualified rule exists for the name. The lockfile cannot always identify which installation it affected. Missing or unsafe specifications such as URLs and paths appear as unavailable.

Each manifest has a 4 MiB limit. Missing, invalid or mismatched sources leave the other groups available. `Frameworks` and `Frontend` are null when unavailable. An empty `Frontend` means the matching lockfile has no packages.

### Logging conventions

Use `IScopedLog` for request diagnostics and `WithEvent` to record an outcome and reason. Keep dedicated audit records separate from the full request log. Filter by logger category and event ID because IDs can repeat across modules.

Correlate audits and scoped logs by `CorrelationId` or, when available, the W3C `TraceId`. The HTTP request reference is `TraceIdentifier`. See [OpenTelemetry correlation](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Utils/README.md#opentelemetry-correlation).

### Startup Exception Reports

In Development, if the application fails during `RunAsync`, DRN Hosting attempts to write `StartupExceptionReport.html` beside the application assembly. Report generation is best effort; when no report can be created, use the startup logs. Production and staging use normal startup logs only.

When generated, the report can include:
-   Full stack traces with source code highlighting (if symbols available).
-   Environment details and configuration snapshots.
-   Scoped logs leading up to the crash.

### Browser Error Reports

Derive a controller from `ClientErrorControllerBase` in `DRN.Framework.Hosting.Controllers` and define its route prefix. The base supplies `[Authorize]`, model validation and `POST Report`. Override `CapturePolicy` to customize diagnostic capture or `Report` to change handling.

If present, `Sec-Fetch-Site` must be `same-origin` and `Origin` must match the request scheme, host and effective port. Empty, repeated or mismatched values return HTTP 403 before the report is logged.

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

Prefixes default to an empty array. Matching ignores case, respects `PathBase` and follows path segments, so `/Api` skips `/Apiary`. A trailing slash, query, fragment or relative segment fails startup validation. Matched browser endpoints keep their own behavior.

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

Prefer `ScopeContext.Problem` for immediate throws in DRN request handlers. Each helper matches an `ExceptionFor` factory, leaves public defaults unchanged and hides its stack frame. Use `ExceptionFor` during startup, in workers and reusable libraries, or when you need an exception object. Invalid server configuration maps to 500. Invalid submitted data maps to 400 with `Validation`.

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

Pre-creation exception filters run before response selection. Post-creation filters receive the populated model in registration order unless a pre-filter sets `SkipPostCreationFilter`.

Import `DRN.Framework.Hosting` for page options. Standalone hosts can use `services.Configure<DrnPageOptions>(...)` for confirmation responses.

Keep email delivery in `ConfigureIdentityOptions` and Swagger access policy in `ConfigureSwaggerOptions`. The [Sample host](https://github.com/duranserkan/DRN-Project/blob/master/Sample.Hosted/SampleProgram.cs) uses the discovered MFA routes.

```csharp
protected override void ConfigurePages(DrnPageOptions options)
{
    options.FaviconUrl = "/images/100.jpeg";
    options.MfaRedirection.Enabled = true;
}
```

| Option | How it resolves |
|---|---|
| `BadRequestPage`, `NotFoundPage`, `TooManyRequestsPage`, `ServerErrorPage` | On entry to `ConfigurePages`, MVC supplies the unique Razor page under `Pages` for the corresponding model or a subclass. Missing or ambiguous matches appear as `null`. |
| `Confirmation.ResultPage` | Uses the same discovery rules for `ConfirmationResultModel` when [confirmation services](#configure-confirmation-ui-in-a-consuming-app) are registered. |
| `AppPages` | Defaults to the program's immutable `PageCollection.All`, including authored shortcuts such as `/` and `/Swagger` in Sample. Without a generated collection it starts empty. Override it for custom request paths without the deployment prefix, query or fragment. |
| `MfaRedirection.Enabled` | Defaults to `false`. Enabling redirects requires both a setup and a challenge destination at startup. |
| `MfaRedirection.MfaSetupUrl`, `MfaRedirection.MfaLoginUrl` | Each defaults to the unique static route for the corresponding [MFA page model](#identity-mfa-razor-pages). Override missing, ambiguous or parameterized routes with explicit browser paths. |
| `MfaRedirection.LoginUrl`, `MfaRedirection.LogoutUrl` | Default to the `Identity.Application` cookie paths. Supply both explicitly when the host has no application cookie. |

Treat page options as startup configuration. `ConfigurePages` can run more than once for different options lifetimes. Inferred values are provisional until mapping finishes. Avoid side effects and copying preview URLs into `AppPages`. Explicit assignments stay fixed. Call base `ValidateEndpoints` in custom programs to validate the final mappings. Temporary applications skip this step. Assigning `null` to an MFA destination restores inference. Set `Enabled = false` to disable navigation.

For error and confirmation pages, startup checks explicit choices and updates inferred defaults after routing is mapped. No match leaves the page disabled. Multiple mapped matches require a choice. In `ConfigurePages`, set a Razor page name without `.cshtml` or assign `null` to disable that page. These examples use [`Get` from `Sample.Hosted.Helpers`](https://github.com/duranserkan/DRN-Project/blob/master/Sample.Hosted/Helpers/_Get.cs).

```csharp
options.ServerErrorPage = Get.Page.Root.SomethingWentWrong;
options.NotFoundPage = Get.Page.Root.NotFound;
options.BadRequestPage = Get.Page.Root.BadRequest;
options.TooManyRequestsPage = Get.Page.Root.TooManyRequests;
options.Confirmation.ResultPage = Get.Page.User.ConfirmationResult;
```

MFA navigation requires at least one path in `AppPages` besides login and logout. The middleware takes a case-insensitive snapshot that excludes both and leaves the shared collection intact. Inferred Razor and cookie paths are URL-encoded for redirects. Use request paths in `AppPages`. For example, the destination `~/verify?step=2#code` matches `/verify`.

Import `DRN.Framework.Hosting.Middlewares.ExceptionHandler` for these error page models.

| Option | Model | Browser status | Direct GET |
|---|---|---|---|
| `BadRequestPage` | `BadRequestPageModel` | 400 | 400 |
| `NotFoundPage` | `NotFoundPageModel` | 404 | 404 |
| `TooManyRequestsPage` | `TooManyRequestsPageModel` | 429 | 429 |
| `ServerErrorPage` | `ServerErrorPageModel` | 500 through 599 | 500 |

For requests that explicitly accept `text/html`, Hosting renders these pages for empty error responses and for exceptions when the viewer lacks diagnostic access. It preserves the status, deployment prefix, `Retry-After` header and request reference. For `429`, `TooManyRequestsPageModel` also exposes parsed `RetryAfterSeconds`, matched Razor `SourcePage`, and a validated local `ReturnPath` without query parameters or self-references. Missing routes still pass through authorization. API errors use [Problem Details](#api-failure-responses).

The pages allow anonymous access and disable caching. Override `OnInitialize()` to customize the model after `RequestId` is set. Display that reference without exception details. Keep layouts independent of the signed-in user and request path. If rendering fails before the response starts, viewers without diagnostic access receive redacted plain text.

For other browser response formats, derive from `DrnExceptionHandler`, register it for `IDrnExceptionHandler`, and override `WriteProductionErrorResponseAsync(HttpContext)`. Preserve the HTTP status and omit exception details. Supported API failures use the shared JSON contract described above.

For a 403 page, use `@model DRN.Framework.Hosting.Middlewares.ExceptionHandler.AccessDeniedPageModel` (or a subclass overriding `OnGet()`). It allows anonymous access and disables caching. With MVC TempData, `AddDrnIdentity` preserves the original request reference automatically. Set `options.ApplicationCookie.PreserveAccessDeniedRequestId = false` in `ConfigureIdentityOptions` to opt out.

For custom Identity registration, configure the application cookie after registering Identity and assigning other redirect callbacks.

```csharp
services.ConfigureApplicationCookie(options =>
{
    options.AccessDeniedPath = "/AccessDenied";
    options.Events.PreserveAccessDeniedRequestId();
});
```

`PreserveAccessDeniedRequestId()` is in the same namespace and requires MVC TempData services. It runs the existing callback first and stores the reference only for 302 redirects whose headers are still writable. Started responses and API 401/403 responses remain unchanged. `AccessDeniedPageModel` returns 403 on GET and consumes the stored reference once. Direct visits otherwise use their own `HttpContext.TraceIdentifier`. This is separate from `DrnPageOptions` status-page rendering. If the cookie scheme uses `EventsType`, call the extension on that events instance instead of `options.Events`.

### Request Body Buffering

Request diagnostics buffer POST, PUT and PATCH bodies only when `Content-Length` is known and within the configured limit. Diagnostic buffering always skips all form bodies, including non-Identity forms, and all bodies on endpoints marked with `[SensitiveRequestBody]`. Neither `DisableRequestBuffering` nor `MaxRequestBufferingSize` can override these exclusions. Kestrel size limits still apply. Scoped request logs omit bodies. Detailed exception models omit form values and show an unsupported-content marker for JSON bodies.

`Request_IpAddress` holds the remote IP or an empty string. Nonempty `l5d-client-id` headers are logged directly. Runtime redaction requires explicit classification. Filters and `DiagnosticSource` subscribers control their own exports. See [diagnostic limits and redaction](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Utils/Logging/Diagnostics/README.md).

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

Original and Brotli assets have separate URLs. Each URL serves a fixed representation regardless of `Accept-Encoding`. Restart the application after deploying a new manifest. During a rolling deployment, keep previous hashed URLs available through the previous release or a CDN. If serving old Brotli files from the new host, keep their manifest mappings under distinct keys too.

Preserve the exact case of asset URLs. Vite sidecar lookup is case-sensitive. The default response cache is case-insensitive, so a request with altered casing can hit a cached response even when a cold request would fail. Hosts that distinguish paths by case can set `UseCaseSensitivePaths = true` in `ConfigureResponseCachingOptions`. This affects the whole response cache.

## Local Development Infrastructure

Use `DRN.Framework.Testing` to provision Postgres during local Development without manual Docker management. The following setup keeps Testcontainers dependencies in Debug builds and explicitly enables local dependency launch.

### 1. Add the Debug-Only Package

NuGet consumers should reference the `DRN.Framework.Testing` version matching `DRN.Framework.Hosting`:

```xml
<ItemGroup Condition="'$(Configuration)' == 'Debug'">
    <PackageReference Include="DRN.Framework.Testing" Version="0.11.0" />
</ItemGroup>
```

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
global using DRN.Framework.Hosting;
global using DRN.Framework.Hosting.DrnProgram;
global using DRN.Framework.Hosting.Endpoints;
global using DRN.Framework.Utils.DependencyInjection;
global using DRN.Framework.Utils.Logging;
global using DRN.Framework.Utils.Scope;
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
