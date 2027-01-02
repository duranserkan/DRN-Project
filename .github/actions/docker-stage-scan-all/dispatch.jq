import "contract" as ci;

# The only variable parts of the local action manifests are checked selectors and numeric positions.
# Always pass credentials and scanned outputs as action inputs, never as template data.
def checked_names:
  if ci::project_list and length > 0
  then . else error("Invalid release image selectors") end;

def stage_action:
  checked_names |
  to_entries as $images |
  {name: "Stage approved images", description: "Run each pinned build and scan in order",
   inputs: {version:{description:"Validated tag version", required:true},
     platforms:{description:"Approved platform pair", required:true},
     originals:{description:"Signed indexes or an empty array", required:true},
     username:{description:"Private registry user", default:""},
     token:{description:"Private staging token", default:""}},
   outputs: {receipts:{description:"Ordered scan evidence",
     value: ("[" + ([$images[] | "${{ toJSON(steps.image\(.key).outputs) }}"] | join(",")) + "]")}},
   runs: {using:"composite", steps: [$images[] |
     {id: "image\(.key)", name: "Stage and scan \(.value)", uses: "./.github/actions/docker-stage-scan",
      with: {target:.value, version:"${{ inputs.version }}", platforms:"${{ inputs.platforms }}",
        "private-username":"${{ inputs.username }}", "private-token":"${{ inputs.token }}",
        "original-digest":"${{ fromJSON(inputs.originals)[\(.key)].digest || '' }}"}}]}};

def evidence_fields:
  "image-digest", "linux-amd64-image-digest", "linux-amd64-sbom-path",
  "linux-arm64-image-digest", "linux-arm64-sbom-path";

def attest_action:
  checked_names |
  {name: "Attest approved images", description: "Bind every index and both platform SBOMs",
   inputs: {version:{description:"Validated tag version", required:true},
     receipts:{description:"Ordered scan evidence", required:true}},
   runs: {using:"composite", steps: [to_entries[] | .key as $i |
     {name:"Attest \(.value)", uses:"./.github/actions/docker-attest",
      with: ({target:.value, version:"${{ inputs.version }}"} +
        ([evidence_fields as $field | {key:$field,
          value:"${{ fromJSON(inputs.receipts)[\($i)]['\($field)'] }}"}] | from_entries))}]}};

def digest: type == "string" and test("\\Asha256:[0-9a-f]{64}\\z");

def valid_indexes($names):
  type == "array" and length > 0 and map(.name) == $names and
  all(.[]; keys == ["digest","name"] and (.digest | digest));

def scanned_indexes($names):
  if type == "array" and length > 0 and map(.selector) == $names and
    all(.[]; (.["image-digest"] | digest) and
      (.["linux-amd64-image-digest"] | digest) and (.["linux-arm64-image-digest"] | digest) and
      .["linux-amd64-image-digest"] != .["linux-arm64-image-digest"] and
      (.["linux-amd64-sbom-path"] | type == "string" and length > 0) and
      (.["linux-arm64-sbom-path"] | type == "string" and length > 0))
  then map({name:.selector, digest:.["image-digest"]})
  else error("Missing or misordered scan evidence") end;
