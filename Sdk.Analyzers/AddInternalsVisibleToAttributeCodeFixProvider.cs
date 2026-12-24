// Copyright (c) ktsu.dev
// All rights reserved.
// Licensed under the MIT license.

namespace ktsu.Sdk.Analyzers;

using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

/// <summary>
/// Code fix provider that adds InternalsVisibleToAttribute to expose internals to test projects
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(AddInternalsVisibleToAttributeCodeFixProvider))]
[Shared]
public class AddInternalsVisibleToAttributeCodeFixProvider : CodeFixProvider
{

	/// <inheritdoc/>
	public override ImmutableArray<string> FixableDiagnosticIds => ImmutableArray.Create(MissingInternalsVisibleToAttributeAnalyzer.DiagnosticId);

	/// <inheritdoc/>
	public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

	/// <inheritdoc/>
	public override async Task RegisterCodeFixesAsync(CodeFixContext context)
	{
		SyntaxNode? root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
		if (root is null)
		{
			return;
		}

		Diagnostic diagnostic = context.Diagnostics.First();

		context.RegisterCodeFix(
			CodeAction.Create(
				title: "Add [assembly: InternalsVisibleTo(...)]",
				createChangedDocument: ct => AddInternalsVisibleToAttributeAsync(context.Document, diagnostic, ct),
				equivalenceKey: nameof(AddInternalsVisibleToAttributeCodeFixProvider)),
			diagnostic);
	}

	private static async Task<Document> AddInternalsVisibleToAttributeAsync(
		Document document,
		Diagnostic diagnostic,
		CancellationToken cancellationToken)
	{
		SyntaxNode? root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
		if (root is not CompilationUnitSyntax compilationUnit)
		{
			return document;
		}

		// Get test project namespace from analyzer config options

		AnalyzerConfigOptions options = document.Project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions;
		if (!options.TryGetValue("build_property.TestProjectNamespace", out string? testNamespace) || string.IsNullOrWhiteSpace(testNamespace))
		{
			return document;
		}

		// The attribute is written fully qualified, so it needs no using. Adding one gave IDE0005, and a
		// top-level using breaks csharp_using_directive_placement = inside_namespace.

		AttributeArgumentSyntax attributeArgument = SyntaxFactory.AttributeArgument(
			SyntaxFactory.LiteralExpression(
				SyntaxKind.StringLiteralExpression,
				SyntaxFactory.Literal(testNamespace)));

		AttributeSyntax attribute = SyntaxFactory.Attribute(
			SyntaxFactory.ParseName("System.Runtime.CompilerServices.InternalsVisibleTo"),
			SyntaxFactory.AttributeArgumentList(
				SyntaxFactory.SingletonSeparatedList(attributeArgument)));

		// Use the file's own line ending rather than assuming CRLF.
		SyntaxTrivia endOfLine = SyntaxFactory.EndOfLine(GetEndOfLine(compilationUnit));

		AttributeListSyntax attributeList = SyntaxFactory.AttributeList(
			SyntaxFactory.AttributeTargetSpecifier(SyntaxFactory.Token(SyntaxKind.AssemblyKeyword)),
			SyntaxFactory.SingletonSeparatedList(attribute))
			.NormalizeWhitespace()
			.WithTrailingTrivia(endOfLine);

		bool attributeComesFirst = compilationUnit.Externs.Count == 0
			&& compilationUnit.Usings.Count == 0
			&& compilationUnit.AttributeLists.Count == 0;

		CompilationUnitSyntax newCompilationUnit;
		if (attributeComesFirst)
		{
			// The new attribute becomes the first token, so move the file header onto it rather than
			// copying it: copying left the original first token with the header too.
			SyntaxToken firstToken = compilationUnit.GetFirstToken(includeZeroWidth: true);
			SyntaxTriviaList leading = firstToken.LeadingTrivia;
			int headerLength = GetHeaderLength(leading);

			SyntaxTriviaList header = SyntaxFactory.TriviaList(leading.Take(headerLength));
			SyntaxTriviaList rest = SyntaxFactory.TriviaList(leading.Skip(headerLength));

			attributeList = attributeList
				.WithLeadingTrivia(header)
				.WithTrailingTrivia(endOfLine, endOfLine);

			newCompilationUnit = compilationUnit
				.ReplaceToken(firstToken, firstToken.WithLeadingTrivia(rest))
				.WithAttributeLists(SyntaxFactory.SingletonList(attributeList));
		}
		else
		{
			newCompilationUnit = compilationUnit.AddAttributeLists(attributeList);
		}

		return document.WithSyntaxRoot(newCompilationUnit);
	}

	private static string GetEndOfLine(CompilationUnitSyntax compilationUnit)
	{
		SyntaxTrivia existing = compilationUnit.DescendantTrivia(descendIntoTrivia: true)
			.FirstOrDefault(trivia => trivia.IsKind(SyntaxKind.EndOfLineTrivia));
		return existing.IsKind(SyntaxKind.EndOfLineTrivia) ? existing.ToString() : "\n";
	}

	/// <summary>
	/// The number of leading trivia that form the file header: everything up to and including the
	/// last blank line before the first token. Trivia after it, such as a doc comment or a directive
	/// that belongs to the first declaration, stays where it is.
	/// </summary>
	private static int GetHeaderLength(SyntaxTriviaList leading)
	{
		int headerLength = 0;
		bool atLineStart = true;
		for (int index = 0; index < leading.Count; index++)
		{
			SyntaxTrivia trivia = leading[index];
			if (trivia.IsKind(SyntaxKind.EndOfLineTrivia))
			{
				if (atLineStart)
				{
					headerLength = index + 1;
				}

				atLineStart = true;
			}
			else if (!trivia.IsKind(SyntaxKind.WhitespaceTrivia))
			{
				atLineStart = false;
			}
		}

		return headerLength;
	}
}
