namespace Sdk.Examples.Tests;

using ktsu.Sdk.Analyzers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

/// <summary>
/// Pins which <c>PrivateAssets</c> values count as fully private, the helper KTSU0007 and KTSU0008
/// share. A value is fully private when NuGet leaves the dependency out of the produced package:
/// <c>all</c>, or every one of NuGet's seven include flags. <c>buildMultitargeting</c> is a package
/// folder covered by <c>build</c>, not an include flag, so requiring it made the seven-flag spelling
/// a KTSU0007 error and hid it from KTSU0008 (ktsu-dev/Sdk#84).
/// </summary>
[TestClass]
public sealed class PrivateAssetsTests
{
    /// <param name="value">The PrivateAssets metadata value.</param>
    [TestMethod]
    [DataRow("all", DisplayName = "all")]
    [DataRow("ALL", DisplayName = "all, upper case")]
    [DataRow("compile;runtime;build;contentFiles;analyzers;native;buildTransitive", DisplayName = "the seven include flags")]
    [DataRow("buildTransitive;native;analyzers;contentFiles;build;runtime;compile", DisplayName = "the seven include flags, reversed")]
    [DataRow(" COMPILE ; Runtime;BUILD;contentfiles;Analyzers;NATIVE;buildtransitive ", DisplayName = "the seven include flags, mixed case and spacing")]
    [DataRow("compile;runtime;build;buildMultitargeting;buildTransitive;contentFiles;analyzers;native", DisplayName = "the seven include flags plus buildMultitargeting")]
    [DataRow("compile,runtime,build,contentFiles,analyzers,native,buildTransitive", DisplayName = "the seven include flags, comma-separated as the analyzer config carries them")]
    public void IsFullyPrivate_True(string value) =>
        Assert.IsTrue(PrivateAssets.IsFullyPrivate(value), value);

    /// <param name="value">The PrivateAssets metadata value.</param>
    [TestMethod]
    [DataRow("", DisplayName = "empty")]
    [DataRow("none", DisplayName = "none")]
    [DataRow("runtime;build;contentFiles;analyzers;native;buildTransitive", DisplayName = "compile missing")]
    [DataRow("compile;build;contentFiles;analyzers;native;buildTransitive", DisplayName = "runtime missing")]
    [DataRow("compile;runtime;contentFiles;analyzers;native;buildTransitive", DisplayName = "build missing")]
    [DataRow("compile;runtime;build;analyzers;native;buildTransitive", DisplayName = "contentFiles missing")]
    [DataRow("compile;runtime;build;contentFiles;native;buildTransitive", DisplayName = "analyzers missing")]
    [DataRow("compile;runtime;build;contentFiles;analyzers;buildTransitive", DisplayName = "native missing")]
    [DataRow("compile;runtime;build;contentFiles;analyzers;native", DisplayName = "buildTransitive missing")]
    [DataRow("compile;runtime;build;buildMultitargeting;contentFiles;analyzers;native", DisplayName = "buildMultitargeting in place of buildTransitive")]
    public void IsFullyPrivate_False(string value) =>
        Assert.IsFalse(PrivateAssets.IsFullyPrivate(value), value);
}
