namespace Sdk.Examples.Tests;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sdk.Examples.Tests.Infrastructure;

/// <summary>
/// The SDK's implicit <c>ktsu.Sdk.Analyzers</c> reference must restore under every Central Package
/// Management setting a consumer can choose.
/// </summary>
[TestClass]
public sealed class CentralPackageManagementTests
{
    private const string ManualNullCheck = """
        namespace Library;

        public static class Guarded
        {
            public static object Check(object? value)
            {
                if (value is null)
                {
                    throw new System.ArgumentNullException(nameof(value));
                }

                return value;
            }
        }
        """;

    /// <summary>
    /// The analyzer was referenced with <c>VersionOverride</c>, which NuGet refuses with NU1013 when a
    /// repository sets <c>CentralPackageVersionOverrideEnabled=false</c> (ktsu-dev/Sdk#105). The
    /// build must restore, and the analyzer must still run: the manual null check is a KTSU0004.
    /// </summary>
    /// <param name="directoryPackagesProps">The Directory.Packages.props to build with. Sdk.props turns Central Package Management on, so only its options vary.</param>
    [TestMethod]
    [DataRow(
        """
        <Project>
          <PropertyGroup>
            <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
            <CentralPackageVersionOverrideEnabled>false</CentralPackageVersionOverrideEnabled>
          </PropertyGroup>
          <ItemGroup>
            <PackageVersion Include="Polyfill" Version="7.0.0" />
          </ItemGroup>
        </Project>
        """,
        DisplayName = "CPM with VersionOverride disabled")]
    [DataRow(
        """
        <Project>
          <PropertyGroup>
            <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
          </PropertyGroup>
          <ItemGroup>
            <PackageVersion Include="Polyfill" Version="7.0.0" />
          </ItemGroup>
        </Project>
        """,
        DisplayName = "CPM default")]
    public void AnalyzerReference_Restores_AndRuns(string directoryPackagesProps)
    {
        using ExampleWorkspace workspace = ExampleWorkspace.Create(RepoLayout.Demo("Library"));
        workspace.WriteFile("Directory.Packages.props", directoryPackagesProps);

        workspace.WriteFile("Library/Guarded.cs", ManualNullCheck);

        CliResult result = workspace.Build("Library/Library.csproj");

        StringAssert.DoesNotMatch(result.Output, new System.Text.RegularExpressions.Regex("NU1013|NU1008"), result.Output);
        CollectionAssert.Contains(
            result.KtsuDiagnostics().ToList(),
            "KTSU0004",
            $"The implicit ktsu.Sdk.Analyzers reference should restore and run.{Environment.NewLine}{result.Output}");
    }
}
