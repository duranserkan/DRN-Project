---
description: Apply one approved sync subscope, verify its postimage, and obtain acceptance
---

# Sync Execute

> **Trigger**: Resume an explicit [`/sync`](./sync.md) Run artifact, or perform final verification when all units are terminal.
> **Exit**: Next unit activated, or run `verified`/`failed`.
> See [Operating Model](./_shared/workflow-operating-model.md), [Lifecycle](./_shared/status-lifecycle.md), [Shared Rules](./_shared/sync-shared.md), [Evidence Protocol](./sync-evidence.md), and [`/review`](./review.md).

## 1. Dispatch Current State

Inspect run status and active-subscope marker:

| Current State | Action / Route |
|---|---|
| Active `planned` | Return to `/sync` planning, review, and preview. |
| Active `ready-to-apply` | Return to `/sync` for mode-bound Apply approval. |
| Active `applying`, no `apply-progress` record | Continue to [Revalidate Approval](#2-revalidate-approval). |
| Active `applying`, `apply-progress` exists | Treat the write set as indeterminate. Proceed to [Failure And Rollback](#4-failure-and-rollback). |
| Active `rolling-back` | Resume rollback proof in [Failure And Rollback](#4-failure-and-rollback). |
| Active `failed-partial` | Continue to [Explicit Recovery](#5-explicit-recovery). |
| Active `recovering` | Resume the approved plan in [Explicit Recovery](#5-explicit-recovery). |
| Active `applied` | Continue to [Verify Postimage](#6-verify-postimage). |
| Active `awaiting-user-approval` | Resume pending acceptance in [Post-Change Acceptance](#7-post-change-acceptance). |
| Active `awaiting-user-commit` | Manual verifies the user's commit. Automatic modes resume [Automatic Disposition](#automatic-disposition). |
| Active `partially-committed` | Revalidate completed roots. Resume automatic disposition or manual commit verification for pending roots. |
| Run `syncing`, active unit `committed`, `staged`, `unstaged` or `no-change`, or all units successfully terminal | Resume [Advance And Verify Run](#9-advance-and-verify-run) from the checkpoint. |
| Run `verified` / `failed` | Revalidate/report terminal state. |

Invalid state combinations fail closed.

## 2. Revalidate Approval

1. Recompute approval envelope, apply-subject hash, preview hash, and evidence hashes.
2. Revalidate roots, topology, control plane, Git state, supported paths, the user-owned quiescent endpoint boundary, and the recorded baseline. Then revalidate ancestors, scope, subscope `SS-NNN`, inputs, and preimages.
3. Confirm approval matches target paths, operations, outputs, and residual risk.
4. Verify zero unresolved Critical/Major findings in `/review`.

Enter only from `applying` with no `apply-progress` record. If revalidation detects recoverable input or preview drift (where topology, control plane, and scope boundaries remain intact), invalidate approval append-only and transition the subscope unit back to `planned`. However, topology, control-plane, scope, ancestor, or fundamental binding mismatches MUST immediately fail the run (`syncing` -> `failed`). Fundamental binding mismatches MUST NOT return the unit to `planned`.

After all checks pass, write and verify a temporary canonical `apply-progress` record with `state=started`, replace it with a same-directory `mv`, and reread it before the first output mutation. If persistence fails or state changes unexpectedly, perform no output mutation and fail closed. On resume, any `apply-progress` record makes the write set indeterminate and requires rollback handling.

## 3. Apply The Active Unit

Enter exclusively from `applying` after successful revalidation and atomic persistence of the `state=started` `apply-progress` record.

For each approved operation:
1. Recheck ancestor, identity, type, mode, size, and preimage hash without following links.
2. Immediately reproduce the exact approved preimage with standard checks. Under the quiescent endpoint boundary, perform only the approved edit with a built-in edit capability.
3. Immediately verify and record exact postimage metadata and SHA-256.

Stop on any output deviation, failed command, observed drift, or secret exposure. Persist and verify `apply-progress` with `state=completed`, then transition to `applied`, only when all actual outputs match the manifest.

## 4. Failure And Rollback

On apply failure, persist `rolling-back` before executing the rollback plan. Use only the supported-path and standard-check capabilities from the shared contract. Unavailable checks fail closed with evidence.

- Restore only a target whose exact recorded partial postimage still matches immediately before the write. Skip unchanged preimages.
- Verify every restored preimage and never overwrite unexplained state.

If fully restored, set `failed-rolled-back` and fail run.

If uncertain or partial:
1. Transition active subscope unit to `failed-partial`.
2. Append recovery evidence and persist a canonical `recovery` record with `outcome=pending`.
3. Set `blocked_on_user: true` and log a Critical finding.
4. Route exclusively through [Explicit Recovery](#5-explicit-recovery), preventing any `apply`, acceptance, or commit path while filesystem state is uncertain.

## 5. Explicit Recovery

For `failed-partial`, bind the exact partial postimage and recovery plan into the [Recovery Subject](./_shared/sync-shared.md#recovery-subject-drn-sync-recovery-subject1). Keep `blocked_on_user: true` until the user explicitly approves one decision:

- `retry-rollback`: Record the current explicit Recovery Approval Envelope, append `outcome=recovering`, transition to `recovering`, and clear the block only to execute the bound recovery plan.
- `terminate-partial`: Record the current explicit Recovery Approval Envelope, append `outcome=terminated-partial`, set the run to `failed`, and clear the block. Preserve the unit as `failed-partial` and perform no mutation.

For `recovering`, re-establish the quiescent endpoint boundary and revalidate the Recovery Approval Envelope, partial postimage, recovery plan, roots, control plane, and required standard checks. Immediately compare each partial postimage before its approved recovery write. Never enter apply, acceptance, or commit paths.

- Verified clean rollback: Append `outcome=rolled-back`, transition to `failed-rolled-back`, set the run to `failed`, and clear `blocked_on_user`.
- Residual uncertainty or any failed recovery operation: Append `outcome=partial`, transition to `failed-partial`, set `blocked_on_user: true`, and request a new explicit Recovery decision.
- Missing or mismatched approval, evidence, supported-path boundary, quiescence, or required standard-check capability: Perform no mutation, transition to `failed-partial`, preserve or set `blocked_on_user: true`, and fail closed with evidence.

## 6. Verify Postimage

1. Verify actual outputs match approved outputs.
2. Ensure unselected paths, dirt, controls, and Git state changed only as declared.
3. Audit secrets, links, special files, and syntax using non-executing parsers.
4. Run read-only `/review` (resolve all Critical/Major findings).
5. Run `git diff --check --no-ext-diff --no-textconv`.
6. Confirm zero unauthorized VCS mutations.

Actual outputs MUST match approved postimage manifests exactly. Any unauthorized edit or postimage output mismatch invalidates apply and triggers [Failure And Rollback](#4-failure-and-rollback).

## 7. Post-Change Acceptance

Persist postimage evidence and diff (`applied -> awaiting-user-approval`).

Bind the [Acceptance Subject](./_shared/sync-shared.md#4-approval-subjects). In automatic modes, recheck the Priority Stack against the verified postimage and review. An unresolved security issue blocks acceptance and Git disposition. Otherwise record covered acceptance immediately and continue to disposition with `blocked_on_user: false`. Manual requests acceptance and waits for the user's commit. Both routes use `awaiting-user-commit` as the disposition checkpoint.

### Automatic Disposition

For `auto stage` and `auto`, check all affected roots before the first Git write. Require an empty `git ls-files --unmerged` on the real index and absent `MERGE_HEAD`, `CHERRY_PICK_HEAD`, `REVERT_HEAD`, `REBASE_HEAD`, `rebase-apply`, `rebase-merge`, `sequencer` and `BISECT_START` via `git rev-parse --git-path`. Stop on active or unknown state. Recheck on resume and before each index or ref write, including in commit-polish.

For each modified Git root, persist the accepted base, exact paths and expected index/worktree delta before acting. Recheck these and unrelated staged and unstaged work before and after each action. On resume recognize an exact completed stage or commit, continue from a proven intermediate stage, and stop on unexplained state. Never repeat a verified root.

- `auto unstage`: Verify the original index and HEAD and each accepted worktree postimage, including additions and deletions. Mark the unit `unstaged` after every root passes.
- `auto stage`: Stage only accepted additions, edits and deletions using literal Git-root-relative paths. Verify exact index entries against accepted bytes and modes, unchanged HEAD and disjoint state. Mark the unit `staged` after every root passes.
- `auto`: Stage as above. Use [commit-polish Section 2](./commit-polish.md#2-commit-staged-changes) for one new commit per changed root and coherent unit. If unrelated work is staged, use a temporary index based on the accepted HEAD (empty for an unborn branch) containing only verified output entries. Bind the exact staged diff, message and plan to the invocation. Use commit-polish's transaction checks on the selected index and revalidate the real index. Stop if isolation cannot be proven. Verify each result under Section 8. On partial completion record successful roots and resume only pending roots here. Never enter history polishing.

## 8. Verify User Commit

Resume from Run artifact and user-reported commit SHA(s).

Requirements per modified Git root:
- Single non-merge commit descending directly from accepted base (`UNBORN` permits 0 parents).
- Changed paths match accepted outputs exactly.
- Tree entries match postimage bytes/types/modes.
- Verified post-commit HEAD equals reported SHA and has `merge-status=0`.
- **Revalidate Allowed Transition**: Verify the exact state transition from `acceptance-git`: the accepted output becomes exactly the reported commit (`changed-paths-sha256` matches `accepted-paths-sha256`, `commit-tree-sha256` matches `accepted-tree-sha256`), the commit has `accepted-base-head` as its direct parent, no extra paths enter the commit, pre-existing unrelated staged work remains unchanged in the index, pre-existing unrelated unstaged work remains unchanged in the worktree dirt, accepted output paths are no longer left staged or dirty, and current HEAD points to the verified commit.

Outcomes:
- All pass: Record SHA(s), extend checkpoint, set `committed`, activate next unit or cursor.
- Partial pass (repository mode): Set `partially-committed`, preserve passed evidence.
- Mismatch: Fail run.

## 9. Advance And Verify Run

After `committed`, `staged`, `unstaged` or `no-change`, revalidate the cumulative checkpoint. Carry each accepted worktree/index delta forward as expected state. If units remain, activate the next `planned` unit.

When all units are terminal:
1. Verify full scope, checkpoints, commit digests, and residual drift.
2. Persist `final-verification` evidence.
3. For `auto stage` and `auto unstage`, recheck the cumulative disposition in every root and retain the existing baseline. For other modes promote the verified [baseline](./sync-evidence.md#4-reusable-baseline-store).
4. Atomically set run status to `verified`, clear the `active_subscope` marker, and set `blocked_on_user: false`.

## 10. Executive Report

Report status, mode, pair, topology, scope, Run ID, actual vs approved diffs, per-root disposition and local commit SHAs, baseline state, risk decision, build/test status and next action. Confirm nothing was pushed.
