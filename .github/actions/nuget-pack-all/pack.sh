set -euo pipefail
source "$GITHUB_ACTION_PATH/../release-version-from-tag/version.sh"
[[ "$PACKAGE_VERSION" =~ $release_version_pattern ]] ||
  { echo "::error::Invalid package version"; exit 1; }

# The CodeQL build runs first. Use only unchanged, tracked inputs from the release commit.
require_release_file() {
  [[ -f "$1" && "$(realpath -e -- "$1")" == "$GITHUB_WORKSPACE/$1" ]]
  git cat-file blob "$GITHUB_SHA:$1" | cmp -s - "$1"
}
settings=.github/actions/ci-settings
policy=.github/actions/nuget-pack-all/release.json
require_release_file "$settings/contract.jq"
require_release_file "$settings/repository.json"
require_release_file "$policy"
provider="$(jq -L "$settings" -ser 'include "contract";
  select(length == 1) | .[0] | select(valid_nuget_destination) | .provider' "$policy")"
[[ ( "$provider" == nuget.org && "$PRIVATE_REPOSITORY" == false ) ||
   ( "$provider" == private-immutable && "$PRIVATE_REPOSITORY" == true ) ]] ||
  { echo "::error::Publication policy and repository visibility disagree"; exit 1; }
packages="$(jq -L "$settings" -ser 'include "contract";
  select(length == 1) | .[0].packages | select(valid_release_packages) | .[]' "$settings/repository.json")"
commit_info="$(git --no-pager log -1 --format="  %n  %n## Commit Info  %nAuthor: %an  %nDate: %ai  %nHash: %H" "$GITHUB_SHA")"
[[ "$commit_info" == *"Hash: $GITHUB_SHA" ]]
check_project() {
  local file
  files=("$1"/{PACKAGE-DESCRIPTION,README.md,RELEASE-NOTES.md})
  require_release_file "$1/$1.csproj"
  for file in "${files[@]}"; do
    require_release_file "$file"
  done
}
while IFS= read -r id; do
  check_project "$id"
done <<< "$packages"
[[ "$(realpath -m -- artifacts/packages)" == "$GITHUB_WORKSPACE/artifacts/packages" ]]
mkdir -p artifacts/packages

# Restore each project's documents on success or failure before touching the next project.
pack_project() (
  check_project "$1"
  trap 'git restore --source="$GITHUB_SHA" --worktree -- "${files[@]}"' EXIT
  for file in "${files[@]}"; do
    printf '%s\n' "$commit_info" >> "$file"
  done
  dotnet pack "$1/$1.csproj" --configuration Release "/p:Version=$PACKAGE_VERSION" --no-build --output artifacts/packages
)
while IFS= read -r id; do
  pack_project "$id" </dev/null
done <<< "$packages"
