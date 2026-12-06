using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// What generic code may know about a value of a type parameter (#228): whether it is null, and, for the instantiations
/// verified code uses, whether two values are equal.
/// </summary>
/// <remarks>
/// Generic code is verified once, a type parameter left open. There, <c>x is null</c> is an unknown predicate of the value
/// (one per type parameter), and <c>EqualityComparer&lt;T&gt;.Default.Equals(a, b)</c> an unknown relation: what is proved
/// for every predicate and relation holds for each type argument whose test is a fixed function of the values. The null
/// test always is (it boxes the value and compares the box with null, running no user code). Equality is only for a type
/// argument whose <c>Equals</c> the model holds (it then never throws and is a fixed function), so every verified call of
/// generic code that compares values of a type parameter must pass such a type argument (<see cref="CheckInstantiationEquality"/>),
/// and a method other assemblies can call may not compare values of an open type parameter, as their calls are not checked.
/// Where generic code is expanded for a known type argument, both tests are that type's own.
/// </remarks>
internal sealed partial class CfgSsaLowerer
{
    private readonly Dictionary<ITypeParameterSymbol, string> _typeParameterNullness = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<ITypeParameterSymbol, string> _typeParameterEquality = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<ISymbol, HashSet<ITypeParameterSymbol>> _comparedTypeParameters = new(SymbolEqualityComparer.Default);

    /// <summary>
    /// <c>value is null</c> for a value whose static type is the type parameter <paramref name="typeParameter"/>.
    /// Expanded for a known type argument, it is that type's own test: never for a value type other than
    /// <c>Nullable&lt;U&gt;</c>, no value for a <c>Nullable&lt;U&gt;</c>, the null reference for a string or a record class.
    /// For a type parameter that stays open, it is an unknown predicate of the value, one per type parameter. A
    /// <c>where T : struct</c> (or <c>unmanaged</c>) type parameter is never null: <c>Nullable&lt;U&gt;</c> does not meet
    /// that constraint. A reference type the model gives no null value is refused.
    /// </summary>
    private string TypeParameterNullTest(SmtTypedTerm value, ITypeParameterSymbol typeParameter)
    {
        var resolved = _types.Resolve(typeParameter);
        if (resolved is ITypeParameterSymbol open)
        {
            if (open.HasValueTypeConstraint || open.HasUnmanagedTypeConstraint)
            {
                return "false";
            }

            return $"({TypeParameterFunction(_typeParameterNullness, open, "isnull", 1)} {value.Term})";
        }

        if (resolved.IsValueType && resolved.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T)
        {
            return "false";
        }

        return NullTest(new SmtTypedTerm(value.Term, resolved));
    }

    /// <summary><see cref="NullTest"/> of a value whose static type, in the code being lowered, is <paramref name="staticType"/>.</summary>
    private string NullTestOf(SmtTypedTerm value, ITypeSymbol? staticType) =>
        staticType is ITypeParameterSymbol typeParameter ? TypeParameterNullTest(value, typeParameter) : NullTest(value);

    /// <summary>
    /// <c>EqualityComparer&lt;T&gt;.Default.Equals(l, r)</c> for a type parameter left open: an unknown relation, one per type
    /// parameter. Refused in a method other assemblies can call (see the remarks of this class).
    /// </summary>
    private string OpenTypeParameterEquals(string l, string r, ITypeParameterSymbol open)
    {
        ThrowIfComparedOutsideTheAssembly(open);
        return $"({TypeParameterFunction(_typeParameterEquality, open, "eq", 2)} {l} {r})";
    }

    private string TypeParameterFunction(Dictionary<ITypeParameterSymbol, string> functions, ITypeParameterSymbol open, string what, int arity)
    {
        if (!functions.TryGetValue(open, out var function))
        {
            function = $"ver-tp-{what}-{functions.Count}-{SmtTypeSystem.SymbolPart(open.Name)}";
            functions[open] = function;
            var sort = _types.GetSort(open);
            DeclareOnce($"(declare-fun {function} ({string.Join(" ", Enumerable.Repeat(sort, arity))}) Bool)");
        }

        return function;
    }

    private void ThrowIfComparedOutsideTheAssembly(ITypeParameterSymbol open)
    {
        if (IsVisibleOutsideTheAssembly(_method))
        {
            throw new ContractLoweringException(
                $"'{_method.Name}' compares values of type parameter '{open.Name}', which is proved only for type arguments whose equality the model holds, " +
                "and other assemblies can call it unchecked; make it internal or private (without [InternalsVisibleTo]), or compare in non-generic code.");
        }
    }

    /// <summary>Whether code of another assembly can call <paramref name="member"/>: public or protected all the way out, or internal with <c>[InternalsVisibleTo]</c>.</summary>
    private static bool IsVisibleOutsideTheAssembly(ISymbol member)
    {
        var internalOnly = false;
        for (var s = member; s is not null and not INamespaceSymbol; s = s.ContainingSymbol)
        {
            switch (s.DeclaredAccessibility)
            {
                case Accessibility.Private:
                    return false;
                case Accessibility.Internal or Accessibility.ProtectedAndInternal:
                    internalOnly = true;
                    break;
            }
        }

        // By name, as the compiler recognizes this attribute (#250): it gives a type of this name the same meaning wherever it is declared.
        return !internalOnly || member.ContainingAssembly?.GetAttributes().Any(a =>
            a.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.InternalsVisibleToAttribute") == true;
    }

    /// <summary>
    /// At a verified use of generic code (a call, a construction, an expansion), each type parameter the code compares
    /// values of (directly or through code it calls) must get a type argument whose equality the model holds, or a type
    /// parameter of the code being verified, which then compares it too (and is checked at its own callers).
    /// </summary>
    private void CheckInstantiationEquality(ISymbol member)
    {
        foreach (var compared in ComparedTypeParameters(member.OriginalDefinition))
        {
            var argument = _types.Resolve(compared);
            if (argument is ITypeParameterSymbol open)
            {
                ThrowIfComparedOutsideTheAssembly(open);
                continue;
            }

            if (EqualityOfTypeArgumentReason(argument) is { } reason)
            {
                throw new ContractLoweringException(
                    $"'{member.Name}' compares values of its type parameter '{compared.Name}', so it is proved only for type arguments whose equality the model holds; " +
                    $"'{argument.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' is not one: {reason}.");
            }
        }
    }

    /// <summary>Why the model does not hold the <c>Equals</c> of <paramref name="type"/>, or null when it does.</summary>
    private string? EqualityOfTypeArgumentReason(ITypeSymbol type)
    {
        if (StructuralModel.UnwrapNullable(type) is ITypeParameterSymbol open)
        {
            return StructuralModel.TypeParameterEqualityReason(open);
        }

        if (InitializerProjection.UsesReferenceEquality(type))
        {
            return _structure.EqualityReason(type, viaOperator: false) ?? StructuralModel.ByReferenceReason(type);
        }

        return _structure.EqualityReason(type, viaOperator: false);
    }

    /// <summary>
    /// The type parameters (of <paramref name="member"/> and of its containing types) whose values its source code compares
    /// with <c>EqualityComparer&lt;T&gt;.Default.Equals</c> or <c>IEquatable&lt;T&gt;.Equals</c>, directly or through members
    /// of this compilation it calls, constructs or reads (a least fixed point, so recursion is followed). Code of another
    /// assembly compares none: it is refused there for members other assemblies can call.
    /// </summary>
    private HashSet<ITypeParameterSymbol> ComparedTypeParameters(ISymbol member)
    {
        if (_comparedTypeParameters.TryGetValue(member, out var known))
        {
            return known;
        }

        // The members reachable from this one that are not decided yet, each with what it compares itself.
        var sets = new Dictionary<ISymbol, HashSet<ITypeParameterSymbol>>(SymbolEqualityComparer.Default);
        var edges = new Dictionary<ISymbol, List<ISymbol>>(SymbolEqualityComparer.Default);
        var pending = new Stack<ISymbol>();
        pending.Push(member);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (sets.ContainsKey(current) || _comparedTypeParameters.ContainsKey(current)) continue;
            var direct = new HashSet<ITypeParameterSymbol>(SymbolEqualityComparer.Default);
            var uses = new List<ISymbol>();
            WalkComparisons(current, direct, uses);
            sets[current] = direct;
            edges[current] = uses;
            foreach (var used in uses) pending.Push(Definition(used));
        }

        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var current in sets.Keys.ToList())
            {
                foreach (var used in edges[current])
                {
                    var definition = Definition(used);
                    var compared = sets.TryGetValue(definition, out var open) ? open : _comparedTypeParameters[definition];
                    foreach (var tp in compared.ToList())
                    {
                        var before = sets[current].Count;
                        AddMentioned(TypeArgumentOf(used, tp), sets[current]);
                        changed |= sets[current].Count != before;
                    }
                }
            }
        }

        foreach (var pair in sets) _comparedTypeParameters[pair.Key] = pair.Value;
        return _comparedTypeParameters[member];
    }

    private static ISymbol Definition(ISymbol used) => (used as IMethodSymbol)?.ReducedFrom?.OriginalDefinition ?? used.OriginalDefinition;

    /// <summary>What the source of <paramref name="member"/> compares itself, and the generic members of this compilation it uses.</summary>
    private void WalkComparisons(ISymbol member, HashSet<ITypeParameterSymbol> direct, List<ISymbol> uses)
    {
        if (!HasTypeParametersInScope(member))
        {
            return;
        }

        // A partial method's comparisons are in its implementing declaration (#252).
        var references = member is IMethodSymbol method ? VerifiableSymbolHelpers.CodeSyntaxReferences(method) : member.DeclaringSyntaxReferences;
        foreach (var reference in references)
        {
            var node = reference.GetSyntax();
            if (!_compilation.ContainsSyntaxTree(node.SyntaxTree))
            {
                continue;
            }

            var model = _compilation.GetSemanticModel(node.SyntaxTree);
            foreach (var root in node.DescendantNodesAndSelf().Select(n => model.GetOperation(n)).Where(o => o is not null && o.Parent is null))
            {
                foreach (var op in root!.DescendantsAndSelf())
                {
                    switch (op)
                    {
                        case IInvocationOperation { TargetMethod: { Name: "Equals", ContainingType: { TypeArguments.Length: 1 } comparer } }
                            when string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(comparer.OriginalDefinition), "System.Collections.Generic.EqualityComparer<T>", StringComparison.Ordinal):
                            AddMentioned(comparer.TypeArguments[0], direct);
                            break;
                        case IInvocationOperation { TargetMethod.Name: "Equals", Instance.Type: ITypeParameterSymbol receiver }:
                            direct.Add(receiver);
                            break;
                        case IInvocationOperation inv:
                            AddUse(inv.TargetMethod, uses);
                            break;
                        case IObjectCreationOperation { Constructor: { } ctor }:
                            AddUse(ctor, uses);
                            break;
                        case IPropertyReferenceOperation { Property: { } prop }:
                            AddUse(prop, uses);
                            if (prop.GetMethod is { } getter) AddUse(getter, uses);
                            break;
                        case IBinaryOperation { OperatorMethod: { } binaryOperator }:
                            AddUse(binaryOperator, uses);
                            break;
                        case IUnaryOperation { OperatorMethod: { } unaryOperator }:
                            AddUse(unaryOperator, uses);
                            break;
                    }
                }
            }
        }
    }

    private void AddUse(ISymbol used, List<ISymbol> uses)
    {
        var definition = Definition(used);
        if (!definition.DeclaringSyntaxReferences.IsDefaultOrEmpty && HasTypeParametersInScope(definition) &&
            _compilation.ContainsSyntaxTree(definition.DeclaringSyntaxReferences[0].SyntaxTree))
        {
            uses.Add(used);
        }
    }

    private static bool HasTypeParametersInScope(ISymbol member)
    {
        if (member is IMethodSymbol { IsGenericMethod: true }) return true;
        for (var t = member.ContainingType; t is not null; t = t.ContainingType)
        {
            if (t.TypeParameters.Length > 0) return true;
        }
        return false;
    }

    /// <summary>The type argument <paramref name="used"/> (a constructed member) gives its definition's type parameter <paramref name="tp"/>.</summary>
    private static ITypeSymbol TypeArgumentOf(ISymbol used, ITypeParameterSymbol tp)
    {
        if (used is IMethodSymbol { IsGenericMethod: true } method)
        {
            var own = (method.ReducedFrom ?? method.OriginalDefinition).TypeParameters;
            for (var i = 0; i < own.Length && i < method.TypeArguments.Length; i++)
            {
                if (SymbolEqualityComparer.Default.Equals(own[i], tp)) return method.TypeArguments[i];
            }
        }

        for (var t = used.ContainingType; t is not null; t = t.ContainingType)
        {
            for (var i = 0; i < t.TypeArguments.Length && i < t.OriginalDefinition.TypeParameters.Length; i++)
            {
                if (SymbolEqualityComparer.Default.Equals(t.OriginalDefinition.TypeParameters[i], tp)) return t.TypeArguments[i];
            }
        }

        return tp;
    }

    private static void AddMentioned(ITypeSymbol type, HashSet<ITypeParameterSymbol> result)
    {
        switch (type)
        {
            case ITypeParameterSymbol tp:
                result.Add(tp);
                break;
            case IArrayTypeSymbol array:
                AddMentioned(array.ElementType, result);
                break;
            case INamedTypeSymbol named:
                foreach (var argument in named.TypeArguments) AddMentioned(argument, result);
                if (named.ContainingType is { } outer) AddMentioned(outer, result);
                break;
        }
    }
}
