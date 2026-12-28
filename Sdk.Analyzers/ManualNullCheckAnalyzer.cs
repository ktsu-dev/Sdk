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
/// The fix replaces the whole guard with Ensure.NotNull(x), so a guard is only reported when that
/// loses nothing: no else branch, no message or inner exception, and a paramName, if any, that names
/// the checked expression.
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
		ExpressionSyntax? checkedExpression = GetNullCheckedExpression(ifStatement.Condition);
		if (checkedExpression is null || !EnsureNotNullTarget.Accepts(checkedExpression, context.SemanticModel))
		{
			return;
		}

		string argumentName = checkedExpression.ToString();

		// Ensure.NotNull tests `is null`, a reference check. A type with its own operator ==, such as
		// UnityEngine.Object, can compare equal to null while the reference is not null, so its guard
		// is not a manual null check and the fix would stop rejecting those values.
		if (BindsToUserDefinedOperator(ifStatement.Condition, context.SemanticModel))
		{
			return;
		}

		// The fix replaces the whole if statement, so an else branch would be deleted with it.
		if (ifStatement.Else is not null)
		{
			return;
		}

		// Check if the statement throws ArgumentNullException
		ExpressionSyntax? thrown = GetThrownExpression(ifStatement.Statement);
		if (!IsArgumentNullExceptionCreation(thrown, context.SemanticModel) ||
			!IsReplaceableByEnsureNotNull(thrown!, argumentName, context.SemanticModel))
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

		if (!IsArgumentNullExceptionCreation(throwExpr.Expression, context.SemanticModel))
		{
			return;
		}

		if (!EnsureNotNullTarget.Accepts(coalesceExpr.Left, context.SemanticModel))
		{
			return;
		}

		// Get the argument name from the left side
		string argumentName = coalesceExpr.Left.ToString();

		if (!IsReplaceableByEnsureNotNull(throwExpr.Expression, argumentName, context.SemanticModel))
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

	private static ExpressionSyntax? GetNullCheckedExpression(ExpressionSyntax condition)
	{
		// Handle: x == null or null == x
		if (condition is BinaryExpressionSyntax binaryExpr)
		{
			if (binaryExpr.IsKind(SyntaxKind.EqualsExpression))
			{
				if (binaryExpr.Right.IsKind(SyntaxKind.NullLiteralExpression))
				{
					return binaryExpr.Left;
				}

				if (binaryExpr.Left.IsKind(SyntaxKind.NullLiteralExpression))
				{
					return binaryExpr.Right;
				}
			}
		}

		// Handle: x is null
		if (condition is IsPatternExpressionSyntax isPatternExpr)
		{
			if (isPatternExpr.Pattern is ConstantPatternSyntax constantPattern &&
				constantPattern.Expression.IsKind(SyntaxKind.NullLiteralExpression))
			{
				return isPatternExpr.Expression;
			}
		}

		return null;
	}

	private static bool BindsToUserDefinedOperator(ExpressionSyntax condition, SemanticModel semanticModel) =>
		condition is BinaryExpressionSyntax binaryExpr &&
		semanticModel.GetSymbolInfo(binaryExpr).Symbol is IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator };

	private static ExpressionSyntax? GetThrownExpression(StatementSyntax statement) => statement switch
	{
		ThrowStatementSyntax throwStatement => throwStatement.Expression,
		BlockSyntax { Statements.Count: 1 } block when block.Statements[0] is ThrowStatementSyntax blockThrowStatement => blockThrowStatement.Expression,
		_ => null,
	};

	/// <summary>
	/// Whether Ensure.NotNull(argumentName) reports the same thing as the exception being thrown.
	/// Ensure.NotNull names the checked expression and has no message, so an exception with a message
	/// or inner exception, or whose paramName is not the checked expression, would lose information.
	/// </summary>
	private static bool IsReplaceableByEnsureNotNull(ExpressionSyntax creation, string argumentName, SemanticModel semanticModel)
	{
		// An object initializer sets properties that Ensure.NotNull would not.
		if (creation is BaseObjectCreationExpressionSyntax { Initializer: not null })
		{
			return false;
		}

		ArgumentListSyntax? argumentList = creation is BaseObjectCreationExpressionSyntax objectCreation
			? objectCreation.ArgumentList
			: null;

		if (argumentList is null || argumentList.Arguments.Count == 0)
		{
			return true;
		}

		// Every single-argument constructor of ArgumentNullException takes the paramName.
		if (argumentList.Arguments.Count > 1)
		{
			return false;
		}

		Optional<object?> paramName = semanticModel.GetConstantValue(argumentList.Arguments[0].Expression);
		return paramName.HasValue && paramName.Value is string name && name == argumentName;
	}

	private static bool IsArgumentNullExceptionCreation(ExpressionSyntax? expression, SemanticModel semanticModel)
	{
		if (expression is null)
		{
			return false;
		}

		// Check if this is a new ArgumentNullException(...)
		if (expression is ObjectCreationExpressionSyntax objectCreation)
		{
			ISymbol? symbol = semanticModel.GetSymbolInfo(objectCreation.Type).Symbol;
			if (symbol is INamedTypeSymbol typeSymbol)
			{
				return typeSymbol.ToDisplayString() == "System.ArgumentNullException";
			}
		}

		// Handle implicit object creation: throw new("paramName")
		if (expression is ImplicitObjectCreationExpressionSyntax implicitCreation)
		{
			TypeInfo typeInfo = semanticModel.GetTypeInfo(implicitCreation);
			if (typeInfo.Type is INamedTypeSymbol typeSymbol)
			{
				return typeSymbol.ToDisplayString() == "System.ArgumentNullException";
			}
		}

		return false;
	}
}
