// Copyright (c) ktsu.dev
// All rights reserved.
// Licensed under the MIT license.

namespace ktsu.Sdk.Analyzers;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

/// <summary>
/// Which expressions Polyfill's <c>Ensure.NotNull&lt;T&gt;</c> can take. It is constrained
/// <c>where T : class</c>, so a value not known to be a reference type, such as an unconstrained,
/// <c>struct</c> or <c>notnull</c> type parameter or a <c>Nullable&lt;T&gt;</c>, fails with CS0452
/// (ktsu-dev/Sdk#79).
/// </summary>
internal static class EnsureNotNullTarget
{
	/// <summary>
	/// Whether <paramref name="expression"/> is known to be a reference type, which is what
	/// <c>Ensure.NotNull</c>'s <c>class</c> constraint accepts. A type parameter counts when it has a
	/// <c>class</c> constraint or a class-type constraint.
	/// </summary>
	internal static bool Accepts(ExpressionSyntax expression, SemanticModel semanticModel) =>
		semanticModel.GetTypeInfo(expression).Type is { IsReferenceType: true };
}
