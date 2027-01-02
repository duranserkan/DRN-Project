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
  "images":{"one":"frontend","two":"backend"}}'
bindings='["one","two"]'
valid_registry_settings docker-hub "$bindings" <<< "$IMAGE_MANIFEST"
expect_rejection valid_registry_settings docker-hub "$bindings" <<< "${IMAGE_MANIFEST/docker.io/registry.example.test}"
expect_rejection valid_registry_settings docker-hub "$bindings" <<< "${IMAGE_MANIFEST/backend/frontend}"
expect_rejection valid_registry_settings docker-hub "$bindings" <<< "${IMAGE_MANIFEST/one/..}"
expect_rejection valid_registry_settings docker-hub "$bindings" <<< "${IMAGE_MANIFEST/frontend/}"
expect_rejection valid_registry_settings unknown "$bindings" <<< "$IMAGE_MANIFEST"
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
valid_registry_settings private-oci "$bindings" <<< "$private"
expect_rejection valid_registry_settings docker-hub "$bindings" <<< "$private"
expect_rejection valid_registry_settings private-oci "$bindings" <<< "${private/staging-only/delete-digest}"
expect_rejection valid_registry_settings private-oci "$bindings" <<< "${private/evidenceSha256/unknown}"
for invalid in docker.io index.docker.io host 'registry.example.test:99999' 'user@registry.example.test' 'registry.example.test/path'; do
  expect_rejection valid_registry_settings private-oci "$bindings" <<< "${private/registry.example.test:5443/$invalid}"
done

# Both providers must bind exactly the declared app directories, regardless of JSON key order.
for settings in "$IMAGE_MANIFEST" "$private"; do
  provider="$(jq -er '.provider' <<< "$settings")"
  valid_registry_settings "$provider" "${bindings/one/web--2}" <<< "${settings/one/web--2}"
  expect_rejection valid_registry_settings "$provider" "${bindings/one/web-}" <<< "${settings/one/web-}"
  valid_registry_settings "$provider" "${bindings/one/Example.Web}" <<< "${settings/one/Example.Web}"
  valid_registry_settings "$provider" "$bindings" <<< "$(jq -c '.images |= {two,one}' <<< "$settings")"
  expect_rejection valid_registry_settings "$provider" "$bindings" <<< "${settings/two/Two}"
  expect_rejection valid_registry_settings "$provider" "$bindings" <<< "${settings/two/other}"
  expect_rejection valid_registry_settings "$provider" "$bindings" <<< "$(jq -c 'del(.images.two)' <<< "$settings")"
  extra="$(jq -c '.images.other = "other"' <<< "$settings")"
  expect_rejection valid_registry_settings "$provider" "$bindings" <<< "$extra"
done

(
  IMAGE_PROVIDER='private-oci'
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
OPERATION='alias' valid_release_target
OPERATION=latest expect_rejection valid_release_target
GITHUB_EVENT_NAME=pull_request expect_rejection valid_release_target
RELEASE_VERSION=1.2.11 expect_rejection valid_release_target
IMAGE_DIGEST='' expect_rejection valid_release_target
DOCKER_REGISTRY=example.org expect_rejection valid_release_target
IMAGE_REPOSITORY_PREFIX=../example expect_rejection valid_release_target
IMAGE_REPOSITORY_NAME=other expect_rejection valid_release_target
valid_exact_tag '' absent
valid_exact_tag "$IMAGE_DIGEST" "$RELEASE_VERSION"
OPERATION='alias' valid_exact_tag "$IMAGE_DIGEST" "$RELEASE_VERSION"
OPERATION='alias' expect_rejection valid_exact_tag '' absent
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

# A release requires a nonempty set of approved destinations.
actions="$(dirname -- "${BASH_SOURCE[0]}")/.."
declared="$(repository_image_targets)"
jq -e 'length > 0' <<< "$declared" >/dev/null || fail "Missing release image inventory"
policy="$actions/docker-stage-scan-all/registry.json"
case "$(jq -ser 'select(length == 1) | .[0].provider | strings' "$policy")" in
  docker-hub) valid_registry_settings docker-hub "$declared" < "$policy" || fail "Check image bindings" ;;
  private-oci) jq -e '.settingsSha256 | test("^[0-9a-f]{64}\\z")' "$policy" >/dev/null || fail "Check private image pin" ;;
  *) fail "Check image provider" ;;
esac

# Each phase receives the same inventory. Every exact tag must succeed before any alias.
yq -o=json '.runs.steps' "$actions/docker-promote-all/action.yml" | jq -e \
  --arg promote "inputs.phase == 'promote'" \
  --arg stable "inputs.phase == 'promote' && !contains(inputs.version, '-')" '
  def phase($operation; $guard): [$operation, $guard, "${{ inputs.version }}", "${{ inputs.images }}"];
  all(.[]; (.["continue-on-error"] // false) == false) and
  [.[] | select(.uses == "$/.github/actions/docker-promote") |
    [.with.operation, .["if"], .with.version, .with.images]] ==
  [phase("preflight"; null), phase("exact"; $promote), phase("alias"; $stable)]' >/dev/null ||
  fail "Check Docker preflights, digest bindings and promotion order"

# Deliberately reverse registry key order. Cleanup and promotion follow the repository.
IMAGE_TARGETS="$(jq -c 'reverse' <<< "$bindings")"
api_digest="${IMAGE_DIGEST%?}0"
preview_digest="${IMAGE_DIGEST%?}1"
scanned="$(jq -cn --arg api "$api_digest" --arg web "$IMAGE_DIGEST" '[{name:"two",digest:$api},{name:"one",digest:$web}]')"
[[ "$(ordered_repositories)" == $'backend\nfrontend' ]]
expect_rejection promotion_plan '[]'
expect_rejection promotion_plan "$scanned $scanned"
expect_rejection promotion_plan "$(jq -c 'reverse' <<< "$scanned")"
expect_rejection promotion_plan "$(jq -c '.[0:1]' <<< "$scanned")"
expect_rejection promotion_plan "$(jq -c '.[1].name = "two"' <<< "$scanned")"
expect_rejection promotion_plan "$(jq -c '.[1].digest = "sha256:bad"' <<< "$scanned")"
expect_rejection promotion_plan "$(jq -c '.[1].repository = "other"' <<< "$scanned")"

# Exercise ordered dispatch and the single-image operation with registry I/O replaced.
declare -A versions=(["$IMAGE_DIGEST"]=1.2.10 ["$api_digest"]=1.2.10 ["$preview_digest"]=1.2.10-preview007)
declare -A published=(["example/frontend:$IMAGE_DIGEST"]="$IMAGE_DIGEST" ["example/backend:$api_digest"]="$api_digest")
writes=()
opened=()
open_repository() { opened+=("$1"); }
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
release_images preflight "$scanned"
[[ "${opened[*]}" == "example/backend example/frontend" ]]
published["example/frontend:1.2.10"]="$api_digest"
if trace="$(release_images preflight "$scanned" 2>&1)"; then fail "Accepted a conflicting image version"; fi
[[ ${#writes[@]} == 0 && "$trace" == *"Cannot preflight"* && "$trace" != *"WRITE "* ]]

# Interrupt each pass after the first write. A retry must write each tag exactly once overall.
published["example/frontend:1.2.10"]=''
release_image exact backend "$api_digest"
release_images exact "$scanned"
[[ "${writes[*]}" == "example/backend:1.2.10 example/frontend:1.2.10" ]]
writes=()
release_image alias backend "$api_digest"
release_images alias "$scanned"
[[ "${writes[*]}" == "example/backend:1.2 example/frontend:1.2" ]]

RELEASE_VERSION=1.2.10-preview007
GITHUB_REF="refs/tags/release/v$RELEASE_VERSION"
OPERATION=exact valid_release_target
OPERATION='alias' expect_rejection valid_release_target
GITHUB_REF=refs/tags/release/v1.2.10-preview7 RELEASE_VERSION=1.2.10-preview7 expect_rejection valid_release_target

# The stable index is available, but its version cannot satisfy preview preflight.
writes=()
if trace="$(release_images preflight "$scanned" 2>&1)"; then fail "Accepted a stable index for preview"; fi
[[ "$trace" == *"mislabeled"* && "$trace" != *"WRITE "* ]]

# A single-image preview needs no placeholders for removed targets.
IMAGE_TARGETS="$(jq -c '.[0:1]' <<< "$bindings")"
IMAGE_MANIFEST="$(jq -c 'del(.images.two)' <<< "$IMAGE_MANIFEST")"
valid_registry_settings docker-hub "$IMAGE_TARGETS" <<< "$IMAGE_MANIFEST"
preview="$(jq -cn --arg digest "$preview_digest" '[{name:"one",digest:$digest}]')"
published["example/frontend:$preview_digest"]="$preview_digest"
release_images preflight "$preview"
release_images exact "$preview"
[[ "${writes[*]}" == "example/frontend:$RELEASE_VERSION" ]]
[[ "${published[example/frontend:1.2]}" == "$IMAGE_DIGEST" ]]

# A private retry must reuse the original staged digest and leave stable tags alone.
DOCKER_REGISTRY=registry.example.test:5443
IMAGE_REPOSITORY_PREFIX=example/app
IMAGE_MANIFEST="$(jq -c 'del(.images.two)' <<< "$private")"
valid_registry_settings private-oci "$IMAGE_TARGETS" <<< "$IMAGE_MANIFEST"
published["example/app/frontend:$preview_digest"]="$preview_digest"
published["example/app/frontend:1.2"]="$IMAGE_DIGEST"
writes=()
release_images preflight "$preview"
release_images exact "$preview"
release_images preflight "$preview"
release_images exact "$preview"
[[ "${writes[*]}" == "example/app/frontend:$RELEASE_VERSION" ]]
[[ "${published[example/app/frontend:1.2]}" == "$IMAGE_DIGEST" ]]
