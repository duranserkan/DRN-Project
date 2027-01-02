# Compare the ordered application inventory before trusting any download IDs.
def valid_receipts($expected; $release):
  def id: type == "string" and test("\\A[1-9][0-9]*\\z");
  type == "array" and
  map(del(.assetsId, .assetsDigest, .coverageId, .sbomId, .attempt)) == $expected and
  all(.[];
    (.assetsId | id) and (.coverageId | id) and (.attempt | id) and
    (.assetsDigest | type == "string" and test("\\A[0-9a-f]{64}\\z")) and
    (if $release then (.sbomId | id) else .sbomId == "" end)) and
  (map(.attempt) | unique | length <= 1) and
  ([.[] | .assetsId, .coverageId, (.sbomId | select(. != ""))] | length == (unique | length));
