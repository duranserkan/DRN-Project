set -euo pipefail

source "$GITHUB_ACTION_PATH/version.sh"
if [[ "$GITHUB_REF" != "refs/tags/$GITHUB_REF_NAME" ]] || ! valid_release_tag "$GITHUB_REF_NAME"; then
  echo "Invalid release tag: $GITHUB_REF_NAME"
  exit 1
fi

version="${GITHUB_REF_NAME#"$release_tag_prefix"}"
echo "version=$version" >> "$GITHUB_OUTPUT"
echo "release-line=${version%.*}" >> "$GITHUB_OUTPUT"

# Stable releases compare to stable tags. Previews can also use an earlier preview of the same version.
tags="$(git -c versionsort.suffix=-preview tag --merged HEAD --sort=-version:refname --list "$release_tag_prefix*")"
head="$(git rev-parse HEAD)"
found_current=false
found_candidate=false
actions="repos/$GITHUB_REPOSITORY/actions"
while IFS= read -r tag; do
  if [[ "$tag" == "$GITHUB_REF_NAME" ]]; then
    found_current=true
    continue
  fi
  if [[ "$found_current" != true ]] || ! valid_release_tag "$tag"; then continue; fi
  workflow=release.yml
  if [[ "$tag" == *-preview* ]]; then
    [[ "$GITHUB_REF_NAME" == "${tag%-preview*}"-preview* ]] || continue
    workflow=release-preview.yml
  fi
  candidate="$(git rev-parse "refs/tags/$tag^{commit}")"
  [[ "$candidate" != "$head" ]] || continue
  found_candidate=true

  # A retried tag can point at a different commit. Match both before trusting the run.
  runs="$(gh api --paginate "$actions/workflows/$workflow/runs?event=push&status=success&head_sha=$candidate&per_page=100" |
    jq -r --arg tag "$tag" --arg sha "$candidate" '
      .workflow_runs[] | select(.head_branch == $tag and .head_sha == $sha and .conclusion == "success") | .id')"
  [[ -n "$runs" ]] || continue

  # A skipped publish job does not prove that the release was published.
  while IFS= read -r run; do
    [[ "$run" =~ ^[0-9]+$ ]] || { echo "::error::Invalid release run ID"; exit 1; }
    published="$(gh api --paginate "$actions/runs/$run/jobs?per_page=100" |
      jq -s 'any(.[].jobs[]; .name == "publish" and .conclusion == "success")')"
    [[ "$published" == true ]] || continue
    echo "Dependency review baseline: $tag ($candidate), published by run $run"
    echo "previous-commit=$candidate" >> "$GITHUB_OUTPUT"
    exit 0
  done <<< "$runs"
done <<< "$tags"
[[ "$found_current" == true ]] || { echo "::error::Release tag missing from history"; exit 1; }
if [[ "$found_candidate" == true ]]; then
  echo "::error::Earlier release tags exist but no successful publication could be verified"
  exit 1
fi
echo "previous-commit=0000000000000000000000000000000000000000" >> "$GITHUB_OUTPUT"
