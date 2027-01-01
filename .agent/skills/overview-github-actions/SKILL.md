---
name: overview-github-actions
description: Use when reviewing or modifying GitHub Actions workflows, composite actions, CI gates, release pipelines, Docker publishing, package publishing, or security scanning.
last-updated: 2027-01-01
difficulty: intermediate
---

# GitHub Actions And Deployment

> Portable CI/CD guidance. Load the repository profile for exact workflow names, branches, tags, registries, and publish targets.

## Workflow Strategy

| Family | Purpose |
|--------|---------|
| Pull request | Secretless validation for untrusted changes |
| Development branch | Baseline build, test, and quality gate |
| Protected branch | Deeper analysis, scheduled scans, or release readiness |
| Release tag | Build once, scan, publish packages/images, attest artifacts |
| Preview tag | Publish prerelease packages/images with fixed-width preview ordering |

## Security Rules

- Apply [confidentiality](../basic-security-checklist/SKILL.md#confidentiality) to runner output, summaries, artifacts, scanners, caches and attestations. Use bounded public labels captured before test fixtures. Keep failures separate from missing coverage evidence.
- Load paths, suites, release inventories, providers and destinations from trusted local policy. Test public and fictional private settings offline. Block missing capabilities before any lookup or login. Check restore, source mappings, audits, redirects, registry challenges, symbols, readback and cleanup for public fallback.
- Require isolated secretless access for PR and browser checks or block the required job. Keep upstream credentials outside builds, layers and caches. Separate feed consumption from publication.
- Use `pull_request`, not `pull_request_target`, when PR code executes.
- Keep PR workflows secretless unless the workflow is carefully split between trusted and untrusted code.
- For split-checkout PR workflows, checkout trusted CI/control-plane code at the immutable event base SHA and checkout PR-controlled source into a separate path.
- For a new trusted action, check the first PR against the actual base tree. Land prerequisites before callers or use a reviewed transition bound to the exact old base. Never fall back to candidate code or settings.
- Use `$/` for same-repository actions that should resolve at the running commit. Preserve workspace-relative `./` references when a split-checkout workflow or its shared composite actions intentionally load trusted code from the checked-out base SHA.
- Set explicit `timeout-minutes` on jobs that run untrusted or expensive code, and keep aggregate gatekeeper jobs short.
- Pin third-party actions to full immutable Git commit SHAs with version comments. Verify tag-to-commit alignment from the official upstream repository. Dereference annotated tags. Container bases require verified registry content digests.
- Protect `.github/workflows/**`, `.github/actions/**`, and `CODEOWNERS` with code-owner review.
- Gate publishing credentials behind build/test/security-scan success.
- Keep browser processes on separate runners from credential-bearing analysis. Collect coverage in the owning jobs. Submit one analysis after all required suites and reports pass validation.
- Check when the scanner opens each report. Register paths before the build if required and defer report preparation only when the scanner supports it. Keep the scanner session on one runner.
- Use job dependencies and validated outputs for artifact handoffs. Verify producer success, commit, run, attempt, immutable ID and digest. Reject missing IDs and stale results on producer or consumer reruns. Require measured benefit before adding custom coordination.
- Bound external waits, requests and retries within the job budget. Reserve time for downstream gates and reject late results.
- Upload scanner results when supported. A custom SARIF verifier must fail on missing, empty, malformed, or unparsable results. If platform code-scanning merge protection replaces it, require that protection in branch rulesets.
- Feed global project guidelines to review tools through their guideline-file mechanism instead of duplicating portable rules into long path instructions.

## Composite Actions

For repeated operations on a fixed set of targets, pair a single-target action with a `*-all` action. Keep the same name stem for both.

- The individual action validates one target and performs one operation. Reject files or digests outside that target's contract. Check existing state before writing and verify the result.
- The `*-all` action declares each instance as a named `uses` step with explicit inputs. Keep shared setup, authentication, ordering and checks across targets here. Pass credentials only to the instances that need them.
- Make release order visible. Check every image before the first write and publish every immutable version before advancing any stable alias. For packages, validate the complete inventory before dispatch and pass each instance only its pending files in dependency order.
- Exercise the individual operation and the declared sequence. Cover a conflict on a later target, preview isolation and recovery after a partial write.

Composite actions are part of the CI control plane. Review their contracts:

- Inputs are validated and quoted.
- Secrets are passed only to steps that need them.
- Working directories are explicit.
- Tool versions come from profile, lockfiles, or setup actions.
- Outputs are documented and consumed by downstream jobs deliberately.
- Dependency restore steps should not execute third-party lifecycle scripts unless a documented exception is required for production build correctness.

## Release Pipeline Checks

- Version is derived from the repository's tag or package metadata.
- Tag filters, version extraction guards, and package/image metadata rules agree on the same stable and preview tag shapes.
- Check branch ancestry with exact refs and `git merge-base --is-ancestor`. Branch lists and substring matches are insufficient.
- Build artifacts used for packaging are the same artifacts that were scanned or tested.
- Recheck live refs before package pushes and tag promotion. Sign an inventory of the original run, commit, artifact IDs, hashes and scanned digests before publication. Verify it on retry. Retain staged content through promotion and submit only verified missing files. Duplicate responses cannot establish identity.
- Check package and symbol roles before the first upload. For replaceable files, restrict writers and recheck immediately before submission. If validation is asynchronous, bound the wait for registry readback and require all files to match the signed inventory before dependent promotion.
- Serialize writers to the same moving alias. Reject conflicting version tags and unverified or backward alias changes. Verify promoted digests and document the registry protections needed against other writers.
- If a registry mutates published artifacts, preserve the attested build bytes for consumer verification. For a documented reversible signing mutation, verify the registry signature first. Modify only a copy and require its reconstructed digest to match the attestation. A content-equivalent repack does not prove byte equality.
- Parallelize only when generated-file boundaries are explicit. If package build output, frontend assets, or Docker context files cross job boundaries, add artifact upload/download or keep dependent steps in one job.
- Docker images are built with SBOM/provenance when supported.
- For multi-platform images, bind each platform-specific SBOM to that platform's immutable image manifest digest. Bind an SBOM to the index digest only when the SBOM deliberately and verifiably covers the complete index.
- Package publishing and Docker tag promotion happen after security gates and staged-image CVE scans, not before.
- Registry and package publishing secrets are scoped to the steps or composite actions that need them.
- Dependency-only upgrades are not listed in release notes unless they are breaking, security-relevant, user-facing, or alter published package artifacts.

## Docker Standards

When Docker publishing is in scope, verify:

- Dockerfile paths and image names come from the repository profile or workflow files.
- Multi-arch settings match the supported runtime targets.
- Base images use verified digests under the repository's update policy.
- CVE gates match the repository's risk tolerance.
- Promotion reuses scanned image digests when the pipeline supports it.
- SBOM extraction uses the immutable image or platform digest, not a mutable tag that can move after validation.
- Scanner inputs identify the exact image under review, preferably by repository plus staged digest, not runner-local defaults.
- CVE severity filters are explicit. Include `unspecified` only when unknown severity intentionally blocks release.
- Preview metadata must not overwrite stable tags such as `latest` or `major.minor`. Derive Docker tags from the extracted release version.

## Required Secrets

Document public input names and scopes in deployment docs. Keep private settings and values in the authorized environment.

## Related Skills

- [basic-git-conventions](../basic-git-conventions/SKILL.md) - Branching, tagging, and release-note conventions.
- [basic-security-checklist](../basic-security-checklist/SKILL.md) - Security review triggers.
