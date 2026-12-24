namespace Sdk.Examples.Tests;

using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sdk.Examples.Tests.Infrastructure;

/// <summary>
/// Holds ktsu.Sdk.Tasks to the oldest MSBuild it has to load in (ktsu-dev/Sdk#125).
/// </summary>
/// <remarks>
/// The task assembly runs inside whichever MSBuild builds the consumer, Visual Studio 2022's
/// included, and compiles against <c>Microsoft.Build.Utilities.Core</c>. If that reference rises,
/// the compiler stops catching uses of APIs older hosts lack, and the first such use fails every
/// consumer build on those hosts at run time. Dependabot's <c>Microsoft.*</c> group raised it from
/// 17.3.2 to 18.13.1 in five unreviewed steps, so the version and the Dependabot ignore are both
/// pinned here.
/// </remarks>
[TestClass]
public sealed class MSBuildTaskFloorTests
{
    private const string Floor = "17.3.2";

    [TestMethod]
    public void TasksProject_CompilesAgainstTheMSBuildFloor()
    {
        XDocument project = XDocument.Load(Path.Combine(RepoLayout.Root, "Sdk.Tasks", "Sdk.Tasks.csproj"));

        List<string?> versions = [.. project.Descendants("PackageReference")
            .Where(reference => ((string?)reference.Attribute("Include"))?.StartsWith("Microsoft.Build", StringComparison.Ordinal) == true)
            .Select(reference => (string?)reference.Attribute("Version"))];

        Assert.AreNotEqual(0, versions.Count, "Sdk.Tasks no longer references Microsoft.Build.*; update this test.");
        foreach (string? version in versions)
        {
            Assert.AreEqual(Floor, version, "Sdk.Tasks must compile against the oldest MSBuild it loads in, not a newer one.");
        }
    }

    [TestMethod]
    [DataRow("Microsoft.Build.Utilities.Core")]
    [DataRow("Microsoft.Build.Framework")]
    public void Dependabot_DoesNotBumpTheMSBuildFloor(string package)
    {
        string config = File.ReadAllText(Path.Combine(RepoLayout.Root, ".github", "dependabot.yml"));

        StringAssert.Contains(
            config,
            $"- dependency-name: \"{package}\"",
            $"Dependabot must ignore {package}, or its Microsoft group raises the task's MSBuild floor again.");
    }
}
