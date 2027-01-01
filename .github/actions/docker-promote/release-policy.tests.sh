#!/usr/bin/env bash
# Offline checks for the publication policy. No credentials, registry or Docker daemon required.
set -euo pipefail
source "$(dirname -- "${BASH_SOURCE[0]}")/release-policy.sh"

expect_rejection() {
  if "$@"; then
    echo "Unexpected acceptance at line ${BASH_LINENO[0]}" >&2
    exit 1
  fi
}

GITHUB_EVENT_NAME=push
GITHUB_REF=refs/tags/release/v1.2.10
GITHUB_RUN_ID=100
GITHUB_RUN_ATTEMPT=1
RELEASE_TAG_PREFIX=release/v
RELEASE_VERSION=1.2.10
DOCKER_REGISTRY=docker.io
IMAGE_REPOSITORY_PREFIX=example
IMAGE_REPOSITORY_NAME=frontend
IMAGE_DIGEST=sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef
IMAGE_MANIFEST='{"provider":"docker-hub","registry":"docker.io","namespace":"example","tagPrefix":"release/v",
  "images":{"one":{"name":"frontend","project":"Example.Web"},"two":{"name":"backend","project":"Example.Api"}}}'
valid_registry_settings docker-hub <<< "$IMAGE_MANIFEST"
expect_rejection valid_registry_settings docker-hub <<< "${IMAGE_MANIFEST/docker.io/registry.example.test}"
expect_rejection valid_registry_settings docker-hub <<< "${IMAGE_MANIFEST/backend/frontend}"
expect_rejection valid_registry_settings docker-hub <<< "${IMAGE_MANIFEST/Example.Web/..}"
expect_rejection valid_registry_settings docker-hub <<< "${IMAGE_MANIFEST/frontend/}"
expect_rejection valid_registry_settings unknown <<< "$IMAGE_MANIFEST"
valid_registry_environment docker-hub false github-hosted
valid_registry_environment private-oci true self-hosted
expect_rejection valid_registry_environment docker-hub true self-hosted
expect_rejection valid_registry_environment private-oci false self-hosted
expect_rejection valid_registry_environment private-oci true github-hosted
expect_rejection valid_registry_environment private-oci '' self-hosted

pin="${IMAGE_DIGEST#sha256:}"
private="$(jq -c --arg pin "$pin" '. + {
  provider:"private-oci", registry:"registry.example.test:5443", namespace:"example/app",
  generator:"mirrors/sbom", generatorSha256:$pin, evidenceSha256:$pin, retention:"staging-only"
}' <<< "$IMAGE_MANIFEST")"
valid_registry_settings private-oci <<< "$private"
expect_rejection valid_registry_settings docker-hub <<< "$private"
expect_rejection valid_registry_settings private-oci <<< "${private/staging-only/delete-digest}"
expect_rejection valid_registry_settings private-oci <<< "${private/evidenceSha256/unknown}"
for invalid in docker.io index.docker.io host 'registry.example.test:99999' 'user@registry.example.test' 'registry.example.test/path'; do
  expect_rejection valid_registry_settings private-oci <<< "${private/registry.example.test:5443/$invalid}"
done

(
  IMAGE_PROVIDER=private-oci
  RUNNER_TEMP=/example
  DOCKER_CONFIG=/example/runner
  BUILDX_CONFIG="$PWD"
  BUILDX_BUILDER=example
  use_private_builder
  [[ "$DOCKER_CONFIG" == /example/image-release && "$BUILDX_CONFIG" == "$PWD" && "$BUILDX_BUILDER" == example ]]
  if (unset BUILDX_BUILDER; use_private_builder) 2>/dev/null; then fail "Accepted an implicit builder"; fi
)
builder='Name: example
Driver: docker-container
Nodes:
Name: example0
Status: running
Platforms: linux/amd64*, linux/arm/v7
Name: example1
Status: running
Platforms: linux/386, linux/arm64'
valid_private_builder example <<< "$builder"
valid_private_builder example <<< $'Name: example\nNodes:\nName: example0\nStatus: running\nPlatforms: linux/arm64*, linux/amd64'
expect_rejection valid_private_builder other <<< "$builder"
expect_rejection valid_private_builder example <<< "${builder/arm64/arm64v8}"
expect_rejection valid_private_builder example <<< "${builder/amd64/386}"
expect_rejection valid_private_builder example <<< "${builder/running/stopped}"
expect_rejection valid_private_builder example <<< "$builder"$'\nError: unavailable'

capabilities='{"egress":"isolated","redirects":false,"scanner":"offline","scannerAccess":"pull-only","attestations":"private",
  "immutableVersions":true,"stagingRetention":"through-recovery"}'
valid_private_capabilities <<< "$capabilities"
expect_rejection valid_private_capabilities <<< "${capabilities/false/true}"
expect_rejection valid_private_capabilities <<< "${capabilities/offline/public}"
expect_rejection valid_private_capabilities <<< "${capabilities/pull-only/write}"
expect_rejection valid_private_capabilities <<< "${capabilities/through-recovery/immediate}"
sarif='{"version":"2.1.0","runs":[{"tool":{"driver":{"name":"example"}},"results":[]}]}'
valid_private_sarif <<< "$sarif"
sarif="$(jq -c '.runs[0].invocations = [{executionSuccessful:true},{executionSuccessful:true}]' <<< "$sarif")"
valid_private_sarif <<< "$sarif"
expect_rejection valid_private_sarif <<< "${sarif/true/false}"
expect_rejection valid_private_sarif <<< "${sarif/executionSuccessful/unknown}"
expect_rejection valid_private_sarif <<< "$(jq -c '.runs[0].results = [{}]' <<< "$sarif")"
expect_rejection valid_private_sarif <<< "$sarif $sarif"
receipt="$(jq -cn --arg digest "$IMAGE_DIGEST" '{operation:"scan", digest:$digest, verified:true, findings:0, privateSarif:true}')"
valid_private_receipt scan "$IMAGE_DIGEST" <<< "$receipt"
expect_rejection valid_private_receipt scan "${IMAGE_DIGEST%?}0" <<< "$receipt"
expect_rejection valid_private_receipt provenance "$IMAGE_DIGEST" <<< "$receipt"
expect_rejection valid_private_receipt scan "$IMAGE_DIGEST" <<< "${receipt/true/false}"
expect_rejection valid_private_receipt scan "$IMAGE_DIGEST" <<< "${receipt/\"findings\":0/\"findings\":1}"
commit="${pin:0:40}"
provenance="$(jq -cn --arg digest "$IMAGE_DIGEST" --arg commit "$commit" \
  '{operation:"provenance", digest:$digest, verified:true, commit:$commit}')"
valid_private_receipt provenance "$IMAGE_DIGEST" "$commit" <<< "$provenance"
expect_rejection valid_private_receipt provenance "$IMAGE_DIGEST" "${commit%?}0" <<< "$provenance"
proof="$(jq -cn --arg digest "$IMAGE_DIGEST" --arg pin "$pin" '{operation:"sbom", digest:$digest, verified:true, sbomSha256:$pin}')"
valid_private_receipt sbom "$IMAGE_DIGEST" "$pin" <<< "$proof"
expect_rejection valid_private_receipt sbom "$IMAGE_DIGEST" "${pin%?}0" <<< "$proof"

OPERATION=preflight
valid_release_target
OPERATION=exact IMAGE_REPOSITORY_NAME=backend valid_release_target
IMAGE_MANIFEST="$private" DOCKER_REGISTRY=registry.example.test:5443 IMAGE_REPOSITORY_PREFIX=example/app valid_release_target
IMAGE_MANIFEST="$private" expect_rejection valid_release_target
IMAGE_MANIFEST="$private" DOCKER_REGISTRY=other.example.test IMAGE_REPOSITORY_PREFIX=example/app expect_rejection valid_release_target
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
expect_rejection release_index_version 307 <<< "$index"
expect_rejection release_index_version 429 <<< "$missing"
expect_rejection release_index_version 200 <<< "$missing"
expect_rejection release_index_version 200 <<< "$index $index"
expect_rejection release_index_version 200 <<< "${index/digest/missing}"
expect_rejection release_index_version 200 <<< "${index/1.2.9/latest}"
expect_rejection release_index_version 200 <<< "${index/annotations/labels}"

# Derive the expected explicit checks from the local staging inventory.
actions="$(dirname -- "${BASH_SOURCE[0]}")/.."
targets="$(yq -o=json '.runs.steps | map(select(.uses == "$/.github/actions/docker-stage-scan") | .with.target)' \
  "$actions/docker-stage-scan-all/action.yml")"
jq -e --argjson targets "$targets" '
  ($targets | length > 0 and length == (unique | length)) and
  (if .provider == "docker-hub" then (.images | keys) == ($targets | sort)
   else .provider == "private-oci" and (.settingsSha256 | test("^[0-9a-f]{64}\\z")) end)' \
  "$actions/docker-stage-scan-all/registry.json" >/dev/null || fail "Check image inventory"
yq -o=json '.runs.steps' "$actions/docker-attest-all/action.yml" | jq -e --argjson targets "$targets" '
  [.[] | select(.uses == "$/.github/actions/docker-attest") | [.with.target, .with["image-digest"]]] ==
  [$targets[] | [., "${{ inputs.\(.)-image-digest }}"]]' >/dev/null || fail "Check image attestations"
yq -o=json '.runs.steps' "$actions/docker-promote-all/action.yml" | jq -e --argjson targets "$targets" \
  --arg promote "inputs.phase == 'promote'" \
  --arg stable "inputs.phase == 'promote' && !contains(inputs.version, '-')" '
  def image: [., "${{ inputs.\(.)-image-digest }}"];
  [.[] | select(.uses == "$/.github/actions/docker-promote") |
    [.with.operation, .["if"], [.with.target, .with["image-digest"]]]] == [
    ($targets[] | ["preflight", null, image]),
    ($targets[] | ["exact", $promote, image]),
    ($targets[] | ["alias", $stable, image])
  ]' >/dev/null || fail "Check Docker preflights, digest bindings and promotion order"

# Exercise the single-image operation with registry I/O replaced.
sample=frontend
nexus=backend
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
[[ ${#writes[@]} == 0 && "$trace" == *"Cannot preflight"* && "$trace" != *"WRITE "* ]]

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
[[ "$trace" == *"mislabeled"* && "$trace" != *"WRITE "* ]]
published["example/$sample:$preview_digest"]="$preview_digest"
release_image preflight "$sample" "$preview_digest"
release_image exact "$sample" "$preview_digest"
[[ "${writes[*]}" == "example/$sample:$RELEASE_VERSION" ]]
[[ "${published[example/$sample:1.2]}" == "$IMAGE_DIGEST" ]]

# A private retry must reuse the original staged digest and leave stable tags alone.
DOCKER_REGISTRY=registry.example.test:5443
IMAGE_REPOSITORY_PREFIX=example/app
IMAGE_MANIFEST="$private"
published["example/app/$sample:$preview_digest"]="$preview_digest"
published["example/app/$sample:1.2"]="$IMAGE_DIGEST"
writes=()
release_image preflight "$sample" "$preview_digest"
release_image exact "$sample" "$preview_digest"
release_image preflight "$sample" "$preview_digest"
release_image exact "$sample" "$preview_digest"
[[ "${writes[*]}" == "example/app/$sample:$RELEASE_VERSION" ]]
[[ "${published[example/app/$sample:1.2]}" == "$IMAGE_DIGEST" ]]
