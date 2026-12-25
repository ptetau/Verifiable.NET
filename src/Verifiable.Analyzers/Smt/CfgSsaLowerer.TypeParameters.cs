using System.Collections.Generic;
using System.Globalization;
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
    private readonly Dictionary<(ITypeParameterSymbol Open, string Sort), string> _typeParameterUpcasts = [];
    private readonly Dictionary<ITypeParameterSymbol, string> _typeParameterEquality = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<ITypeParameterSymbol, string> _typeParameterNonNullable = [with(SymbolEqualityComparer.Default)];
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

    /// <summary>
    /// Whether the declaration of <paramref name="typeParameter"/> says its values are not null (#268): <c>notnull</c>,
    /// <see langword="class"/>, or a constraint that is a non-nullable reference type (or such a type parameter). Code that uses it
    /// assumes so (a parameter, a field, an element of that type), so each use of the code is checked to give a type
    /// argument that is not nullable (<see cref="CheckTypeArgumentsNotNullable"/>). C# only warns where one is (CS8631, CS8634, CS8714).
    /// </summary>
    private static bool IsNonNullableTypeParameter(ITypeParameterSymbol typeParameter, int depth = 0)
    {
        if (typeParameter.HasNotNullConstraint ||
            typeParameter.HasReferenceTypeConstraint && typeParameter.ReferenceTypeConstraintNullableAnnotation == NullableAnnotation.NotAnnotated)
        {
            return true;
        }

        for (var i = 0; i < typeParameter.ConstraintTypes.Length && depth < 8; i++)
        {
            if (typeParameter.ConstraintNullableAnnotations[i] != NullableAnnotation.NotAnnotated)
            {
                continue;
            }

            var constraint = typeParameter.ConstraintTypes[i];
            if (constraint is ITypeParameterSymbol other ? IsNonNullableTypeParameter(other, depth + 1) : constraint.IsReferenceType)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether a value of <paramref name="type"/>, given as a type argument, can never be null.</summary>
    private static bool IsNeverNullTypeArgument(ITypeSymbol type)
    {
        if (type.NullableAnnotation == NullableAnnotation.Annotated)
        {
            return false;
        }

        if (type is ITypeParameterSymbol typeParameter)
        {
            return typeParameter.HasValueTypeConstraint || typeParameter.HasUnmanagedTypeConstraint || IsNonNullableTypeParameter(typeParameter);
        }

        return type.IsValueType
            ? type.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T
            : type.NullableAnnotation == NullableAnnotation.NotAnnotated;
    }

    /// <summary>
    /// Generic code is proved as if the values of each type parameter whose declaration says they are not null
    /// (<see cref="IsNonNullableTypeParameter"/>) are not null, so no type argument that is nullable, or oblivious, may be
    /// given for one (#268). It is checked here, in the code that gives it, since code of another assembly cannot check its
    /// users, and on two sides so that no kind of operation is missed: every member an operation binds (a method, an
    /// operator, a conversion, a constructor, a property, an indexer, a field, an event: its own type arguments and its
    /// containing types'), and the type of every value the code makes or reads, with the types it is built of. A value of
    /// <c>Holder&lt;Shape?&gt;</c> cannot enter verified code, whichever member of it is used.
    /// </summary>
    private void CheckTypeArgumentsNotNullable(IOperation op)
    {
        CheckTypeNotNullable(op.Type, 0);
        var member = BoundMember(op);
        if (member is null)
        {
            return;
        }

        if (member is IMethodSymbol { IsGenericMethod: true } method)
        {
            CheckEachTypeArgumentNotNullable($"{member.ContainingType?.Name}.{member.Name}", method.OriginalDefinition.TypeParameters, method.TypeArguments);
        }

        CheckTypeNotNullable(member.ContainingType, 0);
        CheckNotForgedByObliviousDeclaration(member);
    }

    /// <summary>
    /// A member declared where nullable annotations are off (<c>#nullable disable</c>, or an assembly built without them)
    /// says nothing of null: <c>T Get&lt;T&gt;() =&gt; default</c>. Used with a type argument that is not nullable
    /// (<c>Get&lt;Shape&gt;()</c>, or <c>Get&lt;T&gt;()</c> in annotated code), C# fills the oblivious <c>T</c> of its
    /// declaration in with the type argument and its annotation, not null, although nothing checked that (ng40, ng46). So
    /// code here would take as not null what such a member gives: its result, an element of it (an
    /// <c>ImmutableList&lt;T&gt;</c>), a value it stores through <see langword="out"/> or <see langword="ref"/>, or one it
    /// hands to a lambda. Such a use is refused, for every kind of member, wherever an oblivious type parameter of its
    /// declaration is filled in with a type that is not nullable (#268). A string is left out: its null is checked where
    /// it is used.
    /// </summary>
    private static void CheckNotForgedByObliviousDeclaration(ISymbol member)
    {
        // A member the compiler makes (a record's `<Clone>$` for `with`) has no annotations of its own; what is read from
        // its result is checked where it is read.
        if (member.IsImplicitlyDeclared)
        {
            return;
        }

        switch (member)
        {
            case IMethodSymbol method when method.OriginalDefinition is { } declared:
                ThrowIfForged(member, declared.ReturnType, method.ReturnType, 0);
                for (var i = 0; i < method.Parameters.Length && i < declared.Parameters.Length; i++)
                {
                    // An argument given by value goes into the member, which may take null; only one that comes back, or
                    // a lambda the member calls, brings a value out of it.
                    var parameter = method.Parameters[i];
                    if (parameter.RefKind != RefKind.None || MentionsDelegate(parameter.Type, 0))
                    {
                        ThrowIfForged(member, declared.Parameters[i].Type, parameter.Type, 0);
                    }
                }

                break;
            case IPropertySymbol property:
                ThrowIfForged(member, property.OriginalDefinition.Type, property.Type, 0);
                break;
            case IFieldSymbol field:
                ThrowIfForged(member, field.OriginalDefinition.Type, field.Type, 0);
                break;
        }
    }

    private static bool MentionsDelegate(ITypeSymbol type, int depth)
    {
        // Past this depth the type is not looked into: it may mention one (#319).
        if (depth > MaxTypeArgumentDepth)
        {
            return true;
        }

        return type switch
        {
            { TypeKind: TypeKind.Delegate } => true,
            IArrayTypeSymbol array => MentionsDelegate(array.ElementType, depth + 1),
            INamedTypeSymbol named => AllTypeArguments(named).Any(argument => MentionsDelegate(argument, depth + 1)),
            _ => false,
        };
    }

    /// <summary>
    /// Refuses the use of <paramref name="member"/> where its declared type <paramref name="declared"/> has an oblivious type
    /// parameter that <paramref name="used"/>, the type as used here, fills in with a type that is not nullable.
    /// </summary>
    private static void ThrowIfForged(ISymbol member, ITypeSymbol declared, ITypeSymbol used, int depth)
    {
        // Past this depth the type is not looked into: a part of it that could be forged is refused, not passed over (#319).
        if (depth > MaxTypeArgumentDepth)
        {
            if (declared is ITypeParameterSymbol or IArrayTypeSymbol or INamedTypeSymbol { IsGenericType: true })
            {
                throw new ContractLoweringException(TooDeepToCheck(member.ContainingType?.Name + "." + member.Name, used));
            }

            return;
        }

        if (declared is ITypeParameterSymbol { NullableAnnotation: NullableAnnotation.None } oblivious)
        {
            if (IsForgedNotNull(used))
            {
                throw new ContractLoweringException(
                    $"'{member.ContainingType?.Name}.{member.Name}' is declared where nullable annotations are off, so the " +
                    $"'{oblivious.Name}' it gives may be null whatever its type says, but here it is a " +
                    $"'{used.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}', which this code takes as not null. " +
                    "Declare it with nullable annotations on (#nullable enable), or give it a nullable type argument.");
            }

            return;
        }

        if (declared is IArrayTypeSymbol declaredArray && used is IArrayTypeSymbol usedArray)
        {
            ThrowIfForged(member, declaredArray.ElementType, usedArray.ElementType, depth + 1);
        }
        else if (declared is INamedTypeSymbol declaredNamed && used is INamedTypeSymbol usedNamed && AllTypeArguments(declaredNamed).Length == AllTypeArguments(usedNamed).Length)
        {
            foreach (var (from, to) in AllTypeArguments(declaredNamed).Zip(AllTypeArguments(usedNamed), (from, to) => (from, to)))
            {
                ThrowIfForged(member, from, to, depth + 1);
            }
        }
    }

    /// <summary>Whether code takes a value of <paramref name="type"/> as not null: a reference type, or a type parameter that may be one, not annotated nullable (a string is checked where it is used).</summary>
    private static bool IsForgedNotNull(ITypeSymbol type) =>
        type.NullableAnnotation == NullableAnnotation.NotAnnotated && type.SpecialType != SpecialType.System_String && !type.IsValueType &&
        type is not ITypeParameterSymbol { HasValueTypeConstraint: true } and not ITypeParameterSymbol { HasUnmanagedTypeConstraint: true };

    /// <summary>The member <paramref name="op"/> binds, if any: a call's, an operator's, a conversion's, a member reference's.</summary>
    private static ISymbol? BoundMember(IOperation op) => op switch
    {
        IInvocationOperation invocation => invocation.TargetMethod,
        IObjectCreationOperation creation => creation.Constructor,
        IMemberReferenceOperation reference => reference.Member,
        IBinaryOperation binary => binary.OperatorMethod,
        IUnaryOperation unary => unary.OperatorMethod,
        IConversionOperation conversion => conversion.OperatorMethod,
        IIncrementOrDecrementOperation increment => increment.OperatorMethod,
        ICompoundAssignmentOperation compound => compound.OperatorMethod,
        _ => null,
    };

    /// <summary>
    /// Refuses <paramref name="type"/> where it, a type it is nested in, or a type it is built of (a type argument, an array's
    /// element type) gives a nullable or oblivious type argument for a type parameter whose values are not null.
    /// </summary>
    private void CheckTypeNotNullable(ITypeSymbol? type, int depth)
    {
        // Past this depth the type is not looked into: type arguments left there are refused, not passed over (#319).
        if (depth > MaxTypeArgumentDepth)
        {
            if (type is IArrayTypeSymbol || IsOrIsInGenericType(type))
            {
                throw new ContractLoweringException(TooDeepToCheck(type!.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat), type));
            }

            return;
        }

        if (type is IArrayTypeSymbol array)
        {
            CheckTypeNotNullable(array.ElementType, depth + 1);
            return;
        }

        for (var named = type as INamedTypeSymbol; named is not null; named = named.ContainingType)
        {
            if (!named.IsGenericType)
            {
                continue;
            }

            CheckEachTypeArgumentNotNullable(named.OriginalDefinition.Name, named.OriginalDefinition.TypeParameters, named.TypeArguments);
            foreach (var argument in named.TypeArguments)
            {
                CheckTypeNotNullable(_types.Resolve(argument), depth + 1);
            }
        }
    }

    /// <summary>
    /// How deep the walks of a type's arguments here go. A type is a finite tree, so this only guards against a runaway
    /// walk; a type nested deeper is refused where something is left to check (#319), not accepted.
    /// </summary>
    internal const int MaxTypeArgumentDepth = 64;

    private static bool IsOrIsInGenericType(ITypeSymbol? type)
    {
        for (var named = type as INamedTypeSymbol; named is not null; named = named.ContainingType)
        {
            if (named.IsGenericType)
            {
                return true;
            }
        }

        return false;
    }

    private static string TooDeepToCheck(string what, ITypeSymbol type) =>
        $"The type arguments of '{type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' (in '{what}') nest more than {MaxTypeArgumentDepth.ToString(CultureInfo.InvariantCulture)} levels deep, and type arguments that deep " +
        "are not checked for a nullable argument given for a type parameter whose values are taken as not null, so the code is refused rather than proved unchecked. Nest the types less deeply.";

    private void CheckEachTypeArgumentNotNullable(string owner, IReadOnlyList<ITypeParameterSymbol> parameters, IReadOnlyList<ITypeSymbol> arguments)
    {
        for (var i = 0; i < parameters.Count && i < arguments.Count; i++)
        {
            // A string's null is checked where it is dereferenced, and a string reaches no type whose null is assumed
            // away (a member read on a value of a type parameter comes from a class constraint), so a nullable string
            // breaks no premise (`Eq(a, b)` where C# infers `string?` from a null test of `a`).
            var argument = _types.Resolve(arguments[i]);
            if (IsNonNullableTypeParameter(parameters[i]) && !IsNeverNullTypeArgument(argument) && argument.SpecialType != SpecialType.System_String)
            {
                throw new ContractLoweringException(
                    $"'{argument.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' may be null, but it is given for the type parameter " +
                    $"'{parameters[i].Name}' of '{owner}', whose constraint says its values are not null, and that code is proved as if they are not. " +
                    "Give a type argument that is not nullable.");
            }
        }
    }

    /// <summary>
    /// Whether the code being lowered may take a value of <paramref name="typeParameter"/> as not null where its type says
    /// so: its declaration says it is never nullable, or it is expanded for a type argument that is not nullable.
    /// </summary>
    private bool TypeParameterIsNonNullable(ITypeParameterSymbol typeParameter)
    {
        var resolved = _types.Resolve(typeParameter);
        return resolved is ITypeParameterSymbol open ? IsNonNullableTypeParameter(open) : IsNeverNullTypeArgument(resolved);
    }

    /// <summary>
    /// The fact that the type argument of <paramref name="typeParameter"/> is not nullable: <see langword="true"/> or <see langword="false"/>
    /// where that is known (<see cref="TypeParameterIsNonNullable"/>, or a nullable type argument), otherwise an unknown
    /// constant, one per type parameter (#268).
    /// </summary>
    private string TypeParameterNonNullableFact(ITypeParameterSymbol typeParameter)
    {
        if (TypeParameterIsNonNullable(typeParameter))
        {
            return "true";
        }

        if (_types.Resolve(typeParameter) is not ITypeParameterSymbol open)
        {
            return "false";
        }

        if (!_typeParameterNonNullable.TryGetValue(open, out var fact))
        {
            fact = $"ver-tp-nonnullable-{_typeParameterNonNullable.Count}-{SmtTypeSystem.SymbolPart(open.Name)}";
            _typeParameterNonNullable[open] = fact;
            DeclareOnce($"(declare-const {fact} Bool)");
        }

        return fact;
    }

    /// <summary>
    /// A value of an open type parameter converted to a class, record or collection type (<c>Shape s = x</c>, with
    /// <c>x</c> a <c>T</c> and <c>T : Shape</c>). The open type's values are terms of a sort of their own, so the converted
    /// value is a function of the value (the same value gives the same one), which is null exactly where the value is (#268).
    /// A conversion to another type that is not modelled the same way is refused. The converted value is not taken as not
    /// null: where it is used, that is a goal, which holds where the value is known not to be (<see cref="CheckReceiverNotNull"/>).
    /// </summary>
    private bool TryLowerTypeParameterUpcast(IConversionOperation conv, SmtTypedTerm inner, ITypeSymbol target, out SmtTypedTerm result)
    {
        var loc = conv.Syntax.GetLocation();
        result = inner;
        if (inner.Type is not ITypeParameterSymbol typeParameter || _types.Resolve(typeParameter) is not ITypeParameterSymbol open ||
            target is ITypeParameterSymbol || target.IsValueType)
        {
            return false;
        }

        var sort = _types.GetSort(target);
        if (string.Equals(sort, _types.GetSort(open), StringComparison.Ordinal))
        {
            return false;
        }

        string targetNull;
        if (_types.TryGetNullTerm(target, out var modelledNull))
        {
            targetNull = modelledNull;
        }
        else if (TryGetCollectionCount(target, out _))
        {
            targetNull = GetOrDeclareNullRefTerm(target);
        }
        else
        {
            throw new ContractLoweringException(
                $"A value of the type parameter '{open.Name}' is converted to '{Shown(target)}' here, which cannot be followed.");
        }

        if (!_typeParameterUpcasts.TryGetValue((open, sort), out var function))
        {
            function = $"ver-tp-as-{_typeParameterUpcasts.Count}-{SmtTypeSystem.SymbolPart(open.Name)}";
            _typeParameterUpcasts[(open, sort)] = function;
            DeclareOnce($"(declare-fun {function} ({_types.GetSort(open)}) {sort})");
        }

        result = new SmtTypedTerm($"({function} {inner.Term})", target);
        AssumeCalleeGuarantee($"(= (= {result.Term} {targetNull}) {TypeParameterNullTest(inner, open)})", PremiseKind.TypeParameterValue,
            $"the '{Shown(target)}' a '{open.Name}' converts to is null where the value is", loc);
        return true;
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
