# Shared by the Docker release action and its offline policy tests.
release_version_pattern='^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-preview[0-9]{3})?$'

fail() { echo "::error::$1" >&2; exit 1; }

valid_release_target() {
  [[ "$GITHUB_EVENT_NAME" == push && "$GITHUB_REF" == "refs/tags/release/v$RELEASE_VERSION" &&
     "$RELEASE_VERSION" =~ $release_version_pattern &&
     "$DOCKER_REGISTRY" == docker.io && "$IMAGE_REPOSITORY_PREFIX" =~ ^[a-z0-9]+(([._]|__|-+)[a-z0-9]+)*$ &&
     "$IMAGE_REPOSITORY_NAME" =~ ^drn-project-(sample|nexus)$ && "$IMAGE_DIGEST" =~ ^sha256:[0-9a-f]{64}$ &&
     ( "$OPERATION" == preflight || "$OPERATION" == exact || ( "$OPERATION" == alias && "$RELEASE_VERSION" != *-* ) ) ]]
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

release_image() {
  local OPERATION="$1" IMAGE_REPOSITORY_NAME="$2" IMAGE_DIGEST="$3"
  valid_release_target || fail "Expected a matching tag push, permitted Docker Hub repository, operation and scanned digest"
  local repository="$IMAGE_REPOSITORY_PREFIX/$IMAGE_REPOSITORY_NAME" target="$RELEASE_VERSION"
  # read_index sets both values from a single registry response.
  local current_digest current_version previous_digest
  open_repository "$repository"
  if [[ "$OPERATION" == preflight ]]; then
    read_index "$repository" "$IMAGE_DIGEST"
    [[ "$current_digest" == "$IMAGE_DIGEST" && "$current_version" == "$RELEASE_VERSION" ]] ||
      fail "Scanned index unavailable or mislabeled for $repository@$IMAGE_DIGEST"
  fi

  read_index "$repository" "$target"
  valid_exact_tag "$current_digest" "$current_version" ||
    fail "Cannot $OPERATION $repository:$target. Expected $IMAGE_DIGEST, found ${current_digest:-absent} ($current_version)"

  if [[ "$OPERATION" != exact && "$RELEASE_VERSION" != *-* ]]; then
    target="${RELEASE_VERSION%.*}"
    read_index "$repository" "$target"
    if [[ -n "$current_digest" && "$current_digest" != "$IMAGE_DIGEST" ]]; then
      can_advance_alias "$current_version" "$RELEASE_VERSION" ||
        fail "Refusing to move $repository:$target from $current_version ($current_digest) to $RELEASE_VERSION"
      # An alias must still match its own immutable full version.
      previous_digest="$current_digest"
      read_index "$repository" "$current_version"
      [[ "$current_digest" == "$previous_digest" ]] || fail "Cannot verify existing alias $repository:$target"
    fi
  fi

  echo "$OPERATION $repository:$target current=${current_digest:-absent} scanned=$IMAGE_DIGEST"
  if [[ "$OPERATION" != preflight && "$current_digest" != "$IMAGE_DIGEST" ]]; then
    write_tag "$repository" "$target" "$IMAGE_DIGEST"
  fi
}
