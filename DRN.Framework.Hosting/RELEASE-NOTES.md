Not every version includes changes, features or bug fixes. This project can increment version to keep consistency with other DRN.Framework projects.

## Version 0.11.0

### Breaking Changes

- Requires .NET 11. The accessor generator requires a .NET 10 or newer compiler host with Roslyn 5.12.
- **Cookie consent.** The default grant now matches Sample's single Base64Url-encoded JSON object exactly. Use `AnalyticsConsent` and `MarketingConsent` in that order and casing. Ask users with double-encoded grants for consent again. Partial choices apply to individual categories. Invalid JSON and unknown or duplicate fields convey no preferences.
- **Configuration failures.** Catch `ConfigurationException` for missing endpoint bindings, missing or ambiguous MVC metadata, unresolved OpenAPI document routes, blank rate-limit policy names and invalid Identity setup. This includes incompatible cookie settings, MFA routes, stores, token providers and antiforgery configuration. These failures map to HTTP 500. URL generation failures caused by supplied route values still throw `InvalidOperationException`.
- **Reverse proxies.** DRN trusts one loopback hop and processes only forwarded client IP, protocol and prefix by default. Set `ForwardedHeaders:KnownIPNetworks` or `KnownProxies` and adjust `ForwardLimit` for your proxy chain. Preserve `Host` or enable `XForwardedHost` with strict `AllowedHosts`.
- **Razor assets.** Slash-prefixed URLs on `link`, `script`, `img`, `audio`, `video`, `source` and `track` now include the deployment prefix by default. Set `drn-asset="false"` for origin-root assets. Use `~/` to disambiguate an asset directory that matches the deployment prefix.
- **Identity setup.** Replace `AddIdentityApiEndpoints<TUser>()` with `AddDrnIdentity<TUser>()` for DRN claims and MFA renewal. Full registration requires Identity schema v3 or later and confirmed email. Move renewal and stamp overrides to `ConfigureIdentityOptions` under `options.Renewal`.
- **Custom Identity hosts.** With `AddDrnIdentityApiEndpoints<TUser>()`, replace `RequireConfirmedEmail` and `EnableMfaPolicies` with `AddConfirmedEmailAuthentication<TUser>()` and `AddDrnIdentityMfaPolicies()`, respectively. Pass `maxSessionLifetime` (see **Application cookies** below) and the former `IdentityApiScheme` value, or omit it for the `DefaultIdentityApiScheme` behavior.
- **Login.** `Login` uses email exclusively when the store supports it. Before upgrading, correct stored addresses that fail `IdentityApiHelper.IsValidEmail`, including confirmed accounts. Invalid addresses block login, recovery and confirmation. Both DRN registrations require `RequireUniqueEmail = true`. Resolve duplicate normalized emails and add a unique index.
- **Sign-in failures.** Handle `UnavailableSignInResult` from `DrnSignInManager`. Password check outages produce the same HTTP 401 or invalid login page as rejected credentials. A failed lockout write no longer triggers a second password hash. After password verification, unavailable verification or authenticator provisioning returns HTTP 503. Retry later with fresh proof.
- **Sign-out overrides.** Forced revocation now invokes parameterless `DrnSignInManager.SignOutAsync()`. Call `await base.SignOutAsync()` exactly once in overrides. Skip remote logout and redirects when `IsForcedSignOut` is true. Remove duplicate revocation audits and recursive calls to forced sign-out helpers.
- **Registration.** Send only `email` to `Register`. Use `RegisterEmailRequest` in overrides. After confirmation, follow the password setup link or pass the emailed code to `Reset`. First confirmation rejects existing passwords. [Clear untrusted credentials and revoke pending sessions](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Hosting/README.md#upgrading-pending-registrations) before reactivation.
- **Production startup.** Configure explicit persistent, encrypted Data Protection keys (implicit local-profile, Windows Registry, and DPAPI fallbacks are rejected outside Development unless `DrnIdentityOptions.ValidateDataProtection` is supplied) and a scoped `IUserStore<TUser>` supporting atomic writes and serialized attempts. Startup checks that requests share one store instance internally and use distinct instances across scopes. See [production storage](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Hosting/README.md#production-storage).
- **Confirmation links.** GET `ConfirmEmail` displays a form. POST to its `ApplyConfirmation` action URL with the antiforgery cookie, even when a signed-in browser opened the link from external mail. The routes share a path by default. First confirmation sends the password setup code without a second charge against the mail IP quota. Move confirmation overrides to `ApplyConfirmation` or `ConfirmAccountEmailAsync`. The default confirmation and password reset tokens expire after one hour.
- **Queued mail.** Registration, resends, password codes and email changes acknowledge requests before delivery. After 1,024 distinct IPs in a minute, additional IPs share five requests until the window resets. Matching messages have a one-minute cooldown after delivery. Registration reserves capacity before account creation. A full or closed queue returns HTTP 503 at admission. Hosts without DRN Identity or fallback delivery must call `IdentityEmailDelivery.RegisterResendQueue(services)`.
- **Credential checks.** Send `oldPassword` when changing email or password via `PostInfo`. Login passwords are limited to 1,024 characters. DRN limits Identity POST requests to 20 per IP per minute by default (`DrnAppFeatures:DrnRateLimit:IdentityPermitLimit`). Locked accounts and stale security stamps invalidate authentication on the next request with `AddDrnIdentity`.
- **Identity APIs.** Add attribute routes to management and password controllers. Invalid input returns validation Problem Details. Cookie authorization failures return 401 or 403. Only `Forgot` and `Reset` grant anonymous access on the password controller. Reset codes allow 8,192 characters, new passwords 1,024 and login recovery codes 64.
- **Account changes.** After each cookie sign-in, including MFA setup, call `GetAntiforgeryToken`. Send its header token and cookie with `PostInfo` and `TwoFactorAuth`. Authenticated bearer clients are exempt. Default email changes and factor removal require a shared, scoped `IStagedIdentityStore<TUser>`. Custom atomic removal overrides still require fresh proof for enrolled accounts.
- **Authenticator codes.** Use a different code for each enrollment, login and factor change. Send a fresh `TwoFactorCode` to disable an enrolled factor, reset its key or regenerate recovery codes. Saved recovery codes grant sign-in only. Plan for lost authenticators before upgrading. Failed attempts share Identity lockout. Keep lockout enabled and upgrade stores to `IIdentityAttemptStore<TUser>`. Start sign-in and factor changes outside an active store attempt. [Drain older instances before cutover](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Hosting/README.md#fresh-authenticator-proof).
- **Authenticator setup.** Display `SharedKey` before enabling MFA. The API hides it afterward. Setup-key resets renew matching application cookies (including setup cookies and optional MFA sessions) after the key commits and reject invalid cookie resets with `InvalidToken` before writing. `TwoFactorAuth` returns 503 when provisioning or verification is unavailable. Retry later using the existing setup session. `DrnSignInManager` preserves browser challenge cookies on commit failure. Database failures during recovery-code issuance fail enrollment. Request `ResetRecoveryCodes` separately after MFA sign-in. Combining it with `Enable = true` returns 400. Rejected replacements preserve existing recovery codes. Disabling or resetting a factor rotates the key, clears recovery codes and revokes the matching local cookie session.
- **Session renewal.** Principal factories must issue the configured user ID for the account. Stored profile claims no longer prove MFA or authentication time. Sign in again after stamp rotation or when verified evidence is missing. Explicit refresh rejects stale or restricted credentials.
- **Application cookies.** `Identity.Application` sessions default to a 24-hour cap through sign-in callbacks and renewal. Call `AddDrnIdentityMfaPolicies(maxSessionLifetime, ...)` after `AddDrnIdentity` to set a cap from one second through 365 days. Identity cookies require HTTPS outside Development and use `__Host-` on root deployments when secure, scoped to `/`, without a domain, and not already prefixed. Configure transport on the scheme. Incompatible per-request overrides now throw. Users must sign in again if the cookie name changes or their cookie lacks a session start. See [application cookie defaults](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Hosting/README.md#application-cookie-defaults). DRN hosts discover marked login and logout pages and the access-denied page. Startup checks page mappings only for paths left to discovery. MVC TempData preserves denied request references by default.
- **Restricted MFA.** Setup and challenge helpers require local `Identity.Application` cookie sign-in. Select the application scheme and disable sign-in forwarding before calling them. Challenge redirects replace configured `ReturnUrl` and `RememberMe` values with submitted, validated values. `RedirectToMfaChallengeAsync` checks return URLs without resolving `IUrlHelperFactory`, so missing or nonlocal challenge destinations raise `ConfigurationException` before sign-in.
- **Logging.** DRN shuts down its isolated NLog factories on disposal by default. Keep `ShutdownOnDispose` enabled when supplying custom provider options for these factories. Callers retain ownership of existing `NLogLoggerProvider` instances during discovery and startup failure.
- **Cookie callbacks.** Use `ConfigureApplicationCookie` for callbacks or a scoped `EventsType`. Replacing required MFA events in `PostConfigure` fails startup. Confirmed-email checks reject `ForwardAuthenticate`, `ForwardDefault` and `ForwardDefaultSelector` on `Identity.Application`.
- **Authorization.** `MfaRequirement` is sealed. Implement `IAuthorizationRequirement` separately and combine requirements in the policy. Update audit filters from `mfa_requirement` to `mfa_required`.
- **Typed accessors.** End every `DrnProgramBase<TProgram>` subclass name with `Program` (`DRNHOSTING002`). Replace `EndpointCollectionBase<TProgram>` with [generated endpoint and page roots](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Hosting/README.md#automatic-hosted-accessors). Return the singleton from `ConfigureEndpointCollection`, move custom members to partial classes and use `IEndpointAccessor` for catalog access.
- **Static assets.** Runtime compression, compression hooks, startup prewarming and `IViteManifest.WarmReport` are gone. Precompress at build time. Set each Vite entry's `hash` to the Base64 SHA-256 digest of the original bytes. Deploy the original or, for `brotliOnly`, the `.br` file. Keep manifest and asset paths free of symbolic links. Manifest loading rejects duplicate JSON properties, duplicate normalized source keys, conflicting output metadata and ambiguous URL paths.
- **MFA navigation.** Replace `ConfigureMFARedirection()` with `options.MfaRedirection.Enabled = true` in `ConfigurePages`. Set `MfaSetupUrl` or `MfaLoginUrl` for any destination without a unique static route to an [Identity MFA Razor Page](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Hosting/README.md#identity-mfa-razor-pages). `LoginUrl` and `LogoutUrl` default to the `Identity.Application` cookie paths. `AppPages` defaults to the generated page collection. Override it for custom routes and include a path besides login and logout. Custom pipelines use `UseMiddleware<MfaRedirectionMiddleware>()` and resolve `IOptions<DrnPageOptions>` in place of `MfaRedirectionOptions`.
- **Browser pages.** `ConfigurePages` receives provisional MVC defaults for error pages and, with confirmation services, the confirmation result. Call base `ValidateEndpoints` to check each host's mapped pages. Resolve multiple matches by assigning a page name or `null` to disable that page.
- **Page collections.** `PageCollectionBase<T>.All` now returns `IReadOnlySet<string>`. Replace mutations with an assignment to `DrnPageOptions.AppPages`. Select exact browser paths for Areas and aliases. Inferred MFA destinations with competing literal GET endpoints require an explicit choice.
- **Page rendering.** Custom `IPageUtils` implementations must add `RenderPageAsync<TModel>(string, Action<TModel>, HttpContext?)`.
- **Developer diagnostics.** Detailed exception pages and their JSON fallback require Development, completed MFA and either `SystemAdmin` or `TestPagesAccess=true`. Stricter `DeveloperExceptionAccess.Policy` rules apply. Protect previews with `[DeveloperExceptionPreview]`, check links with `DeveloperExceptionAccess.AllowsAsync` and drop the environment argument from `ExceptionPageAccessor.IsExceptionPage(path)`.
- **API errors.** API failures now use `application/problem+json` with `requestId` in every environment. Set `DrnApiErrorOptions.PathPrefixes` for unmatched routes. Override `WriteProductionErrorResponseAsync` for browser and opted-out exceptions.
- **Request logs.** Scoped logs omit request bodies and record query names only by default. Use `[LogQueryParams("page", "sort")]` to include selected values. Diagnostic buffering excludes all form bodies, including non-Identity forms, regardless of buffering settings. Detailed exception pages omit all form bodies and suppress queries on Identity and other sensitive endpoints.
- **Swagger.** OpenAPI defaults to 3.2. Select `OpenApiSpecVersion.OpenApi3_1` in `ConfigureSwaggerEndpointOptionsAction` for older tools. The UI uses the fallback policy unless you set `AuthorizationPolicy`. Prefix segments allow only ASCII letters, digits, hyphens and underscores.

### New Features

- **File uploads.** Use [`FileUploadAttribute`](README.md#file-upload-validation) on an `IFormFile` to check length and extension and show errors on the file field. Empty files, excessive size and disallowed extensions can each use a separate localized message.
- **Authenticator recovery.** Set `DrnIdentityOptions.AuthenticatorRecoveryRole` for [audited replacement](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Hosting/README.md#administrator-assisted-recovery). Approval needs stored roles and a fresh administrator code. Users redeem the emailed code and prove the new factor during password sign-in. Lockout ends the challenge and sets `AuthenticatorRecoveryResult.LockedOut`. Retry `Unavailable` only with a returned `Ticket`. DRN audits canceled delivery without mail content. Enable `NotifyFactorChanges` for ordinary changes. Either feature requires non-generic `IEmailSender` at startup with both Identity registrations.
- **Application preferences.** [`ScopeContext.Cookies`](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Hosting/README.md#cookies-and-consent) reads incoming preferences and writes or deletes them by purpose. Session defaults need no registration. Use `ConfigureCookies` for host settings or a separate `AppCookie` with an explicit context. Nonessential writes check consent automatically. Choose unique HTTP token purposes, avoid framework names and keep registered spelling consistent.
- **Endpoint CSP.** Keep the default nonce policy or [customize it](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Hosting/README.md#route-specific-security-headers) with `ConfigureCspPolicies`. Select a policy with `ScopeContext.Csp.Use("Reports")` or `CspFor.Use(HttpContext, "Reports")`. Both offer `UseSelf` and `UseInline` for pages that can run without script nonces. Selection after the response starts throws `InvalidOperationException`. Unknown names and DRN's replacement HTML errors use the default. The Swagger UI subtree retains precedence.
- **Identity.** `AddDrnIdentity<TUser>()` includes default and fallback MFA policies and email delivery. For [custom policies](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Hosting/README.md#custom-identity-registration), use `AddDrnIdentityApiEndpoints<TUser>()`. Extend confirmed-email checks for cookies, bearer tokens and refresh tokens with `IConfirmedEmailTicketValidator<TUser>`. Use `ClaimValueTicketValidator<TUser>` for checks based on one claim value to avoid duplicate lookups when a cookie principal is rebuilt with equivalent credentials. `CookieUserTicketValidator<TUser>` lets stores check that claim in a fresh account query during ordinary cookie requests, sliding renewal and security stamp renewal.
- **Cookie diagnostics.** DRN skips the account when capturing `CookieUserCheck<TUser>` properties and retains `IsCurrent`.
- **Email.** Configure `Smtp` or supply `IEmailSender<TUser>`. The fallback requires encrypted SMTP and a non-local sender domain in Staging and Production. Under `DrnPageOptions.Confirmation`, set `FormPage` to send confirmation links to a `ConfirmEmailPageModel<TUser>` Razor form. Set `ResetPasswordPage` to send a protected, time-limited `ticket` link for password setup and recovery. Leave it unset for code emails. Configure the result page and local success or failure redirects there too. Override `ResendConfirmationEmailPageModel<TUser>.IncludeAccountSetup` to resend setup instructions to confirmed accounts without passwords. The subject and resend settings belong to `DrnIdentityOptions.EmailConfirmation`.
- **Email forms.** Map a GET route that allows link generation for each configured `FormPage` and `ResetPasswordPage`. Startup rejects pages without one. Use `IsAddressChange` on the confirmation form to choose recovery instructions when no result page or redirect applies. Use `[EmailLinkAntiforgery]` on reset forms where the emailed ticket alone selects the account. The form accepts a valid anonymous preview token and its cookie when the Strict sign-in cookie returns on POST. Use `EmailQueueUnavailable()` to show retry guidance on HTTP 503.
- **MFA.** Use `IMfaChallengeHandler` for step-up challenges, `MfaClaimPreservation` for refresh and `[NoReferrer]` on sensitive callbacks. Override `OnTwoFactorSignInVerifiedAsync` to update roles before sign-in. Pass `issuedClaimValue` for multi-value claim mappings. Use `IdentityMfaPolicy.CreatePartialMfaCookieProperties` and `DrnSignInManagerExtensions.SignInForMfaSetupAsync`/`SignInForMfaChallengeAsync` for five-minute restricted MFA cookies, `DrnSignInManagerExtensions.SignOutForRevocationAsync` (or `DrnSignInManager<TUser>.SignOutAsync` revocation overloads) for single-event forced sign-out audits and `IdentityApiHelper.PerformMissingAccountCheck<TUser>` for timing-consistent skipped-hash login failures.
- **MFA pages.** Derive from `LoginPageModel<TUser>`, `EnableAuthenticatorPageModel<TUser>` and `LoginWith2FaPageModel<TUser>`, and use `IdentityPageModelExtensions` (`AddIdentityErrors`, `PageWithIdentityErrors`, `RedirectToMfaSetupAsync`, `RedirectToMfaChallengeAsync`) for form errors and restricted MFA redirects. In `DrnProgramBase` hosts, `LoginPageName`, `LogoutPageName`, `MfaSetupPageName` and `MfaChallengePageName` default to discovered Identity pages and can be overridden explicitly. The enrollment issuer defaults to the host application name without DRN settings. Check `CanGenerateCodes` before offering replacement. Enrollment can complete without issuing codes. Forced sign-out clears the local cookie even when logout is forwarded.
- **Audits.** Events 7404 through 7409 cover sign-in failures, lockouts, factor changes, recovery, revocation and completed two-factor sign-ins. Transactional sign-in reports lockouts after commit. Failed recovery writes, corrupt replay state and clock rollback during sign-in emit a single 7404 event with reason `verification_unavailable` without charging a guess. Check `IdentityAuditCaptureUnavailable` for incomplete data.
- **Startup.** Register `IDrnStartupCheck` to validate host dependencies. In Development, use `app.GetApplicationStartupReport()` or inject `ApplicationStartupReportProvider` to inspect stage timings, checks, middleware order, validated selectors and typed accessors. Dependency groups show declared frameworks, .NET packages and projects, and locked npm dependencies including optional packages. Compare requested versions, override targets and locked versions for overridden npm packages. Authorized HTML previews can opt in through `RuntimeExceptionPage.Startup` and show a warning if a diagnostic write fails. See the [application startup report](https://github.com/duranserkan/DRN-Project/blob/master/DRN.Framework.Hosting/README.md#application-startup-report).
- **Endpoints.** Web SDK hosts generate typed accessors for controllers and Razor Pages. Customize them with `AccessorGroup`, `AccessorController` and `AccessorMember`. Generate prefix-aware URLs with `Url.Endpoint`, `LinkGenerator.GetUriByEndpoint`, `HttpRequest.ApplicationUrl` or `ApplicationUrlTagHelper`.
- **Source-Known controllers.** Use `SourceKnownController` for reads and writes or limit access with `SourceKnownReadOnlyController` or `SourceKnownWriteOnlyController`. Require a named policy on every exposed action.
- **Problem Details.** Set public defaults with `ScopeContext.Problem`. Enable HTMX errors with `DrnApiErrorOptions.HandleHtmxRequests`. Apply `[DisableDrnProblemDetails]` to opt out of formatting and Swagger error metadata.
- **Browser errors.** Configure 400, 404, 429 and 5xx pages with `ConfigurePages` (`BadRequestPageModel`, `NotFoundPageModel`, `TooManyRequestsPageModel` and `ServerErrorPageModel`). Use `AccessDeniedPageModel` and `PreserveAccessDeniedRequestId()` for 403 redirects. `ClientErrorControllerBase` accepts authenticated reports and logs URL origins only. Defaults are 3,600 bytes and five reports per user per minute with rate limiting enabled.
- **HTMX.** `HttpResponse.SendToast` emits `showToast` while preserving other `HX-Trigger` events.
- **Swagger.** Set `AddSwaggerUI = false` to serve documents alone. Customize the tab icon with `DrnPageOptions.FaviconUrl`. Schemas describe pagination and 400 Problem Details.
- **Asset paths.** The configured favicon accepts `/images/icon.svg` or `~/images/icon.svg`. Vite script and link helpers and `ViteManifest.GetManifestItem` accept `buildwww/` and `node_modules/` entries with an optional `/` or `~/` prefix.
- **Static files.** Use `DrnStaticFileHeaderOptions` to set or remove headers by exact path.

### Changed

- DRN Identity application cookies default to `SameSite=Strict`. Set `Cookie.SameSite` to `Lax` in `ConfigureApplicationCookie` to allow external links to open authenticated pages after completed sign-in. Changes apply on issuance or renewal. Register `OnSigningIn` after `AddDrnIdentity` to keep individual tickets Strict through renewal. Restricted MFA tickets, custom handlers or managers and unrelated server cookies retain the default Strict minimum.
- Render the `Continue` link when `LoginPageModel<TUser>.RequiresSameSiteEntry` is true. Cross-site visits and requests without `Sec-Fetch-Site` now check for a returning Strict session before the login form receives an antiforgery token.
- Authenticator enrollment requires an antiforgery-protected POST to the `Start` handler to display the setup key. Opening the page no longer provisions a key.
- Developer exception pages let you expand exception details and compilation source even when JavaScript is unavailable.
- Static `/robots.txt` requires cache revalidation by default.
- Confirmation responses and method-rejected queries use `no-referrer`. Detailed diagnostics omit queries for unmatched routes and rejected methods.
- HTTP and startup logs redact classified values within capture limits. URL capture strips credentials. A missing `Request_IpAddress` is now an empty string.
- Identity and MFA scopes retain the first verified `IdentityAuditUserId`, including on rejected resets for known accounts. Conflicting claims no longer identify a request or sign-out account.
- Queued email warnings carry the request's `OriginCorrelationId` when available. Email-change warnings preserve the verified account ID as `ChangeUserId` unless it is blank or contains `@`. Custom stores should use opaque, nonsecret IDs because phone-like values remain visible.
- `IdentityMailSuppressionReason` records caller limits, missing tenants and recipient cooldowns. Registration cooldowns emit no separate audit event. Email-change audits distinguish suppression (`email_change_suppressed`, including `CanSendEmailChangeAsync` denials) from queue failures (`email_change_dispatch_failed`).
- Swagger tab titles default to the API name and version. Schemas for `long` and `long?` accept numbers and decimal strings.
- Default rate limits are 2,500 tokens per minute before authentication and 250 afterward. Rejection logs include rule actions. Diagnostic capture skips the native partition to protect raw keys.

### Bug Fixes

- Vite script and link helpers replace stale `integrity` attributes with the digest of the resolved asset.
- Hosts with deferred validation can serve Brotli assets after a failed first manifest load is repaired.
- Sliding expiration callbacks preserve the original session deadline and per-ticket Strict restriction. The DRN application cookie handler discards pending renewal when validation fails.
- Razor preserves explicit script types. Developer exception pages now load request logs as JSON without a JavaScript syntax error.
- Failed startup validation releases the built application, its services and independent web-root provider. Failed host construction releases original and replacement root providers and isolated NLog targets.
- When first confirmation overlaps password recovery, a failed lookup or diagnostic cleanup can no longer discard the pending setup check while time remains. A later confirmation needs fresh capacity after cancellation. Setup delivery warnings use the confirmation request's correlation ID.
- Bearer-only hosts can redeem recovery codes without registering auxiliary cookies. Stock sign-in managers on the login page audit password failures and lockouts and clear remembered clients under mandatory MFA.
- Application names containing non-ASCII letters now produce valid Identity, antiforgery, consent and culture cookie names. Existing valid names stay unchanged.
- Local MFA destinations such as `~/verify?step=2` match their request paths without redirecting back to themselves. Login and logout exclusions use the same matching rules. Inferred Razor and cookie routes preserve spaces, literal percent signs and non-ASCII characters through redirects and `ReturnUrl` handling.
- MFA navigation preserves known API responses, unmatched routes, started challenges and authenticated access under MFA-exempt policies. Pending sessions remain restricted.
- Registration, resends and recovery use the stored address ([CVE-2026-70175](https://github.com/dotnet/aspnetcore/security/advisories/GHSA-x3vp-85cm-q97r)). Responses conceal duplicate identifiers, unknown accounts and missing addresses. A pending recovery request no longer drops the first password code when confirmation completes during lookup. Email changes can be retried after stamp rotation.
- With optional MFA, bearer clients can retrieve the authenticator key and enable MFA with one token. Creating a missing key at password login invalidates earlier sessions. Sign in again after enrollment.
- Global MFA ignores remembered clients and requires a usable second factor for enrolled accounts. Failed API challenges clear pending sign-in. Pending credentials work only for enrollment or challenge, even with optional MFA.
- Rejected authenticator changes roll back earlier writes in the same attempt. Enrollment rolls back if a failed recovery-code request may have saved an undisclosed batch. Unavailable authenticator verification no longer counts toward account lockout.
- After direct authenticator verification rejects an account with lockout disabled, `UserManager` can re-enable lockout on the same user in the same EF scope.
- Setup and challenge cookies retain their restriction and original expiry through stamp validation. Authenticator setup rejects account or issuer mismatches before key rotation. Failed stamp checks clear local sessions even with sign-out forwarding.
- `TwoFactorAuth` completes verified enrollment even when the recovery code count is unavailable. It preserves existing codes and reports `RecoveryCodesLeft = 0` for that response.
- By default, stamp renewal clears cookies with conflicting pending MFA states. Renewal preserves restrictions across casing differences in the authentication method claim type and keeps the MFA marker and `auth_time` together on the same identity and issuer.
- `DrnSignInManager` keeps the built-in `ScopedUser` aligned with `HttpContext.User` after sign-in, refresh and sign-out.
- `IdentityPasswordRecovery.ResetAsync` now propagates store and provider format errors. Malformed reset codes still return an invalid-token result.
- Recovery checks eligibility and lockout before redemption. Invalid codes count toward lockout. Blank codes fail authentication. External sign-in preserves the original provider.
- Audit failures no longer interrupt authorization, lockout or completed account changes.
- If the confirmation result page fails to render, successful confirmations return plain text with HTTP 200. Razor forms also return plain text with HTTP 401 for rejected links. Malformed requests keep their original HTTP 400 result.
- `Path(Guid, template)` honors custom placeholders. Actions can have multiple route selectors.
- Swagger omits bearer requirements for anonymous actions. Swagger, developer assets, navigation, sign-in redirects and Vite URLs preserve deployment prefixes.
- Developer pages show correct source lines and line breaks, support keyboard navigation and fix JSON viewer controls, highlighting and CSP nonces. Prior JSON serialization no longer breaks exception handling.
- Started responses preserve the original exception. Access-denied redirects preserve the request reference with custom `HttpContext.Items` dictionaries and skip TempData writes once headers have been sent. Scoped logs report the final status, including 302 redirects converted to 303. Buffered bodies survive short reads.
- Razor rendering honors `_ViewStart`, layouts and endpoint links on unmatched requests. `NonceTagHelper` omits empty nonces.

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
