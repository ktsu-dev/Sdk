namespace Sdk.Examples.Tests;

using ktsu.Sdk.Analyzers;
using Microsoft.CodeAnalysis.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

/// <summary>
/// Where the KTSU0006 fix puts the new <c>PackageReference</c> or <c>PackageVersion</c> (ktsu-dev/Sdk#66).
/// </summary>
/// <remarks>
/// It used to insert before the first occurrence of the element's text, so a TFM-conditional group
/// or a commented-out element that came first received it. The diagnostic then kept firing on the
/// other target frameworks, and each reapplication added another duplicate to the same group.
/// </remarks>
[TestClass]
public sealed class TransitivePackageCodeFixTests
{
    private const string Reference = "<PackageReference Include=\"Foo\" />";
    private const string Version = "<PackageVersion Include=\"Foo\" Version=\"1.2.3\" />";

    [TestMethod]
    public void InsertsIntoTheUnconditionalGroup_WhenAConditionalGroupComesFirst()
    {
        string project =
            "<Project Sdk=\"ktsu.Sdk\">\n"
            + "  <ItemGroup Condition=\"'$(TargetFramework)' == 'netstandard2.0'\">\n"
            + "    <PackageReference Include=\"System.Threading.Tasks.Extensions\" />\n"
            + "  </ItemGroup>\n"
            + "  <ItemGroup>\n"
            + "    <PackageReference Include=\"Polyfill\" PrivateAssets=\"all\" />\n"
            + "  </ItemGroup>\n"
            + "</Project>\n";

        string expected = project.Replace(
            "    <PackageReference Include=\"Polyfill\"",
            "    " + Reference + "\n    <PackageReference Include=\"Polyfill\"",
            StringComparison.Ordinal);

        Assert.AreEqual(expected, Insert(project, Reference));
    }

    [TestMethod]
    public void InsertsBeforeTheLiveElement_NotACommentedOutOne()
    {
        string project =
            "<Project Sdk=\"ktsu.Sdk\">\n"
            + "  <ItemGroup>\n"
            + "  <!-- <PackageReference Include=\"Old\" /> -->\n"
            + "    <PackageReference Include=\"Polyfill\" PrivateAssets=\"all\" />\n"
            + "  </ItemGroup>\n"
            + "</Project>\n";

        string expected = project.Replace(
            "    <PackageReference Include=\"Polyfill\"",
            "    " + Reference + "\n    <PackageReference Include=\"Polyfill\"",
            StringComparison.Ordinal);

        Assert.AreEqual(expected, Insert(project, Reference));
    }

    [TestMethod]
    public void InsertsIntoTheUnconditionalGroup_OfDirectoryPackagesProps()
    {
        string props =
            "<Project>\r\n"
            + "  <ItemGroup Condition=\"'$(TargetFramework)' == 'net8.0'\">\r\n"
            + "    <PackageVersion Include=\"System.Text.Json\" Version=\"8.0.5\" />\r\n"
            + "  </ItemGroup>\r\n"
            + "  <ItemGroup>\r\n"
            + "    <PackageVersion Include=\"Polyfill\" Version=\"9.0.0\" />\r\n"
            + "  </ItemGroup>\r\n"
            + "</Project>\r\n";

        string expected = props.Replace(
            "    <PackageVersion Include=\"Polyfill\"",
            "    " + Version + "\r\n    <PackageVersion Include=\"Polyfill\"",
            StringComparison.Ordinal);

        Assert.AreEqual(expected, Insert(props, Version));
    }

    [TestMethod]
    public void SkipsAnElementWithItsOwnCondition()
    {
        string project =
            "<Project Sdk=\"ktsu.Sdk\">\n"
            + "  <ItemGroup>\n"
            + "    <PackageReference Include=\"Bar\" Condition=\"'$(TargetFramework)' == 'net8.0'\" />\n"
            + "    <PackageReference Include=\"Polyfill\" PrivateAssets=\"all\" />\n"
            + "  </ItemGroup>\n"
            + "</Project>\n";

        string expected = project.Replace(
            "    <PackageReference Include=\"Polyfill\"",
            "    " + Reference + "\n    <PackageReference Include=\"Polyfill\"",
            StringComparison.Ordinal);

        Assert.AreEqual(expected, Insert(project, Reference));
    }

    [TestMethod]
    public void AddsANewGroup_WhenOnlyConditionalGroupsHaveTheElement()
    {
        string project =
            "<Project Sdk=\"ktsu.Sdk\">\n"
            + "  <ItemGroup Condition=\"'$(TargetFramework)' == 'netstandard2.0'\">\n"
            + "    <PackageReference Include=\"System.Threading.Tasks.Extensions\" />\n"
            + "  </ItemGroup>\n"
            + "</Project>\n";

        string expected = project.Replace(
            "</Project>",
            "  <ItemGroup>\n    " + Reference + "\n  </ItemGroup>\n</Project>",
            StringComparison.Ordinal);

        Assert.AreEqual(expected, Insert(project, Reference));
    }

    private static string Insert(string text, string element) =>
        TransitivePackageUsedDirectlyCodeFixProvider.InsertElement(SourceText.From(text), element).ToString();
}
