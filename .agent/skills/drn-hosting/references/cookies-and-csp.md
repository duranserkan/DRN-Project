# Application Cookies And CSP

Apply [convention over configuration](../../basic-agentic-development/SKILL.md#convention-over-configuration). Check the installed Hosting README for supported hooks. Keep the base `DrnDefaults` pipeline. Import `DRN.Framework.Hosting` and `DRN.Framework.Utils.Scope` once in the host's shared usings.

## Start With Defaults

- For ordinary pages, make no CSP call. Keep the per-response nonce and existing TagHelpers.
- For preferences, use `ScopeContext.Cookies.Get("Ui.Theme")`, `Append("Ui.Theme", "dark")` or `Delete("Ui.Theme")` during the request. Reads always reflect the incoming cookie. Reuse the adapter within one request. Make changes before the response starts in an antiforgery-protected handler.
- The default session cookie is host-only, HttpOnly, Strict and nonessential. Nonessential writes require tracking permission automatically. Check `CanTrack` only when the application needs to respond to a denied write. Deletion remains available.
- Use application-controlled purposes. Treat incoming values as untrusted. Never rely on casing to distinguish cookies. Leave Identity, MFA, consent, antiforgery and culture cookies with their owners.

## Override Only Differences

In a program deriving directly from `DrnProgramBase<TProgram>`, add only the hooks the host needs. Preserve inherited registrations in derived applications.

```csharp
protected override void ConfigureCookies(DrnCookieOptions cookies) =>
    cookies.Add("Ui.Theme", options => options.MaxAge = TimeSpan.FromDays(30));

protected override void ConfigureCspPolicies(DrnCspOptions policies) =>
    policies.Add("Reports", csp => csp.AddFrameSrc().Self());
```

- For frequently reused purposes, `cookies.Add("Ui.Layout")` retains the defaults without an empty callback. Share constants for registered names. Use a separate purpose for an explicit `AppCookie` with `HttpContext` because it bypasses the host registry.
- Select `ScopeContext.Csp.Use("Reports")` only on the endpoint requiring that exception. Never derive the name from request data. `UseSelf` blocks inline startup scripts. Both `UseSelf` and `UseInline` omit script nonces, so [HTMX safe-nonce](../../drn-buildwww-libraries/SKILL.md#htmx-integration) strips swapped scripts.

## Review Boundaries

- Check the [JSON contract](../../drn-sharedkernel/SKILL.md#json-and-paths) against the browser's Base64Url grant. Test full, partial, denied and malformed inputs. Category preferences alone cannot authorize nonessential writes.
- Check case variants, scope-matched deletion after withdrawal and per-request option isolation. Share immutable definitions, copy before middleware mutation and avoid caching arbitrary purposes.
- Verify fresh nonces, Swagger precedence, unknown policies and late selection. DRN ignores endpoint selections on replacement HTML errors even after an `OnStarting` callback. Application-rendered responses retain theirs.
