namespace Sdk.Examples.Tests;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sdk.Examples.Tests.Infrastructure;

/// <summary>
/// Asserts the SDK guard errors that turn an easy project mistake into an actionable message
/// rather than a confusing failure somewhere downstream. Each test copies a demo, rewrites its
/// project into the mistake the guard catches, builds it, and asserts the build fails with the
/// guard's code. KTSU1003 lives with the other Unity assertions in
/// <see cref="EngineSdkResolutionTests.UnitySdk_RejectsAFrameworkUnityCannotLoad"/>.
/// </summary>
[TestClass]
public sealed class SdkGuardErrorTests
{
    private const string ToolProject = "Demo.Tool/Demo.Tool.csproj";
    private const string WebProject = "Web/Web.csproj";

    /// <summary>
    /// KTSU1001: a dotnet tool package cannot multi-target, and without the guard a consumer's
    /// re-declared <c>TargetFrameworks</c> wins over Sdk.props and packs a package with no usable
    /// tools/ payload.
    /// </summary>
    [TestMethod]
    public void ToolSdk_RejectsMultipleTargetFrameworks()
    {
        using ExampleWorkspace workspace = ExampleWorkspace.Create(RepoLayout.Demo("Tool"));
        RedeclareTargetFrameworks(workspace, ToolProject, """<Sdk Name="ktsu.Sdk.Tool" />""");

        CliResult result = workspace.Build(ToolProject);

        AssertFailedWith(result, "KTSU1001");
    }

    /// <summary>
    /// KTSU1004: ASP.NET Core publishes no netstandard surface, so a multi-targeted web project
    /// would otherwise fail with CS0234 inside generated global usings.
    /// </summary>
    [TestMethod]
    public void WebSdk_RejectsMultipleTargetFrameworks()
    {
        using ExampleWorkspace workspace = ExampleWorkspace.Create(RepoLayout.Demo("Web"));
        RedeclareTargetFrameworks(workspace, WebProject, """<Sdk Name="ktsu.Sdk.Web" />""");

        CliResult result = workspace.Build(WebProject);

        AssertFailedWith(result, "KTSU1004");
    }

    /// <summary>
    /// KTSU1005: neither Microsoft.NET.Sdk.Web as the outer SDK nor an explicit
    /// <c>Microsoft.AspNetCore.App</c> framework reference. The guard is hooked before
    /// <c>CoreCompile</c> because a <c>BeforeTargets="Build"</c> hook runs after the compile it
    /// is meant to pre-empt. Asserting that no compiler error appears is what holds the hook in
    /// place: moved to <c>Build</c>, the compiler fails first and KTSU1005 never shows.
    /// </summary>
    [TestMethod]
    public void WebSdk_RejectsMissingAspNetCoreFrameworkReference_BeforeCompiling()
    {
        using ExampleWorkspace workspace = ExampleWorkspace.Create(RepoLayout.Demo("Web"));

        string projectPath = Path.Combine(workspace.Root, "Web", "Web.csproj");
        string original = File.ReadAllText(projectPath);
        string plain = original.Replace("""<Project Sdk="Microsoft.NET.Sdk.Web">""", """<Project Sdk="Microsoft.NET.Sdk">""", StringComparison.Ordinal);
        Assert.AreNotEqual(original, plain, "The Web demo no longer uses Microsoft.NET.Sdk.Web as its outer SDK; update this test.");
        Assert.IsFalse(plain.Contains("FrameworkReference", StringComparison.Ordinal), "The Web demo now declares a FrameworkReference; update this test.");
        File.WriteAllText(projectPath, plain);

        CliResult result = workspace.Build(WebProject);

        AssertFailedWith(result, "KTSU1005");
        Assert.IsFalse(
            result.Output.Contains("CS0234", StringComparison.Ordinal),
            $"KTSU1005 should fire before the compiler reports CS0234.{Environment.NewLine}{result.Output}");
        Assert.IsFalse(
            result.Output.Contains("error CS", StringComparison.Ordinal),
            $"KTSU1005 should fire before CoreCompile, so no compiler error should be reported.{Environment.NewLine}{result.Output}");
    }

    /// <summary>
    /// Re-declares <c>TargetFrameworks</c> in the project body, after the SDK element, which is
    /// the consumer mistake the multi-target guards catch: a project PropertyGroup is evaluated
    /// after Sdk.props and so wins over the single framework the SDK sets there.
    /// </summary>
    private static void RedeclareTargetFrameworks(ExampleWorkspace workspace, string projectRelativePath, string sdkElement)
    {
        string projectPath = Path.Combine(workspace.Root, projectRelativePath);
        string original = File.ReadAllText(projectPath);
        string redeclared = original.Replace(
            sdkElement,
            $"""{sdkElement}<PropertyGroup><TargetFrameworks>{TargetFrameworks.Latest};net9.0</TargetFrameworks></PropertyGroup>""",
            StringComparison.Ordinal);
        Assert.AreNotEqual(original, redeclared, $"'{projectRelativePath}' no longer contains {sdkElement}; update this test.");
        File.WriteAllText(projectPath, redeclared);
    }

    private static void AssertFailedWith(CliResult result, string code)
    {
        Assert.IsFalse(result.Succeeded, $"Expected the build to fail with {code}.{Environment.NewLine}{result.Output}");
        StringAssert.Contains(result.Output, code, $"Expected {code}.{Environment.NewLine}{result.Output}");
    }
}
