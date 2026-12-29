using System.Text.Json;
using DRN.Framework.Hosting.DrnProgram;
using Microsoft.AspNetCore.Builder;
using Sample.Hosted;

namespace DRN.Test.Unit.Tests.Framework.Hosting.DrnProgram;

public class ApplicationDependencySummaryTests
{
    [Fact]
    public async Task Summary_Should_Use_The_Host_Manifest_Inside_The_Test_Process()
    {
        var hostName = typeof(SampleProgram).GetAssemblyName();
        var testName = GetType().GetAssemblyName();
        var options = new WebApplicationOptions { ApplicationName = hostName, ContentRootPath = AppContext.BaseDirectory };
        await using var app = WebApplication.CreateSlimBuilder(options).Build();

        var summary = app.GetApplicationDependencySummary();

        summary.IsAvailable.Should().BeTrue();
        summary.Libraries.Should().Contain(library => library.Name == hostName && library.Kind == "project");
        summary.Libraries.Should().Contain(library => library.Kind == "package");
        summary.Libraries.Should().NotContain(library => library.Name == testName);
        summary.Frameworks!.Libraries.Should().Contain(item => item.Name == "Microsoft.AspNetCore.App");
        var frontend = summary.Frontend!;
        frontend.Single(group => group.Kind == "npm").Libraries.Should().Contain(item => item.Name == "@popperjs/core");
        frontend.Single(group => group.Kind == "npm-dev").Libraries.Should().Contain(item => item.Name == "vite");
        frontend.Single(group => group.Kind == "npm-transitive").Libraries.Should().Contain(item => item.Name == "scheduler");
    }

    [Theory]
    [DataInlineUnit]
    public void Read_Should_Keep_Only_Library_Identities_In_Ordinal_Order(DrnTestContextUnit context)
    {
        var directory = context.GetTempPath();
        File.WriteAllText(Path.Combine(directory, "Host.deps.json"), """
            {
              "libraries": {
                "Zeta/2.0.0-preview.1": { "type": "package", "path": "local/cache", "sha512": "hash" },
                "Host/1.0.0": { "type": "project" },
                "Zeta/1.0.0": { "type": "package" },
                "Api/11.0.0.0": { "type": "referenceassembly" }
              }
            }
            """);

        var summary = ApplicationDependencySummary.Read("Host", directory);

        summary.IsAvailable.Should().BeTrue();
        summary.Libraries.Should().Equal(
            new ApplicationDependency("Api", "11.0.0.0", "referenceassembly"),
            new ApplicationDependency("Host", "1.0.0", "project"),
            new ApplicationDependency("Zeta", "1.0.0", "package"),
            new ApplicationDependency("Zeta", "2.0.0-preview.1", "package"));
        summary.Libraries[2].Kind.Should().BeSameAs(summary.Libraries[3].Kind);
        summary.LibraryGroups.Select(group => group.Kind).Should().Equal("package", "project", "referenceassembly");
        summary.LibraryGroups[0].Libraries.Should().Equal(summary.Libraries.Skip(2));
        summary.LibraryGroups[1].Libraries.Should().ContainSingle().Which.Name.Should().Be("Host");
        summary.Frontend.Should().BeNull();
        summary.Frameworks.Should().BeNull();
        ApplicationDependencySummary.Read("./Host", directory).IsAvailable.Should().BeFalse();
        ApplicationDependencySummary.Read(Path.Combine(directory, "Host"), directory).IsAvailable.Should().BeFalse();
    }

    [Theory]
    [DataInlineUnit("""{"framework":{"name":"Core","version":"1.2.3"}}""")]
    [DataInlineUnit("""{"frameworks":[{"name":"Core","version":"1.2.3"}]}""")]
    [DataInlineUnit("""{"includedFrameworks":[{"name":"Core","version":"1.2.3"}]}""")]
    public void Framework_Declarations_Should_Be_Available_Without_The_Library_Manifest(DrnTestContextUnit context, string options)
    {
        var directory = context.GetTempPath();
        File.WriteAllText(Path.Combine(directory, "Host.runtimeconfig.json"), """{"runtimeOptions":""" + options + "}");

        var summary = ApplicationDependencySummary.Read("Host", directory);

        summary.IsAvailable.Should().BeFalse();
        summary.LibraryGroups.Should().BeEmpty();
        summary.Frameworks!.Libraries.Should().Equal(new ApplicationDependency("Core", "1.2.3", "framework"));
    }

    [Theory]
    [DataInlineUnit]
    public void Frontend_Should_Use_Only_Matching_Content_Root_And_Preserve_Unique_Locked_Versions(DrnTestContextUnit context)
    {
        var directory = context.GetTempPath();
        var root = Directory.CreateDirectory(Path.Combine(directory, "client")).FullName;
        File.WriteAllText(Path.Combine(root, "package.json"), """
            {"name":"host","dependencies":{"@scope/ui":"1.0.0"},"devDependencies":{"build":"2.0.0"},"scripts":{"postinstall":"private-script"}}
            """);
        File.WriteAllText(Path.Combine(root, "package-lock.json"), """
            {
              "lockfileVersion":3,
              "packages":{
                "":{"name":"host","dependencies":{"@scope/ui":"1.0.0"},"devDependencies":{"build":"2.0.0"}},
                "node_modules/@scope/ui":{"version":"1.0.0","resolved":"https://private-registry","integrity":"private-hash"},
                "node_modules/build":{"version":"2.0.0","dev":true},
                "node_modules/build/node_modules/@scope/ui":{"version":"0.9.0","dev":true},
                "node_modules/x/node_modules/shared":{"version":"3.0.0-beta.1"},
                "node_modules/y/node_modules/shared":{"version":"3.0.0-beta.1"},
                "node_modules/shared":{"version":"2.0.0","optional":true}
              }
            }
            """);

        var summary = ApplicationDependencySummary.Read("Host", directory, root);

        var groups = summary.Frontend!;
        groups.Select(group => group.Kind).Should().Equal("npm", "npm-dev", "npm-transitive", "npm-dev-transitive");
        groups[0].Libraries.Should().Equal(new ApplicationDependency("@scope/ui", "1.0.0", "npm"));
        groups[1].Libraries.Should().ContainSingle().Which.Name.Should().Be("build");
        groups[2].Libraries.Select(item => item.Version).Should().Equal("2.0.0", "3.0.0-beta.1");
        groups[3].Libraries.Should().Equal(new ApplicationDependency("@scope/ui", "0.9.0", "npm-dev-transitive"));
        JsonSerializer.Serialize(groups).Should().NotContain("private-").And.NotContain("node_modules");
        ApplicationDependencySummary.Read("Other", directory, root).Frontend.Should().BeNull();
        ApplicationDependencySummary.Read("Host", directory).Frontend.Should().BeNull();
    }

    [Theory]
    [DataInlineUnit("""{"name":"host","optionalDependencies":{"ui":"2.0.0"}}""", "2.0.0", true)]
    [DataInlineUnit("""{"name":"host","dependencies":{"ui":"1.0.0"},"optionalDependencies":{"ui":"2.0.0"}}""", "2.0.0", true)]
    [DataInlineUnit("""{"name":"host","optionalDependencies":{"ui":"1.0.0"}}""", "2.0.0", false)]
    [DataInlineUnit("""{"name":"host","optionalDependencies":{"ui":"2.0.0"}}""", "1.0.0", false)]
    [DataInlineUnit("""{"name":"host","dependencies":{"ui":"1.0.0"}}""", "1.0.0", false)]
    public void Optional_Declaration_Should_Override_Regular_Pin_And_Match_The_Lockfile(
        DrnTestContextUnit context, string project, string resolved, bool valid)
    {
        var directory = context.GetTempPath();
        File.WriteAllText(Path.Combine(directory, "package.json"), """
            {"name":"host","dependencies":{"ui":"1.0.0"},"optionalDependencies":{"ui":"2.0.0"}}
            """);
        File.WriteAllText(Path.Combine(directory, "package-lock.json"), $$"""
            {
              "lockfileVersion":3,
              "packages":{
                "":{{project}},
                "node_modules/ui":{"version":"{{resolved}}","optional":true}
              }
            }
            """);

        var groups = ApplicationDependencySummary.Read("Host", directory).Frontend;

        if (valid)
            groups!.Should().ContainSingle().Which.Libraries.Should().Equal(new ApplicationDependency("ui", "2.0.0", "npm"));
        else
            groups.Should().BeNull();
    }

    [Theory]
    [DataInlineUnit("""{"shared":"2.0.0"}""", "2.0.0", false)]
    [DataInlineUnit("""{"shared":"1.0.0"}""", null, false)]
    [DataInlineUnit("""{"shared":{".":"1.0.0"}}""", null, false)]
    [DataInlineUnit("""{"shared":{".":"2.0.0"}}""", "2.0.0", false)]
    [DataInlineUnit("""{"shared":"$ui"}""", "2.0.0", false)]
    [DataInlineUnit("""{"ui":"1.0.0"}""", null, false)]
    [DataInlineUnit("""{"ui":{"shared":"2.0.0"}}""", "2.0.0", true)]
    [DataInlineUnit("""{"shared":"1.0.0","ui":{"shared":"2.0.0"}}""", "1.0.0, 2.0.0", true)]
    [DataInlineUnit("""{"shared":"1.0.0","ui":{"other":"2.0.0"}}""", null, false)]
    [DataInlineUnit("""{"shared":"^2.0.0"}""", "^2.0.0", false)]
    public void Optional_Packages_Should_Stay_Direct_And_Overrides_Should_Use_Locked_Versions(
        DrnTestContextUnit context, string overrides, string? target, bool conditional)
    {
        var directory = context.GetTempPath();
        File.WriteAllText(Path.Combine(directory, "package.json"), $$"""
            {"name":"host","optionalDependencies":{"ui":"2.0.0"},"overrides":{{overrides}} }
            """);
        File.WriteAllText(Path.Combine(directory, "package-lock.json"), """
            {
              "lockfileVersion":3,
              "packages":{
                "":{"name":"host","optionalDependencies":{"ui":"2.0.0"}},
                "node_modules/ui":{"version":"2.0.0","optional":true,"dependencies":{"shared":"^1.0.0"}},
                "node_modules/shared":{"version":"2.0.0"}
              }
            }
            """);

        var groups = ApplicationDependencySummary.Read("Host", directory).Frontend;

        if (target == null)
        {
            groups.Should().BeNull();
            return;
        }
        groups!.Select(group => group.Kind).Should().Equal("npm", "npm-transitive");
        groups![0].Libraries.Should().Equal(new ApplicationDependency("ui", "2.0.0", "npm"));
        var shared = groups[1].Libraries.Should().ContainSingle().Which;
        shared.Name.Should().Be("shared");
        shared.Version.Should().Be("2.0.0");
        shared.Override.Should().Be(new ApplicationDependencyOverride("^1.0.0", target, conditional));
    }

    [Theory]
    [DataInlineUnit]
    public void Override_Details_Should_Deduplicate_Requests_And_Exclude_Private_Specifications(DrnTestContextUnit context)
    {
        var directory = context.GetTempPath();
        File.WriteAllText(Path.Combine(directory, "package.json"), """
            {"name":"host","dependencies":{"ui":"2.0.0"},
             "overrides":{"ui":"$ui","@scope/shared@1":"2.0.0","other":"https://private-registry/token"}}
            """);
        File.WriteAllText(Path.Combine(directory, "package-lock.json"), """
            {
              "lockfileVersion":3,
              "packages":{
                "":{"name":"host","dependencies":{"ui":"2.0.0"}},
                "node_modules/ui":{"version":"2.0.0","dependencies":{"@scope/shared":"^1.0.0","other":"file:private-path"}},
                "node_modules/a":{"version":"1.0.0","peerDependencies":{"@scope/shared":">=1.0.0"}},
                "node_modules/b":{"version":"1.0.0","optionalDependencies":{"@scope/shared":"^1.0.0"}},
                "node_modules/@scope/shared":{"version":"2.0.0"},
                "node_modules/other":{"version":"3.0.0"}
              }
            }
            """);

        var groups = ApplicationDependencySummary.Read("Host", directory).Frontend!;
        var libraries = groups.SelectMany(group => group.Libraries).ToDictionary(item => item.Name);
        libraries["ui"].Override.Should().Be(new ApplicationDependencyOverride("2.0.0", "2.0.0", false));
        libraries["@scope/shared"].Override.Should().Be(new ApplicationDependencyOverride(">=1.0.0, ^1.0.0", "2.0.0", true));
        libraries["a"].Override.Should().BeNull();
        libraries["other"].Override.Should().Be(new ApplicationDependencyOverride(null, null, false));
        JsonSerializer.Serialize(groups).Should().NotContain("private-");
    }

    [Theory]
    [DataInlineUnit]
    public void Empty_Lockfile_Should_Be_Distinct_From_A_Missing_One(DrnTestContextUnit context)
    {
        var directory = context.GetTempPath();
        File.WriteAllText(Path.Combine(directory, "package.json"), """{"name":"host"}""");
        ApplicationDependencySummary.Read("Host", directory).Frontend.Should().BeNull();

        File.WriteAllText(Path.Combine(directory, "package-lock.json"), """
            {"lockfileVersion":2,"packages":{"":{"name":"host"}}}
            """);

        ApplicationDependencySummary.Read("Host", directory).Frontend.Should().NotBeNull().And.BeEmpty();
    }

    [Theory]
    [DataInlineUnit("{")]
    [DataInlineUnit("""{"lockfileVersion":1,"packages":{"":{"name":"host"}}}""")]
    [DataInlineUnit("""{"lockfileVersion":3,"packages":{"":{"name":"other"}}}""")]
    [DataInlineUnit("""{"lockfileVersion":3,"packages":{"":{"name":"host","dependencies":{"ui":"2.0.0"}},"node_modules/ui":{"version":"2.0.0"}}}""")]
    [DataInlineUnit("""{"lockfileVersion":3,"packages":{"":{"name":"host","dependencies":{"ui":"1.0.0"}}}}""")]
    [DataInlineUnit("""{"lockfileVersion":3,"packages":{"":{"name":"host","dependencies":{"ui":"1.0.0"}},"node_modules/ui":{"version":"2.0.0"}}}""")]
    [DataInlineUnit("""{"lockfileVersion":3,"packages":{"":{"name":"host","dependencies":{"ui":"1.0.0"}},"node_modules/ui":{"version":"1.0.0"},"node_modules/other":{"version":"file:private"}}}""")]
    public void Invalid_Or_Stale_Optional_Manifests_Should_Leave_Libraries_Intact(DrnTestContextUnit context, string json)
    {
        var directory = context.GetTempPath();
        File.WriteAllText(Path.Combine(directory, "Host.deps.json"), """{"libraries":{"Host/1":{"type":"project"}}}""");
        File.WriteAllText(Path.Combine(directory, "Host.runtimeconfig.json"), """{"runtimeOptions":{"frameworks":[{"name":"Core"}]}}""");
        File.WriteAllText(Path.Combine(directory, "package.json"), """{"name":"host","dependencies":{"ui":"1.0.0"}}""");
        File.WriteAllText(Path.Combine(directory, "package-lock.json"), json);

        var summary = ApplicationDependencySummary.Read("Host", directory);

        summary.LibraryGroups.Should().ContainSingle().Which.Kind.Should().Be("project");
        summary.Frontend.Should().BeNull();
        summary.Frameworks.Should().BeNull();
    }

    [Theory]
    [DataInlineUnit]
    public void Read_Should_Accept_The_Size_Limit_And_Reject_One_More_Byte(DrnTestContextUnit context)
    {
        var directory = context.GetTempPath();
        var path = Path.Combine(directory, "Host.deps.json");
        using (var stream = File.Create(path))
        {
            stream.Write("""{"libraries":{"Host/1":{"type":"project"}}}"""u8);
            Span<byte> padding = stackalloc byte[4096];
            padding.Fill((byte)' ');
            while (stream.Position < ApplicationDependencySummary.MaxManifestBytes)
            {
                var remaining = ApplicationDependencySummary.MaxManifestBytes - (int)stream.Position;
                stream.Write(padding[..Math.Min(remaining, padding.Length)]);
            }
        }
        ApplicationDependencySummary.Read("Host", directory).IsAvailable.Should().BeTrue();

        File.AppendAllText(path, " ");

        var oversized = ApplicationDependencySummary.Read("Host", directory);
        oversized.IsAvailable.Should().BeFalse();
        oversized.Libraries.Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit((string?)null)]
    [DataInlineUnit("{")]
    [DataInlineUnit("{}")]
    [DataInlineUnit("""{"libraries":[]}""")]
    [DataInlineUnit("""{"libraries":{}}""")]
    [DataInlineUnit("""{"libraries":{"Host/1":{"type":"project"},"Bad":{"type":"package"}}}""")]
    [DataInlineUnit("""{"libraries":{"Host/":{"type":"project"}}}""")]
    [DataInlineUnit("""{"libraries":{"Host/1/2":{"type":"project"}}}""")]
    [DataInlineUnit("""{"libraries":{"Host/1":{}}}""")]
    [DataInlineUnit("""{"libraries":{"Host/1":{"type":3}}}""")]
    [DataInlineUnit("""{"libraries":{"Host/1":{"type":"package","type":"project"}}}""")]
    public void Read_Should_Return_No_Partial_Inventory_For_Missing_Or_Invalid_Manifests(DrnTestContextUnit context, string? json)
    {
        var directory = context.GetTempPath();
        if (json != null) File.WriteAllText(Path.Combine(directory, "Host.deps.json"), json);

        var summary = ApplicationDependencySummary.Read("Host", directory);

        summary.IsAvailable.Should().BeFalse();
        summary.Libraries.Should().BeEmpty();
    }
}
