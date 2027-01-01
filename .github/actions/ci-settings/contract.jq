# Values cross action outputs and CLI boundaries. Never accept commands or path traversal.
def valid_settings:
  def name: type == "string" and test("\\A[a-z][a-z0-9-]{0,62}\\z");
  def relative: type == "string" and length <= 240 and
    test("\\A[a-zA-Z0-9][a-zA-Z0-9._-]*(/[a-zA-Z0-9][a-zA-Z0-9._-]*)*\\z");
  def project: relative and endswith(".csproj");
  type == "object" and keys == ["artifact","browserHost","frontend","preview","solution","stable","suites"] and
  (.solution | relative and endswith(".slnx") and (contains("/") | not)) and
  (.frontend | relative) and (.artifact | name) and (.browserHost | project) and
  (.stable | relative) and (.preview | relative) and .stable != .preview and
  (.suites | type == "array" and length > 0 and length <= 32 and .[0].name == "unit" and
    all(.[]; type == "object" and keys == ["name","project"] and (.name | name) and (.project | project)) and
    length == (unique_by(.name) | length) and length == (unique_by(.project) | length));

def required_paths:
  .solution, (.frontend + "/package.json"), .browserHost, .suites[].project;
