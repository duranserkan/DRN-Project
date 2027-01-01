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

GITHUB_REF=refs/tags/release/v1.2.10-preview007
RELEASE_VERSION=1.2.10-preview007
OPERATION=exact valid_release_target
OPERATION=alias expect_rejection valid_release_target
GITHUB_REF=refs/tags/release/v1.2.10-preview7 RELEASE_VERSION=1.2.10-preview7 expect_rejection valid_release_target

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
