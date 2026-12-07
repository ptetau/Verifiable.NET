using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;

namespace Verifiable.Analyzers.Smt;

// #268: the null of an immutable collection (a list, a dictionary, a set, a stack or a queue) is modelled. Its constant
// (GetOrDeclareNullRefTerm) has a count of -1, which no collection has, and a collection is known to have a count of 0
// or more only where it is known not to be null: a value whose type says so and that comes in from outside (a parameter,
// a field of one, a call's result, an element; EmitTypeAssumptions), or one the code builds (whose count the model
// computes). A value whose type says it may be null (or says nothing: `#nullable disable`) is not assumed either way. So
// the goal that a collection is not null where a type says so is set at every hand-off and exit, and the solver decides
// it, following the code's control flow: no guess at where a null may come from is needed.
internal sealed partial class CfgSsaLowerer
{
    /// <summary>The loop variables of a collection type, by loop header, each with the fact that it was not null on entry (<see cref="AssumeCollectionStaysNonNull"/>).</summary>
    private readonly Dictionary<BasicBlock, List<(ISymbol Symbol, string Entered)>> _collectionLoopVars = [];

    /// <summary>
    /// The count function of <paramref name="type"/> when it is an immutable collection whose null the model represents (a
    /// reference type: not an <c>ImmutableArray</c>, a span or a memory, which are structs).
    /// </summary>
    private bool TryGetCollectionCount(ITypeSymbol type, out string countFunction)
    {
        countFunction = "";
        if (!_types.Resolve(type).IsReferenceType)
        {
            return false;
        }

        if (_types.TryGetSequenceInfo(type, out _, out var id, out _, out var isImmutableArray) && !isImmutableArray)
        {
            countFunction = "seq_count_" + id.ToString(CultureInfo.InvariantCulture);
        }
        else if (_types.TryGetDictionaryInfo(type, out _, out id, out _, out _))
        {
            countFunction = "map_count_" + id.ToString(CultureInfo.InvariantCulture);
        }
        else if (_types.TryGetSetInfo(type, out _, out id, out _))
        {
            countFunction = "set_count_" + id.ToString(CultureInfo.InvariantCulture);
        }
        else if (_types.TryGetStackQueueInfo(type, out _, out id, out _, out _))
        {
            countFunction = "sq_count_" + id.ToString(CultureInfo.InvariantCulture);
        }

        return countFunction.Length > 0;
    }

    /// <summary>The null constant of a collection sort, declared with its count of -1 (<see cref="TryGetCollectionCount"/>).</summary>
    private void DeclareCollectionNull(ITypeSymbol type, string nullName)
    {
        if (TryGetCollectionCount(type, out var count))
        {
            _decls.Add($"(assert (= ({count} {nullName}) (- 1)))");
        }
    }

    /// <summary>
    /// Whether <paramref name="value"/> is a collection the model builds (an <c>mk-</c> term: a collection expression, or the
    /// result of an operation on one), which is not null. Its count is computed, and is 0 or more where the collections it
    /// was built from are not null; a null one is refused where it is used (as a receiver, or as an argument of a
    /// parameter that is not nullable). The solver need not show that from the count, which can be hard to decide.
    /// </summary>
    private bool IsBuiltCollection(SmtTypedTerm value) =>
        value.Term.StartsWith("(mk-", StringComparison.Ordinal) && TryGetCollectionCount(value.Type, out _);

    /// <summary>
    /// For a collection that comes in from outside (<see cref="EmitTypeAssumptionsCore"/>): null when it is known not to be
    /// null, or its type says it is not (then that is assumed), otherwise the condition under which the facts about it
    /// hold, that it is not null.
    /// </summary>
    private string? AssumeCollectionNonNullOrGuard(SmtTypedTerm value, Location loc)
    {
        if (!TryGetCollectionCount(value.Type, out _))
        {
            return null;
        }

        if (_knownNonNullTerms.Contains(value.Term))
        {
            return null;
        }

        var nonNull = $"(not (= {value.Term} {GetOrDeclareNullRefTerm(value.Type)}))";
        if (value.Type.NullableAnnotation != NullableAnnotation.NotAnnotated || _withoutTypeRules > 0 || _withoutNonNullAnnotations > 0)
        {
            return nonNull;
        }

        AddAssertion(nonNull, "NonNullReference", $"{value.Type.Name} is not null", loc);
        _knownNonNullTerms.Add(value.Term);
        return null;
    }

    /// <summary><paramref name="formula"/>, under <paramref name="guard"/> when there is one.</summary>
    private static string Guarded(string? guard, string formula) => guard is null ? formula : $"(=> {guard} {formula})";

    /// <summary>
    /// An element (or a field read on demand) of a collection type: not null when its type says so, and its count is 0 or
    /// more when it is not null, under <paramref name="guardCond"/>.
    /// </summary>
    private void EmitCollectionElementAssumptions(string guardCond, SmtTypedTerm element, Location loc)
    {
        if (!TryGetCollectionCount(element.Type, out var count))
        {
            return;
        }

        var nonNull = $"(not (= {element.Term} {GetOrDeclareNullRefTerm(element.Type)}))";
        if (element.Type.NullableAnnotation == NullableAnnotation.NotAnnotated)
        {
            AddAssertion($"(=> {guardCond} (and {nonNull} (>= ({count} {element.Term}) 0)))", "NonNullReference", $"{element.Type.Name} is not null", loc);
            return;
        }

        AddAssertion($"(=> (and {guardCond} {nonNull}) (>= ({count} {element.Term}) 0))", "CollectionAxiom", $"{element.Type.Name}.Count >= 0", loc);
    }

    /// <summary>
    /// A collection a loop assigns: it is not null at the head of the loop when it was not null on entry, and each pass
    /// must keep it so (checked at the back edge, <see cref="CheckCollectionStaysNonNull"/>): an implicit loop invariant,
    /// as for a class or record local (#150).
    /// </summary>
    private void AssumeCollectionStaysNonNull(BasicBlock header, ISymbol symbol, SmtTypedTerm atHead, SmtTypedTerm onEntry, Location loc)
    {
        if (!TryGetCollectionCount(atHead.Type, out var count))
        {
            return;
        }

        var nullTerm = GetOrDeclareNullRefTerm(atHead.Type);
        if (!_collectionLoopVars.TryGetValue(header, out var vars))
        {
            vars = [];
            _collectionLoopVars[header] = vars;
        }

        // Known not null on entry: then it is so at the head (the facts about it need no guard, which keeps the
        // quantified ones simple for the solver).
        if (_knownNonNullTerms.Contains(onEntry.Term))
        {
            vars.Add((symbol, "true"));
            AddAssertion($"(and (not (= {atHead.Term} {nullTerm})) (>= ({count} {atHead.Term}) 0))", "NonNullReference", $"'{symbol.Name}' stays not null", loc);
            _knownNonNullTerms.Add(atHead.Term);
            return;
        }

        var entered = $"(not (= {onEntry.Term} {nullTerm}))";
        vars.Add((symbol, entered));
        AddAssertion($"(=> {entered} (and (not (= {atHead.Term} {nullTerm})) (>= ({count} {atHead.Term}) 0)))", "NonNullReference", $"'{symbol.Name}' stays not null", loc);
    }

    /// <summary>The back-edge goals of <see cref="AssumeCollectionStaysNonNull"/>.</summary>
    private void CheckCollectionStaysNonNull(BasicBlock header, BlockEnv env, string gamma, Location loc)
    {
        if (!_collectionLoopVars.TryGetValue(header, out var vars))
        {
            return;
        }

        foreach (var (symbol, entered) in vars)
        {
            if (env.Vars.TryGetValue(symbol, out var next) && !_knownNonNullTerms.Contains(next.Term))
            {
                AddObligation("LoopInvariantStep", $"'{symbol.Name}' is not null preservation", loc, gamma,
                    string.Equals(entered, "true", StringComparison.Ordinal) ? $"(not (= {next.Term} {GetOrDeclareNullRefTerm(next.Type)}))" : $"(=> {entered} (not (= {next.Term} {GetOrDeclareNullRefTerm(next.Type)})))",
                    $"'{symbol.Name}' was not null when the loop began, so the loop assumes it stays not null on every iteration.");
            }
        }
    }

    /// <summary>
    /// Whether a value of <paramref name="type"/> is assumed not null where it arrives: a reference type (or a type
    /// parameter that may be one) that is not nullable. A string is left out (its null is modelled and checked where it is
    /// dereferenced), and so is a delegate (refused where it is called).
    /// </summary>
    private static bool IsNonNullDestination(ITypeSymbol type)
    {
        if (type.NullableAnnotation != NullableAnnotation.NotAnnotated || type.IsValueType)
        {
            return false;
        }

        if (type.SpecialType == SpecialType.System_String || type.TypeKind == TypeKind.Delegate)
        {
            return false;
        }

        return type is not ITypeParameterSymbol { HasValueTypeConstraint: true } and not ITypeParameterSymbol { HasUnmanagedTypeConstraint: true };
    }

    /// <summary>
    /// The goal that <paramref name="value"/> is not null where it goes to <paramref name="destination"/>, or null when
    /// there is none. A record or class, and an immutable collection, have a null of their own in the model, so the goal is
    /// set always and the solver decides it. A value of a type parameter has a null test of its own
    /// (<see cref="TypeParameterNullTest"/>), and another reference type (an array, an interface) an unconstrained null,
    /// so there the goal is set where the code can give null (<paramref name="mayGiveNull"/>): C#'s analysis says the
    /// value may be null, or a null it was told is not there reaches it. With <paramref name="producerOnly"/> that holds
    /// for every type (<see cref="LambdaReturnTarget"/>).
    /// </summary>
    private string? NonNullGoal(SmtTypedTerm value, ITypeSymbol destination, Func<bool> mayGiveNull, bool producerOnly = false)
    {
        if (!IsNonNullDestination(destination) || _knownNonNullTerms.Contains(value.Term))
        {
            return null;
        }

        if (value.Type.IsValueType || value.Type.SpecialType == SpecialType.System_String || producerOnly && !mayGiveNull())
        {
            return null;
        }

        if (_types.TryGetNullTerm(value.Type, out var modelled))
        {
            return $"(not (= {value.Term} {modelled}))";
        }

        if (TryGetCollectionCount(value.Type, out _))
        {
            return IsBuiltCollection(value) ? null : $"(not (= {value.Term} {GetOrDeclareNullRefTerm(value.Type)}))";
        }

        if (value.Type.TypeKind == TypeKind.Delegate || !mayGiveNull())
        {
            return null;
        }

        if (value.Type is ITypeParameterSymbol typeParameter)
        {
            var resolved = _types.Resolve(typeParameter);
            if (resolved is ITypeParameterSymbol || resolved.IsValueType || _types.TryGetNullTerm(resolved, out _))
            {
                return TypeParameterNonNullGoal(value, typeParameter);
            }

            return $"(not (= {value.Term} {GetOrDeclareNullRefTerm(resolved)}))";
        }

        return $"(not (= {value.Term} {GetOrDeclareNullRefTerm(value.Type)}))";
    }

    /// <summary>
    /// The goal that a value of the type parameter <paramref name="typeParameter"/> is not null. It matters only where the
    /// type argument is not nullable, and there every argument of that type was proved not null by the caller; so it is
    /// asked given that the method's parameters of the type parameter are not null (which generic code may not assume
    /// otherwise: the type argument may be nullable).
    /// </summary>
    private string TypeParameterNonNullGoal(SmtTypedTerm value, ITypeParameterSymbol typeParameter)
    {
        var goal = $"(not {TypeParameterNullTest(value, typeParameter)})";
        var premises = _entryParamVars
            .Where(p => p.Key is IParameterSymbol { RefKind: RefKind.None or RefKind.In, Type.NullableAnnotation: NullableAnnotation.NotAnnotated } parameter &&
                        SymbolEqualityComparer.Default.Equals(parameter.Type, typeParameter))
            .Select(p => $"(not {TypeParameterNullTest(p.Value, typeParameter)})")
            .ToList();
        return premises.Count == 0 ? goal : $"(=> (and true {string.Join(" ", premises)}) {goal})";
    }
}
