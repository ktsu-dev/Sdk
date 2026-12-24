// Copyright (c) ktsu.dev
// All rights reserved.
// Licensed under the MIT license.

namespace ktsu.Sdk.Analyzers;

using System;
using System.Collections.Immutable;
using System.Composition;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

/// <summary>
/// Code fix provider that adds a direct <c>PackageReference</c> for a package that is currently
/// only available transitively. When Central Package Management is in use, a matching
/// <c>PackageVersion</c> is also added to <c>Directory.Packages.props</c> when one is missing.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(TransitivePackageUsedDirectlyCodeFixProvider))]
[Shared]
public class TransitivePackageUsedDirectlyCodeFixProvider : CodeFixProvider
{
	/// <inheritdoc/>
	public override ImmutableArray<string> FixableDiagnosticIds => ImmutableArray.Create(TransitivePackageUsedDirectlyAnalyzer.DiagnosticId);

	/// <inheritdoc/>
	public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

	/// <inheritdoc/>
	public override Task RegisterCodeFixesAsync(CodeFixContext context)
	{
		Diagnostic diagnostic = context.Diagnostics.First();

		if (!diagnostic.Properties.TryGetValue(TransitivePackageUsedDirectlyAnalyzer.PackageIdProperty, out string? packageId) ||
			string.IsNullOrEmpty(packageId))
		{
			return Task.CompletedTask;
		}

		diagnostic.Properties.TryGetValue(TransitivePackageUsedDirectlyAnalyzer.PackageVersionProperty, out string? packageVersion);

		context.RegisterCodeFix(
			CodeAction.Create(
				title: $"Add PackageReference to '{packageId}'",
				createChangedSolution: ct => AddPackageReferenceAsync(context.Document, packageId!, packageVersion, ct),
				equivalenceKey: nameof(TransitivePackageUsedDirectlyCodeFixProvider)),
			diagnostic);

		return Task.CompletedTask;
	}

	private static async Task<Solution> AddPackageReferenceAsync(
		Document document,
		string packageId,
		string? packageVersion,
		CancellationToken cancellationToken)
	{
		Project project = document.Project;
		Solution solution = project.Solution;

		bool centrallyManaged = IsCentrallyManaged(project);

		TextDocument? projectFile = AdditionalDocumentLookup.FindProjectFile(project);
		if (projectFile is null)
		{
			return solution;
		}

		SourceText? projectText = await projectFile.GetTextAsync(cancellationToken).ConfigureAwait(false);
		if (projectText is null)
		{
			return solution;
		}

		// Under Central Package Management the version lives in Directory.Packages.props, so the
		// PackageReference carries no Version attribute.
		string? versionForReference = centrallyManaged ? null : packageVersion;
		SourceText newProjectText = InsertElement(
			projectText,
			BuildPackageReference(packageId, versionForReference));
		solution = solution.WithAdditionalDocumentText(projectFile.Id, newProjectText);

		if (centrallyManaged)
		{
			TextDocument? packagesProps = AdditionalDocumentLookup.FindDirectoryPackagesProps(project);
			SourceText? propsText = packagesProps is null ? null : await packagesProps.GetTextAsync(cancellationToken).ConfigureAwait(false);

			if (packagesProps is not null && propsText is not null && !ContainsInclude(propsText, packageId))
			{
				SourceText newPropsText = InsertElement(
					propsText,
					BuildPackageVersion(packageId, packageVersion));
				solution = solution.WithAdditionalDocumentText(packagesProps.Id, newPropsText);
			}
		}

		return solution;
	}

	private static bool IsCentrallyManaged(Project project)
	{
		AnalyzerConfigOptions options = project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions;
		return options.TryGetValue("build_property.ManagePackageVersionsCentrally", out string? value)
			&& string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
	}

	private static string BuildPackageReference(string packageId, string? version) =>
		version is { Length: > 0 }
			? $"<PackageReference Include=\"{packageId}\" Version=\"{version}\" />"
			: $"<PackageReference Include=\"{packageId}\" />";

	private static string BuildPackageVersion(string packageId, string? version) =>
		$"<PackageVersion Include=\"{packageId}\" Version=\"{version}\" />";

	private static bool ContainsInclude(SourceText text, string packageId)
	{
		string content = text.ToString();
		return content.IndexOf("Include=\"" + packageId + "\"", StringComparison.OrdinalIgnoreCase) >= 0
			|| content.IndexOf("Include='" + packageId + "'", StringComparison.OrdinalIgnoreCase) >= 0;
	}

	/// <summary>
	/// Inserts an item element next to an existing item of the same kind in an unconditional
	/// ItemGroup, or in a new ItemGroup before the closing Project tag when no such anchor exists.
	/// </summary>
	/// <remarks>
	/// An anchor inside a conditional ItemGroup, such as a TFM-specific one, would give the new
	/// item only that condition, so the diagnostic would keep firing on the other frameworks.
	/// Commented-out elements are not anchors.
	/// </remarks>
	internal static SourceText InsertElement(SourceText text, string element)
	{
		string content = text.ToString();
		string newLine = content.Contains("\r\n") ? "\r\n" : "\n";

		// The element word ("PackageReference" / "PackageVersion") drives anchor detection.
		string elementName = element.Substring(1, element.IndexOf(' ') - 1);

		int anchorIndex = FindUnconditionalAnchor(content, elementName);
		if (anchorIndex >= 0)
		{
			int lineStart = content.LastIndexOf('\n', anchorIndex) + 1;
			string indent = content.Substring(lineStart, anchorIndex - lineStart);
			string insertion = indent + element + newLine;
			return SourceText.From(content.Insert(lineStart, insertion));
		}

		// No existing element of this kind: add a fresh ItemGroup before </Project>.
		int closeProject = content.LastIndexOf("</Project>", StringComparison.OrdinalIgnoreCase);
		string block = "  <ItemGroup>" + newLine
			+ "    " + element + newLine
			+ "  </ItemGroup>" + newLine;

		return closeProject >= 0
			? SourceText.From(content.Insert(closeProject, block))
			: SourceText.From(content + newLine + block);
	}

	/// <summary>
	/// The offset of the '&lt;' of the first <paramref name="elementName"/> element that is a direct
	/// child of an ItemGroup directly under Project, where neither the group nor the element has a
	/// Condition. Returns -1 when there is none or the file is not well-formed XML.
	/// </summary>
	private static int FindUnconditionalAnchor(string content, string elementName)
	{
		int[] lineStarts = ComputeLineStarts(content);
		XmlReaderSettings settings = new()
		{
			DtdProcessing = DtdProcessing.Prohibit,
			XmlResolver = null,
			IgnoreComments = true,
		};

		try
		{
			using StringReader stringReader = new(content);
			using XmlReader reader = XmlReader.Create(stringReader, settings);
			IXmlLineInfo lineInfo = (IXmlLineInfo)reader;
			bool inUnconditionalGroup = false;

			while (reader.Read())
			{
				if (reader.NodeType != XmlNodeType.Element)
				{
					continue;
				}

				if (reader.Depth == 1)
				{
					inUnconditionalGroup = reader.LocalName == "ItemGroup" && !HasCondition(reader);
				}
				else if (reader.Depth == 2 && inUnconditionalGroup && reader.LocalName == elementName && !HasCondition(reader))
				{
					// LinePosition is the 1-based column of the element name, just after the '<'.
					return lineStarts[lineInfo.LineNumber - 1] + lineInfo.LinePosition - 2;
				}
			}
		}
		catch (XmlException)
		{
			// Not well-formed: there is no anchor to trust, so the caller adds a new ItemGroup.
			return -1;
		}

		return -1;
	}

	private static bool HasCondition(XmlReader reader) =>
		!string.IsNullOrWhiteSpace(reader.GetAttribute("Condition"));

	private static int[] ComputeLineStarts(string text)
	{
		System.Collections.Generic.List<int> starts = [0];
		for (int index = 0; index < text.Length; index++)
		{
			// A lone CR ends a line too; in a CRLF pair the LF does.
			bool endsLine = text[index] == '\n'
				|| (text[index] == '\r' && (index + 1 >= text.Length || text[index + 1] != '\n'));
			if (endsLine)
			{
				starts.Add(index + 1);
			}
		}

		return [.. starts];
	}
}
