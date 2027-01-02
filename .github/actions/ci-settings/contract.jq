# Values cross action outputs and CLI boundaries. Never accept commands or path traversal.
def check(condition; message): if condition then . else error(message) end;
def only($fields): type == "object" and (keys - $fields == []);
def regular_file: . == "100644" or . == "100755";
def name: type == "string" and test("\\A[a-z][a-z0-9-]{0,62}\\z");
def relative: type == "string" and length <= 240 and
  test("\\A[a-zA-Z0-9][a-zA-Z0-9._-]*(/[a-zA-Z0-9][a-zA-Z0-9._-]*)*\\z");
def project: relative and endswith(".csproj");
def distinct: length == (unique | length);
def project_name: type == "string" and length <= 100 and
  test("\\A[A-Za-z0-9][A-Za-z0-9_-]*(?:\\.[A-Za-z0-9][A-Za-z0-9_-]*)*\\z") and
  (endswith("-") | not) and (ascii_downcase | endswith(".csproj") | not);
def project_file: . + "/" + . + ".csproj";
def project_list: type == "array" and length <= 32 and all(.[]; project_name) and
  (map(ascii_downcase) | distinct);
def valid_backend_tests: project_list and length > 0;

# A package ID also names its project directory and file.
def valid_packages:
  type == "array" and length <= 64 and
  all(.[]; type == "string" and length <= 100 and test("\\A[A-Za-z0-9_]+([.-][A-Za-z0-9_]+)*\\z")) and
  (map(ascii_downcase) | distinct);

def valid_release_packages: valid_packages and length > 0;

def valid_nuget_destination:
  only(["provider","tagPrefix","rootSha256"]) and
  (.tagPrefix | type == "string" and test("\\A[A-Za-z0-9_-]+(/[A-Za-z0-9_-]+)*\\z")) and
  (if .provider == "nuget.org" then has("rootSha256") | not
   elif .provider == "private-immutable" then
     (.rootSha256 | type == "string" and test("\\A[a-f0-9]{64}\\z"))
   else false end);

# Image order is independent of frontend activation and app order.
def image_targets:
  check(.apps | project_list; "Expected unique application project names") |
  .apps as $apps | .images |
  check(project_list and (. - $apps == []); "Images must be unique declared application projects");

def artifact_stem: ascii_downcase | rtrimstr(".hosted") | gsub("[._]"; "-") | . + "-frontend";

def app($files; $host; $overrides):
  . as $dir | {name: ., project: .} as $app |
  ($overrides[$dir] // {}) |
  if .frontend == false then
    check(only(["frontend"]); "Disabled frontends cannot configure artifacts") |
    $app
  elif (has("frontend") | not) and ($files | has($dir + "/package.json") | not) then
    check((has("artifact") | not) or (.artifact | name); "Invalid frontend artifact") |
    $app
  else
    {frontend: $dir, artifact: ($dir | artifact_stem), browserHost: $host} + . + $app
  end;

def valid_frontends:
  all(.[]; (.frontend | relative) and (.browserHost | project) and (.artifact | name)) and
  (map(.frontend) | distinct) and
  ([.[] | .artifact + ("-assets","-sbom","-unit-coverage","-coverage","-traces")] | distinct);

def app_directories: .project, (.frontend // empty);

def independent_apps:
  . as $apps |
  (map(.project) | distinct) and
  all(.[]; . as $app | all($apps[]; .name == $app.name or .project != $app.frontend)) and
  ([.[] | app_directories] as $dirs |
    all($dirs[]; (. + "/wwwroot/") as $root | all($dirs[]; (. + "/") | startswith($root) | not)));

def required_paths:
  .solution, ((.apps[], .backendTests[]) | project_file), (.frontends[] | .frontend + "/package.json"),
  (.browserHost // empty), (.packages[] | project_file), (.images[] | . + "/Dockerfile");

# Only new package manifests beside declared app projects may extend the trusted inventory.
def with_new_packages($files; $candidate):
  .frontendOverrides as $overrides |
  reduce (.apps[] | select(($overrides[.] // {} | has("frontend")) | not) | . + "/package.json") as $path
    ($files; if has($path) or ($candidate | has($path) | not) then . else .[$path] = $candidate[$path] end);

def resolve_settings($trusted; $candidate):
  check(only(["$comment","solution","browserHost","packages","apps","images","backendTests","frontendOverrides"]) and
    ((has("$comment") | not) or (.["$comment"] | type == "string")); "Invalid CI inventory keys") |
  check(.solution | relative and endswith(".slnx") and (contains("/") | not); "Invalid root solution") |
  check(.packages | valid_packages; "Expected unique NuGet package IDs") |
  check(.backendTests | valid_backend_tests; "Expected unique backend test project names") |
  .images = image_targets |
  .apps as $projects |
  check((has("frontendOverrides") | not) or (.frontendOverrides |
    only($projects) and all(.[]; only(["frontend","artifact"]))); "Invalid frontend override") |
  with_new_packages($trusted; $candidate) as $files |
  if has("browserHost") then
    check(.browserHost | project_name; "Expected one browser host project name") |
    (.browserHost | ascii_downcase) as $host |
    check(all((.backendTests[], .apps[]); ascii_downcase != $host);
      "The shared browser host must be separate from apps and backend tests") |
    .browserHost |= project_file
  else . end |
  .browserHost as $host |
  .frontendOverrides as $overrides |
  (.apps | map(app($files; $host; $overrides))) as $apps |
  check($apps | independent_apps; "App directories or web roots conflict") |
  .frontends = ($apps | map(select(has("frontend")))) |
  del(.frontendOverrides, .["$comment"]) |
  check(.frontends == [] or has("browserHost"); "Frontends require one shared browser host") |
  check(.frontends | valid_frontends; "Invalid or conflicting frontend settings") |
  [required_paths | select($files[.] | regular_file | not)] as $missing |
  check($missing == []; "Required CI files missing or linked in the inventory: \($missing | join(", "))");
