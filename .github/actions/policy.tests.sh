# Run the proposed checks only after trusted validation in the secretless PR job.
set -euo pipefail
root="$1"
revision="$2"
cd "$root/.github/actions"

jq -L scan-nuget-vulnerabilities --run-tests scan-nuget-vulnerabilities/report.test
jq -L ci-settings --run-tests ci-settings/contract.test
jq -L restore-frontend-assets --run-tests restore-frontend-assets/receipts.test
jq -L publish-release --run-tests publish-release/frontend.test

# Compare the proposed sequence with the same commit's inventory, even on a sparse checkout.
inventory="$(bash ci-settings/resolve.sh "$root" "$revision")"
git -C "$root" cat-file blob "$revision:.github/actions/dotnet-test-all/action.yml" |
  yq -o=json '.runs.steps' - |
  jq -e --argjson inventory "$inventory" '
    [.[] | select(.uses == "./.github/actions/dotnet-test") | [.with.suite, .with.project, .if]] ==
    [$inventory.suites | to_entries[] | [.value.name, "${{ fromJSON(inputs.suites)[\(.key)].project }}", null]]' >/dev/null ||
  { echo "::error::Backend test steps must match the ordered inventory"; exit 1; }

pwsh -NoProfile -NonInteractive -File nuget-dependency-policy/RestorePolicy.Tests.ps1
bash docker-promote/release-policy.tests.sh
pwsh -NoProfile -NonInteractive -File publish-release/NuGetPolicy.Tests.ps1
