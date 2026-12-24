namespace Sdk.Examples.Tests;

using System.Collections.Immutable;
using ktsu.Sdk.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sdk.Examples.Tests.Infrastructure;

/// <summary>
/// Applies the analyzers' code fixes in-process and checks that the fixed code compiles.
/// </summary>
[TestClass]
public sealed class CodeFixTests
{
    private const string Usings = "using Polyfills;\n";

    /// <summary>
    /// KTSU0003's fix copied ThrowIfNull's argument list verbatim, so a <c>paramName:</c> label
    /// survived into <c>Ensure.NotNull</c>, whose parameter is <c>name</c>: CS1739 (ktsu-dev/Sdk#112).
    /// </summary>
    [TestMethod]
    [DataRow(
        "System.ArgumentNullException.ThrowIfNull(value, paramName: nameof(value));",
        "Ensure.NotNull(value, nameof(value));",
        DisplayName = "paramName label")]
    [DataRow(
        "System.ArgumentNullException.ThrowIfNull(argument: value, paramName: nameof(value));",
        "Ensure.NotNull(value, nameof(value));",
        DisplayName = "both labels")]
    [DataRow(
        "System.ArgumentNullException.ThrowIfNull(paramName: nameof(value), argument: value);",
        "Ensure.NotNull(value, nameof(value));",
        DisplayName = "labels out of order")]
    [DataRow(
        "System.ArgumentNullException.ThrowIfNull(value, nameof(value));",
        "Ensure.NotNull(value, nameof(value));",
        DisplayName = "positional")]
    [DataRow(
        "System.ArgumentNullException.ThrowIfNull(value);",
        "Ensure.NotNull(value);",
        DisplayName = "argument only")]
    public async Task KTSU0003_Fix_Compiles(string call, string expected)
    {
        string source = Usings + "public static class C { public static void M(string value) { " + call + " } }\n";

        (string fixedSource, ImmutableArray<Diagnostic> errors) = await CodeFixHarness.ApplyFixAsync(
            new PreferEnsureNotNullAnalyzer(),
            new PreferEnsureNotNullCodeFixProvider(),
            source).ConfigureAwait(false);

        StringAssert.Contains(fixedSource, "{ " + expected + " }");
        Assert.AreEqual(0, errors.Length, string.Join("\n", errors));
    }

    /// <summary>
    /// KTSU0004's fix replaces the whole if statement, so it must only be offered for a guard it can
    /// replace without losing anything: not one with an else branch, a message, or a paramName that
    /// names something other than the checked expression (ktsu-dev/Sdk#64).
    /// </summary>
    [TestMethod]
    [DataRow(
        "if (value is null) throw new System.ArgumentNullException(nameof(value)); else Items.Add(value);",
        DisplayName = "else branch")]
    [DataRow(
        "if (value is null) { throw new System.ArgumentNullException(nameof(value)); } else { Items.Add(value); }",
        DisplayName = "else block")]
    [DataRow(
        "if (value == null) throw new System.ArgumentNullException(nameof(value), \"Value is required.\");",
        DisplayName = "custom message")]
    [DataRow(
        "if (value is null) throw new System.ArgumentNullException(paramName: nameof(value), message: \"Value is required.\");",
        DisplayName = "named custom message")]
    [DataRow(
        "if (value is null) throw new System.ArgumentNullException(\"Value is required.\", new System.Exception());",
        DisplayName = "message and inner exception")]
    [DataRow(
        "if (options.Name == null) throw new System.ArgumentNullException(nameof(options));",
        DisplayName = "paramName names another expression")]
    [DataRow(
        "if (value is null) throw new System.ArgumentNullException(Describe(value));",
        DisplayName = "paramName not a constant")]
    [DataRow(
        "_ = value ?? throw new System.ArgumentNullException(nameof(value), \"Value is required.\");",
        DisplayName = "coalesce with custom message")]
    public async Task KTSU0004_DoesNotReport_WhenTheFixWouldLoseCode(string statement)
    {
        string source = KTSU0004Source(statement);

        ImmutableArray<Diagnostic> diagnostics = await CodeFixHarness.AnalyzeAsync(
            new ManualNullCheckAnalyzer(),
            source).ConfigureAwait(false);

        Assert.AreEqual(0, diagnostics.Length, string.Join("\n", diagnostics));
    }

    /// <summary>
    /// A plain guard is still reported, and its fix compiles to the equivalent Ensure.NotNull call.
    /// </summary>
    [TestMethod]
    [DataRow(
        "if (value is null) throw new System.ArgumentNullException(nameof(value));",
        "Ensure.NotNull(value);",
        DisplayName = "nameof paramName")]
    [DataRow(
        "if (value == null) { throw new System.ArgumentNullException(\"value\"); }",
        "Ensure.NotNull(value);",
        DisplayName = "literal paramName")]
    [DataRow(
        "if (null == value) throw new System.ArgumentNullException(paramName: nameof(value));",
        "Ensure.NotNull(value);",
        DisplayName = "named paramName")]
    [DataRow(
        "if (options.Name is null) throw new System.ArgumentNullException();",
        "Ensure.NotNull(options.Name);",
        DisplayName = "member access without paramName")]
    [DataRow(
        "_ = value ?? throw new System.ArgumentNullException(nameof(value));",
        "Ensure.NotNull(value);",
        DisplayName = "coalesce")]
    public async Task KTSU0004_Fix_Compiles(string statement, string expected)
    {
        string source = KTSU0004Source(statement);

        (string fixedSource, ImmutableArray<Diagnostic> errors) = await CodeFixHarness.ApplyFixAsync(
            new ManualNullCheckAnalyzer(),
            new ManualNullCheckCodeFixProvider(),
            source).ConfigureAwait(false);

        StringAssert.Contains(fixedSource, "{ " + expected + " }");
        Assert.AreEqual(0, errors.Length, string.Join("\n", errors));
    }

    private static string KTSU0004Source(string statement) =>
        Usings
        + "public sealed class Options { public string? Name { get; set; } }\n"
        + "public static class C {\n"
        + "    public static System.Collections.Generic.List<string> Items { get; } = [];\n"
        + "    public static string Describe(string? value) => \"value\";\n"
        + "    public static void M(string value, Options options) { " + statement + " }\n"
        + "}\n";
}
