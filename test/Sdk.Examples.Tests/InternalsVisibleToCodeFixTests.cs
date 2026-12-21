namespace Sdk.Examples.Tests;

using System.Collections.Immutable;
using ktsu.Sdk.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

/// <summary>
/// Applies KTSU0002's fix to a file laid out the way ktsu files are: a copyright header, a
/// file-scoped namespace, and usings inside the namespace (ktsu-dev/Sdk#70).
/// </summary>
[TestClass]
public sealed class InternalsVisibleToCodeFixTests
{
    private const string TestNamespace = "ktsu.Service.Test";

    private const string Header =
        "// Copyright (c) ktsu.dev\n" +
        "// All rights reserved.\n" +
        "// Licensed under the MIT license.\n";

    private const string Attribute =
        "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"" + TestNamespace + "\")]";

    private const string GlobalConfig =
        "is_global = true\n" +
        "build_property.IsTestProject = false\n" +
        "build_property.TestProjectExists = true\n" +
        "build_property.TestProjectNamespace = " + TestNamespace + "\n";

    private static readonly ImmutableArray<MetadataReference> References =
        [
            .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
                .Split(Path.PathSeparator)
                .Where(path => Path.GetFileName(path).StartsWith("System", StringComparison.Ordinal)
                    || Path.GetFileName(path) is "mscorlib.dll" or "netstandard.dll")
                .Select(path => MetadataReference.CreateFromFile(path)),
        ];

    /// <summary>
    /// The fix wrote the header twice, added an unused top-level using, and ended the new line in
    /// CRLF. It must add only the attribute, once, after the header, in the file's own line endings.
    /// </summary>
    [TestMethod]
    [DataRow("\n", DisplayName = "LF")]
    [DataRow("\r\n", DisplayName = "CRLF")]
    public async Task KTSU0002_Fix_AddsOnlyTheAttribute_AfterTheHeader(string eol)
    {
        string source = Lf(
            Header +
            "\n" +
            "namespace ktsu.Service;\n" +
            "\n" +
            "using System.Text;\n" +
            "\n" +
            "internal static class Greeter\n" +
            "{\n" +
            "\tinternal static string Greet() => new StringBuilder(\"hi\").ToString();\n" +
            "}\n",
            eol);

        string expected = Lf(
            Header +
            "\n" +
            Attribute + "\n" +
            "\n" +
            "namespace ktsu.Service;\n" +
            "\n" +
            "using System.Text;\n" +
            "\n" +
            "internal static class Greeter\n" +
            "{\n" +
            "\tinternal static string Greet() => new StringBuilder(\"hi\").ToString();\n" +
            "}\n",
            eol);

        (string fixedSource, ImmutableArray<Diagnostic> errors) = await ApplyFixAsync(source).ConfigureAwait(false);

        Assert.AreEqual(expected, fixedSource);
        Assert.AreEqual(0, errors.Length, string.Join("\n", errors));
    }

    /// <summary>
    /// A file whose top-level usings already precede its members keeps them, and gets the attribute
    /// after them, with no second using for System.Runtime.CompilerServices.
    /// </summary>
    [TestMethod]
    public async Task KTSU0002_Fix_AddsNoUsing_WhenTheFileHasTopLevelUsings()
    {
        string source =
            Header +
            "\n" +
            "using System.Text;\n" +
            "\n" +
            "namespace ktsu.Service;\n" +
            "\n" +
            "internal static class Greeter\n" +
            "{\n" +
            "\tinternal static string Greet() => new StringBuilder(\"hi\").ToString();\n" +
            "}\n";

        (string fixedSource, ImmutableArray<Diagnostic> errors) = await ApplyFixAsync(source).ConfigureAwait(false);

        Assert.AreEqual(1, Occurrences(fixedSource, "// Copyright (c) ktsu.dev"), fixedSource);
        Assert.AreEqual(1, Occurrences(fixedSource, Attribute), fixedSource);
        Assert.AreEqual(0, Occurrences(fixedSource, "using System.Runtime.CompilerServices"), fixedSource);
        Assert.IsFalse(fixedSource.Contains('\r', StringComparison.Ordinal), fixedSource);
        Assert.IsTrue(
            fixedSource.IndexOf("using System.Text;", StringComparison.Ordinal) < fixedSource.IndexOf(Attribute, StringComparison.Ordinal),
            fixedSource);
        Assert.AreEqual(0, errors.Length, string.Join("\n", errors));
    }

    private static string Lf(string text, string eol) => text.Replace("\n", eol, StringComparison.Ordinal);

    private static int Occurrences(string text, string value)
    {
        int count = 0;
        for (int index = text.IndexOf(value, StringComparison.Ordinal); index >= 0; index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    private static async Task<(string Source, ImmutableArray<Diagnostic> Errors)> ApplyFixAsync(string source)
    {
        using AdhocWorkspace workspace = new();
        Project project = workspace.AddProject("ktsu.Service", LanguageNames.CSharp)
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable))
            .WithParseOptions(new CSharpParseOptions(LanguageVersion.Latest))
            .AddMetadataReferences(References);
        project = project.AddAnalyzerConfigDocument(
            ".globalconfig",
            SourceText.From(GlobalConfig),
            filePath: Path.Combine(Path.GetTempPath(), "ktsu.Service", ".globalconfig")).Project;
        Document document = project.AddDocument("Greeter.cs", SourceText.From(source));

        Compilation compilation = (await document.Project.GetCompilationAsync().ConfigureAwait(false))!;
        ImmutableArray<Diagnostic> diagnostics = await compilation
            .WithAnalyzers([new MissingInternalsVisibleToAttributeAnalyzer()], document.Project.AnalyzerOptions)
            .GetAnalyzerDiagnosticsAsync()
            .ConfigureAwait(false);
        Diagnostic diagnostic = diagnostics.Single();

        List<CodeAction> actions = [];
        CodeFixContext context = new(document, diagnostic, (action, _) => actions.Add(action), CancellationToken.None);
        await new AddInternalsVisibleToAttributeCodeFixProvider().RegisterCodeFixesAsync(context).ConfigureAwait(false);

        ImmutableArray<CodeActionOperation> operations = await actions.Single().GetOperationsAsync(CancellationToken.None).ConfigureAwait(false);
        Document fixedDocument = operations.OfType<ApplyChangesOperation>().Single().ChangedSolution.GetDocument(document.Id)!;

        string fixedSource = (await fixedDocument.GetTextAsync().ConfigureAwait(false)).ToString();
        Compilation fixedCompilation = (await fixedDocument.Project.GetCompilationAsync().ConfigureAwait(false))!;
        ImmutableArray<Diagnostic> errors = [.. fixedCompilation.GetDiagnostics().Where(d => d.Severity >= DiagnosticSeverity.Warning)];
        return (fixedSource, errors);
    }
}
