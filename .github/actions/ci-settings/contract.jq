# Values cross action outputs and CLI boundaries. Never accept commands or path traversal.
def check(condition; message): if condition then . else error(message) end;
def only($fields): type == "object" and (keys - $fields == []);
def regular_file: . == "100644" or . == "100755";
def name: type == "string" and test("\\A[a-z][a-z0-9-]{0,62}\\z");
def relative: type == "string" and length <= 240 and
  test("\\A[a-zA-Z0-9][a-zA-Z0-9._-]*(/[a-zA-Z0-9][a-zA-Z0-9._-]*)*\\z");
def project: relative and endswith(".csproj");
def distinct: length == (unique | length);
def directory: if endswith(".csproj") then split("/")[:-1] | join("/") else . end;

def suite($solution):
  if type == "string" then
    check(name; "Invalid suite name") as $name |
    ($solution | rtrimstr(".slnx")) + ".Test." + (.[:1] | ascii_upcase) + .[1:] |
    {name: $name, project: (. + "/" + . + ".csproj")}
  else . end |
  check(only(["name","project"]) and (.name | name) and (.project | project); "Invalid backend suite");

def valid_apps:
  type == "object" and length <= 32 and
  (to_entries | all(.[]; (.key | name) and
    (.value | only(["project","frontend","artifact","browserHost"]) and (.project | relative))));

def app($files; $host):
  .key as $name | .value |
  (.project | directory | check(relative; "Expected an app directory")) as $dir |
  (if .project | project then .project else
    [$files | keys[] | select(endswith(".csproj") and directory == $dir)] |
    check(length == 1; "Specify a single app project file") | .[0]
  end) as $file |
  check($file | project; "Invalid app project file") |
  if .frontend == false or ((has("frontend") | not) and ($files | has($dir + "/package.json") | not)) then
    check(only(["project","frontend"]); "Frontend settings require a package") |
    {name: $name, project: $dir, file: $file}
  else
    {frontend: $dir, artifact: ($name + "-frontend"), browserHost: $host} + . +
    {name: $name, project: $dir, file: $file}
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

# A PR may introduce a package in a trusted auto-discovery directory. It cannot
# remove an existing requirement or choose any project, suite or branch.
def with_new_packages($files; $candidate):
  reduce (.apps[] | select(has("frontend") | not) | (.project | directory) + "/package.json") as $path
    ($files; if has($path) or ($candidate | has($path) | not) then . else .[$path] = $candidate[$path] end);

def resolve_settings($trusted; $candidate):
  check(only(["solution","stable","preview","suites","apps"]) and (.apps | valid_apps) or
    only(["solution","stable","preview","suites","frontend","artifact","browserHost"]) and
    has("frontend") and has("artifact") and has("browserHost"); "Invalid CI inventory keys") |
  {stable:"master", preview:"develop"} + . |
  check((.stable | relative) and (.preview | relative) and .stable != .preview; "Invalid release branches") |
  if has("solution") then . else
    .solution = ([$trusted | keys[] | select(endswith(".slnx") and (contains("/") | not))] |
      check(length == 1; "Specify one root solution") | .[0])
  end |
  check(.solution | relative and endswith(".slnx") and (contains("/") | not); "Invalid root solution") |
  .solution as $solution |
  check(.suites | type == "array" and length > 0 and length <= 32; "Expected backend suites") |
  .suites |= map(suite($solution)) |
  check(.suites | .[0].name == "unit" and (map(.name) | distinct) and (map(.project) | distinct);
    "Expected unique suites with unit first") |
  (if has("apps") then with_new_packages($trusted; $candidate) else $trusted end) as $files |
  if has("apps") then
    ([.suites[] | select(.name == "integration") | .project][0]) as $host |
    (.apps | to_entries | sort_by(.key) | map(app($files; $host))) as $apps |
    check($apps | independent_apps; "App directories or web roots conflict") |
    .projects = ($apps | map(.file)) |
    .frontends = ($apps | map(select(has("frontend")) | del(.file))) |
    del(.apps)
  else
    # Legacy single-package inventories did not require a colocated server project.
    .projects = [] |
    .frontends = [{name:(.artifact | rtrimstr("-frontend")), project:.frontend, frontend, artifact, browserHost}] |
    del(.frontend,.artifact,.browserHost)
  end |
  check(.frontends | valid_frontends; "Invalid or conflicting frontend settings") |
  check(all(required_paths; $files[.] | regular_file); "Required CI file missing or linked");
