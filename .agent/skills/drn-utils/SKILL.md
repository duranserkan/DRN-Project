---
name: drn-utils
description: "DRN utilities for DI, configuration, scoped diagnostics, HTTP, Source-Known IDs, cancellation, and MFA."
last-updated: 2026-12-15
difficulty: intermediate
---

# DRN.Framework.Utils

Use the installed `DRN.Framework.Utils` README and XML documentation for full API signatures and examples. [Locate the package](../overview-drn-framework/SKILL.md#documentation-and-source-references)

For DI and classification Roslyn diagnostics (`DRNDEPENDENCYINJECTION*`, `DRNCLASSIFICATION*`), see [DRN Roslyn](../drn-roslyn/SKILL.md).

Apply [reuse checks](../basic-agentic-development/SKILL.md#1-discovery). Extend Utils for shared provider-independent behavior. Keep ASP.NET Core in Hosting, EF in EntityFramework and policy in the app.

## Registration And Configuration

- Register each module through a public static `*Module` class calling `services.AddServicesWithAttributes()` directly (`DRN.Framework.Utils.DependencyInjection`). The SharedKernel generator binds the module assembly at compile time. Use an explicit assembly for other targets or when caller detection is unreliable without the generator. Apply `[Scoped<T>]`, `[Transient<T>]`, `[Singleton<T>]`, keyed, or `[HostedService]` attributes (`DRN.Framework.Utils.DependencyInjection.Attributes`).
- **Transient lifetime enforcement (v0.11.0)**: Implementations of `IDomainService` and `ISourceKnownService<TEntity>` must use a transient lifetime (such as `[Transient<IOrderService>]`). Non-transient bindings warn under `DRNDEPENDENCYINJECTION004` and throw `ConfigurationException` at registration time (`LifetimeAttribute.GetLifetime`). Repositories may remain scoped.
- Lifetime attributes default to `RegistrationMode.TryAdd`. Use `RegistrationMode.Add` to append or `RegistrationMode.Replace` to replace the first match by service type and key. Register once per collection and validate each provider separately.
- `AddDrnUtils()` supplies `HybridCache` and the system `TimeProvider`. Register a distributed cache first when needed. Use `[Config]` for a section and `[ConfigRoot]` for the root, validating nested options explicitly.
- Follow [configuration source precedence](../overview-drn-framework/SKILL.md#maintenance-reference-configuration-sources). Use double underscores for nested environment keys. Configuration debug views redact secret-looking keys by default (best-effort key matching, not a security boundary). Raw debug views are restricted to Development.
- Set `DrnAppDataSettings__TempPath` and `DrnAppDataSettings__DataPath` before loading settings. On injected `IAppData`, use `appData.Data.GetPath(...)` for persistent files or `appData.Temp.GetPath(...)` for scratch files. Normal startup recreates temp.
- **Rate limit and client-error defaults (v0.11.0)**: `DrnAppFeatures:DrnRateLimit` defaults to `250` tokens/min post-auth, `2,500` tokens/min pre-auth, `ClientErrorPermitLimit = 5`, and `ClientErrorWindowSeconds = 60`. `DrnAppFeatures:ClientErrorMaxRequestBodyBytes` defaults to `3,600`.

### Nexus Keys

Set `NexusAppSettings:AppId` (0 to 127) and `AppInstanceId` (0 to 63) explicitly. Concurrent generators in a partition need distinct instance IDs. Exactly one default key is required. Only Development derives a missing default from the seed. Each key must decode to 32 bytes using `Utf8`, `Hex`, `Base64` or `Base64UrlEncoded`. During routine rotation, retain the previous key as a non-default key and enable `UseSourceKnownIdKeyFallback` so existing IDs remain valid. Remove compromised keys.

## ID Generation

- `Validate<TEntity>` verifies the entity's declared type and application partition. `Validate(id, entityType)` uses the configured partition. Select another explicitly via `Validate<TApp>` or `EntityTypeId`. Never trust a caller-constructed `SourceKnownEntityId` record at an external boundary.
- `ConfiguredDefault` selects `Secure` or `Plain` from `UseSecureSourceKnownIds`. `Secure` decrypts and verifies. `Plain` skips decryption. `Auto` tries plain then encrypted forms. Keep format overrides under application control and authenticate external GUIDs in the required format before converting (conversions revalidate with `Auto`). Undefined formats throw even for null GUIDs. [SharedKernel validation](../drn-sharedkernel/SKILL.md#validation-approaches)
- Source-Known IDs use built-in defaults. Set any epoch or minimum UTC overrides before startup or first use. Keep the epoch stable across a dataset. Use `EntityCreatedFilter` for date boundaries (inclusive admits the full 250 ms tick, exclusive excludes it, reversed ranges normalize).

## Scoped Logging And Classification

- Verify [identifier traceability](../../../AGENTS.md#identifier-traceability) in redacted `GetLogs()` for `AddProperties` and nested `Add`. Prefer `ScopedUser.Id`. Require account agreement for audits.
- Use `IScopedLog` for operation diagnostics with code-owned metric names. A scoped log owns a `CorrelationId` and captures a W3C `TraceId` only when an active activity exists. Copies retain the destination's correlation and primary event.
- Keep verified opaque account IDs, order references and server correlation IDs visible unless protected. Exclude email-based IDs, session secrets and password reset tokens.
- Keep the origin correlation ID separate from the worker's scope ID. Include it in timeout and fallback logs. Exclude it from deduplication keys.
- **Scope events**: `WithEvent(ScopeEvent)` retains 1 primary and up to 8 additional events (counting omitted events in `OmittedEventCount`). Event payloads bypass sanitization and diagnostic byte budgets, so supply safe data only.
- **Explicit runtime classification**: Scoped logs redact explicitly classified `[Sensitive]`, `[Personal]`, derived, interface-inherited, and dictionary values within capture budgets (`DiagnosticLogOptions` under `DiagnosticLogging`). Compiler name checks and browser rules do not redact backend values at runtime. Unredacted `ScopedLog.GetLogs(redact: false)` is allowed in Development only.
- **Grouped overflow (v0.11.0)**: `LogScoped` keeps fitting diagnostics in one record and splits larger sanitized diagnostics into correlated parent/child `json-text` records (`DiagnosticGroupId`, `RelatedLogRecordIds`, `PayloadEncoding: "json-text"`). `ToString()` returns one snapshot with sanitized diagnostics and retained events.
- **Capture APIs and policies**: Use `AddDictionary` or `SanitizeDictionary` with `DiagnosticKeyClassification` for exact keys, and `DiagnosticCapturePolicy` (`AddWithPolicy`, `AddPropertiesWithPolicy`, `SanitizeWithPolicy`) for code-defined review metadata. `NonSensitive` requires a reason and a supported scalar, and cannot waive positive classifications or configured analyzer paths. Optional `DiagnosticLogging:RuleFile` and `RuleAssemblyName` validate a runtime catalog file without enabling runtime name inference.
- Use typed diagnostic models or selected scalars for payload details. Explicit URL capture strips credentials and validates encoding separately from ordinary text. Unsupported nonempty body types receive the unsupported marker. Custom sanitizers receive redacted snapshots. See [SharedKernel attributes](../drn-sharedkernel/SKILL.md#attributes) and the installed `DRN.Framework.Utils` README diagnostic guide for capture budgets.

## HTTP And Ambient Context

- Inject `IExternalRequest` for external endpoints or `IInternalRequest` for internal service traffic, injecting an optional `HttpMessageHandler` for test routing. Buffered converters dispose responses even on read failure. Dispose streaming wrappers after use.
- Flurl exception logs sanitize URLs, capture Linkerd proxy headers, and record bounded UTF-8 error bodies. Call `AddLinkerdProxyDiagnostics(IScopedLog)` on explicitly handled responses when proxy diagnostics are needed.
- Non-throwing `Try*` converters preserve readable HTTP statuses and payloads, capture processing failures separately, and propagate cancellation. `ThrowIfFailure()` rethrows a captured failure with its original stack. Check HTTP status explicitly and keep raw failure details out of public responses.
- Use `ScopeContext` in DRN requests or after `ScopeContext.InitializeForTest(...)`. Use injected services elsewhere. Prefer [ScopeProblem helpers](../drn-sharedkernel/SKILL.md#choosing-an-exception) for request failures. `ScopeContext.Problem` holds shared public defaults. [HTTP mapping](../drn-hosting/SKILL.md#error-responses)

## Scoped Cancellation

- `ICancellationUtils.Root` cancels all current and future child scopes in the DI scope. Merging an external token or canceling a keyed child affects only that group. For a single operation, create and dispose a local linked token source after consumers finish.
- Use typed `CancellationScopeKey.For<T>()` (optionally with a constant name) for component groups. Ownerless `For(name)` keys share one ordinal, case-sensitive namespace. Names are non-null, up to 128 characters, and never derived from requests or instance IDs. The `default` key is invalid. Reusing a key returns the same scope and token. Canceled scopes remain canceled. Disposal is safe inside cancellation callbacks. [Repository cancellation](../drn-entityframework/SKILL.md#repository-cancellation)

## Authentication And Other Utilities

- Use `AuthenticationClaimConfig` for claim types and aliases. `MfaClaimConfig` supports multiple `AcceptedValues`, optional `TrustedIssuers` and an explicit `IssuedClaimValue` (null by default for multiple values).
- Reuse `IScopedUser` and `MfaFor` while the snapshot represents the current principal. Refresh it after scheme or credential changes. Use `MfaPrincipal` on the selected principal for authorization and the issued ticket for renewal. Check mutable security state in the store. Completion rejects restricted states. The default mapping permits one authenticated identity without a subject. Multiple authenticated identities must agree on subject and issuer. See “MFA completion and assurance” in the Utils README.
- `IsRecent` and `IsPhishingResistant` require a subject and evidence on the same identity from an explicitly trusted issuer. The default `auth_time` measures authentication age. For recent MFA, use a verified MFA timestamp. Map phishing resistance to a distinct assurance claim. [Hosting MFA](../drn-hosting/SKILL.md#security-features)
- `IIdentityMfaSecretProtector` encrypts authenticator keys and authenticates recovery codes per user. Keep `DrnAppFeatures:SeedKey` stable across instances. For independent rotation register the configured `DrnAppFeatures`, distribute `MfaProtectionKeys` before selecting `ActiveMfaKeyId` and retain keys needed by existing credentials and backups. See “MFA secret protection” in the Utils README.
- `TotpUtils` defaults to 6 digits, 30-second steps and 1 step of drift. It is stateless. Interactive DRN Identity uses 2 steps of drift and `IIdentityAttemptStore<TUser>` for atomic single use and account limits. Use a controlled clock and distinct codes in tests.
- Use stream hashing for large inputs, bounded stream reads (10 MB default), strict RFC 4648 `Base32Encoding`, `JpegValidator`, `Type.GetPropertiesOfType<T>`, and `Aes256` (safe for concurrent portable operations on .NET 11).
- `RecurringAction` runs synchronous callbacks. Use `RecurringActionAsync` for async work with token-aware callbacks. `Stop()` requests cancellation without waiting, while async restart and disposal wait for active work.
- Use `BoundedWorkQueue<T>` for on-demand background work with a limit on queued and active items. The Utils README covers deadlines, consumer shutdown, and draining.
- Prefer `[UnsafeAccessor]` for known compile-time accessible types (exact declaring type for static methods). Use reflection only for dynamic or inaccessible types.

## Related Skills

- [DRN framework overview](../overview-drn-framework/SKILL.md)
- [SharedKernel](../drn-sharedkernel/SKILL.md)
- [Hosting](../drn-hosting/SKILL.md)
- [DRN Roslyn](../drn-roslyn/SKILL.md)
