set -euo pipefail
source "$(dirname -- "${BASH_SOURCE[0]}")/version.sh"

release_tag_for_branch release/v0.10.0 master
release_tag_for_branch release/v1.2.3-preview007 develop
if release_tag_for_branch release/v1.2.3 develop ||
   release_tag_for_branch release/v1.2.3-preview007 master ||
   release_tag_for_branch release/v1.2.3 feature; then
  echo "::error::Accepted a release tag on the wrong branch"
  exit 1
fi

for tag in v1.2.3 release/v01.2.3 release/v1.02.3 release/v1.2.03 release/v1.2.3-preview7 release/v1.2.3-preview0007; do
  if valid_release_tag "$tag"; then
    echo "::error::Accepted malformed release tag $tag"
    exit 1
  fi
done
