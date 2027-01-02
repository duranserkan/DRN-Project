def platform_digests:
  def manifest($arch):
    [.manifests[] | select(.platform.os == "linux" and .platform.architecture == $arch) | .digest] |
    if length == 1 and (.[0] | type == "string" and test("\\Asha256:[0-9a-f]{64}\\z"))
    then .[0] else error("Expected exactly one valid linux/\($arch) manifest") end;
  {amd64: manifest("amd64"), arm64: manifest("arm64")} |
  if .amd64 == .arm64 then error("Expected distinct platform manifests") else . end;

def platform_sbom($arch):
  .["linux/" + $arch].SPDX |
  select(type == "object" and .spdxVersion == "SPDX-2.3" and (.SPDXID | type == "string"));
