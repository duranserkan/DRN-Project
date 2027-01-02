# Repository Profile - DRN-Project

> Public repository facts only. Rebuild when porting. Follow [confidentiality](skills/basic-security-checklist/SKILL.md#confidentiality).

## Snapshot

| Aspect | Detail |
|---|---|
| Type | .NET 11 framework + DDD reference app |
| Architecture | Domain -> Infrastructure/Application -> Hosted |
| Frontend | Razor Pages, htmx, Bootstrap 5, Vite, TypeScript 7.1 via tsrs |
| Testing | DTT locally, sequential backend suites in CI |

## Layout

`DRN.slnx` groups flat folders. See `docs/solution-structure.md`, `docs/quick-start.md`, `Sample.Hosted/README.md` and module `README.md` + `RELEASE-NOTES.md`. Root README links guides but lists only its own sections in the TOC.

| Area | Paths |
|---|---|
| Framework | `DRN.Framework.*` |
| Nexus | `DRN.Nexus.<Layer>` projects and root namespaces, host `DRN.Nexus.Hosted/` |
| Reference app | `Sample.*`, host `Sample.Hosted/` |
| Tests | `DRN.Test.*`, `DRN.MultiApp.Testing` |
| Infrastructure | `Docker/`, `docker-compose.yml`, `docker-compose.dcproj` |
| Agent and CI | `.agent/`, `.github/workflows/`, `.github/actions/` |
| Docs | `README.md`, `ROADMAP.md`, `SECURITY.md`, `NOTICE.md`, `docs/` |

Tooling targets `net10.0` (`Hosting.Generators`, `SharedKernel.Analyzers/CodeFixes`). Apps target `net11.0`. Accessor maps: `Helpers/AccessorDeclarations.cs`.

## Skill Routing

- Framework: `overview-drn-framework`, `drn-roslyn` for diagnostics, `.editorconfig` and conventions, then relevant `drn-*`.
- [Exception helpers](skills/drn-sharedkernel/SKILL.md#choosing-an-exception)
- Testing: `drn-testing` before generic `test-*`.
- Frontend: [loader](workflows/load-skills-frontend.md) and [UI patterns](../Sample.Hosted/README.md#ui-patterns). Hosted accessors: `drn-hosting`.
- Package docs: `.agent/workflows/documentation.md`.

### Custom Workflow Routes

- Use [`/data-classification`](workflows/data-classification.md) for new catalogs, rule changes or classification configuration changes. Load `drn-roslyn`, `drn-utils`, `drn-sharedkernel`, `drn-testing`.

### Framework Skills

- Full set: `overview-drn-framework`, `drn-roslyn`, `drn-sharedkernel`, `drn-entityframework`, `drn-domain-design`, `drn-utils`, `drn-hosting`, `drn-testing`, `drn-buildwww-libraries`, `drn-buildwww-packages`, `drn-buildwww-vite`, `drn-buildwww-react`.
- Overview set: `overview-drn-framework`.
- Testing set: `drn-testing`.

See [missing skill handling](workflows/update-execute.md#skill-discovery-and-custom-routes).

## Documentation Modules

Default `/documentation` scope: `DRN.Framework.SharedKernel`, `DRN.Framework.Utils`, `DRN.Framework.EntityFramework`, `DRN.Framework.Hosting`, `DRN.Framework.Testing`, `DRN.Framework.Jobs`, `DRN.Framework.MassTransit`.

`/optimize docs` and `/optimize all` cover these modules' READMEs/release notes, root docs, Quick Start, Solution Structure, and Sample guide.

## Commands

Keep `AGENTS.md` gates. Run backend suites in order after one build. Playwright uses one standalone `DRN.Test.BrowserHost` outside those suites.

```bash
dotnet build DRN.slnx
dotnet run --project DRN.Test.Unit/DRN.Test.Unit.csproj
dotnet run --project DRN.Test.Analyzer/DRN.Test.Analyzer.csproj
dotnet run --project DRN.Test.Integration/DRN.Test.Integration.csproj
```

## Conventions

- In C# code and tests, prefer small `readonly record struct` values or named classes over tuples and anonymous objects. Check [allocation costs](skills/basic-agentic-development/SKILL.md#allocations-and-stable-lookups) at call sites.

Sample/Nexus require unique confirmed email (phone opt-in). `AddDrnEntityFrameworkStores<TContext>()` protects MFA secrets. First password setup uses a link (Sample) or code (Nexus). Sample grants `SystemAdmin` once per DB on MFA login by `Identity:InitialSystemAdminEmail` (default only with local Mailpit). Mailpit SMTP/UI ports are Sample 6025/6825, Nexus 7025/7825.

- Respect `.editorconfig` (`utf-8`, `lf`, final newline, trim trailing whitespace, `dotnet_style_namespace_match_folder = true`, `IDE0130`/`IDE0028`/`IDE0037` warnings) and `Directory.Build.props` (`TreatWarningsAsErrors=true`, `EnforceCodeStyleInBuild=true`).
- Apply the [convention exception rule](../AGENTS.md#convention-exceptions) to deviations, enforcement changes and downgrades.
- DI/config: use DRN attributes, not manual duplicates (`overview-drn-framework`, `drn-utils`).
- `DRN.Framework.SharedKernel/CONVENTIONS.md` owns DDD layers, multipart org aliases, optional modules, and root namespaces. Infer context destinations from the owner folder.
- Identity/contracts: require explicit `NexusAppSettings:AppId` and `AppInstanceId` everywhere (`0` is valid). Use Source-Known IDs for domain entities. `SampleUser` and `NexusUser` keep Identity's generated GUID strings. Email addresses are login names and cannot be new account IDs. Contract DTOs derive from `Dto` and map via `SourceKnownEntity.ToDto()`. Public HTTP endpoints use `*Request`/`*Response` with `Guid` IDs, never `Dto` or entities (`drn-sharedkernel`, `drn-utils`).
- Follow [identifier traceability](../AGENTS.md#identifier-traceability) for Source-Known IDs, database keys and account, tenant and correlation fields. Apply `[Sensitive]` or `[Personal]` to identifiers only when a documented confidentiality requirement applies. Evaluate `[IgnoreLog]` separately based on getter safety, cost, side effects and diagnostic value. It skips the getter during property capture without waiving classification checks. Keep `[JsonIgnore]` boundaries. Use the loaded account or unambiguous authenticated subject for `UserId`. `IdentityAuditUserId` retains the first verified audit ID per scope. Never substitute submitted values, requery solely for logging or duplicate an audit.
- For queued Identity mail, join `OriginCorrelationId` to the request's `CorrelationId` and preserve the worker scope ID. See [ID logging examples](skills/drn-utils/SKILL.md#scoped-logging-and-classification).
- [Runtime access](skills/basic-agentic-development/SKILL.md#runtime-access) applies to code and tests.
- Hosting: `drn-hosting` owns typed roots, `ConfigureEndpointCollection`, `ConfigureIdentityOptions`, automatic Razor detection, static-file headers, and `robots.txt` revalidation.
- Logging: use `IScopedLog` for request/operation diagnostics and `ILogger` for bootstrap, scope flushing, or audits (`AuthAuditLogging`). Avoid duplicating request logs in audits. Apps own dynamic classification, with no backend name-based redaction fallback.
- Testing: `DrnTestContextUnit` in `DRN.Test.Unit`, `DrnTestContext` for integration. Reusable hosts go in `DRN.Test.Utils`, outside MTP executables. Preserve production invariants. Prefer shared PostgreSQL. See `DRN.Test.Integration/Helpers` (`PrivatePostgresDatabase`, `InitialSetupDatabase`).
- Frontend: `Sample.Hosted/buildwww/` builds to `wwwroot/`. See [assets](../Sample.Hosted/README.md#frontend-assets) for selective builds, nonce fixtures and restarts. Use `window.DRN`. Preserve `DRN`, `Drn*` and `DRN.Framework.*`. `app/ts/behaviors/{layout,home,test}/` feed `*Behaviors.ts` with declarative data and idempotent mounting.
- Sample dev tools: require completed MFA. Swagger and HTMX test pages allow signed-in users in Development and require `SystemAdmin` or the matching boolean claim elsewhere. Use `[DeveloperExceptionPreview]` and `DeveloperExceptionAccess.AllowsAsync`. Swagger defaults to Development.
- API errors: Sample/Nexus set `/Api` for unmatched API routes. Sample enables `DrnApiErrorOptions.HandleHtmxRequests`. Preserve browser account isolation and separate `requestId`/`clientErrorId`.
- Git: GitFlow (`develop` squash merge, `master` merge commit). Tags: `release/v*.*.*` or `release/v*.*.*-previewNNN`.
- Security: require CSP nonces, CSRF, input validation, SHA-pinned third-party Actions (with version comments and tag alignment), and digest-pinned container bases. Align SDK/runtime distros and `DOTNET_RUNTIME_VERSION` with `RuntimeFrameworkVersion`.
- CI (`overview-github-actions`) requires [dependency checks](../CONTRIBUTING.md#dependency-licenses), [lint and CodeQL](../docs/portable-ci.md#ci-analysis) and `pr-gatekeeper` on `develop`/`master`. Secretless PRs use `base.sha` at root, source in `src` and timeouts. CODEOWNERS protects itself, workflows, actions and policy.
- Releases require live tag commit == protected HEAD, CodeQL packages by ID, consumer checks, provenance, NuGet, frontend and Docker SBOM attestations, digest scans, immutable promotion and cleanup. Follow [signed recovery](../docs/verify-published-nuget-packages.md#recover-a-partial-publication).
- CodeRabbit applies `AGENTS.md` and DiSCOS repository-wide.
- [CI allowlists](../.github/actions/ci-settings/repository.json) select and order packages, images and suites. See [porting](../docs/portable-ci.md). [Handoffs](workflows/_shared/status-lifecycle.md) stay in `.agent/temp/`.

## Frontend Test Scope

See [Frontend tests](../Sample.Hosted/README.md#frontend-tests) for browser coverage, CI gates, pins and commands. [Sync UI changes](workflows/load-skills-frontend.md#keep-browser-checks-in-sync).

## DRN Framework Source Overlay

### Source Map

| Contract | Owner | Agent guidance |
|---|---|---|
| Identity, aggregates, repositories, conventions, diagnostics | `DRN.Framework.SharedKernel/README.md`, `DRN.Framework.SharedKernel/CONVENTIONS.md`, `DRN.Framework.SharedKernel/CONVENTION-DIAGNOSTICS.md`, `DRN.Framework.SharedKernel/SCAFFOLDING.md`, `DRN.Framework.EntityFramework/README.md` | `drn-roslyn`, `drn-sharedkernel`, `drn-domain-design`, `drn-entityframework` |
| Configuration, data paths, cancellation, ID/time utilities, events | `DRN.Framework.Utils/README.md` | `drn-utils`, `overview-drn-framework` |
| Classification, capture limits, exemptions | `DRN.Framework.Utils/Logging/Diagnostics/README.md`, `DRN.Framework.Utils/Logging/Diagnostics/data-classification-rules.json` | `drn-roslyn`, `drn-utils`, `drn-sharedkernel`, `drn-testing` |
| Hosting, SourceKnown policy enforcement, MFA, Razor and assets | `DRN.Framework.Hosting/README.md` | `drn-hosting`, `drn-roslyn`, `frontend-razor`, relevant `drn-buildwww-*` |
| Server capture of browser error reports | `DRN.Framework.Hosting/README.md` (Browser Error Reports) | `drn-hosting` |
| Test contexts, application factories, ownership | `DRN.Framework.Testing/README.md` | `drn-testing` |
| Browser errors, notifications, developer access | `Sample.Hosted/README.md`, `Sample.Hosted/buildwww/types/drnProblem.types.ts`, `drnNotifications.types.ts` | `drn-buildwww-libraries` |

### Documentation Sync

Document public usage, behavior, and configuration in READMEs, with concise migration notes in release notes. For shared changes, update owning READMEs and skills, assess release notes, align browser declarations with Sample, check names/defaults/examples for drift, and run `git diff --check`.

### Release Notes

Follow [basic-documentation](skills/basic-documentation/SKILL.md#release-notesmd) for triggers. Describe net consumer impact since `release/v0.10.0` in final form while preserving published history. Coordinated releases add the version to every Documentation Modules package with concise alignment wording (e.g., `Dependencies upgraded to dotnet 10.0.11`).

NuGet packing (`Directory.Build.targets`) extracts the first `## Version X.Y.Z` section until the next version or `---` footer, plus canonical DiSC OS attribution and bold signature. Missing versions or >35,000 chars fail packing. Packed files retain full history, prefix (`Not every version includes changes, features or bug fixes. This project can increment version to keep consistency with other DRN.Framework projects.`), and footer (`Documented with the assistance of [DiSC OS](https://github.com/duranserkan/DRN-Project/blob/develop/.agent/rules/DiSCOS.md)` / `**Semper Progressivus: Always Progressive**`). Use `### Breaking Changes`, `### New Features`, `### Changed`, and `### Bug Fixes`, omitting empty sections.
