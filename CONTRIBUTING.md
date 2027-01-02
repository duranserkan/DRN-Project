# Contributing to DRN-Project

Thank you for your interest in contributing to DRN-Project! This document provides
guidelines and information for contributors.

## How to Contribute

### Reporting Bugs

1. **Check existing issues** — search [open issues](https://github.com/duranserkan/DRN-Project/issues) to avoid duplicates.
2. **Create a new issue** with:
   - A clear, descriptive title
   - Steps to reproduce the behavior
   - Expected vs actual behavior
   - Environment details (.NET version, OS, package version)

### Suggesting Features

Open an issue with the `enhancement` label. Describe:
- The problem your feature solves
- Your proposed solution
- Alternative approaches you considered

Wait for maintainer discussion and approval on the issue before beginning work.

### Submitting Changes

1. **Get issue approval first** — before writing code or opening a pull request, ensure there is an open issue describing your proposed change and that a maintainer has explicitly approved it. This ensures alignment with the project roadmap and prevents wasted effort.
2. **Fork** the repository
3. **Create a branch** from `develop`:
   ```bash
   git checkout -b feature/your-feature develop
   ```
4. **Make your changes** following the conventions below
5. **Write or update tests** — unit and analyzer tests before integration tests (DTT philosophy)
6. **Run the test suite**:

   ```bash
   dotnet run --project DRN.Test.Unit/DRN.Test.Unit.csproj
   dotnet run --project DRN.Test.Analyzer/DRN.Test.Analyzer.csproj
   dotnet run --project DRN.Test.Integration/DRN.Test.Integration.csproj
   ```
7. **Commit** with a clear message following [Conventional Commits](https://www.conventionalcommits.org/):
   ```
   feat(SharedKernel): add new entity base class
   fix(Utils): correct SKID timestamp overflow handling
   ```
8. **Push** your branch and open a **Pull Request** against `develop`

### Pull Request Guidelines

- Link and reference the approved issue (e.g., `Fixes #123` or `Closes #123`)
- Do not open pull requests without prior issue discussion and maintainer approval
- Describe what changes you made and why
- Ensure CI passes (build + tests)
- Keep PRs focused — one logical change per PR
- Squash merge to `develop`

## Development Setup

### Prerequisites

- [.NET SDK and runtime prerequisites](docs/quick-start.md#prerequisites)
- [Docker](https://www.docker.com/) (required for Testcontainers in integration tests)
- [Node.js](https://nodejs.org/) (for frontend/Vite build, if modifying UI)

### Building

```bash
dotnet build DRN.slnx
```

### Dependency lock files

See [CI configuration and manual transfer](docs/portable-ci.md) for trusted validation paths, secretless restores and private publication requirements.

CI installs the exact SDK in [global.json](global.json) in an isolated directory. Local development retains the compatible SDK roll-forward policy.

For a Node upgrade, first merge a reviewed `.github/actions/frontend-validation/next-node-version` file containing the single newer version into each protected PR base. Then update `.node-version`, the Sample Node engine and the root lockfile engine together. Remove the approval file with the upgrade once all target bases have it. PR checks select only the current or preapproved base version.

Commit `packages.lock.json` and `package-lock.json` whenever dependencies change. Supporting IDEs (e.g., Rider) update NuGet lock files automatically on restore.

To refresh NuGet lock files from the CLI:

```bash
dotnet restore DRN.slnx
```

CI restores in locked mode and rejects missing or stale lock files. It also rejects `npm-shrinkwrap.json` because npm would use it in place of the reviewed `package-lock.json`. Update `package-lock.json` from the directory containing the frontend project's `package.json`.

```bash
cd Sample.Hosted
npm install --package-lock-only --ignore-scripts --engine-strict --registry=https://registry.npmjs.org/
```

When adding or upgrading a package with npm, keep the same install safeguards and save the exact version. Replace `package-name@1.2.3` with the package and version you verified.

```bash
npm install --save-exact --ignore-scripts --engine-strict --registry=https://registry.npmjs.org/ package-name@1.2.3
```

### Dependency licenses

The [dependency policy](.github/dependency-policy.json) lists approved SPDX license identifiers. [GitHub Dependency Review](https://github.com/actions/dependency-review-action) checks new and updated dependencies on pull requests, pushes to develop and master, and release tags with a comparison baseline.

- All scopes use `allow-licenses`. Development and unknown scopes also accept `additional-development-and-unknown-licenses` (currently `MPL-2.0`). Runtime dependencies use only the base list. GitHub treats an omitted scope as runtime.
- Other known licenses fail review. Missing license data does not block the check. Review those dependencies manually.
- Pull requests fail if either policy is missing or invalid. The [review workflow](.github/workflows/dependency-validation.yml) checks vulnerabilities and the base policy for runtime dependencies first, then for development and unknown dependencies. It repeats license checks only for groups whose proposed allowlist differs.
- Stable releases compare against the previous published stable release. Previews also consider earlier previews of the same version. The release gate skips failed or cancelled runs and requires a successful publish job for the exact tag and commit. If earlier eligible tags exist but none can be verified, validation stops.
- The comparison does not recheck unchanged packages. Review existing dependencies when tightening the policy or bundling a development dependency into production code.

GitHub blocks newly introduced high and critical vulnerabilities across runtime, development and unknown scopes. The npm and NuGet audits also check unchanged dependencies, including on scheduled runs.

### Testing

```bash
dotnet run --project DRN.Test.Unit/DRN.Test.Unit.csproj
dotnet run --project DRN.Test.Analyzer/DRN.Test.Analyzer.csproj
dotnet run --project DRN.Test.Integration/DRN.Test.Integration.csproj
```

Tests use **Testcontainers** — Docker must be running for integration tests.

## Code Conventions

| Area | Convention |
|------|-----------|
| **DI** | Attribute-based: `[Scoped<T>]`, `[Singleton<T>]`, `[Transient<T>]` |
| **Entities** | Apply a domain attribute with a byte-backed enum to each eligible Source-Known entity |
| **DTOs** | Derive from `Dto`; live in `*.Contract` projects |
| **Testing** | DTT — unit and analyzer tests before integration; `[Fact]` for no-data tests, data attributes request context only when needed |
| **Git** | Tag the current `master` commit as `release/vX.Y.Z` for stable releases or the current `develop` commit as `release/vX.Y.Z-previewNNN` for previews. Use three preview digits and no leading zeros in X, Y or Z. |

### Testing Attribute Examples

```csharp
[Fact]
public void Trim_Should_Remove_Outer_Whitespace()
{
    "  Duran  ".Trim().Should().Be("Duran");
}

[Theory]
[DataInline(AppEnvironment.Development, true)]
public void Feature_Should_Follow_Environment(DrnTestContext context,
    AppEnvironment environment, bool expected)
{
    context.AddToConfiguration(new { Environment = environment.ToString() });
    (environment == AppEnvironment.Development).Should().Be(expected);
}

[Theory]
[DataInlineUnit(2, 3, 5)]
public void Add_Should_Return_Correct_Sum(int a, int b, int expected)
{
    (a + b).Should().Be(expected);
}

[Theory]
[DataInlineUnit("SafeSection", "Visible", "safe-value")]
public void Unit_Configuration_Should_Be_Available(
    DrnTestContextUnit context, string section, string key, string value)
{
    context.AddToConfiguration(section, key, value);
    var debugView = context.GetConfigurationDebugView();

    debugView.SettingsByProvider.Values.SelectMany(settings => settings)
        .Should().Contain($"{section}:{key}={value}");
}
```

## Architecture

DRN-Project follows **Domain-Driven Design (DDD)** with a layered architecture:

```
Domain → Infrastructure/Application → Hosted
```

See the per-package `README.md` files for detailed API documentation.

## License

By contributing, you agree that your contributions will be licensed under the same
license as the project (see [LICENSE](LICENSE)).

## Questions?

Open an issue or start a discussion on GitHub.
