# Bind each archive and its separate SBOM to the validated attempt in this tag run.
def verified_frontends($frontends; $run; $sha):
  def matches($id; $name; $digest):
    [.[] | select((.id | tostring) == $id)] |
    length == 1 and (.[0] | .name == $name and .expired == false and
      (.workflow_run.id | tostring) == $run and .workflow_run.head_sha == $sha and
      ($digest == null or .digest == ("sha256:" + $digest)));
  . as $artifacts |
  ($frontends | type == "array") and all($frontends[];
    . as $app |
    (.artifact | test("\\A[a-z][a-z0-9-]{0,62}\\z")) and
    (.attempt | test("\\A[1-9][0-9]*\\z")) and
    (.assetsDigest | test("\\A[0-9a-f]{64}\\z")) and
    ($artifacts |
      matches($app.assetsId; $app.artifact + "-assets-attempt-" + $app.attempt; $app.assetsDigest) and
      matches($app.sbomId; $app.artifact + "-sbom-attempt-" + $app.attempt; null)));
