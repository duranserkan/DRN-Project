---
name: drn-buildwww-libraries
description: "DRN browser behaviors, DrnOnmount, Problem Details consumer, diagnostics privacy, notifications, htmx, and Bootstrap."
last-updated: 2026-12-30
difficulty: intermediate
---

# DRN buildwww Libraries

Public browser API guidance for repositories using the DRN `buildwww` convention. The application's frontend guide and `buildwww/types/*.types.ts` contracts own exact limits and options. Follow [type ownership](../drn-buildwww-vite/SKILL.md#type-ownership) and [frontend tests](../drn-buildwww-vite/SKILL.md#frontend-test-organization).

## RSJS Architecture And DrnOnmount

Use the [RSJS](https://github.com/rstacruz/rsjs) pattern: declarative HTML hooks (`data-js-*`) and separately bundled behaviors scoped to the mounted element. Keep one behavior per module. The shared browser API is `window.DRN` (preserve real `DRN`, `Drn*`, and `DRN.Framework.*` names).

### Onmount Wrapper

- `DRN.Onmount.register(selector, callback, idempotencyKey)` uses default cleanup. `registerFull(selector, callback, unregisterCallback, idempotencyKey)` uses custom cleanup. Both deduplicate by selector and optional key. Inspect registrations via `DRN.Onmount.listRegistrationKeys()`.
- Mount callbacks receive `options` with `this` bound to the matched DOM element. Return `false` to retry on a later poll when a dependency (such as React) is not ready yet.
- Assign `options.disposable` as soon as a mount acquires resources so failed attempts can release them. Default unregister calls `dispose()` and `destroy()` when present. Custom unregister must clear timers and listeners before calling `DRN.Onmount.unregister.call(this, options)`.
- Keep mutable state per mounted element. Preserve the body-swap guard so callbacks never create portals while HTMX removes old body children.
- Idempotency prevents duplicate registration, not script downloads. Existing registrations persist until a full page reload.
- Registrations made during parsing share one readiness listener. Later registrations poll their selector outside body swaps. Postload coalesces synchronous HTMX cleanup, swap and load events into one poll. Check empty, deletion and text-only swaps too. Dependencies can call `DRN.Onmount.schedulePoll()` to retry failed mounts when ready.

### Behavior Modules

Group modules under `buildwww/app/ts/behaviors/<domain>/` and pass server data through encoded Razor `data-*` attributes (never raw HTML). Keep inline scripts strictly to explicit nonce-test fixtures or early bootstrap configuration. See [entry points](../drn-buildwww-vite/SKILL.md#entry-points) and [React Razor integration](../drn-buildwww-react/SKILL.md#razor-page-integration).

Use the [capability check](../../workflows/load-skills-frontend.md#capability-check) for new behaviors. For example, check the existing tooltip registration before instantiating Bootstrap. Use its default hover and focus triggers. Check pointer travel onto the label, Escape and overlay conflicts separately. Keep disclosures with keyboard or touch activation distinct from short labels.

## Application JavaScript Utilities

Use `DRN.App.url(applicationRoute)` for application requests. Only `~/` receives the deployment prefix from `<meta name="drn-app-base" content="@Url.Content("~/")"/>`. External, fragment, relative, and resolved URLs stay unchanged.

### Problem Details Consumer

- Use `DRN.Problem.fromResponse(response)` (or `fromXhr`) and `DRN.Problem.show(problem, context)` (`element`, `target`, `operation`, `persist`, `focus`) for failed requests.
- Parse only `application/problem+json`. HTTP status takes precedence. Render public text safely with generic fallback. Never auto-retry mutations or swap JSON as HTML. Preserve the caller's original response body by reading a bounded clone.
- Match validation keys to full posted field names (including case, prefixes, and collection indexes). Empty keys represent form-level errors. Preserve user input and clear only matching operation errors.
- HTML validation swaps require status 422, `text/html`, and `X-DRN-Validation: true`. Hosting's `HandleHtmxRequests` controls formatting, not authentication.
- HTMX validation renders in the originating form, a `data-problem-region`, or summary, with one history entry and toast fallback only when no inline region exists. Other failures emit one brief toast and history entry.
- Require a trusted triggering event or `data-notification-user-action="true"` for HTMX failure feedback (`false` suppresses it). HTTP error responses and server toast headers do not generate client-error reports. Transport failures remain client errors.
- Call `DRN.ErrorHandler.reportActionError(error, { operation, message, persist })` only for caught user-action failures. Its `clientErrorId` correlates notification and backend report, separate from backend Problem Details `requestId`. Never reinterpret either as a trace ID. [Hosting error responses](../drn-hosting/SKILL.md#error-responses)

### Diagnostics And Privacy

- Global failures produce one generic history entry and a toast with `record: false`, preserving rate limits and deduplication.
- Send bounded browser diagnostics only for a rendered authenticated owner with an active store, respecting the server-rendered body-size limit (`DrnAppFeatures:ClientErrorMaxRequestBodyBytes`) on the serialized UTF-8 payload. Skip transport if the minimum payload cannot fit. Reporting failure must never replace the original error or suppress local feedback.
- Browser rules load from the shared classification catalog at build time or via `DRN.Diagnostics.configure(...)` (server `DiagnosticLogging:RuleFile` does not configure browser rules). Apply name and URL redaction before clipping.
- Protected browser URL values use `redacted` (bare fragments do not set the flag). Arrays keep at most 256 positions plus a truncation marker, converting sparse holes to `null`, without invoking getters or inspecting inherited properties.
- Keep backend diagnostics out of browser notifications. Redact page URLs before display or storage, show `clientErrorDetails` on demand as text, and preserve the original error stack.

### Notification History And Actionbar

- Use `DRN.Toast.show` for toast plus history (`record: false` for routine acknowledgments), `DRN.Notifications.publish` for history alone, and `persist: false` for page-local history. Server feedback uses `HttpResponse.SendToast`. Forms may set `data-notification-operation` and `data-notification-persist`.
- Bound and isolate history by application and stable authenticated account ID (never trace IDs or anonymous substitutes). Empty authenticated owners clear history and suspend notifications/HTMX until fresh context. Account switches clear prior-account history, contextual errors, DOM, and Undo. Never carry startup feedback across accounts.
- Show the notification bell only after MFA, hiding the unseen badge at zero. Opening marks existing entries seen while newer arrivals stay unseen. Preserve seen state across Undo and deduplication.
- Public APIs update synchronously while cross-tab persistence runs asynchronously (falling back to tab-local session storage without Web Locks, or memory on storage failure). Storage refreshes never replay toasts.
- Actionbar attendance persists per application, account, and panel. Use `data-actionbar-attention-version` when capped or unchanged counts must signal new activity.
- Toasts render opaque inside `data-toast-host` (or viewport fallback) below modal/offcanvas backdrops. Toast closing, eviction, or HTMX cleanup never dismisses notification history.

### Browser Storage

Use `DRN.Storage.local` or `.session` for independent keys. Scope keys to the application and verified account where relevant. Validate JSON with a runtime guard. Use raw strings for existing formats and check size before parsing bounded records. Check write results and distinguish inaccessible storage from missing data. Keep consent, expiry and memory fallback with the consumer. Never persist sensitive data or infer a first visit from missing state.

Keep injected storage for notification history. Its Web Lock covers a read, merge and write using the same storage instance. It needs exact serialized comparisons and exceptions to drive recovery. Preserve ownership checks and tab-local fallback.

### Cookie Manager

Render the footer's initial banner and checkbox states from `ConsentContext.ConsentCookie`. Save the two booleans with `DRN.Cookie.set`, the rendered name and `encoding: 'base64'` for a single [Base64Url grant](../drn-hosting/references/cookies-and-csp.md#review-boundaries). A delayed swap may restore the current document's last saved choice only when the cookie name and raw grant still match. Keep server-rendered values otherwise. `DRN.Cookie.get<T>` does not validate consent.

## Script Loading Order

The full shell loads `appPreload`, early `DRN.App` config, htmx, Bootstrap, `appPostload`, React, then global layout behaviors. Preload installs a `DRN.React.mount` stub returning `null` until React loads. Page `@section Scripts` loads page-specific behavior bundles after content.

## htmx Integration

- **CSP and security**: Preserve `htmx-config` nonces, same-origin safe-nonce checks, Vite asset references, and CSRF tokens. Check the application's frontend guide for HTMX navigation rules.
- **Client validation**: The htmx bundle installs `DRN.Validation` (`ValidationService` from `aspnet-client-validation`). Register custom providers after installation and before bootstrap. Use `watch: true` for swapped `data-val-*` content and release detached element indexes on cleanup.

## Bootstrap Customization

`buildwww/lib/bootstrap/bootstrap.scss` owns variable overrides, component imports, and Bootstrap Icons. `bootstrapBundle.ts` exposes selected plugins under `window.bootstrap`. Follow [package imports](../drn-buildwww-packages/SKILL.md#package-imports) for new imports.

Dispose retained Bootstrap instances on element exit, including instances created by the data API. Let active transitions finish first. Verify the previously opened control releases its instance after boosted navigation.

## Related Skills

- [Vite builds](../drn-buildwww-vite/SKILL.md)
- [React islands](../drn-buildwww-react/SKILL.md)
- [Razor frontend](../frontend-razor/SKILL.md)
- [DRN Hosting](../drn-hosting/SKILL.md)
