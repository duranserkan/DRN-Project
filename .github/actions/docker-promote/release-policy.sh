# Shared by the Docker release action and its offline policy tests.
release_version_pattern='^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-preview[0-9]{3})?$'

fail() { echo "::error::$1" >&2; exit 1; }

repository_image_targets() {
  local directory="${BASH_SOURCE[0]%/*}/../ci-settings"
  [[ ! -L "$directory" && -f "$directory/repository.json" && ! -L "$directory/repository.json" &&
     -f "$directory/contract.jq" && ! -L "$directory/contract.jq" ]] || return 1
  jq -L "$directory" -cse 'include "contract"; select(length == 1) | .[0] | image_targets' "$directory/repository.json"
}

# The registry binds destinations to the entire allowlist, including during cleanup.
# Keep private settings on stdin and preserve their exact bytes for recovery.
valid_registry_settings() {
  jq -L "${BASH_SOURCE[0]%/*}/../ci-settings" -se --arg provider "$1" --argjson targets "$2" '
    import "contract" as ci;
    def component: type == "string" and test("\\A[a-z0-9]+(([._]|__|-+)[a-z0-9]+)*\\z");
    def path: type == "string" and length > 0 and (split("/") | all(component));
    def digest: type == "string" and test("\\A[0-9a-f]{64}\\z");
    def host: type == "string" and length <= 253 and
      test("\\A([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\\.)+[a-z][a-z0-9-]{0,61}[a-z0-9](:[1-9][0-9]{0,4})?\\z") and
      ((split(":")[1] // "443" | tonumber) <= 65535) and
      (test("(^|\\.)(docker\\.io|docker\\.com|ghcr\\.io|mcr\\.microsoft\\.com)(:|$)") | not);
    length == 1 and (.[0] |
      .provider == $provider and (.tagPrefix | path) and (.namespace | path) and
      (.images | type == "object" and length > 0 and
        ($targets | ci::project_list) and keys == ($targets | sort) and
        all(.[]; component) and ([.[]] | ci::distinct)) and
      (if $provider == "docker-hub" then .registry == "docker.io" and (.namespace | component)
       elif $provider == "private-oci" then (.registry | host) and (.generator | path) and
         (.generatorSha256 | digest) and (.evidenceSha256 | digest) and .retention == "staging-only"
       else false end))' >/dev/null 2>&1
}

valid_registry_environment() {
  [[ ( "$1" == docker-hub && "$2" == false ) ||
     ( "$1" == private-oci && "$2" == true && "$3" == self-hosted ) ]]
}

load_registry() {
  local policy="${BASH_SOURCE[0]%/*}/../docker-stage-scan-all/registry.json" pin private
  [[ -f "$policy" && ! -L "$policy" ]] || fail "Missing trusted image policy"
  IMAGE_PROVIDER="$(jq -ser 'select(length == 1) | .[0].provider | strings' "$policy")"
  private="$(jq -er '.repository.private | booleans | tostring' "$GITHUB_EVENT_PATH")"
  valid_registry_environment "$IMAGE_PROVIDER" "$private" "$RUNNER_ENVIRONMENT" ||
    fail "Registry policy does not match release environment"
  case "$IMAGE_PROVIDER" in
    docker-hub) IMAGE_SETTINGS="$policy" ;;
    private-oci)
      IMAGE_SETTINGS="$RUNNER_TEMP/image-release/targets.json"
      [[ -f "$IMAGE_SETTINGS" && ! -L "$IMAGE_SETTINGS" ]] || fail "Missing private image settings"
      pin="$(jq -er '.settingsSha256 | strings' "$policy")"
      [[ "$pin" =~ ^[0-9a-f]{64}$ && "$(sha256sum < "$IMAGE_SETTINGS" | cut -d' ' -f1)" == "$pin" ]] ||
        fail "Private image settings differ from the approved destination"
      ;;
    *) fail "Unsupported image provider" ;;
  esac
  IMAGE_TARGETS="$(repository_image_targets)" || fail "Missing or invalid repository image inventory"
  valid_registry_settings "$IMAGE_PROVIDER" "$IMAGE_TARGETS" < "$IMAGE_SETTINGS" ||
    fail "Invalid registry settings or image bindings differ from the repository inventory"
  IMAGE_MANIFEST="$(jq -c . "$IMAGE_SETTINGS")"
  DOCKER_REGISTRY="$(jq -r '.registry' "$IMAGE_SETTINGS")"
  IMAGE_REPOSITORY_PREFIX="$(jq -r '.namespace' "$IMAGE_SETTINGS")"
  RELEASE_TAG_PREFIX="$(jq -r '.tagPrefix' "$IMAGE_SETTINGS")"
}

valid_release_context() {
  [[ "$GITHUB_EVENT_NAME" == push && "$GITHUB_REF" == "refs/tags/$RELEASE_TAG_PREFIX$RELEASE_VERSION" &&
     "$RELEASE_VERSION" =~ $release_version_pattern && "$GITHUB_RUN_ID" =~ ^[1-9][0-9]*$ &&
     "$GITHUB_RUN_ATTEMPT" =~ ^[1-9][0-9]*$ ]]
}

select_image() {
  load_registry
  valid_release_context || fail "Expected the matching release tag and run"
  IMAGE_REPOSITORY_NAME="$(jq -er --arg key "$1" '.images[$key] | strings' <<< "$IMAGE_MANIFEST")" ||
    fail "Unknown image project"
  IMAGE_PROJECT="$1"
}

ordered_repositories() {
  jq -er --argjson targets "$IMAGE_TARGETS" '
    .images as $registry | $targets[] | $registry[.]' <<< "$IMAGE_MANIFEST"
}

use_private_builder() {
  # Resolve the runner's Buildx store before switching Docker to release-only credentials.
  export BUILDX_CONFIG="${BUILDX_CONFIG:-${DOCKER_CONFIG:-$HOME/.docker}/buildx}"
  [[ "$IMAGE_PROVIDER" == private-oci && "$BUILDX_CONFIG" == /* && -d "$BUILDX_CONFIG" &&
     "${BUILDX_BUILDER:-}" =~ ^[a-zA-Z0-9][a-zA-Z0-9._-]*$ && "$BUILDX_BUILDER" != default ]] ||
    fail "Missing approved private Buildx state or named builder"
  export BUILDX_BUILDER
  export DOCKER_CONFIG="$RUNNER_TEMP/image-release"
}

valid_private_builder() {
  local key value status='' amd64=false arm64=false
  read -r key value || return 1
  [[ "$key" == Name: && "$value" == "$1" ]] || return 1
  while read -r key value; do
    case "$key" in
      Error:) return 1 ;;
      Name:) status='' ;;
      Status:) status="$value" ;;
      Platforms:)
        [[ "$status" == running ]] || continue
        # Buildx marks manually selected platforms with an asterisk.
        if [[ "$value" =~ (^|,[[:space:]]*)linux/amd64\*?(,|$) ]]; then amd64=true; fi
        if [[ "$value" =~ (^|,[[:space:]]*)linux/arm64\*?(,|$) ]]; then arm64=true; fi
        ;;
    esac
  done
  [[ "$amd64" == true && "$arm64" == true ]]
}

write_private_login() {
  local config="$RUNNER_TEMP/image-release/config.json"
  [[ "$IMAGE_PROVIDER" == private-oci && "$USERNAME" != *:* && -n "$USERNAME" && -n "$TOKEN" ]] ||
    fail "Missing private registry credentials"
  [[ ! -e "$config" && ! -L "$config" ]] || fail "Expected a clean registry login"
  umask 077
  jq -cn --arg host "$DOCKER_REGISTRY" '{auths:{($host):{auth:((env.USERNAME + ":" + env.TOKEN) | @base64)}}}' \
    > "$config"
  unset USERNAME TOKEN
}

private_evidence() {
  local binary pin
  [[ "$IMAGE_PROVIDER" == private-oci && "$RUNNER_ENVIRONMENT" == self-hosted ]] ||
    fail "A private image release needs an isolated runner"
  binary="$(type -P image-evidence)" || fail "Missing private image evidence provider"
  pin="$(jq -r '.evidenceSha256' "$IMAGE_SETTINGS")"
  [[ "$binary" == /* && -f "$binary" && ! -L "$binary" && "$(sha256sum < "$binary" | cut -d' ' -f1)" == "$pin" ]] ||
    fail "Unapproved image evidence provider"
  "$binary" "$@" 2>/dev/null
}

valid_private_capabilities() {
  jq -se 'length == 1 and (.[0] | .egress == "isolated" and .redirects == false and
    .scanner == "offline" and .scannerAccess == "pull-only" and
    .attestations == "private" and .immutableVersions == true and
    .stagingRetention == "through-recovery")' >/dev/null 2>&1
}

valid_private_sarif() {
  jq -se '
    def successful:
      (has("invocations") | not) or
      (.invocations | type == "array" and length > 0 and all(.[]; .executionSuccessful == true));
    length == 1 and (.[0] | .version == "2.1.0" and
      (.runs | type == "array" and length > 0 and all(.[];
        .results == [] and (.tool.driver.name | type == "string" and length > 0) and successful)))' >/dev/null 2>&1
}

# Require positive evidence from the pinned provider. Never forward its output.
valid_private_receipt() {
  jq -se --arg operation "$1" --arg digest "$2" --arg binding "${3:-}" '
    length == 1 and (.[0] | .operation == $operation and .digest == $digest and .verified == true and
      (if $operation == "scan" then .findings == 0 and .privateSarif == true
       elif $operation == "sbom" then .sbomSha256 == $binding and ($binding | test("^[0-9a-f]{64}\\z"))
       elif $operation == "provenance" then .commit == $binding and ($binding | test("^[0-9a-f]{40}\\z"))
       else false end))' >/dev/null 2>&1
}

valid_release_target() {
  valid_release_context &&
  [[ "$IMAGE_DIGEST" =~ ^sha256:[0-9a-f]{64}$ &&
     ( "$OPERATION" == preflight || "$OPERATION" == exact || ( "$OPERATION" == alias && "$RELEASE_VERSION" != *-* ) ) ]] &&
    jq -e --arg host "$DOCKER_REGISTRY" --arg prefix "$IMAGE_REPOSITORY_PREFIX" --arg name "$IMAGE_REPOSITORY_NAME" \
      '.registry == $host and .namespace == $prefix and any(.images[]; . == $name)' <<< "$IMAGE_MANIFEST" >/dev/null
}

# Only a registry-confirmed missing manifest permits a new tag.
release_index_version() {
  case "$1" in
    404)
      jq -ser 'select(length == 1) | .[0].errors |
        select(type == "array" and length == 1 and .[0].code == "MANIFEST_UNKNOWN") | "absent"'
      ;;
    200)
      jq -ser --arg pattern "$release_version_pattern" 'select(length == 1) | .[0] |
        select(.schemaVersion == 2 and .mediaType == "application/vnd.oci.image.index.v1+json" and
          (.manifests | type == "array" and length > 0 and
            all(.[]; .digest | type == "string" and test("^sha256:[0-9a-f]{64}\\z")))) |
        .annotations["org.opencontainers.image.version"] | strings |
        select(test($pattern) and (contains("\n") | not))'
      ;;
    *) return 1 ;;
  esac
}

valid_exact_tag() {
  local digest="$1" version="$2"
  [[ ( "$digest" == "$IMAGE_DIGEST" && "$version" == "$RELEASE_VERSION" ) ||
     ( "$OPERATION" != alias && -z "$digest" && "$version" == absent ) ]]
}

can_advance_alias() {
  local current="$1" candidate="$2"
  [[ "$current" =~ $release_version_pattern && "$candidate" =~ $release_version_pattern &&
     "$current" != *-* && "$candidate" != *-* && "${current%.*}" == "${candidate%.*}" &&
     "$current" != "$candidate" ]] || return 1
  # Version sort compares arbitrarily long decimal components without integer overflow.
  printf '%s\n' "$current" "$candidate" | LC_ALL=C sort -V -C
}

# Validate the whole operation before its first registry request. Keep private destinations off argv.
promotion_plan() {
  local directory="${BASH_SOURCE[0]%/*}/../docker-stage-scan-all"
  [[ ! -L "$directory" && -f "$directory/dispatch.jq" && ! -L "$directory/dispatch.jq" ]] || return 1
  printf '%s\n' "$IMAGE_MANIFEST" "$1" | jq -L "$directory" -L "$directory/../ci-settings" -ser --argjson targets "$IMAGE_TARGETS" '
    include "dispatch";
    select(length == 2) | .[0].images as $registry | .[1] |
    select(valid_indexes($targets)) |
    .[] | [$registry[.name], .digest] | @tsv' 2>/dev/null
}

release_images() {
  local operation="$1" plan name digest
  plan="$(promotion_plan "$2")" || fail "Expected all scanned image digests in repository order"
  while IFS=$'\t' read -r name digest; do
    release_image "$operation" "$name" "$digest" </dev/null
  done <<< "$plan"
}

release_image() {
  local OPERATION="$1" IMAGE_REPOSITORY_NAME="$2" IMAGE_DIGEST="$3"
  valid_release_target || fail "Expected an approved image, matching release, operation and scanned digest"
  local repository="$IMAGE_REPOSITORY_PREFIX/$IMAGE_REPOSITORY_NAME" target="$RELEASE_VERSION"
  # read_index sets both values from a single registry response.
  local current_digest current_version previous_digest
  open_repository "$repository"
  if [[ "$OPERATION" == preflight ]]; then
    read_index "$repository" "$IMAGE_DIGEST"
    [[ "$current_digest" == "$IMAGE_DIGEST" && "$current_version" == "$RELEASE_VERSION" ]] ||
      fail "Scanned index unavailable or mislabeled"
  fi

  read_index "$repository" "$target"
  valid_exact_tag "$current_digest" "$current_version" ||
    fail "Cannot $OPERATION a conflicting immutable image version"

  if [[ "$OPERATION" != exact && "$RELEASE_VERSION" != *-* ]]; then
    target="${RELEASE_VERSION%.*}"
    read_index "$repository" "$target"
    if [[ -n "$current_digest" && "$current_digest" != "$IMAGE_DIGEST" ]]; then
      can_advance_alias "$current_version" "$RELEASE_VERSION" ||
        fail "Refusing to move an unverified or newer alias"
      # An alias must still match its own immutable full version.
      previous_digest="$current_digest"
      read_index "$repository" "$current_version"
      [[ "$current_digest" == "$previous_digest" ]] || fail "Cannot verify existing alias"
    fi
  fi

  echo "Image $OPERATION checked for version $target"
  if [[ "$OPERATION" != preflight && "$current_digest" != "$IMAGE_DIGEST" ]]; then
    write_tag "$repository" "$target" "$IMAGE_DIGEST"
  fi
}
