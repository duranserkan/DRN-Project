# Solution Structure

[DRN-Project](../README.md) organizes its projects and supporting files through [DRN.slnx](../DRN.slnx). The solution folders below are logical IDE groups. Physical project directories live at the repository root.

## Repository areas

1. **Docker:** Standalone dependency stacks and container configuration in `Docker/`. See the [Docker and Docker Compose guide](../Docker/README.md).
2. **Docs:** Project documentation in root Markdown files and `docs/`.
3. **Items:** Shared repository configuration, including `.gitignore`, `.dockerignore`, build settings, `.agent/`, and `.github/` workflows and actions.
4. **Src:** Three groups of source projects: Framework, Nexus, and Sample, described below.
5. **Test:** .NET unit, analyzer, integration, and performance tests in `DRN.Test.*`, shared test support, and `DRN.MultiApp.Testing`. [DRN.Test.BrowserHost](../DRN.Test.BrowserHost/DRN.Test.BrowserHost.csproj) is the standalone executable for hosted Playwright journeys. Frontend tests live with the Sample application. See the [frontend test guide](../Sample.Hosted/README.md#frontend-tests).
6. **docker-compose:** The local application stack for `Sample.Hosted` and its dependencies. The [Compose project](../docker-compose.dcproj) belongs to the Docker solution group and references the root [Compose configuration](../docker-compose.yml).

## Source projects

### Framework

The `DRN.Framework.*` projects provide reusable NuGet packages for compatible .NET applications. They are grouped under `/Src/Framework/` in the solution. Package-specific documentation lives in each module's README and release notes.

`DRN.Framework.Hosting.Generators` is a nonpackable compiler assembly distributed by Hosting. The shared build targets expose it to project-reference consumers, and package consumers inherit it through buildTransitive assets. It emits helpers automatically for eligible SDK Web hosts with their own top-level concrete DRN program. `DRN.Test.Analyzer` owns generator compilation and diagnostic tests.

### Nexus

The Nexus projects are grouped under `/Src/Nexus/`. Their organization alias is `DRN.Nexus`, as in `DRN.Nexus.Hosted` and `DRN.Nexus.Infra`. Nexus connects services and APIs developed with DRN.Framework through a unified web application, API, and background services.

Planned capabilities include:

- [ ] **Configuration Management:** Provide configuration to connected microservices.
- [ ] **Migration Management:** Manage microservice database migrations, including sharding and schema-based multitenancy.
- [ ] **Service Discovery:** Disclose the microservice network.
- [ ] **Observability, Documentation and Monitoring Hub:** Visualize service workflows and related information.

See the [roadmap](../ROADMAP.md#drnnexus) for Nexus release planning.

### Sample

The `Sample.*` projects are grouped under `/Src/Sample/`. The reference application demonstrates DRN.Framework usage for testing, presentation, and documentation, with intended Nexus connectivity. See the [Sample application guide](../Sample.Hosted/README.md) for local startup, developer tools, error handling, notifications, and frontend work.

For prerequisites, package installation, and solution build and test commands, see [Quick Start](quick-start.md).
