set -euo pipefail

source "$GITHUB_ACTION_PATH/../docker-promote/release-policy.sh"
select_image "${TARGET:?Missing image selector}"
[[ "$IMAGE_DIGEST" =~ ^sha256:[0-9a-f]{64}$ ]] || fail "Invalid staged image digest"
if [[ "$IMAGE_PROVIDER" == private-oci ]]; then use_private_builder; fi

staged_image="${DOCKER_REGISTRY}/${IMAGE_REPOSITORY_PREFIX}/${IMAGE_REPOSITORY_NAME}:staged-${RELEASE_VERSION}-run-${GITHUB_RUN_ID}-${GITHUB_RUN_ATTEMPT}"
if [[ "$RECOVERY" == true ]]; then
  staged_image="${DOCKER_REGISTRY}/${IMAGE_REPOSITORY_PREFIX}/${IMAGE_REPOSITORY_NAME}@${IMAGE_DIGEST}"
fi
manifest_json=""
resolved_digest=""
for attempt in 1 2 3; do
  if manifest_json="$(docker buildx imagetools inspect "$staged_image" --format '{{json .Manifest}}' 2>/dev/null)" &&
    resolved_digest="$(
      printf '%s\n' "$manifest_json" |
        jq -ser 'select(length == 1) | .[0].digest | strings | select(test("^sha256:[0-9a-f]{64}\\z"))' 2>/dev/null
    )" && [[ "$resolved_digest" == "$IMAGE_DIGEST" ]]; then
    break
  fi
  if [[ "$attempt" -lt 3 ]]; then
    sleep 2
  fi
done

if [[ "$resolved_digest" != "$IMAGE_DIGEST" ]]; then
  echo "::error::Staged index differs from the expected digest"
  exit 1
fi

outputs="$(jq -L "$GITHUB_ACTION_PATH" -er 'include "platforms";
  platform_digests | to_entries[] | "linux-\(.key)-image-digest=\(.value)"' <<< "$manifest_json" 2>/dev/null)" ||
  fail "Expected distinct linux/amd64 and linux/arm64 manifests with valid digests"
printf 'digest=%s\n%s\n' "$IMAGE_DIGEST" "$outputs" >> "$GITHUB_OUTPUT"
