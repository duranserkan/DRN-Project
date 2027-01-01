# Values cross action outputs and CLI boundaries. Never accept commands or path traversal.
def check(condition; message): if condition then . else error(message) end;
def only($fields): type == "object" and (keys - $fields == []);
def regular_file: . == "100644" or . == "100755";
def name: type == "string" and test("\\A[a-z][a-z0-9-]{0,62}\\z");
def relative: type == "string" and length <= 240 and
  test("\\A[a-zA-Z0-9][a-zA-Z0-9._-]*(/[a-zA-Z0-9][a-zA-Z0-9._-]*)*\\z");
def project: relative and endswith(".csproj");
def distinct: length == (unique | length);
def directory: split("/")[:-1] | join("/");

def valid_suites:
  type == "array" and length > 0 and length <= 32 and
  all(.[]; only(["name","project"]) and (.name | name) and (.project | project)) and
  .[0].name == "unit" and (map(.name) | distinct) and (map(.project) | distinct);

def valid_apps:
  type == "object" and length <= 32 and
  (to_entries | all(.[]; (.key | name) and
    (.value | only(["project","frontend","artifact","browserHost"]) and
      (.project | project and contains("/")))));

def app($files; $host):
  .key as $name | .value |
  (.project | directory) as $dir |
  {name: $name, project: $dir, file: .project} as $app |
  if .frontend == false or ((has("frontend") | not) and ($files | has($dir + "/package.json") | not)) then
    check(only(["project","frontend"]); "Frontend settings require a package") |
    $app
  else
    {frontend: $dir, artifact: ($name + "-frontend"), browserHost: $host} + . + $app
  end;

def valid_frontends:
  all(.[]; (.frontend | relative) and (.browserHost | project) and (.artifact | name)) and
  (map(.frontend) | distinct) and
  ([.[] | .artifact + ("-assets","-sbom","-unit-coverage","-coverage","-traces")] | distinct);

def independent_apps:
  . as $apps |
  (map(.project) | distinct) and
  all(.[]; . as $app |
    all($apps[]; (.name == $app.name or .project != $app.frontend) and
      ([.project, .frontend // empty] | all(.[]; ((. + "/") | startswith($app.project + "/wwwroot/") | not)))));

def required_paths:
  .solution, .projects[], .suites[].project, (.frontends[] | (.frontend + "/package.json"), .browserHost);

# Only new package manifests beside declared app projects may extend the trusted inventory.
def with_new_packages($files; $candidate):
  reduce (.apps[] | select(has("frontend") | not) | (.project | directory) + "/package.json") as $path
    ($files; if has($path) or ($candidate | has($path) | not) then . else .[$path] = $candidate[$path] end);

def resolve_settings($trusted; $candidate):
  check(only(["solution","suites","apps"]); "Invalid CI inventory keys") |
  check(.solution | relative and endswith(".slnx") and (contains("/") | not); "Invalid root solution") |
  check(.suites | valid_suites; "Expected unique suite names and project paths with unit first") |
  check(.apps | valid_apps; "Expected named apps with explicit project files") |
  with_new_packages($trusted; $candidate) as $files |
  ([.suites[] | select(.name == "integration") | .project][0]) as $host |
  (.apps | to_entries | sort_by(.key) | map(app($files; $host))) as $apps |
  check($apps | independent_apps; "App directories or web roots conflict") |
  .projects = ($apps | map(.file)) |
  .frontends = ($apps | map(select(has("frontend")) | del(.file))) |
  del(.apps) |
  check(.frontends | valid_frontends; "Invalid or conflicting frontend settings") |
  check(all(required_paths; $files[.] | regular_file); "Required CI file missing or linked");
