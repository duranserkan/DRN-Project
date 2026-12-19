# Repository Profile - DRN-Project

> Local overlay for `AGENTS.md` and `.agent/rules/DiSCOS.md`. Rebuild when porting. Workflow history lives in `.agent/temp/`.

## Snapshot

| Aspect | Detail |
|---|---|
| Type | .NET 11 framework + DDD reference app |
| Architecture | Domain -> Infrastructure/Application -> Hosted |
| Frontend | Razor Pages, htmx, Bootstrap 5, Vite |
| Testing | DTT: unit, analyzer, then integration |

## Layout

Flat folders grouped by `DRN.slnx` (roles: `docs/solution-structure.md`, setup/commands: `docs/quick-start.md`, host/frontend: `Sample.Hosted/README.md`, packages: module `README.md` + `RELEASE-NOTES.md`). Root README links standalone guides and its TOC links only its own sections.

| Area | Paths |
|---|---|
| Framework | `DRN.Framework.*` |
| Nexus | `DRN.Nexus.<Layer>` projects and root namespaces, host `DRN.Nexus.Hosted/` |
| Reference app | `Sample.*`, host `Sample.Hosted/` |
| Tests | `DRN.Test.*` and support library `DRN.MultiApp.Testing` |
| Infrastructure | `Docker/`, `docker-compose.yml`, `docker-compose.dcproj` |
| Agent and CI | `.agent/`, `.github/workflows/`, `.github/actions/` |
| Docs | `README.md`, `ROADMAP.md`, `SECURITY.md`, `NOTICE.md`, `docs/` |

Tooling targets `net10.0` (`Hosting.Generators`, `SharedKernel.Analyzers/CodeFixes`). Apps target `net11.0`. Accessor maps: `Helpers/AccessorDeclarations.cs`.

## Skill Routing

- Framework: `overview-drn-framework`, `drn-roslyn` for diagnostics, `.editorconfig` and conventions, then relevant `drn-*`.
- [Exception helpers](skills/drn-sharedkernel/SKILL.md#choosing-an-exception)
- Testing: `drn-testing` before generic `test-*`.
- Frontend: relevant `drn-buildwww-*` and `frontend-razor`. DRN hosted accessors: `drn-hosting`.
- Package docs: `.agent/workflows/documentation.md`.

### Custom Workflow Routes

- [`/data-classification`](workflows/data-classification.md) for rule changes. Load `drn-roslyn`, `drn-utils`, `drn-sharedkernel`, `drn-testing`.

### Framework Skills

- Full DRN load set: `overview-drn-framework`, `drn-roslyn`, `drn-sharedkernel`, `drn-entityframework`, `drn-domain-design`, `drn-utils`, `drn-hosting`, `drn-testing`, `drn-buildwww-libraries`, `drn-buildwww-packages`, `drn-buildwww-vite`, `drn-buildwww-react`.
- Overview set: `overview-drn-framework`.
- Testing set: `drn-testing`.

See [missing skill handling](workflows/update-execute.md#skill-discovery-and-custom-routes).

## Documentation Modules

Default `/documentation` scope: `DRN.Framework.SharedKernel`, `DRN.Framework.Utils`, `DRN.Framework.EntityFramework`, `DRN.Framework.Hosting`, `DRN.Framework.Testing`, `DRN.Framework.Jobs`, `DRN.Framework.MassTransit`.

`/optimize docs` and `/optimize all` cover these modules' READMEs/release notes, root docs, Quick Start, Solution Structure, and Sample guide.

## Commands

Apply the `AGENTS.md` command gate to `npm` and `dotnet`. Run unit and analyzer tests before integration tests, and run MTP projects individually.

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
- Runtime access: prefer `[UnsafeAccessor]` for compile-time types and reflection only for dynamic types.
- Hosting: `drn-hosting` owns typed roots, `ConfigureEndpointCollection`, `ConfigureIdentityOptions`, automatic Razor detection, static-file headers, and `robots.txt` revalidation.
- Logging: use `IScopedLog` for request/operation diagnostics and `ILogger` for bootstrap, scope flushing, or audits (`AuthAuditLogging`). Avoid duplicating request logs in audits. Apps own dynamic classification, with no backend name-based redaction fallback.
- Testing: use `DrnTestContextUnit` in `DRN.Test.Unit` and `DrnTestContext` in integration tests. Put reusable hosted test programs in `DRN.Test.Utils`, not MTP executables (`drn-testing`). Never weaken production invariants for tests.
- Frontend: `Sample.Hosted/buildwww/` builds to `wwwroot/` ([assets](../Sample.Hosted/README.md#frontend-assets)). Browser APIs use `window.DRN`. Preserve `DRN`, `Drn*`, and `DRN.Framework.*`. `buildwww/app/ts/behaviors/{layout,home,test}/` feed `*Behaviors.ts` entries with declarative data and idempotent mounting (`Sample.Hosted/README.md` owns selective builds, nonce-fixture exceptions, and restart rules).
- Sample dev tools: require completed MFA. Swagger and HTMX test pages allow signed-in users in Development and require `SystemAdmin` or the matching boolean claim elsewhere. Use `[DeveloperExceptionPreview]` and `DeveloperExceptionAccess.AllowsAsync`. Swagger defaults to Development.
- API errors: Sample/Nexus set `/Api` for unmatched API routes. Sample enables `DrnApiErrorOptions.HandleHtmxRequests`. Preserve browser account isolation and separate `requestId`/`clientErrorId`.
- Git: GitFlow (`develop` squash merge, `master` merge commit). Tags: `release/v*.*.*` or `release/v*.*.*-previewNNN`.
- Security: require CSP nonces, CSRF, input validation, SHA-pinned third-party Actions (with version comments and tag alignment), and digest-pinned container bases. Align SDK/runtime distros and `DOTNET_RUNTIME_VERSION` with `RuntimeFrameworkVersion`.
- PR/Release CI (`overview-github-actions`): PR workflows run trusted `base.sha` code at root with PR source under `src`, stay secretless with timeouts, and join `pr-gatekeeper` (required with CodeQL on `develop`/`master`). `.github/CODEOWNERS` owns itself, workflows, and composite actions. Releases verify tag commit == protected branch HEAD, consume CodeQL NuGet packages by artifact ID, verify NuGet.org signatures before stripping `.signature.p7s` for GitHub attestation, scan staged Docker digests with a digest-pinned scanner, attest provenance and SPDX 2.3 SBOMs, promote scanned digests, and clean `staged-*` tags.
- CodeRabbit loads `AGENTS.md` and DiSCOS via `knowledge_base.code_guidelines.filePatterns`.
- Workflow artifacts (`.agent/temp/`): `/clarify` -> `CLARIFY-*`, `/answer` -> reviewed CLARIFY or approved `clarified` -> `DEVELOP-*`, `/develop` -> `WALKTHROUGH-*`, linked from system plans.

## Frontend Test Scope

`Sample.Hosted/README.md` (Frontend tests) owns frontend CI gates, the pinned Microsoft Playwright image, coverage, and commands. Master and verified release tags supply LCOV and built assets for combined Sonar analysis, Playwright, and hosted integration tests.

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
