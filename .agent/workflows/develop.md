---
description: Implement approved DEVELOP artifacts with repository guidance
---

> **Pipeline**: `/clarify` -> `/answer` -> `/develop` (3/3) · [Lifecycle](./_shared/status-lifecycle.md) · [Operating Model](./_shared/workflow-operating-model.md)

## 1. Resolve And Validate

Apply the shared CAD roles as software-construction/design engineer.

Run the Startup Gate once and load only needed skills.

| Input | Action |
|---|---|
| Explicit canonical `DEVELOP-*` | Use it. |
| Explicit `CLARIFY-*` | Check status below. Enter `/answer` at input resolution. Respect handoff gates. |
| None | Select one active, non-superseded DEVELOP artifact. Ask on multiple and route through CAD on none. |
| Inline/generic plan | Stop and require current `DEVELOP-*`. |

Never mutate source without a valid DEVELOP handoff.

| Status | Action |
|---|---|
| `ready-to-develop` | Validate and continue. |
| `implementing` | Revalidate and resume. |
| `implemented-pending-approval` | Verify final state and wait for final user approval. Explicitly authorized corrections re-enter `implementing` after all gates below pass. |
| `clarified` | Run `/answer` handoff generation. |
| `draft-self-reviewed` | Apply the skip gate below. Never implement directly. |
| `draft`, `clarifying`, missing | Return to `/clarify` and `/answer`. |
| `implemented` | Terminal. Require explicit confirmation for a successor. |

### CLARIFY Skip Gate

This gate authorizes only `/answer` handoff generation. Require testable criteria, unambiguous scope, addressed security, no unverified assumption, mitigated accepted assumptions, and explicit or valid workflow-tolerated approval.

### Freshness, Review, Approval

Verify DEVELOP `source`, `source_status`, `source_updated`, and `source_sha256` against the current non-superseded CLARIFY artifact.

Check both approvals, raw source hash, lineage and live inputs before target edits and acceptance. Reconcile prior work on resume. Route drift to its owner. Match final approval to the reviewed outputs and report. Changed results need fresh verification, review, walkthrough and acceptance.

- Missing/newer/mismatched/superseded source: set/report `stale: true` and regenerate through `/answer`.
- `needs_review: true`: run `/review`. Clear only with no unresolved Critical or Major findings.
- `approval_required: true`: apply [CAD scoped authorization](./_shared/status-lifecycle.md#cad-scoped-authorization), obtain explicit approval, or validate a permitted workflow-tolerated record. Always bind current reviewed content before edits.
- Direct `/develop <path>` may approve the reviewed artifact, persisted preview/diff when applicable, bounded scope, and risk. Compute and record the complete shared approval envelope before edits.
- A false approval flag without a current matching envelope blocks.

Security-sensitive, destructive, VCS, failed, unclear, or non-tolerable gates always require explicit human approval. Set `status: implementing` only after all gates pass and before source mutation.

### Completeness

Require:

- Current source metadata. No stale, review, approval, `blocked_on_user: true`, or unverified-assumption blocker.
- Clear scope, requirements, PBIs, dependencies, and testable criteria.
- Implementation Context with files, skills, command authorization, and static verification.
- Lineage Notes when continuing prior work.
- Lens/tradeoff traceability in criteria, constraints, risks, or Priority Stack.

A handoff with `blocked_on_user: true` cannot advance to `implementing`: route a fully scoped unresolved decision to explicit approval, or return incomplete scope and critical decision gaps to `/clarify`. Route other resolvable handoff defects to `/answer`.

## 2. Context And Plan

Use the shared model, `basic-agentic-development`, index [Selection Rules](../skills/overview-skill-index/SKILL.md#selection-rules) and matching guidance. Load handoff sections and skills only for selected PBIs and dependencies.

| Need | Load |
|---|---|
| Domain/entity | DDD overview plus profile domain skills |
| API/hosting | Security, API testing, profile hosting |
| Frontend | [Frontend loader](load-skills-frontend.md) and the profile's UI guidance |
| Testing | Testing profile plus relevant test skills |
| Infrastructure | Repository structure and GitHub Actions |
| Docs | Documentation skill. Diagram skill only when diagrams need work. |

Default to all PBIs. Include dependencies within authority or stop. Report omissions and stay `implementing` for partial delivery.

For each PBI:

1. Map files, tasks, risks, constraints, and dependencies.
2. Classify Trivial, Standard, Significant, or Critical.
3. Stop on unverified assumptions.
4. Resolve conflicts with TRIZ, then Priority Stack.
5. Preserve approved strategy unless evidence proves it stale, contradictory, unsafe, or impossible.

Proceed after a concise summary for Trivial/Standard. Significant requires explicit or accepted workflow-tolerated approval. Critical/security-sensitive requires explicit approval. Track PBIs when count >=3.

VCS preflight: inspect branch, dirty state, and base. Create a branch, commit, push, or track `.agent/temp/` only when explicitly requested. Never let `/clarify` or `/answer` mutate VCS.

## 3. Execute And Verify

Per PBI:

1. Read target code and established patterns.
   For failures, use the profile's exception guidance. Check where a request scope exists and whether the caller needs an exception object. Use the matching shared helper and preserve native contracts.
2. Implement the smallest complete unit.
   Choose named structs or classes where possible and [minimize allocations](../skills/basic-agentic-development/SKILL.md#allocations-and-stable-lookups) before introducing tuples or anonymous objects.
3. Apply Clean Code and repository conventions. Resolve findings in source. Follow the [exception approval rule](../../AGENTS.md#convention-exceptions) before applying any deviation.
4. Add/update required tests.
   For container tests, apply the profile's testing guidance and [isolation checks](../skills/test-integration/SKILL.md#isolation). Reuse compatible default or custom containers and isolate only the state the test needs.
   For UI changes, trace shared consumers and verify the affected journey against [UI checks](../skills/basic-code-review/SKILL.md#ui-accessibility). Include relevant alternate layouts and error recovery. Record what still requires a browser.
   For classification changes, verify [identifier traceability](../../AGENTS.md#identifier-traceability) from the value source through redacted output and check that public exposure stays unchanged.
   For new classification rules or rule files, follow the profile's classification maintenance route. Include compiler registration, runtime loading, deployment items, and matching/nonmatching tests when those consumers exist.
5. Run build/tests only when the Command Execution Authorization Gate permits. Unit precedes integration.
6. On failure, fix and reverify. Stop after two failed attempts unless the user explicitly authorizes further corrective iterations.

After all PBIs:

1. Use allowed commands. Otherwise use static verification and report `not run per repo rule`.
2. Run `/review` on implemented changes and resolve Critical and Major findings.
3. Verify Priority Stack, Clean Code, compatibility, docs, and release-note impact.
4. Run `git diff --check`.

## 4. Walkthrough And Completion

Use the handoff's canonical `.agent/temp/WALKTHROUGH-<name>.md`. Its basename must match `DEVELOP-<name>.md`. Record `develop_artifact` in walkthrough frontmatter. Stop on missing/mismatched metadata and never overwrite another handoff's walkthrough.

Record implemented PBIs, PBI-to-file/test status, verification, Priority Stack, decisions, and deviations. Set `status: implemented-pending-approval` only after changes, verification, and walkthrough complete. Set `implemented` and its ISO 8601 timestamp only after user approval.
