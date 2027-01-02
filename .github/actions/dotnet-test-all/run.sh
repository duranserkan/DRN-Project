set -euo pipefail
[[ "$COVERAGE" == true || "$COVERAGE" == false ]] ||
  { echo "::error::Expected backend coverage to be true or false"; exit 1; }

# The build has already run. Verify the validator in the trusted checkout before loading it.
contract=.github/actions/ci-settings/contract.jq
[[ -f "$GITHUB_WORKSPACE/$contract" && "$(realpath -e -- "$GITHUB_WORKSPACE/$contract")" == "$GITHUB_WORKSPACE/$contract" ]] ||
  { echo "::error file=$contract::Backend inventory validator is missing or linked"; exit 1; }
git -C "$GITHUB_WORKSPACE" cat-file blob "$TRUSTED_REVISION:$contract" | cmp -s - "$GITHUB_WORKSPACE/$contract" ||
  { echo "::error file=$contract::Backend inventory validator differs from the trusted revision"; exit 1; }

# Validate the whole list before starting a suite. The collector takes a single command string.
rows="$(jq -L "$GITHUB_WORKSPACE/${contract%/*}" -ser 'include "contract";
  select(length == 1) | .[0] | select(valid_backend_tests) | .[] | [., project_file] | @tsv' <<< "$BACKEND_TESTS")" ||
  { echo "::error::Invalid backend suite inventory"; exit 1; }

# Keep the table together even when a suite writes its own GitHub summary.
summary=('### Backend tests' '| Suite | Result | Duration | Coverage requested |' '| --- | --- | ---: | --- |')
status=0
while IFS=$'\t' read -r suite project; do
  if [[ ! -f "$project" || "$(realpath -e -- "$project")" != "$PWD/$project" ]]; then
    echo "::error file=$project::Missing or linked project for $suite"
    summary+=("| \`$suite\` | Missing or linked project | - | $COVERAGE |")
    status=1
    break
  fi
  echo "::group::$suite (coverage requested: $COVERAGE)"
  started=$SECONDS
  args=(dotnet run --project "$project" --no-build --verbosity minimal --configuration Release -- --report-gh)
  if [[ "$COVERAGE" == true ]]; then
    dotnet tool run dotnet-coverage collect "${args[*]}" -f xml -o "coverage-$suite.xml" </dev/null || status=$?
  else
    "${args[@]}" </dev/null || status=$?
  fi
  elapsed=$((SECONDS - started))
  echo "::endgroup::"
  result=Passed
  if ((status)); then result="Failed (exit $status)"; fi
  summary+=("| \`$suite\` | $result | ${elapsed}s | $COVERAGE |")
  if ((status)); then
    echo "::error file=$project::$suite failed after ${elapsed}s (exit $status). Stopping backend tests."
    break
  fi
  echo "$suite passed in ${elapsed}s"
done <<< "$rows"
printf '%s\n' '' "${summary[@]}" >> "$GITHUB_STEP_SUMMARY"
exit "$status"
