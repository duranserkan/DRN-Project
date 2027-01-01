---
description: Read-only commit inventory for review and optimization
---

## Commit Scope

Set `GIT_NO_REPLACE_OBJECTS=1` for every Git read from ID resolution through inventory, diffs and context checks. Local replacement refs must never substitute another snapshot for the requested commit.

1. Require a unique hex prefix or full ID via `git rev-parse --disambiguate=<hex>` and type `commit` via `git cat-file -t <id>`. Read parents with `git cat-file -p <id>`. Stop on ambiguity or unavailable commit or base. Never substitute a ref, index or worktree.
2. Record full ID and parent. Use first parent for merges unless the user selects another, empty tree for roots.
3. From root run `git diff-tree -r -M --no-commit-id --ignore-submodules=none --name-status -z <parent> <id> --`. For roots replace `<parent>` with `--root`. Replace `--name-status -z` with `-p --no-ext-diff --no-textconv` for detail.
4. Account for every path, both rename sides, deleted references, modes, types, binaries and generated files. Record limits. Never follow links.
