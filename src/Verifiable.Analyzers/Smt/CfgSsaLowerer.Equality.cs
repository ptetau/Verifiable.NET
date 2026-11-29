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

        if (op is not null && IsUserDeclaredOperator(op))
        {
            if (VerifiableSymbolHelpers.IsConstrainedStruct(op.ContainingType))
            {
                return false;
            }
            if (!VerifiableSymbolHelpers.IsTrustedPureMethod(op))
            {
                throw new ContractLoweringException(
                    $"The user-defined '{op.ContainingType.Name}' operator '{(negate ? "!=" : "==")}' is not [Verifiable], so its body is not proved and cannot stand in for the comparison; compare the fields instead, or mark the type [Verifiable].");
            }
            result = CallEqualityMethod(op, null, lhs, rhs, gamma, bin.Syntax.GetLocation(), emitObligations, inlineDepth);
            return true;
        }

        var type = UnwrapNullable(lhs.Type);
        if (type is INamedTypeSymbol { IsRecord: true } record && !VerifiableSymbolHelpers.IsConstrainedStruct(record) &&
            FindUserEquals(record) is { } userEquals)
        {
            if (!record.IsValueType || bin.IsLifted || !SymbolEqualityComparer.Default.Equals(UnwrapNullable(rhs.Type), type))
            {
                throw new ContractLoweringException(
                    $"Record '{record.Name}' declares its own Equals, so '{(negate ? "!=" : "==")}' runs user code that is not modeled; call Equals explicitly, or compare the fields.");
            }
            if (!VerifiableSymbolHelpers.IsTrustedPureMethod(userEquals))
            {
                throw new ContractLoweringException(
                    $"Record '{record.Name}' declares its own Equals, which is not [Verifiable], so its body is not proved; mark the record [Verifiable] or compare the fields.");
            }
            result = CallEqualityMethod(userEquals, lhs, lhs, rhs, gamma, bin.Syntax.GetLocation(), emitObligations, inlineDepth);
            if (negate)
            {
                result = new SmtTypedTerm($"(not {result.Term})", boolType);
            }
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
            arrDef.ToDisplayString() == "System.Collections.Immutable.ImmutableArray<T>" &&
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

    /// <summary>An operator written by the user (not synthesized for a record, not part of the framework).</summary>
    private static bool IsUserDeclaredOperator(IMethodSymbol op)
    {
        if (op.MethodKind != MethodKind.UserDefinedOperator || op.Parameters.Length != 2)
        {
            return false;
        }
        return IsUserDeclared(op) && !IsFrameworkType(op.ContainingType);
    }

    private static bool IsGeneratedConstrainedOperator(IMethodSymbol op)
    {
        if (!VerifiableSymbolHelpers.IsConstrainedStruct(op.ContainingType))
        {
            return false;
        }

        if (!op.DeclaringSyntaxReferences.IsDefaultOrEmpty)
        {
            return op.DeclaringSyntaxReferences.Any(r => VerifiableSymbolHelpers.IsVerifiableGeneratorOutput(r.SyntaxTree));
        }

        // Cross-assembly metadata has no syntax references; recognize the generator's own widening and comparison operators.
        if (op.MethodKind == MethodKind.Conversion && op.Name == "op_Implicit" && op.Parameters.Length == 1 &&
            SmtTypeSystem.TryGetConstrainedUnderlying(op.ContainingType, out var underlying) &&
            SymbolEqualityComparer.Default.Equals(op.ReturnType, underlying))
        {
            return true;
        }

        return op.Name is "op_LessThan" or "op_LessThanOrEqual" or "op_GreaterThan" or "op_GreaterThanOrEqual" or "op_Equality" or "op_Inequality" &&
               op.Parameters.Length == 2 &&
               SymbolEqualityComparer.Default.Equals(op.Parameters[0].Type, op.ContainingType) &&
               SymbolEqualityComparer.Default.Equals(op.Parameters[1].Type, op.ContainingType);
    }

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

    /// <summary>True when a person wrote this member: it is not compiler-synthesized, in this compilation or in metadata.</summary>
    private static bool IsUserDeclared(IMethodSymbol method)
    {
        if (method.IsImplicitlyDeclared)
        {
            return false;
        }
        return method.DeclaringSyntaxReferences.Length > 0 ||
               !method.GetAttributes().Any(a => a.AttributeClass?.Name == "CompilerGeneratedAttribute");
    }

    private static bool IsFrameworkType(ITypeSymbol type)
    {
        var ns = type.ContainingNamespace?.ToDisplayString() ?? string.Empty;
        return ns == "System" || ns.StartsWith("System.", StringComparison.Ordinal) ||
               ns == "Microsoft" || ns.StartsWith("Microsoft.", StringComparison.Ordinal);
    }

    private static ITypeSymbol UnwrapNullable(ITypeSymbol type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } n ? n.TypeArguments[0] : type;

    /// <summary>The <c>Equals</c> a user wrote on <paramref name="type"/> (taking the type or <c>object</c>), if any.</summary>
    private static IMethodSymbol? FindUserEquals(INamedTypeSymbol type) =>
        type.GetMembers("Equals").OfType<IMethodSymbol>().FirstOrDefault(m =>
            !m.IsStatic && m.Parameters.Length == 1 && IsUserDeclared(m) &&
            (SymbolEqualityComparer.Default.Equals(UnwrapNullable(m.Parameters[0].Type), type) ||
             m.Parameters[0].Type.SpecialType == SpecialType.System_Object));

    /// <summary>
    /// Why C# equality on <paramref name="type"/> is not what structural SMT equality says, or null when it is.
    /// <paramref name="viaOperator"/> is true when the comparison is written with <c>==</c> (a tuple element), false
    /// when it goes through <c>Equals</c> (a field of a record).
    /// </summary>
    private string? UnmodeledEqualityReason(ITypeSymbol type, bool viaOperator, HashSet<ITypeSymbol>? seen = null)
    {
        type = UnwrapNullable(type);
        if (type.SpecialType != SpecialType.None || type.TypeKind is TypeKind.Enum or TypeKind.TypeParameter or TypeKind.Array or
            TypeKind.Dynamic or TypeKind.Pointer or TypeKind.FunctionPointer or TypeKind.Error ||
            CalendarArithmetic.Classify(type) != CalendarTypeKind.None ||
            type is not INamedTypeSymbol named)
        {
            return null;
        }

        var original = named.OriginalDefinition.ToDisplayString();
        if (original == "System.Collections.Immutable.ImmutableArray<T>")
        {
            return "ImmutableArray equality compares the underlying array references, not the elements; compare with SequenceEqual or lengths";
        }
        if (original is "System.Collections.Immutable.ImmutableList<T>" or
            "System.Collections.Immutable.ImmutableDictionary<TKey, TValue>" or "System.Collections.Immutable.ImmutableHashSet<T>")
        {
            // These compare by reference. Their model carries the object's identity (#131): every collection an operation
            // builds gets a fresh one, so equality holds for the same object (a "board unchanged" postcondition that
            // returns the board it was given) and is not known for two collections built apart with the same items.
            return null;
        }
        if (original.StartsWith("System.Collections.Immutable.", StringComparison.Ordinal))
        {
            return $"'{named.Name}' is compared by reference, and the model does not hold its identity";
        }

        seen ??= new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        if (!seen.Add(named))
        {
            return null;
        }

        if (named.IsTupleType)
        {
            foreach (var element in named.TupleElements)
            {
                if (UnmodeledEqualityReason(element.Type, viaOperator, seen) is { } elementReason)
                {
                    return elementReason;
                }
            }
            return null;
        }

        if (IsFrameworkType(named) || VerifiableSymbolHelpers.IsConstrainedStruct(named))
        {
            return null;
        }

        if (ForeignEqualityReason(named) is { } foreignReason)
        {
            return foreignReason;
        }

        if (viaOperator && named.GetMembers().OfType<IMethodSymbol>().Any(IsUserDeclaredOperator))
        {
            return $"'{named.Name}' declares its own operator ==, which is not modeled here";
        }

        if (FindUserEquals(named) is not null)
        {
            return $"'{named.Name}' declares its own Equals, which is not modeled here; compare the fields instead";
        }

        if (!named.IsRecord && !named.IsValueType)
        {
            return $"'{named.Name}' is compared by reference; compare individual fields instead";
        }

        if (!named.IsRecord && named.IsValueType && _types.ContainsFloatingPoint(named))
        {
            // ValueType.Equals may compare the bits of a struct, and has done so for floating-point fields on some
            // runtimes, where -0.0 and 0.0 differ and two NaNs may too.
            return $"'{named.Name}' is a struct holding a double or float, and the struct's default Equals is not known to compare them as double.Equals does; " +
                   "make it a record struct, or compare the fields";
        }

        if (named.IsRecord && named.TypeKind == TypeKind.Class &&
            named.GetMembers("EqualityContract").OfType<IPropertySymbol>().Any(p => !p.IsImplicitlyDeclared && p.DeclaringSyntaxReferences.Length > 0))
        {
            return $"'{named.Name}' declares its own EqualityContract, which is not modeled here";
        }

        if (UnsealedRecordEqualityReason(named) is { } unsealedReason)
        {
            return unsealedReason;
        }

        if (_types.TryGetComposite(named, out var comp) && comp is not null)
        {
            foreach (var field in comp.Fields)
            {
                if (UnmodeledEqualityReason(field.Type, viaOperator: false, seen) is { } fieldReason)
                {
                    return $"field '{field.Name}': {fieldReason}";
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Why the equality of a record or struct of another assembly is not structural equality over the fields seen
    /// here, or null when it is (#114). Its <c>Equals</c> is IL this compilation cannot read: the compiler's one also
    /// compares private fields, and a hand-written one may do anything. Only a <c>[Verifiable]</c> library that
    /// exported an equality marker naming exactly these fields is compared field by field.
    /// </summary>
    private string? ForeignEqualityReason(INamedTypeSymbol named)
    {
        // A record's Equals calls its base record's, so a base from another assembly compares state unseen here too.
        for (var b = named.BaseType; b is { IsRecord: true }; b = b.BaseType)
        {
            if (CrossAssemblyContractCache.IsForeign(_compilation, b))
            {
                return $"its base record '{b.Name}' is declared in another assembly, and its Equals is not known to compare only the fields visible here; compare the fields instead";
            }
        }

        if (!CrossAssemblyContractCache.IsForeign(_compilation, named) ||
            !(named.IsRecord || named.IsValueType) ||
            named.ContainingNamespace?.ToDisplayString() == "Verifiable.Contracts")
        {
            return null;
        }

        var marked = CrossAssemblyContractCache.GetEqualityFields(_compilation, named);
        if (marked is not null && _types.TryGetComposite(named, out var comp) && comp is not null &&
            comp.Fields.Count == marked.Count && comp.Fields.All(f => marked.Contains(f.Name)))
        {
            return null;
        }

        return $"'{named.Name}' is declared in another assembly, and its Equals is not known to compare exactly the fields visible here " +
               "(the compiler's also compares private fields, and one written by hand may do anything); compare the fields instead, " +
               "or make the type a sealed record in a [Verifiable] library";
    }

    /// <summary>
    /// Why equality on a record class that is not sealed is not structural equality over its modeled fields (#119), or
    /// null for a sealed record. The compiler's <c>Equals</c> also compares <c>EqualityContract</c> (the runtime type)
    /// and, through the virtual call, the fields a derived record adds; a value of the static type may be any derived
    /// record, here or in another assembly, and the model holds neither.
    /// </summary>
    private static string? UnsealedRecordEqualityReason(INamedTypeSymbol named) =>
        named is { IsRecord: true, TypeKind: TypeKind.Class, IsSealed: false }
            ? $"'{named.Name}' is a record class that is not sealed, so the value may be a derived record, and the compiler's Equals " +
              "also compares the runtime type and the derived record's fields, which the model does not hold; seal the record, or compare the fields"
            : null;

    private void ThrowIfEqualityUnmodeled(ITypeSymbol type, bool viaOperator)
    {
        if (UnmodeledEqualityReason(type, viaOperator) is { } reason)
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
            var reason = UnmodeledEqualityReason(le.Type, viaOperator: true) ?? UnmodeledEqualityReason(re.Type, viaOperator: true);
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
        while (operand is IConversionOperation { IsImplicit: true } conv && conv.Operand.Type is { IsTupleType: true })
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
    /// Why an object creation cannot be modeled as a field projection, or null when it can: a constructor body or a
    /// property initializer is user code that the projection would silently skip.
    /// </summary>
    private string? UnmodeledConstructionReason(IObjectCreationOperation objCreate)
    {
        var targetType = objCreate.Type!;
        if (targetType.DeclaringSyntaxReferences.Length == 0 || VerifiableSymbolHelpers.IsConstrainedStruct(targetType))
        {
            return null;
        }
        return InitializerProjection.IsSupportedProjection(objCreate, _types, _compilation, out var reason)
            ? null
            : reason;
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
        if (ctor is null || objCreate.Initializer is not null || inlineDepth >= 8 ||
            ctor.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not Microsoft.CodeAnalysis.CSharp.Syntax.ConstructorDeclarationSyntax { Initializer: null } decl)
        {
            throw new ContractLoweringException(refusal);
        }

        var statements = decl.Body is not null
            ? decl.Body.Statements.OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionStatementSyntax>().Select(s => s.Expression).ToList()
            : new List<Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax> { decl.ExpressionBody!.Expression };
        if (decl.Body is not null && statements.Count != decl.Body.Statements.Count)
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
            calleeEnv.Vars[parameter] = value;
            args.Add(value);
        }

        var specs = ExtractMethodSpecs(_compilation, ctor, default);
        _errors.AddRange(specs.Errors);
        foreach (var req in specs.Requires)
        {
            if (req.StubMethod is not null)
            {
                CrossAssemblyContractCache.BindStubParameters(calleeEnv.Vars, ctor, req.StubMethod, args);
            }
        }
        var bodyGamma = CheckMethodRequires(ctor, specs, calleeEnv, gamma, objCreate.Syntax.GetLocation()).Aggregate(gamma, CombineAnd);

        var model = _compilation.GetSemanticModel(decl.SyntaxTree);
        var assigned = new Dictionary<string, SmtTypedTerm>(StringComparer.OrdinalIgnoreCase);
        foreach (var statement in statements)
        {
            var op = model.GetOperation(statement);
            if (op is IInvocationOperation inv && inv.TargetMethod.ContainingType?.ToDisplayString() == VerifiableSymbolHelpers.SpecTypeName)
            {
                continue;
            }
            if (op is not ISimpleAssignmentOperation { Target: IMemberReferenceOperation { Instance: IInstanceReferenceOperation } target } assign ||
                !comp.Fields.Any(f => f.Name == target.Member.Name) ||
                assign.Value.DescendantsAndSelf().Any(d => d is IInstanceReferenceOperation))
            {
                throw new ContractLoweringException(refusal);
            }
            var field = comp.Fields.First(f => f.Name == target.Member.Name);
            assigned[field.Name] = _translator.ConvertTo(LowerExpression(assign.Value, bodyGamma, calleeEnv, emitObligations, inlineDepth + 1), field.Type);
        }

        foreach (var field in comp.Fields)
        {
            if (!assigned.ContainsKey(field.Name) &&
                InitializerProjection.HasNonDefaultMemberInitializer((INamedTypeSymbol)objCreate.Type!, field.Name))
            {
                throw new ContractLoweringException(refusal);
            }
        }

        return assigned;
    }
}
