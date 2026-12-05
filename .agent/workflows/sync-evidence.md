---
description: Canonical text evidence, approval subjects, and baseline storage protocol for sync workflows
---

# Sync Evidence Protocol

> **Owner**: Internal protocol composed by [`/sync`](./sync.md) and [`/sync-execute`](./sync-execute.md).
> See [Shared Contract](./_shared/sync-shared.md) and [Lifecycle](./_shared/status-lifecycle.md).

## Contents

- [1. Evidence Rules](#1-evidence-rules)
- [2. Record Schemas](#2-record-schemas)
- [3. Approval Subjects](#3-approval-subjects)
- [4. Reusable Baseline Store](#4-reusable-baseline-store)

## 1. Evidence Rules

Persist evidence as UTF-8 text with LF endings under the Run ID prefix in `.agent/temp/`.

```text
format=DRN-SYNC-EVIDENCE
kind=<kind>
record
<field>=<value>
end
```

Only this evidence format is supported. Never discover, migrate, or branch for legacy formats.

Encoding rules:
- Reject control characters. Paths must be UTF-8. Endpoint names are common-parent-relative. Path/glob selectors and records keyed by `root-id` use endpoint-relative paths. `peer-path` uses `peer-root-id`. Commit records use owning-Git-root-relative paths. Only physical-identity fields (`physical-path`, `common-parent`, `physical-root` variants, `git-top-level`, and `admin-path`) may be absolute.
- Integers: ASCII without leading zeros, except `sequence`: exactly 20 zero-padded ASCII decimal digits (`00000000000000000000` to `18446744073709551615`). Allocate monotonically. Reject overflow and duplicates.
- Booleans: `0`/`1`. Hashes: lowercase hex. Missing values: `N/A`.
- Fields emit in schema order. Sort records bytewise by key. Reject duplicates.
- Hash each artifact with `shasum -a 256 -b -- <artifact>` and bind the digest into approval subjects.
- Store preimages/patches by hash only when exclusions permit. Never store secrets.

Endpoint IDs: `left`, `right`. Git-root IDs: `shared` (project mode) or `left`/`right` (repository mode).

For Git operations and accepted/actual commit comparisons, prepend `endpoint-topology.physical-root` relative to its `owning-git-root-id`'s `topology-git.git-top-level` to endpoint-relative paths. This prefix is empty in repository mode. In project mode, `Pages/X` becomes `AppA.Hosted/Pages/X`. Validate containment. Convert once. Baseline selectors stay endpoint-relative. Named scopes stay symbolic. Reject retained evidence with ambiguous path bases.

## 2. Record Schemas

Field order is normative.

For uncommitted checkpoints use `origin=staged` or `unstaged` for accepted outputs and `N/A` for absent commit evidence. Verify disposition against the accepted paths, index and postimages. These checkpoints stay run-local.

| Kind | Sort Key | Ordered Fields |
|---|---|---|
| `control` | `physical-path` | `physical-path`, `device-id`, `mount-id`, `inode`, `file-type`, `mode`, `size`, `sha256` |
| `endpoint-topology` | `endpoint-id` | `run-id`, `common-parent`, `common-device-id`, `common-mount-id`, `common-inode`, `endpoint-id`, `endpoint-name`, `physical-root`, `device-id`, `mount-id`, `inode`, `ancestor-chain-sha256`, `owning-git-root-id` |
| `topology-git` | `git-root-id` | `run-id`, `git-root-id`, `git-top-level`, `topology`, `head`, `ref`, `index-sha256`, `status-sha256`, `refs-sha256` |
| `git-admin-state` | `git-root-id`, `admin-path` | `run-id`, `git-root-id`, `admin-path`, `presence`, `device-id`, `mount-id`, `inode`, `file-type`, `mode`, `size`, `sha256` |
| `scope-input-action` | `root-id`, `path`, `sequence` | `run-id`, `subscope-id`, `sequence`, `root-id`, `path`, `peer-root-id`, `peer-path`, `presence`, `ancestor-chain-sha256`, `device-id`, `mount-id`, `inode`, `file-type`, `mode`, `size`, `sha256`, `git-state`, `dirty-adoption`, `drift-class`, `baseline-relation`, `current-relation`, `source-ownership`, `direction`, `path-policy`, `risk-evidence-sha256`, `decision-rule`, `decision-verdict`, `operation`, `output-presence`, `output-type`, `output-mode`, `output-sha256` |
| `user-resolution` | `root-id`, `path`, `sequence` | `run-id`, `subscope-id`, `sequence`, `root-id`, `path`, `resolution-kind`, `authorizer`, `authorized-operation`, `resolution-sha256` |
| `preimage-rollback` | `root-id`, `path`, `sequence` | `run-id`, `subscope-id`, `sequence`, `root-id`, `path`, `preimage-presence`, `preimage-type`, `preimage-mode`, `preimage-sha256`, `preimage-blob-sha256`, `reverse-patch-sha256` |
| `postimage` | `root-id`, `path` | `run-id`, `subscope-id`, `root-id`, `path`, `presence`, `ancestor-chain-sha256`, `device-id`, `mount-id`, `inode`, `file-type`, `mode`, `size`, `sha256`, `verification`, `residual-class` |
| `residual-drift` | `root-id`, `path` | `run-id`, `subscope-id`, `root-id`, `path`, `relation`, `decision`, `variance-id`, `risk` |
| `acceptance-git` | `git-root-id` | `run-id`, `subscope-id`, `git-root-id`, `accepted-base-head`, `accepted-base-ref`, `index-sha256`, `dirty-sha256`, `disjoint-state-sha256` |
| `commit-changed-path` | `git-root-id`, `path` | `run-id`, `subscope-id`, `git-root-id`, `path`, `change-kind`, `post-presence`, `post-type`, `post-mode`, `post-sha256` |
| `commit-tree-entry` | `git-root-id`, `path` | `run-id`, `subscope-id`, `git-root-id`, `path`, `file-type`, `mode`, `sha256` |
| `commit-verification` | `git-root-id` | `run-id`, `subscope-id`, `git-root-id`, `user-commit-sha`, `parent-sha`, `parent-count`, `merge-status`, `changed-paths-sha256`, `accepted-paths-sha256`, `commit-tree-sha256`, `accepted-tree-sha256`, `verified-post-commit-head`, `verified-post-commit-ref`, `index-sha256`, `dirty-sha256`, `disjoint-state-sha256` |
| `preapply-review` | `subscope-id` | `run-id`, `subscope-id`, `review-revision`, `reviewed-preview-sha256`, `scope-input-action-sha256`, `preimage-rollback-sha256`, `rollback-plan-sha256`, `decision-verdict`, `verdict`, `critical-count`, `major-count`, `findings-sha256`, `review-report-sha256` |
| `apply-progress` | `subscope-id` | `run-id`, `subscope-id`, `approval-envelope-sha256`, `state`, `operation-count`, `completed-operation-count`, `actual-postimage-sha256` |
| `recovery` | `subscope-id`, `sequence` | `run-id`, `subscope-id`, `sequence`, `apply-progress-sha256`, `partial-postimage-sha256`, `recovery-plan-sha256`, `recovery-decision`, `approval-envelope-sha256`, `outcome`, `residual-state-sha256` |
| `baseline-selector` | `sequence`, `selector-kind`, `left`, `right` | `selector-kind`, `sequence`, `direction`, `left`, `right` |
| `baseline-store-key` | `selector-id` | `selector-id`, `common-parent`, `common-device-id`, `common-mount-id`, `common-inode`, `left-physical-root`, `left-device-id`, `left-mount-id`, `left-inode`, `right-physical-root`, `right-device-id`, `right-mount-id`, `right-inode`, `topology`, `direction`, `baseline-selector-sha256` |
| `cumulative-checkpoint` | `root-id`, `path` | `run-id`, `subscope-id`, `sequence`, `root-id`, `path`, `presence`, `file-type`, `mode`, `sha256`, `origin`, `origin-commit`, `commit-verification-sha256` |
| `final-verification` | `run-id` | `run-id`, `baseline-store-key-sha256`, `endpoint-topology-sha256`, `topology-git-sha256`, `baseline-selector-sha256`, `direction`, `scope-input-action-sha256`, `cumulative-checkpoint-sha256`, `commit-verification-sha256`, `residual-drift-sha256`, `verdict` |
| `baseline-checkpoint` | `root-id`, `path` | `run-id`, `baseline-store-key-sha256`, `endpoint-topology-sha256`, `topology-git-sha256`, `direction`, `scope-input-action-sha256`, `commit-verification-sha256`, `residual-drift-sha256`, `final-verification-sha256`, `origin`, `origin-commit`, `root-id`, `path`, `presence`, `file-type`, `mode`, `sha256` |

`commit-changed-path` records exact path delta from accepted base to user commit. `commit-tree-entry` records resulting tree. Require actual/accepted tree SHA match before emitting `commit-verification`.

Born branches require `parent-count=1` and `parent-sha=accepted-base-head`. `UNBORN` requires `parent-count=0` and `parent-sha=N/A`. Verify the exact transition. User commit SHA equals current post-commit HEAD and differs from accepted base. Actual/accepted tree digests match. Only accepted output enters the commit. Preserve unrelated pre-existing staged work in the index and unstaged work in worktree dirt. Accepted output must no longer be staged or dirty.

`apply-progress` state is `started` or `completed`. Persist `started` atomically before the first output mutation. Its existence makes a resumed `applying` unit indeterminate and routes it to rollback. Persist `completed` only after every actual output matches the manifest.

`recovery` outcomes: `pending`, `recovering`, `rolled-back`, `partial`, `terminated-partial`. Pending approval fields stay `N/A` until explicit Recovery approval. Records are append-only, following the 20-digit monotonic `sequence` rules.

## 3. Approval Subjects

Bind canonical evidence into Apply, Acceptance, and Recovery subjects defined in [Sync Shared Approval Subjects](./_shared/sync-shared.md#4-approval-subjects).

Hash exact subject UTF-8 bytes as `approval_subject_sha256`. Mutating `/sync` subscopes must hash their required preview artifact, using the textual preview diff when present, as `approval_preview_sha256`. Persist it through the shared Approval Envelope format. Allow `approval_preview_sha256: N/A` only for workflows without separate preview evidence.

## 4. Reusable Baseline Store

`baseline-selector` and `baseline-store-key` are frozen address artifacts. Always serialize both with the canonical `DRN-SYNC-EVIDENCE` framing, ordered fields, record ordering, LF endings, and trailing LF. Hash their exact bytes as `baseline-selector-sha256` and `baseline-store-key-sha256`.

Normalize invocation into `baseline-selector` records with one monotonically increasing sequence allocation across every selector record (including `map-default`):
1. Sequence `00000000000000000000`: Emit `invocation` record with canonical direction (`both`, `left-to-right`, `right-to-left`) and `left=N/A`, `right=N/A`.
2. `only` scope IDs: Canonicalize path/glob selectors to POSIX relative, deduplicate, sort bytewise, and emit `only` records with 20-digit sequence numbers allocated monotonically starting immediately after `invocation` (`00000000000000000001`, `00000000000000000002`...), setting both `left` and `right` to the scope ID and `direction=N/A`.
3. `map` rules: Explicit mappings byte-sorted by `(left, right)` emitting `map` records with 20-digit sequence numbers allocated monotonically continuing directly from the previous allocation (`only` or `invocation`), with `direction=N/A`. When `map` is omitted, emit one `map-default` record with the next monotonically allocated 20-digit sequence number, with `left=same-relative-paths`, `right=same-relative-paths`, and `direction=N/A`.
4. Hash the text artifact as `baseline-selector-sha256`.

Generate `baseline-store-key` binding parent/endpoint identities, topology, direction, and `baseline-selector-sha256`.

Store Layout:

```text
.agent/temp/SYNC-BASELINES/<store-key-sha256>/
  versions/<baseline-checkpoint-sha256>.txt
  variances/<residual-drift-sha256>.txt
  current
  promotion.lock
```

`current` format:

```text
format="DRN-SYNC-BASELINE-CURRENT"
baseline_sha256="<lowercase-hex>"
variance_sha256="<lowercase-hex>"
```

Select a baseline using the baseline key directory's valid `current` pointer. Only an absent directory means first comparison. Otherwise fail closed on `promotion.lock`, absent/malformed `current`, missing/digest-mismatched companions, or checkpoint evidence mismatching the normalized invocation.

Promote only after `/sync-execute` proves full final scope. Acquire `promotion.lock` with a standard exclusive operation. Abort if it exists. Write and `shasum`-verify companions. Write and verify a temporary `current` in the same directory. Then replace `current` with a same-directory `mv`. Revalidate the resulting pointer and companions before releasing the owned lock. Any failure, observed change, or leftover lock fails closed.
