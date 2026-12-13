---
name: drn-hosting
description: "Configure DRN hosts, MFA, API errors, rate limits, Razor endpoints, CSP, static assets, and TagHelpers."
last-updated: 2026-12-13
difficulty: advanced
---

# DRN.Framework.Hosting

Check the [installed package](../overview-drn-framework/SKILL.md#documentation-and-source-references) README and XML docs. See [DRN Roslyn](../drn-roslyn/SKILL.md) for diagnostics.

## DrnProgramBase Pattern

- Derive from `DrnProgramBase<TProgram>` (`IDrnProgram`, `AddServicesAsync`). Program classes must end with `Program` (`DRNHOSTING002`).
- `DrnProgramActions` exposes `ApplicationBuilderCreatedAsync`, `ApplicationBuiltAsync`, `ApplicationValidatedAsync`. `IDrnStartupCheck` runs provider-neutral async startup checks.
- Configure Source-Known epoch and minimum UTC before startup or first ID use (never bypassed by temporary hosts or `SkipValidation`). Temporary apps skip endpoint validation and accessor population, run service validation and `ApplicationValidatedAsync`, and exit.
- Use explicit `DrnDevelopmentSettings` flags for tests. Never weaken runtime checks with environment branches. [DRN testing](../drn-testing/SKILL.md)
- Precompress static assets during frontend builds (no runtime compression or pre-warming). Razor uses IDE or `dotnet watch` Hot Reload.
- **Forwarded headers**: Defaults are `XForwardedFor | XForwardedProto | XForwardedPrefix` (no `X-Forwarded-Host`), `ForwardLimit = 1`, loopback-only `KnownIPNetworks` (`TrustPrivateNetworks = false`), and cleared `KnownProxies`. Set `KnownIPNetworks`/`KnownProxies`, `ForwardLimit`, or `XForwardedHost` explicitly for Kubernetes or multi-hop proxies.

## Security Features

### MFA By Default

MFA is enforced globally (including role and named-policy endpoints). Use `[AllowAnonymous]` for public routes and `AuthPolicy.MfaExempt` for authenticated access without MFA.

- `AddDrnIdentity<TUser>()` requires confirmed email and MFA. In `ConfigureIdentityOptions` customize `ConfigureIdentity`, `EmailConfirmation`, `Renewal` and `ApplicationCookie.Configure` (24h default). Mark unique login/logout pages with `[IdentityLoginPage]` and `[IdentityLogoutPage]`. With `AddDrnIdentityApiEndpoints<TUser>()` opt into `AddConfirmedEmailAuthentication<TUser>()` and `AddDrnIdentityMfaPolicies()`. Both queue mail and require unique email. Standalone hosts supply `SmtpEmailSettings` or a sender and name confirmation `EmailEndpoint.EndpointName`. Cookie clients call `GetAntiforgeryToken` after sign-in or setup for management POSTs. Preserve stamp checks and local revocation.
- Require unused `TwoFactorCode` for enrolled changes. Use `IIdentityAttemptStore<TUser>` and lockout. Sign-in and factor changes own the transaction. See Hosting README for cutover.
- **SMTP and confirmation UI** accept a bare `Smtp:FromAddress` such as `accounts@example.org`. Staging and Production require a non-local DNS domain and encrypted relay when `Smtp:Enabled = true` or DRN's fallback `SmtpEmailSender` is active. Custom non-SMTP senders need no SMTP config. Development Mailpit and test inboxes supply `noreply@localhost`. Use `DrnPageOptions.Confirmation` for `ResultPage` (`ConfirmationResultModel` and a resolvable `IPageUtils`) and local `SuccessRedirectUrl`/`FailureRedirectUrl` overrides. Apps own the views and use `ResendConfirmationEmailPageModel<TUser>` for resends.
- **Provider-neutral / OIDC (Keycloak)**: Core Hosting needs no ASP.NET Identity. Use multi-value + `TrustedIssuers` `MfaClaimConfig` in `ConfigureAuthenticationClaims()`, `IMfaChallengeHandler` (`true` owns response, `false` falls back) for MFA-only step-up challenges, `[NoReferrer]` (`INoReferrerMetadata`), public `MfaClaimPreservation`, and `AuthAuditLogging`. `MfaRequirement` is a `sealed record` (compose separate `IAuthorizationRequirement` types instead of subclassing). External MFA claims require a validating handler.
- Register an effective default or policy-selected auth scheme (exemptions do not select schemes). Attribute-route management/password controllers (`TUser : class`). Show `SharedKey` only during enrollment. Allow anonymous `Forgot`/`Reset`. Queue recovery with `QueuePasswordResetCode<TUser>` and apply via `IdentityPasswordRecovery.ResetAsync`.
- In `ConfigurePages`, set `MfaRedirection.Enabled = true` for browser redirects. Override missing or ambiguous `MfaSetupUrl` or `MfaLoginUrl`. Replace read-only `PageCollection.All` defaults via `AppPages` for custom paths or Areas. Include a path besides cookie login and logout. Redirects skip known APIs and never grant access. Pending MFA allows only enrollment or challenge. Challenges need a restricted cookie and matching pending session. `OnTwoFactorSignInVerifiedAsync` runs after verification and before sign-in. Follow [return URL checks](../basic-security-checklist/SKILL.md#redirect-destinations).

### GDPR And Consent

`DrnDefaults` withholds nonessential cookies until consent. Apps own scripts, category preferences and `IsEssential`. Name cookies with `settings.GetCookieName(purpose)`.

### Swagger And Developer Tool Authorization

- Swagger defaults to Development and serves **OpenAPI 3.2** (set `OpenApiVersion = OpenApiSpecVersion.OpenApi3_1` in `ConfigureSwaggerEndpointOptionsAction` if 3.1 is needed). Set `AddSwaggerUI = false` to serve OpenAPI documents only.
- Outside Development, call base in `ConfigureSwaggerOptions` and set `AddSwagger = true`. A nonblank `AuthorizationPolicy` protects UI, assets, and OpenAPI docs (even with UI disabled). A null policy uses the fallback policy. MFA still applies.
- `RoutePrefix` accepts nonempty ASCII alphanumeric/hyphen/underscore segments and rejects root mounts. Reserve its subtree for Swagger CSP and keep base in `ConfigureSecurityHeaderPolicyBuilder`. Tab titles default to API name and version.

## Page And Endpoint Management

- **Source-Known controllers**: Use `SourceKnownReadOnlyController<TEntity, TResponse>`, `SourceKnownController<TEntity, TResponse, TCreateRequest>`, or `SourceKnownWriteOnlyController<TEntity, TResponse, TCreateRequest>` (protected `Service`/`Repository`, virtual `CreateEntityAsync`).
- `DRNAUTHORIZATION001` requires nonblank named policies on exposed Source-Known actions. Keep resource checks in app code. Disable inherited actions with `[NonAction]` (`IgnoreApi` only hides OpenAPI). SPA APIs use bearer-only schemes. Cookie APIs require antiforgery.
- **Automatic hosted accessors**: SDK Web hosts generate `<ProgramStem>EndpointFor` and `<ProgramStem>PageFor` under `<ProgramNamespace>.Helpers` (`App*` for `Program`). Return `EndpointCollection<TProgram>` from `ConfigureEndpointCollection()` and pair with `PageCollection`. Inject `IEndpointAccessor` for lookups. Customize via partials and `[AccessorGroup]`, `[AccessorController]`, `[AccessorMember]`, `[EndpointAction]`. Keep `Get` facades and route constants handwritten. Controller accessors require `ControllerBase` (`DRNHOSTING001`).
- Use MVC routing, `Url.Endpoint`, `LinkGenerator.GetUriByEndpoint`, `~/` (`ApplicationUrlTagHelper`), `Url.Content`, and `Request.ApplicationUrl` to preserve `PathBase`. Never cache request URLs or auth results statically. [Razor conventions](../frontend-razor/SKILL.md)
- `IPageUtils.RenderPageAsync` (instance or `Action<TModel>` overload) initializes `PageContext` and `ViewData` before callbacks, disposes framework-created models on exit (`IAsyncDisposable`/`IDisposable`) without disposing caller-supplied models, preserves `TraceIdentifier`, `PathBase`, and nonce via `parentContext`, supports `_ViewStart`/layouts/links for unmatched requests, and disposes its child DI scope asynchronously.

## Error Responses

Map status from the caught exception (not its name, inner exception, or Problem Details `Type`). `SanitizeText` bounds free text. Review captures via [diagnostic guidance](../drn-utils/SKILL.md#scoped-logging-and-classification).

- **Status mapping**: `DrnException` keeps status (default 500). Flurl keeps 400-499, 503, 504 (others -> 502). `BadHttpRequestException` keeps `StatusCode` (default 400). Others return 500. Preserve cancellation/aborts and never replace a started response.
- **API Problem Details**: API 400-599 responses emit `application/problem+json` with `JsonConventions.DefaultOptions`. Unmatched API routes/405s use `DrnApiErrorOptions.PathPrefixes` (default empty). `requestId` is `HttpContext.TraceIdentifier`. `instance` defaults to `PathBase + Path`. Leave `Type` unset for routine failures and never expose CLR names, routes, or request data. `ScopeContext.Problem` supplies missing public fields. `[DisableDrnProblemDetails]` opts out.
- **HTMX requests**: Enable `DrnApiErrorOptions.HandleHtmxRequests` (default `false`) for HTMX Problem Details while preserving redirects, auth, opt-outs, and custom bodies. Razor `Page()` returns HTML. `ObjectResult` with `ValidationProblemDetails(ModelState)` returns JSON at 400/422. [Browser Problem Details](../drn-buildwww-libraries/SKILL.md#problem-details-consumer)
- **Browser pages.** `ConfigurePages` discovers unique `BadRequestPageModel`, `NotFoundPageModel`, `ServerErrorPageModel` and, with confirmation services, `ConfirmationResultModel`. Startup checks mappings. Choose a page by name or use null to disable it. Set `FaviconUrl` as needed. Keep errors anonymous and uncached. Override `OnInitialize()` for page data. `AddDrnIdentity` discovers `AccessDeniedPageModel` in DRN hosts and preserves 403 references with MVC TempData.
- **Development diagnostics**: Detailed pages/JSON require completed MFA plus `SystemAdmin` or `TestPagesAccess=true`, honor `DeveloperExceptionAccess.Policy`, and send `Cache-Control: no-store`. Use `[DeveloperExceptionPreview]`, `DeveloperExceptionAccess.AllowsAsync`, and `ExceptionPageAccessor.IsExceptionPage(path)`.

## Rate Limiting, Toasts, And Browser Error Reports

- **Rate limiting**: Derive from `SingletonRateLimitRule` or `ScopedRateLimitRule` returning `null` or `RateLimitRuleResult`. Lower `Order` runs first. `ShortCircuitOnMatch` stops later rules. `[DisableRateLimiting]` bypasses pre-auth quota. `PolicyName` targets matching policies (`null` global, blank invalid). Defaults: 250/min post-auth, 2,500/min pre-auth IP (`DrnAppFeatures:DrnRateLimit`). Use stable user ID + scheme, immutable partition inputs, and keyed-hash rejection logs. State is process-local. Enforce cross-replica quotas externally.
- **HTMX toasts**: Call `HttpResponse.SendToast` (`DRN.Framework.Hosting.Extensions`) before response start to emit `showToast` while preserving other `HX-Trigger` events.
- **Browser error reports**: Derive from `ClientErrorControllerBase` with a route prefix (`[Authorize]`, `[ApiController]`, virtual `POST Report`, defaults: 3,600-byte cap, 5 req/60s per user). Override `CapturePolicy` for review metadata.

## TagHelpers And Static Assets

Activate in `_ViewImports.cshtml`:

```razor
@addTagHelper *, Microsoft.AspNetCore.Mvc.TagHelpers
@addTagHelper *, DRN.Framework.Hosting
```

- `authorized-only` and `anonymous-only` are presence-only markers checking `ScopeContext.Authenticated` (not MFA). `policy-only="PolicyName"` checks authorization with optional `policy-resource` and fails on invalid names. Visibility never replaces endpoint authorization.
- **Vite manifests and headers**: Publish `.vite/manifest.json` (`DrnHostingViteManifestPublishItemsEnabled`, default `true`) with 44-char Base64 SHA-256 uncompressed `hash` (`brotliOnly` needs only `.br`, others need originals, symlinks below web root rejected). Use `DrnStaticFileHeaderOptions` (`Set`, `Remove`, `Override`, `IfMissing`) for startup exact-path headers. `/robots.txt` defaults to `Cache-Control: no-cache`.

## Related Skills

- [DRN framework overview](../overview-drn-framework/SKILL.md)
- [DRN Roslyn](../drn-roslyn/SKILL.md)
- [EntityFramework](../drn-entityframework/SKILL.md)
- [Razor frontend](../frontend-razor/SKILL.md)
- [buildwww libraries](../drn-buildwww-libraries/SKILL.md)
