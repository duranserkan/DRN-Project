# Shared by tag discovery, live ref checks, NuGet consumers and Docker promotion.
release_version_pattern='^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-preview[0-9]{3})?$'
release_tag_prefix=release/v

valid_release_tag() {
  [[ "$1" == "$release_tag_prefix"* && "${1#"$release_tag_prefix"}" =~ $release_version_pattern ]]
}

release_tag_for_branch() {
  valid_release_tag "$1" || return 1
  case "$2" in
    master) [[ "$1" != *-preview* ]] ;;
    develop) [[ "$1" == *-preview* ]] ;;
    *) return 1 ;;
  esac
}
