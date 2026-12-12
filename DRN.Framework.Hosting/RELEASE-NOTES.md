Not every version includes changes, features or bug fixes. This project can increment version to keep consistency with other DRN.Framework projects.

## Version 0.11.0

### Breaking Changes

*   **Target framework**: Requires .NET 11. The bundled accessor source generator targets .NET 10 for IDE host compatibility and requires Roslyn 5.12.
*   **Identity setup**. Replace direct `AddIdentityApiEndpoints<TUser>()` registration with `AddDrnIdentity<TUser>()` to retain DRN claim mapping and MFA on cookie renewal. Move renewal overrides to `ConfigureIdentityOptions` under `options.Renewal`.
*   **Email registration**. Send only `email` to `Register`. Update overrides to accept `RegisterEmailRequest`. After confirmation, use the emailed code with `Reset` to set the first password. The default controller rejects first confirmation when a password already exists. Before upgrading, clear untrusted credentials and revoke sessions for retained pending accounts.
*   **Login**. Email-capable stores now use email only. Resolve duplicate normalized emails and add a unique index before upgrading. Both DRN registration methods reject `RequireUniqueEmail = false`.
*   **Account management**. After each cookie sign-in, including MFA setup, call `GetAntiforgeryToken` on the management controller. Send the returned token and antiforgery cookie with `PostInfo` and `TwoFactorAuth`. Bearer clients can continue using their tokens. The default email change and factor removal operations require a shared, scoped `IStagedIdentityStore<TUser>` for atomic writes.
*   **Principal factories** must issue the configured Identity user ID claim for the supplied account. Sign in again after security-stamp rotation. Explicit refresh rejects stale or restricted credentials.
*   **Hardened `ForwardedHeaders` defaults**: Omitting `ForwardedHeaders:TrustPrivateNetworks` no longer trusts RFC 1918 private networks. Defaults are now `ForwardedHeaders = XForwardedFor | XForwardedProto | XForwardedPrefix` (`X-Forwarded-Host` is no longer processed by default), `ForwardLimit = 1`, loopback-only `KnownIPNetworks` (`127.0.0.0/8` and `::1/128`), and cleared `KnownProxies`. Deployments behind reverse proxies or Kubernetes ingress must explicitly configure `ForwardedHeaders:KnownIPNetworks` or `KnownProxies` (or opt into `TrustPrivateNetworks = true` only when every private-network peer is trusted), raise `ForwardLimit` for multi-hop proxies, and either preserve the `Host` header at the proxy or opt into `XForwardedHost` via `ForwardedHeaders:ForwardedHeaders` or `ConfigureForwardedHeadersOptions` alongside strict `AllowedHosts`.
*   **Program naming and typed accessors**: Every `DrnProgramBase<TProgram>` descendant must end with `Program` (`DRNHOSTING002`). Replaced assembly-scanned `EndpointCollectionBase<TProgram>` roots with generated `<ProgramStem>EndpointFor` and `<ProgramStem>PageFor` roots under `<ProgramNamespace>.Helpers` (`App*` for `Program`). Return the generated singleton from `ConfigureEndpointCollection`, move custom members into matching partial classes, replace static catalog properties with `IEndpointAccessor`, and replace `EndpointSource` with `new DrnEndpointSource(accessor.EndpointHelper.EndpointDataSource)`.
*   **Compression and Vite manifests**: Removed runtime response compression (`ConfigureResponseCompressionOptions`, `ConfigureCompressionProviders`, `ConfigureBrotliCompressionLevel`, `ConfigureGzipCompressionLevel`), startup asset pre-warming, and `IViteManifest.WarmReport`. Precompress static assets in the frontend build and emit each entry's uncompressed Base64 SHA-256 digest in `hash`. `brotliOnly` entries require only `.br` files while other entries require the original asset. Deploy manifests and assets without symbolic links below the web root.
*   **`IPageUtils` contract**: Added `RenderPageAsync<TModel>(string, Action<TModel>, HttpContext?)` to `IPageUtils`. Update custom `IPageUtils` implementations to implement this overload.
*   **`MfaRequirement` sealed record**: Changed `MfaRequirement` from a `public class` to `public sealed record MfaRequirement : IAuthorizationRequirement`. Custom authorization requirements can no longer derive from `MfaRequirement`. Implement `IAuthorizationRequirement` directly with a separate `IAuthorizationHandler` and compose it alongside `MfaRequirement` in the authorization policy.
*   **MFA evidence and recovery-code limits**: Stored profile claims no longer supply `amr`, `auth_time`, authentication methods, or configured MFA values in `DrnSignInManager`. Ask users without verified ceremony evidence to sign in again. `IdentityLoginControllerBase.Login` limits API recovery codes to 64 characters.
*   **MFA cookie configuration**: Hosts using `AddDrnIdentityMfaPolicies()` now fail startup if a later `PostConfigure` replaces the application cookie events required for fixed MFA expiry. Register host callbacks or a scoped `EventsType` with `ConfigureApplicationCookie`.
*   **MFA audit reason**: Standardized the MFA-required forbid audit reason in `MfaEnforcingAuthorizationMiddlewareResultHandler` from `"mfa_requirement"` to `"mfa_required"`.
*   **Authenticator enrollment**. Display `SharedKey` before enabling MFA. The API hides it after enrollment. Send `ResetRecoveryCodes` separately after signing in with MFA. Combining it with `Enable = true` returns HTTP 400 before enrollment.
*   **Factor removal**. Disabling or resetting a factor rotates the key and clears recovery codes. Cookie-authenticated requests revoke the matching local session even when explicit sign-outs are forwarded.
*   **Identity management and password APIs**: `IdentityManagementControllerBase` and `IdentityPasswordControllerBase` now use `[ApiController]` behavior. Add attribute routes to derived controllers. Invalid requests return validation Problem Details, and management endpoints return 401 or 403 for cookie authentication failures. The password controller grants anonymous access to `Forgot` and `Reset`, while other actions follow their own authorization policies. `IdentityPasswordControllerBase.Reset` limits reset codes to 8,192 characters and new passwords to 1,024 characters.
*   **Queued email**. `Register`, `ResendConfirmationEmail`, `Forgot` and email changes through `PostInfo` acknowledge requests before delivery. Registration hides duplicate identifiers even alongside other validation errors. Email-change retries after security-stamp rotation can proceed while the old request is pending. Delivery is limited per IP. A full queue at admission returns HTTP 503 before account changes. Standalone hosts without DRN Identity or fallback delivery must call `IdentityEmailDelivery.RegisterResendQueue(services)`.
*   **Developer exception responses**: Detailed pages and their JSON fallback require completed MFA and `SystemAdmin` or `TestPagesAccess=true`, honor stricter `DeveloperExceptionAccess.Policy` requirements, and send `Cache-Control: no-store`. `DeveloperView` paths no longer trigger diagnostics before authentication. Protect preview endpoints with `[DeveloperExceptionPreview]`, check links with `DeveloperExceptionAccess.AllowsAsync`, and replace `ExceptionPageAccessor.IsExceptionPage(path, isDevEnvironment)` with `IsExceptionPage(path)`.
*   **API failure responses**: API 4xx and 5xx failures return `application/problem+json` with `requestId` in every environment using SharedKernel JSON conventions. Configure `DrnApiErrorOptions.PathPrefixes` for unmatched API routes. `WriteProductionErrorResponseAsync` handles browser, non-API, and opted-out API exceptions.
*   **Scoped request logs**: Request logs retain query parameter names only unless the matched controller or action opts in with `[LogQueryParams("page", "sort")]`. Queries larger than the diagnostic field limit produce a capture-limit marker. Identity endpoints omit request bodies from scoped logs, while access-controlled detailed exception models can still include buffered form bodies and JSON bodies use the unsupported-body marker.
*   **Swagger and OpenAPI defaults**: Serves OpenAPI 3.2 by default (set `OpenApiVersion = OpenApiSpecVersion.OpenApi3_1` in `ConfigureSwaggerEndpointOptionsAction` if tooling requires 3.1). Without a named `AuthorizationPolicy`, Swagger UI uses the fallback authorization policy. Browser-tab titles default to the API name and version, and UI prefixes accept only nonempty ASCII letter, digit, hyphen, or underscore segments.

### New Features

*   **Identity registration**. `AddDrnIdentity<TUser>()` requires confirmed email, supplies default and fallback MFA policies and includes email delivery. Standalone hosts can name their confirmation route after `EmailEndpoint.EndpointName`. Configure `ConfigureIdentity`, `EmailConfirmation` and `Renewal` through standard options.
*   **Custom Identity hosts**. `AddDrnIdentityApiEndpoints<TUser>()` provides DRN sign-in, claim mapping, cookie renewal, audit events and the mail queue. Configure email delivery and authentication policies separately.
*   **External identity providers**. Use `IMfaChallengeHandler` for step-up challenges and `MfaClaimPreservation` to retain verified evidence during refresh. Apply `[NoReferrer]` to sensitive callbacks.
*   **Authentication audits**. Sign-in failures, lockouts, factor changes, recovery and revocation emit correlated events 7404 through 7408. Check `IdentityAuditCaptureUnavailable` for incomplete audit data. Audit failures no longer interrupt lockout, authorization or completed account changes.
*   **MFA sign-in**. Override `OnTwoFactorSignInVerifiedAsync` to update roles before issuing a credential. Set `IssuedClaimValue` to issue a mapped MFA claim with multiple accepted values.
*   **Confirmed email**. `AddConfirmedEmailAuthentication<TUser>()` checks cookies, bearer tokens and refresh tokens against the current account. Use `IConfirmedEmailTicketValidator<TUser>` for additional checks.
*   **Email delivery**. Configure `Smtp` or provide an `IEmailSender<TUser>`. The fallback sender requires encrypted SMTP and a non-local sender domain in Staging and Production. Use `ResendConfirmationEmailPageModel<TUser>` for a browser resend form.
*   **Startup checks**. Register `IDrnStartupCheck` to validate host dependencies at startup.
*   **Hosted accessor generation**: SDK Web hosts generate `<ProgramStem>PageFor` and `<ProgramStem>EndpointFor` roots (`DRNHOSTING001`, `DRNHOSTING002`) from local controllers and Razor `@page` files with route-template inference, `AccessorGroup`/`AccessorController`/`AccessorMember` customization, partial extensions, and `[NonAction]` exclusions.
*   **Source-Known controllers**: Added `SourceKnownReadOnlyController<TEntity, TResponse>`, `SourceKnownController<TEntity, TResponse, TCreateRequest>`, and `SourceKnownWriteOnlyController<TEntity, TResponse, TCreateRequest>`, exposing protected `Service` and `Repository` properties and virtual `CreateEntityAsync`. Pagination GET actions opt in to paging diagnostics.
*   **Static-file headers**: Added `DrnStaticFileHeaderOptions` for startup exact-path response header rules (`Set`, `Remove`, `Override`, `IfMissing`).
*   **Swagger options and schemas**: Added `DrnProgramSwaggerOptions.AuthorizationPolicy`, `AddSwaggerUI = false` to serve OpenAPI documents without UI, `DrnPageOptions.FaviconUrl`, pagination OpenAPI schemas, and representative 400 Problem Details metadata.
*   **Problem Details customization**: Added `DrnApiErrorOptions.HandleHtmxRequests` (default `false`), `ScopeContext.Problem` public defaults with `instance` defaulting to `PathBase + Path`, and `[DisableDrnProblemDetails]` to opt controllers or actions out of DRN error formatting and Swagger error metadata.
*   **HTMX toast notifications**: Added `HttpResponse.SendToast` and severity helpers to emit `showToast` events while preserving existing `HX-Trigger` events.
*   **Browser error reports**: Added `ClientErrorControllerBase` and `ClientErrorPayload` with authorization, model validation, origin-only HTTP(S) URL logging, overridable `CapturePolicy`, a configurable request body limit (default 3,600 bytes), and a shared per-user rate limit when DRN rate limiting is enabled (default 5 requests per minute).
*   **Browser pages**. Configure custom 400, 404 and 5xx pages with `ConfigurePages`. Set `EmailConfirmation.ResultPage` for a browser confirmation page. If rendering fails after successful confirmation, the browser receives a plain-text success message.
*   **Endpoint and application URLs**: Added `Url.Endpoint`, `LinkGenerator.GetUriByEndpoint`, `HttpRequest.ApplicationUrl` (for `/...`, `~/...`, and `~`), and `ApplicationUrlTagHelper` for `~/` URLs preserving deployment prefixes.

### Changed

*   **Static `/robots.txt` caching**: Static `/robots.txt` responses require cache revalidation by default.
*   **Confirmation links**: The default security policy applies `no-referrer` to confirmation responses and method-rejected queries. Detailed exception models for a matched confirmation route can include the user ID, confirmation code and new email address. When routing finds no match or rejects the HTTP method, scoped request logs keep only query names and detailed exception models omit the query.
*   **Diagnostic redaction and request logging**: HTTP and startup logs redact explicitly classified data within capture limits without runtime name inference, URL processing strips credentials and validates encoding, and `Request_IpAddress` records an empty string when unavailable.
*   **Swagger 64-bit integer schemas**: `long` and `long?` OpenAPI schemas accept both JSON numbers and decimal strings.
*   **Rate limit defaults and diagnostics**: Increased defaults to 250 tokens/minute post-auth and 2,500 tokens/minute pre-auth, and added rule action fields to rejection logs.

### Bug Fixes

*   **Endpoint accessors**: `Path(Guid, template)` honors the supplied placeholder, missing endpoint bindings throw `ValidationException` with discovery guidance, and multiple route selectors on one MVC action no longer fail catalog initialization.
*   **Swagger security**: Anonymous operations no longer advertise the default bearer authentication requirement.
*   **Developer exception pages**: Compilation errors expand the selected frame across multiple files and show the correct line numbers after a multiline error. Runtime exception messages display one line break per CRLF. Panel controls follow document focus order, support Enter and Space, and announce the active panel. Updated bundled JSONEditor to 10.4.3 and fixed dark-theme search highlighting, default-CSP style nonces, and read-only viewer controls.
*   **Exception details serialization**: Prevented exception-handling initialization failures after shared JSON options were already used for serialization.
*   **Started responses and redirects**: `HttpScopeMiddleware` logs and rethrows the original exception when `context.Response.HasStarted`, converts 302 redirects to 303 before headers lock, and logs the final status code.
*   **Request buffering**: `RequestBufferingState.ReadBodyAsync` reads buffered request bodies across short reads up to the configured limit.
*   **Page rendering**: `IPageUtils.RenderPageAsync` supports `_ViewStart`, layouts, and endpoint links for unmatched requests and awaits scoped disposal on success or failure.
*   **Tag helpers**: `NonceTagHelper` omits the `Nonce` attribute when the request nonce is empty.
*   **Deployment prefixes**: Swagger URLs, developer error-page assets, active navigation, login and MFA redirects, and Vite assets preserve deployment prefixes.
*   **Account email**. Registration, confirmation resends and password recovery use the stored recipient (CVE-2026-70175). Anonymous recovery gives the same response for unknown accounts and missing addresses.
*   **MFA sign-in**. Failed API challenges clear the pending sign-in. Global MFA ignores remembered clients and requires a usable second factor for enrolled accounts. Setup and challenge cookies keep their original expiry during renewal. Key initialization refreshes the verified setup cookie after stamp rotation. A failed Identity stamp check clears the local application session even with sign-out forwarding.
*   **MFA authorization**. Pending credentials can access only their enrollment or challenge policy even with optional MFA. Cookie renewal keeps authentication methods from a single identity. Custom cookie callbacks that invoke Identity's stamp validator reuse the check for the same context and principal. Register a custom `ISecurityStampValidator` before DRN Identity.
*   **Recovery codes**. Sign-in checks eligibility and lockout before redemption. Invalid codes count toward lockout. Blank codes return an authentication failure. External sign-in retains the provider that started the challenge.

## Version 0.10.0

### Breaking Changes

*   **Generation Time at Startup**: Hosts validate generation time before constructors and hooks, including read-only and temporary hosts. The default minimum is `2026-09-09T00:00:00Z`. Configure `SourceKnownIdSettings` before startup or first ID/epoch use; an explicit `DefaultEpoch` requires `MinimumUtc`. Keep the origin consistent across the dataset's services and restarts. See [startup configuration](README.md#lifecycle--execution-flow).
*   **Swagger UI Prefix**: Enabled Swagger UI requires a `RoutePrefix` that is nonempty after trimming slashes. Replace root mounts with a prefix such as `swagger` or `docs/swagger`; its subtree is reserved for Swagger CSP.
*   **Razor Visibility**: `authorized-only` now checks authentication rather than completed MFA. Both `authorized-only` and `anonymous-only` are presence-only markers, including when set to `"false"`; their boolean TagHelper properties were removed. Use bare attributes or omit them to disable filtering. Use `policy-only="PolicyName"` with optional `policy-resource` for policy-specific visibility. Endpoint authorization remains required.
*   **MFA Policies and Exemptions**: Call `AddDrnIdentityMfaPolicies()` after Identity registration when using `IdentityManagementControllerBase`. After enrollment, factor management requires completed MFA and returns HTTP 403 when denied. Exempt schemes must also be selected for authentication; programmatic authorization without an HTTP policy context no longer uses scheme exemptions.
*   **Security Stamp Hook**: `ConfigureSecurityStampValidatorOptions` now receives `(SecurityStampValidatorOptions, IAppSettings, AuthenticationClaimConfig)` instead of returning an action. Update overrides and forward arguments to base. Configure claim mappings through `ConfigureAuthenticationClaims()`; changing canonical subject types may require reauthentication.
*   **MFA Setup Response**: With MFA globally enforced, password-valid accounts without two-factor authentication receive HTTP 200 with a five-minute setup credential. Cookie requests receive an empty response and a non-persistent, non-refreshable setup cookie; bearer requests receive `AccessTokenResponse` with `ExpiresIn = 300` and an empty `RefreshToken`. Use this credential with `TwoFactorAuth`, enable two-factor authentication, discard it, and log in again with an authenticator or recovery code.

### Security

*   **Swagger CSP**: Added replaceable `CspFor.CspPolicySwagger` with same-origin scripts and inline styles, preserving document caching. Selection respects path segment boundaries under the validated UI prefix. Disabled Swagger uses the default policy; policies outside its subtree retain nonce-based styles.
*   **Authorization Audit Events**: `HostingLogEvents` in `DRN.Framework.Hosting.Logging` exposes challenge, forbid, and exemption events (7401–7403) for filtering and alerts. Factor, recovery, and revocation events are not included.
*   **Forwarded Headers**: Settings accept CIDR networks and proxy addresses; invalid formats throw `ConfigurationException`. Defaults trust RFC 1918 private networks and loopback with `ForwardLimit = 2`. `TrustPrivateNetworks = false` removes private-network defaults. A nonempty `KnownIPNetworks` replaces network defaults; `KnownProxies` adds to existing trust.

### New Features

*   **Authentication and Renewal Hooks**: `ConfigureAuthenticationClaims()` centralizes subject, name, email, role, and MFA mappings. Identity applications can use defaults; external providers need their own integration. Added `ConfigureIdentityRenewal` and `DrnSignInManager<TUser>` for sign-in and refresh integration; register the manager explicitly.
*   **Application Builder Hook**: Added a `CreateApplicationAsync` overload accepting a builder callback for host integrations.

## Version 0.9.8

Dependencies upgraded to dotnet 10.0.11

## Version 0.9.7

### Changed

*   **Response Compression MIME Registration**: Response compression middleware remains disabled over HTTPS for dynamic responses, while static files continue to opt in through `StaticFileOptions.HttpsCompression`. DRN's additional MIME registrations now contain only raw TTF/OTF font formats; CSS, JavaScript, SVG, and pre-compressed WOFF/WOFF2 formats are no longer added beyond ASP.NET Core defaults.
*   **Network Logging Dependency**: Upgraded `NLog.Targets.Network` from 6.0.4 to 6.1.4 in the published package dependency graph.

### Bug Fixes

*   **Asynchronous Hosting Resource Disposal**: Application shutdown and startup-exception reporting now asynchronously dispose the NLog provider and temporary service provider, allowing asynchronous cleanup to complete.
*   **Host-Aware Lifecycle Logging**: Successful application lifecycle logs now use the built host's configured logger, allowing test hosts and other consumers to suppress or redirect them. Failures before host construction continue to use the standalone bootstrap logger.

## Version 0.9.6

### Breaking Changes

*   **Environment Validation Requirement**: Application startup now fails fast with `ConfigurationException` if the `Environment` configuration key is missing, `NotDefined`, or set to an invalid value. Consumers must explicitly configure `Environment` (as `Development`, `Staging`, or `Production`) in `appsettings.json`, environment variables, mounted settings, or command-line arguments.

### Bug Fixes

*   **File Provider Preservation**: `AddDrnSettings` now preserves the outer builder's `IFileProvider` during environment resolution, ensuring custom or composite file providers are not discarded.
*   **Environment-Specific Configuration Discovery**: `AddDrnSettings` now discovers `Environment` without constructing full `AppSettings`, so `appsettings.{Environment}.json` can load even when required settings such as `NexusAppSettings` are supplied by the environment-specific file.

## Version 0.9.5

### Breaking Changes

*   **Host Filtering Configuration**: `AllowedHosts` must now be configured outside Development and cannot contain `*`. Development still falls back to `*` for local convenience, but Staging and Production fail closed when host filtering is missing or wildcarded.

### Changed

*   **Razor Development Workflow**: Removed the default `Microsoft.AspNetCore.Mvc.Razor.RuntimeCompilation` dependency and `AddRazorRuntimeCompilation()` registration. DRN now relies on Razor SDK build-time/publish-time compilation and IDE or `dotnet watch` Hot Reload for local `.cshtml` iteration, following .NET 10 guidance that Razor runtime compilation is obsolete.
    *   References: [Razor runtime compilation is obsolete](https://learn.microsoft.com/en-us/aspnet/core/breaking-changes/10/razor-runtime-compilation-obsolete), [.NET Hot Reload support for ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/test/hot-reload).
*   **Production Error Responses**: Production exception responses and `ProblemDetails` no longer include raw exception messages or stack details. Development keeps detailed diagnostics.

### Bug Fixes

*   **Vite Manifest Integrity and Validation**: Vite manifest parsing now resolves from the web root, validates that manifest files and referenced assets stay under the expected output folders, fails fast on missing manifest assets, and emits SHA-256 integrity hashes in standard Base64 for browser SRI compatibility.

### New Features

*   **Dual-Layer Rate Limiting**: Added pre-auth and post-auth rate limiting with lifetime-specific `ISingletonRateLimitRule` / `IScopedRateLimitRule` support, safe partition-based rule results, and extensibility for tenant/user/IP policies.
    *   `SingletonRateLimitRule` and `ScopedRateLimitRule` now provide automatic attribute-based DI registration for derived rules; direct interface implementations can still opt into explicit DI attributes.
    *   Pre-auth rate limiting honors ASP.NET Core `[DisableRateLimiting]` endpoint metadata and keeps `[EnableRateLimiting]` aligned with ASP.NET Core global-limiter semantics.
    *   Default post-auth partitioning now uses stable user id claims (`NameIdentifier`/`sub`) with auth scheme instead of mutable display names.
    *   Matching rules compose through .NET's native chained limiter so tenant + user + IP policies can be enforced together.
    *   Scoped rules are post-auth only, preserve global ordering with singleton rules, compose together, and same-order rules can opt into `ShortCircuitOnMatch` for allow/deny precedence.
    *   Rule-level `PolicyName` filters DRN rules by ASP.NET Core `[EnableRateLimiting("policy-name")]` endpoint metadata without replacing native named policies.
    *   Added app-specific `RateLimitFor` pattern (e.g., `Sample.Hosted.Helpers.RateLimitFor`) for claim-based scoped partitions composed from `Get.Claim.*` primitives backed by cached `IScopedUser` claims.
    *   Post-auth rate limiting now preserves named policies and rejection callbacks configured through `AddRateLimiter(options => ...)`, so `[EnableRateLimiting("policy-name")]` works alongside DRN's global rule chain.
    *   DRN rule rejection attribution now tracks the rule that actually failed, so native named-policy rejections do not trigger unrelated DRN rule `OnRejectedAsync` callbacks.
    *   Hot-path rule selection uses value-based rule results/matches and cached default-rule option factories to reduce avoidable per-request allocation pressure.
    *   Added `RateLimitRuleResult.DenyRequest(...)` and explicit `RateLimitRuleAction` values for immediate 429 denials, keeping allow, deny, quota, and short-circuit semantics separate and testable.
    *   Added `DRN.Framework.Hosting.RateLimiting` metrics for OpenTelemetry exports, including pre-auth lease metrics, DRN rule-level rejection counters, and an `action` tag for `limit` / `allow` / `deny` visibility.
    *   Pre-auth and post-auth rejection logging now use `DrnRateLimit.PartitionLogMode`, defaulting to deterministic keyed hashes for correlation without raw API-key, tenant-hint, service-id, user-id, or IP leakage. `PlainText` can be enabled explicitly for controlled development or dedicated audit sinks.
    *   Pre-auth and post-auth token bucket settings can now diverge via phase-specific `DrnAppFeatures` overrides; pre-auth defaults are intentionally coarser for B2B NAT/VPN/CDN egress addresses.
    *   Production docs clarify rate limit settings, endpoint metadata usage, reference links, dynamic tenant-plan guidance, and that built-in limiter state is process-local and should be paired with edge or Redis-backed distributed limiting for horizontally scaled enforcement.
*   **Vite Manifest Publish Support**: Added a transitive MSBuild target that includes `wwwroot/**/.vite/manifest.json` in Web SDK publish output so published applications preserve Vite manifest lookup, SRI generation, and static asset pre-warming. Set `DrnHostingViteManifestPublishItemsEnabled=false` to opt out.

## Version 0.9.4

Dependencies upgraded to dotnet 10.0.8

## Version 0.9.3

Dependencies upgraded to dotnet 10.0.7

## Version 0.9.2

Dependencies upgraded to dotnet 10.0.6

## Version 0.9.1

My family celebrates the enduring legacy of Mustafa Kemal Atatürk's enlightenment ideals and is proud to inherit his spiritual legacy: 'I am not leaving behind any definitive text, any dogma, any frozen, rigid rule as my spiritual legacy. My spiritual wealth is science and reason. Those who wish to embrace me after my death will become my spiritual heirs if they accept the guidance of reason and science on this fundamental axis.'

### New Features

*   **Composable Builder Configuration**: Extracted `ConfigureLoggingBuilder` and `ConfigureWebHostBuilder` as `protected virtual` methods from `ConfigureApplicationBuilder` for independent subclass customization.

## Version 0.9.0

My family celebrates the enduring legacy of Mustafa Kemal Atatürk's enlightenment ideals and stands behind his remarkable words: 'Peace at home, peace in the world.'

## Version 0.8.0

My family celebrates the enduring legacy of Mustafa Kemal Atatürk's enlightenment ideals, rooted in his timeless words that 'science is the truest guide in life.' In that spirit, and to honor the 14 March Scientists Day, this release is dedicated to the researchers working for the benefit of humanity, and to the rejection of my first academic paper :) ([JOSS #10176](https://github.com/openjournals/joss-reviews/issues/10176)).

### New Features

*   **ApplicationLifetime Shutdown Hook**: `DrnProgramBase` now registers `IHostApplicationLifetime.StopApplication` as `ApplicationLifetime.ShutdownAction` during application bootstrap. This enables `TimeStampManager`'s clock drift handler to trigger graceful application shutdown when critical drift is detected.

## Version 0.7.0

My family celebrates the enduring legacy of Mustafa Kemal Atatürk's enlightenment ideals and honors 8 March, International Women's Day, a cause inseparable from his vision of equality. This release is dedicated to freedom of speech, democracy, women's rights, and Prof. Dr. Ümit Özdağ, a defender of Mustafa Kemal Atatürk’s enlightenment ideals.

> [!WARNING]
> Since v0.6.0 (released 10 November 2024), substantial changes have occurred. This release notes file has been reset to reflect the current state of the project as of 08 March 2026. Previous history has been archived to maintain a clean source of truth based on the current codebase.

### New Features

*   **Security First Architecture**
    *   **Fail-Closed MFA**: `MfaEnforcingAuthorizationPolicyProvider` enforces Multi-Factor Authentication by default. Opt-out via `[AllowAnonymous]` or `[Authorize(Policy = AuthPolicy.MfaExempt)]`.
    *   **Strict CSP & Nonce**: Content Security Policy with automatic nonce generation for all scripts and styles.
    *   **Security & GDPR Headers**: Automatic injection of `HSTS`, `FrameOptions`, `ContentTypeOptions`, and `SameSite=Strict`/`HttpOnly` cookies.
    *   **MFA Hooks**: `ConfigureMFARedirection` and `ConfigureMFAExemption` for customizing authentication flow.
*   **DrnProgramBase Lifecycle Hooks**
    *   **Builder Phase**:
        *   `ConfigureSwaggerOptions`: Customize OpenAPI metadata.
        *   `ConfigureDefaultSecurityHeaders` / `ConfigureDefaultCsp`: Define security policies.
        *   `ConfigureMvcBuilder` / `ConfigureMvcOptions`: Customize MVC conventions and Razor Pages options.
        *   `ConfigureStaticFileOptions` / `ConfigureResponseCachingOptions`: Optimize asset delivery with server-side response caching (16MB max, case-insensitive) and automatic static asset caching.
        *   `ConfigureResponseCompressionOptions` / `ConfigureCompressionProviders`: Brotli and Gzip compression for static assets with built-in BREACH/CRIME protection.
        *   `ConfigureCookiePolicy`: Centralized security settings for cookies (HttpOnly, Secure, SameSite) with environment-aware defaults via `IsDevelopmentEnvironment`.
    *   **Pipeline Phase**:
        *   `ConfigureApplicationPipelineStart`: HSTS, Forwarded Headers.
        *   `ConfigureApplicationPreScopeStart`: Static files, caching, and compression.
        *   `ConfigureApplicationPreAuthentication` / `PostAuthentication`: Localization, MFA logic.
        *   `MapApplicationEndpoints`: Route mapping.
    *   **DrnProgramActions**: "Hook Method" pattern for intercepting startup (`ApplicationBuilderCreatedAsync`, `ApplicationBuiltAsync`, `ApplicationValidatedAsync`) without modifying Program.cs.
*   **Type-Safe Routing**
    *   **EndpointCollectionBase**: Strongly-typed API accessors (e.g., `Get.Endpoint.User.Login.Path()`).
    *   **PageCollectionBase**: Type-safe Razor Page navigation (e.g., `Get.Page.User.Profile`).
    *   **Validation**: `ValidateEndpoints` ensures all typed routes match actual mapped endpoints at startup.
*   **Frontend Integration & TagHelpers**
    *   **Asset Management**: `ViteScriptTagHelper` and `ViteLinkTagHelper` for resolving manifest-based assets with integrity checks.
    *   **Security**: `NonceTagHelper` (auto-injects CSP nonce) and `CsrfTokenTagHelper` (auto-injects token for HTMX).
    *   **Conditional Rendering**: `AuthorizedOnlyTagHelper` (MFA-aware) and `AnonymousOnlyTagHelper`.
    *   **Navigation**: `PageAnchorAspPageTagHelper` and `PageAnchorHrefTagHelper` automatically mark active links.
    *   **Modern Defaults**: `ScriptDefaultsTagHelper` applies `defer` for external scripts and `type="module"` for inline scripts by default, with explicit opt-out support.
*   **Advanced Middleware & HTTP Standards**
    *   **Standardized Redirects**: Automatically converts 302 (Found) to 303 (See Other) for modern HTTP/1.1 POST response compliance.
    *   **Security-First Headers**: Default `Cache-Control: no-store` and strictly configured HSTS/CSP/Nonce headers.
    *   **Malicious Request Detection**: Automatically aborts requests to protected developer URIs or suspicious paths.
    *   **Flurl Resilience**: Integrated mapping of `FlurlHttpException` to standard gateway status codes.
*   **Developer Diagnostics**
    *   **Startup Exception Reports**: Generates detailed `StartupExceptionReport.html` if the application fails during initialization (Development only).
    *   **Enhanced Error Pages**: Custom `RuntimeExceptionPage` and `CompilationExceptionPage` with stack trace analysis and model capture.
    *   **Diagnostic Events**: Built-in integration with `DiagnosticSource` for unhandled exception tracking.
*   **Identity & GDPR Consent**
    *   **Consent Integration**: Automatic extraction and propagation of `ConsentCookie` model via `ScopedUserMiddleware`.
    *   **Identity Helpers**: `IdentityApiHelper` for standardized validation problem reporting.
*   **Static Asset Pre-Warming**
    *   **`StaticAssetWarmService`**: `[HostedService]` that populates `ResponseCaching` with Brotli and Gzip compressed Vite manifest assets at startup — zero compression latency for end users.
    *   **Compression**: `SmallestSize` (maximum) for both Brotli (Level 11) and Gzip by default, overrideable via `ConfigureBrotliCompressionLevel()` / `ConfigureGzipCompressionLevel()`.
*   **Infrastructure & Development**
    *   **`IAppStartupStatus`**: Singleton gate for background services to await full host startup before executing.
    *   **`IServerSettings`**: Resolves bound Kestrel addresses with wildcard-to-localhost normalization for internal self-requests.
    *   **Local Provisioning**: `LaunchExternalDependenciesAsync` auto-starts PostgreSQL Testcontainers in Debug mode; RabbitMQ is available through the explicit testing helper.
    *   **Validation**: `ValidateEndpoints` and `ValidateServicesAddedByAttributesAsync` ensure system integrity at startup.
    *   **Identity Integration**: `IdentityControllerBase` and `ScopedUserMiddleware` for deep identity context propagation.

---

Documented with the assistance of [DiSC OS](https://github.com/duranserkan/DRN-Project/blob/develop/.agent/rules/DiSCOS.md)

---
**Semper Progressivus: Always Progressive**
