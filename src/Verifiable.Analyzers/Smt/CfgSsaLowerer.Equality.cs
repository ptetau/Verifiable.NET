using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// Equality and object construction: where C# runs user code (a declared <c>Equals</c>, an <c>operator ==</c>, a
/// constructor body, a property initializer) the SMT model must either run that code too or refuse the program.
/// </summary>
/// <remarks>
/// Structural SMT equality is only right for types whose C# equality is also structural: positional records,
/// tuples, primitives. A user-declared <c>Equals</c>/<c>operator ==</c> on a [Verifiable] type is modeled as a call
/// to that method (its contract, or its body when it is a single expression). Anything else that C# compares
/// differently from the SMT datatype (<c>ImmutableArray</c> compares array references, a class compares references,
/// a type with an unverified <c>Equals</c>) is rejected with VER101. <c>DateTimeOffset</c> compares its UTC instant
/// only, also inside a record or a tuple.
/// </remarks>
internal sealed partial class CfgSsaLowerer
{
    /// <summary>
    /// Handles <c>==</c> and <c>!=</c> that run user code: a user-declared operator, or a record struct whose
    /// <c>Equals(T)</c> is user-declared. Returns false when the ordinary lowering applies.
    /// </summary>
    private bool TryLowerUserEquality(
        IBinaryOperation bin,
        SmtTypedTerm lhs,
        SmtTypedTerm rhs,
        string gamma,
        bool emitObligations,
        int inlineDepth,
        out SmtTypedTerm result)
    {
        result = default!;
        var negate = bin.OperatorKind == BinaryOperatorKind.NotEquals;
        var op = bin.OperatorMethod;
        var boolType = _compilation.GetSpecialType(SpecialType.System_Boolean);

        if (_extensionalCollectionEquality && TryExtensionalCollectionEquality(lhs, rhs, UnwrapOperandType(bin.LeftOperand), UnwrapOperandType(bin.RightOperand), out var sameItems))
        {
            // The one-answer probe compares two results of a collection type by their items (#202, OneAnswerCheck).
            result = new SmtTypedTerm(negate ? $"(not {sameItems})" : sameItems, boolType);
            return true;
        }

        if (op is not null && IsUserDeclaredOperator(op))
        {
            // A constrained struct's hand-written operator is no exception (#318): the generator writes no == or !=.
            // The verdict says whether the type's == is verified code; the call site runs the operator it binds to.
            var opVerdict = _structure.Classify(op.ContainingType).EquateViaOperator;
            if (!opVerdict.Conditional || !VerifiableSymbolHelpers.IsTrustedPureMethod(op))
            {
                throw new ContractLoweringException(
                    $"Equality on '{op.ContainingType.Name}' cannot be modeled: {opVerdict.Reason ?? $"its operator '{(negate ? "!=" : "==")}' is not [Verifiable], so its body is not proved"}.");
            }
            result = CallEqualityMethod(op, null, lhs, rhs, gamma, bin.Syntax.GetLocation(), emitObligations, inlineDepth);
            return true;
        }

        var type = UnwrapNullable(lhs.Type);
        if (type is INamedTypeSymbol { IsRecord: true } record && FindUserEquals(record) is { } userEquals)
        {
            // A record struct's == is its Equals; a record class's also compares references first (see StructuralModel).
            var eqVerdict = _structure.Classify(record).EquateViaOperator;
            if (!eqVerdict.Conditional || bin.IsLifted || !SymbolEqualityComparer.Default.Equals(UnwrapNullable(rhs.Type), type))
            {
                throw new ContractLoweringException($"Equality on '{record.Name}' cannot be modeled: {eqVerdict.Reason ?? "its Equals is user code"}.");
            }
            result = CallEqualityMethod(userEquals, lhs, lhs, rhs, gamma, bin.Syntax.GetLocation(), emitObligations, inlineDepth);
            if (negate)
            {
                result = new SmtTypedTerm($"(not {result.Term})", boolType);
            }
            return true;
        }

        if (op is null && ReferenceComparedOperand(bin) is { } byReference)
        {
            var other = SymbolEqualityComparer.Default.Equals(byReference, UnwrapOperandType(bin.LeftOperand)) ? bin.RightOperand : bin.LeftOperand;
            var value = ReferenceEquals(other, bin.RightOperand) ? lhs : rhs;
            if (IsNullLiteralOperand(other) && _types.TryGetNullTerm(byReference, out var nullTerm))
            {
                // `x == null` on a class asks whether the reference is null: exactly the modelled null.
                var test = $"(= {value.Term} {nullTerm})";
                result = new SmtTypedTerm(negate ? $"(not {test})" : test, boolType);
                return true;
            }
            throw new ContractLoweringException(
                $"Equality on '{byReference.Name}' cannot be modeled: {_structure.Classify(byReference).EquateViaOperator.Reason ?? StructuralModel.ByReferenceReason(byReference)}.");
        }

        if (type is INamedTypeSymbol { IsRecord: true, TypeKind: TypeKind.Class } nullComparedRecord &&
            IsNullLiteralOperand(bin.LeftOperand) != IsNullLiteralOperand(bin.RightOperand) &&
            _types.TryGetNullTerm(nullComparedRecord, out var recordNull))
        {
            // A record class's synthesized == tests references first, and its Equals is false for null: `r == null` asks
            // whether r is null, whatever its fields are (#203: a field of a type parameter, whose equality is unknown,
            // plays no part).
            var compared = IsNullLiteralOperand(bin.LeftOperand) ? rhs : lhs;
            var nullTest = $"(= {compared.Term} {recordNull})";
            result = new SmtTypedTerm(negate ? $"(not {nullTest})" : nullTest, boolType);
            return true;
        }

        if (type is INamedTypeSymbol unsealedRecord && UnsealedRecordEqualityReason(unsealedRecord) is not null &&
            (IsNullLiteralOperand(bin.LeftOperand) || IsNullLiteralOperand(bin.RightOperand)))
        {
            // The synthesized operator tests references first, so comparing with null never reaches Equals, and the
            // runtime type that makes equality on an unsealed record unmodeled (#119) plays no part.
            var (lNull, rNull, _) = _translator.UnifyForComparison(lhs, rhs);
            var test = SymbolEqualityComparer.Default.Equals(lhs.Type, rhs.Type) ? EqualityTerm(lNull, rNull, lhs.Type) : $"(= {lNull} {rNull})";
            result = new SmtTypedTerm(negate ? $"(not {test})" : test, boolType);
            return true;
        }

        if (IsDefaultOperand(bin.LeftOperand) != IsDefaultOperand(bin.RightOperand) &&
            UnwrapNullable(lhs.Type) is INamedTypeSymbol { OriginalDefinition: { } arrDef } arrType &&
            string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(arrDef), "System.Collections.Immutable.ImmutableArray<T>", StringComparison.Ordinal) &&
            _types.TryGetSequenceInfo(arrType, out _, out var seqId, out _, out _) &&
            !_types.TryGetNullableInfo(lhs.Type, out _, out _, out _) && !_types.TryGetNullableInfo(rhs.Type, out _, out _, out _))
        {
            // `array == default` asks whether the underlying array is null: exactly the modeled default flag.
            var other = IsDefaultOperand(bin.LeftOperand) ? rhs : lhs;
            var test = $"(seq_is_default_{seqId} {other.Term})";
            result = new SmtTypedTerm(negate ? $"(not {test})" : test, boolType);
            return true;
        }

        return false;
    }

    /// <summary>The static type of <paramref name="operand"/> before the implicit conversions C# adds (to <c>object</c> for a class's <c>==</c>).</summary>
    private static ITypeSymbol? UnwrapOperandType(IOperation operand)
    {
        while (operand is IConversionOperation { IsImplicit: true } conv)
        {
            operand = conv.Operand;
        }
        return operand.Type;
    }

    /// <summary>
    /// For <c>==</c>/<c>!=</c> bound to the built-in reference comparison: the class of this program on either side, seen
    /// before its conversion to <c>object</c>, so that a refusal names it; null when neither side is one.
    /// </summary>
    private static INamedTypeSymbol? ReferenceComparedOperand(IBinaryOperation bin)
    {
        foreach (var side in new[] { bin.LeftOperand, bin.RightOperand })
        {
            if (UnwrapOperandType(side) is INamedTypeSymbol named && !IsFrameworkType(named) &&
                InitializerProjection.UsesReferenceEquality(named))
            {
                return named;
            }
        }
        return null;
    }

    private static bool IsDefaultOperand(IOperation operand)
    {
        while (operand is IConversionOperation { IsImplicit: true } conv)
        {
            operand = conv.Operand;
        }
        return operand is IDefaultValueOperation;
    }

    private static bool IsNullLiteralOperand(IOperation operand)
    {
        while (operand is IConversionOperation { IsImplicit: true } conv)
        {
            operand = conv.Operand;
        }
        return operand is ILiteralOperation { ConstantValue: { HasValue: true, Value: null } } ||
               operand is IDefaultValueOperation { Type.IsReferenceType: true };
    }

    private SmtTypedTerm CallEqualityMethod(
        IMethodSymbol method,
        SmtTypedTerm? receiver,
        SmtTypedTerm left,
        SmtTypedTerm right,
        string gamma,
        Location loc,
        bool emitObligations,
        int inlineDepth)
    {
        var args = receiver is null
            ? new[] { _translator.ConvertTo(left, method.Parameters[0].Type), _translator.ConvertTo(right, method.Parameters[1].Type) }
            : new[] { _translator.ConvertTo(right, method.Parameters[0].Type) };
        if (!_expandingCalls.Add(method.OriginalDefinition))
        {
            throw new ContractLoweringException($"Recursive specification expansion of '{method.Name}' is not supported.");
        }
        try
        {
            return LowerHelperCall(method, receiver, args, gamma, loc, emitObligations, inlineDepth);
        }
        finally
        {
            _expandingCalls.Remove(method.OriginalDefinition);
        }
    }

    // The symbol predicates below are shared with StructuralModel, which owns them.
    private static bool IsUserDeclaredOperator(IMethodSymbol op) => StructuralModel.IsUserDeclaredOperator(op);

    /// <summary>
    /// Whether <paramref name="op"/> is an operator the Verifiable generator wrote for a <c>[TypeAlias]</c> or
    /// <c>[Refined]</c> type: its widening to the underlying type, or one of its relational operators. The lowerer models
    /// those as the underlying value, without their bodies. The operator must be the generator's
    /// (<see cref="IsGeneratedConstrainedMember"/>) and have exactly the signature the generator writes.
    /// </summary>
    private bool IsGeneratedConstrainedOperator(IMethodSymbol op)
    {
        if (op.ContainingType is not { } type || !SmtTypeSystem.TryGetConstrainedUnderlying(type, out var underlying) ||
            !IsGeneratedConstrainedMember(op))
        {
            return false;
        }

        if (op.MethodKind == MethodKind.Conversion)
        {
            return op.Name == "op_Implicit" && HasGeneratedSignature(op, underlying!, type);
        }

        // == and != are never recognised this way. The compiler writes them for the record struct the generator
        // completes, and the assembly records them as compiler-written (IsUserDeclared), so they do not get here.
        return op.Name is "op_LessThan" or "op_LessThanOrEqual" or "op_GreaterThan" or "op_GreaterThanOrEqual" &&
               Verifiable.Shared.CheckedCodeRules.GeneratedAliasHasRelationalOperators(underlying!) &&
               HasGeneratedSignature(op, _compilation.GetSpecialType(SpecialType.System_Boolean), type, type);
    }

    /// <summary>
    /// Whether <paramref name="member"/> of a <c>[TypeAlias]</c> or <c>[Refined]</c> type is the Verifiable generator's
    /// own, which the lowerer models by its meaning (<c>From</c> builds the value; the widening and the relational operators
    /// read it) instead of by its body. A member the project wrote is lowered as the code it is.
    /// <list type="bullet">
    /// <item>In this compilation: it is declared in the generator's output.</item>
    /// <item>From metadata, which has no file to tell generated code by (#305): the member's assembly records it as the
    /// generator's (<c>Generated</c>, <see cref="Verifiable.Shared.CheckedCodeRules.IsRecordedGenerated"/>). The generator
    /// writes that entry for exactly the members it emits, and it is believed only in a checked build
    /// (<c>CheckedBuild</c>), as <c>Checked</c> entries are. A signature decides nothing: a hand-written member of the
    /// same name, with an <c>in</c> parameter or type parameters, has its own ID and no entry.</item>
    /// </list>
    /// The callers also require the exact signature the generator writes (<see cref="HasGeneratedSignature"/>).
    /// An assembly built without Verifiable's generators can declare a <c>[TypeAlias]</c> type with a hand-written
    /// <c>implicit operator int(Fake f) =&gt; 100 / f.Value</c>. Modelling that as <c>f.Value</c> would trust code nobody
    /// checked (#250). It is lowered as a call instead, and refused unless it is checked (<c>RequireCheckedCode</c>).
    /// </summary>
    private static bool IsGeneratedConstrainedMember(IMethodSymbol member) => VerifiableSymbolHelpers.IsGeneratedConstrainedMember(member);

    /// <summary>
    /// Whether <paramref name="method"/> is a static, non-generic method that returns <paramref name="returnType"/> by value
    /// and takes exactly <paramref name="parameterTypes"/>, each by value: the only shape the generator writes its
    /// <c>From</c>, widening and relational operators in (#305).
    /// </summary>
    private static bool HasGeneratedSignature(IMethodSymbol method, ITypeSymbol returnType, params ITypeSymbol[] parameterTypes)
    {
        if (!method.IsStatic || method.IsGenericMethod || method.RefKind != RefKind.None ||
            !SymbolEqualityComparer.Default.Equals(method.ReturnType, returnType) || method.Parameters.Length != parameterTypes.Length)
        {
            return false;
        }

        for (var i = 0; i < parameterTypes.Length; i++)
        {
            var parameter = method.Parameters[i];
            if (parameter.RefKind != RefKind.None || parameter.IsParams || !SymbolEqualityComparer.Default.Equals(parameter.Type, parameterTypes[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The generator's <c>From(underlying)</c> of <paramref name="type"/> (<see cref="IsGeneratedConstrainedMember"/>).</summary>
    private static bool IsGeneratedFrom(IMethodSymbol method, INamedTypeSymbol type, ITypeSymbol underlying) =>
        method.Name == "From" && HasGeneratedSignature(method, type, underlying) && IsGeneratedConstrainedMember(method);

    private bool TryLowerUserOperator(
        IMethodSymbol? op,
        IReadOnlyList<SmtTypedTerm> args,
        string gamma,
        Location loc,
        bool emitObligations,
        int inlineDepth,
        out SmtTypedTerm result)
    {
        result = default!;
        if (op is null || op.MethodKind is not (MethodKind.UserDefinedOperator or MethodKind.Conversion) ||
            !IsUserDeclared(op) || IsFrameworkType(op.ContainingType) || IsGeneratedConstrainedOperator(op) ||
            op.Parameters.Length != args.Count)
        {
            return false;
        }

        if (!VerifiableSymbolHelpers.IsTrustedPureMethod(op))
        {
            throw new ContractLoweringException(
                $"The user-defined '{op.ContainingType.Name}' operator '{op.Name}' is not [Verifiable], so its body is not proved and cannot be modeled.");
        }

        var convertedArgs = new SmtTypedTerm[args.Count];
        for (var i = 0; i < args.Count; i++)
        {
            convertedArgs[i] = _translator.ConvertTo(args[i], op.Parameters[i].Type);
        }

        if (!_expandingCalls.Add(op.OriginalDefinition))
        {
            throw new ContractLoweringException($"Recursive specification expansion of '{op.Name}' is not supported.");
        }
        try
        {
            result = LowerHelperCall(op, null, convertedArgs, gamma, loc, emitObligations, inlineDepth);
            return true;
        }
        finally
        {
            _expandingCalls.Remove(op.OriginalDefinition);
        }
    }

    private static bool IsUserDeclared(IMethodSymbol method) => StructuralModel.IsUserDeclared(method);

    /// <summary>
    /// A record's <c>==</c>, <c>Equals</c> or clone that the compiler wrote is not called: the lowering models what it does,
    /// and refuses the members of the program it would run (a field with its own <c>Equals</c>, a copy constructor).
    /// </summary>
    private void EnterModelled(IMethodSymbol? method)
    {
        if (method is not null && !IsUserDeclared(method))
        {
            EnterUserCode(method, new(Omits.CheckedCode | Omits.CallBlock | Omits.Recursion));
        }
    }

    private static bool IsFrameworkType(ITypeSymbol type) => StructuralModel.IsFrameworkType(type);

    private static ITypeSymbol UnwrapNullable(ITypeSymbol type) => StructuralModel.UnwrapNullable(type);

    private static IMethodSymbol? FindUserEquals(INamedTypeSymbol type) => StructuralModel.FindUserEquals(type);

    private static string? UnsealedRecordEqualityReason(INamedTypeSymbol named) => StructuralModel.UnsealedRecordEqualityReason(named);

    /// <summary>
    /// <c>x.Equals(y)</c> bound to the compiler's or the framework's <c>Equals</c>: a record's, a struct's
    /// (<c>ValueType.Equals</c>), a primitive's. <c>Equals(object)</c> with an argument of the receiver's own type is the
    /// typed comparison, and with <c>null</c> it is false (the receiver is not null); either way the verdict on the
    /// compared type decides, and its text is the refusal.
    /// </summary>
    private SmtTypedTerm LowerStructuralEquals(IInvocationOperation inv, IMethodSymbol method, SmtTypedTerm recvTerm, SmtTypedTerm arg,
        string gamma, Location loc, bool emitObligations)
    {
        var boolType = _compilation.GetSpecialType(SpecialType.System_Boolean);
        if (TryLowerOpenTypeParameterEquals(inv, recvTerm, arg, gamma, emitObligations) is { } openEquals)
        {
            return openEquals; // IEquatable<T>.Equals on a type parameter left open (#228)
        }
        // In generic code expanded for its type arguments, an argument converted to a parameter of type T has its type argument's type.
        recvTerm = new SmtTypedTerm(recvTerm.Term, _types.Resolve(recvTerm.Type));
        arg = new SmtTypedTerm(arg.Term, _types.Resolve(arg.Type));
        var compared = recvTerm.Type;
        if (method.Parameters[0].Type.SpecialType == SpecialType.System_Object &&
            compared.SpecialType != SpecialType.System_Object && compared.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T &&
            GetOrderedArgOp(inv, 0) is { } argOp)
        {
            // Equals(object): the argument was boxed or converted to object; its static type tells what it is.
            var inner = argOp;
            while (inner is IConversionOperation { Type.SpecialType: SpecialType.System_Object } toObject)
            {
                inner = toObject.Operand;
            }
            if (SymbolEqualityComparer.Default.Equals(inner.Type, compared))
            {
                arg = new SmtTypedTerm(arg.Term, compared);
            }
            else if (inner.ConstantValue is { HasValue: true, Value: null } && _structure.EqualityReason(compared, viaOperator: false) is null &&
                     !InitializerProjection.UsesReferenceEquality(compared))
            {
                CheckReceiverNotNull(recvTerm, inv.Instance, inv.Syntax, "Call", gamma, emitObligations);
                return new SmtTypedTerm("false", boolType); // nothing equals null
            }
        }

        foreach (var side in new[] { compared, arg.Type })
        {
            if (InitializerProjection.UsesReferenceEquality(side))
            {
                // A class (or object) compares references, which the model does not hold.
                throw new ContractLoweringException(
                    $"Equality on '{side.Name}' cannot be modeled: {_structure.EqualityReason(side, viaOperator: false) ?? StructuralModel.ByReferenceReason(side)}.");
            }
        }
        ThrowIfEqualityUnmodeled(compared, viaOperator: false);
        ThrowIfEqualityUnmodeled(arg.Type, viaOperator: false);
        if (ChecksThrowingOperations(emitObligations) && IsStringTyped(inv.Instance, recvTerm))
        {
            EmitStringNonNullObligation(recvTerm, $"Receiver must be non-null for '{inv.Syntax}'", loc, gamma);
        }
        var (l, r, _) = _translator.UnifyForComparison(recvTerm, arg);
        return new SmtTypedTerm(SymbolEqualityComparer.Default.Equals(compared, arg.Type)
            ? EqualityTerm(l, r, compared)
            : $"(= {l} {r})", boolType);
    }

    private void ThrowIfEqualityUnmodeled(ITypeSymbol type, bool viaOperator)
    {
        if (_structure.EqualityReason(type, viaOperator) is { } reason)
        {
            throw new ContractLoweringException($"Equality on '{type.Name}' cannot be modeled: {reason}.");
        }
    }

    /// <summary>Structural equality for two terms of <paramref name="type"/>, comparing a DateTimeOffset by instant only.</summary>
    private string EqualityTerm(string l, string r, ITypeSymbol type) =>
        EqualityTerm(l, r, type, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default));

    private string EqualityTerm(string l, string r, ITypeSymbol type, HashSet<ITypeSymbol> seen)
    {
        if (!ContainsDateTimeOffset(type, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default)) && !_types.ContainsFloatingPoint(type))
        {
            return $"(= {l} {r})";
        }
        if (SmtFloat.IsFloatingPointType(type))
        {
            // Equals (and so record and tuple Equals, and EqualityComparer<double>.Default): NaN equals NaN, -0.0 equals 0.0.
            // SMT's `=` is right about NaN (there is one) but tells the zeros apart.
            return SmtFloat.EqualsTerm(l, r);
        }
        if (CalendarArithmetic.Classify(type) == CalendarTypeKind.DateTimeOffset)
        {
            return $"(= (dto_utc_ticks {l}) (dto_utc_ticks {r}))";
        }
        if (_types.TryGetNullableInfo(type, out _, out var optId, out var inner))
        {
            var inside = EqualityTerm($"(opt-val-{optId} {l})", $"(opt-val-{optId} {r})", inner!, seen);
            return $"(or (and (= {l} opt-none-{optId}) (= {r} opt-none-{optId})) " +
                   $"(and (not (= {l} opt-none-{optId})) (not (= {r} opt-none-{optId})) {inside}))";
        }
        if (seen.Add(type) && _types.TryGetComposite(type, out var comp) && comp is not null)
        {
            var parts = comp.Fields.Select(f => EqualityTerm($"({f.AccessorName} {l})", $"({f.AccessorName} {r})", f.Type, seen)).ToList();
            seen.Remove(type);
            var fieldsEqual = parts.Count switch
            {
                0 => "true",
                1 => parts[0],
                _ => $"(and {string.Join(" ", parts)})"
            };
            // Two references are equal when both are null, or neither is and their fields are.
            return comp.NullConstructorName is { } nullCtor
                ? $"(or (and (= {l} {nullCtor}) (= {r} {nullCtor})) (and (not (= {l} {nullCtor})) (not (= {r} {nullCtor})) {fieldsEqual}))"
                : fieldsEqual;
        }
        return $"(= {l} {r})";
    }

    private bool ContainsDateTimeOffset(ITypeSymbol type, HashSet<ITypeSymbol> seen)
    {
        type = UnwrapNullable(type);
        if (CalendarArithmetic.Classify(type) == CalendarTypeKind.DateTimeOffset)
        {
            return true;
        }
        if (type.SpecialType != SpecialType.None || type.TypeKind is TypeKind.Enum or TypeKind.TypeParameter || !seen.Add(type))
        {
            return false;
        }
        return _types.TryGetComposite(type, out var comp) && comp is not null &&
               comp.Fields.Any(f => ContainsDateTimeOffset(f.Type, seen));
    }

    /// <summary>
    /// Lowers <c>(a, b) == (c, d)</c> as <c>a == c &amp;&amp; b == d</c> (and <c>!=</c> as the negation), as C# defines it.
    /// </summary>
    private SmtTypedTerm LowerTupleBinary(ITupleBinaryOperation tupleBin, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        var boolType = _compilation.GetSpecialType(SpecialType.System_Boolean);
        var loc = tupleBin.Syntax.GetLocation();
        if (tupleBin.OperatorKind is not (BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals))
        {
            throw new ContractLoweringException($"Unsupported tuple operator '{tupleBin.OperatorKind}' in '{tupleBin.Syntax}'.");
        }

        var left = TupleOperands(tupleBin.LeftOperand, gamma, env, emitObligations, inlineDepth);
        var right = TupleOperands(tupleBin.RightOperand, gamma, env, emitObligations, inlineDepth);
        var parts = new List<string>();
        CompareTupleNodes(left, right, tupleBin.Syntax.ToString(), boolType, gamma, loc, emitObligations, parts);

        var all = parts.Count == 1 ? parts[0] : $"(and {string.Join(" ", parts)})";
        return new SmtTypedTerm(tupleBin.OperatorKind == BinaryOperatorKind.Equals ? all : $"(not {all})", boolType);
    }

    /// <summary>One side of a tuple comparison: either a lowered value or, for a tuple literal, its elements.</summary>
    private sealed class TupleNode
    {
        public SmtTypedTerm? Value { get; init; }

        public List<TupleNode>? Elements { get; init; }
    }

    /// <summary>
    /// Compares two tuple sides element by element with each element's own <c>==</c> (so a double NaN is never equal to
    /// itself, and <c>-0.0</c> equals <c>0.0</c>), recursing into nested tuples, and appends one SMT conjunct per leaf pair.
    /// </summary>
    private void CompareTupleNodes(TupleNode left, TupleNode right, string syntax, ITypeSymbol boolType, string gamma, Location loc,
        bool emitObligations, List<string> parts)
    {
        var l = ExpandTupleNode(left, syntax);
        var r = ExpandTupleNode(right, syntax);
        if (l.Count != r.Count || l.Count == 0)
        {
            throw new ContractLoweringException($"Unsupported tuple comparison '{syntax}'.");
        }

        for (var i = 0; i < l.Count; i++)
        {
            var lIsTuple = l[i].Elements is not null || l[i].Value!.Type.IsTupleType;
            var rIsTuple = r[i].Elements is not null || r[i].Value!.Type.IsTupleType;
            if (lIsTuple && rIsTuple)
            {
                CompareTupleNodes(l[i], r[i], syntax, boolType, gamma, loc, emitObligations, parts);
                continue;
            }
            if (lIsTuple || rIsTuple)
            {
                throw new ContractLoweringException($"Tuple element {i + 1} of '{syntax}' cannot be compared: one side is a tuple and the other is not.");
            }

            var le = l[i].Value!;
            var re = r[i].Value!;
            var reason = _structure.EqualityReason(le.Type, viaOperator: true) ?? _structure.EqualityReason(re.Type, viaOperator: true);
            if (reason is not null)
            {
                throw new ContractLoweringException($"Tuple element {i + 1} of '{syntax}' cannot be compared: {reason}.");
            }
            parts.Add(LowerBinaryOperator(BinaryOperatorKind.Equals, le, re, boolType, gamma, loc, emitObligations).Term);
        }
    }

    private List<TupleNode> ExpandTupleNode(TupleNode node, string syntax)
    {
        if (node.Elements is not null)
        {
            return node.Elements;
        }

        var whole = node.Value!;
        if (!_types.TryGetComposite(whole.Type, out var comp) || comp is null || comp.Fields.Count == 0)
        {
            throw new ContractLoweringException($"Unsupported tuple operand in comparison '{syntax}'.");
        }
        return comp.Fields.Select(f => new TupleNode
        {
            Value = new SmtTypedTerm($"({f.AccessorName} {whole.Term})", f.Type),
        }).ToList();
    }

    private TupleNode TupleOperands(IOperation operand, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        // A conversion that only widens or renames elements compares the same; one that runs an element's operator
        // (`a == a` with `(W, int) a`, which compares W's conversions to int) is lowered with it (#349).
        while (operand is IConversionOperation { IsImplicit: true } conv && conv.Operand.Type is { IsTupleType: true } && !RunsElementConversion(conv))
        {
            operand = conv.Operand;
        }

        if (operand is ITupleOperation literal)
        {
            return new TupleNode
            {
                Elements = literal.Elements.Select(e =>
                    e.Type is { IsTupleType: true } || e is ITupleOperation || e is IConversionOperation { IsImplicit: true, Operand: ITupleOperation }
                        ? TupleOperands(e, gamma, env, emitObligations, inlineDepth)
                        : new TupleNode { Value = LowerExpression(e, gamma, env, emitObligations, inlineDepth) }).ToList()
            };
        }

        return new TupleNode { Value = LowerExpression(operand, gamma, env, emitObligations, inlineDepth) };
    }

    /// <summary>
    /// Lowers a constructor written in this compilation when its body is straight-line field assignments from its
    /// parameters (after the leading <c>Spec</c> contracts): its <c>Spec.Requires</c> are checked at the call, and the
    /// fields take the assigned values. Anything else (a branch, a chained constructor, a property initializer that
    /// is not a plain copy of the parameter) is refused with <paramref name="why"/>.
    /// </summary>
    private Dictionary<string, SmtTypedTerm> LowerSourceConstructor(
        IObjectCreationOperation objCreate,
        SmtCompositeInfo comp,
        string why,
        IReadOnlyList<SmtTypedTerm?> ctorArgs,
        string gamma,
        bool emitObligations,
        int inlineDepth)
    {
        var ctor = objCreate.Constructor;
        var refusal = $"{why} A constructor is followed only when its body is plain 'field = expression' assignments from its parameters; use a positional record, or compute the value outside the constructor.";
        if (ctor is not null && VerifiableSymbolHelpers.IsPartialMember(ctor))
        {
            // The creation binds to the defining declaration, which has no body; the implementing one runs (#252).
            throw new ContractLoweringException($"{why} '{ctor.ContainingType?.Name}' has a partial constructor, whose implementing declaration is not followed here; make it an ordinary constructor.");
        }
        if (ctor is null || objCreate.Initializer is not null || inlineDepth >= 8 ||
            ctor.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not Microsoft.CodeAnalysis.CSharp.Syntax.ConstructorDeclarationSyntax { Initializer: null } decl)
        {
            throw new ContractLoweringException(refusal);
        }

        // `: base()` is implicit here, so the base type's parameterless constructor runs first, and may set fields too.
        if (ImplicitBaseConstructorReason(ctor.ContainingType) is { } baseReason)
        {
            throw new ContractLoweringException($"{why} {baseReason}");
        }

        // The entry guard (#323) checks at run time what the caller here proves, so it is not part of what is inlined.
        var bodyStatements = Verifiable.Shared.LeadingContractBlock.StatementsAfterEntryGuardOrNull(decl.Body);
        var statements = bodyStatements is not null
            ? bodyStatements.OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionStatementSyntax>().Select(s => s.Expression).ToList()
            : new List<Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax> { decl.ExpressionBody!.Expression };
        if (bodyStatements is not null && statements.Count != bodyStatements.Count)
        {
            throw new ContractLoweringException(refusal);
        }

        // The arguments were evaluated by the caller, as written, and are bound here by parameter (#151).
        var calleeEnv = new BlockEnv();
        var args = new List<SmtTypedTerm>(ctor.Parameters.Length);
        foreach (var parameter in ctor.Parameters)
        {
            if (parameter.Ordinal >= ctorArgs.Count || ctorArgs[parameter.Ordinal] is not { } value)
            {
                throw new ContractLoweringException(refusal);
            }
            BindParameter(calleeEnv, parameter, value);
            args.Add(value);
        }

        // The construction site entered the funnel, with the recursion edge, and left the call block to here (Spec.Requires)
        // and to CheckConstructorCall (the arguments).
        var specs = ExtractMethodSpecs(_compilation, ctor, default);
        _errors.AddRange(specs.Errors);
        foreach (var req in specs.Requires)
        {
            if (req.StubMethod is not null)
            {
                CrossAssemblyContractCache.BindStubParameters(calleeEnv.Vars, ctor, req.StubMethod, args);
            }
        }
        // In a helper's definition the precondition is the helper's to show, where it is proved: it is not asked of the caller again.
        var bodyGamma = _definingHelper > 0
            ? gamma
            : CheckMethodRequires(ctor, specs, calleeEnv, gamma, objCreate.Syntax.GetLocation()).Aggregate(gamma, CombineAnd);

        var assigned = LowerConstructorStores(objCreate, comp, statements, calleeEnv, bodyGamma, emitObligations, inlineDepth) ??
            throw new ContractLoweringException(refusal);

        foreach (var field in comp.Fields)
        {
            if (!assigned.ContainsKey(field.AccessorName) &&
                InitializerProjection.HasNonDefaultMemberInitializer((INamedTypeSymbol)objCreate.Type!, field))
            {
                throw new ContractLoweringException(refusal);
            }
        }

        return assigned;
    }

    /// <summary>The value each statement of a followed constructor stores, by slot; null when a statement is not a store it follows.</summary>
    private Dictionary<string, SmtTypedTerm>? LowerConstructorStores(IObjectCreationOperation objCreate, SmtCompositeInfo comp,
        IReadOnlyList<Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax> statements, BlockEnv calleeEnv, string gamma,
        bool emitObligations, int inlineDepth)
    {
        var askedBefore = _obligations.Count;
        // Keyed by slot accessor, as LowerStoredConstruction reads it: two slots may share a member name (#249).
        var assigned = new Dictionary<string, SmtTypedTerm>(StringComparer.Ordinal);
        foreach (var statement in statements)
        {
            var op = _compilation.GetSemanticModel(statement.SyntaxTree).GetOperation(statement);
            if (op is IInvocationOperation inv && string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(inv.TargetMethod.ContainingType), VerifiableSymbolHelpers.SpecTypeName, StringComparison.Ordinal))
            {
                continue;
            }
            // A store goes into the slot of the member the compiler bound, never one named like it (#249). For a virtual
            // property that is the slot of the setter that runs: on the object's type for `X = v`, which may be an
            // override's backing field, and on the base type for `base.X = v`, which is not dispatched (#251 review).
            if (op is not ISimpleAssignmentOperation { Target: IMemberReferenceOperation { Instance: IInstanceReferenceOperation } target } assign ||
                InitializerProjection.AssignedSlot(comp, objCreate.Type!, target.Member, out _, BaseAccessType(target.Instance)) is not { } field ||
                assign.Value.DescendantsAndSelf().Any(d => d is IInstanceReferenceOperation))
            {
                return null;
            }
            // Assigning a property runs its `set`/`init` accessor: a hand-written one (`set => field = Math.Max(0, value)`)
            // may store something else, so only a field or an auto-property is a plain store.
            if (!InitializerProjection.IsPureStoredAssignableMember(target.Member, comp, BaseAccessType(target.Instance)))
            {
                throw new ContractLoweringException(StructuralModel.HandWrittenAccessorInConstructorReason(target.Member, objCreate.Type!));
            }
            // A definition is read without effects, as the helper's own body is: a value that stores or takes a local is not one.
            if (_definingHelper > 0 && !IsDefinitionalValue(assign.Value))
            {
                return null;
            }
            assigned[field.AccessorName] = _translator.ConvertTo(LowerExpression(assign.Value, gamma, calleeEnv, emitObligations, inlineDepth + 1), field.Type);
        }

        if (_definingHelper > 0)
        {
            // What the constructor's own code must show (a call it makes) is shown where it is proved, not by each caller.
            _obligations.RemoveRange(askedBefore, _obligations.Count - askedBefore);
        }
        return assigned;
    }

    private bool IsDefinitionalValue(IOperation value) =>
        CanUseHelperBody(value) && !value.DescendantsAndSelf().Any(d => d is IArgumentOperation { Parameter.RefKind: RefKind.Ref or RefKind.Out });

    /// <summary>
    /// Why the parameterless base constructor that a constructor without <c>: base(...)</c> calls is not known to leave
    /// the fields as their defaults (and member initializers), or null when it is: no base type but <c>object</c> or
    /// <c>ValueType</c>, or a chain of compiler-written or empty parameterless constructors.
    /// </summary>
    private string? ImplicitBaseConstructorReason(INamedTypeSymbol type)
    {
        if (type.BaseType is not { } bt || bt.SpecialType is SpecialType.System_Object or SpecialType.System_ValueType)
        {
            return null;
        }
        var baseDefault = bt.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length == 0);
        return baseDefault is not null && InitializerProjection.IsPureDefaultParameterlessConstructor(baseDefault, _compilation)
            ? null
            : $"It calls the parameterless constructor of its base type '{bt.Name}', which runs code of its own.";
    }
}
