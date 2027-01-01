---
name: test-unit
description: Use for isolated tests of logic, branches, wiring and validation, or when consolidating coverage across unit, integration and browser suites.
last-updated: 2027-01-01
difficulty: basic
---

# Unit Testing

Load the repository profile first. Apply its testing skill for custom attributes and contexts before this generic guide.

## Attribute Choice

- Use the framework's simple test attribute for tests without inline data.
- Use parameterized tests for repeated behavior with multiple rows.
- Use member/class data when row setup is too large for inline attributes.
- Request fixture/context parameters only when the test needs DI, configuration, data files, or service validation.

## Unit Scope

Good unit targets:

- pure domain invariants and value logic
- utilities and deterministic branching
- service behavior where collaborators can be mocked honestly
- validation, mapping, formatting, and parsing
- DI/service registration checks that do not need external infrastructure

Prefer integration tests when persistence, SQL, interceptors, middleware, auth, serialization boundaries, or real transport behavior matter.

## Consolidation

Before adding a case, compare preconditions, action, observable result and failure mode across suites. Ask which regression would escape if the case disappeared. Shared setup alone does not make tests duplicates.

- Extend the existing test that can prove the outcome. Combine steps toward one user goal with clear checkpoints. Split independent failures when an earlier failure would hide later results.
- Use named data rows for the same steps and assertions with different inputs. Keep distinct boundary values, permissions, recovery paths and [decision pairs](#composed-decisions). Avoid branching test bodies.
- A hosted browser or app integration test may absorb a frontend unit or fixture case when it exercises the same behavior more clearly with less maintenance. Keep controlled races and rare branches where they are reproducible. Preserve [hosted proof for complex flows](../test-integration/SKILL.md#complex-application-flows).
- Before removing overlap, trace every unique assertion to its surviving test. Check test selection, required scenarios and coverage gates. For example, a server denial and a browser refusing to reuse cached private content catch different regressions.

## Composed Decisions

Use modified condition/decision coverage (MC/DC) when each condition must independently affect a decision. Pair fixtures that change only the target condition and flip the result. For a simple AND, hold the other conditions true. For a simple OR, hold them false. For mixed expressions, verify each pair against the full expression. Keep a positive full-expression fixture and assert exact outputs or membership. Add broader combinations only for distinct interactions. Apply this to authorization, validation, feature gates, and query filters.

## Service Validation

Use the repository's DI container and validation helpers when available. Prove the graph composes and scoped/singleton rules hold. Keep behavior tests separate.

## Verification

Follow the [diagnostic suppression guidance](../basic-code-review/SKILL.md#diagnostic-suppressions).

Run unit tests only when user and repository instructions allow execution. Use the profile command or discover the narrowest unit-test project or package script.

## Related

- [test-integration](../test-integration/SKILL.md)
- [basic-code-review](../basic-code-review/SKILL.md)
