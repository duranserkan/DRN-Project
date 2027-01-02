# Validate the checked-out paths as well as the committed inventory.
set -euo pipefail
root="$GITHUB_WORKSPACE"
case "$SOURCE" in
  .) ;;
  src) root="$root/src" ;;
  *) echo "::error::Expected the workspace root or src as the source checkout"; exit 1 ;;
esac

trusted="$(git -C "$GITHUB_WORKSPACE" rev-parse HEAD)"
source_revision="$(git -C "$root" rev-parse HEAD)"
printf 'Trusted CI revision %s\nSource revision %s\n' "$trusted" "$source_revision"
config="$(bash "$GITHUB_ACTION_PATH/resolve.sh" "$GITHUB_WORKSPACE" "$trusted" "$SOURCE")" || {
  echo "::error file=.github/actions/ci-settings/repository.json::Cannot resolve the trusted CI inventory. Check the preceding inventory error."
  exit 1
}
paths="$(jq -L "$GITHUB_ACTION_PATH" -er 'include "contract"; required_paths' <<< "$config")"
while IFS= read -r path; do
  [[ -f "$root/$path" && "$(realpath -e -- "$root/$path")" == "$root/$path" ]] || {
    echo "::error file=$path::Required CI file $path is missing or linked in the source checkout. Check repository.json."
    exit 1
  }
done <<< "$paths"
jq -r '"solution=\(.solution)", "frontends=\(.frontends | tojson)", "backendTests=\(.backendTests | tojson)",
  "images=\(.images | tojson)", "reports=\(.backendTests | map("coverage-" + . + ".xml") | join(","))"' <<< "$config" >> "$GITHUB_OUTPUT"

if [[ "$PUBLISH_SUMMARY" == true ]]; then
  jq -r --arg trusted "$trusted" --arg source "$source_revision" '
    "### CI inventory",
    "| Configuration | Value |", "| --- | --- |",
    "| Source revision | `\($source)` |",
    "| Trusted CI revision | `\($trusted)` |",
    "| Solution | `\(.solution)` |",
    "| Backend suites | \(.backendTests | length) |",
    "| Frontends | \(.frontends | length) |",
    "| Browser host | `\(.browserHost // "None")` |",
    "| NuGet packages | \(.packages | length) |",
    "| Docker images | \(.images | length) |"' <<< "$config" >> "$GITHUB_STEP_SUMMARY"
fi
