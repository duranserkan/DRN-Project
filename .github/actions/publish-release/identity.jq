def original_id:
  if .total_count == 0 and .artifacts == [] then "new"
  elif .total_count == 1 and (.artifacts | length) == 1 and
    .artifacts[0].name == "release-identity" and .artifacts[0].expired == false
  then .artifacts[0].id
  else error("Ambiguous or expired release identity") end;

def release_inputs($context):
  {run: $context.GITHUB_RUN_ID, commit: $context.GITHUB_SHA, ref: $context.GITHUB_REF,
   frontends: ($context.FRONTENDS | fromjson), packagesId: $context.PACKAGES_ID};

# The staging attempt stays fixed across publication retries.
def release_identity($context):
  release_inputs($context) +
  {stagingAttempt: $context.STAGING_ATTEMPT, files: ., imagePolicyHash: $context.IMAGE_POLICY_HASH,
   images: ($context.IMAGES | fromjson)};

def matches_original($context):
  release_inputs($context) as $expected |
  .run == $expected.run and .commit == $expected.commit and .ref == $expected.ref and
  .packagesId == $expected.packagesId and .frontends == $expected.frontends and
  (.stagingAttempt | test("^[1-9][0-9]*\\z")) and
  ((.stagingAttempt | tonumber) < ($context.GITHUB_RUN_ATTEMPT | tonumber)) and
  (.imagePolicyHash | test("^[0-9a-f]{64}\\z"));
