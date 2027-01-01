---
name: drn-buildwww-vite
description: "DRN Vite runtime and domain builds, TypeScript config, type ownership, and frontend tests."
last-updated: 2027-01-01
difficulty: intermediate
---

# DRN buildwww And Vite

Frontend build system using Vite and TypeScript for repositories declaring the DRN `buildwww` convention. Resolve the frontend package root through the repository profile. Source lives under `buildwww/` and served output under `wwwroot/`.

## Directory Structure

| Path | Purpose |
|---|---|
| `buildwww/app/ts/`, `buildwww/app/css/` | Application modules and styles |
| `buildwww/lib/` | htmx, Bootstrap, and React adapters |
| `buildwww/types/` | Shared contracts and ambient declarations |
| `vite.config.ts`, `vite.config.plugin.ts` | Build targets and asset plugins |
| `tsconfig.json`, `tsconfig.tests.json` | TypeScript scope, aliases, and test compiler config |
| `package.json`, `package-lock.json` | Commands and pinned dependencies |

## Vite Configuration

Follow [package imports](../drn-buildwww-packages/SKILL.md#package-imports) when choosing dependency paths. Verify stylesheet resolution before migrating existing Sass imports.

### Stylesheet Conventions

- Use plain CSS for site styles, including overrides targeting rendered Bootstrap components.
- Use CSS for Tailwind styles in React islands (`@reference` and `@apply` belong in the [React CSS pipeline](../drn-buildwww-react/SKILL.md#css-strategy)).
- Use SCSS to [customize the Bootstrap build](../drn-buildwww-libraries/SKILL.md#bootstrap-customization) (Sass variables and component imports).

### Multi-Build Setup And Precompression

- Declare each Razor entry once in its target's `razorEntries` in `vite.config.ts`. Use it for both Vite input and Brotli-only eligibility. Verify corresponding Razor references and the unused-code check's entry list.
- Keep `BUILD_TYPE` groups and single targets on the same configuration path. Retain independent output directories, fresh plugins per target and the CLI build lock. Propagate the project root and write and cleanup settings to grouped builds.
- Reproduce production chunks for hosted browser coverage with hidden maps, no disk writes and no precompression. Compare decoded bytes before mapping. Use explicit file extensions in relative runtime imports reachable from the Node coverage merge.
- Wrap mixed-entry classic scripts in strict IIFEs to isolate bindings. Reject module edges that cannot execute in a classic script. Single named entries such as React may emit native IIFE output. Strip HTMX's direct `eval` call from the shipped HTMX bundle for strict CSP compatibility.
- Full and targeted builds record a 44-character Base64 SHA-256 `hash` of uncompressed bytes in `.vite/manifest.json` and emit a Brotli quality-11 `.br` sidecar when smaller. Remove uncompressed originals (`brotliOnly: true`) only for verified Razor-managed entries that are not referenced by emitted bundles. Deploy all emitted assets with their `.vite/manifest.json` files (no symlinks below web root).
- Define application path aliases in `tsconfig.json` (`compilerOptions.paths`, such as `@ts/*` and `@/*`) and enable `resolve.tsconfigPaths` in Vite so every target resolves the same mappings.

### Build Commands

Builds, formatting, linting, and type checking invoked through `npm` require explicit execution permission under `AGENTS.md`. The full `build` script runs `check` (formatting, type-aware JS/TS linting, stylesheet linting, type checking, and advisory unused-export reporting) before emitting runtime and behavior bundles. Targeted `build:*` scripts skip `check`. The package manifest owns exact script names.

## Entry Points

Runtime targets emit hashed assets and `.vite/manifest.json` under `wwwroot/` (`app/`, `appPostload/`, `lib/{htmx,bootstrap,react}/`). Domain behavior targets emit under `wwwroot/behaviors/<domain>/`.

- Keep domain behavior modules grouped under `buildwww/app/ts/behaviors/<domain>/` (for example `layout`, `home`, or feature areas). Each entry imports only its domain modules and calls existing `window.DRN` and Bootstrap APIs rather than bundling runtime implementations.
- `appPreload.ts` loads early before page content (theme setup, cookie checks, early `DRN.App` and `DRN.React` stub).
- `appPostload.ts` loads in the global shell `<head>`, installing application-wide event listeners and deferring DOM-dependent work.
- Global layout behaviors load in the shared shell after runtime bundles. Page- or area-specific behavior bundles load only from the owning page's Razor `@section Scripts`.
- Leave initial polling to [DrnOnmount](../drn-buildwww-libraries/SKILL.md#onmount-wrapper). Keep behavior entries import-only when registrations own initialization.
- Registration must tolerate repeated execution and late completion after HTMX swap events. Deploy changed assets and hidden `.vite/manifest.json` files together, restart the host to refresh manifest/SRI caches, and retain prior hashed assets for in-flight pages.

### Using Built Assets In Razor

```razor
<script src="buildwww/app/ts/appPreload.ts"></script>
<link href="buildwww/app/css/app.css" rel="stylesheet" />
<link href="buildwww/lib/bootstrap/bootstrap.scss" rel="stylesheet" />
<script src="buildwww/lib/htmx/htmxBundle.ts"></script>
<script src="buildwww/lib/bootstrap/bootstrapBundle.ts"></script>
<script src="buildwww/app/ts/appPostload.ts"></script>
<script src="buildwww/lib/react/reactBundle.tsx"></script>
<script src="buildwww/app/ts/layoutBehaviors.ts"></script>
```

DRN Hosting TagHelpers resolve source paths through `.vite/manifest.json`, emitting content-hashed `wwwroot` paths with SRI and `Request.PathBase`. Use `base: './'` in Vite so generated CSS and asset references resolve relative to their output directory under any proxy prefix. Keep manually authored static assets application-relative with `@Url.Content("~/...")`. Both full and HTMX Razor layouts must render `@section Scripts`.

## Type Ownership

### Source Language

- Apply the [capability check](../../workflows/load-skills-frontend.md#capability-check) before choosing a source language.
- Use TypeScript 7.1 for project-owned frontend source, tests, fixtures and executable tooling configs. Follow the [repository baseline](../../repository-profile.md#snapshot) and [checker version guidance](../drn-buildwww-packages/SKILL.md#build--dev-tooling). Use `.tsx` for JSX. Include tooling configs in the owning TypeScript project.
- Keep the language version separate from the browser target. Preserve `ES2025`, bundler resolution and isolated modules for Vite. Keep `erasableSyntaxOnly` and `noUncheckedSideEffectImports` enabled. Use erasable types and resolve side-effect imports through the owning module or asset declarations.
- Enable `noUnusedLocals`, `noUnusedParameters` and `noImplicitReturns`. Set `allowUnreachableCode` and `allowUnusedLabels` to false. Remove unused declarations. Prefix a required, intentionally unused callback parameter with `_`. Make fallbacks explicit when a function returns a value on some paths.
- Keep strict checks, including `noUncheckedIndexedAccess` and `exactOptionalPropertyTypes`. Narrow unknown input and check missing lookups before use. Model required state explicitly. Use `satisfies Record<...>` for exhaustive maps keyed by a union.
- Use JavaScript only when a tool or runtime requires it, or when a fixture specifically tests JavaScript behavior. Record the concrete reason in the change description. Generated bundles and vendored files are excluded.

### Local Import Paths And Contracts

| Reference | Convention | Example |
|---|---|---|
| Type from sibling module | Extensionless relative path | `import type { DrnNotification } from './drnNotifications.types'` |
| Type from another directory under `buildwww/app/ts/` | Extensionless `@ts/` alias | `typeof import('@ts/drn/drnCookieManager')` |
| Shared contract in `buildwww/types/` from outside | Extensionless `@/types/` alias | `import type { IDrnDiagnostics } from '@/types/drnDiagnostics.types'` |
| Local runtime dependency | Relative path with file extension (Vite + Node compatible) | `import drnUtils from './drnUtils.ts'` |

- Prefer `buildwww/types/*.types.ts` for shared browser contracts and `import type` for type-only consumers.
- Prefix service and browser API contracts with `I` (`IDrnProblem`, `IDrnReact`). Use plain names for data shapes and options (`DrnProblem`, `ReactMountOptions`).
- Reserve `.d.ts` for ambient declarations (`global.d.ts` owning `window.DRN`) and untyped JS modules.

## Frontend Test Organization

- For [complex flows](../test-integration/SKILL.md#complex-application-flows), use hosted Playwright for critical UI journeys and browser effects. Use [DRN integration tests](../drn-testing/SKILL.md#dtt-principles-and-test-selection) for Razor responses, policies and flows fully proven by hosted requests and server state.
- [Consolidate](../test-unit/SKILL.md#consolidation) across Vitest, isolated Playwright and hosted tests. Only Vitest supplies function and branch counts. Keep required browser scenarios and exercise client behavior in a browser when it depends on the rendered app.
- Follow the [hosted suite's coverage rules](../../repository-profile.md#frontend-test-scope). Declare required requests. Mark a scenario complete only after performing the action and asserting its visible result. For example, correct a rejected edit, save it and verify the change after reload.
- For account switches, warm and verify the browser cache before switching cookies in the same context. A forced network request only tests server access.
- Apply [UI checks](../basic-code-review/SKILL.md#ui-accessibility) and [keep browser checks in sync](../../workflows/load-skills-frontend.md#keep-browser-checks-in-sync). Use Vitest for pure decisions. Keep Vite fixtures small for controlled inputs such as malformed islands, competing responses and teardown races.
- Load application UI through the host with its built assets. Avoid importing partials with `?raw`, substituting server values or copying application shells. Check the real mount, disposal and focus behavior on repeat visits. Wait for visible outcomes or request completion. Avoid sleeps and selectors tied to utility classes.
- Place product tests in `buildwww/tests/unit/<module>/*.test.ts`. Keep infrastructure tests beside their runner, reporter, coverage collector or fixture. Exercise new production `.tsx` modules in Vitest so source lines appear in LCOV coverage.
- Prefer test-local state and native teardown. Use `unit/browserGlobals.ts` for browser globals in sequential Vitest cases. Register cleanup before setup can throw. Reset modules before dynamic imports when evaluation installs listeners or retains mutable state. Check isolated test copies when adding a fixture dependency.
- Share browser mechanics only when the expected requests and outcomes match. Keep hosted credentials and session setup out of navigation helpers. Preserve explicit destinations, keyboard activation, focus checks and completion evidence at the call site.
- Place isolated Vite browser fixture specs in `buildwww/tests/browser/*.spec.ts` and hosted app E2E specs in `buildwww/tests/hosted/*.spec.ts`, using TypeScript for fixtures.
- Include test files and Vitest/Playwright configs in `tsconfig.tests.json` (with Node types) so `type-check` checks tests as well. Document intentional invalid inputs with scoped `@ts-expect-error` comments.
- Running tests or type checks requires explicit execution permission under `AGENTS.md`.

## Related Skills

- [buildwww packages](../drn-buildwww-packages/SKILL.md)
- [buildwww libraries](../drn-buildwww-libraries/SKILL.md)
- [buildwww React islands](../drn-buildwww-react/SKILL.md)
- [Razor frontend](../frontend-razor/SKILL.md)
- [DDD architecture](../overview-ddd-architecture/SKILL.md)
