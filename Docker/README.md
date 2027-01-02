# Docker and Docker Compose

This guide covers local containers, Docker Compose stacks, existing data volumes, and published image verification for [DRN-Project](../README.md).

## Container updates

2026-12-20: Sample and Nexus now use refreshed Ubuntu Resolute base images for ASP.NET Core 11.0.1 and .NET SDK 11.0.101. Rebuild and redeploy both images to pick up the new base layers.

2026-12-09: Sample and Nexus images now use ASP.NET Core runtime 11.0.1 and .NET SDK 11.0.101. Both retain Ubuntu Resolute with the chiseled-extra runtime and pin verified Microsoft Container Registry multi-platform manifest digests. Rebuild and redeploy the application images to apply the update.

2026-11-11: Sample and Nexus now target .NET 11 and use ASP.NET Core 11.0.0 for the final runtime image. SDK 11.0.100 and Ubuntu Resolute remain unchanged. Both images use verified Microsoft Container Registry multi-platform manifest digests. Rebuild and redeploy to apply the runtime upgrade.

2026-11-10: Sample and Nexus use .NET SDK 11.0.100 for container builds and ASP.NET Core 10.0.14 for the final runtime image.

2026-10-27: Sample and Nexus images now use ASP.NET Core runtime 10.0.14 and SDK 10.0.403, incorporating the [.NET 10.0.14 security release](https://github.com/dotnet/core/blob/main/release-notes/10.0/10.0.14/10.0.14.md). Both retain Ubuntu Resolute, with the chiseled-extra runtime, and pin verified Microsoft Container Registry multi-platform manifest digests. Rebuild and redeploy the application images to apply the update.

## Local development

Install [Docker](https://www.docker.com/) and keep its daemon running. Docker Compose stacks require Compose 2.30 or newer.

When running the sample with `dotnet run --project Sample.Hosted` from the repository root, its default Debug/Development startup provisions PostgreSQL through Testcontainers on host port **6432**. Keep that port available. The sample runs at http://localhost:5998.

### Start the application stack

The local Development launchers also provision reusable Mailpit inboxes. Sample uses SMTP port 6025 and [inbox port 6825](http://127.0.0.1:6825). Nexus uses SMTP port 7025 and [inbox port 7825](http://127.0.0.1:7825). Both ports bind to loopback. Use synthetic recipients in these shared development inboxes.

Sample and Nexus require email confirmation in every environment. For the Staging Compose stack, set `Smtp__Host` and `Smtp__FromAddress` in `.env`. Use a sender of the form `noreply@<domain>` on your deployment's domain. The template uses STARTTLS on port 587. Adjust `Smtp__Port` and `Smtp__Security` for your relay and supply `Smtp__Username` and `Smtp__Password` secrets if required.

For a fresh local stack, copy the template from the repository root:

```bash
cp -n .sample-env .env
```

Set the relay and sender in `.env`, then start the stack:

```bash
docker compose up -d --build
```

The [root Compose stack](../docker-compose.yml) runs `Sample.Hosted` with the services from [Docker/Infra](Infra/docker-compose.yml). The template includes public local development credentials and keys. Set the relay host and sender before validating or starting this stack.

The copy command preserves an existing `.env`. Existing installations should edit their current file and follow the [migration guidance](#existing-data-and-migration).

### Start standalone dependencies

Choose the directory for the dependencies you need:

| Directory | Services |
|---|---|
| [Docker/Postgre](Postgre/docker-compose.yml) | PostgreSQL |
| [Docker/Rabbitmq](Rabbitmq/docker-compose.yml) | RabbitMQ with read-only configuration mounts |
| [Docker/Graylog](Graylog/docker-compose.yml) | Graylog and its MongoDB and Data Node dependencies |
| [Docker/Infra](Infra/docker-compose.yml) | PostgreSQL, RabbitMQ, and Graylog with its dependencies |

Run these commands from the selected directory:

```bash
cp -n .sample-env .env
docker compose up -d
```

Choose one stack for each dependency because the stacks share host ports.

### Local access

| Service | Local address | Username | Password |
|---|---|---|---|
| Sample | http://localhost:5998 | Register through the app | Set via emailed code after confirmation |
| PostgreSQL | localhost:5432, database `drn` | `drn` | `drn` |
| RabbitMQ management | http://localhost:15672 | `drn` | `drn` |
| Graylog | http://localhost:9000 | `admin` | `drn` |

Graylog requires its initial Data Node setup through the preflight UI. Use the temporary credentials shown in its container logs for that step. The configured `admin` / `drn` login applies afterward. See [Graylog's Docker setup instructions](https://go2docs.graylog.org/current/downloading_and_installing_graylog/docker_installation.htm).

## Credentials and network access

The public credentials and encryption keys are only for local development with disposable data. Before using a shared deployment, replace them with unique secrets:

- Generate a Nexus key with `openssl rand -hex 32` and keep `NexusAppSettings__Keys__0__Format=Hex`.
- Generate `DrnAppFeatures__SeedKey` independently. Use 58-256 ASCII characters with uppercase, lowercase, digits, and at least one of `!*()-_`, with no more than four sequential or three identical characters in a row.
- Preserve both keys across restarts.

The application still rejects its built-in staging example keys. The local template supplies separate values that satisfy validation.

All published ports in the root and standalone dependency Compose stacks bind to `127.0.0.1`, including the Sample app, PostgreSQL, RabbitMQ, and Graylog. Container-to-container connections use service names and container ports. Remote access requires an explicit deployment override with appropriate authentication and transport protection.

The root stack serves Sample over HTTP at http://localhost:5998. It does not publish port 5999 or mount a TLS certificate. For HTTPS, configure a separate deployment override with an explicit Kestrel HTTPS endpoint, certificate settings, and the corresponding port mapping.

## Existing data and migration

Fresh PostgreSQL stacks use `postgres:19.0-alpine3.25` (`sha256:6b82e2d3451fb17269ec8993e3aaad8e02f8d729c8c207a0a3cb83a3e938b6b8`, verified against [Docker Hub tag metadata](https://hub.docker.com/v2/repositories/library/postgres/tags/19.0-alpine3.25) on 2026-12-19, including Linux AMD64 and ARM64 entries). PostgreSQL 19 cannot read data directories initialized by PostgreSQL 18. Before starting an updated stack with an existing PostgreSQL 18 volume, back up the cluster with `pg_dumpall` while PostgreSQL 18 is running, then restore into a fresh PostgreSQL 19 volume or migrate with `pg_upgrade`. For disposable local data, remove the old volume before starting the updated stack. For local Testcontainers development with `Reuse = true` on port 6432 or 7432, remove any existing PostgreSQL 18 development container before launching PostgreSQL 19. See the [PostgreSQL 19 upgrade guide](https://www.postgresql.org/docs/19/upgrading.html).

Fresh Graylog stacks use Graylog and Data Node 7.2.3 with MongoDB 8.2.12. Before starting the updated stack with a MongoDB 7.0 volume, back up the deployment. Update both Graylog image overrides in the existing `.env` from the matching sample and upgrade Graylog and Data Node while MongoDB is still on 7.0. Graylog 7.2 supports both database versions. See the [Graylog compatibility matrix](https://go2docs.graylog.org/current/downloading_and_installing_graylog/compatibility_matrix.htm).

Use an intermediate MongoDB 8.0 image for the existing volume. Follow the [standalone upgrade from 7.0 to 8.0](https://www.mongodb.com/docs/manual/release-notes/8.0-upgrade-standalone/), confirm feature compatibility version 8.0, then apply the stack's 8.2.12 pin using the [8.0 to 8.2 upgrade procedure](https://www.mongodb.com/docs/manual/release-notes/8.2-upgrade-from-8.0/).

For new local databases, the templates provide PostgreSQL and RabbitMQ password `drn`, a fixed Graylog secret, the hash of Graylog password `drn`, and RabbitMQ hostname `drn-rabbit`. Compose rejects missing required values if the template has not been copied or a required value is cleared.

For existing databases, edit the existing `.env` rather than replacing it with the template. Configuration changes do not automatically migrate stored credentials:

- **PostgreSQL:** Changing `POSTGRES_PASSWORD` in `.env` does not rotate the stored password. Rotate it in PostgreSQL and update clients together.
- **RabbitMQ:** Preserve the broker's original hostname and follow the [RabbitMQ setup and migration instructions](Rabbitmq/README.md) before reusing an existing volume.
- **Graylog:** Change the root password through `GRAYLOG_ROOT_PASSWORD_SHA2`, but preserve the existing `GRAYLOG_PASSWORD_SECRET`. Changing that secret can invalidate sessions and encrypted data.

The root, Infra, and standalone PostgreSQL stacks fix `PGDATA` to `/data/postgres`, matching their `drn-postgres-data` volume mount. A `PGDATA` value in `.env` no longer overrides this path. Existing databases already on the same major version and using the default path need no path migration. If you previously used another path, back up that database and migrate it to the named volume before recreating the container. Changing the configuration does not move existing data.

## Verify Published Container Images

Stable images use an exact `X.Y.Z` tag and a moving `X.Y` alias. Previews use only `X.Y.Z-previewNNN`. Each stable release line has one queued publisher. It checks every repository, publishes all exact versions and advances aliases only from verified older versions. An existing exact tag must resolve to the scanned digest. A partial promotion can leave the repositories at different versions. Follow [release recovery](../docs/verify-published-nuget-packages.md#recover-a-partial-publication) before retrying.

For each public Docker Hub repository, restrict writers to the publisher. In [Tag mutability settings](https://docs.docker.com/docker-hub/repos/manage/hub-images/immutable-tags/), make exact versions immutable with `^[0-9]+\.[0-9]+\.[0-9]+(-preview[0-9]{3})?$`. Leave the moving and staging tags mutable. Confirm this separately in Docker Hub. Registry enforcement protects against writes outside the workflow. The publisher needs public registry reads and a verifiable OCI version annotation on an existing alias and its exact version.

Stable and preview releases publish provenance for each multi-platform image index and a separate SPDX 2.3 SBOM attestation for each `linux/amd64` and `linux/arm64` manifest. Separate platform bindings prevent one architecture's inventory from representing another. Replace `RELEASE_VERSION`, inspect the image, then replace `PLATFORM_MANIFEST_HEX_DIGEST` with the hexadecimal part of the corresponding platform digest (for preview images, replace `release.yml` with `release-preview.yml`):

```bash
docker buildx imagetools inspect docker.io/duranserkan/drn-project-sample:RELEASE_VERSION

gh attestation verify \
  oci://index.docker.io/duranserkan/drn-project-sample:RELEASE_VERSION \
  -R duranserkan/DRN-Project \
  --signer-workflow duranserkan/DRN-Project/.github/workflows/release.yml

gh attestation verify \
  oci://index.docker.io/duranserkan/drn-project-sample@sha256:PLATFORM_MANIFEST_HEX_DIGEST \
  -R duranserkan/DRN-Project \
  --signer-workflow duranserkan/DRN-Project/.github/workflows/release.yml \
  --predicate-type https://spdx.dev/Document/v2.3
```

Replace `drn-project-sample` with `drn-project-nexus` to verify the Nexus image.

## Private registry contract

The [local release policy](../.github/actions/docker-stage-scan-all/registry.json) selects Docker Hub for these public images. A private repository must replace it with `{"provider":"private-oci","settingsSha256":"<64 lowercase hex digits>"}` and use a protected release environment. Pin the SHA-256 of the exact UTF-8 bytes of the `DOCKER_PRIVATE_CONFIG` secret, including any final newline. Review changes to this pin with the release policy. Never commit the real settings.

The ordered `images` list in [repository.json](../.github/actions/ci-settings/repository.json) selects apps to publish. Each project uses `<name>/Dockerfile`. Both public and private registry settings map the exact project names to distinct repository names. The release rejects extra, missing or mismatched entries before login or cleanup. Frontend activation has no effect on this list.

For example, a fictional deployment could list `ExampleApp.Web` and `ExampleApp.Api` in `apps` and declare `"images": ["ExampleApp.Web", "ExampleApp.Api"]`. Staging, attestation, promotion and cleanup follow the array order. Signed recovery requires the same ordered project names and original digests. Replace each placeholder with a verified SHA-256 in lowercase hex. Match `tagPrefix` to the local tag filters.

```json
{
  "provider": "private-oci",
  "registry": "registry.example.test:5443",
  "namespace": "example/app",
  "tagPrefix": "release/v",
  "images": {
    "ExampleApp.Web": "web",
    "ExampleApp.Api": "api"
  },
  "generator": "tools/sbom",
  "generatorSha256": "<mirrored SBOM generator digest>",
  "evidenceSha256": "<approved evidence executable digest>",
  "retention": "staging-only"
}
```

Provision the following before enabling either release workflow.

- Use an isolated, ephemeral Linux self-hosted runner. Trust the registry certificate. Enforce network restrictions on the runner, daemon, builder and evidence tools. Allow only approved private services for image operations. Block redirects, external token challenges, public discovery, telemetry and public mirrors. Mirror verified dependencies and use an approved credential-free restore gateway. Never pass registry credentials to the build, a PR or a browser job. Destroy local state after each job, including on cancellation.
- Set `BUILDX_BUILDER` on the runner to the approved, nondefault builder name. Set [`BUILDX_CONFIG`](https://docs.docker.com/build/building/variables/#buildx_config) to its absolute state directory. If omitted, the workflow uses the `buildx` subdirectory of the runner's original Docker config directory. Before staging, it checks that running nodes of this builder advertise both `linux/amd64` and `linux/arm64`. Both builds use that name and state with separate release credentials.
- Supply release-only `DOCKER_USERNAME` and `DOCKER_PUBLISH_TOKEN` for the approved host. Require direct HTTPS Basic authentication, OCI index and attestation support, and manifest reads by tag and digest. A missing manifest must return HTTP 404 with `MANIFEST_UNKNOWN`. Promotion writes identical index bytes and verifies the digest after publication. Require exclusive publisher access, immutable exact versions, serialized stable aliases and no preview aliases.
- Keep staging tags through the recovery window. Retry with the same approved settings and the original digests. Use registry policy to expire **only staging tags** after recovery. Never delete a shared manifest by digest. The Hub cleanup token and API apply only to public Hub releases.

### Private evidence provider

The operator must supply a reviewed `image-evidence` executable on the trusted runner path. Provision independent pull-only access for its scanner. Each scan starts without the publisher login and with an empty Docker config directory. This repository supplies no private service or credentials. The pinned executable must check actual provider capabilities, use an up-to-date offline vulnerability database, and keep reports, signatures and attestations in protected storage. Return a single JSON object and exit successfully only after verifying the requested operation. Missing or unverified evidence blocks publication.

| Operation | Required evidence |
| --- | --- |
| `capabilities` | `{"egress":"isolated","redirects":false,"scanner":"offline","scannerAccess":"pull-only","attestations":"private","immutableVersions":true,"stagingRetention":"through-recovery"}` |
| `scan --image IMAGE@DIGEST --platform PLATFORM --severities critical,high,medium,low --sarif FILE` | Scan each platform manifest including base layers. Preserve private SARIF 2.1.0 even on findings. Success requires empty results, `findings: 0` and `privateSarif: true`. If a run lists invocations, each must report `executionSuccessful: true`. |
| `provenance --image IMAGE@DIGEST --commit SHA` | Sign the index, read back and verify the provenance and return the matching `commit`. |
| `sbom --image IMAGE@DIGEST --sbom FILE` | Sign and verify each manifest's SPDX 2.3 document by readback. Return the exact file's hex `sbomSha256`. |

Each scan, provenance or SBOM receipt must also contain the requested `operation`, the full `sha256:` image `digest` and `verified: true`. Review network isolation, the signing identity and private readback independently before authorizing a release.
