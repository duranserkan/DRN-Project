# Resolve policy and discovery from the same commit, including sparse checkouts.
set -euo pipefail
root="$1"
revision="$2"
policy=.github/actions/ci-settings/repository.json
tree() {
  git -C "$1" ls-tree -rz --full-tree --format='%(objectmode) %(path)' "$2" |
    jq -Rsc 'split("\u0000") | map(select(length > 0) | {key: .[7:], value: .[:6]}) | from_entries'
}

{
  tree "$root" "$revision"
  if [[ "${3:-.}" == src ]]; then tree "$root/src" HEAD; else echo '{}'; fi
} |
  jq -L "$(dirname -- "$0")" -sec --arg policy "$policy" \
    --slurpfile settings <(git -C "$root" cat-file blob "$revision:$policy") '
    include "contract";
    if length != 2 or ($settings | length) != 1 or (.[0][$policy] | regular_file | not)
    then error("Expected one regular CI inventory") else
      .[0] as $files | .[1] as $candidate | $settings[0] | resolve_settings($files; $candidate)
    end'
