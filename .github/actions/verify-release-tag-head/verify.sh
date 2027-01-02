set -euo pipefail

source "$GITHUB_ACTION_PATH/../release-version-from-tag/version.sh"
if [[ "$GITHUB_EVENT_NAME" != push || "$GITHUB_REF" != refs/tags/* ]] ||
   ! release_tag_for_branch "${GITHUB_REF#refs/tags/}" "$SOURCE_BRANCH"; then
  echo "::error::Expected a release tag push for this branch"
  exit 1
fi

head="$(git rev-parse --verify HEAD)"
event="$(git rev-parse --verify "${GITHUB_SHA}^{commit}")"
branch="refs/heads/$SOURCE_BRANCH"
# One advertisement covers both refs. Annotated tags have a separate peeled entry.
refs="$(timeout 30s git -c credential.helper= -c 'credential.helper=!gh auth git-credential' \
  ls-remote --exit-code "$GITHUB_SERVER_URL/$GITHUB_REPOSITORY.git" "$branch" "$GITHUB_REF" "$GITHUB_REF^{}")"
branch_sha='' tag_sha='' peeled=''
while IFS=$'\t' read -r sha ref; do
  case "$ref" in
    "$branch") branch_sha="$sha" ;;
    "$GITHUB_REF") tag_sha="$sha" ;;
    "$GITHUB_REF^{}") peeled="$sha" ;;
  esac
done <<< "$refs"

if [[ -z "$tag_sha" || "${peeled:-$tag_sha}" != "$head" || "$branch_sha" != "$head" || "$event" != "$head" ]]; then
  echo "::error::Release refs no longer authorize this checkout"
  echo "branch=$branch_sha tag=${peeled:-$tag_sha} event=$event checkout=$head"
  exit 1
fi
