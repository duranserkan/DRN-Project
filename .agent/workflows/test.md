---
description: Add tests for staged changes or a described task using repository conventions
---

> See also: [Operating Model](./_shared/workflow-operating-model.md)
> Do not run tests unless the user or profile explicitly allows that execution scope through the shared Command Execution Authorization Gate.

## 1. Startup

Run the shared Startup Gate once. Load only needed testing skills.

## 2. Scope

- **No arguments**: inspect staged changes with `git diff --cached`. If empty, report and stop.
- **Task/description**: map source files from keywords or git history. Read minimal context.
- **Mutation boundary**: add or update tests only. If source changes are required for meaningful tests, report why and wait for approval.

## 3. Guidance

Load profile-specific rules before generic test skills:
- Read `.agent/repository-profile.md`.
- Load the profile's testing set, then only classifier-relevant test skills for narrow tasks.
- Apply the skill index's [Selection Rules](../skills/overview-skill-index/SKILL.md#selection-rules), including exclusions and missing guidance.
- Use [load-skills-test](./load-skills-test.md) for broad testing coverage.
- Load performance guidance only when the user asks for performance coverage.

## 4. Classify

| Change | Test type |
|---|---|
| Deterministic business rule, utility, branch | Unit |
| Service wiring without external dependencies | Unit or component |
| Persistence, repository, ORM, SQL, concurrency | DB integration |
| Endpoint, controller, auth, middleware, serialization | API integration |
| [Complex application flows](../skills/test-integration/SKILL.md#complex-application-flows) | Hosted browser or integration test through the application's test host |
| Server-rendered pages, route metadata, forms and responses | [Web host integration](../skills/test-integration/SKILL.md#server-rendered-pages) using the profile's testing helpers |
| UI state, navigation, accessibility and critical journeys | Follow the [frontend synchronization check](load-skills-frontend.md#keep-browser-checks-in-sync). |
| Bug fix | Regression test at affected layer |
| Performance-sensitive path | Benchmark only on explicit request |

Use framework attributes and contexts only when the profile or testing skills declare them.

## 5. Plan

- Apply [consolidation](../skills/test-unit/SKILL.md#consolidation) across suites. Identify the regression each new case catches. Extend the existing owner where possible.
- For UI regressions, reproduce the relevant viewport, input method and state. Assert the accessible outcome and recovery. Pair scans with direct checks of focus, names and reachable actions where relevant.
- For exception migrations, search direct and indirect callers, including service resolution. Use the profile's scope setup. Assert the expected type and verify that private diagnostics stay out of public responses.
- For classification-rule changes, use the profile's maintenance route and shared fixtures. Cover custom matches, preserved built-ins, false positives, invalid files, consumer isolation, and loading/deployment boundaries.
- Prefer in-process DB integration over full API/E2E unless the web stack is under test.
- Check the profile and existing fixtures for [safe container sharing](../skills/test-integration/SKILL.md#isolation). Prefer a compatible default or custom group. Identify what needs separate data, a private database or a dedicated server.
- For staged scope, cite the changed file or diff hunk each test covers.

## 6. Write And Verify

- Follow local test conventions. For merged cases, verify where each use case and edge condition is still asserted.
- If test execution is allowed by the shared gate, run unit tests first. Discover commands from profile, CI, or files.
- If tests are not allowed, perform static verification: reread touched test sections, confirm attributes/contexts match loaded guidance, and report build/test as `not run per repo rule`.
- Run `git diff --check` after edits unless blocked.
- For blocked or skipped verification, use the [Evidence Contract](./_shared/workflow-operating-model.md): Evidence, Impact, Invariant, Recommendation, Confidence, Verification.

## 7. Self-Review

Apply Priority Stack:
- Security: fixtures, generated data, and logs must not leak secrets.
- Correctness: tests assert behavior, not mock plumbing.
- Clarity: tests read clearly without source spelunking.
- Simplicity: fewer tests may cover the behavior only when failure modes stay visible.
- Performance: runtime cost must match signal.

Report residual risk with the Evidence Contract when verification is blocked or incomplete.
