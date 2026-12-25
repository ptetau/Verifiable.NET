using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Smt;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

/// <summary>
/// The values that meet an entry fact whoever makes them (#333): what C# or .NET guarantees of a value by its form, or what
/// a proved member is proved to return. Only these let code that is not proved pass a value into proved code without
/// <c>VER008</c>; nothing here is a guess from names or from C#'s own (unchecked) nullable analysis.
/// </summary>
internal static class CertainValues
{
    /// <summary>How many locals deep <see cref="SoleValue"/> follows a value back to where it was made.</summary>
    private const int MaxLocalDepth = 4;

    /// <summary>Whether <paramref name="value"/>, passed where <paramref name="fact"/> is assumed of it, meets it.</summary>
    internal static bool Meets(EntryFact fact, IOperation value) => Holds(fact.Fact, fact.AboutAPart, value, 0);

    /// <summary>
    /// Whether the parts of <paramref name="value"/> that <paramref name="target"/> says are not null are not (#417): its
    /// type says so, through every local, arm and element it is made of, down to a checked construction or a checked
    /// member's result. What is not known is not certain.
    /// </summary>
    internal static bool PartsCertain(IOperation value, ITypeSymbol target) => PartsHold(value, target, 0);

    /// <summary>
    /// Whether the type of <paramref name="value"/>, or of a value it is made of, allows null in a part that
    /// <paramref name="target"/> says is not null. For a receiver, which is trusted like any other unless its type shows it.
    /// </summary>
    internal static bool PartsWidened(IOperation value, ITypeSymbol target) => Widened(value, target, 0);

    private static bool Widened(IOperation value, ITypeSymbol target, int depth)
    {
        if (depth > MaxLocalDepth * 2 || value.ConstantValue.HasValue)
        {
            return false;
        }

        if (value.Type is { } type && NullableParts.PartsAllowMore(type, target, 0))
        {
            return true;
        }

        bool From(IOperation part) => Widened(part, target, depth + 1);
        return SoleValue(value) is { } initial ? From(initial) : value switch
        {
            IConversionOperation { Conversion.IsUserDefined: false } conversion => From(conversion.Operand),
            IParenthesizedOperation parenthesized => From(parenthesized.Operand),
            IConditionalOperation { WhenFalse: { } whenFalse } conditional => From(conditional.WhenTrue) || From(whenFalse),
            ICoalesceOperation coalesce => From(coalesce.Value) || From(coalesce.WhenNull),
            ISwitchExpressionOperation choice => choice.Arms.Any(a => From(a.Value)),
            IWithOperation with => From(with.Operand),
            _ => false,
        };
    }

    private static bool PartsHold(IOperation value, ITypeSymbol target, int depth)
    {
        if (!NullableParts.Claims(target, 0) || value.ConstantValue.HasValue)
        {
            return true;
        }

        if (depth > MaxLocalDepth * 2 || value.Type is { } type && NullableParts.PartsAllowMore(type, target, 0))
        {
            return false;
        }

        if (SoleValue(value) is { } initial)
        {
            return PartsHold(initial, target, depth + 1);
        }

        bool Holds(IOperation part) => PartsHold(part, target, depth + 1);
        return value switch
        {
            IConversionOperation { Conversion.IsUserDefined: false } conversion => Holds(conversion.Operand),
            IParenthesizedOperation parenthesized => Holds(parenthesized.Operand),
            IConditionalOperation { WhenFalse: { } whenFalse } conditional => Holds(conditional.WhenTrue) && Holds(whenFalse),
            ICoalesceOperation coalesce => Holds(coalesce.Value) && Holds(coalesce.WhenNull),
            ISwitchExpressionOperation choice => choice.Arms.All(a => Holds(a.Value)),
            // The setters a `with` runs are crossings of their own.
            IWithOperation with => Holds(with.Operand),
            _ => IsMadeWithParts(value, target, depth),
        };
    }

    private static bool IsMadeWithParts(IOperation value, ITypeSymbol target, int depth) => value switch
    {
        IThrowOperation or IDefaultValueOperation or IAnonymousFunctionOperation or IDelegateCreationOperation => true,
        IInstanceReferenceOperation => true,
        IObjectCreationOperation creation => ArgumentsHold(creation.Arguments, depth),
        ITupleOperation tuple => target is INamedTypeSymbol { IsTupleType: true } expected && expected.TupleElements.Length == tuple.Elements.Length &&
                                 tuple.Elements.Zip(expected.TupleElements, (e, t) => ElementHolds(e, t.Type, depth + 1)).All(held => held),
        ICollectionExpressionOperation collection => target is INamedTypeSymbol { TypeArguments.Length: 1 } items &&
                                                     collection.Elements.All(e => e is not ISpreadOperation && ElementHolds(e, items.TypeArguments[0], depth + 1)),
        // .NET gives back what it is given.
        IInvocationOperation invocation => IsCheckedResult(invocation.TargetMethod, exactly: !invocation.IsVirtual) ||
                                           IsModelled(invocation) && ArgumentsHold(invocation.Arguments, depth),
        IFieldReferenceOperation { Field: var field } => IsFrameworkField(field),
        IPropertyReferenceOperation { Property.GetMethod: { } getter } property =>
            IsCheckedResult(getter, exactly: false) && (property.Instance is not { } receiver || PartsHold(receiver, receiver.Type!, depth + 1)),
        _ => false,
    };

    private static bool ElementHolds(IOperation element, ITypeSymbol expected, int depth) =>
        (!CageEntryContract.IsNonNull(expected, expected) || IsStatedNotNull(element)) && PartsHold(element, expected, depth);

    /// <summary>
    /// Whether <paramref name="value"/> is certainly not null, or C# knows it is not: not after <c>!</c>, and not from where
    /// nullable annotations are off, which say nothing (#364).
    /// </summary>
    internal static bool IsStatedNotNull(IOperation value)
    {
        var op = Strip(value);
        if (IsNotNull(op, 0))
        {
            return true;
        }

        if (SoleValue(op) is { } initial)
        {
            return IsStatedNotNull(initial);
        }

        var syntax = op.Syntax;
        while (syntax is PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression } or ParenthesizedExpressionSyntax)
        {
            syntax = syntax is PostfixUnaryExpressionSyntax suppressed ? suppressed.Operand : ((ParenthesizedExpressionSyntax)syntax).Expression;
        }

        // Where nothing was analysed (nullable off), what the value's type was declared as still counts.
        var known = op.SemanticModel?.GetTypeInfo(syntax).Nullability;
        return known?.Annotation switch
        {
            Microsoft.CodeAnalysis.NullableAnnotation.NotAnnotated => known.Value.FlowState == NullableFlowState.NotNull,
            Microsoft.CodeAnalysis.NullableAnnotation.None => op.Type?.NullableAnnotation == Microsoft.CodeAnalysis.NullableAnnotation.NotAnnotated,
            _ => false,
        };
    }

    private static bool IsModelled(IInvocationOperation invocation) =>
        invocation.SemanticModel is { } model &&
        TrustContext.ForBuild(model.Compilation.Assembly, isRecorded: static (_, _) => false).Classify(invocation.TargetMethod) == TrustClass.ModelledFramework;

    private static bool IsFrameworkField(IFieldSymbol field) => Bcl.BclTrust.IsFrameworkMember(field);

    private static bool ArgumentsHold(ImmutableArray<IArgumentOperation> arguments, int depth) =>
        arguments.All(a => a.Parameter is { } parameter && ArgumentHolds(a, parameter, depth + 1));

    /// <summary>A value of a type parameter is taken as not null like an element of a tuple (#364).</summary>
    private static bool ArgumentHolds(IArgumentOperation argument, IParameterSymbol parameter, int depth)
    {
        var taken = argument.SemanticModel is { } model ? NullableParts.Taken(parameter, model.Compilation) : parameter.Type;
        var declared = parameter.OriginalDefinition.Type;
        return declared is ITypeParameterSymbol
            ? ElementHolds(argument.Value, taken, depth)
            : PartsHold(argument.Value, taken, depth);
    }

    private static bool Holds(CageEntryFact fact, bool aboutAPart, IOperation value, int depth)
    {
        var op = Strip(value);
        if (depth < MaxLocalDepth && SoleValue(op) is { } initial)
        {
            return Holds(fact, aboutAPart, initial, depth + 1);
        }

        if (aboutAPart)
        {
            return IsCheckedConstruction(op);
        }

        return fact switch
        {
            CageEntryFact.NonNull => IsNotNull(op, depth),
            CageEntryFact.ClosedEnum => IsDeclaredMember(op),
            CageEntryFact.NonDefaultArray => IsNonDefaultArray(op),
            CageEntryFact.TypeRule or CageEntryFact.Invariant => IsCheckedConstruction(op),
            _ => false,
        };
    }

    /// <summary>
    /// A value an explicit constructor of a type made only by checked code has just made
    /// (<see cref="CageEntryContract.IsMadeByCheckedCode"/>): the constructor call is itself a crossing, so the value keeps
    /// its own rules and its parts'. A type alias's constructor counts only when it is the generator's, which checks
    /// <c>IsValid</c>. An implicit parameterless constructor makes a <see langword="default"/>, which counts as nothing.
    /// </summary>
    private static bool IsCheckedConstruction(IOperation op)
    {
        if (op is not IObjectCreationOperation { Constructor: { IsImplicitlyDeclared: false } constructor, Type: { } type } ||
            !CageEntryContract.IsMadeByCheckedCode(type) || !KeepsMemberFacts((IObjectCreationOperation)op))
        {
            return false;
        }

        return !SmtTypeSystem.TryGetConstrainedUnderlying(type, out _) || VerifiableSymbolHelpers.IsGeneratedConstrainedMember(constructor);
    }

    /// <summary>
    /// Whether what this unproved code passes into a construction keeps the <c>[NonDefault]</c> members of the value (#364):
    /// the constructor takes its parameters as they come, so each argument or initializer that becomes such a member, or a
    /// part that has one, must itself be certain.
    /// </summary>
    private static bool KeepsMemberFacts(IObjectCreationOperation creation) =>
        creation.Arguments.All(a => KeepsMemberFact(creation.Type!, a.Parameter?.Name, a.Value)) &&
        (creation.Initializer?.Initializers.OfType<ISimpleAssignmentOperation>().All(a =>
            KeepsMemberFact(creation.Type!, (a.Target as IMemberReferenceOperation)?.Member.Name, a.Value)) ?? true);

    /// <summary>
    /// Whether <paramref name="value"/>, which becomes the member of <paramref name="owner"/> named <paramref name="name"/> (a
    /// constructor parameter names it in any case), keeps what is assumed of it. A parameter that no member is named for is
    /// left to the constructor's own proof.
    /// </summary>
    private static bool KeepsMemberFact(ITypeSymbol owner, string? name, IOperation value)
    {
        if (value.Type is { } type && VerifiableSymbolHelpers.IsImmutableArrayType(type))
        {
            return !owner.GetMembers().Any(m => !m.IsStatic && string.Equals(m.Name, name, System.StringComparison.OrdinalIgnoreCase) &&
                                                VerifiableSymbolHelpers.IsNonDefaultMember(m, owner as INamedTypeSymbol, globalNonDefault: false)) ||
                   Holds(CageEntryFact.NonDefaultArray, aboutAPart: false, value, 0);
        }

        return value.Type is not { IsValueType: true } part || !SmtTypeSystem.HasAnyNonDefaultImmutableArray(part, globalNonDefault: false) ||
               Holds(CageEntryFact.NonDefaultArray, aboutAPart: true, value, 0);
    }

    /// <summary>
    /// The value a local always holds where it is read: a local declared with an initializer that nothing else writes, of a
    /// type whose value cannot change in place (a reference, an enum, a <see langword="readonly"/> struct). It is never
    /// assigned again, passed by <see langword="ref"/>, <see langword="out"/> or <see langword="in"/>, deconstructed into,
    /// or referred to by <see langword="ref"/> or address, anywhere in the member, its lambdas and its local functions.
    /// </summary>
    private static IOperation? SoleValue(IOperation op)
    {
        if (op is not ILocalReferenceOperation { Local: { RefKind: RefKind.None, IsConst: false } local } || !IsUnchangedInPlace(local.Type))
        {
            return null;
        }

        var root = op;
        while (root.Parent is not null)
        {
            root = root.Parent;
        }

        if (root is not IMethodBodyBaseOperation)
        {
            return null;
        }

        IOperation? initial = null;
        foreach (var node in root.Descendants())
        {
            if (node is IVariableDeclaratorOperation declarator && SymbolEqualityComparer.Default.Equals(declarator.Symbol, local))
            {
                if (initial is not null || declarator.GetVariableInitializer() is not { Value: var value })
                {
                    return null;
                }

                initial = value;
            }
            else if (node is ILocalReferenceOperation reference && SymbolEqualityComparer.Default.Equals(reference.Local, local) && MayChange(reference))
            {
                return null;
            }
        }

        return initial;
    }

    private static bool IsUnchangedInPlace(ITypeSymbol type) => type switch
    {
        ITypeParameterSymbol => false,
        { IsReferenceType: true } => true,
        { TypeKind: TypeKind.Enum } => true,
        _ => type.IsValueType && type.IsReadOnly,
    };

    /// <summary>Whether a use of a local may write it, or let other code write it.</summary>
    private static bool MayChange(ILocalReferenceOperation reference)
    {
        if (reference.IsDeclaration || reference.Syntax.Parent is RefExpressionSyntax or MakeRefExpressionSyntax)
        {
            return true;
        }

        return reference.Parent switch
        {
            IAssignmentOperation assignment => ReferenceEquals(assignment.Target, reference) ||
                                               (assignment is ISimpleAssignmentOperation { IsRef: true } && ReferenceEquals(assignment.Value, reference)),
            IIncrementOrDecrementOperation or IAddressOfOperation or IDeclarationExpressionOperation => true,
            IArgumentOperation argument => argument.Parameter is not { RefKind: RefKind.None },
            ITupleOperation tuple => IsDeconstructionTarget(tuple),
            _ => false,
        };
    }

    private static bool IsDeconstructionTarget(ITupleOperation tuple)
    {
        IOperation top = tuple;
        while (top.Parent is ITupleOperation outer)
        {
            top = outer;
        }

        return top.Parent is IDeconstructionAssignmentOperation deconstruction && ReferenceEquals(deconstruction.Target, top);
    }

    /// <summary>The value under the implicit conversions C# adds that keep it (not a user-defined one, which is a call).</summary>
    private static IOperation Strip(IOperation op)
    {
        while (op is IConversionOperation { IsImplicit: true, Conversion.IsUserDefined: false } or IParenthesizedOperation)
        {
            op = op is IConversionOperation conversion ? conversion.Operand : ((IParenthesizedOperation)op).Operand;
        }

        return op;
    }

    /// <summary>
    /// A value that is never null: a constant that is not null, anything <see langword="new"/> makes, a lambda, a string built by
    /// interpolation or <c>+</c>, <see langword="this"/>, <see langword="typeof"/>, <see langword="nameof"/>, a <see langword="throw"/>, a <c>??</c> or <c>?:</c> of such
    /// values, and what a proved member returns where its return type is not nullable (#250 proves that at its exits).
    /// </summary>
    private static bool IsNotNull(IOperation op, int depth)
    {
        if (op.ConstantValue is { HasValue: true, Value: not null })
        {
            return true;
        }

        return op switch
        {
            // `new int?()` is null.
            IObjectCreationOperation { Type.OriginalDefinition.SpecialType: not SpecialType.System_Nullable_T } => true,
            IAnonymousObjectCreationOperation => true,
            IArrayCreationOperation => true,
            IDelegateCreationOperation => true,
            IAnonymousFunctionOperation => true,
            IInterpolatedStringOperation => true,
            ITypeOfOperation => true,
            INameOfOperation => true,
            IThrowOperation => true,
            // `new T()` is null when T is a Nullable<U>, unless T is known to be a class.
            ITypeParameterObjectCreationOperation { Type: ITypeParameterSymbol { HasReferenceTypeConstraint: true } } => true,
            ICollectionExpressionOperation => true,
            IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance } => true,
            IBinaryOperation { OperatorKind: BinaryOperatorKind.Add, OperatorMethod: null, Type.SpecialType: SpecialType.System_String } => true,
            ICoalesceOperation coalesce => Holds(CageEntryFact.NonNull, aboutAPart: false, coalesce.WhenNull, depth),
            IConditionalOperation { WhenFalse: { } whenFalse } conditional =>
                Holds(CageEntryFact.NonNull, aboutAPart: false, conditional.WhenTrue, depth) && Holds(CageEntryFact.NonNull, aboutAPart: false, whenFalse, depth),
            IInvocationOperation invocation => ReturnsProvedNonNull(invocation.TargetMethod, exactly: !invocation.IsVirtual),
            IPropertyReferenceOperation { Property.GetMethod: { } getter } property =>
                ReturnsProvedNonNull(getter, exactly: false) || ReadsCheckedPart(getter, property.Instance, depth),
            _ => false,
        };
    }

    /// <summary>
    /// Whether <paramref name="method"/> is proved to return a value that is not null: a proved, synchronous member with a
    /// non-nullable reference return type whose body is checked (not a <c>[PureAxiom]</c>, <see langword="extern"/> or abstract one), that is
    /// the member that runs. The return type is read from the member's definition, so a type parameter that a call fills
    /// with a class does not count. Its proof assumed its own entry facts, which the call, a crossing, is checked for.
    /// </summary>
    private static bool ReturnsProvedNonNull(IMethodSymbol method, bool exactly)
    {
        return IsCheckedResult(method, exactly) &&
               (method.ReducedFrom ?? method).OriginalDefinition.ReturnType is { IsReferenceType: true, NullableAnnotation: NullableAnnotation.NotAnnotated } and not ITypeParameterSymbol;
    }

    /// <summary>Whether what <paramref name="method"/> returns was proved where it returns it.</summary>
    private static bool IsCheckedResult(IMethodSymbol method, bool exactly)
    {
        // Only a call that is checked for its entry facts where it is made: one whose proof relies on them. A member
        // exempt from that (an auto-property getter, ...) returns what its receiver holds, which may be a default.
        if (!CageEntryContract.ProofReliesOnEntry(method) || (!exactly && CfgSsaLowerer.IsOverridable(method)))
        {
            return false;
        }

        if (method is not { IsAsync: false, ReturnsByRef: false, ReturnsByRefReadonly: false, IsExtern: false, IsAbstract: false })
        {
            return false;
        }

        return !VerifiableSymbolHelpers.HasAttribute(method, VerifiableSymbolHelpers.PureAxiomAttr) &&
               !VerifiableSymbolHelpers.IsExemptGeneratedCode(method);
    }

    /// <summary>
    /// An auto-property read of a receiver that an explicit constructor of a type made only by checked code has just made
    /// (<see cref="IsCheckedConstruction"/>, through a local that holds it): the parts of such a value keep their rules, so
    /// a part whose type says it is not null is not. Never a value whose receiver may be a <see langword="default"/>.
    /// </summary>
    private static bool ReadsCheckedPart(IMethodSymbol getter, IOperation? receiver, int depth)
    {
        if (receiver is null || !StorageAnalysis.IsAutoGetter(getter) || getter.AssociatedSymbol is not IPropertySymbol property)
        {
            return false;
        }

        return CageEntryContract.IsNonNull(property.Type, property.OriginalDefinition.Type) &&
               Holds(CageEntryFact.NonNull, aboutAPart: true, receiver, depth);
    }

    /// <summary>A constant that is one of its enum's declared members, or a <c>?:</c> of such constants.</summary>
    private static bool IsDeclaredMember(IOperation op)
    {
        if (op is IConditionalOperation { WhenFalse: { } whenFalse } conditional)
        {
            return IsDeclaredMember(conditional.WhenTrue) && IsDeclaredMember(whenFalse);
        }

        return op.ConstantValue is { HasValue: true, Value: { } value } &&
               op.Type is { TypeKind: TypeKind.Enum } enumType &&
               CageEntryContract.ClosedEnumValues(enumType, closedEnums: true) is { } values &&
               values.Contains(CfgSsaLowerer.ConvertToBigInteger(value));
    }

    /// <summary>
    /// An <c>ImmutableArray&lt;T&gt;</c> that is not <see langword="default"/>: a collection expression (built by
    /// <c>ImmutableArray.Create(ReadOnlySpan)</c>), <c>ImmutableArray&lt;T&gt;.Empty</c>, or what .NET returns from
    /// <c>ImmutableArray.Create</c> of items, an array or a span, <c>ToImmutableArray</c> of a builder or a span, and a
    /// builder's <c>ToImmutable</c>, <c>MoveToImmutable</c> and <c>DrainToImmutable</c>, each of which makes a new array or
    /// returns <c>Empty</c>. Not <c>ToImmutableArray</c> of an <c>IEnumerable&lt;T&gt;</c>, which returns a boxed
    /// <c>ImmutableArray&lt;T&gt;</c> as it is, default too (#359 review), nor an overload that takes an <c>ImmutableArray&lt;T&gt;</c>
    /// or an <c>IEnumerable&lt;T&gt;</c> (<c>CreateRange</c>).
    /// </summary>
    private static bool IsNonDefaultArray(IOperation op)
    {
        switch (op)
        {
            case ICollectionExpressionOperation:
                return true;
            case IFieldReferenceOperation { Field: { IsStatic: true, Name: "Empty" } field }:
                return VerifiableSymbolHelpers.IsImmutableArrayType(field.ContainingType) && IsFrameworkField(field);
            case IInvocationOperation { TargetMethod: var method } when Bcl.BclTrust.IsFrameworkMember(method):
                var definition = (method.ReducedFrom ?? method).OriginalDefinition;
                return IsArrayFactory(definition) || IsBuilderResult(definition.ContainingType, definition.Name);
            default:
                return false;
        }
    }

    /// <summary>
    /// <c>ImmutableArray.Create</c> with no argument, items, an array or a span, and <c>ToImmutableArray</c> of a builder or a
    /// span: every parameter is an item, an array, a span, a builder or an index.
    /// </summary>
    private static bool IsArrayFactory(IMethodSymbol method)
    {
        if (method.ContainingType is not { Name: "ImmutableArray", IsGenericType: false } || method.Name is not ("Create" or "ToImmutableArray"))
        {
            return false;
        }

        var item = method.TypeParameters.FirstOrDefault();
        return item is not null && method.Parameters.All(p => IsSafeFactoryInput(p.Type, item, method.Name == "ToImmutableArray"));
    }

    private static bool IsSafeFactoryInput(ITypeSymbol type, ITypeParameterSymbol item, bool toImmutable)
    {
        if (type is IArrayTypeSymbol { ElementType: ITypeParameterSymbol element })
        {
            return !toImmutable && SymbolEqualityComparer.Default.Equals(element, item);
        }

        if (type is INamedTypeSymbol { Name: "Builder", ContainingType: { } array } && VerifiableSymbolHelpers.IsImmutableArrayType(array))
        {
            return SymbolEqualityComparer.Default.Equals(array.TypeArguments[0], item);
        }

        if (type is INamedTypeSymbol { IsGenericType: true } named && named.TypeArguments.Length == 1 &&
            SymbolEqualityComparer.Default.Equals(named.TypeArguments[0], item))
        {
            return named.OriginalDefinition.ToDisplayString() is "System.ReadOnlySpan<T>" or "System.Span<T>";
        }

        return !toImmutable && (SymbolEqualityComparer.Default.Equals(type, item) || type.SpecialType == SpecialType.System_Int32);
    }

    /// <summary>An <c>ImmutableArray&lt;T&gt;.Builder</c>'s <c>ToImmutable</c>, <c>MoveToImmutable</c> and <c>DrainToImmutable</c>.</summary>
    private static bool IsBuilderResult(INamedTypeSymbol type, string name) =>
        type.Name == "Builder" && VerifiableSymbolHelpers.IsImmutableArrayType(type.ContainingType) &&
        name is "ToImmutable" or "MoveToImmutable" or "DrainToImmutable";
}
