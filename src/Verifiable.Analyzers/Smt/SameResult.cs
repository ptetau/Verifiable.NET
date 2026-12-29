using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Shared;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// Whether a method always gives the same result for arguments the prover takes as equal, so that one function of the
/// arguments can stand for each call (decision 0017). The prover's values leave some things out: how many zeros a decimal
/// was written with, which object a reference points at. A method that could tell two such values apart is refused.
/// The lists here say what is allowed; anything else is refused.
/// </summary>
internal sealed class SameResult(Compilation compilation, SmtTypeSystem types)
{
    private const string CollectionsNamespace = "System.Collections.Immutable";

    /// <summary>The framework members a method may use, by type. Each depends only on the values the prover sees.</summary>
    private static readonly ImmutableDictionary<string, ImmutableHashSet<string>> AllowedMembers = new Dictionary<string, ImmutableHashSet<string>>(StringComparer.Ordinal)
    {
        [CollectionsNamespace + ".ImmutableArray"] = Names("Create Length get_Item IsEmpty IsDefault IsDefaultOrEmpty Add AddRange Insert SetItem RemoveAt RemoveRange ToImmutableArray"),
        [CollectionsNamespace + ".ImmutableList"] = Names("Create Count get_Item IsEmpty Add AddRange Insert SetItem RemoveAt RemoveRange GetRange ToImmutableList"),
        ["System.Linq.Enumerable"] = Names("Count Any All Sum Min Max First Last Where Select Take Skip"),
        ["System.Math"] = Names("Abs Min Max Sign Floor Ceiling Round Truncate Clamp"),
        ["System.Decimal"] = Names("Round Floor Ceiling Truncate Abs Min Max"),
        ["System.String"] = Names("Length get_Chars IsNullOrEmpty"),
        ["System.Nullable"] = Names("HasValue Value GetValueOrDefault"),
        ["System.DateOnly"] = Names(".ctor Year Month Day DayNumber AddDays AddMonths AddYears"),
        ["System.Int128"] = Names(""),
        ["System.UInt128"] = Names(""),
    }.ToImmutableDictionary(StringComparer.Ordinal);

    /// <summary>Only code of this project is followed, so what another assembly records does not matter.</summary>
    private readonly TrustContext _trust = TrustContext.ForBuild(compilation.Assembly, isRecorded: static (_, _) => false);

    private readonly Dictionary<IMethodSymbol, string?> _reasons = [with(SymbolEqualityComparer.Default)];

    private static ImmutableHashSet<string> Names(string names) => names.Split(' ').ToImmutableHashSet(StringComparer.Ordinal);

    /// <summary>Why no function of the arguments may stand for a call of <paramref name="method"/>, or null when one may.</summary>
    internal string? ReasonAgainst(IMethodSymbol method)
    {
        if (!_reasons.TryGetValue(method, out var reason))
        {
            reason = SignatureReason(method) ?? CodeReason(method);
            _reasons[method] = reason;
        }

        return reason;
    }

    private string? SignatureReason(IMethodSymbol method)
    {
        if (method.IsGenericMethod || method.ContainingType is null or { IsGenericType: true })
        {
            return "it is generic";
        }

        if (method.MethodKind is not (MethodKind.Ordinary or MethodKind.PropertyGet) || method.ReturnsByRef || method.ReturnsByRefReadonly ||
            method.Parameters.Any(p => p.RefKind != RefKind.None))
        {
            return "it is not a plain method or property";
        }

        if (!IsScalar(method.ReturnType))
        {
            return $"its result is '{method.ReturnType.ToDisplayString()}', and only a number, not a floating-point one, or a bool, enum, date or string may be named this way";
        }

        var read = method.Parameters.Select(p => p.Type);
        if (!method.IsStatic) read = read.Append(method.ContainingType);
        return read.FirstOrDefault(t => !IsPlain(t)) is { } type ? $"it reads '{type.ToDisplayString()}', whose value the prover may not see whole" : null;
    }

    /// <summary>Walks the code of the method and of each method it calls.</summary>
    private string? CodeReason(IMethodSymbol start)
    {
        var seen = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        var pending = new Stack<IMethodSymbol>();
        pending.Push(start);
        while (pending.Count > 0)
        {
            var method = Implementation(pending.Pop());
            if (seen.Add(method) && MethodReason(method, pending) is { } reason) return reason;
        }

        return null;
    }

    /// <summary>Why the code of <paramref name="method"/> itself is refused, or null. The methods it calls are added to <paramref name="pending"/>.</summary>
    private string? MethodReason(IMethodSymbol method, Stack<IMethodSymbol> pending)
    {
        if (OwnCode(method) is not { } code)
        {
            return $"it uses '{method.ContainingType?.Name}.{method.Name}', which is not checked code of this project that the prover can follow";
        }

        foreach (var op in code.SelectMany(body => body.DescendantsAndSelf()).Where(op => !CfgSsaLowerer.IsInsideSpecCall(op) && !IsSpecCall(op)))
        {
            var called = CodeRunBy(op).ToList();
            var refused = OperationReason(op) ?? (called.Exists(m => m is null) ? "which runs code that is not known" : null);
            if (refused is not null) return $"'{method.Name}' has '{op.Syntax}', {refused}";

            foreach (var callee in called.OfType<IMethodSymbol>()) pending.Push(callee);
        }

        return null;
    }

    /// <summary>What <paramref name="op"/> runs that must be looked at too: not a local function, which is inside the code already, nor an allowed member of .NET.</summary>
    private static IEnumerable<IMethodSymbol?> CodeRunBy(IOperation op) =>
        // Looping over a list calls only the list's own members, and OperationReason checks what is looped over.
        op is IForEachLoopOperation
            ? []
            : ExecutedCalls.Of(op).Select(c => c.Method).Where(m => m is null || m.MethodKind != MethodKind.LocalFunction && !IsAllowedFrameworkMember(m));

    private static IMethodSymbol Implementation(IMethodSymbol method) =>
        VerifiableSymbolHelpers.PartialImplementation(method.OriginalDefinition) ?? method.OriginalDefinition;

    /// <summary>The code a method runs, or null when it can't be relied on.</summary>
    private List<IOperation>? OwnCode(IMethodSymbol method)
    {
        if (_trust.Classify(method) != TrustClass.ProvedHere || method.IsVirtual || method.IsOverride) return null;
        if (VerifiableSymbolHelpers.HasAttribute(method, VerifiableSymbolHelpers.GhostAttr)) return null;

        var code = new List<IOperation>();
        foreach (var syntax in VerifiableSymbolHelpers.CodeSyntaxReferences(method).Select(r => r.GetSyntax()).Concat(CfgSsaLowerer.InitializersRunBy(method)))
        {
            if (compilation.ContainsSyntaxTree(syntax.SyntaxTree) && compilation.GetSemanticModel(syntax.SyntaxTree).GetOperation(syntax) is { } body)
            {
                code.Add(body);
            }
            else if (!OnlyStores(method, syntax))
            {
                return null;
            }
        }

        return code.Count > 0 || OnlyStores(method, syntax: null) ? code : null;
    }

    /// <summary>Reading or setting a stored property, or making a record from its positional parameters, runs no code of its own.</summary>
    private bool OnlyStores(IMethodSymbol method, SyntaxNode? syntax)
    {
        if (method.IsStatic || method.ContainingType is not { } type || !IsPlain(type)) return false;
        return method.MethodKind == MethodKind.Constructor
            ? method.IsImplicitlyDeclared || syntax is null or TypeDeclarationSyntax { BaseList: null }
            : method.AssociatedSymbol is { } property && type.GetMembers().OfType<IFieldSymbol>().Any(f => SymbolEqualityComparer.Default.Equals(f.AssociatedSymbol, property));
    }

    /// <summary>What <paramref name="op"/> itself does that may tell apart two values the prover takes as equal, or null.</summary>
    private string? OperationReason(IOperation op)
    {
        switch (op)
        {
            case { Kind: OperationKind.None or OperationKind.Invalid }:
                return "which the prover does not know";
            case { Type.SpecialType: SpecialType.System_Double or SpecialType.System_Single }:
                return "which is a floating-point number";
            case IInterpolatedStringOperation text when CfgSsaLowerer.WhyNotOnlyText(text) is null:
                return null;
            case IInterpolatedStringOperation:
            case IDynamicInvocationOperation:
            case IArrayCreationOperation:
            case IAddressOfOperation:
            case IAwaitOperation:
            case ITupleBinaryOperation:
            case IEventReferenceOperation:
            case ITypeOfOperation:
                return "which may give another result for equal values";
            case IFieldReferenceOperation { Field: { IsStatic: true, IsConst: false } field }:
                return IsFrameworkEmpty(field) ? null : "a static field";
            case IBinaryOperation { OperatorKind: BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals } equality:
                return ComparesValues(equality) ? null : "which may compare which object it is";
            case IConversionOperation { Type: { } to, Operand.Type: { } from }:
                return KeepsWhatIsSeen(from, to) ? null : $"which is used as '{to.ToDisplayString()}'";
            case IForEachLoopOperation loop:
                return IsList(WithoutConversions(loop.Collection).Type) ? null : "a loop over something other than an ImmutableArray or ImmutableList";
            case IObjectCreationOperation { Type: { } made }:
                return IsPlain(made) ? null : $"which makes a '{made.ToDisplayString()}'";
            default:
                return null;
        }
    }

    private static IOperation WithoutConversions(IOperation op) => op is IConversionOperation { OperatorMethod: null } conversion ? WithoutConversions(conversion.Operand) : op;

    private static bool IsFrameworkEmpty(IFieldSymbol field) =>
        field is { IsReadOnly: true, Name: "Empty" } && (IsList(field.ContainingType) || field.ContainingType.SpecialType == SpecialType.System_String);

    private static bool ComparesValues(IBinaryOperation equality) =>
        new[] { equality.LeftOperand, equality.RightOperand } is var operands && (operands.Any(IsNull) || operands.All(o => IsScalar(o.Type)));

    private static bool IsNull(IOperation op) => WithoutConversions(op).ConstantValue is { HasValue: true, Value: null };

    /// <summary>A conversion between simple values, to a nullable one, or of a list to the interface a LINQ method takes.</summary>
    private static bool KeepsWhatIsSeen(ITypeSymbol from, ITypeSymbol to)
    {
        if (IsScalar(from) && IsScalar(to)) return true;
        if (SymbolEqualityComparer.Default.Equals(StructuralModel.UnwrapNullable(to), from) || SymbolEqualityComparer.Default.Equals(to, from)) return true;
        return IsList(from) && to is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Collections_Generic_IEnumerable_T };
    }

    private static bool IsAllowedFrameworkMember(IMethodSymbol method)
    {
        var type = method.ContainingType?.OriginalDefinition;
        if (type is null || type.Locations.Any(l => l.IsInSource) ||
            !AllowedMembers.TryGetValue($"{type.ContainingNamespace?.ToDisplayString()}.{type.Name}", out var names))
        {
            return false;
        }

        if (method.Parameters.Select(p => p.Type).Append(method.ReturnType).Any(t => t.SpecialType is SpecialType.System_Double or SpecialType.System_Single))
        {
            return false;
        }

        var isOperator = method.MethodKind is MethodKind.UserDefinedOperator or MethodKind.Conversion or MethodKind.BuiltinOperator && IsScalar(type);
        var name = method.AssociatedSymbol is IPropertySymbol { IsIndexer: false } property ? property.Name : method.Name;
        return isOperator || names.Contains(name);
    }

    private static bool IsSpecCall(IOperation op) =>
        op is IInvocationOperation inv &&
        string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(inv.TargetMethod.ContainingType), VerifiableSymbolHelpers.SpecTypeName, StringComparison.Ordinal);

    private static bool IsList(ITypeSymbol? type) =>
        type is INamedTypeSymbol { Name: "ImmutableArray" or "ImmutableList", TypeArguments.Length: 1 } named &&
        string.Equals(named.ContainingNamespace?.ToDisplayString(), CollectionsNamespace, StringComparison.Ordinal) &&
        !named.Locations.Any(l => l.IsInSource);

    /// <summary>A value with no parts.</summary>
    private static bool IsScalar(ITypeSymbol? type)
    {
        if (type is null) return false;
        type = StructuralModel.UnwrapNullable(type);
        return type.TypeKind == TypeKind.Enum || SimpleTypes.Contains(type.SpecialType) || IsSimpleSystemType(type);
    }

    private static readonly ImmutableHashSet<SpecialType> SimpleTypes =
    [
        SpecialType.System_Boolean, SpecialType.System_Char, SpecialType.System_String, SpecialType.System_Decimal,
        SpecialType.System_SByte, SpecialType.System_Byte, SpecialType.System_Int16, SpecialType.System_UInt16,
        SpecialType.System_Int32, SpecialType.System_UInt32, SpecialType.System_Int64, SpecialType.System_UInt64,
    ];

    private static bool IsSimpleSystemType(ITypeSymbol type) =>
        type is { Name: "Int128" or "UInt128" or "DateOnly", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } &&
        !type.Locations.Any(l => l.IsInSource);

    /// <summary>
    /// A type whose values the prover sees whole: a simple value, a list of plain values, or a sealed record or a struct of this
    /// project whose every field is plain, never changes and is a part of the prover's value.
    /// </summary>
    private bool IsPlain(ITypeSymbol type) => IsPlain(type, [with(SymbolEqualityComparer.Default)]);

    private bool IsPlain(ITypeSymbol type, HashSet<ITypeSymbol> inside)
    {
        type = StructuralModel.UnwrapNullable(type);
        if (IsScalar(type)) return true;
        if (IsList(type)) return IsPlain(((INamedTypeSymbol)type).TypeArguments[0], inside);
        if (!IsClosedSourceType(type) || !types.TryGetComposite(type, out var composite)) return false;
        // The prover's value of a type that holds itself does not have every part.
        if (!inside.Add(type)) return false;

        var plain = type.GetMembers().OfType<IFieldSymbol>().Where(f => !f.IsStatic && !f.IsConst).All(f =>
            f.IsReadOnly && IsPlain(f.Type, inside) &&
            composite!.Fields.Any(part => string.Equals(part.Name, f.AssociatedSymbol?.Name ?? f.Name, StringComparison.Ordinal)));
        inside.Remove(type);
        return plain;
    }

    /// <summary>A sealed record or a struct written in this project: no other type's value can stand in its place.</summary>
    private static bool IsClosedSourceType(ITypeSymbol type) =>
        type is INamedTypeSymbol { IsGenericType: false, IsTupleType: false } && type.Locations.Any(l => l.IsInSource) &&
        type is { TypeKind: TypeKind.Struct } or { IsRecord: true, IsSealed: true, BaseType.SpecialType: SpecialType.System_Object };
}
