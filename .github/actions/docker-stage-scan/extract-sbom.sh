set -euo pipefail

source "$GITHUB_ACTION_PATH/../docker-promote/release-policy.sh"
select_image "${TARGET:?Missing image selector}"
immutable_image="$DOCKER_REGISTRY/$IMAGE_REPOSITORY_PREFIX/$IMAGE_REPOSITORY_NAME@$IMAGE_DIGEST"
if [[ "$IMAGE_PROVIDER" == private-oci ]]; then
  use_private_builder
  cd "$DOCKER_CONFIG"
  prefix="$TARGET"
else
  mkdir -p artifacts/sbom
  prefix="artifacts/sbom/$IMAGE_REPOSITORY_NAME"
fi
raw_sbom="$(docker buildx imagetools inspect "$immutable_image" --format '{{json .SBOM}}' 2>/dev/null)"

for arch in amd64 arm64; do
  file="$prefix.linux-$arch.spdx.json"
  jq -L "$GITHUB_ACTION_PATH" -se --arg arch "$arch" 'include "platforms";
    select(length == 1) | .[0] | platform_sbom($arch)' <<< "$raw_sbom" > "$file" 2>/dev/null ||
    fail "Missing or invalid linux/$arch SPDX 2.3 SBOM"
  echo "linux-$arch-sbom-path=$file" >> "$GITHUB_OUTPUT"
done
