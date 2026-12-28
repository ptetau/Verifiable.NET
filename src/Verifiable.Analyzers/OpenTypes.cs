using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

/// <summary>
/// Types that do not say what they hold (decision 0019): <see langword="object"/>, <see langword="dynamic"/>, <c>ValueType</c>, <c>Enum</c>,
/// <c>Delegate</c>, an interface that is not <see cref="CheckedInterfaces">checked</see>, and a type parameter that is not limited to a named class, record or checked interface. A value of one can be of a
/// type nobody proved, so verified code may not give a value such a type.
/// </summary>
internal static class OpenTypes
{
    /// <summary>
    /// The first open type in <paramref name="type"/>, its type arguments and its elements included, or <see langword="null"/>. With
    /// <paramref name="written"/> <see langword="false"/> nobody wrote the type (a <see langword="var"/>, a lambda's parameter): the sequence interfaces that
    /// .NET's LINQ methods return are left out, as the prover follows the query itself there.
    /// </summary>
    internal static ITypeSymbol? FirstIn(ITypeSymbol? type, bool written)
    {
        switch (type)
        {
            case null:
                return null;
            case IArrayTypeSymbol array:
                return FirstIn(array.ElementType, written);
            case ITypeParameterSymbol parameter:
                return IsLimitedToANamedType(parameter) ? null : parameter;
            case INamedTypeSymbol named when IsOpen(named) && (written || !IsSequenceInterface(named)):
                return named;
            case INamedTypeSymbol { TypeKind: not TypeKind.Delegate } named:
                return named.TypeArguments.Select(argument => FirstIn(argument, written)).FirstOrDefault(open => open is not null);
            default:
                return type.TypeKind == TypeKind.Dynamic ? type : null;
        }
    }

    /// <summary>What to do instead of using <paramref name="open"/>.</summary>
    internal static string FixFor(ITypeSymbol open) => open switch
    {
        ITypeParameterSymbol parameter =>
            $"Limit it to a class or record (`where {parameter.Name} : Money`), or write the type itself.",
        { TypeKind: TypeKind.Interface } =>
            "Use the record or struct itself, or mark an interface of your own `[Verifiable]`: then every type that implements it must be proved. Where a value is one of several kinds, make them sealed records that derive from one abstract record.",
        _ => "Write the type the value has. Where it is one of several kinds, make them sealed records that derive from one abstract record.",
    };

    /// <summary>
    /// The places in a body where a type is open: a local, a pattern's or a <c>var (a, b)</c>'s new variable, a lambda's
    /// parameter, a cast, a type that is built, and the type arguments of a call or of the type a static member is on. A value
    /// that becomes an <see langword="object"/> with no type written (<c>"#" + 5</c>) is not one of them.
    /// </summary>
    internal static IEnumerable<(ITypeSymbol Open, SyntaxNode At)> InBody(IOperation body)
    {
        foreach (var op in body.DescendantsAndSelf())
        {
            foreach (var (type, written) in TypesAt(op))
            {
                if (FirstIn(type, written) is { } open)
                {
                    yield return (open, op.Syntax);
                }
            }
        }
    }

    private static IEnumerable<(ITypeSymbol? Type, bool Written)> TypesAt(IOperation op) => op switch
    {
        IVariableDeclaratorOperation { IsImplicit: false } local => LocalType(local),
        IDeclarationPatternOperation { DeclaredSymbol: ILocalSymbol local } pattern => [(local.Type, !pattern.MatchesNull)],
        IRecursivePatternOperation { DeclaredSymbol: ILocalSymbol local } => [(local.Type, true)],
        IListPatternOperation { DeclaredSymbol: ILocalSymbol local } => [(local.Type, false)],
        IDeclarationExpressionOperation declaration => [(declaration.Type, declaration.Syntax is DeclarationExpressionSyntax { Type.IsVar: false })],
        IAnonymousFunctionOperation lambda => lambda.Symbol.Parameters.Select(p => ((ITypeSymbol?)p.Type, IsWritten(p))),
        IConversionOperation { IsImplicit: false } cast when !KeepsItsType(cast) => [(cast.Type, true)],
        IObjectCreationOperation creation => [(creation.Type, creation.Syntax is ObjectCreationExpressionSyntax)],
        IDefaultValueOperation { IsImplicit: false } value => [(value.Type, value.Syntax is DefaultExpressionSyntax)],
        IInvocationOperation call => TypeArgumentsOf(call),
        IMemberReferenceOperation { Instance: null, Member.ContainingType: { } on } => on.TypeArguments.Select(argument => ((ITypeSymbol?)argument, true)),
        _ => [],
    };

    /// <summary>The type of a local, none for a mutable collection, which has an error of its own (<c>VER002</c>).</summary>
    private static IEnumerable<(ITypeSymbol? Type, bool Written)> LocalType(IVariableDeclaratorOperation local) =>
        VerifiableSymbolHelpers.IsMutableCollectionType(local.Symbol.Type, out _) ? [] : [(local.Symbol.Type, !IsVar(local.Syntax))];

    private static bool IsVar(SyntaxNode local) => local switch
    {
        ForEachStatementSyntax loop => loop.Type.IsVar,
        { Parent: VariableDeclarationSyntax declaration } => declaration.Type.IsVar,
        _ => false,
    };

    /// <summary>The type arguments of a call and, for a static method, of the type it is on (<c>Box&lt;object&gt;.Make()</c>).</summary>
    private static IEnumerable<(ITypeSymbol? Type, bool Written)> TypeArgumentsOf(IInvocationOperation call)
    {
        var method = call.TargetMethod.ReducedFrom is null ? call.TargetMethod : call.TargetMethod.ReducedFrom.Construct([.. call.TargetMethod.TypeArguments]);
        var written = call.Syntax is InvocationExpressionSyntax { Expression: var callee } &&
            (callee is GenericNameSyntax || callee is MemberAccessExpressionSyntax { Name: GenericNameSyntax });
        var ofType = method.IsStatic ? method.ContainingType?.TypeArguments ?? [] : ImmutableArray<ITypeSymbol>.Empty;
        return method.TypeArguments.Select(argument => ((ITypeSymbol?)argument, written)).Concat(ofType.Select(argument => ((ITypeSymbol?)argument, true)));
    }

    private static bool IsWritten(IParameterSymbol parameter) =>
        parameter.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is ParameterSyntax { Type: not null });

    /// <summary>
    /// A cast to <see langword="object"/> after which the value's type is still known: the middle of <c>(Payment)(object)cash</c>, where both
    /// ends are of one closed family or are the same type, and the argument of a method that takes an <see langword="object"/>
    /// (<c>a.Equals((object)b)</c>), which becomes one with or without the cast.
    /// </summary>
    private static bool KeepsItsType(IConversionOperation cast) =>
        cast is { Type.SpecialType: SpecialType.System_Object, Operand.Type: { } from } &&
        cast.Parent switch
        {
            IArgumentOperation { Parameter: { } parameter } => parameter.OriginalDefinition.Type.SpecialType == SpecialType.System_Object,
            IConversionOperation { IsImplicit: false, Type: { } to } => SymbolEqualityComparer.Default.Equals(from, to) || AreOfOneFamily(from, to),
            _ => false,
        };

    private static bool AreOfOneFamily(ITypeSymbol from, ITypeSymbol to) =>
        from is INamedTypeSymbol first && to is INamedTypeSymbol second &&
        FamilyOf(first) is { } family && SymbolEqualityComparer.Default.Equals(family, FamilyOf(second));

    private static INamedTypeSymbol? FamilyOf(INamedTypeSymbol type)
    {
        if (ClosedFamily.CasesOf(type).Count > 0)
        {
            return type;
        }

        return type.BaseType is { } family && ClosedFamily.CasesOf(family).Contains(type, SymbolEqualityComparer.Default) ? family : null;
    }

    private static bool IsLimitedToANamedType(ITypeParameterSymbol parameter) =>
        parameter.ConstraintTypes.Any(limit => limit is ITypeParameterSymbol other
            ? IsLimitedToANamedType(other)
            : limit is INamedTypeSymbol named && !IsOpen(named));

    private static bool IsOpen(INamedTypeSymbol type)
    {
        if (type.TypeKind == TypeKind.Interface) return !CheckedInterfaces.Is(type);

        return type.SpecialType is SpecialType.System_Object or SpecialType.System_ValueType or SpecialType.System_Enum
            or SpecialType.System_Delegate or SpecialType.System_MulticastDelegate;
    }

    private static bool IsSequenceInterface(INamedTypeSymbol type) =>
        CheckedCodeRules.FrameworkName(type.OriginalDefinition) is "System.Collections.Generic.IEnumerable<T>" or
            "System.Linq.IOrderedEnumerable<TElement>" or "System.Linq.IGrouping<TKey, TElement>";
}
