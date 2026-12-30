---
description: Select frontend skills for UI consistency, accessibility, implementation and tests.
---

# Frontend Skill Loader

Read the repository profile and [UI checks](../skills/basic-code-review/SKILL.md#ui-accessibility). Identify the owning layout or component, related screens, style sources and tests. For app-wide work, map distinct shells, roles and interaction states before selecting examples.

Select only the sections that match the repository and task. Use the profile's frontend guide for project-specific conventions.

## Keep browser checks in sync

For changes to content, routes, access, templates, components, styles or behavior, follow each changed contract to its rendered consumers. Identify the owning browser cases before editing. Include shared shells, narrow screens, keyboard use, error recovery and partial navigation where affected.

- Change the relevant assertions with the UI, or point to existing assertions that still prove the outcome. Check names, descriptions, focus and destinations after interaction. Avoid freezing unrelated wording or generated IDs.
- Exercise application markup through its renderer. Use the running application for request state, authorization, validation and server responses. Keep a synthetic fixture only for a controlled condition or generic behavior. State why it needs isolation. Preserve its unique assertions when moving coverage.
- Reconcile added, renamed or removed pages and selectors with the framework's route inventory and executable browser checks. Include areas and environment-specific access. Require a reason and alternate evidence for each exclusion. A redirect or denied request alone cannot establish a successful protected render.
- Distinguish a smoke check from a completed journey. Verify required tests were selected and passed. If execution is restricted, report the missing evidence. Keep credentials, personal data and sensitive failure output out of diagnostics.

## Capability check

Before writing or extending browser code, state the required interaction and show where existing behavior falls short. Check removal, semantic HTML and browser APIs, CSS and utilities, bundled component defaults and attributes, navigation or swap features, repository patterns, then installed dependency APIs. Verify actual versions, shipped components, browser support and consumers. Cite source or a reproducible case for each remaining gap.

Keep only the missing behavior. Compare listeners, state, DOM scans and shipped code before and after. Remove stale hooks and imports. Preserve security, keyboard and touch access, dismissal, reflow and cleanup across repeated navigation. Distinguish source size from measured bundle or runtime results. Apply the same check during review.

## DRN buildwww

Only when declared by the profile or requested, read `overview-drn-framework` first, then the relevant skills below.

For changes to frontend code, tests, fixtures, or tooling configuration, apply the [source language policy](../skills/drn-buildwww-vite/SKILL.md#source-language) and verify the justification for any JavaScript exception.

For stylesheet changes, follow the [stylesheet conventions](../skills/drn-buildwww-vite/SKILL.md#stylesheet-conventions) for the affected bundle.

1. [Libraries and lifecycle](../skills/drn-buildwww-libraries/SKILL.md)
2. [Package changes](../skills/drn-buildwww-packages/SKILL.md)
3. [Builds and frontend tests](../skills/drn-buildwww-vite/SKILL.md)
4. [React islands](../skills/drn-buildwww-react/SKILL.md)

## Razor

Read [Razor UI patterns](../skills/frontend-razor/SKILL.md#shared-ui-patterns) for layouts, forms, navigation and partial rendering.
