// Copyright (c) ktsu.dev
// All rights reserved.
// Licensed under the MIT license.

namespace ktsu.Sdk.Analyzers;

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

/// <summary>
/// Analyzer that suggests using Ensure.NotNull instead of manual null checks with ArgumentNullException.
/// Detects patterns like:
/// - if (x == null) throw new ArgumentNullException(...)
/// - if (x is null) throw new ArgumentNullException(...)
/// - x ?? throw new ArgumentNullException(...)
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public class ManualNullCheckAnalyzer : KtsuAnalyzerBase
{
	/// <summary>
	/// Diagnostic ID for this analyzer.
	/// </summary>
	public const string DiagnosticId = "KTSU0004";

	/// <summary>
	/// Property key for the argument name to be used in the code fix.
	/// </summary>
	public const string ArgumentNameProperty = "ArgumentName";

	private static readonly LocalizableString Title = "Use Ensure.NotNull instead of manual null check";
	private static readonly LocalizableString MessageFormat = "Use 'Ensure.NotNull({0})' instead of manual null check with ArgumentNullException";
	private static readonly LocalizableString Description = "Manual null checks with ArgumentNullException should be replaced with Ensure.NotNull from the Polyfill package for consistency and better framework compatibility.";

	private static readonly DiagnosticDescriptor Rule = CreateRule(
		DiagnosticId,
		Title,
		MessageFormat,
		Description,
		reportedAtCompilationEnd: false);

	/// <inheritdoc/>
	public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

	/// <inheritdoc/>
	public override void Initialize(AnalysisContext context)
	{
		context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
		context.EnableConcurrentExecution();

		// Register for if statements to detect: if (x == null) throw new ArgumentNullException(...)
		context.RegisterSyntaxNodeAction(AnalyzeIfStatement, SyntaxKind.IfStatement);

		// Register for coalesce expressions to detect: x ?? throw new ArgumentNullException(...)
		context.RegisterSyntaxNodeAction(AnalyzeCoalesceExpression, SyntaxKind.CoalesceExpression);
	}

	private static void AnalyzeIfStatement(SyntaxNodeAnalysisContext context)
	{
		if (context.Node is not IfStatementSyntax ifStatement)
		{
			return;
		}

		// Check if the condition is a null check
		string? argumentName = GetNullCheckArgumentName(ifStatement.Condition);
		if (argumentName is null)
		{
			return;
		}

		// Ensure.NotNull tests `is null`, a reference check. A type with its own operator ==, such as
		// UnityEngine.Object, can compare equal to null while the reference is not null, so its guard
		// is not a manual null check and the fix would stop rejecting those values.
		if (BindsToUserDefinedOperator(ifStatement.Condition, context.SemanticModel))
		{
			return;
		}

		// Check if the statement throws an ArgumentNullException that Ensure.NotNull reproduces
		if (!ThrowsArgumentNullException(ifStatement.Statement, argumentName, context.SemanticModel))
		{
			return;
		}

		ImmutableDictionary<string, string?> properties = ImmutableDictionary<string, string?>.Empty
			.Add(ArgumentNameProperty, argumentName);

		Diagnostic diagnostic = Diagnostic.Create(
			Rule,
			ifStatement.GetLocation(),
			properties,
			argumentName);

		context.ReportDiagnostic(diagnostic);
	}

	private static void AnalyzeCoalesceExpression(SyntaxNodeAnalysisContext context)
	{
		if (context.Node is not BinaryExpressionSyntax coalesceExpr)
		{
			return;
		}

		// Check if the right side is a throw expression with ArgumentNullException
		if (coalesceExpr.Right is not ThrowExpressionSyntax throwExpr)
		{
			return;
		}

		// Get the argument name from the left side
		string argumentName = coalesceExpr.Left.ToString();

		if (!IsArgumentNullExceptionCreation(throwExpr.Expression, argumentName, context.SemanticModel))
		{
			return;
		}

		ImmutableDictionary<string, string?> properties = ImmutableDictionary<string, string?>.Empty
			.Add(ArgumentNameProperty, argumentName);

		Diagnostic diagnostic = Diagnostic.Create(
			Rule,
			coalesceExpr.GetLocation(),
			properties,
			argumentName);

		context.ReportDiagnostic(diagnostic);
	}

	private static string? GetNullCheckArgumentName(ExpressionSyntax condition)
	{
		// Handle: x == null or null == x
		if (condition is BinaryExpressionSyntax binaryExpr)
		{
			if (binaryExpr.IsKind(SyntaxKind.EqualsExpression))
			{
				if (binaryExpr.Right.IsKind(SyntaxKind.NullLiteralExpression))
				{
					return binaryExpr.Left.ToString();
				}

				if (binaryExpr.Left.IsKind(SyntaxKind.NullLiteralExpression))
				{
					return binaryExpr.Right.ToString();
				}
			}
		}

		// Handle: x is null
		if (condition is IsPatternExpressionSyntax isPatternExpr)
		{
			if (isPatternExpr.Pattern is ConstantPatternSyntax constantPattern &&
				constantPattern.Expression.IsKind(SyntaxKind.NullLiteralExpression))
			{
				return isPatternExpr.Expression.ToString();
			}
		}

		return null;
	}

	private static bool BindsToUserDefinedOperator(ExpressionSyntax condition, SemanticModel semanticModel) =>
		condition is BinaryExpressionSyntax binaryExpr &&
		semanticModel.GetSymbolInfo(binaryExpr).Symbol is IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator };

	private static bool ThrowsArgumentNullException(StatementSyntax statement, string argumentName, SemanticModel semanticModel)
	{
		// Handle direct throw statement
		if (statement is ThrowStatementSyntax throwStatement)
		{
			return IsArgumentNullExceptionCreation(throwStatement.Expression, argumentName, semanticModel);
		}

		// Handle block with single throw statement
		if (statement is BlockSyntax block && block.Statements.Count == 1)
		{
			if (block.Statements[0] is ThrowStatementSyntax blockThrowStatement)
			{
				return IsArgumentNullExceptionCreation(blockThrowStatement.Expression, argumentName, semanticModel);
			}
		}

		return false;
	}

	/// <summary>
	/// Whether <paramref name="expression"/> creates an <see cref="System.ArgumentNullException"/> that
	/// <c>Ensure.NotNull(argumentName)</c> reproduces: one with no arguments, or with only a constant
	/// <c>paramName</c> equal to <paramref name="argumentName"/>, which is the name
	/// <c>Ensure.NotNull</c> reports. A message, an inner exception or any other <c>paramName</c> would be
	/// lost or changed by the fix (ktsu-dev/Sdk#107).
	/// </summary>
	private static bool IsArgumentNullExceptionCreation(ExpressionSyntax? expression, string argumentName, SemanticModel semanticModel)
	{
		if (expression is not BaseObjectCreationExpressionSyntax creation)
		{
			return false;
		}

		// new ArgumentNullException(...) or a target-typed new(...)
		ITypeSymbol? type = creation is ObjectCreationExpressionSyntax objectCreation
			? semanticModel.GetSymbolInfo(objectCreation.Type).Symbol as ITypeSymbol
			: semanticModel.GetTypeInfo(creation).Type;
		if (type?.ToDisplayString() != "System.ArgumentNullException")
		{
			return false;
		}

		SeparatedSyntaxList<ArgumentSyntax> arguments = creation.ArgumentList?.Arguments ?? default;
		if (arguments.Count == 0)
		{
			return creation.Initializer is null;
		}

		if (arguments.Count != 1 || creation.Initializer is not null)
		{
			return false;
		}

		if (semanticModel.GetSymbolInfo(creation).Symbol is not IMethodSymbol { Parameters.Length: 1 } constructor ||
			constructor.Parameters[0].Name != "paramName")
		{
			return false;
		}

		Optional<object?> paramName = semanticModel.GetConstantValue(arguments[0].Expression);
		return paramName.HasValue && paramName.Value is string name && name == argumentName;
	}
}
