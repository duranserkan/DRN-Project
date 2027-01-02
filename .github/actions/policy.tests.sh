# Run the proposed checks only after trusted validation in the secretless PR job.
set -euo pipefail
root="$1"
revision="$2"
cd "$root/.github/actions"

jq -L scan-nuget-vulnerabilities --run-tests scan-nuget-vulnerabilities/report.test
jq -L ci-settings --run-tests ci-settings/contract.test
jq -L restore-frontend-assets --run-tests restore-frontend-assets/receipts.test
jq -L publish-release --run-tests publish-release/frontend.test
jq -L docker-stage-scan-all -L ci-settings --run-tests docker-stage-scan-all/dispatch.test

# The same fail-fast loop handles plain tests and coverage for any suite list.
steps="$(git -C "$root" cat-file blob "$revision:.github/actions/dotnet-test-all/action.yml" |
  yq -o=json '.runs.steps' -)"
jq -e '
    length == 1 and (.[0] | .shell == "bash" and .["if"] == null and (.["continue-on-error"] // false) == false and
      .["working-directory"] == "${{ inputs.working-directory }}" and
      .env.BACKEND_TESTS == "${{ inputs.backendTests }}" and .env.COVERAGE == "${{ inputs.coverage }}" and
      (.run | startswith("set -euo pipefail")))' <<< "$steps" >/dev/null ||
  { echo "::error::Check required suite execution and coverage bindings"; exit 1; }

# Exercise the proposed step even when PR validation ran the base action or the checkout is sparse.
(
  dispatch="$(jq -er '.[0].run' <<< "$steps")"
  export GITHUB_WORKSPACE="$root" TRUSTED_REVISION="$revision"
  fixture="$(mktemp -d)"
  trap 'rm -f -- "$fixture"/{Example.Z/Example.Z.csproj,Example.A/Example.A.csproj,calls}; rmdir -- "$fixture"/{Example.Z,Example.A} "$fixture"' EXIT
  cd "$fixture"
  mkdir Example.Z Example.A
  touch Example.Z/Example.Z.csproj Example.A/Example.A.csproj
  dotnet() {
    printf '[%s]' "$@" >> calls
    printf '\n' >> calls
    if [[ "$FAIL_FIRST" == true ]]; then return 17; fi
  }
  export -f dotnet

  first='"Example.Z"'
  last='"Example.A"'
  check_dispatch() {
    local status=0
    : > calls
    BACKEND_TESTS="$1" FAIL_FIRST="$2" bash -eo pipefail -c "$dispatch" </dev/null || status=$?
    if [[ "$status" != "$3" || "$(<calls)" != "$4" ]]; then
      echo "::error::Unexpected backend dispatch (coverage=$COVERAGE, fail-first=$2, status=$status)"
      exit 1
    fi
  }
  for COVERAGE in false true; do
    export COVERAGE
    if [[ "$COVERAGE" == true ]]; then
      prefix='[tool][run][dotnet-coverage][collect][dotnet run --project'
      suffix='--no-build --verbosity minimal --configuration Release -- --report-gh][-f][xml][-o]'
      first_call="$prefix Example.Z/Example.Z.csproj $suffix[coverage-Example.Z.xml]"
      last_call="$prefix Example.A/Example.A.csproj $suffix[coverage-Example.A.xml]"
    else
      suffix='[--no-build][--verbosity][minimal][--configuration][Release][--][--report-gh]'
      first_call="[run][--project][Example.Z/Example.Z.csproj]$suffix"
      last_call="[run][--project][Example.A/Example.A.csproj]$suffix"
    fi
    check_dispatch "[$first,$last]" false 0 "$first_call"$'\n'"$last_call"
    check_dispatch "[$last,$first]" false 0 "$last_call"$'\n'"$first_call"
    check_dispatch "[$last]" false 0 "$last_call"
    check_dispatch "[$first,$last]" true 17 "$first_call"
  done
)

inventory="$(bash ci-settings/resolve.sh "$root" "$revision")"
git -C "$root" cat-file blob "$revision:.github/actions/nuget-pack-all/release.json" |
  jq -L ci-settings -se 'include "contract"; length == 1 and (.[0] | valid_nuget_destination)' >/dev/null ||
  { echo "::error::Expected one public or private NuGet destination"; exit 1; }
jq -L ci-settings -e 'include "contract"; .packages | valid_release_packages' <<< "$inventory" >/dev/null ||
  { echo "::error::Expected a nonempty list of release package IDs"; exit 1; }

pwsh -NoProfile -NonInteractive -File nuget-dependency-policy/RestorePolicy.Tests.ps1
bash docker-promote/release-policy.tests.sh
pwsh -NoProfile -NonInteractive -File publish-release/NuGetPolicy.Tests.ps1
