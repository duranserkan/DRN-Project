---
name: drn-hosting
description: "Configure DRN hosts, MFA, API errors, rate limits, Razor endpoints, CSP, static assets, and TagHelpers."
last-updated: 2026-12-20
difficulty: advanced
---

# DRN.Framework.Hosting

See [installed README/XML docs](../overview-drn-framework/SKILL.md#documentation-and-source-references) and [diagnostics](../drn-roslyn/SKILL.md).

## DrnProgramBase Pattern

- Derive from `DrnProgramBase<TProgram>` (`IDrnProgram`, `AddServicesAsync`). Program classes end with `Program` (`DRNHOSTING002`).
- `DrnProgramActions` hooks `ApplicationBuilderCreatedAsync`, `ApplicationBuiltAsync`, `ApplicationValidatedAsync`.
- All hosts validate Source-Known generation time even with `SkipValidation`. Set overrides before startup or first ID/epoch use.
- Temporary apps skip endpoint validation. `IEndpointAccessor` resolves with empty collections. Service validation honors `SkipValidation`. Async provider-neutral `IDrnStartupCheck` and `ApplicationValidatedAsync` run before exit.
- Use `DrnDevelopmentSettings` flags for tests. Never weaken runtime checks via environment branches. [DRN testing](../drn-testing/SKILL.md)
- Precompress static assets in frontend builds (no runtime compression or pre-warming). Razor uses IDE or `dotnet watch` Hot Reload.
- **Forwarded headers**: Defaults use `XForwardedFor | XForwardedProto | XForwardedPrefix` (no `X-Forwarded-Host`), `ForwardLimit = 1`, loopback `KnownIPNetworks` (`TrustPrivateNetworks = false`), and empty `KnownProxies`. Set `KnownIPNetworks`/`KnownProxies`, `ForwardLimit`, or `XForwardedHost` explicitly for Kubernetes or multi-hop proxies.

## Security Features

### MFA By Default

Global MFA covers roles and named policies. Use `[AllowAnonymous]` for public routes and `AuthPolicy.MfaExempt` for authenticated access without MFA.

- `AddDrnIdentity<TUser>()` enforces confirmed email and MFA. Override its 24h cap afterward with `AddDrnIdentityMfaPolicies(maxSessionLifetime)`. Customize `ConfigureIdentity`, `EmailConfirmation`, `Renewal` and `ApplicationCookie.Configure` in `ConfigureIdentityOptions`. Mark unique login/logout pages with `[IdentityLoginPage]`/`[IdentityLogoutPage]`. With `AddDrnIdentityApiEndpoints<TUser>()`, opt into `AddConfirmedEmailAuthentication<TUser>()` and `AddDrnIdentityMfaPolicies()`. Both queue mail and require unique email. Standalone hosts supply `SmtpEmailSettings` or a sender and name confirmation `EmailEndpoint.EndpointName`. Cookie clients call `GetAntiforgeryToken` after sign-in/setup for management POSTs. Keep stamp checks and local revocation.
- Require unused `TwoFactorCode` for enrolled changes. Use `IIdentityAttemptStore<TUser>` and lockout. Sign-in and factor changes own the transaction. See Hosting README for cutover.
- **Email**. Use bare `Smtp:FromAddress` (Mailpit `noreply@localhost`). Staging/Production SMTP (enabled or fallback `SmtpEmailSender`) needs a non-local DNS domain and encrypted relay. Non-SMTP skips SMTP config. `DrnPageOptions.Confirmation` needs linkable GETs for `FormPage` (`ConfirmEmailPageModel<TUser>`) and `ResetPasswordPage`, `IPageUtils` for `ResultPage` (`ConfirmationResultModel`) and local `SuccessRedirectUrl`/`FailureRedirectUrl`. `[EmailLinkAntiforgery]` only if the link alone selects the account. Resend via `ResendConfirmationEmailPageModel<TUser>`.
- OIDC (Keycloak) works without Identity. External MFA claims need a validating handler. Set multi-value `MfaClaimConfig` and `TrustedIssuers` in `ConfigureAuthenticationClaims()`. Use `IMfaChallengeHandler` for MFA step-up (`true` owns response, `false` falls back), `[NoReferrer]` (`INoReferrerMetadata`), and `MfaClaimPreservation`. Compose extra `IAuthorizationRequirement` types beside sealed `MfaRequirement`.
- For [identifier traceability](../../../AGENTS.md#identifier-traceability), reuse `AuthAuditLogging` and verified account evidence.
- Register an effective default or policy-selected auth scheme (exemptions do not select schemes). Attribute-route management/password controllers (`TUser : class`). Show `SharedKey` only during enrollment. Allow anonymous `Forgot`/`Reset`. Queue recovery with `QueuePasswordResetCode<TUser>` and apply via `IdentityPasswordRecovery.ResetAsync`.
- Set `MfaRedirection.Enabled = true` in `ConfigurePages` for browser redirects. Override missing/ambiguous `MfaSetupUrl`/`MfaLoginUrl`. Override `PageCollection.All` via `AppPages` for custom paths/Areas and include a path besides login/logout. Redirects skip APIs and never grant access. Pending MFA allows only enrollment or challenge (restricted cookie + matching pending session). Derive browser Identity pages from `LoginPageModel<TUser>`, `EnableAuthenticatorPageModel<TUser>`, and `LoginWith2FaPageModel<TUser>`. Use `IdentityPageModelExtensions` and `DrnSignInManagerExtensions.SignInForMfa*` for 5-min restricted cookies and `ModelState` errors. `OnTwoFactorSignInVerifiedAsync` runs between verification and sign-in. Follow [return URL checks](../basic-security-checklist/SKILL.md#redirect-destinations).

### GDPR And Consent

`DrnDefaults` withholds nonessential cookies until consent. Apps own scripts, category preferences and `IsEssential`. Name cookies with `settings.GetCookieName(purpose)`.

### Swagger And Developer Tool Authorization

- Swagger defaults to Development and serves **OpenAPI 3.2** (set `OpenApiVersion = OpenApiSpecVersion.OpenApi3_1` in `ConfigureSwaggerEndpointOptionsAction` if needed). Set `AddSwaggerUI = false` for OpenAPI docs only.
- Outside Development, call base in `ConfigureSwaggerOptions` and set `AddSwagger = true`. Nonblank `AuthorizationPolicy` protects UI, assets, and OpenAPI docs (even without UI). Null uses the fallback policy. MFA still applies.
- `RoutePrefix` allows nonempty ASCII alphanumeric/hyphen/underscore segments and rejects root mounts. Reserve its subtree for Swagger CSP and keep base in `ConfigureSecurityHeaderPolicyBuilder`. Tab titles default to API name/version.

## Page And Endpoint Management

- **Source-Known controllers**: `SourceKnownReadOnlyController<TEntity, TResponse>`, `SourceKnownController<TEntity, TResponse, TCreateRequest>`, `SourceKnownWriteOnlyController<TEntity, TResponse, TCreateRequest>` (protected `Service`/`Repository`, virtual `CreateEntityAsync`).
- `DRNAUTHORIZATION001` requires nonblank named policies on exposed Source-Known actions. Keep resource checks in app code. Disable inherited actions via `[NonAction]` (`IgnoreApi` only hides OpenAPI). SPA APIs use bearer-only schemes. Cookie APIs require antiforgery.
- **Hosted accessors**: SDK Web hosts generate `<ProgramStem>EndpointFor`/`<ProgramStem>PageFor` in `<ProgramNamespace>.Helpers` (`App*` for `Program`). Return `EndpointCollection<TProgram>` from `ConfigureEndpointCollection()` with `PageCollection`. Inject `IEndpointAccessor`. Customize via partials and `[AccessorGroup]`, `[AccessorController]`, `[AccessorMember]`, `[EndpointAction]`. Keep `Get` facades and route constants handwritten. Controller accessors require `ControllerBase` (`DRNHOSTING001`).
- Start paths with `/`. Assets honor `PathBase` unless `drn-asset="false"`. Use MVC, `Url.Endpoint`, `LinkGenerator.GetUriByEndpoint`, `~/`, `Url.Content`, or `Request.ApplicationUrl`. Never cache request URLs or auth results statically. [Razor](../frontend-razor/SKILL.md)
- `IPageUtils.RenderPageAsync` (instance or `Action<TModel>`) initializes `PageContext`/`ViewData` before callbacks, disposes framework-created models (`IAsyncDisposable`/`IDisposable`) without disposing caller models, preserves `TraceIdentifier`/`PathBase`/nonce via `parentContext`, supports `_ViewStart`/layouts/links for unmatched requests, and disposes its child scope asynchronously.

## Error Responses

Prefer [ScopeProblem helpers](../drn-sharedkernel/SKILL.md#choosing-an-exception) in requests. The caught exception sets status. `SanitizeText` bounds free text. [Capture rules](../drn-utils/SKILL.md#scoped-logging-and-classification)

- `DrnException` keeps its status (default 500). Flurl keeps 400-499, 503, 504 (others -> 502). `BadHttpRequestException` keeps `StatusCode` (default 400). Others map to 500. Preserve cancellation, aborts and started responses.
- **API Problem Details**: API 400-599 responses emit `application/problem+json` with `JsonConventions.DefaultOptions`. Unmatched API routes/405s use `DrnApiErrorOptions.PathPrefixes` (default empty). `requestId` is `TraceIdentifier`. `instance` defaults to `PathBase + Path`. Leave `Type` unset for routine failures and never expose CLR names, routes, or request data. `ScopeContext.Problem` fills missing fields. `[DisableDrnProblemDetails]` opts out.
- **HTMX requests**: Enable `DrnApiErrorOptions.HandleHtmxRequests` (default `false`) for HTMX Problem Details while keeping redirects, auth, opt-outs, and custom bodies. Razor `Page()` returns HTML. `ObjectResult` with `ValidationProblemDetails(ModelState)` returns JSON at 400/422. [Browser Problem Details](../drn-buildwww-libraries/SKILL.md#problem-details-consumer)
- **Browser pages**: `ConfigurePages` discovers unique `BadRequestPageModel`, `NotFoundPageModel`, `TooManyRequestsPageModel` (429: `RetryAfterSeconds`, `SourcePage`, local `ReturnPath`), `ServerErrorPageModel`, and (with confirmation services) `ConfirmationResultModel`. Startup checks mappings. Name a page or set null to disable. `FaviconUrl` normalizes `~/` to `/`. Keep errors anonymous and uncached. Override `OnInitialize()` for page data. `AddDrnIdentity` discovers `AccessDeniedPageModel` in DRN hosts and keeps 403 references via TempData.
- **Development diagnostics**: Detailed pages/JSON need completed MFA plus `SystemAdmin` or `TestPagesAccess=true`, honor `DeveloperExceptionAccess.Policy`, and send `Cache-Control: no-store`. Use `[DeveloperExceptionPreview]`, `DeveloperExceptionAccess.AllowsAsync`, and `ExceptionPageAccessor.IsExceptionPage(path)`.

## Rate Limiting, Toasts, And Browser Error Reports

- **Rate limiting**: Derive from `SingletonRateLimitRule`/`ScopedRateLimitRule` returning `null` or `RateLimitRuleResult`. Lower `Order` runs first. `ShortCircuitOnMatch` stops later rules. `[DisableRateLimiting]` bypasses pre-auth quota. `PolicyName` targets policies (`null` global, blank invalid). Defaults: 250/min post-auth, 2,500/min pre-auth IP (`DrnAppFeatures:DrnRateLimit`). Use stable user ID + scheme, immutable partition inputs, and keyed-hash rejection logs. State is process-local. Enforce cross-replica quotas externally.
- **HTMX toasts**: Call `HttpResponse.SendToast` (`DRN.Framework.Hosting.Extensions`) before response start to emit `showToast` and keep other `HX-Trigger` events.
- **Browser error reports**: Derive from `ClientErrorControllerBase` with a route prefix (`[Authorize]`, `[ApiController]`, virtual `POST Report`, defaults: 3,600B cap, 5 req/60s per user). Override `CapturePolicy` for metadata.

## TagHelpers And Static Assets

Activate in `_ViewImports.cshtml`:

```razor
@addTagHelper *, Microsoft.AspNetCore.Mvc.TagHelpers
@addTagHelper *, DRN.Framework.Hosting
```

- `authorized-only`/`anonymous-only` check `ScopeContext.Authenticated` (not MFA). `policy-only="PolicyName"` checks authorization with optional `policy-resource` and fails on invalid names. Visibility never replaces endpoint authorization.
- **Vite manifests and headers**: Publish `.vite/manifest.json` (`DrnHostingViteManifestPublishItemsEnabled`, default `true`) with 44-char Base64 SHA-256 uncompressed `hash` (`brotliOnly` needs `.br` only, others need originals, symlinks under web root rejected). Use `DrnStaticFileHeaderOptions` (`Set`, `Remove`, `Override`, `IfMissing`) for exact-path headers. `/robots.txt` defaults to `Cache-Control: no-cache`.

## Related Skills

- [DRN framework overview](../overview-drn-framework/SKILL.md)
- [DRN Roslyn](../drn-roslyn/SKILL.md)
- [EntityFramework](../drn-entityframework/SKILL.md)
- [Razor frontend](../frontend-razor/SKILL.md)
- [buildwww libraries](../drn-buildwww-libraries/SKILL.md)
