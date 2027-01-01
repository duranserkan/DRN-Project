#!/usr/bin/env bash
# Offline checks for the publication policy. No credentials, registry or Docker daemon required.
set -euo pipefail
source "$(dirname -- "${BASH_SOURCE[0]}")/release-policy.sh"

expect_rejection() {
  if "$@"; then
    echo "Unexpected acceptance at line ${BASH_LINENO[0]}: $*" >&2
    exit 1
  fi
}

GITHUB_EVENT_NAME=push
GITHUB_REF=refs/tags/release/v1.2.10
RELEASE_VERSION=1.2.10
DOCKER_REGISTRY=docker.io
IMAGE_REPOSITORY_PREFIX=example
IMAGE_REPOSITORY_NAME=drn-project-sample
IMAGE_DIGEST=sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef
OPERATION=preflight
valid_release_target
OPERATION=exact IMAGE_REPOSITORY_NAME=drn-project-nexus valid_release_target
OPERATION=alias valid_release_target
OPERATION=latest expect_rejection valid_release_target
GITHUB_EVENT_NAME=pull_request expect_rejection valid_release_target
RELEASE_VERSION=1.2.11 expect_rejection valid_release_target
IMAGE_DIGEST='' expect_rejection valid_release_target
DOCKER_REGISTRY=example.org expect_rejection valid_release_target
IMAGE_REPOSITORY_PREFIX=../example expect_rejection valid_release_target
IMAGE_REPOSITORY_NAME=other expect_rejection valid_release_target
valid_exact_tag '' absent
valid_exact_tag "$IMAGE_DIGEST" "$RELEASE_VERSION"
OPERATION=alias valid_exact_tag "$IMAGE_DIGEST" "$RELEASE_VERSION"
OPERATION=alias expect_rejection valid_exact_tag '' absent
expect_rejection valid_exact_tag "${IMAGE_DIGEST%?}0" "$RELEASE_VERSION"
expect_rejection valid_exact_tag "$IMAGE_DIGEST" 1.2.9

can_advance_alias 1.2.9 1.2.10
expect_rejection can_advance_alias 1.2.10 1.2.9
expect_rejection can_advance_alias 1.2.10 1.2.10
expect_rejection can_advance_alias 1.2.09 1.2.10
expect_rejection can_advance_alias 1.2.9 1.3.0
expect_rejection can_advance_alias 1.2.9-preview001 1.2.10
expect_rejection can_advance_alias 1.2.9 1.2.10-preview007

index='{"schemaVersion":2,"mediaType":"application/vnd.oci.image.index.v1+json",
  "manifests":[{"digest":"sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"}],
  "annotations":{"org.opencontainers.image.version":"1.2.9"}}'
missing='{"errors":[{"code":"MANIFEST_UNKNOWN"}]}'
[[ "$(release_index_version 200 <<< "$index")" == 1.2.9 ]]
[[ "$(release_index_version 404 <<< "$missing")" == absent ]]
expect_rejection release_index_version 404 <<< '{"errors":[{"code":"NAME_UNKNOWN"}]}'
expect_rejection release_index_version 404 <<< '{"errors":[{"code":"MANIFEST_UNKNOWN"},{"code":"DENIED"}]}'
expect_rejection release_index_version 401 <<< "$missing"
expect_rejection release_index_version 429 <<< "$missing"
expect_rejection release_index_version 200 <<< "$missing"
expect_rejection release_index_version 200 <<< "$index $index"
expect_rejection release_index_version 200 <<< "${index/digest/missing}"
expect_rejection release_index_version 200 <<< "${index/1.2.9/latest}"
expect_rejection release_index_version 200 <<< "${index/annotations/labels}"

# Check the declared sequence once. GitHub Actions owns evaluation of the guards.
action="$(dirname -- "${BASH_SOURCE[0]}")/../docker-promote-all/action.yml"
yq -o=json '.runs.steps' "$action" | jq -e \
  --arg promote "inputs.phase == 'promote'" \
  --arg stable "inputs.phase == 'promote' && !contains(inputs.version, '-')" '
  ["drn-project-sample", "${{ inputs.sample-image-digest }}"] as $sample |
  ["drn-project-nexus", "${{ inputs.nexus-image-digest }}"] as $nexus |
  [.[] | select(.uses == "$/.github/actions/docker-promote") |
    [.with.operation, .["if"], [.with["image-repository-name"], .with["image-digest"]]]] == [
    ["preflight", null, $sample], ["preflight", null, $nexus],
    ["exact", $promote, $sample], ["exact", $promote, $nexus],
    ["alias", $stable, $sample], ["alias", $stable, $nexus]
  ]' >/dev/null || fail "Check Docker preflights, digest bindings and promotion order"

# Exercise the single-image operation with registry I/O replaced.
sample=drn-project-sample
nexus=drn-project-nexus
nexus_digest="${IMAGE_DIGEST%?}0"
preview_digest="${IMAGE_DIGEST%?}1"
declare -A versions=(["$IMAGE_DIGEST"]=1.2.10 ["$nexus_digest"]=1.2.10 ["$preview_digest"]=1.2.10-preview007)
declare -A published=(["example/$sample:$IMAGE_DIGEST"]="$IMAGE_DIGEST" ["example/$nexus:$nexus_digest"]="$nexus_digest")
writes=()
open_repository() { :; }
read_index() {
  current_digest="${published[$1:$2]-}"
  current_version=absent
  if [[ -n "$current_digest" ]]; then current_version="${versions[$current_digest]}"; fi
}
write_tag() {
  echo "WRITE $1:$2"
  published["$1:$2"]="$3"
  writes+=("$1:$2")
}

# A conflict in the second repository must fail before any writes.
release_image preflight "$sample" "$IMAGE_DIGEST"
published["example/$nexus:1.2.10"]="$IMAGE_DIGEST"
if trace="$(release_image preflight "$nexus" "$nexus_digest" 2>&1)"; then fail "Accepted a conflicting Nexus version"; fi
[[ ${#writes[@]} == 0 && "$trace" == *"Cannot preflight example/$nexus:1.2.10"* && "$trace" != *"WRITE "* ]]

# Interrupt each pass after Sample. A retry must write each tag exactly once overall.
published["example/$nexus:1.2.10"]=''
release_image exact "$sample" "$IMAGE_DIGEST"
release_image exact "$sample" "$IMAGE_DIGEST"
release_image exact "$nexus" "$nexus_digest"
[[ "${writes[*]}" == "example/$sample:1.2.10 example/$nexus:1.2.10" ]]
writes=()
release_image alias "$sample" "$IMAGE_DIGEST"
release_image alias "$sample" "$IMAGE_DIGEST"
release_image alias "$nexus" "$nexus_digest"
[[ "${writes[*]}" == "example/$sample:1.2 example/$nexus:1.2" ]]

RELEASE_VERSION=1.2.10-preview007
GITHUB_REF="refs/tags/release/v$RELEASE_VERSION"
OPERATION=exact valid_release_target
OPERATION=alias expect_rejection valid_release_target
GITHUB_REF=refs/tags/release/v1.2.10-preview7 RELEASE_VERSION=1.2.10-preview7 expect_rejection valid_release_target

# The stable index is available, but its version cannot satisfy preview preflight.
writes=()
if trace="$(release_image preflight "$sample" "$IMAGE_DIGEST" 2>&1)"; then fail "Accepted a stable index for preview"; fi
[[ "$trace" == *"mislabeled for example/$sample@$IMAGE_DIGEST"* && "$trace" != *"WRITE "* ]]
published["example/$sample:$preview_digest"]="$preview_digest"
release_image preflight "$sample" "$preview_digest"
release_image exact "$sample" "$preview_digest"
[[ "${writes[*]}" == "example/$sample:$RELEASE_VERSION" ]]
[[ "${published[example/$sample:1.2]}" == "$IMAGE_DIGEST" ]]
