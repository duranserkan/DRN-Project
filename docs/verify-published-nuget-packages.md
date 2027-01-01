# Verify Published NuGet Packages

Published packages are available from two locations:

- For normal consumption, open the [NuGet.org profile](https://www.nuget.org/profiles/duranserkan), select the package and version, then use **Download package**.
- For the exact pre-publish files, select the tag in the [stable release](https://github.com/duranserkan/DRN-Project/actions/workflows/release.yml) or [preview release](https://github.com/duranserkan/DRN-Project/actions/workflows/release-preview.yml) workflow. In the `publish` job summary, follow **NuGet packages and SBOM** to download the artifact used by that attempt, then extract the archive into `artifacts/packages/`. Each successful `codeql-pack` run preserves its `packages-attempt-N` artifact under that attempt number for the repository's retention period. A failed validation rerun may not create a new package artifact. For older runs, download `packages` under **Artifacts** and extract it into `artifacts/packages/`.

For a recovered release, use the package artifact ID in the signed `release-identity` inventory. The inventory records the tag, source commit, run, validated artifact IDs, file hashes, frontend archive digest and both scanned image indexes. Older releases without an inventory may have skipped duplicate versions. For those releases check the attempt that first uploaded each file.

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

## Recover a partial publication

Before publication, the release gate requires the direct and transitive Hosting consumers to compile against the packed release. The publisher checks each package and its matching portable symbols, verifies the protected head and preserves the signed inventory before the first package push.

Restrict NuGet publishing to the approved stable and preview workflows. Ensure each package version has only one writer. [NuGet.org permits replacement of published symbols](https://learn.microsoft.com/en-us/nuget/api/symbol-package-publish-resource#push-a-symbol-package). The publisher rechecks each missing symbol immediately before submission, skips matching bytes and stops on a conflict. Another writer could still publish between the check and the upload.

After submission, [NuGet.org processes uploads asynchronously](https://learn.microsoft.com/en-us/nuget/nuget-org/publish-a-package#package-validation-and-indexing). Docker promotion requires all five packages and all five symbol files to be downloadable and match the signed inventory. Confirmation allows up to 15 minutes within the existing 45-minute publish job. A timeout leaves the release unconfirmed.

1. Open the original tag run. Confirm the tag and protected branch still point to its commit. If the inventory upload failed, check the run's artifacts before retrying. A lost response can leave a valid `release-identity` artifact. Once recorded, retry only `publish` in that run. A full rerun can replace the validated artifact IDs and will then be rejected.
2. Check that the original package, web root, frontend SBOM and inventory artifacts remain available. Keep both `staged-*` tags from the inventory's staging attempt until promotion succeeds. The publisher verifies the inventory signer, compares the original identities and hashes, rescans the same indexes by digest and cleans up the original staging tags after promotion.
3. Check the package status on NuGet.org for validation failures or pending indexing. Wait for indexing before retrying. Existing packages must pass NuGet.org signature verification and match the original bytes after reconstruction on a copy. Existing symbols must match their original bytes directly. Only missing files are submitted. Even a retry with no uploads verifies the entire release.
4. If the original evidence or either image digest has expired, a ref moved, validation failed or content differs, stop. Investigate the original run and registry state. Use a new reviewed version if recovery is impossible. Never move a published tag to repair a failed run.

### Retire staging tags after abandoning a release

Keep staging tags while recovery is possible. Use this procedure for an abandoned staging attempt or a cleanup warning after successful promotion. First confirm that no retry is queued or running. A fresh staging attempt has its own tags and cannot clean up an earlier attempt.

1. Download `release-identity.json` from the original run's `release-identity` artifact. If the upload never created an artifact, confirm that publication never started. For cleanup only, copy the exact JSON from **Staging evidence for manual cleanup** in that attempt's job summary, including the final newline. Never use the summary to resume publication.
2. Verify the file's GitHub provenance against the repository, stable or preview workflow, original tag ref and commit. Match `run`, `ref`, `commit` and `stagingAttempt` to the original attempt. Verify the SHA-256 of the Docker Hub namespace without a trailing newline against `namespaceHash`.
3. Remove `refs/tags/release/v` from `ref` to get the version. Check `staged-<version>-run-<run>-<stagingAttempt>` in both repositories before deleting either tag. A confirmed missing tag needs no action. Each remaining index digest must match `sample` for `drn-project-sample` or `nexus` for `drn-project-nexus`. If evidence is missing, ambiguous or inconsistent, stop and escalate to the release owner.
4. Delete only verified staging tags by name in Docker Hub. Never delete by digest. Leave exact versions, moving aliases and all other staging tags untouched.
