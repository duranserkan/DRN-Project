# Sample Application

This guide covers local startup, developer tools, error handling, notifications, and frontend builds for the [DRN-Project](../README.md) reference application.

## Contents

- [Run locally](#run-locally)
- [Crawler policy and reverse proxies](#crawler-policy-and-reverse-proxies)
- [Swagger and test pages](#swagger-and-test-pages)
- [Pagination APIs](#pagination-apis)
- [Error pages and API failures](#error-pages-and-api-failures)
- [Error handling conventions](#error-handling-conventions)
- [HTMX errors](#htmx-errors)
- [Browser error reporting](#browser-error-reporting)
- [Browser storage](#browser-storage)
- [Notification history](#notification-history)
- [UI patterns](#ui-patterns)
- [Frontend assets](#frontend-assets)
- [Frontend tests](#frontend-tests)

## Run locally

The QA controllers live directly in `Controllers/QA/`. Their application services live in `Sample.Application/Services/QA/`. Both folders can contain feature subfolders when their namespaces follow the same structure.

The QA database context lives in `Sample.Infra/Databases/QA/`. Its flat `Configurations/`, `Repositories/` and `Migrations/` directories hold the EF mappings, repository implementations and migration files. See the [QA database layout](../Sample.Infra/Databases/QA).

Razor page folders represent navigation. Identity views and their page models remain together under `Pages/User` and `Pages/System` and may use identity domain entities. Business-subdomain ownership is enforced for SourceKnown controllers and application/domain/persistence roles, not arbitrary presentation namespaces. Controller accessor declarations preserve existing public endpoint groups.

Visitors can open `/Privacy`, `/Terms`, `/Security`, `/Contact` and `/Faq` from the footer before choosing cookie preferences. Documentation and License open on GitHub.

### Identity and the v0.11 upgrade

With Docker running, launch Sample or Nexus in Debug using the **Kestrel** profile. It selects Development and starts PostgreSQL and Mailpit automatically. For a Debug launch without a profile, set `ASPNETCORE_ENVIRONMENT=Development` for that process.

If Sample reports a missing connection for `SampleIdentityContext` in Development, check the build configuration. Release builds omit the [automatic launcher](SampleProgramActions.cs) that configures PostgreSQL and Mailpit, even when `LaunchExternalDependencies` is enabled. Rebuild in Debug or, for a Release run, supply the [database connections](../docker-compose.yml) and configure SMTP or register another Identity email sender.

The base configuration defaults to Production. Outside Development set `AllowedHosts`, a private `DrnAppFeatures:SeedKey` and SMTP credentials. See [production storage](../DRN.Framework.Hosting/README.md#production-storage). Changing the Data Protection application name invalidates existing cookies and outstanding links.

Sample uses [Hosting's application cookie defaults](../DRN.Framework.Hosting/README.md#application-cookie-defaults). The login and logout page markers and `AccessDeniedPageModel` supply `/User/Login`, `/User/Logout` and `/AccessDenied`.

Sample sets `SameSite=Strict` in [`SampleProgram.ConfigureIdentityOptions`](SampleProgram.cs). When an external link opens the login page or the request lacks `Sec-Fetch-Site`, select **Continue** to check for an existing session. Signed-in visitors can return to the requested local page without entering credentials again. Otherwise the [login page](Pages/User/Login.cshtml) shows the form with a fresh antiforgery token.

To allow external entry on the first request for completed sign-ins, change `SameSiteMode.Strict` to `SameSiteMode.Lax` in that method and rebuild. MFA setup and challenge cookies stay Strict. Only code controls this policy.

Deploy the same policy to every replica. Changes take effect when the browser receives a new or renewed ticket. An existing `Lax` cookie can still accompany an external link after a switch to `Strict` until replacement or expiry.

During enrollment select **Show setup code** to request the QR code, then verify it with your authenticator.

Sample defaults to 1,000 KiB per multipart form section. Server and proxy request limits still apply.

Profile pictures accept JPEG (`.jpg`, `.jpeg`) and still PNG (`.png`) files. The page allows two multipart sections for the picture and antiforgery token. Each section and the entire request body must fit within 110 KiB. Use a server that enforces the request body limit, such as Kestrel. The 100 KiB file limit applies separately to the upload and the re-encoded image.

The [image processor](../DRN.Framework.Utils/README.md#jpeg-and-png-uploads) limits each side to 2,048 pixels and decoded RGBA data to 16 MiB. It rejects animated PNGs and PNGs with compressed metadata. The service saves the re-encoded image in the original format, preserving PNG transparency. [File upload validation](../DRN.Framework.Hosting/README.md#file-upload-validation) and image errors appear beside the file input. Processing and storage validation failures appear at the form level.

Only the owner can retrieve the picture from the server. Browsers may reuse a private copy for 30 days before revalidation. A successful upload updates the picture URL in the current session. Other sessions may continue to show the previous picture until their claims refresh or the cached copy expires.

`ProfilePicture:MaxConcurrentUploads` defaults to two picture POSTs across all accounts per host instance. Extra requests receive HTTP 429 without queuing. The server aborts uploads if reading the form takes longer than 10 seconds, releasing the permit. The deadline excludes image processing. Choose a positive limit that leaves room for native codec buffers, orientation and other host traffic. Keep `DrnAppFeatures:DrnRateLimit:Disabled` false to retain this protection. Scale the total budget across replicas.

Every account needs a confirmed email to sign in, including in Development. Select **Register** in the navigation bar, enter your email and select **Send confirmation email**. In local Development, open **Confirm your email address for Sample** in the [Sample Mailpit inbox](http://127.0.0.1:6825). Registration, setup, resends and email changes link to `/User/ConfirmEmail`. Opening the link previews the request. Select **Confirm email address** to apply it.

After first confirmation, open **Set or reset your password** and select **Set a new password**. The private link opens `/User/ResetPassword` for the correct account. Enter your new password twice and select **Save password**. Opening the link does not change your password. Saving it invalidates the link. Sign in with the new password and complete the usual MFA challenge or enrollment.

API clients send only `email` to `Register`. Sample also uses the browser links for accounts registered through the API.

If a setup email is missing, select **Resend confirmation email** on the login page. Unconfirmed accounts receive a confirmation link. Confirmed accounts without a password receive a password setup link. If you already set a password, have an expired link or received an older code-only email, select **Forgot password?** to request a new password link. Only confirmed addresses receive password links. The forms acknowledge requests before account lookup or delivery. If the queue is full, the form returns HTTP 503 and you can retry later.

For first-administrator setup, set `Identity:InitialSystemAdminEmail` to an address you control. Only the [Debug launcher](SampleProgramActions.cs) in Development supplies a default, `admin@sample.com`, when it starts Mailpit and the setting is absent. Without that local inbox, setup stays disabled until you configure an address. Compose uses `Identity__InitialSystemAdminEmail` from `.env`, which defaults to blank. Sample trims the setting at startup. An explicit blank disables bootstrap even with Mailpit. An invalid nonblank address prevents startup.

1. Open `/System/Setup` and submit the configured address. Valid submissions receive the same acknowledgement while the queue has capacity. A full queue returns HTTP 503 for any address. While setup is open, public registration reserves this address for the mailbox owner and account management skips change-email delivery to it.
2. For a new or unconfirmed account, follow the confirmation link, then select **Set a new password** in the second email. Confirmation clears credentials established on that account before mailbox proof. A previously confirmed operator can continue using their existing password and factors, or use the emailed reset link.
3. Enroll an authenticator if needed, then sign in with MFA. The first successful MFA sign-in grants `SystemAdmin` and includes the role in that ticket. Setup stays closed after role or account deletion, or a change to the configured address.

Registration, setup, resends and password links share a [mail queue](../DRN.Framework.Hosting/README.md#queued-email). The first 1,024 client IPs each receive five requests per minute. Additional IPs share five requests for the rest of that minute. The first password link after mailbox confirmation does not consume another request. Matching messages coalesce while pending and for one minute after delivery.

Sample allows 30 seconds for graceful shutdown, matching the default timeout for one email delivery. Docker Compose allows 40 seconds before forcing the container to stop. The entire queue shares the host's shutdown window, so pending mail can still be lost.

When upgrading from v0.10.0, take old Sample instances out of service and apply the Sample identity migration `20261205190000_RecordInitialAdminSetup` before enabling bootstrap. It records completion if the `SystemAdmin` role exists, including an empty role. If the role itself was deleted before migration, leave the email setting blank to keep automatic promotion disabled. The old setup password form has been replaced by the mailbox flow above.

If the earlier setup granted `SystemAdmin` to an unconfirmed account, have its owner confirm the stored address and use the emailed reset link. The account keeps its existing role. Credentials and sessions established before that confirmation are invalidated. Previously confirmed accounts keep their existing sign-in path.

Phone confirmation is optional by default. Set `Identity:RequireConfirmedPhoneNumber` to `true` only if your deployment can verify users' phone numbers. When enabled, sign-in requires a confirmed number. Profile editing hides the phone field and rejects changes or removal because either would clear confirmation. You can still update Slim UI.

When phone confirmation is optional, clear the phone field and save to remove a number. Changing or removing a number clears its confirmation and signs you out. Sign in again to see any Slim UI change saved at the same time.

Omitting the phone field leaves the saved number unchanged. Profile edits require the Slim UI preference. An unchecked box turns it off. Changing only Slim UI keeps you signed in. Profile pictures are private to their owners. At the MFA challenge, select **Use a recovery code** to sign in with a saved single-use code.

Before upgrading from v0.10.0, drain older instances and resolve duplicate normalized emails. Sample and Nexus both require unique email addresses. Protected stores reject plaintext authenticator keys and recovery codes. Arrange verified re-enrollment for affected accounts before cutover, including administrators. See [MFA key rotation](../DRN.Framework.Utils/README.md#mfa-secret-protection-iidentitymfasecretprotector).

After each cookie sign-in, including MFA setup, send a same-origin GET to the management controller's `GetAntiforgeryToken` action. Keep the antiforgery cookie and send the returned `requestToken` in the `RequestVerificationToken` header on `PostInfo` and `TwoFactorAuth`. Bearer clients can use their Identity access token.

Wait for the authenticator to display a new code after enrollment or sign-in. Each code works once. To replace recovery codes in Sample, open the account menu, select **Replace recovery codes** and enter an unused code from the enrolled app. Both Sample and Nexus APIs require that proof in `TwoFactorCode` to disable MFA, reset the key or replace codes. Renewing a session or signing in with a saved recovery code cannot authorize these changes alone. Failed guesses share the account lockout limit, including attempts during setup. See [verification and deployment requirements](../DRN.Framework.Hosting/README.md#fresh-authenticator-proof).

**Lost authenticator.** Each saved recovery code allows one sign-in. Resetting the password leaves MFA in place. Ask a different `SystemAdmin` to verify your identity independently. Keep a second administrator available because nobody can approve their own recovery.

1. The administrator opens **Approve authenticator replacement** in the account menu (`/System/RecoverAuthenticator`), enters your confirmed email and supplies a fresh code from their own authenticator.
2. Log in with your password. At **Two-factor verification**, open **Replace your authenticator** and enter the single-use code sent to your mailbox. Never share it. Scan the new QR code and enter six digits from your new app, optionally separated by one space or hyphen.
3. Wait for the next code, log in again and choose **Replace recovery codes**. Successful replacement ends existing sessions and invalidates the old key and saved codes.

Finish within ten minutes of approval and five minutes of starting the challenge. Five failed attempts exhaust the approval. Your old authenticator works until replacement succeeds. The QR code and setup key appear only once.

- If saving fails with the form open, retry with a code from your new app.
- If the result is uncertain, log in again. Ask for a new email code if needed.
- Returning to sign-in after failure clears **Remember me**.
- Lockout ends the challenge. Wait for it to expire before requesting approval.

Sample sends email notices for authenticator changes and recovery-code replacement. See [delivery and audit requirements](../DRN.Framework.Hosting/README.md#administrator-assisted-recovery).

Sample stores Data Protection keys in PostgreSQL. Set `DataProtection:CertificateThumbprint` to an RSA certificate in the service user's `CurrentUser\My` store to encrypt new keys independently of the application seed. Keep historical certificates and the original application seed available for existing data and backups. `DataProtection:ApplicationName` defaults to `DRN.Sample.Identity`. Use a distinct name for each isolated environment.

The browser carries the protected Identity ticket. Cookie authentication needs no server-side session store or load balancer affinity. Within one deployment, share the Identity database, Data Protection key ring, application name, decryption material and application seed across replicas. Keep their clocks synchronized.

Each request that authenticates a valid application cookie checks the database, even on public pages. Sample normally reads the account and checks credential generation in one query. Renewal and custom validators can require additional queries. Static files served before authentication skip this check.

Keep `NexusAppSettings:AppId` consistent and assign a distinct `NexusAppSettings:AppInstanceId` (0 through 63) to each concurrent ID generator. Hosting's [rate limits](../DRN.Framework.Hosting/README.md#rate-limiting) apply per instance. Enforce any deployment-wide quotas at the gateway or with a distributed limiter.

Sample relies directly on Hosting's hardened `ForwardedHeaders` defaults (one forwarded hop from loopback, excluding `X-Forwarded-Host`, with `TrustPrivateNetworks = false`). Configure `ForwardedHeaders:KnownProxies` or `KnownIPNetworks` for an immediate proxy at another address. The gateway must preserve Host and supply the client address, scheme and path prefix. Restrict access to its backend listener to that gateway.

In Staging and Production, configure `Smtp:Host`, `Smtp:Port` and a sender such as `Smtp:FromAddress=noreply@example.org`. For implicit TLS, set `Smtp:Security=SslOnConnect` and port 465. The default `StartTls` mode is for a relay that requires an upgrade, usually on port 587. The Debug/Development launcher configures Mailpit and supplies `noreply@localhost` when the sender is blank. See the [Hosting email settings](../DRN.Framework.Hosting/README.md).

If a registration link is invalid or expired, choose **Resend confirmation email** and enter the address you registered with. For pre-existing unconfirmed accounts that already have a password, signing in with the correct password also requests a link for the stored address. Both paths share the resend queue and caller limit. If the queue is full, login returns HTTP 503 and you can retry later. If the stored address is missing or invalid, the login page reports that it could not send a confirmation email.

QA aggregates use `Entity` names under `Sample.Domain.QA.<AggregateName>`, with repository interfaces beside them. The QA `UserEntity` is separate from the authentication `SampleUser` in `Sample.Domain.SampleIdentity.Users`. Identity persistence uses `Sample.Infra.Databases.SampleIdentity`, and key-ring storage uses `Sample.Infra.Databases.DrnDataProtection`. Historical migration models retain their original type-name strings. `DrnDataProtectionContext` and its ASP.NET-owned `DataProtectionKeys` property carry narrow DRNOWNERSHIP003 and DRNPERSISTENCE008 exceptions because `IDataProtectionKeyContext` persists infrastructure key-ring state without Domain aggregates.

[Helpers/_Get.cs](Helpers/_Get.cs) lists all Sample helper groups. Use `Get.Page` and `Get.Endpoint` for the generated collections and `Get.PackageVersions` for the cached versions displayed on the home page.

Keep [Hosting's default nonce policy](../DRN.Framework.Hosting/README.md#route-specific-security-headers) on pages using the shared layout. `ScopeContext.Csp.UseSelf()` blocks the inline script that sets `DRN.App` options, including the CSRF token. `Get.Csp` exposes the built-in names. Swagger's policy is reserved for its UI subtree.

Sample's PageFor and EndpointFor declarations are generated automatically from `SampleProgram` under `Sample.Hosted.Helpers`. `Helpers/AccessorDeclarations.cs` contains compatibility overrides only. Controllers use the `Get.Route` templates in [Helpers/RouteFor.cs](Helpers/RouteFor.cs), for example `[Route(Get.Route.QA)]`. The templates preserve MVC's `[controller]` token. The generator infers legacy route metadata from those declarations. Authored partials retain compatibility page destinations. `SampleProgram.ConfigureEndpointCollection` supplies `Get.Endpoint` for startup binding. Add ordinary local controllers or Razor pages without adding handwritten accessor leaves. Use `Url.Endpoint` to generate request-aware URLs. See [automatic hosted accessors](../DRN.Framework.Hosting/README.md#automatic-hosted-accessors) for exclusions, diagnostics and output ownership.

Page, endpoint and asset helpers use slash-prefixed paths without a deployment prefix. Pass page identities to `asp-page`. Assets stay outside `Get.Page.All` and the MFA redirect list.

`SampleProgram` sets `DrnPageOptions.FaviconUrl` from `Get.Page.Asset.FaviconUrl` (`/images/100.jpeg`). The configured favicon works directly in `<link rel="icon" href="@Get.Page.Asset.FaviconUrl"/>`. The shared layout reads the option so it also honors overrides and `null`. Razor and Swagger UI accept both `/images/icon.svg` and `~/images/icon.svg`.

The [Razor asset helper](../DRN.Framework.Hosting/README.md#razor-taghelpers) automatically applies the deployment prefix to `<img src="/images/100.jpeg" alt=""/>` and other local assets. Use `drn-asset="false"` for origin-root files. To resolve an application path in C#, use `Request.ApplicationUrl(path)` in an `@page` file or `Context.Request.ApplicationUrl(path)` in a shared view.

Use `Get.Claim`, `Get.Role` and `Get.RateLimit` during a request. Each lookup reads the current user. Missing or malformed account and tenant IDs yield `null` for the corresponding ID and rate-limit partition. Use `Get.ViewDataKeys` and `Get.TempDataKeys` for Razor keys. Each call to `Get.LayoutOptions.Full` or `Get.LayoutOptions.Centered` creates fresh page options.

Browser errors go to `POST /Api/Diagnostics/ClientError/Report`. Use `GET /Api/Diagnostics/WeatherForecast` for a local smoke check. The Nexus forecast and upstream status endpoints require the `TestPagesAccess` policy.

Install the [.NET SDK required by the repository](../docs/quick-start.md#prerequisites) and keep Docker running. From the repository root:

```bash
dotnet run --project Sample.Hosted -c Debug
```

The sample runs at [http://localhost:5998](http://localhost:5998). Its Debug/Development launcher provisions PostgreSQL and a reusable Mailpit inbox. Open [the Sample inbox](http://127.0.0.1:6825) to inspect local messages. SMTP listens on port 6025. See the [Docker and Docker Compose guide](../Docker/README.md).

For framework setup and solution-wide build and test commands, see the [project quick start](../docs/quick-start.md).

## Crawler policy and reverse proxies

[wwwroot/robots.txt](wwwroot/robots.txt) is served anonymously as a static file. It allows only `/User/Login$`. The `$` excludes longer paths and query-string variants. Robots rules guide crawlers, not authorization.

Hosting defaults the response to `Cache-Control: no-cache` so caches must revalidate the policy before reuse. Customize headers through [typed startup rules](../DRN.Framework.Hosting/README.md#static-asset-compression). Other static assets retain their existing cache lifetime.

For a public prefix such as `/app`, deploy the file with `Allow: /app/User/Login$`. Static files do not adapt to forwarded headers. Proxy the public origin's `/robots.txt` directly to the Sample service's `/robots.txt`, without a redirect or `/app` backend prefix. Return `200 OK` with `text/plain`.

[Robots rules apply to the entire origin](https://www.rfc-editor.org/rfc/rfc9309.html#section-2.3). When apps share a hostname, the gateway owns this single policy. This example blocks crawling of every other app too.

## Swagger and test pages

Use `Get.Policy.SwaggerAccess`, `Get.Policy.TestPagesAccess`, `Get.Policy.DeveloperException`, and `Get.Policy.QaApi` wherever Sample code needs a policy name. Use `UserClaims` when issuing or reading a claim.

Developer tools require completed MFA in every environment. In Development, signed-in users can access `/swagger` and `/Test/Htmx`. In Staging and Production, `SystemAdmin` grants access to both. Other users need a `SwaggerAccess` claim set to `true` for Swagger or a `TestPagesAccess` claim set to `true` for HTMX test pages. Navigation uses the same policies as the endpoints.

The HTML preview at `/Test/DeveloperView` and the JSON model at `/Api/Sample/Exception/GetErrorPageModel` require Development, completed MFA, and either `SystemAdmin` or `TestPagesAccess=true`. Both send `Cache-Control: no-store`. The `[DeveloperExceptionPreview]` attribute preserves those checks when a host replaces the named policy. The navbar checks preview access using the current request and the policy's authentication schemes.

Open **Startup**, the last tab after **App Configuration**, to inspect the [application startup report](../DRN.Framework.Hosting/README.md#application-startup-report). **Stack Frames** opens by default. Expand the sections for timings and completed checks, middleware order, validated routes and typed accessors. Restart the host to refresh the snapshot. Missing sections are marked unavailable. The JSON model and ordinary error pages omit the report.

Under **.NET dependencies**, compare declared frameworks, packages and projects. **Frontend dependencies** separates direct packages and development tools from their transitive dependencies. The [dependency groups](../DRN.Framework.Hosting/README.md#dependency-groups) show versions from [package-lock.json](package-lock.json), including optional packages. If frontend data is unavailable, check that [package.json](package.json) and the lockfile are present in the content root and agree on the pinned dependencies.

For **Overridden** packages, compare **Requested**, **Override target** and **Resolved**. Requests are collected across parents. **Conditional override** marks a rule that may apply to only some installations. A startup log warning means at least one diagnostic write failed while the snapshot was being published.

`SampleDrnExceptionFilter` is an opt-in demonstration, registered explicitly by its integration test. It is not registered in the normal application, so its empty post-creation callback does not force diagnostic model collection for ordinary errors.

The HTMX test page has separate **Trigger server exception** and **Trigger browser exception** buttons. The server test sends a CSRF-protected HTMX POST and throws an unhandled exception, producing a toast and a history entry with a request reference. The browser test throws an uncaught JavaScript error, producing a generic error toast and one history entry with a client error reference. Open notification history to inspect each result. See [Browser error reporting](#browser-error-reporting) for reporting limits.

## Pagination APIs

Tag and Category use the shared SourceKnown controller contracts and Swagger guidance. Both require an Identity bearer token and completed MFA. Cookie-only authentication is not accepted. Razor Pages and htmx retain their CSRF protection.

Pagination responses contain `items` and `info`. The outer `info.firstId` and `info.lastId` identify the returned page. `info.request.pageCursor` describes the preceding page. Counts and page totals use `-1` when unspecified. Set `updateTotalCount=true` to refresh totals.

| Endpoint | Request and continuation |
|---|---|
| `GET /Api/QA/{Tag or Category}` | Flattened `PaginationRequest` query fields. Defaults to page 1 and size 10. The server fixes the ceiling at 100 and discards supplied `TotalCount` and `MarkAsHasNextOnRefresh`. |
| `GET /Api/QA/{Tag or Category}/Paginate` | Initial page using flat `PaginationOptions`: `pageSize`, `maxSize`, `updateTotalCount`, and `direction`. The server ceiling remains 100. |
| `POST /Api/QA/{Tag or Category}/Paginate` | Send a `PaginationRequest` as JSON for first-page, continuation or refresh requests. |

Use the returned `Info.RequestNextPage()`, `RequestPreviousPage()`, `RequestPage(page)` or `RequestRefresh()` to construct a continuation request. Send that request as JSON to `POST Paginate`, or flatten it into query fields for the collection GET. Jumps are limited to ten pages from the supplied cursor. Counts are recomputed only when requested, and refresh derives next-page availability from fetched data.

For non-.NET callers, set `pageNumber` to the desired page, `pageCursor.pageNumber` to the previous `info.request.pageNumber`, and both cursor IDs to the previous outer `info.firstId` and `info.lastId`. Preserve the page size and sort direction. Pagination failures use the API Problem Details contract below.

Endpoints return explicit Contract responses (`CategoryResponse` and `TagResponse`). Strict write requests apply `[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]`, returning HTTP 400 for unexpected JSON properties. Creation returns HTTP 201 with the response model and no `Location` header. Retrieve created items using `GET /Api/QA/{Tag or Category}/{response.id}`. `TagController` rejects `TagType.System` (`0`) and undefined numeric `TagType` values with HTTP 400. Repository validation rejects malformed Source-Known IDs and wrong entity types with HTTP 400. Valid missing IDs return HTTP 404. `TagController` exposes `DELETE`. `CategoryController` disables `DELETE`, and both controllers disable `Lookup`, `Any`, and `Count`.

## Error pages and API failures

The sample provides anonymous, non-cacheable `/BadRequest` (400), `/AccessDenied` (403), `/NotFound` (404), and `/SomethingWentWrong` (500) pages. Viewers without diagnostic access receive redacted HTML server errors with the original 5xx status and a request reference, including in Development. HTML bad-request and not-found responses preserve 400 and 404. API failures for all 4xx and 5xx statuses use [Problem Details JSON](../DRN.Framework.Hosting/README.md#api-failure-responses) with a `requestId` in every environment. The sample uses `Get.Route.ApiPrefix` (`/Api`) to identify unmatched API requests under the same prefix as its controllers.

Each error page displays recovery guidance and a request reference for support. Cookie-authentication redirects to `/AccessDenied` preserve the denied request's reference for the next visit. Direct visits use the page request's reference. Browser authentication redirects to login for 401 responses.

For configuration and page requirements, see [Hosting custom error pages](../DRN.Framework.Hosting/README.md#custom-error-pages).

The anonymous `/User/Lockout` page uses the same error layout, with the configured lockout duration and links back to sign in or home. The duration is the full configured period, not an account-specific countdown.

## Error handling conventions

Choose the response in the handler:

| Request and failure | Result convention | User experience |
|---|---|---|
| Eligible API failure | Existing Problem Details, typed problem, DRN exception, or empty error status | `application/problem+json` with the original HTTP status |
| HTMX operation failure | Explicit Problem Details or eligible empty error status; set safe defaults through `ScopeContext.Problem` when needed | Existing contextual presenter and one notification |
| HTMX field validation using JSON | Explicit `ObjectResult` containing `ValidationProblemDetails`, with status 400 or 422 | Exact field association, retained input, contextual summary |
| HTMX field validation using HTML | Application-owned partial following the [HTML validation contract](#htmx-errors) | Validation fragment replaces the target |
| Ordinary Razor form validation | Add ModelState errors and return `Page()` | Existing HTML fields and validation messages |
| Full Razor navigation failure | Existing empty status or exception handling | Configured HTML error page or Development diagnostics |

Leave `Type` unset for routine errors. Hosting infers the standard type from the exception's status. Set a safe public title or detail only when useful:

```csharp
ScopeContext.Problem.Title = "Category not found";
ScopeContext.Problem.NotFound($"Category: {id}");
```

This throws `NotFoundException` and returns HTTP 404 with the standard type and the public title above. The diagnostic message stays private. Use explicit stable types only for conditions clients must distinguish beyond HTTP status. See [Hosting mappings and overrides](../DRN.Framework.Hosting/README.md#api-failure-responses).

Category lookup uses repository validation and standard Problem Details, returning HTTP 404 for a valid missing category and HTTP 400 for an invalid ID. The request reference remains available.

Field errors use the exact posted control name, including casing, property prefixes, and collection indices. Use `string.Empty` for form-level errors. Preserve existing API validation keys, including Identity error codes.

For an ordinary form handler:

```csharp
ModelState.AddModelError($"{nameof(Input)}.{nameof(Input.ProfilePicture)}", "Choose a valid JPEG or PNG image.");
return Page();
```

For a handler explicitly choosing the HTMX JSON validation contract, after adding safe ModelState errors:

```csharp
return new ObjectResult(new ValidationProblemDetails(ModelState)
{
    Status = StatusCodes.Status422UnprocessableEntity
});
```

Returning `Page()` with invalid ModelState remains HTML. Selecting JSON validation is an explicit handler choice.

## HTMX errors

The sample enables [HTMX Problem Details](../DRN.Framework.Hosting/README.md#htmx-partial-requests). Failures preserve the current page and input and record one notification. Validation errors show a summary in the originating form or a `data-problem-region`, falling back to the page summary. Other failures show a brief toast with public guidance instead of a page banner. Generic HTTP titles such as "Bad Request" become plain-language messages. Request references remain available in history. A successful request clears its matching validation error. Dismissing history does not clear form validation. Network failures and timeouts show recovery guidance without automatically retrying a mutation.

Set `data-notification-operation="Save profile"` on a form or component for a history label. Set `data-notification-persist="false"` to keep its Problem Details and HTMX toast messages in memory only.

HTMX failure notifications are limited to requests triggered by trusted user events. Polling and load-triggered failures stay out of notification history. For a programmatically started request that belongs to a user action, set `data-notification-user-action="true"` on its element or containing component. Set it to `false` to suppress failure feedback even for trusted events. Connection failures and timeouts use a client error reference. Backend Problem Details retain their `requestId`. Both references can be searched and copied from notification details.

HTMX HTTP failures and server-sent toast headers use the existing Problem Details and notification paths. They do not submit another client-error report. HTMX connection failures and timeouts remain client-side failures and may submit a report under the [browser reporting limits](#browser-error-reporting).

Fetch callers can use `DRN.Problem.fromResponse(response)` followed by `DRN.Problem.show(problem, context)`. Parsing leaves the original response body available. Context accepts `{ element, target, operation, persist, focus }`. Only `application/problem+json` is parsed, and the HTTP status takes precedence. Malformed, non-problem, or oversized responses use generic text. Limits are 65,536 response characters, 500 characters per display message, and 100 validation messages. Public messages render as text. See the [browser API declarations](buildwww/types/drnProblem.types.ts) for all methods.

The Fetch reader consumes a clone incrementally and stops when the character limit or a 262,144-byte guard is exceeded, without trusting `Content-Length`. Cancelling the clone does not wait for the caller to consume the original. XHR parsing applies the character limit to its already-buffered response text.

For an application-owned HTML validation fragment, return status `422`, `Content-Type: text/html`, and `X-DRN-Validation: true`. Only that combination permits a validation error swap. Other HTML errors and Problem Details JSON leave the target intact.

## Browser error reporting

Expanded error details show the message, source, line and column, and page URL before the stack. Labels are bold. Values remain plain text, with stack indentation and line breaks preserved. The reporter reads the original stack once for both notification details and the server report. Local details use the first 500 UTF-16 code units of the message, keeping surrogate pairs intact. Action errors use `Action failed` when that prefix is blank. The display omits a duplicate stack heading based on the displayed message. The original stack remains unchanged for server reporting, subject to existing capture limits. If no browser frame lines are recognized, the stack section shows `Stack frames unavailable` while preserving other supplied stack text and source location. The reporter never generates a replacement stack. Existing saved details retain their original text order.

Browser URL sanitization uses `redacted` for matching path segments, query values, and named fragment values in page URLs and URL-valued sources. The server records only the HTTP(S) origin for those fields. Source labels such as `user-action`, messages, and stack traces use bounded text capture.

Browser diagnostic arrays retain at most the first 256 positions and append a limit marker when truncated. Sparse holes become null and getters are not invoked.

For caught browser errors that prevent a user action, call the explicit action reporter:

```javascript
try {
    await saveProfile();
} catch (error) {
    DRN.ErrorHandler.reportActionError(error, {
        operation: 'Save profile',
        message: 'Could not save your profile. Check the current state before trying again.'
    });
}
```

The reporter creates one notification and a brief toast. Its `clientErrorId` is shared with any backend report and retained in the backend scoped log. This is a correlation reference, not a distributed trace ID. Provide only safe public text in `message` and `operation`. Select Show details to reveal client-side diagnostic messages, sources, line and column, page URLs, and stacks as selectable text. Select Hide details to collapse them again. Searchable `clientErrorDetails` apply URL redaction to page URLs and URL-valued sources before display or persistence. Details are limited to 4,000 characters. They follow the notification's account isolation, persistence, and retention limits. Reports sent to the server continue to use diagnostic capture with redaction. Action diagnostics show the message from an `Error` or the text of a thrown primitive, including `0` and `false`. Empty or whitespace-only messages appear as `Action failed`, as do other objects, functions, `null`, and `undefined`. Toasts keep the public message. `persist: false` keeps the notification in memory. Use `DRN.Problem.show` for backend Problem Details rather than reporting the same failure again as a browser error. Backend exception details are not included.

The server uses Hosting's `ClientErrorControllerBase` and `ClientErrorPayload`. Unclassified string fields can retain their values within the capture limits. Browser data carries no server classification authority. See [Browser Error Reports](../DRN.Framework.Hosting/README.md#browser-error-reports) for the server contract.

Action reporting returns `null` when notification services are unavailable or feedback fails, so a reporting error does not replace the original failure. The browser uses the rendered `DrnAppFeatures:ClientErrorMaxRequestBodyBytes` value for its UTF-8 payload cap, including JSON escaping, loss flags, and the client error reference. It falls back to 3,600 bytes if the rendered value is missing or invalid. If the minimum payload cannot fit, local feedback still appears. Diagnostics are sanitized before clipping. `diagnosticRedacted` and `diagnosticLimited` describe browser capture. The server independently enforces its own limit.

`DRN.Diagnostics` imports the shared catalog at bundle time. Application JavaScript can call `DRN.Diagnostics.configure({ sensitiveFieldPaths: ['Checkout.Value'] })` to extend browser rules. Backend configuration is not sent automatically. Backend runtime uses explicit attributes or dictionary classifications instead of name rules. Free text remains bounded without content scanning. See the [diagnostic contract](../DRN.Framework.Utils/Logging/Diagnostics/README.md). Browser script changes require the normal frontend bundle build before deployment.

Apply the [application responsibilities for dynamic data](../DRN.Framework.Utils/Logging/Diagnostics/README.md) to browser reports as well.

Unhandled global errors and promise rejections show a generic error toast and one notification history entry when notifications are available and active. The toast uses `record: false` to avoid duplicate history. They use a `clientErrorId` shared with any backend report. Browser diagnostic details appear inside the expanded notification occurrence, while the toast and notification summary stay generic. The browser's default error reporting is preserved. Console calls are not forwarded.

Startup feedback captured before notification initialization is retained when the first valid account context is configured. It keeps its original timestamp and client error reference and merges with saved history. An invalid initial owner or prior suspension discards this feedback. Later account changes never carry it into another account.

Reports remain best effort, with a shared browser limit of five reports per minute. Global reports, toasts, and history entries also use ten-second duplicate suppression; throttled global failures create none. Separate explicit action failures keep separate references and local feedback even when reporting is throttled.

The browser sends diagnostics only when the rendered notification context identifies a signed-in account and the store is not suspended. Reports before that context is available are skipped. A reference may have no backend report when offline, unauthenticated, or throttled. Reporting failures do not prevent local feedback. Suspended accounts receive no new history entries.

The endpoint requires authentication and uses Hosting's shared client-error quota when DRN rate limiting is enabled. See [Browser Error Reports](../DRN.Framework.Hosting/README.md#browser-error-reports) for the server limits.

## Browser storage

`DRN.Storage.local` and `DRN.Storage.session` expose the same [synchronous API](buildwww/types/drnStorageManager.types.ts). Preload registers both without opening storage or writing a probe. Keys are used verbatim. Include the application base and a verified, non-sensitive account scope for personal preferences. Skip access without the required context and reset in-memory state when it changes.

```ts
const key = accountScope?.trim()
    ? 'panel.collapsed.v1:' + JSON.stringify([DRN.App.url('~/'), accountScope])
    : undefined;
const area = DRN.Storage.local;
const saved = key ? area.get(key, (value): value is boolean => typeof value === 'boolean') : undefined;
let collapsed = saved?.status === 'ok' ? saved.value : false;

function onUserToggle(next: boolean) {
    collapsed = next;
    return key !== undefined && area.set(key, next);
}
```

`set` uses JSON serialization. Pass JSON-compatible data. `get` requires a runtime type guard and reports `missing`, `invalid` (malformed JSON or failed validation), or `unavailable` separately. Only `ok` carries a value. Validate ownership and limits before using stored content.

Use `setRaw` and `getRaw` for exact strings or to bound input before parsing. A missing key returns `null` from `getRaw` and `false` from `has`. Both return `undefined` on access failure. `has` checks presence only. Check the boolean result of `set`, `setRaw` and `remove`. On failure, keep page state in memory. Remove only keys you own.

Consumers decide consent, retention and cleanup. Never store credentials, tokens or sensitive data. A missing marker cannot establish a first visit because storage may have been cleared. No visit marker is created.

## Notification history

Severity filters use primary for All, danger for Errors, warning for Warnings, and info for Info. Filters with entries have a colored outline. The selected filter has a matching fill, even when empty. Empty, unselected filters stay neutral. Counts and `aria-pressed` preserve availability and selection information independently of color.

The Notifications action opens a searchable history panel with All, Errors, Warnings, and Info filters. Info includes success messages. Matching failures are grouped across retained history regardless of time gaps, with individual timestamps and request references preserved. Different operations, targets, severities, statuses, problem types, or message content remain separate. Use Load more to see additional history. Dismiss entries, groups, filtered results, or all history. Clear all offers Undo for 10 seconds. Closing a toast or the panel leaves history intact. The actionbar and notification bell are shown only after MFA completion.

The default `SidebarActionCollection` includes Notifications. Custom collections can omit or reorder it. The bell remains visible even when history is empty. Its badge counts unseen notifications and hides at zero. Opening the panel marks existing history as seen without dismissing it. Notifications arriving afterward remain unseen until the panel is opened again. Seen state survives reloads and Undo; repeated source identities do not become unseen again. Older cached records without seen state start unseen.

The badge updates immediately while the closed panel defers filtering, grouping, and list rendering until it opens. History reads avoid repeated sorting and entry serialization until records change or expire.

Success alerts also appear once in history without an extra toast. Closing an inline alert leaves history intact.

Actionbar items needing attention use Bootstrap `text-bg-warning` across the button. Opening an item's panel removes its warning highlight and restores the original button colors. Other action counts remain unchanged; opening Notifications also marks its history seen and clears the unseen badge. Count badges use Bootstrap `text-bg-danger`. Error severity remains visible inside history. Request references include a short instruction to share them with support so the request can be located.

Actionbar attendance is saved in `localStorage` per application and account. New tabs, reloads, and HTMX navigation keep an unchanged count acknowledged. Buttons render in their normal color until saved attendance is read, preventing an incorrect warning flash on acknowledged items. Already-open tabs receive attendance updates through storage events. A changed count restores attention. For capped counts such as `9+`, set `data-actionbar-attention-version` on the button to a stable activity revision that changes when new activity arrives. Without a revision, equal counts cannot distinguish new activity. If storage is blocked, attendance lasts only for the current page.

Acknowledgments of different action panels in overlapping tabs are retained independently.

Toasts appear at the upper-right of the main content column, below the header and inside the sidebars. The `data-toast-host` wrapper anchors them outside the scrolling content. Bootstrap limits their width to the available space and opaque, theme-aware backgrounds keep text readable. Pages without a host use a bottom-center viewport fallback.

Toasts stay below offcanvas panels and modal backdrops, keeping Notifications and dialog controls unobstructed.

Toast display time and history retention are independent. At most three toasts are visible at once. A shared per-page budget admits at most five new toasts in any ten seconds; excess presentation is dropped without queuing or discarding retained history. `duration` controls only the toast, defaults to 5 seconds, and is clamped to 1 through 30 seconds. Timeout, the close button, eviction from the three visible toast slots, and HTMX cleanup leave history intact. History dismissal does not close a visible toast. Use `record: false` for transient feedback and `persist: false` for history that lasts only in memory.

### Choose the feedback channel

Use a toast when the user needs immediate feedback. Retain a notification when the user may need to revisit the result. Choose these independently. If neither is useful, avoid adding a message.

| Situation | Presentation and retention | API |
|---|---|---|
| Copied text or a routine preference change | Toast only | `DRN.Toast.show({ ..., record: false })` |
| Export completed or a background operation failed | Toast and history | `DRN.Toast.show({ ... })` |
| Background update that does not need immediate attention | History only | `DRN.Notifications.publish({ ... })` |
| Server-reported validation | Inline feedback and history | `DRN.Problem.show(problem, context)` or the automatic HTMX error flow |
| Request failure without validation errors | Brief toast and history with an unseen badge | `DRN.Problem.show(problem, context)` or the automatic HTMX error flow |

Prefer inline feedback for validation that shows where the user needs to act. Do not add a toast that repeats an inline result. The Problem flow records history once. Validation uses a toast only when no inline region is available; other request failures use a toast without adding a second history entry. Routine client-side field validation does not need a history entry.

`persist: false` is a separate storage choice. It keeps a retained notification in current-page memory rather than shared `localStorage`. It does not make the message toast-only and does not make sensitive content safe to display.

### Retention and privacy

History is limited to 1,000 records, 1 MiB of serialized UTF-8 data, and 24 hours. Old entries are removed first. `localStorage` shares saved history, seen state, and dismissals across tabs of the same origin and application. Web Locks serialize shared writes, merging each operation into the latest saved history so concurrent publications and dismissals cannot overwrite each other. Local feedback updates synchronously; persistence finishes asynchronously and may be lost if the page closes before its queued write runs. Browsers without Web Locks use tab-local `sessionStorage`. Storage or lock failures keep current-page feedback in memory. Receiving another tab's update does not replay its toast. Tab-only caches are not migrated into shared storage. Account changes clear history, Undo state, and contextual errors. A page that detects an account change in another tab pauses HTMX requests and notifications until reloaded. History is temporary and unsuitable for auditing. Keep secrets, request bodies, query values, and private diagnostics out of messages.

Synchronous bursts share one queued Web Lock operation and storage write. Their deltas still apply in order, including dismissal followed by Undo. Unchanged history does not trigger another storage write. Web Storage access remains synchronous inside the lock.

Authenticated users require a stable account ID. If it is missing or whitespace, the shell emits an empty notification owner, clears history, and suspends notifications and HTMX requests until a fresh account context is supplied. Request trace IDs are never used as account identities. Unauthenticated users retain the anonymous owner.

### Publish notifications

```javascript
// A visible toast and one retained notification.
DRN.Toast.show({ type: 'success', message: 'Export completed.' });
// Routine feedback without history.
DRN.Toast.show({ type: 'info', message: 'Copied.', record: false });
// Retain only in memory when message content must not enter browser storage.
DRN.Toast.show({ type: 'warning', message: 'Review this operation.', persist: false });
// Record without showing a toast.
DRN.Notifications.publish({ type: 'info', title: 'Report ready', message: 'Open Reports to view it.' });
```

Server handlers can import `DRN.Framework.Hosting.Extensions` to use `SendToast` for immediate feedback. See [HTMX toast notifications](../DRN.Framework.Hosting/README.md#htmx-toast-notifications) for the server contract.

A Problem Details body takes precedence over a toast header. Other error responses display a nonempty string toast message when supplied, or a generic error otherwise. Use `DRN.Toast.show` for client feedback. Delayed `showToast` DOM events are unsupported. See the [notification API declarations](buildwww/types/drnNotifications.types.ts) for available options and history operations.

## UI patterns

Press Tab at the start of a page to reveal the skip link. Enter moves focus to the page heading or the error message. In **My profile**, choose **Edit** and enable **Slim UI** to collapse sidebar labels. The controls keep their accessible names.

Hover over a sidebar icon or focus it with the keyboard to read its label when the text is hidden. Press Escape to dismiss the label without moving focus.

Development status icons use the same tooltips. After Escape, press Enter or Space to reopen the label without moving focus. Tap an icon to read its label and tap elsewhere to dismiss it. Long labels scroll vertically.

| When adding a page | Start with |
|---|---|
| Article or account panel | [Layout options](Helpers/LayoutOptionsFor.cs) and the [main layout](Pages/Shared/_Layout.cshtml). Provide a focusable `page-title` heading when the card does not render one. |
| Account form | [Identity layout](Pages/Shared/_IdentityLayout.cshtml) and [login](Pages/User/Login.cshtml). Keep email-link pages on the script-free standalone layout. |
| Recovery from an error | [Error layout](Pages/Shared/_ErrorLayout.cshtml) with a short explanation and a safe next action. |
| Shared controls | [Layout styles](Pages/Shared/Models/LayoutStyles.cs) for skip links, primary identity actions and action groups. Keep field labels, hints and validation messages connected. |
| Sidebar labels | Follow the [sidebar](Pages/Shared/_Sidebar.cshtml) and use `data-bs-toggle="tooltip"` with `data-bs-title`. Keep a separate accessible name. The [layout](buildwww/app/ts/layoutBehaviors.ts) initializes Bootstrap. |
| Expandable content | Start with `details` and `summary`. Keep informational labels separate from interactive content. |

Use the [frontend tests](#frontend-tests) to check a full page and its boosted navigation path where supported. Include a short phone viewport and keyboard navigation. Check expanded and slim layouts for signed-in pages.

## Frontend assets

The Sample frontend targets recent browsers with native ES2025 support.

To rebuild frontend assets, use npm and the exact Node.js version pinned in [`.node-version`](../.node-version). The install command below and CI both disable install scripts, enforce the engine requirements in [package.json](package.json), and use the public npm registry. Use these flags on a fresh clone. Built assets are checked in, so this tooling is optional when simply running the sample.

After changing frontend sources in `Sample.Hosted/buildwww/`, rebuild the assets from `Sample.Hosted/`:

```bash
npm ci --ignore-scripts --engine-strict --registry=https://registry.npmjs.org/
npm audit signatures --registry=https://registry.npmjs.org/
npm run build
```

Before generating assets, `npm run build` runs `npm run check`. Oxfmt and Oxlint check the frontend sources and the Vite, Vitest, and Playwright configs. Oxlint uses `tsrs` for type-aware rules and fails on warnings, errors, and unused disable directives. Stylelint checks all CSS and SCSS under `buildwww/` and fails on warnings or errors. Run it separately with `npm run lint:styles`. The `type-check` script then runs `tsrs` on both the application and test projects. Use `npm run format` to apply formatting or `npm run format:check` to check it. Targeted builds skip these checks. See the [Oxlint rules](.oxlintrc.json) and [Stylelint rules](.stylelintrc.json).

`npm run check` ends with an advisory Knip report on unused files, dependencies, and exports. The full build prints this report in CI. Run `npm run check:unused` directly to get a failing exit code for findings. The script sets `BUILD_TYPE=app` so Knip discovers that variant’s inputs from Vite. Keep the other variants’ bundle entries in [knip.json](knip.json). Review findings against Razor templates and browser globals before removing code.

Build scripts use inline environment assignments such as `BUILD_TYPE=app vite build` and require a POSIX-compatible shell. Direct Vite calls default to `app` when `BUILD_TYPE` is unset or empty. Unknown targets fail before output is cleaned. The full build (`all`) and behavior group (`behaviors`) each run their targets sequentially in one Vite CLI invocation. Use a single target for watch mode or a custom output directory.

### Cookie preferences

The [footer](Pages/Shared/_Footer.cshtml) renders the banner state and checkboxes from [Hosting's validated consent](../DRN.Framework.Hosting/README.md#cookies-and-consent). Missing or invalid consent prompts again. A partial choice restores just the selected categories. Only accepting both categories in the expected format grants tracking permission.

The [footer behavior](buildwww/app/ts/behaviors/layout/drn-footer.ts) writes the choices as a single Base64Url-encoded JSON object. This preference cookie uses `SameSite=Lax` independently of the authentication setting so the server can restore preferences on the first page load from an external link. Existing `Strict` cookies keep their setting until the visitor saves preferences again or the cookie expires.

If you save a choice while a boosted page is loading, the new footer keeps that choice as long as the saved cookie still matches.

Deploy changes to the footer markup together with its [layout bundle and manifest](#independently-updating-component-behaviors).

### HTMX navigation

HTMX swaps settle immediately by default so shared elements such as the page heading use the destination page's styles before the next paint. Set an explicit `settle:` delay on an individual swap only when its transition needs one.

Same-origin swaps keep scripts only when their nonce matches the nonempty `HX-Nonce` response header, if supplied, and every CSP policy that restricts scripts. Each policy uses the first directive it defines from `script-src-elem`, `script-src`, and `default-src`, in that order. Without a header nonce, CSP must supply one. Cross-origin swaps strip all scripts. These rules also cover nested templates. If filtering fails, HTMX receives empty content.

Hosting's `UseSelf()` and `UseInline()` policies supply no script nonce, so HTMX removes scripts from those swaps even with a matching `HX-Nonce`. Swapped markup cannot disable `safe-nonce` through `hx-ext` or `data-hx-ext`.

Fragment links such as `#section` preserve unsaved input. Back or Forward to a boosted history entry reloads the page and can discard a draft.

After a boosted link replaces the page, focus moves to the new heading if the browser has no focused control and the link has no fragment.

### Independently updating component behaviors

Full and targeted Vite builds record the Base64 SHA-256 hash of each manifest asset's uncompressed bytes. They emit a Brotli quality 11 `.br` file when it is smaller. Declare Razor entry points once in the target's `razorEntries` in [vite.config.ts](vite.config.ts). The build checks that each appears in the manifest. It can omit an original and mark it `brotliOnly` when no bundled output references its URL. Keep assets with external or dynamically constructed original URLs outside `razorEntries`. Razor links directly to the available Brotli file under the current proxy prefix.

Vite compresses assets concurrently and reuses verified Brotli files in the `precompress-assets/` directory under its local cache. Clearing this directory causes the next build to recompress assets.

Application TypeScript lives in `buildwww/app/ts/`. HTMX and Bootstrap adapters stay under `buildwww/lib/`. Vite emits browser JavaScript under `wwwroot/`.

RSJS component modules live in `buildwww/app/ts/behaviors/`, grouped by UI area. Each area has a separate entry, hashed output, and manifest:

| Entry | Modules | Loaded by | Output directory |
|---|---|---|---|
| `layoutBehaviors.ts` | `behaviors/layout/`: footer and tooltips | Shared full-page layout | `wwwroot/behaviors/layout/` |
| `homeBehaviors.ts` | `behaviors/home/`: HelloReact island | `HomeAnonymous` page's `Scripts` section | `wwwroot/behaviors/home/` |
| `testBehaviors.ts` | `behaviors/test/`: browser exception demo | `Test/Htmx` page's `Scripts` section | `wwwroot/behaviors/test/` |

The layout bundle loads after the shared runtimes. Full-page and HTMX layouts forward page sections, so each page loads only its own entries. Shared runtimes, including React, remain global. Preload provides `DRN.React.mount`, which returns `null` until React loads. Return `false` from a mount callback to retry. React requests a poll when it becomes available. Read DOM styles and start animation timers in the island's readiness callback.

Cached scripts can execute again during HTMX navigation. `DRN.Onmount` registers each selector and optional key once per document. Attach cleanup to `options.disposable` as soon as resources are acquired. Failed mounts release those resources before a later retry. HTMX cleanup, swaps and loads share a pending poll, including swaps that insert no elements. Keep document listeners out of page bundles.

The HTMX bundle installs `DRN.Validation`. To register a custom validation provider, call its `addProvider` method after that bundle loads and before validation bootstraps.

Pass component configuration through Razor-encoded data attributes. Register one behavior per source module and import only the area's modules from its entry. Keep runtime implementation imports out of these modules so behavior edits do not rebundle shared libraries.

After dependency setup, build all three outputs with one command from `Sample.Hosted/`:

```bash
npm run build:behaviors
```

For a targeted build, use `npm run build:behaviors:layout`, `npm run build:behaviors:home`, or `npm run build:behaviors:test`. The full `npm run build` includes all three targets. Each target cleans its own output directory and writes `.vite/manifest.json` there. These are independent builds, so they do not share generated chunks. With unchanged inputs and tooling, unchanged outputs retain their cache identities.

Deploy each changed area's hidden `.vite/manifest.json` with its emitted assets. For a `brotliOnly` entry, deploy `<entry>.[hash].js.br`. Otherwise, deploy `<entry>.[hash].js` and any emitted `.br` sidecar. Restart the application because it caches manifest paths and integrity hashes for the process lifetime. Keep previous URLs available during rollout, including [Brotli mappings](../DRN.Framework.Hosting/README.md#static-asset-compression). Fresh pages use the new behavior URL. Unchanged bundles retain their URLs and browser caches. Already-open pages need a full reload to adopt new behavior code.

Changes confined to one area's modules need only that area's output and manifest. Changes to runtime code, shared configuration, dependencies, or markup can require a broader deployment. The HTMX page retains inline scripts specifically for its nonce acceptance/rejection demonstration. Early application configuration remains in the layout.

## Frontend tests

Give each outcome one test owner. A browser journey can use a form without repeating the server's validation matrix. Frontend paths below are relative to [buildwww/tests](buildwww/tests/).

| Contract | Where to add the test |
|---|---|
| Razor responses, forms, authorization, redirects and persisted state | [xUnit page tests](../DRN.Test.Integration/Tests/Sample/Pages/) through the ASP.NET Core test host. Use [RazorPageForm](../DRN.Framework.Testing/README.md#razorpageform) for rendered forms and [PageTestHelper](../DRN.Test.Integration/Tests/Sample/Pages/Helpers/PageTestHelper.cs) for Sample identity setup. |
| Module decisions and lifecycle | `unit/<module>/*.test.ts`, such as [cookie expiry](buildwww/tests/unit/drn/drnCookieManager.test.ts). Use a fresh store or document per case. |
| Runner, reporter or coverage rules | Put Vitest checks beside the owner, such as [runner selection](buildwww/tests/run-tests.test.ts), [summaries](buildwww/tests/reporters/summary.test.ts) or [render evidence](buildwww/tests/hosted/pageCoverage.test.ts). |
| Controlled browser conditions | `browser/*.spec.ts`. Use [classic scripts](buildwww/tests/browser/classicScripts.ts) for repeated execution and nonce checks, or the [Vite fixture](buildwww/tests/browser/fixture.ts) for competing HTMX responses. |
| Rendered application journeys | `hosted/*.spec.ts`. Use the [hosted fixtures](buildwww/tests/hosted/hosted.ts), [page checks](buildwww/tests/hosted/pageChecks.ts) and [account helpers](buildwww/tests/hosted/accounts.ts). Keep the expected destination and user-visible result in the test. |

`npm test` discovers `.test.js` and `.test.ts` files recursively, including top-level suites. For a focused run, pass package-relative paths or quoted globs, for example `npm test -- 'buildwww/tests/unit/drn/*.test.ts'`. Every selector must match. Overlapping matches run once.

`npm run type-check` checks application code and the root Vite and Playwright configurations through `tsconfig.json`, then checks the test project through `tsconfig.tests.json`. Oxlint discovers the test settings through `buildwww/tests/tsconfig.json`.

After installing and auditing dependencies as above, run frontend checks from `Sample.Hosted/`:

```bash
npm test
npm run test:browser
```

Run `npm run test:fast` for Vitest and the isolated Playwright fixtures in parallel. It waits for both suites and fails if either fails. Use `npm run build:test:all:fast` to rebuild frontend assets first. Both fast commands skip the hosted suite and require neither Docker nor the .NET SDK.

Run `npm run test:all` to follow those suites with the [full hosted checks](#required-hosted-browser-checks). The hosted phase starts only after both suites and any requested coverage checks pass. The command waits for teardown and returns a failure if any phase fails. Use `npm run build:test:all` to rebuild the frontend assets first. Both full commands require Docker and the .NET SDK. The runner starts Sample.Hosted automatically.

Add `--coverage` to `test:all` to collect Vitest and hosted Chromium line coverage in a single LCOV file. Local runs without the flag skip coverage.

```bash
npm run test:all -- --coverage
npm run test:all -- --coverage --include 'buildwww/lib/**/*.ts' --exclude '**/*.d.ts' --report lib-coverage.info
```

`npm run test:coverage` collects unit coverage alone and accepts the same overrides. Each supplied filter replaces the corresponding default. Repeat `--include` or `--exclude` for multiple globs. The defaults include `buildwww/{app,lib}/**/*.{ts,tsx,js}`, exclude `**/*.d.ts`, and write `coverage-frontend.info` in the package directory. Vitest defines the executable lines for imported and unimported source files. Default coverage fails if any production TSX file lacks line data.

The merged report counts a line once if either suite reached it. Function and branch counters come from Vitest. The isolated browser fixtures do not contribute line hits. Hosted coverage uses the production bundles and generates source maps in memory. Each static JavaScript entry with application or library code must produce a browser hit on a project source line. The default report must include at least one such line per entry. Custom local filters can omit those lines. If the bundles no longer match the source, rebuild the frontend before collecting coverage. Browser script contents, request URLs and source maps are excluded from the report.

Pull requests, develop, master and verified release tags require merged coverage for each [configured frontend](../docs/portable-ci.md#repository-conventions). All frontends use the shared `DRN.Test.BrowserHost` project. Sample has a frontend today. Adding a `package.json` under `DRN.Nexus.Hosted` activates the same frontend checks for Nexus, so include its lockfile, build, browser tooling and host support in that change. Vitest and the Vite build run in independent jobs. The bundle job warns when the generated Vite manifests differ from the committed set. Review additions, removals and content hashes before committing generated assets.

Once both jobs finish, the [Playwright workflow](../.github/workflows/frontend-browser-tests.yml) runs the isolated and hosted suites in parallel. The hosted job merges `sample-frontend-unit-coverage-attempt-N` with browser line hits and publishes `sample-frontend-coverage-attempt-N`. Both reports belong to the same run attempt. Missing browser data or a failed merge fails the workflow. Releases publish the tested assets after all validation gates pass.

GitHub checks [dependency licenses](../CONTRIBUTING.md#dependency-licenses) independently of the Vite build. If an import adds an existing development dependency to a shipped bundle, review its license even when the lockfile stays unchanged.

Stable and preview release runs publish `sample-frontend.spdx.json` in the `sample-frontend-sbom-attempt-N` artifact. This SPDX 2.3 software bill of materials covers the full npm lockfile, including development tools and optional platform packages. Each build attempt keeps its tested archive as `sample-frontend-assets-attempt-N.zip`. The SBOM attestation identifies that archive by its SHA-256 digest under the name `sample-frontend-assets.zip`.

After one Release build, the backend job runs the .NET unit, analyzer and integration suites in that order. Each suite contributes a section to the job summary. If a suite fails, CI skips the remaining backend suites. The hosted browser job keeps the solution-wide locked restore and vulnerability scan, then builds only the browser host project and its dependencies with the tested frontend artifact. Ordinary integration runs leave that host disabled.

On master and verified release tags, [Sonar analysis](../.github/actions/dotnet-sonar-scan/action.yml) starts on a separate runner after both Playwright suites pass for every frontend. Sonar checks the run attempt and downloads each merged LCOV by the artifact ID from the corresponding Playwright check. A failed suite or a report without line data tied to its own frontend blocks submission. One analysis imports all frontend coverage and all three .NET reports, excludes `buildwww/tests/` from coverage and waits for the SonarCloud quality gate.

For validation failures in Vite, Vitest, Playwright or Sonar, choose **Re-run all jobs**. Vitest, hosted coverage and Sonar must use the same attempt. The final master and release checks also require Sonar and Playwright to report the same merged artifact ID. Once a release inventory exists, retry only `publish` in the original run. Follow [release recovery](../docs/verify-published-nuget-packages.md#recover-a-partial-publication).

Vitest and isolated Playwright tests print one terminal line with the suite, number passed out of the total, and duration. A unit run fails on an unhandled runner error or if every test is skipped. Failed, skipped, flaky, and unrun counts appear when nonzero. GitHub Actions shows the full counts in a table with expandable failure details. Successful unit coverage runs also show covered lines, total lines, and coverage percentage for all frontend sources and each file extension, including `.tsx`.

Both `--report` and `PLAYWRIGHT_LCOV_REPORT` accept an `.info` or `.lcov` file inside the package working directory. Use a regular file with an existing parent directory. To include an existing report in a Playwright summary, set `PLAYWRIGHT_LCOV_REPORT` to its path. A missing or empty report fails the run. To exercise both reporter adapters locally, run `node buildwww/tests/run-tests.ts buildwww/tests/coverageSummary.test.ts buildwww/tests/reporters/summary.test.ts` from `Sample.Hosted`.

### Isolated browser checks

The [Vite fixtures](buildwww/tests/browser/) exercise controlled DOM lifecycles, invalid component inputs, script nonces, request races and response handling without a .NET app or database. Keep synthetic inputs only where the condition needs isolation. Avoid copying application HTML, loading raw Razor partials or saving rendered snapshots. Locally, `npm run test:browser` installs Playwright’s matching Chromium headless shell if needed. To install the shell ahead of time, run `npm run test:browser:install`. On Linux, run `npm exec --no --ignore-scripts -- playwright install-deps chromium` if system libraries are missing.

CI runs the fixtures with the preinstalled Chromium in [Microsoft's Playwright image](https://playwright.dev/docs/docker). Before installing dependencies, the browser job checks that the image tag matches the `@playwright/test` version in `package-lock.json`. When upgrading Playwright, update the npm package and lockfile together with the matching image tag and digest in the [browser workflow](../.github/workflows/frontend-browser-tests.yml). Failed fixture runs upload any recorded traces for seven days. Frontend jobs reuse npm downloads keyed by the tested lockfile. After each install, signature verification and the vulnerability audit run in parallel. Both must pass.

Playwright browser fixtures load the compiled Bootstrap theme from `wwwroot` and support both plain and Brotli-only CSS. Rebuild the Bootstrap assets after changing the theme and before starting the browser suite.

### Required hosted browser checks

The [hosted suite](buildwww/tests/hosted/) loads Sample in Development with its own Razor Pages and built assets. It covers critical account journeys, HTMX swaps, React revisits, notifications, sidebars, responsive navigation and keyboard focus. Axe checks include the expanded notification dialog and the profile form after a validation error.

Update [RazorPageRouteTests](../DRN.Test.Integration/Tests/Framework/Hosting/RazorPageRouteTests.cs) for new pages, aliases or access changes. Ordinary xUnit integration runs compare live selectors in Sample and Nexus across Development, Staging and Production. Cover the handler through a real request with redirects disabled. For example, [picture tests](../DRN.Test.Integration/Tests/Sample/Controller/User/ProfilePictureControllerTests.cs) verify upload limits, stored bytes and cache headers. [Playwright](buildwww/tests/hosted/profile.spec.ts) checks error clearing, image decoding and a switch between accounts with a warm browser cache.

For a required browser journey, declare the [expected requests](buildwww/tests/hosted/pages.ts), use the hosted `page` fixture and call `complete(scenario)` after the interaction succeeds. Each required request must return same-origin HTML with status 200 in a main-frame navigation or boosted request. [Guard tests](buildwww/tests/hosted/pageCoverage.test.ts) check render evidence. Managed runs reject focused tests even outside CI.

Three views require special handling. ConfirmationResult rejects a direct request with 404 and renders through the confirmation POST. The guard also checks its configured result page. The two shared Developer templates require populated error models. Middleware aborts direct requests. The authorized development preview renders the runtime view. A transient response from the framework renderer provides deterministic compilation frames. These views still require positive browser checks.

To run the full hosted suite alone, use `npm run test:browser:full` from `Sample.Hosted/` with audited dependencies and the built web root. Use the repository SDK and Node versions on a disposable Linux or macOS machine without deployment mounts or production data. Docker must be available on the default local socket because the runner uses a private home directory.

The standalone command installs the matching Chromium headless shell. `test:all` reuses the fixture installation. Both commands build [DRN.Test.BrowserHost](../DRN.Test.BrowserHost/DRN.Test.BrowserHost.csproj) and its dependencies in Release with locked dependencies.

[The hosted runner](buildwww/tests/hosted/runHosted.ts) launches the standalone browser host and Node by absolute path. Both children use `/usr/bin:/bin` for system tools. Set `DOTNET_ROOT` if the .NET runtime is installed outside its standard location. Frontend commands skip the .NET unit, analyzer and integration suites. The managed suite accepts no external account or application URL.

The runner waits for four private Sample hosts and checks deliberate failures with dummy data before signing in. It provisions temporary PostgreSQL databases and Mailpit inboxes. Mutating journeys use distinct disposable accounts. Read-only shell checks reuse sign-in cookies in memory and open fresh browser contexts. CI uses the pinned browser image with external networking disabled and forwards only the verified application ports. Local runs use installed Chromium. A skip, missing proof, unexpected browser artifact or failed teardown fails the managed run.

Local and CI runs show each hosted failure once in the terminal. The first attempt determines the outcome even when a manual retry passes. GitHub Actions also lists failures in expandable rows with status, duration and the spec location. A fixed step name can identify the last failed check. Playwright captures titles at discovery. Keep every title public, including parameterized values. Unsafe titles fall back to the source location. Never include credentials, account data or tokens. Hosted tracing, video and screenshots stay off.

The full run checks 21 required browser scenarios separately from test results and [frontend line coverage](#frontend-tests). Its expected inventory is 81 tests, including mobile focus and reflow for five error pages and keyboard navigation between articles. A missing proof has no render marker. An unsuccessful proof came from a test that did not pass. A runner failure can occur without a failed test. Only a successful full managed run satisfies the gate.

The [summary regression](buildwww/tests/hosted/hostedReporter.test.ts) uses the earlier 77-test inventory. The example uses synthetic columns, step names and individual durations. Both missing proofs belong to the profile journey.

~~~markdown
## ❌ Test Run Summary - Frontend hosted tests (Playwright)

| Total | Passed | Failed | Skipped | Flaky | Duration |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 77 | 75 | 2 | 0 | 0 | 121.68s |

### ❌ Failures (2)

<details><summary><code>profile.spec.ts:211:1 › picture validation and account isolation across tabs protect images and feedback</code> - 123ms</summary>

<pre>failed during warm cache</pre>
</details>

<details><summary><code>tools.spec.ts:148:1 › server failures and browser errors have distinct notification references</code> - 456ms</summary>

<pre>failed during browser report</pre>
</details>

### Hosted browser coverage

| Scope | Verified | Required | Coverage |
| --- | ---: | ---: | ---: |
| Browser scenarios | 19 | 21 | 90.5% |

- Missing browser proof picture
- Missing browser proof feedback-account-switch
~~~

### Manual checks on an existing host

For a local subset, [start Sample.Hosted](#run-locally), then run `npm run test:browser:hosted` from `Sample.Hosted/`. The suite defaults to `http://localhost:5998/`. It checks cookie choices, public pages and errors, React, identity links, field labels, accessibility and scrolling at 320 × 480. Set `SAMPLE_HOSTED_URL` to use another trusted test instance. Include the trailing slash when the application is hosted under a path prefix. This subset cannot satisfy the CI gate.

For authenticated navigation, use a disposable MFA account on a trusted test host. Point `SAMPLE_HOSTED_URL` directly at its sign-in origin. Use HTTPS outside loopback. Supply `SAMPLE_TEST_EMAIL`, `SAMPLE_TEST_PASSWORD` and one unused `SAMPLE_TEST_RECOVERY_CODE` through the test environment. The test defaults to Strict and skips authenticated navigation only when the policy and all credentials are absent. Set `SAMPLE_EXPECT_STRICT=true` to require Strict coverage or `false` for a build that opts into Lax in C#. This changes only the test expectation.

For release verification, set `SAMPLE_EXPECT_STRICT=both`. Use the variables above for the Strict host. Supply `SAMPLE_LAX_HOSTED_URL`, `SAMPLE_LAX_TEST_EMAIL`, `SAMPLE_LAX_TEST_PASSWORD` and `SAMPLE_LAX_TEST_RECOVERY_CODE` for a separate trusted Lax build. Each host needs its own unused code. Both authenticated cases must pass, including the session check after a rejected logout.

Keep tracing, screenshots, video, debug logging and external reporters off for hosted runs. Never save session state or share account values, mail links, browser logs or raw application diagnostics. The [hosted fixtures](buildwww/tests/hosted/hosted.ts) close tabs and remove raw errors before Playwright creates failure context. When upgrading Playwright, verify the [privacy probes](buildwww/tests/hosted/privacy.probe.ts) and inspect only sanitized output.
