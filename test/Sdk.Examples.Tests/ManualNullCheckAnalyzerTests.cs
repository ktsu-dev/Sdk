namespace Sdk.Examples.Tests;

using System.Collections.Immutable;
using ktsu.Sdk.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sdk.Examples.Tests.Infrastructure;

/// <summary>
/// Runs KTSU0004 in-process over null checks whose exception does or does not carry more than
/// <c>Ensure.NotNull</c> can express.
/// </summary>
[TestClass]
public sealed class ManualNullCheckAnalyzerTests
{
    private const string Usings = "using Polyfills;\nusing System;\n";

    private const string Types = "public sealed class Options { public string? Path { get; set; } }\n";

    /// <summary>
    /// A check whose exception carries a message, an inner exception or a <c>paramName</c> other than
    /// the checked expression is not reported: <c>Ensure.NotNull</c> would change the exception's
    /// <c>Message</c> or <c>ParamName</c> (ktsu-dev/Sdk#107).
    /// </summary>
    [TestMethod]
    [DataRow(
        "if (value is null) { throw new ArgumentNullException(nameof(value), \"A value is needed.\"); }",
        DisplayName = "if: message")]
    [DataRow(
        "_ = value ?? throw new ArgumentNullException(nameof(value), \"A value is needed.\");",
        DisplayName = "coalesce: message")]
    [DataRow(
        "if (value == null) throw new ArgumentNullException(\"A value is needed.\", new InvalidOperationException());",
        DisplayName = "if: message and inner exception")]
    [DataRow(
        "if (options.Path is null) { throw new ArgumentNullException(nameof(options)); }",
        DisplayName = "if: member of a parameter, reported against the parameter")]
    [DataRow(
        "if (options.Path is null) { throw new ArgumentNullException(nameof(options), \"Options.Path must be set.\"); }",
        DisplayName = "if: member of a parameter, with a message")]
    [DataRow(
        "if (options.Path is null) { throw new ArgumentNullException(nameof(options.Path)); }",
        DisplayName = "if: nameof of a member names only the member")]
    [DataRow(
        "if (value is null) { throw new ArgumentNullException(nameof(other)); }",
        DisplayName = "if: paramName names another parameter")]
    [DataRow(
        "_ = value ?? throw new ArgumentNullException(\"other\");",
        DisplayName = "coalesce: paramName literal names another parameter")]
    [DataRow(
        "string name = nameof(value); if (value is null) { throw new ArgumentNullException(name); }",
        DisplayName = "if: paramName is not a constant")]
    [DataRow(
        "if (value is null) { throw new ArgumentNullException(nameof(value)) { Source = \"C\" }; }",
        DisplayName = "if: object initializer")]
    public async Task KTSU0004_DoesNotReport_WhenTheFixWouldChangeTheException(string check)
    {
        ImmutableArray<Diagnostic> diagnostics = await CodeFixHarness.AnalyzeAsync(
            new ManualNullCheckAnalyzer(),
            Source(check)).ConfigureAwait(false);

        Assert.AreEqual(0, diagnostics.Length, string.Join("\n", diagnostics));
    }

    /// <summary>
    /// A check that <c>Ensure.NotNull</c> reproduces exactly is still reported.
    /// </summary>
    [TestMethod]
    [DataRow("if (value is null) { throw new ArgumentNullException(nameof(value)); }", DisplayName = "if: nameof")]
    [DataRow("if (value == null) throw new ArgumentNullException(\"value\");", DisplayName = "if: literal")]
    [DataRow("if (null == value) { throw new ArgumentNullException(); }", DisplayName = "if: no arguments")]
    [DataRow("if (value is null) { throw new ArgumentNullException(paramName: nameof(value)); }", DisplayName = "if: named paramName")]
    [DataRow("_ = value ?? throw new ArgumentNullException(nameof(value));", DisplayName = "coalesce: nameof")]
    [DataRow("if (options.Path is null) { throw new ArgumentNullException(\"options.Path\"); }", DisplayName = "if: literal spelling the member access")]
    public async Task KTSU0004_Reports_WhenTheFixKeepsTheException(string check)
    {
        ImmutableArray<Diagnostic> diagnostics = await CodeFixHarness.AnalyzeAsync(
            new ManualNullCheckAnalyzer(),
            Source(check)).ConfigureAwait(false);

        Assert.AreEqual(1, diagnostics.Length, string.Join("\n", diagnostics));
        Assert.AreEqual(ManualNullCheckAnalyzer.DiagnosticId, diagnostics[0].Id);
    }

    /// <summary>
    /// The simple case is still fixed to <c>Ensure.NotNull(value);</c>.
    /// </summary>
    [TestMethod]
    public async Task KTSU0004_Fix_RewritesTheSimpleCase()
    {
        (string fixedSource, ImmutableArray<Diagnostic> errors) = await CodeFixHarness.ApplyFixAsync(
            new ManualNullCheckAnalyzer(),
            new ManualNullCheckCodeFixProvider(),
            Source("if (value is null) { throw new ArgumentNullException(nameof(value)); }")).ConfigureAwait(false);

        StringAssert.Contains(fixedSource, "Ensure.NotNull(value);");
        Assert.AreEqual(0, errors.Length, string.Join("\n", errors));
    }

    private static string Source(string check) =>
        Usings + Types + "public static class C { public static void M(string? value, string? other, Options options) { " + check + " } }\n";
}
