set -euo pipefail
# The base branch can approve one upgrade before the PR changes all three pins.
current="$GITHUB_WORKSPACE/.node-version"
next="$GITHUB_ACTION_PATH/next-node-version"
[[ -e "$next" || -L "$next" ]] || next="$current"
for file in "$current" "$next" "$REPOSITORY/.node-version"; do
  [[ -f "$file" && ! -L "$file" ]] || { echo "::error::Expected a regular Node pin or package file"; exit 1; }
done
version="$(jq -L "$GITHUB_ACTION_PATH" -ner --rawfile current "$current" --rawfile next "$next" \
  --rawfile requested "$REPOSITORY/.node-version" 'include "node-version"; approved_node($current; $next; $requested)')"
while IFS= read -r package; do
  for file in "$package/package.json" "$package/package-lock.json"; do
    [[ -f "$file" && ! -L "$file" ]] || { echo "::error::Expected a regular package file"; exit 1; }
  done
  jq -L "$GITHUB_ACTION_PATH" -ne --arg version "$version" \
    --slurpfile manifest "$package/package.json" --slurpfile lock "$package/package-lock.json" '
    include "node-version"; matching_engines($version; $manifest; $lock)
  ' >/dev/null || {
    echo "::error::Align .node-version with both package and lockfile Node engines"
    exit 1
  }
done <<< "$PACKAGES"
echo "version=$version" >> "$GITHUB_OUTPUT"
