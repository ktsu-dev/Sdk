namespace Sdk.Examples.Tests;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sdk.Examples.Tests.Infrastructure;

/// <summary>
/// Guards the namespace/assembly-name/package-ID derivation in <c>Sdk.props</c> against
/// scaffolding folder segments (<c>src</c>, <c>source</c>, <c>tests</c>, <c>test</c>,
/// <c>examples</c>, <c>samples</c>, <c>benchmarks</c>, <c>benchmark</c>) leaking into the identity
/// of a project nested beneath one. See ktsu-dev/Sdk#37 and ktsu-dev/Sdk#104.
/// </summary>
[TestClass]
public sealed class ProjectNamespaceTests
{
    /// <summary>
    /// A project directly under a leading scaffolding folder loses that folder's name from its
    /// derived identity: before the fix this project resolved to <c>examples.Widget</c>.
    /// </summary>
    [TestMethod]
    public void Project_UnderLeadingScaffoldingFolder_DropsTheFolderFromItsNamespace()
    {
        using ExampleWorkspace workspace = ExampleWorkspace.Create(RepoLayout.Demo("Namespaces"));

        IReadOnlyDictionary<string, string> props = workspace.Evaluate(
            "examples/Widget/Widget.csproj", "AssemblyName", "PackageId");

        Assert.AreEqual("Widget", props["AssemblyName"], "AssemblyName");
        Assert.AreEqual("Widget", props["PackageId"], "PackageId");
    }

    /// <summary>
    /// A project under <c>benchmarks/</c>, where the org's conventions put benchmark projects, loses
    /// that folder's name the way one under <c>examples/</c> does: before the fix these projects
    /// resolved to <c>benchmarks.Bench</c> and <c>benchmark.SingleBench</c>. See ktsu-dev/Sdk#104.
    /// </summary>
    [TestMethod]
    [DataRow("benchmarks/Bench/Bench.csproj", "Bench")]
    [DataRow("benchmark/SingleBench/SingleBench.csproj", "SingleBench")]
    public void Project_UnderBenchmarksFolder_DropsTheFolderFromItsNamespace(string project, string expected)
    {
        using ExampleWorkspace workspace = ExampleWorkspace.Create(RepoLayout.Demo("Namespaces"));

        IReadOnlyDictionary<string, string> props = workspace.Evaluate(project, "AssemblyName", "PackageId");

        Assert.AreEqual(expected, props["AssemblyName"], "AssemblyName");
        Assert.AreEqual(expected, props["PackageId"], "PackageId");
    }

    /// <summary>
    /// A project file sitting directly in a scaffolding folder (a flat <c>src/Flat.csproj</c>
    /// layout) has the bare segment <c>src</c> as its whole relative path, with no trailing dot.
    /// It must be stripped all the same: before the fix this project resolved to <c>src.Flat</c>.
    /// See ktsu-dev/Sdk#61.
    /// </summary>
    [TestMethod]
    public void Project_DirectlyInScaffoldingFolder_DropsTheFolderFromItsNamespace()
    {
        using ExampleWorkspace workspace = ExampleWorkspace.Create(RepoLayout.Demo("Namespaces"));

        IReadOnlyDictionary<string, string> props = workspace.Evaluate(
            "src/Flat.csproj", "AssemblyName", "PackageId");

        Assert.AreEqual("Flat", props["AssemblyName"], "AssemblyName");
        Assert.AreEqual("Flat", props["PackageId"], "PackageId");
    }

    /// <summary>
    /// A folder that merely contains one of the scaffolding words as a substring (<c>Testing</c>
    /// contains <c>test</c>) must not be stripped: the match has to be a whole path segment.
    /// </summary>
    [TestMethod]
    public void Project_UnderFolderContainingScaffoldingWordAsSubstring_IsUnaffected()
    {
        using ExampleWorkspace workspace = ExampleWorkspace.Create(RepoLayout.Demo("Namespaces"));

        IReadOnlyDictionary<string, string> props = workspace.Evaluate(
            "Testing/Testing.csproj", "AssemblyName", "PackageId");

        Assert.AreEqual("Testing", props["AssemblyName"], "AssemblyName");
        Assert.AreEqual("Testing", props["PackageId"], "PackageId");
    }

    /// <summary>
    /// A folder and project whose names contain a space get the same identity as one without:
    /// the space is stripped from the path segment as it is from the project name, and
    /// Microsoft.NET.Sdk's underscored <c>RootNamespace</c> default (<c>My_Lib</c>) is not taken for
    /// a consumer override. Before the fix this resolved to <c>My Lib.MyLib</c> and <c>My_Lib</c>.
    /// See ktsu-dev/Sdk#73.
    /// </summary>
    [TestMethod]
    public void Project_WithSpaceInFolderAndProjectName_StripsTheSpaceOnce()
    {
        using ExampleWorkspace workspace = ExampleWorkspace.Create(RepoLayout.Demo("Namespaces"));

        IReadOnlyDictionary<string, string> props = workspace.Evaluate(
            "My Lib/My Lib.csproj", "ProjectNamespace", "RootNamespace", "AssemblyName", "PackageId");

        Assert.AreEqual("MyLib", props["ProjectNamespace"], "ProjectNamespace");
        Assert.AreEqual("MyLib", props["RootNamespace"], "RootNamespace");
        Assert.AreEqual("MyLib", props["AssemblyName"], "AssemblyName");
        Assert.AreEqual("MyLib", props["PackageId"], "PackageId");
    }

    /// <summary>
    /// With a space in the solution name, the name KTSU0002 asks the library to grant
    /// <c>InternalsVisibleTo</c> must be the test project's real assembly name. The test project's
    /// identity has its space stripped (ktsu-dev/Sdk#73), so <c>TestProjectNamespace</c> has to as
    /// well; before the fix it was <c>ktsu.My Lib.Test</c>, an assembly that never exists.
    /// See ktsu-dev/Sdk#102.
    /// </summary>
    [TestMethod]
    public void TestProjectNamespace_WithSpaceInSolutionName_MatchesTheTestAssemblyName()
    {
        using ExampleWorkspace workspace = ExampleWorkspace.Create(RepoLayout.Demo("Namespaces"));
        string solution = Path.Combine(workspace.Root, "Namespaces.sln");
        File.Move(solution, Path.Combine(workspace.Root, "My Lib.sln"));
        workspace.WriteFile("AUTHORS.md", "ktsu.dev\n");
        workspace.WriteFile(
            "My Lib.Test/My Lib.Test.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <Sdk Name="ktsu.Sdk" />
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <TargetFrameworks></TargetFrameworks>
              </PropertyGroup>
            </Project>
            """);

        IReadOnlyDictionary<string, string> library = workspace.Evaluate("My Lib/My Lib.csproj", "TestProjectNamespace", "AssemblyName");
        IReadOnlyDictionary<string, string> test = workspace.Evaluate("My Lib.Test/My Lib.Test.csproj", "AssemblyName", "IsTestProject");

        Assert.AreEqual("true", test["IsTestProject"], "the test project should be recognised as the solution's test project");
        Assert.AreEqual("ktsu.MyLib.Test", test["AssemblyName"], "test project AssemblyName");
        Assert.AreEqual(test["AssemblyName"], library["TestProjectNamespace"], "TestProjectNamespace");
    }
}
