namespace Sdk.Examples.Tests;

using System.Collections.Immutable;
using ktsu.Sdk.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sdk.Examples.Tests.Infrastructure;

/// <summary>
/// KTSU0003 and KTSU0004 point at <c>Ensure.NotNull</c>, which is constrained <c>where T : class</c>.
/// A guard on a value that is not known to be a reference type, such as an unconstrained type
/// parameter or a <c>Nullable&lt;T&gt;</c>, cannot be written that way, so neither rule reports it
/// (ktsu-dev/Sdk#79).
/// </summary>
[TestClass]
public sealed class EnsureNotNullReferenceTypeTests
{
    private const string Usings = "using Polyfills;\nusing System;\n";

    private const string Parameters =
        "T value, int? count, TStruct structValue, TNotNull notNullValue, TClass classValue, TBase baseValue, IDisposable disposable";

    private const string Constraints =
        " where TStruct : struct where TNotNull : notnull where TClass : class where TBase : Exception";

    /// <summary>
    /// KTSU0004 stays silent for a guard <c>Ensure.NotNull</c> cannot take.
    /// </summary>
    [TestMethod]
    [DataRow("if (value == null) { throw new ArgumentNullException(nameof(value)); }", DisplayName = "if: unconstrained T")]
    [DataRow("if (value is null) throw new ArgumentNullException(nameof(value));", DisplayName = "if: unconstrained T, is null")]
    [DataRow("_ = value ?? throw new ArgumentNullException(nameof(value));", DisplayName = "coalesce: unconstrained T")]
    [DataRow("if (count == null) { throw new ArgumentNullException(nameof(count)); }", DisplayName = "if: int?")]
    [DataRow("_ = count ?? throw new ArgumentNullException(nameof(count));", DisplayName = "coalesce: int?")]
    [DataRow("if (notNullValue is null) { throw new ArgumentNullException(nameof(notNullValue)); }", DisplayName = "if: notnull-constrained T")]
    public async Task KTSU0004_DoesNotReport_ForANonReferenceType(string check)
    {
        ImmutableArray<Diagnostic> diagnostics = await AnalyzeAsync(new ManualNullCheckAnalyzer(), check).ConfigureAwait(false);

        Assert.AreEqual(0, diagnostics.Length, string.Join("\n", diagnostics));
    }

    /// <summary>
    /// KTSU0004 still reports a guard on a value known to be a reference type, and its fix compiles.
    /// </summary>
    [TestMethod]
    [DataRow("if (classValue == null) { throw new ArgumentNullException(nameof(classValue)); }", "classValue", DisplayName = "if: class-constrained T")]
    [DataRow("_ = classValue ?? throw new ArgumentNullException(nameof(classValue));", "classValue", DisplayName = "coalesce: class-constrained T")]
    [DataRow("if (baseValue is null) { throw new ArgumentNullException(nameof(baseValue)); }", "baseValue", DisplayName = "if: T constrained to a class type")]
    [DataRow("if (disposable is null) { throw new ArgumentNullException(nameof(disposable)); }", "disposable", DisplayName = "if: interface")]
    public async Task KTSU0004_Reports_ForAReferenceType(string check, string argument)
    {
        ImmutableArray<Diagnostic> diagnostics = await AnalyzeAsync(new ManualNullCheckAnalyzer(), check).ConfigureAwait(false);
        Assert.AreEqual(1, diagnostics.Length, string.Join("\n", diagnostics));

        (string fixedSource, ImmutableArray<Diagnostic> errors) = await CodeFixHarness.ApplyFixAsync(
            new ManualNullCheckAnalyzer(),
            new ManualNullCheckCodeFixProvider(),
            Source(check)).ConfigureAwait(false);

        StringAssert.Contains(fixedSource, "Ensure.NotNull(" + argument + ")");
        Assert.AreEqual(0, errors.Length, string.Join("\n", errors));
    }

    /// <summary>
    /// KTSU0003 stays silent for a <c>ThrowIfNull</c> argument <c>Ensure.NotNull</c> cannot take.
    /// </summary>
    [TestMethod]
    [DataRow("ArgumentNullException.ThrowIfNull(value);", DisplayName = "unconstrained T")]
    [DataRow("ArgumentNullException.ThrowIfNull(count);", DisplayName = "int?")]
    [DataRow("ArgumentNullException.ThrowIfNull(structValue);", DisplayName = "struct-constrained T")]
    [DataRow("ArgumentNullException.ThrowIfNull(notNullValue);", DisplayName = "notnull-constrained T")]
    public async Task KTSU0003_DoesNotReport_ForANonReferenceType(string call)
    {
        ImmutableArray<Diagnostic> diagnostics = await AnalyzeAsync(new PreferEnsureNotNullAnalyzer(), call).ConfigureAwait(false);

        Assert.AreEqual(0, diagnostics.Length, string.Join("\n", diagnostics));
    }

    /// <summary>
    /// KTSU0003 still reports a <c>ThrowIfNull</c> on a value known to be a reference type, and its fix compiles.
    /// </summary>
    [TestMethod]
    [DataRow("ArgumentNullException.ThrowIfNull(classValue);", "classValue", DisplayName = "class-constrained T")]
    [DataRow("ArgumentNullException.ThrowIfNull(baseValue);", "baseValue", DisplayName = "T constrained to a class type")]
    [DataRow("ArgumentNullException.ThrowIfNull(disposable);", "disposable", DisplayName = "interface")]
    public async Task KTSU0003_Reports_ForAReferenceType(string call, string argument)
    {
        ImmutableArray<Diagnostic> diagnostics = await AnalyzeAsync(new PreferEnsureNotNullAnalyzer(), call).ConfigureAwait(false);
        Assert.AreEqual(1, diagnostics.Length, string.Join("\n", diagnostics));

        (string fixedSource, ImmutableArray<Diagnostic> errors) = await CodeFixHarness.ApplyFixAsync(
            new PreferEnsureNotNullAnalyzer(),
            new PreferEnsureNotNullCodeFixProvider(),
            Source(call)).ConfigureAwait(false);

        StringAssert.Contains(fixedSource, "Ensure.NotNull(" + argument + ")");
        Assert.AreEqual(0, errors.Length, string.Join("\n", errors));
    }

    private static Task<ImmutableArray<Diagnostic>> AnalyzeAsync(DiagnosticAnalyzer analyzer, string statement) =>
        CodeFixHarness.AnalyzeAsync(analyzer, Source(statement));

    private static string Source(string statement) =>
        Usings
        + "public static class C {\n"
        + "    public static void M<T, TStruct, TNotNull, TClass, TBase>(" + Parameters + ")" + Constraints + " { " + statement + " }\n"
        + "}\n";
}
