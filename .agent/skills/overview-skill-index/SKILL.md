---
name: overview-skill-index
description: Choose task skills, map work to skill families, find related skills, and update routing after skills change.
last-updated: 2027-01-01
difficulty: basic
---

# Skill Cross-Reference Index

> Portable skill router. Read `.agent/repository-profile.md` first so profile-declared framework or repository overlays can refine generic routing.

## Selection Rules

1. Load the smallest skill set that covers the task. Reuse the existing owner instead of creating another guidance file.
2. Prefer generic `basic-*`, `overview-*`, and `test-*` skills for portable process guidance.
3. Load framework-specific skills only when the repository profile, source code, or user request names that framework.
4. Load generic `frontend-*` skills only when the repository profile or filesystem declares the matching frontend convention.
5. Load DRN-scoped `buildwww` skills only when the repository profile or filesystem declares DRN `buildwww`.
6. Load profile-declared custom workflows and skills before generic fallback when they match the task, route, layer, or slash-command flag.
7. Skip profile `Excluded Skills`. Report missing skills and use profile or convention discovery. `/update` reconciles routes.
8. Follow a related-skill link only when its scope is needed. State which public contract or decision it supports. Verify changed claims against current source and report any unverified boundary.

## By Task

| Task | Skills to Load |
|------|----------------|
| Review a PR, diff, or diagnostic suppression | `basic-code-review` -> `basic-security-checklist` |
| Prepare authorized branches, commits, PRs, or tags | `basic-git-conventions` |
| Write documentation or diagrams | `basic-documentation` -> `basic-documentation-diagrams` |
| Navigate repository | `overview-repository-structure` |
| Review architecture | `overview-ddd-architecture` when DDD applies |
| Modify CI/CD | `overview-github-actions` -> `basic-security-checklist` |
| Add unit tests | repository testing profile -> `test-unit` |
| Review or consolidate test coverage | repository testing profile -> [consolidation](../test-unit/SKILL.md#consolidation) and [complex flows](../test-integration/SKILL.md#complex-application-flows) |
| Add API or DB integration tests | repository testing profile -> `test-integration` |
| Run benchmarks or load tests | `test-performance` |
| UI consistency, UX, accessibility or frontend tests | [UI checks](../basic-code-review/SKILL.md#ui-accessibility) and [frontend loader](../../workflows/load-skills-frontend.md) |
| Add Razor UI, layouts, navigation, or accessors | `frontend-razor` |
| Test Razor Pages | repository testing profile -> `test-integration`, `frontend-razor` and [frontend loader](../../workflows/load-skills-frontend.md) for browser effects |
| Add DRN buildwww package | repository frontend profile -> `drn-buildwww-packages` when DRN `buildwww` applies |
| Modify DRN Vite, TypeScript, or buildwww tests | `drn-buildwww-vite` when DRN `buildwww` applies |
| Add DRN React mounted island | `drn-buildwww-libraries` -> `drn-buildwww-react` when DRN `buildwww` applies |
| Resolve DRN Roslyn warnings, errors, or `.editorconfig` rules | `drn-roslyn` -> `basic-code-review` when DRN applies |
| Work as an AI agent | `basic-agentic-development` |
| Pursue a goal through workflow routing | `/goal` workflow -> profile/custom route or skill overlays -> `basic-agentic-development` |
| Use repository-specific custom behavior | `.agent/repository-profile.md` -> matching `.agent/workflows/<custom>.md` or `.agent/skills/<custom>-*/SKILL.md` |
| Synchronize two sibling repositories or projects | `/sync` -> `basic-agentic-development` -> `basic-code-review` -> `basic-security-checklist` |
| Refresh local agent instructions or loaders from filesystem | `/update` workflow |
| Port `.agent` into a new repository | `/update all` -> full new-repository self-sync -> `/update` verification |

For hosting/API work, combine the profile's hosting skill with `basic-security-checklist` and `test-integration`. For persistence, use the profile's ORM skill and `test-integration`. Apply `overview-drn-*` only when the profile declares DRN conventions.

## Keyword Index

Use broad portable keywords. Apply the profile-scoped terms below only for the matching convention.

| Keyword | Skills |
|---------|--------|
| agentic / ai-agent / editorconfig | `basic-agentic-development`, `basic-code-review` |
| architecture / ddd | `overview-ddd-architecture` |
| ci / github-actions / deployment | `overview-github-actions` |
| documentation / readme / release-notes / mermaid | `basic-documentation`, `basic-documentation-diagrams`, `/documentation` |
| frontend / UX / accessibility / a11y | `basic-code-review` and matching frontend skills |
| razor / razor-ui / accessors | `frontend-razor` |
| git / branch / commit / pr / release-tag | `basic-git-conventions` |
| goal / goal-mode / workflow-routing | `/goal`, profile/custom route overlays, `basic-agentic-development` |
| repository / navigation | `overview-repository-structure` |
| common-parent / sibling-root / cross-repository / drift-sync | `/sync`, `basic-agentic-development`, `basic-code-review`, `basic-security-checklist` |
| new repository / port .agent / self-sync | `/update all`, `.agent/repository-profile.md`, `overview-skill-index` |
| repository-specific / custom workflow / custom skill | `.agent/repository-profile.md`, matching `.agent/workflows/<custom>.md`, matching `.agent/skills/<custom>-*/SKILL.md` |
| security / warnings / suppressions | `basic-security-checklist`, `basic-code-review` |
| testing / unit / integration / performance | `test-unit`, `test-integration`, `test-performance` |

### Profile-Scoped Keywords

Use these terms only when the repository profile declares the matching framework, package, or frontend convention.

| Keyword | Skills / Next Hop |
|---------|-------------------|
| roslyn / analyzer / warnings / errors / code-fix / scaffolding / conventions | `drn-roslyn`, `basic-code-review` |
| data-classification / sensitive / personal / redaction | `drn-roslyn`, `drn-utils`, `drn-sharedkernel`, `drn-testing`. Follow the profile's `/data-classification` route for new catalogs and changes to classification rules or configuration. |
| aggregate / entity / source-known / source-known-id / entity-type | `drn-domain-design`, `drn-sharedkernel`, `drn-roslyn` |
| domain-service / source-known-service / to-dto / contract-message | `drn-domain-design`, `drn-sharedkernel`, `drn-roslyn` |
| entity-date-filter / created-after / created-before / tick-boundary | `drn-utils`, `drn-testing` |
| repository / pagination / dto | `drn-domain-design`, `drn-sharedkernel`, `drn-entityframework` |
| cancellation / cancellation-scope / repository-cancellation | `drn-utils`, `drn-sharedkernel`, `drn-entityframework` |
| ef-core / migration / prototype-mode / context-options | `drn-entityframework`, `drn-roslyn`, `drn-testing`, `test-integration` |
| testcontainers / postgres / rabbitmq / dtt / mtp | `drn-testing`, `test-integration` |
| frontend / vite / buildwww / typescript / vitest / playwright | `drn-buildwww-vite`, `drn-buildwww-packages` |
| authentication / authorization / mfa / csp / csrf / nonce / hosted-accessors | `drn-hosting`, `drn-roslyn`, `basic-security-checklist`, `drn-buildwww-libraries` |
| exceptions / ScopeProblem / ExceptionFor | [DRN exception selection](../drn-sharedkernel/SKILL.md#choosing-an-exception), `drn-utils` for request scope, `drn-hosting` for HTTP mapping, `drn-testing` for assertions |
| problem-details / toasts / browser-errors / rate-limit | `drn-hosting`, `drn-buildwww-libraries`, `drn-utils` |
| htmx / bootstrap / rsjs / onmount | `drn-buildwww-libraries`, `drn-buildwww-vite` |
| react / islands / shadow-dom / mount-api / tailwind | `drn-buildwww-react`, `drn-buildwww-packages` |
| background-job / hosted-service | `drn-hosting`, profile-declared framework package docs |
| mass-transit / messaging / rabbitmq | `drn-testing`, profile-declared framework package docs |

## Related Skills

- [overview-repository-structure](../overview-repository-structure/SKILL.md)
- [basic-code-review](../basic-code-review/SKILL.md)
