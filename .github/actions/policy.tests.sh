# Run the proposed checks only after trusted validation in the secretless PR job.
set -euo pipefail
root="$1"
revision="$2"
cd "$root/.github/actions"

jq -L scan-nuget-vulnerabilities --run-tests scan-nuget-vulnerabilities/report.test
jq -L ci-settings --run-tests ci-settings/contract.test
jq -L frontend-validation --run-tests frontend-validation/node-version.test
jq -L docker-stage-scan --run-tests docker-stage-scan/platforms.test
jq -L restore-frontend-assets --run-tests restore-frontend-assets/receipts.test
jq -L publish-release --run-tests publish-release/frontend.test
jq -L publish-release --run-tests publish-release/identity.test
jq -L docker-stage-scan-all -L ci-settings --run-tests docker-stage-scan-all/dispatch.test

bash release-version-from-tag/version.tests.sh

# Exercise the workflow's own predicates without loading candidate scripts into the lint job.
rules="$(git -C "$root" cat-file blob "$revision:.github/workflows/dependency-validation.yml" |
  yq -er '.jobs.lint-ci.steps[] | select(.id == "lint") | .env.LINT_RULES' -)"
jq -ne "$rules"'
  {version: 2, updates: [{"package-ecosystem":"github-actions", directory:"/",
    schedule:{interval:"weekly"}, cooldown:{"default-days":3}}]} |
  valid_dependabot and
  all((del(.updates[0].cooldown), (.updates[0].cooldown = {}),
       (.updates[0].cooldown."default-days" = 2), (.updates[0].cooldown."semver-minor-days" = 1),
       (.updates[0].cooldown.include = ["one"]), (.updates[0].cooldown.exclude = ["one"]),
       (.updates[0]."open-pull-requests-limit" = 0), (.updates[0].ignore = [{"dependency-name":"*"}]),
       (.updates[0]."package-ecosystem" = "npm")); valid_dependabot | not)
' >/dev/null || { echo "::error::Dependabot update policy regression"; exit 1; }
jq -ne "$rules"'
  [".github/actions/check", ".github/workflows/check.yml"] as $paths |
  def accepted: approved_local($paths; ".github/workflows/check.yml");
  all(("./.github/actions/check", "$/.github/actions/check", "./.github/workflows/check.yml"); accepted) and
  all(("./other", "$/other", "./.github/actions/unknown", "./.github/actions/../other",
       "./.ci-images/stage", "./.ci-images/attest", "./artifacts/docker-scout-action"); accepted | not) and
  ("./.ci-images/stage" | approved_local($paths; ".github/actions/docker-stage-scan-all/action.yml")) and
  ("./.ci-images/attest" | approved_local($paths; ".github/actions/publish-release/action.yml")) and
  ("./artifacts/docker-scout-action" | approved_local($paths; ".github/actions/docker-stage-scan/action.yml"))
' >/dev/null || { echo "::error::Local action policy regression"; exit 1; }

# The same fail-fast loop handles plain tests and coverage for any suite list.
steps="$(git -C "$root" cat-file blob "$revision:.github/actions/dotnet-test-all/action.yml" |
  yq -o=json '.runs.steps' -)"
jq -e '
    length == 1 and (.[0] | .shell == "bash" and .["if"] == null and (.["continue-on-error"] // false) == false and
      .["working-directory"] == "${{ inputs.working-directory }}" and
      .env.BACKEND_TESTS == "${{ inputs.backendTests }}" and .env.COVERAGE == "${{ inputs.coverage }}" and
      .env.TRUSTED_REVISION == "${{ github.event.pull_request.base.sha || github.sha }}" and
      (.run | startswith("set -euo pipefail") and contains("$TRUSTED_REVISION:.github/actions/dotnet-test-all/run.sh")))' <<< "$steps" >/dev/null ||
  { echo "::error::Check required suite execution and coverage bindings"; exit 1; }

# Exercise the proposed step even when PR validation ran the base action or the checkout is sparse.
(
  dispatch="$(jq -er '.[0].run' <<< "$steps")"
  export GITHUB_WORKSPACE="$root" TRUSTED_REVISION="$revision"
  fixture="$(mktemp -d)"
  trap 'rm -f -- "$fixture"/{Example.Z/Example.Z.csproj,Example.A/Example.A.csproj,calls,summary}; rmdir -- "$fixture"/{Example.Z,Example.A} "$fixture"' EXIT
  export GITHUB_STEP_SUMMARY="$fixture/summary"
  cd "$fixture"
  mkdir Example.Z Example.A
  touch Example.Z/Example.Z.csproj Example.A/Example.A.csproj
  # The child dispatcher invokes this exported fixture in place of the SDK.
  dotnet() {
    printf '[%s]' "$@" >> calls
    printf '\n' >> calls
    if [[ "$FAIL_FIRST" == true ]]; then return 17; fi
  }
  export -f dotnet

  first='"Example.Z"'
  last='"Example.A"'
  check_dispatch() {
    local status=0 output
    : > calls
    : > summary
    # Keep expected fixture failures out of the runner's workflow command stream.
    output="$(BACKEND_TESTS="$1" FAIL_FIRST="$2" bash -eo pipefail -c "$dispatch" </dev/null 2>&1)" || status=$?
    if [[ "$status" != "$3" || "$(<calls)" != "$4" ]]; then
      echo "::error::Unexpected backend dispatch (coverage=$COVERAGE, fail-first=$2, status=$status)"
      exit 1
    fi
    if [[ "$status" == 0 ]]; then
      [[ "$output" != *"::error"* ]]
      [[ "$(grep -Fc '| Passed |' summary)" == "$(jq length <<< "$1")" ]]
    else
      [[ "$output" == *"::error file=Example.Z/Example.Z.csproj::Example.Z failed"* ]]
      grep -Fq "| \`Example.Z\` | Failed (exit 17) |" summary
      ! grep -Fq 'Example.A' summary || exit 1
    fi
  }
  for COVERAGE in false true; do
    export COVERAGE
    if [[ "$COVERAGE" == true ]]; then
      prefix='[tool][run][dotnet-coverage][collect][dotnet run --project'
      suffix='--no-build --verbosity minimal --configuration Release -- --report-gh][-f][xml][-o]'
      first_call="$prefix Example.Z/Example.Z.csproj ${suffix}[coverage-Example.Z.xml]"
      last_call="$prefix Example.A/Example.A.csproj ${suffix}[coverage-Example.A.xml]"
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

pwsh -NoProfile -NonInteractive -File dotnet-sonar-scan/SonarAnalysis.Tests.ps1
pwsh -NoProfile -NonInteractive -File nuget-dependency-policy/RestorePolicy.Tests.ps1
bash docker-promote/release-policy.tests.sh
pwsh -NoProfile -NonInteractive -File publish-release/NuGetPolicy.Tests.ps1
