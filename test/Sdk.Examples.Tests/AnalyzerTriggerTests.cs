namespace Sdk.Examples.Tests;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sdk.Examples.Tests.Infrastructure;

/// <summary>
/// Proves that each SDK analyzer fires for a project crafted to violate exactly its rule.
/// Because the diagnostics are Error severity, a triggering build is expected to fail and the
/// specific KTSU id is expected in the output.
/// </summary>
[TestClass]
public sealed class AnalyzerTriggerTests
{
    private const string SevenIncludeFlags = "compile;runtime;build;contentFiles;analyzers;native;buildTransitive";

    /// <param name="folder">The analyzer example directory under examples/analyzers.</param>
    /// <param name="project">The project to build, relative to the example directory.</param>
    /// <param name="diagnostic">The KTSU id expected to fire.</param>
    [TestMethod]
    [DataRow("KTSU0001-MissingStandardPackages", "MissingStandardPackages/MissingStandardPackages.csproj", "KTSU0001", DisplayName = "KTSU0001 Missing standard packages")]
    [DataRow("KTSU0003-PreferEnsureNotNull", "PreferEnsureNotNull/PreferEnsureNotNull.csproj", "KTSU0003", DisplayName = "KTSU0003 Prefer Ensure.NotNull")]
    [DataRow("KTSU0004-ManualNullCheck", "ManualNullCheck/ManualNullCheck.csproj", "KTSU0004", DisplayName = "KTSU0004 Manual null check")]
    [DataRow("KTSU0005-OrphanedPackageVersion", "OrphanedPackageVersion/OrphanedPackageVersion.csproj", "KTSU0005", DisplayName = "KTSU0005 Orphaned PackageVersion")]
    [DataRow("KTSU0006-TransitivePackageUsedDirectly", "TransitivePackageUsedDirectly/TransitivePackageUsedDirectly.csproj", "KTSU0006", DisplayName = "KTSU0006 Transitive package used directly")]
    [DataRow("KTSU0007-NonPrivatePolyfill", "NonPrivatePolyfill/NonPrivatePolyfill.csproj", "KTSU0007", DisplayName = "KTSU0007 Polyfill reference is not private")]
    [DataRow("KTSU0008-FrameworkOverridingPackage", "FrameworkOverridingPackage/FrameworkOverridingPackage.csproj", "KTSU0008", DisplayName = "KTSU0008 Package reference overrides the shared framework")]
    public void Analyzer_Triggers(string folder, string project, string diagnostic)
    {
        using ExampleWorkspace workspace = ExampleWorkspace.Create(RepoLayout.Analyzer(folder));

        CliResult result = workspace.Build(project);

        Assert.IsFalse(result.Succeeded, $"Expected {diagnostic} to fail the build.{Environment.NewLine}{result.Output}");
        CollectionAssert.Contains(
            result.KtsuDiagnostics().ToList(),
            diagnostic,
            $"Expected {diagnostic} in the build output.{Environment.NewLine}{result.Output}");
    }

    /// <summary>
    /// KTSU0005 must not fire for a PackageVersion that is referenced only by a sibling project.
    /// The orphan scan reconstructs the solution-wide reference set by globbing sibling .csproj
    /// files under the discovered solution directory. When the SDK computes that directory itself
    /// (as in a CI `dotnet build` of a bare project) the value has no trailing separator, which
    /// previously turned the glob into a malformed pattern that matched nothing — so every
    /// sibling-only reference was falsely reported as an orphan. Building Consumer, which does not
    /// reference Newtonsoft.Json, must succeed because sibling Producer does reference it.
    /// </summary>
    [TestMethod]
    public void Analyzer_KTSU0005_DoesNotTrigger_For_SiblingOnlyReference()
    {
        using ExampleWorkspace workspace = ExampleWorkspace.Create(RepoLayout.Analyzer("KTSU0005-OrphanedPackageVersion-CrossProject"));

        CliResult result = workspace.Build("Consumer/Consumer.csproj");

        CollectionAssert.DoesNotContain(
            result.KtsuDiagnostics().ToList(),
            "KTSU0005",
            $"KTSU0005 must not fire for Newtonsoft.Json, which the sibling Producer references.{Environment.NewLine}{result.Output}");
        Assert.IsTrue(result.Succeeded, $"Expected a clean build with no orphan diagnostic.{Environment.NewLine}{result.Output}");
    }

    /// <summary>
    /// KTSU0005 must read the Directory.Packages.props that NuGet actually imports, not one assumed
    /// to sit in the solution directory (ktsu-dev/Sdk#123).
    /// </summary>
    /// <remarks>
    /// The example puts the CPM file one level above the solution directory, which NuGet honours.
    /// The SDK used to look for it at <c>$(SolutionDir)/Directory.Packages.props</c>, found nothing,
    /// and turned KTSU0005 off without a word. The sibling scan must also widen to the file's own
    /// directory: Newtonsoft.Json is referenced only by a project outside the solution directory
    /// but under the CPM file, so it is in use and must not be reported.
    /// </remarks>
    [TestMethod]
    public void Analyzer_KTSU0005_Triggers_WhenDirectoryPackagesPropsIsAboveSolution()
    {
        using ExampleWorkspace workspace = ExampleWorkspace.Create(RepoLayout.Analyzer("KTSU0005-OrphanedPackageVersion-AboveSolution"));

        CliResult result = workspace.Build("src/Consumer/Consumer.csproj");

        Assert.IsFalse(result.Succeeded, $"Expected KTSU0005 to fail the build for Humanizer.Core.{Environment.NewLine}{result.Output}");
        List<string> orphanLines = [.. result.Output
            .Split('\n')
            .Where(line => line.Contains("KTSU0005", StringComparison.Ordinal))];
        Assert.IsTrue(
            orphanLines.Any(line => line.Contains("'Humanizer.Core'", StringComparison.Ordinal)),
            $"Expected KTSU0005 for the unused Humanizer.Core.{Environment.NewLine}{result.Output}");
        Assert.IsFalse(
            orphanLines.Any(line => line.Contains("'Newtonsoft.Json'", StringComparison.Ordinal)),
            $"KTSU0005 must not fire for Newtonsoft.Json, which tools/Producer references.{Environment.NewLine}{result.Output}");
    }

    /// <summary>
    /// KTSU0005 must split a sibling's multi-package <c>Include="A;B"</c>. The scan reads sibling
    /// projects with XmlPeek, which returns the attribute as one string, so both ids used to be
    /// reported as orphans and Consumer's build failed (ktsu-dev/Sdk#76).
    /// </summary>
    [TestMethod]
    public void Analyzer_KTSU0005_DoesNotTrigger_For_SiblingMultiPackageInclude()
    {
        using ExampleWorkspace workspace = ExampleWorkspace.Create(RepoLayout.Analyzer("KTSU0005-OrphanedPackageVersion-CrossProject"));
        workspace.WriteFile("Directory.Packages.props", CrossProjectPackageVersions("""<PackageVersion Include="Humanizer.Core" Version="2.14.1" />"""));
        workspace.WriteFile("Producer/Producer.csproj", CrossProjectProducer("""<PackageReference Include="Newtonsoft.Json;Humanizer.Core" />"""));

        CliResult result = workspace.Build("Consumer/Consumer.csproj");

        CollectionAssert.DoesNotContain(
            result.KtsuDiagnostics().ToList(),
            "KTSU0005",
            $"KTSU0005 must not fire for Newtonsoft.Json or Humanizer.Core, which Producer references in one Include.{Environment.NewLine}{result.Output}");
        Assert.IsTrue(result.Succeeded, $"Expected a clean build with no orphan diagnostic.{Environment.NewLine}{result.Output}");
    }

    /// <summary>
    /// KTSU0005 must not guess at a sibling's property-valued <c>Include="$(JsonPackage)"</c>, which
    /// it cannot expand. Reporting the package it names as an orphan fails the build of every other
    /// project in the solution (ktsu-dev/Sdk#76).
    /// </summary>
    [TestMethod]
    public void Analyzer_KTSU0005_DoesNotTrigger_For_SiblingPropertyValuedInclude()
    {
        using ExampleWorkspace workspace = ExampleWorkspace.Create(RepoLayout.Analyzer("KTSU0005-OrphanedPackageVersion-CrossProject"));
        workspace.WriteFile(
            "Producer/Producer.csproj",
            CrossProjectProducer("""<PackageReference Include="$(JsonPackage)" />""", """<JsonPackage>Newtonsoft.Json</JsonPackage>"""));

        CliResult result = workspace.Build("Consumer/Consumer.csproj");

        CollectionAssert.DoesNotContain(
            result.KtsuDiagnostics().ToList(),
            "KTSU0005",
            $"KTSU0005 must not fire for Newtonsoft.Json, which Producer references through a property.{Environment.NewLine}{result.Output}");
        Assert.IsTrue(result.Succeeded, $"Expected a clean build with no orphan diagnostic.{Environment.NewLine}{result.Output}");
    }

    private static string CrossProjectPackageVersions(string extraVersion) =>
        $"""
        <Project>
          <PropertyGroup>
            <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
          </PropertyGroup>
          <ItemGroup>
            <PackageVersion Include="Polyfill" Version="7.0.0" />
            <PackageVersion Include="Newtonsoft.Json" Version="13.0.3" />
            {extraVersion}
          </ItemGroup>
        </Project>
        """;

    private static string CrossProjectProducer(string packageReference, string property = "") =>
        $"""
        <Project Sdk="Microsoft.NET.Sdk">
          <Sdk Name="ktsu.Sdk" />
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
            <TargetFrameworks></TargetFrameworks>
            {property}
          </PropertyGroup>
          <ItemGroup>
            <PackageReference Include="Polyfill" PrivateAssets="all" />
            {packageReference}
          </ItemGroup>
        </Project>
        """;

    /// <summary>
    /// KTSU0005 must not fire for SDK-governed packages that carry a PackageVersion but no
    /// PackageReference: the KTSU0001 standard packages (e.g. System.Memory) and the
    /// Microsoft.Testing.Extensions.* runner family that MSTest.Sdk injects into test projects
    /// (which this scan skips). These are covered by the ignore list in Sdk.targets.
    /// </summary>
    [TestMethod]
    public void Analyzer_KTSU0005_DoesNotTrigger_For_AllowlistedPackages()
    {
        using ExampleWorkspace workspace = ExampleWorkspace.Create(RepoLayout.Analyzer("KTSU0005-OrphanedPackageVersion-Allowlisted"));

        CliResult result = workspace.Build("Allowlisted/Allowlisted.csproj");

        CollectionAssert.DoesNotContain(
            result.KtsuDiagnostics().ToList(),
            "KTSU0005",
            $"KTSU0005 must not fire for ignore-listed packages (System.Memory, Microsoft.Testing.Extensions.*).{Environment.NewLine}{result.Output}");
        Assert.IsTrue(result.Succeeded, $"Expected a clean build with no orphan diagnostic.{Environment.NewLine}{result.Output}");
    }

    /// <summary>
    /// KTSU0004 must not fire for a <c>== null</c> guard that binds to a user-defined operator ==.
    /// </summary>
    /// <remarks>
    /// Such a type, like UnityEngine.Object once destroyed, can compare equal to null while the
    /// reference is not null. Ensure.NotNull tests <c>is null</c>, so the code fix silently stopped
    /// rejecting those values (ktsu-dev/Sdk#113). The example guards a handle that compares equal to
    /// null once released, with the null literal on either side.
    /// </remarks>
    [TestMethod]
    public void Analyzer_KTSU0004_DoesNotTrigger_ForUserDefinedEquality()
    {
        using ExampleWorkspace workspace = ExampleWorkspace.Create(
            RepoLayout.Analyzer("KTSU0004-ManualNullCheck-UserDefinedEquality"));

        CliResult result = workspace.Build("UserDefinedEquality/UserDefinedEquality.csproj");

        CollectionAssert.DoesNotContain(
            result.KtsuDiagnostics().ToList(),
            "KTSU0004",
            $"KTSU0004 must not fire for a guard that binds to a user-defined operator ==.{Environment.NewLine}{result.Output}");
        Assert.IsTrue(result.Succeeded, $"Expected a clean build.{Environment.NewLine}{result.Output}");
    }

    /// <summary>
    /// KTSU0001 must still fire for a standard package that is missing while Polyfill is present.
    /// </summary>
    /// <remarks>
    /// This is the generated-code drop that KTSU0002 and KTSU0007 were each fixed for in turn.
    /// KTSU0001 anchored its diagnostic at the compilation's first syntax tree, which - once
    /// Polyfill is referenced and source-embeds its shims - is a file marked as generated code, and
    /// a diagnostic located in generated code is discarded under GeneratedCodeAnalysisFlags.None.
    /// So the netstandard2.0 System.Memory / System.Threading.Tasks.Extensions requirements were
    /// silently unenforced on exactly the frameworks that need them. The sibling
    /// <c>KTSU0001-MissingStandardPackages</c> example could not catch it: dropping Polyfill also
    /// drops the generated-code tree, leaving user code first.
    /// </remarks>
    [TestMethod]
    public void Analyzer_KTSU0001_Triggers_ForMissingPackage_WhenPolyfillIsPresent()
    {
        using ExampleWorkspace workspace = ExampleWorkspace.Create(
            RepoLayout.Analyzer("KTSU0001-MissingStandardPackages-WithPolyfill"));

        CliResult result = workspace.Build("MissingSystemMemory/MissingSystemMemory.csproj");

        CollectionAssert.Contains(
            result.KtsuDiagnostics().ToList(),
            "KTSU0001",
            $"Expected KTSU0001 for the missing netstandard2.0 standard packages.{Environment.NewLine}{result.Output}");
        Assert.IsFalse(result.Succeeded, $"Expected KTSU0001 to fail the build.{Environment.NewLine}{result.Output}");
    }

    /// <summary>
    /// KTSU0001 and KTSU0002 must still fire when the project's first source file is generated code.
    /// </summary>
    /// <remarks>
    /// Both diagnostics were anchored to the first syntax tree under the project directory. MSBuild
    /// lists subfolder files before root files, so in a project with a resx designer at
    /// <c>Properties/Resources.Designer.cs</c> that tree is generated code, and a diagnostic located
    /// there is dropped under GeneratedCodeAnalysisFlags.None (ktsu-dev/Sdk#111). Each example is its
    /// sibling example plus an <c>auto-generated</c> designer file.
    /// </remarks>
    /// <param name="folder">The analyzer example directory under examples/analyzers.</param>
    /// <param name="project">The project to build, relative to the example directory.</param>
    /// <param name="diagnostic">The KTSU id expected to fire.</param>
    [TestMethod]
    [DataRow("KTSU0001-MissingStandardPackages-GeneratedFirst", "MissingSystemMemory/MissingSystemMemory.csproj", "KTSU0001", DisplayName = "KTSU0001 with a generated file first")]
    [DataRow("KTSU0002-MissingInternalsVisibleTo-GeneratedFirst", "Service/Service.csproj", "KTSU0002", DisplayName = "KTSU0002 with a generated file first")]
    public void Analyzer_Triggers_WhenGeneratedFileIsFirst(string folder, string project, string diagnostic)
    {
        using ExampleWorkspace workspace = ExampleWorkspace.Create(RepoLayout.Analyzer(folder));

        CliResult result = workspace.Build(project);

        CollectionAssert.Contains(
            result.KtsuDiagnostics().ToList(),
            diagnostic,
            $"Expected {diagnostic} in the build output.{Environment.NewLine}{result.Output}");
        Assert.IsFalse(result.Succeeded, $"Expected {diagnostic} to fail the build.{Environment.NewLine}{result.Output}");
    }

    /// <summary>
    /// A <c>PrivateAssets</c> value naming NuGet's seven include flags is the same as <c>all</c> to
    /// NuGet, so KTSU0007 must accept it for a build-time package and KTSU0008 must still report a
    /// framework-overriding package marked that way (ktsu-dev/Sdk#84).
    /// </summary>
    /// <param name="folder">The analyzer example directory under examples/analyzers.</param>
    /// <param name="project">The project to build, relative to the example directory.</param>
    /// <param name="original">The reference in the example project to rewrite.</param>
    /// <param name="replacement">The reference spelled with the seven include flags.</param>
    /// <param name="diagnostic">The KTSU id under test.</param>
    /// <param name="expected">Whether <paramref name="diagnostic"/> is expected to fire.</param>
    [TestMethod]
    [DataRow(
        "KTSU0007-NonPrivatePolyfill", "NonPrivatePolyfill/NonPrivatePolyfill.csproj",
        "<PackageReference Include=\"Polyfill\" />",
        "<PackageReference Include=\"Polyfill\" PrivateAssets=\"" + SevenIncludeFlags + "\" />",
        "KTSU0007", false,
        DisplayName = "KTSU0007 accepts the seven include flags")]
    [DataRow(
        "KTSU0008-FrameworkOverridingPackage", "FrameworkOverridingPackage/FrameworkOverridingPackage.csproj",
        "<PackageReference Include=\"System.Text.Json\" PrivateAssets=\"all\"",
        "<PackageReference Include=\"System.Text.Json\" PrivateAssets=\"" + SevenIncludeFlags + "\"",
        "KTSU0008", true,
        DisplayName = "KTSU0008 reports a package private through the seven include flags")]
    public void Analyzer_TreatsTheSevenIncludeFlagsAsAll(
        string folder, string project, string original, string replacement, string diagnostic, bool expected)
    {
        using ExampleWorkspace workspace = ExampleWorkspace.Create(RepoLayout.Analyzer(folder));

        string projectPath = Path.Join(workspace.Root, project);
        string text = File.ReadAllText(projectPath);
        StringAssert.Contains(text, original, "The example no longer has the expected reference.");
        File.WriteAllText(projectPath, text.Replace(original, replacement, StringComparison.Ordinal));

        CliResult result = workspace.Build(project);
        List<string> diagnostics = [.. result.KtsuDiagnostics()];

        if (expected)
        {
            CollectionAssert.Contains(diagnostics, diagnostic, $"Expected {diagnostic}.{Environment.NewLine}{result.Output}");
        }
        else
        {
            CollectionAssert.DoesNotContain(diagnostics, diagnostic, $"{diagnostic} fired.{Environment.NewLine}{result.Output}");
            Assert.IsTrue(result.Succeeded, $"Expected a clean build.{Environment.NewLine}{result.Output}");
        }
    }

    /// <summary>
    /// KTSU0008 must not fire once the reference is pinned to the version the framework ships.
    /// </summary>
    /// <remarks>
    /// This is the shape the code fix produces, and it is the half of the rule that decides whether
    /// it is usable: a framework-supplied package is referenced by almost every project in the
    /// organization, so a rule that fired on the pinned shape as well as the overriding one would
    /// fail every build it touched. At the floor version NuGet prunes the reference, it contributes
    /// no compile assembly, and there is nothing to report.
    /// </remarks>
    [TestMethod]
    public void Analyzer_KTSU0008_DoesNotTrigger_WhenPinnedToFrameworkVersion()
    {
        using ExampleWorkspace workspace = ExampleWorkspace.Create(
            RepoLayout.Analyzer("KTSU0008-FrameworkOverridingPackage-Pinned"));

        CliResult result = workspace.Build("FrameworkPinned/FrameworkPinned.csproj");

        CollectionAssert.DoesNotContain(
            result.KtsuDiagnostics().ToList(),
            "KTSU0008",
            $"KTSU0008 must not fire for a reference pinned to the framework's own version.{Environment.NewLine}{result.Output}");
        Assert.IsTrue(result.Succeeded, $"Expected a clean build.{Environment.NewLine}{result.Output}");
    }

    /// <summary>
    /// KTSU0002 (missing InternalsVisibleTo) must fire as the sole diagnostic in an otherwise-clean
    /// compilation. It previously appeared to be masked (ktsu-dev/Sdk#12 / #8 / #11): the diagnostic
    /// was reported at the compilation's first syntax tree, which for any project referencing the
    /// source-embedding Polyfill package is a Polyfill file marked as generated code, and diagnostics
    /// in generated code are dropped under GeneratedCodeAnalysisFlags.None. The analyzer now anchors
    /// the diagnostic to a project-owned source file, so a negative result here is a real failure.
    /// </summary>
    [TestMethod]
    public void Analyzer_KTSU0002_Triggers()
    {
        using ExampleWorkspace workspace = ExampleWorkspace.Create(RepoLayout.Analyzer("KTSU0002-MissingInternalsVisibleTo"));

        CliResult result = workspace.Build("Service/Service.csproj");

        CollectionAssert.Contains(
            result.KtsuDiagnostics().ToList(),
            "KTSU0002",
            $"Expected KTSU0002 in the build output.{Environment.NewLine}{result.Output}");
        Assert.IsFalse(result.Succeeded, $"Expected KTSU0002 to fail the build.{Environment.NewLine}{result.Output}");
    }
}
