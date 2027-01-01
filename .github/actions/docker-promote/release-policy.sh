# Shared by the Docker release action and its offline policy tests.
release_version_pattern='^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-preview[0-9]{3})?$'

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
