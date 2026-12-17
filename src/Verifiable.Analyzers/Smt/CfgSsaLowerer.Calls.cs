using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Bcl;
using Verifiable.Shared;

namespace Verifiable.Analyzers.Smt;

/// <summary>Calls: the Spec intrinsics, the framework models, helper calls that are expanded or summarised by their contract, and the checks at a call site.</summary>
internal sealed partial class CfgSsaLowerer
{
    private SmtTypedTerm LowerInvocation(
        IInvocationOperation inv,
        string gamma,
        BlockEnv env,
        bool emitObligations,
        int inlineDepth)
    {
        var method = inv.TargetMethod;
        var containing = method.ContainingType;
        var loc = inv.Syntax.GetLocation();

        if (TryLowerEnumeratorMoveNext(inv, env, out var moveNextResult))
        {
            return moveNextResult;
        }

        // 0. Spec.* intrinsics
        if (string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(containing), VerifiableSymbolHelpers.SpecTypeName, StringComparison.Ordinal))
        {
            return LowerSpecIntrinsic(inv, gamma, env, emitObligations, inlineDepth);
        }

        // The compiler lowers `x with { ... }` on a record class to a call of the synthesized clone method followed by
        // the member assignments; the clone is a copy of every field, so model it as one (or refuse when it may not be).
        if (method.Name == "<Clone>$" && containing is { IsRecord: true, IsReferenceType: true } && inv.Instance is not null)
        {
            return LowerRecordClone(inv, containing, gamma, env, emitObligations, inlineDepth);
        }

        // A call the compiler may remove (#266): see ConditionalCallReason.
        if (ConditionalCallReason(inv) is { } conditionalReason)
        {
            throw new ContractLoweringException(conditionalReason);
        }

        if (TryLowerEarlyTextOrQueryInvocation(inv, gamma, env, emitObligations, inlineDepth, out var earlyTextResult))
        {
            return earlyTextResult;
        }

        if (TryLowerEarlyCollectionOrEqualityInvocation(inv, gamma, env, emitObligations, inlineDepth, out var earlyCollectionResult))
        {
            return earlyCollectionResult;
        }

        var recvTerm = inv.Instance is not null ? LowerExpression(inv.Instance, gamma, env, emitObligations, inlineDepth) : null;
        if (recvTerm is not null)
        {
            // Every call on a reference-typed receiver, including the collection branches below that return early: a null
            // receiver throws NullReferenceException. (A collection has no null case of its own: CheckReceiverNotNull
            // compares it with a null constant when its annotations say it may be null. An ImmutableArray is a struct;
            // its "null" is default, checked per operation by EmitImmutableArrayNonDefaultObligation.)
            CheckReceiverNotNull(recvTerm, inv.Instance, inv.Syntax, "Call", gamma, emitObligations);
        }
        if (recvTerm is not null) ThrowIfOpenSequence(recvTerm.Type, $"'{inv.Syntax}'");
        // A comparer of the caller's choosing decides which keys are equal; the model only knows the default (#152).
        if (Verifiable.Shared.CheckedCodeRules.FrameworkNamespace(containing) is "System.Collections.Immutable" or "System.Linq" &&
            method.Parameters.Any(p => p.Type.OriginalDefinition.ToDisplayString() is
                "System.Collections.Generic.IEqualityComparer<T>" or "System.Collections.Generic.IComparer<T>"))
        {
            throw new ContractLoweringException($"'{inv.Syntax}' takes a comparer, which is not modelled: only the key type's default comparer is.");
        }

        var argValues = LowerInvocationArguments(inv, gamma, env, emitObligations, inlineDepth);

        if (TryLowerConstrainedTypeMember(inv, recvTerm, argValues, gamma, emitObligations, inlineDepth, out var constrainedResult))
        {
            return constrainedResult;
        }

        if (TryLowerResultFactory(inv, argValues, out var resultFactoryResult))
        {
            return resultFactoryResult;
        }

        if (TryLowerGetValueOrDefaultExtension(inv, recvTerm, argValues, gamma, emitObligations, out var getValueResult))
        {
            return getValueResult;
        }

        // 3. Members of an immutable dictionary, list, array or hash set (Smt/CfgSsaLowerer.Bcl.Collections.cs); the null receiver was checked above
        if (recvTerm is not null && TryLowerBclCollectionInvocation(inv, recvTerm, argValues, gamma, loc, emitObligations, env, out var collectionResult))
        {
            return collectionResult;
        }

        argValues = ShareRepeatedNumericArguments(inv, argValues);

        // 7. Math, double, float and decimal members the manifest lists (Smt/CfgSsaLowerer.Bcl.cs), then calendar arithmetic
        if (TryLowerBclInvocation(inv, recvTerm, argValues, gamma, loc, env, inlineDepth, emitObligations, out var bclResult))
        {
            return bclResult;
        }

        if (TryLowerUnlistedNumericInvocation(inv, argValues, gamma, loc, emitObligations, out var unlistedResult))
        {
            return unlistedResult;
        }

        if (TryLowerEqualsCall(inv, recvTerm, argValues, gamma, emitObligations, out var equalsResult))
        {
            return equalsResult;
        }

        (method, recvTerm) = ResolveVirtualCallTarget(inv, method, recvTerm);

        return LowerHelperCallOnce(method, recvTerm, argValues, gamma, loc, emitObligations, inlineDepth);
    }

    /// <summary>A call of a Spec member: Result, Implies, ForAll, Exists and Sum have a value; the annotations have none.</summary>
    private SmtTypedTerm LowerSpecIntrinsic(IInvocationOperation inv, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        var method = inv.TargetMethod;
        if (SpecArgumentStateChange(OriginalOperation(inv)) is { } specEffect)
        {
            throw new ContractLoweringException(specEffect);
        }

        if (method.Name == "Result")
        {
            return LowerSpecResult(method, env);
        }

        if (method.Name == "Implies" && inv.Arguments.Length == 2)
        {
            return LowerSpecImplies(inv, gamma, env, emitObligations, inlineDepth);
        }

        if (method.Name is "ForAll" or "Exists" && inv.Arguments.Length == 3)
        {
            return LowerSpecQuantifier(inv, isForAll: method.Name == "ForAll", gamma, env, emitObligations, inlineDepth);
        }

        if (method.Name == "Sum" && inv.Arguments.Length == 3)
        {
            return LowerSpecSum(inv, gamma, env, emitObligations, inlineDepth);
        }

        // Requires / RequiresWhen / Ensures / EnsuresWhen / LoopInvariant / Decreases are compile-time annotations processed outside statement simulation
        return new SmtTypedTerm("0", _compilation.GetSpecialType(SpecialType.System_Int32));
    }

    /// <summary>Spec.Result&lt;TResult&gt;(): the method's result, which only a postcondition may name.</summary>
    private static SmtTypedTerm LowerSpecResult(IMethodSymbol method, BlockEnv env)
    {
        if (env.SpecResult is null)
        {
            throw new ContractLoweringException("Spec.Result<TResult>() can only be used inside Spec.Ensures(...) or Spec.EnsuresWhen(...).");
        }
        if (method.TypeArguments.Length == 1 &&
            !SymbolEqualityComparer.Default.Equals(method.TypeArguments[0], env.SpecResult.Type))
        {
            throw new ContractLoweringException($"Spec.Result<{method.TypeArguments[0].Name}>() does not match method return type '{env.SpecResult.Type.Name}'.");
        }
        return env.SpecResult;
    }

    /// <summary>Spec.Implies(antecedent, consequent).</summary>
    private SmtTypedTerm LowerSpecImplies(IInvocationOperation inv, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        var ant = LowerExpression(GetOrderedArgOp(inv, 0), gamma, env, emitObligations, inlineDepth);
        // In code (obligations emitted) C# evaluates both arguments, so the consequent runs under the caller's path
        // condition; only in a specification is Implies a logical connective guarding its consequent.
        var consGamma = emitObligations ? gamma : CombineAnd(gamma, ant.Term);
        var cons = LowerExpression(GetOrderedArgOp(inv, 1), consGamma, env, emitObligations, inlineDepth);
        return new SmtTypedTerm($"(=> {ant.Term} {cons.Term})", _compilation.GetSpecialType(SpecialType.System_Boolean));
    }

    /// <summary>The framework models that must see the call before its receiver and arguments are lowered: Regex, LINQ, strings, parsing and formatting, tried in this order.</summary>
    private bool TryLowerEarlyTextOrQueryInvocation(IInvocationOperation inv, string gamma, BlockEnv env, bool emitObligations, int inlineDepth, out SmtTypedTerm result)
    {
        // 0a. Regex.IsMatch (must intercept BEFORE eagerly lowering inv.Instance so [GeneratedRegex] factory isn't treated as a helper call)
        if (TryLowerBclEarlyInvocation(inv, gamma, env, emitObligations, inlineDepth, BclModel.RegexIsMatch, out result))
        {
            return true;
        }

        // 0b. Pure LINQ over immutable sequences (must intercept BEFORE eagerly lowering lambda arguments)
        if (TryLowerBclEarlyInvocation(inv, gamma, env, emitObligations, inlineDepth, BclModel.LinqQuery, out result))
        {
            return true;
        }

        // 0c. String intrinsics (intercept before eager arg lowering so string.Join params arrays/spans are handled cleanly)
        if (TryLowerBclEarlyInvocation(inv, gamma, env, emitObligations, inlineDepth, BclModel.StringIntrinsic, out result))
        {
            return true;
        }

        // 0c'. TryParse with the invariant culture (#201, #227): only the text is lowered, the provider is checked by the gate
        if (TryLowerBclEarlyInvocation(inv, gamma, env, emitObligations, inlineDepth, BclModel.InvariantParse, out result))
        {
            return true;
        }

        // 0c''. Formatting with the invariant culture or constant format (#227): provider is checked by the gate
        if (TryLowerBclEarlyInvocation(inv, gamma, env, emitObligations, inlineDepth, BclModel.InvariantFormat, out result))
        {
            return true;
        }

        result = null!;
        return false;
    }

    /// <summary>The framework models that must see the call before its receiver and arguments are lowered: immutable collections and the default equality comparer, tried in this order.</summary>
    private bool TryLowerEarlyCollectionOrEqualityInvocation(IInvocationOperation inv, string gamma, BlockEnv env, bool emitObligations, int inlineDepth, out SmtTypedTerm result)
    {
        // 0d. ImmutableList.Create / ImmutableArray.Create with the items written out
        if (TryLowerBclEarlyInvocation(inv, gamma, env, emitObligations, inlineDepth, BclModel.ImmutableCreate, out result))
        {
            return true;
        }

        // 0e. The sequence operations of ImmutableList / ImmutableArray, which read a sequence argument under its conversion (#202)
        if (TryLowerBclEarlyInvocation(inv, gamma, env, emitObligations, inlineDepth, BclModel.ImmutableSequenceOperation, out result))
        {
            return true;
        }

        // 0f. The set algebra of ImmutableHashSet and the bulk updates of ImmutableDictionary, which read a collection argument (#202)
        if (TryLowerBclEarlyInvocation(inv, gamma, env, emitObligations, inlineDepth, BclModel.ImmutableSetAlgebra, out result))
        {
            return true;
        }

        // 0g. EqualityComparer<T>.Default.Equals(a, b), whose receiver is no value of the model (#228)
        if (TryLowerBclEarlyInvocation(inv, gamma, env, emitObligations, inlineDepth, BclModel.DefaultEquality, out result))
        {
            return true;
        }

        result = null!;
        return false;
    }

    /// <summary>Lowers the arguments in the order C# evaluates them, and returns their values in the order of the parameters.</summary>
    private List<SmtTypedTerm> LowerInvocationArguments(IInvocationOperation inv, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        var evaluated = new List<(int Ordinal, SmtTypedTerm Value)>(inv.Arguments.Length);
        foreach (var arg in inv.Arguments)
        {
            var v = arg.Parameter?.RefKind == RefKind.Out
                ? LowerOutArgumentEntry(arg, inv, emitObligations)
                : LowerExpression(arg.Value, gamma, env, emitObligations, inlineDepth);
            evaluated.Add((arg.Parameter?.Ordinal ?? evaluated.Count, _translator.ConvertTo(v, arg.Parameter?.Type ?? v.Type)));
        }
        // Roslyn supplies implicit default arguments as bound operations. Evaluate in
        // C# order, but interpret the resulting values in formal parameter order.
        return evaluated.OrderBy(a => a.Ordinal).Select(a => a.Value).ToList();
    }

    /// <summary>The generated From of a constrained type: builds the value, and checks the preconditions and the type's rule.</summary>
    private SmtTypedTerm LowerGeneratedFrom(IInvocationOperation inv, ITypeSymbol underlying, SmtCompositeInfo refComp, SmtTypedTerm? recvTerm, SmtTypedTerm argValue, string gamma, bool emitObligations)
    {
        var method = inv.TargetMethod;
        var containing = method.ContainingType;
        var loc = inv.Syntax.GetLocation();

        var arg = _translator.ConvertTo(argValue, underlying);
        if (!_expandingCalls.Add(method.OriginalDefinition))
            throw new ContractLoweringException($"Recursive specification expansion of '{method.Name}' is not supported.");
        var made = new SmtTypedTerm($"({refComp.ConstructorName} {arg.Term})", containing);
        try
        {
            CheckMethodRequires(method, recvTerm, new[] { arg }, gamma, loc);
            // The generated From's `Spec.Requires(IsValid(value))` is not in the metadata (generators do not
            // see each other's output), so for a type of another assembly it is checked from the exported IsValid
            // (#104). A type whose IsValid was not exported is refused at the call (VER006).
            if (emitObligations && CrossAssemblyContractCache.IsForeign(_compilation, method))
            {
                var prevBoundary = _validityBoundary;
                _validityBoundary = $"argument 'value' of '{containing.Name}.From'";
                try
                {
                    EmitValueInvariantObligations(made, gamma, loc);
                }
                finally
                {
                    _validityBoundary = prevBoundary;
                }
            }
        }
        finally
        {
            _expandingCalls.Remove(method.OriginalDefinition);
        }
        return BindSsaValue("ref_" + SmtTypeSystem.SymbolPart(containing.Name), made);
    }

    /// <summary>From(value) and IsValid(value) of a [TypeAlias] or [Refined] type.</summary>
    private bool TryLowerConstrainedTypeMember(IInvocationOperation inv, SmtTypedTerm? recvTerm, List<SmtTypedTerm> argValues, string gamma, bool emitObligations, int inlineDepth, out SmtTypedTerm result)
    {
        var method = inv.TargetMethod;
        var containing = method.ContainingType;

        // 1. Constrained [TypeAlias<T>] / [Refined<T>]: From(value) and IsValid(value)
        if (containing is not null && SmtTypeSystem.TryGetConstrainedUnderlying(containing, out var underlying))
        {
            // Only the generator's From(underlying) builds the value directly; a From the project wrote is lowered as the
            // code it is (#305).
            if (method.Name == "From" && argValues.Count == 1 && IsGeneratedFrom(method, containing, underlying!) &&
                _types.TryGetComposite(containing, out var refComp))
            {
                result = LowerGeneratedFrom(inv, underlying!, refComp!, recvTerm, argValues[0], gamma, emitObligations);
                return true;
            }
            if (method.Name == "IsValid" && argValues.Count == 1 && inlineDepth < 8 &&
                SmtTypeSystem.TryExtractSingleReturnOperation(_compilation, method, out var isValidParam, out var isValidBody))
            {
                var valEnv = new BlockEnv();
                if (isValidParam is not null) valEnv.Vars[isValidParam] = _translator.ConvertTo(argValues[0], underlying!);
                result = LowerExpression(isValidBody!, gamma, valEnv, emitObligations: false, inlineDepth + 1);
                return true;
            }
        }

        result = null!;
        return false;
    }

    /// <summary>Result&lt;T, TError&gt;.Ok(value) and Fail(error).</summary>
    private bool TryLowerResultFactory(IInvocationOperation inv, List<SmtTypedTerm> argValues, out SmtTypedTerm result)
    {
        var method = inv.TargetMethod;
        var containing = method.ContainingType;

        // 2. Result<T, TError>.Ok(v) / Fail(e)
        if (containing is not null && string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsDefinitionName(containing), "Verifiable.Contracts.Result<T, TError>", StringComparison.Ordinal) &&
            _types.TryGetComposite(containing, out var resComp))
        {
            var tArg = containing.TypeArguments[0];
            var eArg = containing.TypeArguments[1];
            if (method.Name == "Ok" && argValues.Count == 1)
            {
                var vTerm = _translator.ConvertTo(argValues[0], tArg);
                result = BindSsaValue("resOk", new SmtTypedTerm($"({resComp!.ConstructorName} true {vTerm.Term} {_types.GetDefaultTerm(eArg)})", containing));
                return true;
            }
            if (method.Name == "Fail" && argValues.Count == 1)
            {
                var eTerm = _translator.ConvertTo(argValues[0], eArg);
                result = BindSsaValue("resFail", new SmtTypedTerm($"({resComp!.ConstructorName} false {_types.GetDefaultTerm(tArg)} {eTerm.Term})", containing));
                return true;
            }
        }

        result = null!;
        return false;
    }

    /// <summary>The extension method GetValueOrDefault(dictionary, key[, defaultValue]).</summary>
    private bool TryLowerGetValueOrDefaultExtension(IInvocationOperation inv, SmtTypedTerm? recvTerm, List<SmtTypedTerm> argValues, string gamma, bool emitObligations, out SmtTypedTerm result)
    {
        var method = inv.TargetMethod;
        var loc = inv.Syntax.GetLocation();

        // 3a. Extension method ImmutableDictionary/CollectionExtensions.GetValueOrDefault(dict, key[, defaultValue])
        if (recvTerm is null && method.Name == "GetValueOrDefault" && argValues.Count >= 2)
        {
            var dictArgOp = GetOrderedArgOp(inv, 0);
            while (dictArgOp is IConversionOperation dictConv) dictArgOp = dictConv.Operand;
            var dictType = dictArgOp.Type ?? argValues[0].Type;
            if (_types.TryGetDictionaryInfo(dictType, out _, out var extDictId, out var extKType, out var extVType))
            {
                CheckSourceNotNull(dictArgOp, argValues[0], gamma, $"'{inv.Syntax}'", emitObligations);
                ThrowIfKeyEqualityUnmodeled(extKType!, $"Looking up a key in '{inv.Syntax}'", collection: dictType);
                var dictRecv = argValues[0];
                var k = _translator.ConvertTo(argValues[1], extKType!);
                EmitDictionaryKeyNonNullObligation(k, $"Dictionary key must be non-null for '{inv.Syntax}'", loc, gamma, emitObligations);
                RequireDefaultComparers(new SmtTypedTerm(dictRecv.Term, dictType), $"'{inv.Syntax}'", loc, gamma, emitObligations);
                var def = argValues.Count == 3 ? _translator.ConvertTo(argValues[2], extVType!).Term : ZeroValue(extVType!, $"'{inv.Syntax}'").Term;
                EmitElementAssumptionsIfTrusted(dictRecv, $"(select (map_has_{extDictId} {dictRecv.Term}) {k.Term})",
                    new SmtTypedTerm($"(select (map_data_{extDictId} {dictRecv.Term}) {k.Term})", extVType!), loc);
                result = new SmtTypedTerm($"(ite (select (map_has_{extDictId} {dictRecv.Term}) {k.Term}) (select (map_data_{extDictId} {dictRecv.Term}) {k.Term}) {def})", extVType!);
                return true;
            }
        }

        result = null!;
        return false;
    }

    /// <summary>Names each argument of Abs, Max, Min, Clamp and Sign once, because their formulas use an argument more than once.</summary>
    private List<SmtTypedTerm> ShareRepeatedNumericArguments(IInvocationOperation inv, List<SmtTypedTerm> argValues)
    {
        var method = inv.TargetMethod;
        var containing = method.ContainingType;

        // Abs, Max, Min, Clamp and Sign use each argument more than once (`Max(a, b)` is `(ite (>= a b) a b)`), so a nested
        // call such as Max(1, Max(2, Max(3, ...))) doubled the formula at every level: 60 levels ran out of memory. A long
        // argument is named once (a define-fun, which Z3 expands as it reads), and the formula stays linear.
        if (method.IsStatic && method.Name is "Abs" or "Max" or "Min" or "Clamp" or "Sign" &&
            (Verifiable.Shared.CheckedCodeRules.FrameworkName(containing) is "System.Math" or "System.MathF" || containing?.SpecialType is
                SpecialType.System_Int32 or SpecialType.System_Int64 or SpecialType.System_UInt32 or SpecialType.System_UInt64 or
                SpecialType.System_Int16 or SpecialType.System_SByte or SpecialType.System_Byte or SpecialType.System_UInt16 or
                SpecialType.System_Decimal or SpecialType.System_Double or SpecialType.System_Single))
        {
            argValues = argValues.Select(v => ShareTerm("arg", v)).ToList();
        }

        return argValues;
    }

    /// <summary>A call of an instance Equals: a hand-written one must be verified, and a compiler-made one is structural equality.</summary>
    private bool TryLowerEqualsCall(IInvocationOperation inv, SmtTypedTerm? recvTerm, List<SmtTypedTerm> argValues, string gamma, bool emitObligations, out SmtTypedTerm result)
    {
        var method = inv.TargetMethod;
        var loc = inv.Syntax.GetLocation();

        if (method.Name == "Equals" && !method.IsStatic && recvTerm is not null && argValues.Count == 1 && StructuralModel.IsUserEquals(method))
        {
            // A hand-written Equals is user code (#131): it is run when it is verified, and refused otherwise, with the
            // verdict's text, as on every other route to it (==, a field, a tuple element).
            var userVerdict = _structure.Classify(method.ContainingType).Equate;
            if (!userVerdict.Conditional || !VerifiableSymbolHelpers.IsTrustedPureMethod(method))
            {
                throw new ContractLoweringException(
                    $"Equality on '{method.ContainingType.Name}' cannot be modeled: {userVerdict.Reason ?? $"'{method.ContainingType.Name}.Equals' is not [Verifiable], so its body is not proved"}.");
            }
        }
        else if (method.Name == "Equals" && !method.IsStatic && recvTerm is not null && argValues.Count == 1 &&
            (method.IsImplicitlyDeclared || method.DeclaringSyntaxReferences.Length == 0))
        {
            result = LowerStructuralEquals(inv, method, recvTerm, argValues[0], gamma, loc, emitObligations);
            return true;
        }

        result = null!;
        return false;
    }

    /// <summary>The implementation a virtual call runs, when the receiver's exact type is known; refuses the call when it is not.</summary>
    private (IMethodSymbol Method, SmtTypedTerm? Receiver) ResolveVirtualCallTarget(IInvocationOperation inv, IMethodSymbol method, SmtTypedTerm? recvTerm)
    {
        if (inv.Instance is not null && !method.IsStatic && inv.IsVirtual)
        {
            // A virtual call runs the receiver's implementation. It is known only when the receiver's type is: a sealed
            // class or a struct, seen through any reference or boxing conversion. A type parameter is never known,
            // even with `where T : struct` (#150): any struct may implement the interface its own way.
            var exactType = ExactReceiverType(inv.Instance, out var exactSeen, out var throughUpcast);
            if (exactType is null)
            {
                var shown = inv.Instance.Type is ITypeParameterSymbol tp ? $"type parameter '{tp.Name}'" : $"unsealed type '{inv.Instance.Type?.Name ?? method.ContainingType?.Name}'";
                throw new ContractLoweringException(
                    $"Virtual call to '{method.ContainingType?.Name}.{method.Name}' on {shown} cannot be verified: a non-[Verifiable] subclass or implementation may override it. Seal the type or method.");
            }
            if (ExactImplementation(exactType, method) is { } impl && !SymbolEqualityComparer.Default.Equals(impl, method))
            {
                method = impl;
                if (recvTerm is not null && exactSeen)
                {
                    recvTerm = ReceiverAsExactType(method, recvTerm, exactType, throughUpcast);
                }
            }
        }

        return (method, recvTerm);
    }

    /// <summary>The receiver as a value of its exact type: an upcast to a base class is undone, so that the override runs on the object itself.</summary>
    private SmtTypedTerm ReceiverAsExactType(IMethodSymbol method, SmtTypedTerm recvTerm, ITypeSymbol exactType, bool throughUpcast)
    {
        // A conversion to object or an interface keeps the object's term. An upcast to a base class kept only the
        // base class's fields (#243), so it is undone: the override runs on the object itself.
        var exactTerm = recvTerm.Term;
        if (throughUpcast && !_types.TryUndoUpcast(recvTerm.Term, _types.GetSort(exactType), out exactTerm))
        {
            throw new ContractLoweringException(
                $"Virtual call to '{method.ContainingType?.Name}.{method.Name}' through a conversion of '{exactType.Name}' is not modelled here; call it on the '{exactType.Name}' itself.");
        }
        return new SmtTypedTerm(exactTerm, exactType);
    }

    /// <summary>True when the receiver is a C# string, even if it was converted to an interface such as IEquatable&lt;string&gt;.</summary>
    private static bool IsStringTyped(IOperation? instance, SmtTypedTerm recvTerm)
    {
        if (recvTerm.Type.SpecialType == SpecialType.System_String)
            return true;
        var cur = instance;
        while (cur is IConversionOperation conv)
        {
            cur = conv.Operand;
            if (cur.Type?.SpecialType == SpecialType.System_String)
                return true;
        }
        return false;
    }

    /// <summary>
    /// A call to a helper: its contract, and the body of an expression-bodied <c>[Verifiable]</c> one. A member of generic
    /// code (a generic method, a member of a generic type) is expanded for the call's type arguments (#203): its contract
    /// and body take the sorts of the arguments, while what they do with a value of a type parameter stays what was
    /// proved for every type argument where the member is verified.
    /// </summary>
    private SmtTypedTerm LowerHelperCall(IMethodSymbol method, SmtTypedTerm? receiver, IReadOnlyList<SmtTypedTerm> args,
        string gamma, Location loc, bool implementationCall, int inlineDepth)
    {
        // A partial member of a constructed generic type (G<int>.F) has no implementing part of its own: the generic one's
        // code is lowered, under the type arguments of the member called.
        // A member of a generic type has the type arguments of the receiver's value, not of its static type (#347): its
        // contract, body and result are expanded with the parts the value has.
        var called = receiver is null ? method : _translator.MemberAsKnownOn(method, receiver.Type);
        method = PartialCallTarget(called);
        using var typeArguments = GenericMemberScope(called);
        var result = LowerHelperCallCore(method, receiver, args, gamma, loc, implementationCall, inlineDepth);
        return typeArguments is null ? result : new SmtTypedTerm(result.Term, _types.Resolve(result.Type));
    }

    /// <summary>
    /// Why a call to a <c>[Conditional]</c> method is not modelled, or null (#266). The compiler removes such a call, and the
    /// evaluation of its arguments with it, unless the condition symbol is defined where the call is compiled, which only
    /// the build knows: <c>Log(i++)</c> leaves <c>i</c> as it was when the symbol is not defined. A call is refused whether
    /// or not the symbol is defined. A <c>[Ghost]</c> lemma (<c>[Conditional("VERIFIABLE_SPEC")]</c>, removed from every
    /// build) changes nothing, so its call is modelled when its arguments change nothing either.
    /// </summary>
    private string? ConditionalCallReason(IInvocationOperation inv)
    {
        var method = inv.TargetMethod.ReducedFrom ?? inv.TargetMethod;
        if (!IsConditionalMethod(method))
        {
            return null;
        }

        var shown = $"'{method.ContainingType?.Name}.{method.Name}'";
        if (!VerifiableSymbolHelpers.IsGhostLemma(method, strippedAtRunTime: true))
        {
            return $"{shown} is [Conditional], so the compiler removes this call, and the evaluation of its arguments with it, unless its symbol " +
                   "is defined where the code is built, which the prover does not know. Remove [Conditional], or move the call out of verified code.";
        }

        // The arguments as written: in the control-flow graph `i ??= 1` is branches before the call, not part of it.
        foreach (var argument in OriginalOperation(inv).Arguments)
        {
            if (VerifiableSymbolHelpers.FirstStateChange(argument) is { } effect)
            {
                return $"{shown} is a [Ghost] lemma, so the compiler removes this call and the evaluation of its arguments with it, " +
                       $"and the argument '{argument.Syntax}' changes state ('{effect.Syntax}'). Do that before the call.";
            }
        }

        return null;
    }

    /// <summary>
    /// Why a <c>Spec.*</c> call is not modelled because an argument changes state, or null (#266). A contract is a fact the
    /// prover reads, not code it runs, and <c>Requires</c>, <c>Ensures</c>, <c>LoopInvariant</c> and the other annotations
    /// are <c>[Conditional]</c>, so the compiler removes them with their arguments: <c>Spec.Requires((x = 1) == 1)</c> leaves
    /// <c>x</c> as it was. Every argument of every <c>Spec</c> member must change nothing.
    /// </summary>
    private static string? SpecArgumentStateChange(IInvocationOperation inv)
    {
        foreach (var argument in inv.Arguments)
        {
            if (VerifiableSymbolHelpers.FirstStateChange(argument) is { } effect)
            {
                return $"'Spec.{inv.TargetMethod.Name}' has an argument that changes state ('{effect.Syntax}'), which a contract may not do: " +
                       "a specification is a fact the prover reads, not code it runs, and the compiler removes Requires, Ensures, LoopInvariant and Decreases " +
                       "with their arguments. Change the state before the contract.";
            }
        }

        return null;
    }

    /// <summary>
    /// <paramref name="inv"/> as written in the source (#266). An invocation of the control-flow graph has its arguments
    /// rewritten: an assignment under a conditional (<c>i ??= 1</c>, <c>a ? b = 1 : 0</c>) is moved to blocks before it.
    /// </summary>
    private IInvocationOperation OriginalOperation(IInvocationOperation inv)
    {
        if (inv.Syntax.SyntaxTree is { } tree && _compilation.ContainsSyntaxTree(tree) &&
            _compilation.GetSemanticModel(tree).GetOperation(inv.Syntax) is IInvocationOperation original)
        {
            return original;
        }

        return inv;
    }

    /// <summary>
    /// True when the compiler treats a call to <paramref name="method"/> as conditional: it, or the method it overrides,
    /// is marked <c>[Conditional]</c>.
    /// </summary>
    private static bool IsConditionalMethod(IMethodSymbol method)
    {
        for (var cur = method.OriginalDefinition; cur is not null; cur = cur.OverriddenMethod?.OriginalDefinition)
        {
            // By name, as the compiler recognizes this attribute (#250): it gives a type of this name the same meaning wherever it is declared.
            if (cur.GetAttributes().Any(a => string.Equals(a.AttributeClass?.ToDisplayString(), "System.Diagnostics.ConditionalAttribute", StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The method a call of <paramref name="method"/> runs (#252). A call binds to a partial method's defining declaration,
    /// which has no body; the implementing declaration's body, contract (and its parameters, which the contract names)
    /// and recursion are what run, so the call is lowered as a call of it. A partial method with no implementation is
    /// refused: the compiler removes the call, the evaluation of its arguments included, which the model does not do.
    /// A generic partial method (one with type parameters of its own) is refused too: its implementing part cannot be
    /// instantiated here. A partial member of a constructed generic type runs the implementing part of the generic
    /// type, which the caller lowers under the constructed type's arguments.
    /// </summary>
    private static IMethodSymbol PartialCallTarget(IMethodSymbol method)
    {
        if (VerifiableSymbolHelpers.IsUnimplementedPartialMethod(method))
        {
            throw new ContractLoweringException(
                $"'{method.ContainingType?.Name}.{method.Name}' is a partial method with no implementation, so the compiler removes this call and the evaluation of its arguments with it. Remove the call, or implement the method.");
        }

        if (VerifiableSymbolHelpers.PartialImplementation(method) is not { } impl)
        {
            return method;
        }

        if (method.IsGenericMethod)
        {
            throw new ContractLoweringException(
                $"'{method.ContainingType?.Name}.{method.Name}' is a generic partial method, whose implementing declaration is not followed here. Make it an ordinary method.");
        }

        return impl;
    }

    /// <summary>
    /// Expands generic code of <paramref name="member"/> for its type arguments (#203), until disposed; null when it has
    /// none. For a member of another assembly, the stubs its contracts, body and construction projection were compiled to
    /// are generic over its type parameters, and are expanded for them too.
    /// </summary>
    private IDisposable? GenericMemberScope(ISymbol member)
    {
        var typeArguments = _types.PushTypeArguments(member);
        if (typeArguments is not null)
        {
            try
            {
                // Generic code that compares values of a type parameter was proved for type arguments whose equality the model holds (#228).
                CheckInstantiationEquality(member);
            }
            catch
            {
                typeArguments.Dispose();
                throw;
            }
        }
        if (typeArguments is null || !CrossAssemblyContractCache.IsForeign(_compilation, member))
        {
            return typeArguments;
        }

        var stubs = new List<IMethodSymbol>();
        if (member is IMethodSymbol method)
        {
            if (CrossAssemblyContractCache.TryGetMethodSpecs(_compilation, method, out var requires, out var ensures))
            {
                stubs.AddRange(requires.Concat(ensures).Select(e => e.StubMethod));
            }
            if (method.MethodKind == MethodKind.Constructor)
            {
                stubs.AddRange(CrossAssemblyContractCache.GetConstructionProjection(_compilation, method).Values.Select(e => e.StubMethod));
            }
        }
        if (CrossAssemblyContractCache.TryGetBodyOperation(_compilation, member, out _, out _, out var bodyStub) && bodyStub is not null)
        {
            stubs.Add(bodyStub);
        }
        var scopes = new List<IDisposable> { typeArguments };
        foreach (var stub in stubs.Distinct<IMethodSymbol>(SymbolEqualityComparer.Default))
        {
            if (_types.PushStubTypeArguments(stub) is { } pushed) scopes.Add(pushed);
        }
        return new ScopeStack(scopes);
    }

    /// <summary>Disposes the scopes it holds, the last pushed first.</summary>
    private sealed class ScopeStack(List<IDisposable> scopes) : IDisposable
    {
        public void Dispose()
        {
            for (var i = scopes.Count - 1; i >= 0; i--) scopes[i].Dispose();
            scopes.Clear();
        }
    }

    private void RequireCheckedCodeOfImplementation(bool implementationCall, IMethodSymbol method)
    {
        if (implementationCall) RequireCheckedCode(method);
    }

    private SmtTypedTerm LowerHelperCallCore(IMethodSymbol method, SmtTypedTerm? receiver, IReadOnlyList<SmtTypedTerm> args,
        string gamma, Location loc, bool implementationCall, int inlineDepth)
    {
        // Code of another assembly is relied on only when that assembly recorded it as checked (#250). A call in a
        // contract does not run (contracts are compiled out): its meaning is the callee's body, lowered below, or none.
        RequireCheckedCodeOfImplementation(implementationCall, method);

        (args, receiver) = ShareLargeCallOperands(args, receiver);

        RefuseUnmodelledImplementationCall(method, implementationCall);

        if (implementationCall)
        {
            CheckRecursiveCall(method, receiver, args, gamma, loc);
        }

        var specs = ExtractMethodSpecs(_compilation, method, default);
        _errors.AddRange(specs.Errors);
        var calleeEnv = BindCalleeParameters(method, specs, receiver, args, gamma, loc);

        EmitArgumentValidityObligations(method, args, gamma, loc);
        // A call inside a contract or an expanded helper body runs in that code, which is checked where it is verified.
        if (implementationCall) EmitReceiverValidityObligations(method, receiver, gamma, loc);

        var calleeRequires = CheckMethodRequires(method, specs, calleeEnv, gamma, loc);

        var definition = TryLowerHelperDefinition(method, args, calleeEnv, gamma, implementationCall, inlineDepth);

        if (!implementationCall)
            return definition ?? throw new ContractLoweringException($"Unsupported method call '{method.ContainingType?.Name}.{method.Name}' inside specification.");

        if (method.MethodKind == MethodKind.Constructor && receiver is not null)
        {
            // `: this(...)` or `: base(...)`: what the called constructor guarantees about the object holds afterwards.
            AssumeConstructorEnsures(method, specs, calleeEnv, receiver, calleeRequires, gamma, loc, chained: true);
        }

        if (method.ReturnsVoid)
        {
            var none = new SmtTypedTerm("0", _compilation.GetSpecialType(SpecialType.System_Int32));
            // A [Ghost] lemma changes nothing, and its postconditions were proved where it is declared (#203).
            if (VerifiableSymbolHelpers.IsGhostLemma(method, strippedAtRunTime: false))
            {
                AssumeCalleeEnsures(method, specs, calleeEnv, null, calleeRequires, gamma, loc);
            }
            return none;
        }

        var retTerm = BindSsaValue("call_" + SmtTypeSystem.SymbolPart(method.Name),
            new SmtTypedTerm(_types.GetDefaultTerm(method.ReturnType), method.ReturnType),
            isFreshFreeSymbol: true);

        if (definition is not null)
            AddAssertion($"(=> {gamma} (= {retTerm.Term} {definition.Term}))", "HelperBody", method.Name, loc);
        AssumeHelperResultFacts(method, retTerm, gamma, loc);
        AssumeCalleeEnsures(method, specs, calleeEnv, retTerm, calleeRequires, gamma, loc);
        return retTerm;
    }

    /// <summary>Names a long argument and the receiver once, so that a callee that reads them many times stays linear in size.</summary>
    private (IReadOnlyList<SmtTypedTerm> Args, SmtTypedTerm? Receiver) ShareLargeCallOperands(IReadOnlyList<SmtTypedTerm> args, SmtTypedTerm? receiver)
    {
        // The contract and body read each argument as often as they name the parameter: a large argument is named once,
        // so nested expression-bodied helpers (`H2(a, b) => H1(H1(b, a), H1(a, b))`) grow linearly, not exponentially
        // (#218). The name is a define-fun, which the solver reads as the term itself.
        if (_inQuantifierDepth == 0 && _inSpecQuantifierDepth == 0 && args.Any(a => a.Term.Length > 48))
        {
            args = args.Select(a => ShareTerm("arg", a)).ToList();
        }
        if (receiver is not null && _inQuantifierDepth == 0 && _inSpecQuantifierDepth == 0)
        {
            receiver = ShareTerm("recv", receiver);
        }

        return (args, receiver);
    }

    /// <summary>Refuses a call that runs code the prover cannot see: a delegate, or a framework member with no model.</summary>
    private static void RefuseUnmodelledImplementationCall(IMethodSymbol method, bool implementationCall)
    {
        if (implementationCall && method.MethodKind == MethodKind.DelegateInvoke)
        {
            // The gatekeeper refuses delegate types (VER006); the prover cannot see the code a delegate runs either (#131).
            throw new ContractLoweringException(
                $"Calling the delegate '{method.ContainingType?.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' runs code the prover cannot see: it may throw, or return anything.");
        }

        if (implementationCall && VerifiableSymbolHelpers.IsUnmodelledFrameworkMember(method))
        {
            // A framework member that reaches here has no model of its own: its result would be a fresh value with no
            // check that the call does not throw (`char.IsDigit(s, i)` with a bad index, `Math.Round(x, 16)`) (#131).
            throw new ContractLoweringException(
                $"'{method.ContainingType?.Name}.{method.Name}' ({method.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)}) is a framework member the prover does not model: " +
                "it may throw, or return a value the prover cannot see.");
        }
    }

    /// <summary>Binds each argument to its parameter in a new environment for the callee, and checks the arguments of closed enum and [NonDefault] parameters.</summary>
    private BlockEnv BindCalleeParameters(IMethodSymbol method, MethodSpecs specs, SmtTypedTerm? receiver, IReadOnlyList<SmtTypedTerm> args, string gamma, Location loc)
    {
        var calleeEnv = new BlockEnv { ThisOverride = receiver };
        for (var i = 0; i < method.Parameters.Length && i < args.Count; i++)
        {
            calleeEnv.Vars[method.Parameters[i]] = args[i];
            // The callee's contract and body are written against the declaration's parameters, which differ from the
            // parameters of a constructed generic instantiation.
            if (method.OriginalDefinition.Parameters.Length == method.Parameters.Length)
                calleeEnv.Vars[method.OriginalDefinition.Parameters[i]] = args[i];
            if (IsClosedEnum(method.Parameters[i].Type, out var paramEnum, out var paramEnumVals))
            {
                EmitSafetyObligation("Precondition",
                    $"Closed enum argument '{method.Parameters[i].Name}' for '{method.ContainingType?.Name}.{method.Name}'",
                    loc, gamma, BuildClosedEnumFormula(args[i].Term, paramEnumVals),
                    $"Argument passed to closed enum parameter '{paramEnum!.Name}' must be a declared member.");
            }
            if (VerifiableSymbolHelpers.IsNonDefaultParameter(method.Parameters[i], _nonDefaultImmutableArrays) &&
                _types.TryGetSequenceInfo(args[i].Type, out _, out var argSeqId, out _, out var argIsImmArr) &&
                argIsImmArr)
            {
                EmitSafetyObligation("Precondition",
                    $"[NonDefault] argument '{method.Parameters[i].Name}' for '{method.ContainingType?.Name}.{method.Name}'",
                    loc, gamma, $"(not (seq_is_default_{argSeqId} {args[i].Term}))",
                    $"Parameter '{method.Parameters[i].Name}' is marked [NonDefault] and cannot receive default(ImmutableArray).");
            }
        }

        foreach (var req in specs.Requires)
        {
            if (req.StubMethod is not null)
            {
                CrossAssemblyContractCache.BindStubParameters(calleeEnv.Vars, method, req.StubMethod, args);
            }
        }

        foreach (var ens in specs.Ensures)
        {
            if (ens.StubMethod is not null)
            {
                CrossAssemblyContractCache.BindStubParameters(calleeEnv.Vars, method, ens.StubMethod, args);
            }
        }

        return calleeEnv;
    }

    /// <summary>The callee's body as a term, when the body is one that may stand for the call; otherwise null.</summary>
    private SmtTypedTerm? TryLowerHelperDefinition(IMethodSymbol method, IReadOnlyList<SmtTypedTerm> args, BlockEnv calleeEnv, string gamma, bool implementationCall, int inlineDepth)
    {
        var definitional = VerifiableSymbolHelpers.IsProved(method) &&
            !VerifiableSymbolHelpers.HasAttribute(method, VerifiableSymbolHelpers.GhostAttr);
        SmtTypedTerm? definition = null;
        if ((!implementationCall || definitional) && !method.ReturnsVoid &&
            !VerifiableSymbolHelpers.HasAttribute(method, VerifiableSymbolHelpers.PureAxiomAttr) &&
            UsesBitVectors(method) == _types.UseBitVec && RequiresNoOverflow(method) == _requireNoOverflow &&
            method.ContainingType is not null &&
            (!method.IsVirtual && !method.IsOverride || method.IsSealed || method.ContainingType.IsSealed) &&
            !method.ReturnsByRef && !method.ReturnsByRefReadonly && method.Parameters.All(p => p.RefKind == RefKind.None) &&
            inlineDepth < 8 && SmtTypeSystem.TryExtractSingleReturnOperation(_compilation, method, out _, out var body, out var bodyStubMethod, allowLeadingContracts: true) &&
            CanUseHelperBody(body!))
        {
            if (bodyStubMethod is not null)
            {
                CrossAssemblyContractCache.BindStubParameters(calleeEnv.Vars, method, bodyStubMethod, args);
            }

            try
            {
                // The helper's own check refuses this, and a method that is not checked is an error there (#250).
                if (FindRuntimeTypeDependence(body!, _compilation) is { } runtimeTypeReason) throw new ContractLoweringException(runtimeTypeReason);
                definition = _translator.ConvertTo(LowerExpression(body!, gamma, calleeEnv, emitObligations: false, inlineDepth + 1), method.ReturnType);
            }
            catch (ContractLoweringException) when (implementationCall)
            {
                // Non-definitional calls retain their usual modular interpretation: no definition of the result.
                definition = null;
            }
        }

        return definition;
    }

    /// <summary>Assumes what is known of a call's result from its type: the type's rules, a non-null type parameter, a [NonDefault] return.</summary>
    private void AssumeHelperResultFacts(IMethodSymbol method, SmtTypedTerm retTerm, string gamma, Location loc)
    {
        // A generic method's return was checked against its type parameter, which has no rules, so the rules of the type
        // argument are not assumed of it: `default(T)` or `new T()` may have made it (#145).
        var resultFromTypeParameter = MentionsTypeParameter((method.ReducedFrom ?? method).OriginalDefinition.ReturnType);
        if (resultFromTypeParameter) _withoutTypeRules++;
        try
        {
            EmitTypeAssumptions(retTerm, loc);
            AssumeStringReadInFits(retTerm, gamma, loc);
        }
        finally
        {
            if (resultFromTypeParameter) _withoutTypeRules--;
        }

        AssumeNonNullTypeParameterReturn(method, retTerm);

        if (!_nonDefaultImmutableArrays &&
            VerifiableSymbolHelpers.IsNonDefaultReturn(method, globalNonDefault: false) &&
            _types.TryGetSequenceInfo(retTerm.Type, out _, out var retSeqId, out _, out var retIsImmArr) &&
            retIsImmArr)
        {
            AddAssertion(
                $"(=> {gamma} (not (seq_is_default_{retSeqId} {retTerm.Term})))",
                "NonDefault",
                $"[NonDefault] return of '{method.ContainingType?.Name}.{method.Name}'",
                loc);
        }
    }

    /// <summary>Assumes the postconditions of a call (proved where the callee is declared), about its result <paramref name="retTerm"/>.</summary>
    private void AssumeCalleeEnsures(IMethodSymbol method, MethodSpecs specs, BlockEnv calleeEnv, SmtTypedTerm? retTerm,
        IReadOnlyList<string> calleeRequires, string gamma, Location loc)
    {
        if (specs.Ensures.Count > 0)
        {
            calleeEnv.SpecResult = retTerm;
            foreach (var ens in specs.Ensures)
            {
                if (ens.LambdaParam is not null && retTerm is not null)
                {
                    calleeEnv.Vars[ens.LambdaParam] = retTerm;
                }

                try
                {
                    var effectiveGamma = gamma;
                    if (ens.GuardCondition is not null)
                    {
                        var guardTerm = LowerExpression(ens.GuardCondition, gamma, calleeEnv, emitObligations: false);
                        effectiveGamma = CombineAnd(gamma, guardTerm.Term);
                    }
                    var ensTerm = LowerExpression(ens.BodyExpr, effectiveGamma, calleeEnv, emitObligations: false);
                    var ensLoc = ens.Location != Location.None ? ens.Location : loc;
                    _calleeGuarantees.Add(new CalleeGuarantee(
                        $"{method.ContainingType?.Name}.{method.Name}: {ens.DisplayText}",
                        ens.Because,
                        loc,
                        ensLoc,
                        calleeRequires.Aggregate(effectiveGamma, CombineAnd),
                        ensTerm.Term,
                        _assertions.Count,
                        _obligations.Count));
                    AddAssertion(
                        $"(=> {effectiveGamma} {ensTerm.Term})",
                        "CalleeEnsures",
                        $"{method.ContainingType?.Name}.{method.Name}: {ens.DisplayText}",
                        ensLoc,
                        ens.Because,
                        ens.Clause);
                }
                catch (ContractLoweringException ex)
                {
                    _errors.Add((ens.DisplayText, loc, ex.Message));
                }
            }
        }
    }

    /// <summary>
    /// Assumes a constructor's postconditions about the object it built, <paramref name="built"/>, as a method call
    /// assumes its callee's (#116). They were proved where the constructor's body ends (or, for one of another
    /// assembly, are what its metadata exports). For a <c>: base(...)</c> call, a postcondition that reads a virtual
    /// member is not assumed: the derived type may override it.
    /// </summary>
    private void AssumeConstructorEnsures(
        IMethodSymbol ctor,
        MethodSpecs specs,
        BlockEnv calleeEnv,
        SmtTypedTerm built,
        IReadOnlyList<string> calleeRequires,
        string gamma,
        Location loc,
        bool chained)
    {
        if (specs.Ensures.Count == 0) return;

        var ensEnv = calleeEnv.Clone();
        ensEnv.ThisOverride = built;
        ensEnv.SpecResult = built;
        var sameType = SymbolEqualityComparer.Default.Equals(ctor.ContainingType, built.Type);
        foreach (var ens in specs.Ensures)
        {
            if (chained && !sameType && ReadsOverridableMember(ens)) continue;
            if (ens.LambdaParam is not null)
            {
                ensEnv.Vars[ens.LambdaParam] = built;
            }

            try
            {
                var effectiveGamma = gamma;
                if (ens.GuardCondition is not null)
                {
                    var guardTerm = LowerExpression(ens.GuardCondition, gamma, ensEnv, emitObligations: false);
                    effectiveGamma = CombineAnd(gamma, guardTerm.Term);
                }

                var ensTerm = LowerExpression(ens.BodyExpr, effectiveGamma, ensEnv, emitObligations: false);
                var ensLoc = ens.Location != Location.None ? ens.Location : loc;
                var label = $"{ctor.ContainingType?.Name}.{ctor.ContainingType?.Name}: {ens.DisplayText}";
                _calleeGuarantees.Add(new CalleeGuarantee(
                    label,
                    ens.Because,
                    loc,
                    ensLoc,
                    calleeRequires.Aggregate(effectiveGamma, CombineAnd),
                    ensTerm.Term,
                    _assertions.Count,
                    _obligations.Count));
                AddAssertion($"(=> {effectiveGamma} {ensTerm.Term})", "CalleeEnsures", label, ensLoc, ens.Because, ens.Clause);
            }
            catch (ContractLoweringException)
            {
                // A postcondition that cannot be lowered here is not assumed, which only weakens what is known.
            }
        }
    }

    private static bool ReadsOverridableMember(EnsuresSpec ens) =>
        new[] { ens.BodyExpr, ens.GuardCondition }.Where(o => o is not null).SelectMany(o => o!.DescendantsAndSelf()).Any(o =>
            o is IMemberReferenceOperation { Member: { } m } && (m.IsVirtual || m.IsAbstract || m.IsOverride) ||
            o is IInvocationOperation { TargetMethod: { } t } && (t.IsVirtual || t.IsAbstract || t.IsOverride));

    private bool CanUseHelperBody(IOperation body) =>
        !body.DescendantsAndSelf().Any(op =>
            (op is IAssignmentOperation assign && !IsObjectOrWithInitializerAssignment(assign)) ||
            op is IIncrementOrDecrementOperation ||
            op is ILocalReferenceOperation ||
            (op is IAnonymousFunctionOperation anon && !IsLinqCallbackAnonymousFunction(anon)) ||
            op is IConversionOperation { OperatorMethod: not null } ||
            op is IBinaryOperation { OperatorMethod: { } binary } && !IsBuiltInValueOperator(binary) ||
            op is IUnaryOperation { OperatorMethod: { } unary } && !IsBuiltInValueOperator(unary) ||
            op is IObjectCreationOperation obj &&
                CalendarArithmetic.Classify(obj.Type) == CalendarTypeKind.None &&
                !_structure.IsProjection(obj));

    private static bool IsObjectOrWithInitializerAssignment(IAssignmentOperation assign) =>
        assign is ISimpleAssignmentOperation && assign.Parent is IObjectOrCollectionInitializerOperation;

    private static bool IsLinqCallbackAnonymousFunction(IAnonymousFunctionOperation anon)
    {
        for (var cur = anon.Parent; cur is not null; cur = cur.Parent)
        {
            if (cur is IArgumentOperation arg && arg.Parent is IInvocationOperation inv)
            {
                var orig = Verifiable.Shared.CheckedCodeRules.FrameworkName(inv.TargetMethod.ContainingType);
                if (orig is "System.Linq.Enumerable" or "System.Linq.ImmutableArrayExtensions")
                {
                    return true;
                }
                return string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(inv.TargetMethod.ContainingType), VerifiableSymbolHelpers.SpecTypeName, StringComparison.Ordinal) && inv.TargetMethod.Name is "ForAll" or "Exists" or "Sum";
            }
            if (cur is not (IDelegateCreationOperation or IConversionOperation))
            {
                return false;
            }
        }
        return false;
    }

    private static bool IsBuiltInValueOperator(IMethodSymbol method) =>
        method.ContainingType.SpecialType is SpecialType.System_Decimal or SpecialType.System_String ||
        CalendarArithmetic.Classify(method.ContainingType) != CalendarTypeKind.None ||
        method.IsImplicitlyDeclared && method.ContainingType.IsRecord;

    private void CheckMethodRequires(
        IMethodSymbol callee,
        SmtTypedTerm? recvTerm,
        IReadOnlyList<SmtTypedTerm> args,
        string gamma,
        Location callLoc)
    {
        var calleeSpecs = ExtractMethodSpecs(_compilation, callee, default);
        _errors.AddRange(calleeSpecs.Errors);

        if (calleeSpecs.Requires.Count == 0) return;

        using var typeArguments = GenericMemberScope(callee);
        var calleeEnv = new BlockEnv { ThisOverride = recvTerm };
        for (var i = 0; i < callee.Parameters.Length && i < args.Count; i++)
        {
            calleeEnv.Vars[callee.Parameters[i]] = args[i];
        }

        foreach (var req in calleeSpecs.Requires)
        {
            if (req.StubMethod is not null)
            {
                CrossAssemblyContractCache.BindStubParameters(calleeEnv.Vars, callee, req.StubMethod, args);
            }
        }

        CheckMethodRequires(callee, calleeSpecs, calleeEnv, gamma, callLoc);
    }

    /// <summary>Emits a goal for each callee precondition and returns them as formulas, guards included.</summary>
    private List<string> CheckMethodRequires(IMethodSymbol callee, MethodSpecs calleeSpecs, BlockEnv calleeEnv, string gamma, Location callLoc)
    {
        var lowered = new List<string>();
        foreach (var req in calleeSpecs.Requires)
        {
            try
            {
                var effectiveGamma = gamma;
                string? guard = null;
                if (req.GuardCondition is not null)
                {
                    guard = LowerSpecGoal(req.GuardCondition, gamma, calleeEnv).Term;
                    effectiveGamma = CombineAnd(gamma, guard);
                }

                var reqTerm = LowerSpecGoal(req.Condition, effectiveGamma, calleeEnv);
                lowered.Add(guard is null ? reqTerm.Term : $"(=> {guard} {reqTerm.Term})");
                var clauses = ExtractGoalClauses(req.Condition, effectiveGamma, calleeEnv);
                AddObligation(
                    "Precondition",
                    $"{req.DisplayText} on {callee.ContainingType?.Name}.{callee.Name}",
                    callLoc,
                    effectiveGamma,
                    reqTerm.Term,
                    req.Because,
                    contractLocation: req.Location,
                    contractLocationLabel: $"The callee precondition on `{callee.ContainingType?.Name}.{callee.Name}` is declared here:",
                    goalClauses: clauses);
            }
            catch (ContractLoweringException ex)
            {
                _errors.Add((req.DisplayText, callLoc, ex.Message));
            }
        }

        return lowered;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Compilation, object> RegexUseCache = new();
}
