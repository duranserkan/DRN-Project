---
description: Optimize a whole commit by hash or improve agent-consumed content under the Priority Stack
---

> **Trigger**: `/optimize <commit-hash>` or `/optimize [scope]`
> See [Operating Model](./_shared/workflow-operating-model.md), [Lifecycle](./_shared/status-lifecycle.md), and [`/review`](./review.md).

## 1. Scope

Run Startup once. Use [safe inspection](./review.md#2-evidence) for targets and impact. Stop if Git reads cannot be isolated from writes, hooks, filters, fsmonitor, helpers and network access. Ask on ambiguity. Use profile docs scope first.

Bind entry rules by digest in the preview. Retain and enforce them through recovery and post-review, including self-edits. Preserve prior bundles separately. Exclude controls. Preview local changes, relevant index entries and expected output paths, modes and hashes. Protect user work or stop.

| Scope | Targets |
|---|---|
| Full or abbreviated commit hash | [Whole changeset](#commit-scope), including source code and tests |
| Path | Exact path |
| `skills` | `.agent/skills/*/SKILL.md` |
| `workflows` | `.agent/workflows/**/*.md`, including `_shared` |
| `docs` | Root docs plus README/release notes of profile Documentation Modules. Otherwise `/documentation` discovery |
| `all` | Skills, workflows, and docs |
| Caller | Preserve every caller-owned gate, including `/review`, CAD, `/goal`, and `/update` mutation, approval, lifecycle, and state-transition gates |
| None | Ask and stop |

Only propose edits to `AGENTS.md`, `DiSCOS.md`, or unrelated `.agent/temp/` artifacts when the user explicitly names them. Preserve lifecycle/source metadata and hashes.

### Commit Scope

A hash selects every change introduced by that commit for review. Treat matching full and short IDs as one scope. Narrow the review only at the user's request. The `all` content filter does not apply. Review protected paths in the commit inventory and mark them excluded from edits unless the user names them separately.

1. Require the [shared inventory](./_shared/commit-scope.md).
2. Check `git --no-optional-locks status --short -z --untracked-files=all`, current files, callers and tests. Propose only applicable fixes. Preserve later and local work. Never check out or replay the commit.

## 2. Optimize

Resolve conflicts with TRIZ first. Apply the [Priority Stack](../../AGENTS.md#priority-stack) in order. Security, correctness, clarity and simplicity take precedence over performance. Require evidence for each tradeoff.

### Source And Tests

- Treat production code and tests as optimization targets in their own right. Trace changed behavior, failure paths and coverage. Propose focused fixes and regression cases together. Preserve public contracts, assertion strength, determinism and test isolation.
- Check source and tests for [avoidable allocations](../skills/basic-agentic-development/SKILL.md#allocations-and-stable-lookups). Distinguish startup, first use and repeated work. Trace captures, boxing, temporary strings, copies and unnecessary materialization to their call sites. Verify ownership and lifetimes before reusing state.
- Record the allocation site, frequency, evidence and proposed saving or reason to retain it. Report when no avoidable allocation is evident. Separate static findings from measured gains. Never shorten code for token savings.

### All Targets

- Check configuration, dependencies and other artifacts against their owning rules. Identify required documentation and release notes. Flag any necessary scope expansion before including additional targets.

### Agent Content And Documentation

Maximize correctness per token. Apply in order:

- Remove filler, hedging, placeholders, restatements, and duplication.
- Condense tables, bullets, definitions, and examples.
- Front-load decisions. Use parallel grammar and at most two nesting levels.
- Add content only to fix error, ambiguity, broken reference, or uncovered edge case.
- Simplify indirection and compensating complexity.

Keep security rules, rationale, versions, runnable code, anchors, links, and source keys. Prefer direct conditional steps for workflows, compact tables for skills, inverted-pyramid docs, and executive-summary reports.

## 3. Exact Preview

Preview every edit. `apply` requests preparation, not approval of unseen changes.

| Severity | Gate |
|---|---|
| Safe: whitespace/filler/duplicate phrasing | Exact preview and confirmation |
| Moderate: condensation, restructuring, behavior-preserving refactor, added coverage | Diff and confirmation |
| Significant: removal/semantic change | Diff, rationale, explicit approval |
| Mixed | Recheck dependencies and re-preview the exact subset for approval. Never filter at apply. |

Prepare one bundle. Reuse current evidence in step 4. Review fixes, interactions and gaps against full scope.

1. Record baseline character counts for text. Classify and justify each candidate as optimize/defer/reject. For commits, include the ID, baseline, allocation findings and a disposition for every inventory entry, including unchanged or excluded targets. Only proposed edits belong in the target manifest.
2. Reject net complexity. Tag additions `[COMPLEXITY WARNING]`.
3. Validate references, metadata, gates and semantics. For agent files, search tracked and untracked callers by filename and affected anchors across relative paths. Record material caller, test and dependency assumptions, searches, checks and expected results in the preview outside the target manifest.
4. Run `/review` before preview for commit scopes and for Moderate, Significant or semantic workflow/skill edits. Pass the complete commit diff and proposed fixes as a bounded task for commit scopes. Resolve Critical and Major findings in the proposal before proceeding. If no edits are warranted, report the review and dispositions without requesting approval.
5. Persist `.agent/temp/optimize-apply-preview.md` with the bounded scope, severity, risk decision, proposed patch summary, and a target manifest. Check non-following filesystem metadata for each target and reject or explicitly exclude symlink targets before generating the manifest and approval bundle, matching Apply And Verify rules. List each eligible repository-relative target (regular files and missing targets) exactly once in bytewise path order. Serialize each entry as one compact JSON array followed by LF, with fields in this exact order: `["path","existence","type","mode","raw_symlink_target","sha256"]`. Use repository-relative `/` paths. JSON-escape only control characters as lowercase `\u00xx`, `"` as `\"`, and `\` as `\\`, emitting all other characters as UTF-8 with no optional whitespace. Use `present`, `regular`, the six-digit lowercase octal non-followed mode (for example `100644`), `N/A`, and the lowercase SHA-256 of file bytes for regular files. Use `missing`, `missing`, `N/A`, `N/A`, and `N/A` for missing targets. The target-manifest digest is the lowercase SHA-256 of the manifest block's exact raw UTF-8 bytes, excluding its digest line.
6. Persist the exact patch bytes at `.agent/temp/optimize-proposed.diff`.
7. Compute the raw-byte SHA-256 of both files and present the preview and exact patch for explicit approval.

### Approval Bundle

Use one canonical mapping:

| Approval Field | Value |
|---|---|
| `approval_scope` | Exact mutation and target paths listed in the target manifest |
| `approval_subject` | `.agent/temp/optimize-apply-preview.md` |
| `approval_subject_sha256` | Lowercase SHA-256 of the preview's exact raw bytes |
| `approval_preview_sha256` | Lowercase SHA-256 of `.agent/temp/optimize-proposed.diff` exact raw bytes |

Store complete current and superseded records in `.agent/temp/optimize-approval.md`, never in the preview or patch. Compute each envelope digest only from the shared eight-line preimage. The complete approval file is never that preimage. Retain superseded records as append-only history, and accept only the latest record whose envelope, scope, target manifest, preview, and patch all match.

## 4. Apply And Verify

On resume verify authority, inputs and outputs. For proven application resume verification only. For untouched targets restart checks with current approval. If partial or uncertain stop, preserve work, invalidate approval and re-preview remaining changes. Never replay consumed approval.

After explicit user approval:

1. Recheck every target with non-following filesystem metadata before hashing content. Reject symlink targets or abort on any path-state or type change from the approved manifest (including a previously present target now missing, a previously missing target now added, deletion, rename, mode change, file-type transition such as regular file to symlink, or symlink-target change).
2. Only after all path-state checks pass, recompute every content digest, the target-manifest digest, and the preview and patch raw-byte digests using no-follow reads. Abort if any file-type or identity change occurs during reading or on any digest mismatch.
3. Record the complete shared approval in `.agent/temp/optimize-approval.md` and verify its digest from the shared eight-line preimage using the canonical mapping above.
4. Repeat the recorded checks against the current working tree, including searches for new callers in tracked and untracked files. If a material assumption changed or cannot be verified, stop, invalidate the approval, retain it as superseded history and restart preview.
   - Exclude concurrent writes through verification. Immediately before mutation repeat steps 1 and 2 and verify identities, approval and index. Any drift invalidates approval. Preserve history with reason and time and restart preview.
5. Apply only the approved patch once, unstaged. Verify exact outputs and unchanged index. Stop on mismatch.
6. Verify the applied diff, behavior, coverage, allocation findings, links, metadata, idempotency and `git diff --check`. Follow the [execution gate](./_shared/workflow-operating-model.md#command-execution-authorization-gate). Default to static verification.
7. Re-run `/review` on applied changes for every commit scope, every Moderate or Significant change and every semantic workflow/skill edit. Unresolved Critical or Major findings block completion.
8. If a correction changes a target, scope, risk decision, preview, or patch, invalidate the active record, retain it as superseded history, and restart preview.

Report scope, reviewed and edited paths, deferred work, severity, retained obligations and verification. For commits, reconcile totals with the inventory and report allocation findings and test coverage. Identify unexecuted checks. For text edits, report per-file and aggregate before/after character counts and deltas. Label any `chars / 4` token estimate as approximate. Separate observed corrections from expected benefits. Do not invent quality scores or measured speed/accuracy gains.

Guarantees: preview-driven, reversible, scoped, Git-tracked, and source-rule preserving.
