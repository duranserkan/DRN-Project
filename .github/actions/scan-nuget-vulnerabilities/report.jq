# A clean v1 report may omit empty collections. A malformed collection must fail.
def clean_report:
  def nonblank: type == "string" and test("\\S");
  # NuGet can reorder the flags. A plain package listing can also have no advisories.
  def scan_mode:
    type == "string" and ([scan("\\S+")] |
      index("--vulnerable") != null and index("--include-transitive") != null and
      index("--outdated") == null and index("--deprecated") == null);
  def optional_list(check): . == null or (type == "array" and all(.[]; check));
  def package:
    type == "object" and (.id | nonblank) and (.resolvedVersion | nonblank) and
    (.vulnerabilities == null or (.vulnerabilities | type == "array" and length == 0));
  def framework:
    type == "object" and (.framework | nonblank) and
    (.topLevelPackages | optional_list(package)) and
    (.transitivePackages | optional_list(package));
  def project:
    type == "object" and (.path | nonblank) and (.frameworks | optional_list(framework));
  length == 1 and (.[0] |
    type == "object" and .version == 1 and (.parameters | scan_mode) and
    ((has("sources") | not) or (.sources | type == "array" and length > 0 and all(.[]; nonblank))) and
    (.projects | type == "array" and length > 0 and all(.[]; project)));
