# CI configuration and manual transfer

The public configuration uses NuGet.org and Docker Hub. Configure a private destination before enabling any workflow. A blank repository needs protected branches, owner review for CI and dependency changes, required status checks, CodeQL merge protection, dependency review, restricted artifacts and attestations, and separate protected preview and production environments. Block a required check when its service or isolation is unavailable.

## What travels together

Paths in the first two columns are relative to `.github/` unless stated otherwise. Copy each action with its scripts, jq modules and offline fixtures. Keep repository-owned settings local.

| Shared operations | Repository-owned files and settings | Required agreement |
| --- | --- | --- |
| `workflows/frontend-*.yml`, `attest-frontends.yml`, `dependency-validation.yml`, `actions/policy.tests.sh`, `actions/dotnet-test-all/`, `actions/ci-settings/{action.yml,resolve.sh,validate.sh,contract.*}` | `workflows/ci-inventory.yml`, `actions/ci-settings/repository.json`, `CODEOWNERS`, `dependabot.yml`, `dependency-policy.json` | Root solution, hosted apps, disposable hosts, ordered suites, unique artifact names and protected branches. Keep the browser image digest aligned with every frontend lockfile. |
| `actions/frontend-validation`, `npm-dependency-policy`, `restore-frontend-assets`, SDK, build, test, CodeQL, Sonar and vulnerability actions | `workflows/pull-request.yml`, branch callers, analysis settings, host adapters and coverage paths | Retain secretless PRs, the separate browser container, both Playwright suites, all backend reports, same-attempt web assets and merged coverage, and the aggregate gates. |
| `actions/nuget-dependency-policy` checks, `nuget-pack-all/{action.yml,pack.sh}`, `nuget-push-all/action.yml`, `nuget-sbom` and `publish-release/*.ps1` with their tests | `actions/nuget-dependency-policy/restore.json`, `nuget-pack-all/release.json` and `Consumers.config`, root `NuGet.Config` | Match the source and audit policy, package pairs, project names, ordered slots, direct and transitive consumers, supplier and SPDX namespace. |
| `actions/docker-*-all/`, per-image actions, `docker-promote/release-policy.*` and `publish-release/action.yml` | `actions/docker-stage-scan-all/registry.json` | Bind each selector to its approved directory and destination. Keep Hub cleanup exclusive to Hub. |
| Artifact verification, per-platform scans and recovery checks | `workflows/release*.yml`, `actions/verify-release-tag-head`, `actions/release-version-from-tag`, branch filters, concurrency and protected environments | Require the tag and live protected HEAD at validation and publication. Keep both tag-aware actions, the local `release/v` convention, preview filters, previous-tag comparison, publisher permissions and version rules aligned. |

Tag discovery, live ref checks, NuGet and Docker share [version.sh](../.github/actions/release-version-from-tag/version.sh). Stable tags use `release/v1.2.3` on `master`. Preview tags use `release/v1.2.3-preview007` on `develop`. Major, minor and patch numbers cannot have leading zeros. Keep the three-digit preview suffix and branch rules aligned with the workflow triggers when porting.

For a new port, first install the approved actions, policy and inventory on each protected base. `ci-inventory.yml` requires the validated solution and frontend list from the trusted settings action. Require `pr-gatekeeper` and code scanning results on both branches.

[The PR workflow](../.github/workflows/pull-request.yml) calls inventory, frontend validation and dependency workflows with `./.github/workflows/`. Frontend validation calls the app, artifact and browser workflows in turn. GitHub resolves [these workflow definitions](https://docs.github.com/en/actions/reference/workflows-and-actions/workflow-syntax#jobsjob_iduses) at the caller commit. Review changes to those definitions as part of the PR. The jobs check out trusted policy files and workspace actions (`./.github/actions/`) at the event's base SHA. Jobs that test candidate source check it out separately under `src`. Never substitute candidate policy for missing base files.

## CI analysis

[Dependency validation](../.github/workflows/dependency-validation.yml) includes a required lint job for PRs, protected branches, scheduled checks and releases. The job reads the candidate's `.github` tree under `src` without running its actions or scripts. It rejects symbolic links. The workflow supplies the linter settings. Require owner review of workflow changes and enforce the allowed actions and full commit pins in GitHub repository settings too.

- The runner's `yq` and `jq` check external references against `ALLOWED_ACTIONS`. Each reference needs a full commit SHA and an inline version comment such as `# v1.2.3`. Verify the tag against the publisher's commit when updating a pin.
- Local references must resolve to inspected workflows in `.github/workflows/` or action manifests under `.github/actions/`. Only the release steps that use the generated staging and attestation actions or the separately pinned Docker Scout checkout may reference those paths outside the inspected tree.
- Keep [Dependabot](../.github/dependabot.yml) enabled for all GitHub Actions at `/`. Set `cooldown.default-days` to at least three for version updates. Keep any overrides at or above that minimum. Omit dependency filters, cooldown exceptions and path exclusions. If set, `open-pull-requests-limit` must be positive.
- Bash checks standalone `.sh` syntax with `bash -n`. CI verifies the SHA-256 digest of the [PSScriptAnalyzer release package](https://github.com/PowerShell/PSScriptAnalyzer/releases) before extraction and imports its manifest by path. Update the version, source commit and package digest together. Parse errors and errors block the job. Warnings show the rule and location for review. Keep the offline policy fixtures for jq and publication behavior.
- CodeQL scans Actions alongside C# and JavaScript/TypeScript. Keep release workflows isolated from Actions caches.
- Sonar scans the repository root on trusted runs. Keep `**/*.sh` and `**/*.bash` in the project's `sonar.text.inclusions` so the .NET scanner discovers Bash files. After the quality gate, [script verification](../.github/actions/dotnet-sonar-scan/Assert-ScriptAnalysis.ps1) checks that Sonar indexed every tracked `.sh` and `.bash` file as Shell and every `.ps1`, `.psm1` and `.psd1` file as PowerShell. The latest branch analysis must match the submitted [`sonar.buildString`](https://docs.sonarsource.com/sonarqube-cloud/analyzing-source-code/analysis-parameters/parameters-not-settable-in-ui) and commit before and after enumeration. Another submission for the same commit, missing files or unavailable results fail the job. Public projects use anonymous reads. Private projects require Browse permission for the analysis token.

In [GitHub Actions permissions](https://docs.github.com/en/repositories/managing-your-repositorys-settings-and-features/enabling-features-for-your-repository/managing-github-actions-settings-for-a-repository), require full-length commit SHAs and select individual allowed actions. Use the repositories from `ALLOWED_ACTIONS`, including `github/codeql-action` for its three subpaths. Leave blanket publisher permissions disabled. Apply these settings before relying on the PR check because the PR can change its own workflow definition.

## Reading a failed run

Start with **Required checks** in the run summary. Open the first failed job and check its error annotations. A skipped job may depend on an earlier failure. If all jobs succeeded, check the gate for a frontend inventory or Sonar artifact mismatch.

**CI inventory** shows the checked-out source and trusted CI revisions. On a pull request, a change to an action in the proposed source does not update the action loaded from the base. If inventory validation fails, look for both revisions in the inventory step log.

**Backend tests** lists each suite reached before execution stopped. Expand the suite's log group for details. The coverage column records whether collection was requested. Sonar checks the resulting reports separately.

## Repository conventions

[repository.json](../.github/actions/ci-settings/repository.json) owns the ordered allowlists for NuGet packages, images and backend suites. Declare the root solution and each app project once. Adding a project, a package ID or a Dockerfile grants no publication rights. In this example only the portal publishes an image. Both apps can have frontend checks.

```json
{
  "solution": "Example.slnx",
  "browserHost": "Example.Test.BrowserHost",
  "packages": ["ExampleApp.Core", "ExampleApp.Data"],
  "apps": ["Admin.Hosted", "Portal.Hosted"],
  "images": ["Portal.Hosted"],
  "backendTests": ["Example.Test.Unit", "Example.Test.Analyzer", "Example.Test.Integration"]
}
```

| List | What to declare | What must agree |
| --- | --- | --- |
| `packages` | NuGet package IDs in dependency order, unique ignoring case. Each project is `<id>/<id>.csproj`. | Each package needs its symbols and release documents. Source mappings only route restores. Keep the direct and transitive consumer checks aligned with the package they exercise. |
| `apps` | Project names in frontend discovery order. Jobs can run in parallel. | Each project lives at `<name>/<name>.csproj`. A sibling `package.json` enables frontend checks by default. |
| `images` | Names from `apps` in release order. Each requires `<name>/Dockerfile`. | Map each exact project name to a distinct repository name in the registry policy. Registry key order is irrelevant. Signed recovery pins the policy bytes. |
| `backendTests` | One or more test project names in execution order. | [dotnet-test-all](../.github/actions/dotnet-test-all/action.yml) runs `<name>/<name>.csproj` in order and stops on failure. Coverage uses `coverage-<name>.xml`. |

Keep each list explicit. A port without publication can declare `"packages": []` and `"images": []` after removing the corresponding release callers and checks. An empty list blocks the current release flow. The optional `$comment` string is guidance only.

Change membership and order only in `repository.json`. The `*-all` actions validate whole lists before dispatch. Pack follows dependency order. Push checks the pending files before login, then calls `Publish-NuGetModule` for each module with missing files. It rechecks each file before upload. Keep release probes, scans and [offline checks](../.github/actions/policy.tests.sh) mandatory.

Docker staging and attestation call pinned Actions. A shell loop cannot invoke a `uses` step. On a verified release tag, [publish-release](../.github/actions/publish-release/action.yml) creates two local composite actions under a fresh `.ci-images/` directory before artifact downloads. The [templates](../.github/actions/docker-stage-scan-all/dispatch.jq) use fixed action paths, validated selectors and numeric positions. Credentials and evidence pass as inputs. Never generate steps from a PR, artifact or registry response.

Each phase follows `images` order. Require every scan and both platform SBOMs, preflight all destinations, then attest and preserve the signed inventory before package upload. Confirm every package and symbol and repeat preflight before promotion. Publish all exact versions before stable aliases. A retry must match the original ordered selector and digest pairs, policy hash and artifacts.

### NuGet publication

Choose one destination for the entire release in [release.json](../.github/actions/nuget-pack-all/release.json). The release stops if the repository visibility or credentials conflict with the provider. There is no fallback.

| Repository | Provider | Credentials | Signed inventory and pending files |
| --- | --- | --- | --- |
| Public | `nuget.org` | NuGet trusted publishing via OIDC | Package IDs |
| Private | `private-immutable` | Separate read token and write key for the [pinned private gateway](verify-published-nuget-packages.md#private-publication-contract) | `slot1`, `slot2`, etc. in package order |

Both destinations receive the release commit's author name, author date and full hash. Packing appends the same block to `PACKAGE-DESCRIPTION` (the NuGet description), `README.md` and `RELEASE-NOTES.md` (both included at the package root). The checkout is restored after packing. Private package readers can see these details. Restrict access to private packages and release artifacts accordingly.

### Frontend conventions

Frontend discovery can only add checks within a declared app. This lets the first PR adding a web client get coverage without giving that PR control over release targets. Repository-wide npm dependency checks apply even outside those apps.

| Setting | Convention | Override |
| --- | --- | --- |
| `frontendOverrides` | A `package.json` beside the app's `.csproj` enables the frontend. | Key overrides by exact project name. For example, `"frontendOverrides": {"Admin.Hosted": {"frontend": false}, "Portal.Hosted": {"frontend": "Client", "artifact": "portal-ui"}}`. Keep all project and frontend directories outside every project and frontend `wwwroot`. |
| Root `browserHost` | All frontends share one standalone project at `<browserHost>/<browserHost>.csproj`. | Required when a frontend is enabled. Keep it separate from apps and backend suites. Per-app overrides are rejected. |
| Override `artifact` | Lowercase the project name, drop a final `.hosted`, replace dots and underscores with hyphens and append `-frontend`. For example, `Sample.Hosted` yields `sample-frontend`. | Use 1 to 63 characters, starting with a lowercase letter and containing only lowercase letters, digits or hyphens. All generated artifact names must be unique. For example, `web` and `web-unit` both generate `web-unit-coverage`. |

If the default artifact name would be invalid or conflict with another app, declare an artifact override before adding the manifest. For example, `"frontendOverrides": {"3D.Hosted": {"artifact": "three-d"}}` lets the first PR adding `3D.Hosted/package.json` run frontend checks. Omit `artifact` when setting `frontend` to `false`.

CI passes the selected project path to each hosted launcher as `DRN_BROWSER_HOST_PROJECT`. Launch that project's Release executable directly. When migrating, replace any per-app host settings with the shared root property and update the local managed browser command.

Use `"apps": []` with `"images": []` for a solution without hosts. A listed app can publish an image without a frontend. A frontend can run checks without publishing an image.

### Migrating an existing repository

Move the package IDs from `nuget-pack-all/release.json` into `packages` in dependency order. For existing object entries, keep only each `id` string. Remove `module` and `publicHistory`. Leave provider, tag prefix and any private destination pin in the release policy.

Replace app aliases and image selectors with project names. Move custom frontend settings to `frontendOverrides`. Update the registry map and refresh the private settings pin if applicable. Replace `suites` with `backendTests`, preserving project order. For a private port, see [NuGet slots](verify-published-nuget-packages.md#private-publication-contract) and [image bindings](../Docker/README.md#private-registry-contract).

When migrating older settings, expand directory and suite shortcuts to explicit project files. Move top-level frontend settings under the appropriate app. Remove `stable` and `preview` from the inventory. For other branches, update the [release rules and their fixtures](../.github/actions/release-version-from-tag/), workflow triggers, release callers, branch protection and Dependabot together.

Once the protected base supports multiple apps, a PR can enable checks by adding a manifest beside a declared app whose `frontend` setting is omitted. A custom directory requires its manifest in the trusted tree. Removing a required file fails validation. For a new host, land its project and reviewed declaration before adding its frontend. To retire a target, remove its declaration and bindings before deleting files the base still requires. The PR checks proposed settings separately against committed files.

Each frontend gets its own Vite build, Vitest report and two Playwright suites. The gate matches one record per app to the current attempt. Sonar imports every merged report in one analysis alongside backend coverage. Release validation restores each tested archive by ID before packaging. The [attestation workflow](../.github/workflows/attest-frontends.yml) checks each archive and signs its SPDX association before publication. Keep the [recovery inventory](verify-published-nuget-packages.md#recover-a-partial-publication) for the full set.

The application supplies its own SDK projects, solution, tool manifest, lockfiles, build properties, Dockerfiles, web root, Vite and test configuration. Preserve `.node-version`, `.npmrc`, `package.json`, `package-lock.json`, `tsconfig.json`, the coverage helper import and its tests. This npm policy accepts public dependencies only. Block other topologies until there is a reviewed equivalent. Adapt local `buildwww/tests/hosted/` launchers, routes, transport, LCOV root normalization and privacy probes. The browser workflow expects `browserServer.ts`, `runHosted.ts`, `DRN_BROWSER_TRANSPORT`, `DRN_HOSTED_LCOV`, a successful exit and both completion lines. See the [host contract](../Sample.Hosted/README.md#required-hosted-browser-checks).

## Secretless dependency restore

Private NuGet consumption requires an isolated, disposable self-hosted Linux runner and an authenticated gateway **outside** the build. Set `CI_VALIDATION_RUNNER`, `CI_BROWSER_RUNNER`, `CI_ANALYSIS_RUNNER` and `CI_PUBLISH_RUNNER` to separate approved runner labels. Restrict the release and analysis pools to trusted workflows. Set `CI_NUGET_ISOLATION=verified` only after independently verifying runner, Docker and BuildKit egress. The variable alone provides no isolation.

1. In [restore.json](../.github/actions/nuget-dependency-policy/restore.json), use `{"provider":"mirror","consumerPattern":"ExampleApp.*","isolatedRunners":["example-validation-1"]}`. Existing mirror deployments must add exact, case-sensitive runner names before adopting this action. Reserve approved names for verified disposable runners across all pools accessible to the repository. [GitHub allows duplicate names across scopes](https://docs.github.com/en/actions/reference/workflows-and-actions/contexts#runner-context). Labels and wildcards cannot grant approval. PRs use the base commit's list.
   Provide the reserved TLS alias `https://packages.ci.test/v3/index.json` inside the isolated network, including builds. Only the gateway holds upstream credentials. Use a dedicated, read-only snapshot of dependencies approved for PR disclosure. Block untrusted PRs if those packages cannot be shared safely.
2. In root `NuGet.Config` clear package sources, source mappings and audit sources. Use only key `mirror` with the alias above, protocol version 3 for the package source, pattern `*` and the same audit URL. In `Consumers.config` also map `ExampleApp.*` exclusively to the local `release` feed at `%RUNNER_TEMP%/release-feed`. Follow the [offline fixtures](../.github/actions/nuget-dependency-policy/RestorePolicy.Tests.ps1) for exact XML. Check all released IDs against the local pattern.
3. Serve immutable reviewed packages, tools and current [NuGet audit data](https://learn.microsoft.com/en-us/nuget/concepts/auditing-packages) including `VulnerabilityInfo`. Deny public fallback, external resource URLs, redirects, challenges to other hosts, forwarding unknown IDs and unapproved telemetry. Enforce this for discovery, lookups, vulnerability scans and container restores. Use fresh package stores, locked project restores and explicit configuration. [Package source mapping](https://learn.microsoft.com/en-us/nuget/consume-packages/package-source-mapping) alone cannot constrain cached packages or every command.
4. Keep the credential-free config available through `.dockerignore` and use it explicitly in each Dockerfile. Provide verified base images, SDK and tool downloads through approved routes. Never put credentials in PRs, browser jobs, checkout configuration, build arguments, layers, logs or caches. Destroy the runner and builder after each job. Restrict analysis, dependency metadata, artifacts, logs and attestations to authorized recipients.

## Publication and recovery

Restore access grants no publication privileges. The private release environment must support both the [immutable package and symbol contract](verify-published-nuget-packages.md#private-publication-contract) and the [private OCI and evidence contract](../Docker/README.md#private-registry-contract). Configure protected secrets only on the appropriate callers. Fictional names below illustrate the bindings.

| Example secrets | Inputs on `publish-release` |
| --- | --- |
| `EXAMPLE_NUGET_ROOT`, `EXAMPLE_NUGET_READ`, `EXAMPLE_NUGET_PUBLISH` | `nuget-private-root`, `nuget-read-token`, `nuget-publish-key` |
| `EXAMPLE_IMAGE_SETTINGS`, `EXAMPLE_IMAGE_USER`, `EXAMPLE_IMAGE_WRITE` | `docker-private-config`, `docker-username`, `docker-publish-token` |

Leave public login and cleanup inputs empty for private publication. Keep real destinations in protected settings and review their policy hashes. Use an approved analysis destination and a separate analysis secret such as `EXAMPLE_ANALYSIS_TOKEN` only in trusted analysis. Require digest checks, SBOMs, provenance, readback and private retention. Re-run validation jobs together before publication. After the signed inventory exists, retry only the original publish job with the same artifacts, approved destinations, versions and staged digests. Stop on expired evidence, changed refs, redirects, mismatches or incompatible providers.

## Manual sync example

From the physical common parent of fictional direct children `ExampleSeed` and `ExampleApp`, use [manual sync](../.agent/workflows/sync.md). The example assumes the seed has top-level `Web` and `Api` projects and the corresponding target projects already exist. Confirm every literal against both trees before planning.

~~~text
/sync pair: ExampleSeed & ExampleApp; direction: ExampleSeed -> ExampleApp; only: .github/workflows & .github/actions & .github/CODEOWNERS & .github/dependency-policy.json & .github/dependabot.yml & agent & .node-version & global.json & .config/dotnet-tools.json & Directory.Build.props & NuGet.Config & .dockerignore & Web/Dockerfile & Api/Dockerfile & Web/.npmrc & Web/buildwww/tests; map: Web/Dockerfile = ExampleApp.Web/Dockerfile & Api/Dockerfile = ExampleApp.Api/Dockerfile & Web/.npmrc = ExampleApp.Web/.npmrc & Web/buildwww/tests = ExampleApp.Web/buildwww/tests
~~~

`agent` selects `AGENTS.md`, rules, workflows, skills and the local profile. Reconcile the profile against the target's public facts. Exclude `.agent/temp/**`, secrets, private metadata, build output and caches. Preserve target callers, policies and identities as reviewed local differences. Inventory the application dependencies above, consumer fixtures, owner guides and any additional imports. Obtain separate scope approval for missing dependencies. Review Apply and Acceptance per subscope, verify the user's commit, then repeat the same scope and mappings. Shared files should agree and only recorded local differences should remain. A new or unexplained difference needs review.
