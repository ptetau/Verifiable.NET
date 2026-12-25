using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.CodeFixes;

/// <summary>
/// A constructor call reads the receiver after some of the new values, where <c>with</c> read it before all of them. So
/// no value may be able to change it, or to have done anything by the time a null one throws.
/// </summary>
internal sealed partial class RuledFormRewrite
{
    private bool ReadsTheSameEachTime(SemanticModel model, WithExpressionSyntax with, List<AssignmentExpressionSyntax> values)
    {
        var runs = values.Exists(v => RunsCode(model, v.Right));
        if (with.Expression is ThisExpressionSyntax)
        {
            // A struct's `this` is the caller's variable; a class's cannot be another object.
            return !runs || !_type.IsValueType;
        }

        var symbol = model.GetSymbolInfo(with.Expression, _cancel).Symbol;
        if (with.Expression is not IdentifierNameSyntax || symbol is not (ILocalSymbol or IParameterSymbol) ||
            values.Exists(v => Writes(model, v.Right, symbol)))
        {
            return false;
        }

        if (!runs)
        {
            return true;
        }

        if (!_type.IsValueType && !IsKnownNotNull(model, with.Expression, symbol))
        {
            return false;
        }

        return !CanChangeElsewhere(model, symbol);
    }

    private static bool Writes(SemanticModel model, SyntaxNode node, ISymbol symbol) =>
        model.AnalyzeDataFlow(node) is not { Succeeded: true } flow || flow.WrittenInside.Contains(symbol, SymbolEqualityComparer.Default);

    /// <summary>Whether computing <paramref name="value"/> may run code, or write something.</summary>
    private bool RunsCode(SemanticModel model, ExpressionSyntax value)
    {
        if (model.GetConstantValue(value, _cancel).HasValue)
        {
            return false;
        }

        return model.GetConversion(value, _cancel).IsUserDefined ||
            model.GetOperation(value, _cancel) is not { } operation || !IsInert(operation);
    }

    /// <summary>A list of what runs nothing, so what is not thought of counts as running.</summary>
    private bool IsInert(IOperation operation)
    {
        var inert = operation switch
        {
            _ when IsARead(operation) || IsAChoice(operation) => true,
            IConversionOperation conversion => conversion.OperatorMethod is null,
            IUnaryOperation unary => unary.OperatorMethod is null,
            // Joining a string with something else calls its ToString.
            IBinaryOperation binary => binary.OperatorMethod is null && binary.Type?.SpecialType != SpecialType.System_String,
            // The compiler's own property of a positional record reads a field.
            IPropertyReferenceOperation property => property.Property.DeclaringSyntaxReferences.Any(r => r.GetSyntax(_cancel) is ParameterSyntax),
            _ => false,
        };
        return inert && operation.ChildOperations.All(IsInert);
    }

    private static readonly OperationKind[] Reads =
    [
        OperationKind.Literal, OperationKind.LocalReference, OperationKind.ParameterReference, OperationKind.FieldReference,
        OperationKind.InstanceReference, OperationKind.DefaultValue, OperationKind.TypeOf, OperationKind.NameOf,
    ];

    private static bool IsARead(IOperation operation) => Array.IndexOf(Reads, operation.Kind) >= 0;

    private static bool IsAChoice(IOperation operation) =>
        operation.Kind is OperationKind.Parenthesized or OperationKind.Conditional or OperationKind.Coalesce or OperationKind.Tuple;

    /// <summary>Not null by the nullable flow state, and never given a value the code only says is not null.</summary>
    private bool IsKnownNotNull(SemanticModel model, ExpressionSyntax receiver, ISymbol symbol) =>
        model.GetNullableContext(receiver.SpanStart).HasFlag(NullableContext.Enabled) &&
        model.GetTypeInfo(receiver, _cancel).Nullability.FlowState == NullableFlowState.NotNull &&
        !receiver.SyntaxTree.GetRoot(_cancel).DescendantNodes()
            .Any(n => n.IsKind(SyntaxKind.SuppressNullableWarningExpression) && IsAssignedTo(model, n, symbol));

    private bool IsAssignedTo(SemanticModel model, SyntaxNode value, ISymbol symbol) => value.Parent switch
    {
        EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax declarator } =>
            SymbolEqualityComparer.Default.Equals(model.GetDeclaredSymbol(declarator, _cancel), symbol),
        AssignmentExpressionSyntax assignment => SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(assignment.Left, _cancel).Symbol, symbol),
        _ => false,
    };

    /// <summary>
    /// Whether code that runs while a value is computed could reach <paramref name="symbol"/>: a lambda, local function or
    /// query that writes it, a reference to it that is kept, or a struct that can write itself.
    /// </summary>
    private bool CanChangeElsewhere(SemanticModel model, ISymbol symbol)
    {
        var byReference = symbol is ILocalSymbol { RefKind: not RefKind.None } or IParameterSymbol { RefKind: not RefKind.None };
        var ofTheType = symbol is IParameterSymbol { ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.Constructor } constructor } &&
            constructor.DeclaringSyntaxReferences.Any(r => r.GetSyntax(_cancel) is TypeDeclarationSyntax);
        if (byReference || ofTheType || _type.IsValueType && !_type.IsReadOnly)
        {
            return true;
        }

        var nodes = symbol.DeclaringSyntaxReferences.Select(r => r.SyntaxTree).Distinct()
            .SelectMany(t => t.GetRoot(_cancel).DescendantNodes()).ToList();
        var deferred = nodes.Select(n => n switch
        {
            AnonymousFunctionExpressionSyntax lambda => (SyntaxNode)lambda.Body,
            LocalFunctionStatementSyntax local => (SyntaxNode?)local.Body ?? local.ExpressionBody?.Expression,
            QueryExpressionSyntax query => query,
            _ => null,
        }).OfType<SyntaxNode>();
        return deferred.Any(body => Writes(model, body, symbol)) ||
            nodes.OfType<IdentifierNameSyntax>().Any(n => SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(n, _cancel).Symbol, symbol) && KeepsAReference(model, n));
    }

    private bool KeepsAReference(SemanticModel model, IdentifierNameSyntax name)
    {
        if (name.Parent is RefExpressionSyntax || name.Parent.IsKind(SyntaxKind.AddressOfExpression))
        {
            return true;
        }

        // Passed by reference to a call that can hold on to it: one that gives back a reference or a ref struct.
        return model.GetOperation(name, _cancel)?.Parent is IArgumentOperation { Parameter.RefKind: not RefKind.None, Parent: { } call } &&
            call switch
            {
                IInvocationOperation invocation => invocation.TargetMethod.ReturnsByRef || invocation.TargetMethod.ReturnsByRefReadonly ||
                    invocation.TargetMethod.ReturnType.IsRefLikeType || invocation.TargetMethod.Parameters.Any(p => p.Type.IsRefLikeType),
                IObjectCreationOperation creation => creation.Type?.IsRefLikeType != false,
                _ => true,
            };
    }
}
