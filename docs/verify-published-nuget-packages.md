# Verify Published NuGet Packages

Published packages are available from two locations:

- For normal consumption, open the [NuGet.org profile](https://www.nuget.org/profiles/duranserkan), select the package and version, then use **Download package**.
- For the exact pre-publish files, select the tag in the [stable release](https://github.com/duranserkan/DRN-Project/actions/workflows/release.yml) or [preview release](https://github.com/duranserkan/DRN-Project/actions/workflows/release-preview.yml) workflow. Match the **NuGet packages and SBOM verified** artifact ID in the `publish` summary to the artifact under **Artifacts**. Extract it into `artifacts/packages/`. Each successful `codeql-pack` run preserves its `packages-attempt-N` artifact for the repository's retention period. A failed validation rerun may not create a new package artifact. Older runs may use `packages`.

For a recovered release, use the package artifact ID in the signed `release-identity` inventory. The inventory records the tag, source commit, run, validated artifact IDs, file hashes and an ordered `images` array of `{name, digest}` records. Each name is an inventory selector and each digest identifies the scanned index. Its ordered `frontends` list binds each app to its validation attempt, web root ID and digest, SBOM ID and coverage ID. A backend-only release has an empty list. Older releases without an inventory may have skipped duplicate versions. For those releases check the attempt that first uploaded each file.

After extracting the artifact into `artifacts/packages/`, replace `RELEASE_VERSION` in the example path and verify an original workflow artifact's provenance and SPDX 2.2 SBOM attestation directly (for preview packages, replace `release.yml` with `release-preview.yml`):

```bash
gh attestation verify \
  artifacts/packages/DRN.Framework.Hosting.RELEASE_VERSION.nupkg \
  -R duranserkan/DRN-Project \
  --signer-workflow duranserkan/DRN-Project/.github/workflows/release.yml

gh attestation verify \
  artifacts/packages/DRN.Framework.Hosting.RELEASE_VERSION.nupkg \
  -R duranserkan/DRN-Project \
  --signer-workflow duranserkan/DRN-Project/.github/workflows/release.yml \
  --predicate-type https://spdx.dev/Document/v2.2
```

NuGet.org adds `.signature.p7s`, changing the package digest. [Verify the repository signature](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-nuget-verify) first, then remove it from a copy before verifying GitHub provenance and SBOM attestations:

```bash
dotnet nuget verify DRN.Framework.Hosting.RELEASE_VERSION.nupkg --all

mkdir -p attestation
cp DRN.Framework.Hosting.RELEASE_VERSION.nupkg attestation/

zip -d attestation/DRN.Framework.Hosting.RELEASE_VERSION.nupkg .signature.p7s

gh attestation verify \
  attestation/DRN.Framework.Hosting.RELEASE_VERSION.nupkg \
  -R duranserkan/DRN-Project \
  --signer-workflow duranserkan/DRN-Project/.github/workflows/release.yml

gh attestation verify \
  attestation/DRN.Framework.Hosting.RELEASE_VERSION.nupkg \
  -R duranserkan/DRN-Project \
  --signer-workflow duranserkan/DRN-Project/.github/workflows/release.yml \
  --predicate-type https://spdx.dev/Document/v2.2
```

Repeat for each package. If verification fails, use the original file from the publishing attempt's artifact.

## Private publication contract

Restoring dependencies from a private mirror does not grant publishing access. A private publisher needs a private repository, restricted artifacts and attestations, a protected release environment and a gateway that supports both immutable packages and immutable portable symbols. Block the release if any of these capabilities is unavailable.

Put the ordered `packages` list in [repository.json](../.github/actions/ci-settings/repository.json). Both [publication modes](portable-ci.md#nuget-publication) include the release author, date and full commit hash in the package description and both Markdown documents.

```json
{
  "packages": ["ExampleApp.Core", "ExampleApp.Data"]
}
```

Keep the destination in [release.json](../.github/actions/nuget-pack-all/release.json). This fictional example pins the UTF-8 SHA-256 of `https://packages.example.test/release` without a trailing slash or newline.

```json
{
  "provider": "private-immutable",
  "tagPrefix": "release/v",
  "rootSha256": "37d6346132158b4464aaa462dc2b34676e7e9530f0c3b9bcea90c784cc80e6e1"
}
```

The private inventory and pending upload list use numbered slots. In this example `slot1` identifies `ExampleApp.Core` and `slot2` identifies `ExampleApp.Data`. Resolve slots using the original release commit's package order. The gateway receives the actual package IDs. Supply approved SBOM labels. Keep source mapping and audits in the local consumer configuration. Map release IDs to the verified local feed. Use the approved mirror for other dependencies and audits.

Pass the protected environment secrets `EXAMPLE_NUGET_ROOT`, `EXAMPLE_NUGET_READ` and `EXAMPLE_NUGET_PUBLISH` as `nuget-private-root`, `nuget-read-token` and `nuget-publish-key` to `publish-release`. Omit `nuget-user`. Reserve that input for public NuGet.org trusted publishing. Keep these secrets out of validation, browser and container builds.

| Private gateway path relative to the pinned base | Required behavior |
|---|---|
| `GET /api/v2/{role}/{lowercase-id}/{version}` | Accept a read-only bearer token. Return the exact original bytes with 200 or an authoritative 404 for absence. |
| `PUT /api/v2/{role}` | Accept a write-only `X-NuGet-ApiKey` and a multipart `package` file. Return 201 or 202. Reject replacement, even during indexing. |

Use `package` for the primary and `symbolpackage` for the symbols. Require TLS and deny redirects. Restrict egress to approved services. Private downloads must match their original digests directly. Keep one writer per version and retry only the original publish job after indexing completes. The signed inventory uses slot names and the verified commit binds the destination policy. See the [private image recovery requirements](../Docker/README.md#private-registry-contract).

## Recover a partial publication

Before publication, the release gate requires the direct and transitive Hosting consumers to compile against the packed release. The publisher checks each package and its matching portable symbols, verifies the protected head and preserves the signed inventory before the first package push.

Restrict NuGet publishing to the approved stable and preview workflows. Ensure each package version has only one writer. [NuGet.org permits replacement of published symbols](https://learn.microsoft.com/en-us/nuget/api/symbol-package-publish-resource#push-a-symbol-package). The publisher rechecks each missing symbol immediately before submission, skips matching bytes and stops on a conflict. Another writer could still publish between the check and the upload.

After submission, [NuGet.org processes uploads asynchronously](https://learn.microsoft.com/en-us/nuget/nuget-org/publish-a-package#package-validation-and-indexing). Before Docker promotion, every package listed in the release commit's [repository.json](../.github/actions/ci-settings/repository.json) and its symbols must be downloadable and match the signed inventory. Confirmation allows up to 15 minutes within the existing 45-minute publish job. A timeout leaves the release unconfirmed.

1. Open the original tag run. Confirm the tag and protected branch still point to its commit. If the inventory upload failed, check the run's artifacts before retrying. A lost response can leave a valid `release-identity` artifact. Once recorded, retry only `publish` in that run. A full rerun can replace the validated artifact IDs and will then be rejected.
2. Check that the original package and inventory artifacts remain available, along with every listed web root and frontend SBOM. Keep all `staged-*` tags from the inventory's staging attempt until promotion succeeds. The publisher verifies the inventory signer, compares all original identities and hashes, rescans the same indexes by digest and cleans up the original staging tags after promotion.
3. Check the package status on NuGet.org for validation failures or pending indexing. Wait for indexing before retrying. Existing packages must pass NuGet.org signature verification and match the original bytes after reconstruction on a copy. Existing symbols must match their original bytes directly. Only missing files are submitted. Even a retry with no uploads verifies the entire release.
4. If the original evidence or any image digest has expired, a ref moved, validation failed or content differs, stop. Investigate the original run and registry state. Use a new reviewed version if recovery is impossible. Never move a published tag to repair a failed run.

### Retire staging tags after abandoning a release

Keep staging tags while recovery is possible. Use this procedure for an abandoned staging attempt or a cleanup warning after successful promotion. First confirm that no retry is queued or running. A fresh staging attempt has its own tags and cannot clean up an earlier attempt.

1. Download `release-identity.json` from the original run's `release-identity` artifact. If the upload never created an artifact, confirm that publication never started. For cleanup only, copy the exact JSON from **Staging evidence for manual cleanup** in that attempt's job summary, including the final newline. Never use the summary to resume publication.
2. Verify the file's GitHub provenance against the repository, stable or preview workflow, original tag ref and commit. Match `run`, `ref`, `commit` and `stagingAttempt` to the original attempt. Compare `imagePolicyHash` with the SHA-256 of the original [Docker Hub policy](../.github/actions/docker-stage-scan-all/registry.json) bytes. Older inventories use `namespaceHash`, the SHA-256 of the namespace without a trailing newline.
3. Remove `refs/tags/release/v` from `ref` to get the version. Check `staged-<version>-run-<run>-<stagingAttempt>` in every approved repository before deleting any tag. Match `images[].name` in order to the release commit’s inventory. Look up each project name in the verified registry policy’s `images` map and compare its remaining index to the signed `digest`. For older runs use the original commit’s aliases or named digest fields. A confirmed missing tag needs no action. If evidence is missing, ambiguous or inconsistent, stop and escalate to the release owner.
4. Delete only verified staging tags by name in Docker Hub. Never delete by digest. Leave exact versions, moving aliases and all other staging tags untouched.
