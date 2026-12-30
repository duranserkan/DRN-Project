---
description: Pursue a user goal through the fastest safe route using DiSCOS, AGENTS.md, TRIZ, and Priority/Quality Stack gates
---

> **Goal Mode**: finish the user's real objective by the shallowest safe route.
> Sources: `AGENTS.md`, `.agent/rules/DiSCOS.md`, `./_shared/workflow-operating-model.md`, `.agent/skills/basic-agentic-development/SKILL.md`, and routed workflows.

## 1. Start

Run shared Startup and Repository Extension gates once. Apply the Workflow Composition Contract. Load selected routes and flags only. Reuse current `/search` evidence. Stop discovery when the next decision is supported.

## 2. Contract

Track outcome, criteria and proof, class, route, flags, approval basis or gap, assumption status, delegation scope and reason, TRIZ decision, iteration, files, checks, blockers, budget and CAD paths/status. Show this for non-trivial or resumable work.

Use the active tracker when present. Create platform goals only when requested. Complete only after audit proof. Mark blocked only under the platform's strict blocker rule.

## 3. Classify

Apply AGENTS.md, DiSCOS, and the shared operating model at classification, mutation, and completion.

| Class | Default action |
|---|---|
| `trivial` | Act directly when scoped and reversible. |
| `standard` | Act directly when scoped and reversible. |
| `significant` | Plan. Require explicit approval unless the direct request below suffices. |
| `critical` | Discuss first and require explicit approval. |

Treat unclear risk as `significant`.

A direct request to change a named file or scope permits reversible `trivial`/`standard` edits and approval-tolerable `significant` edits inside that scope.

`Approval-tolerable` means bounded, reversible, auditable, non-security work with no auth, secrets, privacy, tenant, data-loss, schema/migration, public-contract, production, infrastructure, CI/CD, dependency, VCS, destructive, failed-gate, unclear-gate, unresolved-input, unverified-assumption, or temp-artifact lifecycle risk.

For approval-tolerable work, `/goal` may produce `ApprovalRecord=workflow-tolerated` only when the accepting workflow allows it. Persist every field in the shared Approval Records contract, bound to the target artifact/diff digests. Verification is post-mutation completion evidence under the shared Command Execution Authorization Gate, not an approval input or envelope field unless the shared Approval Records contract explicitly changes. Stop with `Approval=explicit required` when the record cannot satisfy the gate.

## 4. Route

Honor intent and required owners first. Keep flags local. Never infer `/sync auto`, execution or consent. Match objective, scope and lineage. Ask on ambiguity. Recheck instructions, source, status, approvals and outputs on resume. Continue at the first unmet gate. Reuse valid scoped authority. Security decisions need separate explicit approval.

| Route | Use when |
|---|---|
| `direct` | Safe answer or simple scoped edit. |
| `/search` | Context is missing. Return after evidence. |
| `/clarify` | Requirements or acceptance are ambiguous. |
| `/answer` | Answers, assumptions, or approval must update CAD artifacts. |
| `/develop` | Current authorized handoff. Start fresh durable work at `/clarify`. |
| `/sync` | Two sibling repositories or projects require scoped drift detection and approved reconciliation from their physical common parent. |
| `/review` | Diffs, docs, workflows, skills, or artifacts need read-only findings. |
| `/optimize` | Optimize a [whole commit by hash](./optimize.md#commit-scope) or improve agent content. |
| `/test` | Tests only. |
| `/documentation` | Module docs or release-note drift. |
| profile/custom | Profile, skill index, task, or convention selects a narrower route. |

### Flags

`auto`: Default when omitted. Apply profile/custom overlays, then choose the shallowest safe route. Run `/search` only when context is missing, ambiguity affects routing, or risk is `significant`/`critical`. Record whether evidence selects `cad`, `ro`, or a custom route.

`cad`: Run `/search`, then `/clarify auto -> /answer auto -> /develop`. Apply matching profile/custom clarify, answer, develop, review, optimize, documentation, and test overlays. `/goal` may supply `ApprovalRecord=workflow-tolerated` to satisfy `/answer auto` and continue into `/develop` only when:

- The route is approval-tolerable.
- The accepting workflow allows the record.
- Bind reviewed confirmation, clarification and development separately. Require current status and sources per subject and `needs_review: false` at handoff.
- No unverified assumptions remain. Respect `/answer` auto limits.
- The `/goal` Decision records a Priority Stack pass.

Create and preserve `.agent/temp/CLARIFY-*.md` and `.agent/temp/DEVELOP-*.md` unless the route stops before their owners can create them. CAD completion also requires the matching WALKTHROUGH. CAD may compose `/review` and `/optimize` without replacing their gates.

Stop when any routed workflow or custom overlay has a failed or unclear gate, unresolved user input, security-sensitive work, or approval that cannot be satisfied by an accepted shared record. Before completion or stop, resolve current files from `.agent/workflows/` and `.agent/temp/`, then report `CAD proof=[workflow files loaded; overlays used/skipped; CLARIFY path/status; DEVELOP path/status; /review or /optimize proof]`.

`ro` uses `/search` then `/review -> /optimize` with matching overlays. Reuse current coverage and findings. Preserve full commit scope for a hash. Require exact scope, candidate and severity approval before apply. Follow [post-review](./optimize.md#4-apply-and-verify). Require a passing verdict.

Prefer direct `/goal` for clear `trivial` or `standard` work, with matching overlays. Use CAD only for durable requirements, backlog, approvals, or handoff. If evidence changes class, route, or overlay, record why and switch.

## 5. Orchestrate

Before route actions, apply the shared TRIZ Decision Record and Subagent Gate. Record `Decision` and `Delegation` for non-trivial work. If useful subagents are unavailable, record `Delegation=unavailable` and proceed by the smallest safe solo route.

Loop:

1. **Evidence**: objective, sources, counterexamples, route, risk, proof.
2. **Execution**: TRIZ Decision Record -> route action, approved change, or handoff.
3. **Audit**: requirement proof, regression check, docs, skills, release notes, lessons.

Run one full loop for proven `trivial` or `standard` goals when no routed workflow requires more and another loop would not add evidence or reduce risk. Run up to three loops for `significant`, `critical`, resumable, or ambiguity-heavy goals unless blocked or waiting on required human input. Feed each audit into the next evidence pass. Continue only while another loop improves evidence, ambiguity, or artifact quality.

Split independent questions as needed. Verify disputed findings at source. Never skip required independence. Carry summaries and remaining limits across interruptions and delegation. Respect tighter owner limits. If blocked or exhausted report gaps, evidence and the resume step.

## 6. Complete

Audit every requirement from the user objective and referenced artifacts against current evidence: diff, allowed command output, allowed runtime/rendered result, explicit approval, or task-appropriate static proof. Treat weak, indirect, missing, or memory-based evidence as incomplete.

Completion gate follows the Priority Stack:

1. Security: no exposure.
2. Correctness: objective proven.
3. Clarity: result stands alone.
4. Simplicity: no avoidable ceremony.
5. Performance: cost justified.

## 7. Verify And Report

1. Run `git diff --check` after code, docs, workflow, or skill edits unless blocked.
2. Never restore, build, run apps, or run tests in `/goal`. Command catalogs are reference-only. Route/ask and report `not run per repo rule`.
3. Decide docs, skills, release notes, and lessons using AGENTS.md, the profile, and routed workflows. Report `not required` when no trigger applies.
4. For workflow or skill optimization, report before/after token estimate when practical (`chars / 4`).
5. On resume, answer the newest user message first. Restate the contract only when useful.

Final report: outcome, `Iteration count: n` with one-line Evidence/Execution/Audit summaries, changes/findings, verification, CAD proof when `Flags=cad`, docs/release/lesson decision, residual risk, next action.
