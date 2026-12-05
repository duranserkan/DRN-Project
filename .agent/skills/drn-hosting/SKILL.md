---
name: drn-hosting
description: "Configure DRN hosts, MFA, API errors, rate limits, Razor endpoints, CSP, static assets, and TagHelpers."
last-updated: 2026-12-05
difficulty: advanced
---

# DRN.Framework.Hosting

Use the installed `DRN.Framework.Hosting` package README and XML documentation for full signatures, examples, and defaults. [Locate the package](../overview-drn-framework/SKILL.md#documentation-and-source-references)

For `DRNHOSTING001`/`002`, `DRNAUTHORIZATION001`, and contract diagnostics, see [DRN Roslyn](../drn-roslyn/SKILL.md).

## DrnProgramBase Pattern

- Derive from `DrnProgramBase<TProgram>` implementing `IDrnProgram` and `AddServicesAsync`. Every derived program class must end with the case-sensitive suffix `Program` (`DRNHOSTING002`).
- Use public and protected override hooks only. `DrnProgramActions` exposes `ApplicationBuilderCreatedAsync` and `ApplicationValidatedAsync`.
- Configure Source-Known epoch and minimum UTC before startup or first ID/epoch use. Temporary hosts and `SkipValidation` never bypass time validation. Temporary apps skip endpoint validation and accessor population, run service validation and `ApplicationValidatedAsync`, and return without starting.
- Use explicit `DrnDevelopmentSettings` flags for tests. Never weaken runtime checks with environment branches. [DRN testing](../drn-testing/SKILL.md)
- Runtime response compression and startup static-asset pre-warming are removed in v0.11.0 (removed `ConfigureResponseCompressionOptions`, `ConfigureCompressionProviders`, `ConfigureBrotliCompressionLevel`, `ConfigureGzipCompressionLevel`, `StaticAssetWarmService`, and `IViteManifest.WarmReport`). Precompress static assets during the frontend build.
- Razor relies on IDE or `dotnet watch` Hot Reload rather than runtime compilation.

## Security Features

### MFA By Default

SMTP or required confirmation needs `Smtp:FromAddress=noreply@<domain>`. Only Development Mailpit and explicit test inboxes supply `noreply@localhost`. Register `AddConfirmedEmailAuthentication<TUser>()` after Identity for new and existing sessions.

MFA is enforced globally (including role and named-policy endpoints). Use `[AllowAnonymous]` for public routes and `AuthPolicy.MfaExempt` for authenticated access without MFA.

- Register an effective default or policy-selected auth scheme (exemption allowlists do not select schemes).
- Identity apps register `AddSignInManager<DrnSignInManager<TUser>>()` and `AddDrnIdentityMfaPolicies()`. Override `ConfigureAuthenticationClaims()` only for custom providers.
- Attribute-route derived management and password controllers. Allow anonymous `Forgot` and `Reset`. Recovery and resends use the stored address and return 200 for missing accounts or addresses. Global MFA ignores and skips issuing remembered-client cookies. Override Razor markup for confirmation content and `ConfigureEmailConfirmation` for subject and local destinations. See the Hosting README for delivery and partial MFA expiry.
- `ConfigureMFARedirection()` configures local setup and challenge pages (`null` disables redirection). Preserve base Identity renewal callbacks (refresh is not fresh MFA).
- Follow the [return URL checks](../basic-security-checklist/SKILL.md#redirect-destinations). External MFA claims must come from a validating authentication handler. The Hosting README's MFA section owns the mapping requirements.

### GDPR And Consent

`DrnDefaults` withholds non-essential cookies until consent. Apps own script activation, category preferences, and `IsEssential` flags.

### Swagger And Developer Tool Authorization

- Swagger defaults to Development only and serves **OpenAPI 3.2** by default (set `OpenApiVersion = OpenApiSpecVersion.OpenApi3_1` in `ConfigureSwaggerEndpointOptionsAction` if tooling requires 3.1). Set `AddSwaggerUI = false` to serve OpenAPI documents without UI.
- Outside Development, call base in `ConfigureSwaggerOptions` and set `AddSwagger = true`. A nonblank `AuthorizationPolicy` protects the UI, assets, and OpenAPI documents, including custom document routes. Documents retain that protection with the UI disabled. A null policy selects the application's fallback policy. MFA still applies.
- Swagger UI `RoutePrefix` accepts nonempty ASCII letter, digit, hyphen, or underscore segments and rejects root mounts. Reserve its subtree for Swagger CSP and retain base behavior in `ConfigureSecurityHeaderPolicyBuilder`. Browser-tab titles default to API name and version.

## Page And Endpoint Management

- **Source-Known controllers**: Use `SourceKnownReadOnlyController<TEntity, TResponse>`, `SourceKnownController<TEntity, TResponse, TCreateRequest>`, or `SourceKnownWriteOnlyController<TEntity, TResponse, TCreateRequest>`. Controllers expose protected `Service` and `Repository`, delegate projection to `Service`, and expose virtual `CreateEntityAsync`.
- `DRNAUTHORIZATION001` requires explicit nonblank named policies on exposed Source-Known controller actions. Keep resource checks in app code. Disable inherited actions with `[NonAction]` (`IgnoreApi` only hides OpenAPI docs). SPA APIs use bearer-only schemes, and cookie APIs require antiforgery.
- **Automatic hosted accessors (v0.11.0)**: SDK Web hosts generate `<ProgramStem>EndpointFor` and `<ProgramStem>PageFor` roots under `<ProgramNamespace>.Helpers` (`App*` for `Program`), replacing assembly-scanned `EndpointCollectionBase<TProgram>`.
  - Return the generated `EndpointCollection<TProgram>` singleton from `ConfigureEndpointCollection()` and pair it with the generated `PageCollection` singleton. Use `IEndpointAccessor` instead of removed static catalog properties.
  - Customize generated groups/controllers/members via partial classes and `[AccessorGroup]`, `[AccessorController]`, `[AccessorMember]`, and `[EndpointAction]` attributes. Keep `Get` facades and route constants handwritten. Controller accessors require `ControllerBase` (`DRNHOSTING001`).
- Use MVC routing or `Url.Endpoint(endpoint, values)` for paths and `LinkGenerator.GetUriByEndpoint` for absolute links. Use `~/` in HTML/HTMX (`ApplicationUrlTagHelper`), `Url.Content` in C#, and `Request.ApplicationUrl` for configured destinations to preserve `PathBase`. Never cache request URLs or auth results statically. [Razor conventions](../frontend-razor/SKILL.md)
- `IPageUtils.RenderPageAsync` supports `_ViewStart`, layouts, and links for unmatched requests, disposing its DI scope asynchronously on success or failure. `parentContext` preserves `PathBase` and nonce without transferring scope ownership.

## Error Responses

Map status from the caught exception. Its name, inner exception, and Problem Details `Type` do not set status. `SanitizeText` bounds free text. Review its contents before capture using the [diagnostic guidance](../drn-utils/SKILL.md#scoped-logging-and-classification).

- **Status mapping**: `DrnException` subclasses keep their status (default 500). Flurl keeps 400 to 499, 503, and 504 and maps other failures to 502. `BadHttpRequestException` keeps `StatusCode` (default 400). Other exceptions return 500. Preserve cancellation/aborts and never replace a started response.
- **API Problem Details**: API 400 to 599 responses emit `application/problem+json` in every environment with `JsonConventions.DefaultOptions` (ignoring MVC/HTTP JSON overrides). Unmatched API routes and 405s use `DrnApiErrorOptions.PathPrefixes` (default empty). `requestId` is `HttpContext.TraceIdentifier`, and `instance` defaults to `PathBase + Path` without query. Leave `Type` unset for routine failures and never expose CLR names, routes, or request data.
- `ScopeContext.Problem` supplies missing public fields without overriding standard fields or validation errors. Apply `[DisableDrnProblemDetails]` to opt out of DRN formatting and Swagger error metadata while keeping native auth and responses.
- **HTMX requests**: `DrnApiErrorOptions.HandleHtmxRequests` defaults to `false`. Enable it for HTMX Problem Details (including Razor handlers) while preserving redirects, auth, opt-outs, and custom bodies. Razor `Page()` returns HTML, while `ObjectResult` with `ValidationProblemDetails(ModelState)` returns JSON at 400/422. [Browser Problem Details](../drn-buildwww-libraries/SKILL.md#problem-details-consumer)
- **Custom error pages**: Configure anonymous, non-cacheable 400/404/5xx Razor pages via `DrnPageOptions` (`BadRequestPageModel`, `NotFoundPageModel`, `ServerErrorPageModel`, plus `FaviconUrl`). Supported API exceptions bypass `WriteProductionErrorResponseAsync` unless opted out. For 403 references, use `AccessDeniedPageModel` and `CookieAuthenticationEvents.PreserveAccessDeniedRequestId()`.
- **Development diagnostics (v0.11.0)**: Detailed exception pages and diagnostic JSON fallback require completed MFA plus `SystemAdmin` or `TestPagesAccess=true`, honor `DeveloperExceptionAccess.Policy`, and emit `Cache-Control: no-store`. Protect preview routes with `[DeveloperExceptionPreview]` and gate UI links with `DeveloperExceptionAccess.AllowsAsync`. `DeveloperView` no longer triggers diagnostics before auth, and `ExceptionPageAccessor.IsExceptionPage(path)` takes one parameter.

## Rate Limiting, Toasts, And Browser Error Reports

- **Rate limiting**: Derive from `SingletonRateLimitRule` or `ScopedRateLimitRule`. Return `null` when inapplicable, or a `RateLimitRuleResult` quota, custom partition, allow, or deny result. Lower `Order` runs first and quotas compose. `ShortCircuitOnMatch` runs first at the same order and stops later rules on match. `[DisableRateLimiting]` bypasses pre-auth quota (`[EnableRateLimiting]` does not). `PolicyName` targets matching policies (`null` global, blank invalid). Defaults: post-auth 250/min, pre-auth IP 2,500/min (`DrnAppFeatures:DrnRateLimit`). Use stable user IDs plus scheme (never display names), immutable partition inputs (never captured `HttpContext`), and keyed-hash rejection logs (`PlainText` only for controlled dev/audit sinks). State is process-local. Enforce cross-replica quotas at the edge or with a distributed limiter.
- **HTMX toasts**: Call `HttpResponse.SendToast` (or severity helpers from `DRN.Framework.Hosting.Extensions`) before the response starts to emit `showToast` while preserving other `HX-Trigger` events.
- **Browser error reports**: Derive from `ClientErrorControllerBase` and declare the app route prefix. Base supplies `[Authorize]`, `[ApiController]` validation, and virtual `POST Report` (default body cap `DrnAppFeatures:ClientErrorMaxRequestBodyBytes = 3600`, shared per-user sliding window `ClientErrorPermitLimit = 5` per `ClientErrorWindowSeconds = 60`). Override `CapturePolicy` for review metadata.

## TagHelpers And Static Assets

Activate in `_ViewImports.cshtml`:

```razor
@addTagHelper *, Microsoft.AspNetCore.Mvc.TagHelpers
@addTagHelper *, DRN.Framework.Hosting
```

- `authorized-only` and `anonymous-only` are presence-only markers checking `ScopeContext.Authenticated` (even `"false"` enables filtering, and they do not check MFA). `policy-only="PolicyName"` checks authorization with optional `policy-resource` and fails on invalid policy names. Visibility never replaces endpoint authorization.
- **Vite manifests and headers**: Publish `.vite/manifest.json` with assets (auto-included by `DrnHostingViteManifestPublishItemsEnabled`, default `true`). Every manifest entry must provide a 44-char Base64 SHA-256 `hash` of uncompressed bytes. `brotliOnly` entries require only `.br`, others require the original file. Symlinks below web root are rejected. Use `DrnStaticFileHeaderOptions` (`Set`, `Remove`, `Override`, `IfMissing`) for startup exact-path headers. `/robots.txt` sets `Cache-Control: no-cache` by default.

## Related Skills

- [DRN framework overview](../overview-drn-framework/SKILL.md)
- [DRN Roslyn](../drn-roslyn/SKILL.md)
- [EntityFramework](../drn-entityframework/SKILL.md)
- [Razor frontend](../frontend-razor/SKILL.md)
- [buildwww libraries](../drn-buildwww-libraries/SKILL.md)
