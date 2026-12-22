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
            AssumeDefinitionOfNullCount(count, nullName);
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
        if (value.Type.NullableAnnotation != NullableAnnotation.NotAnnotated || _withoutTypeRules > 0 || MayBeNullWhateverItsType(value))
        {
            return nonNull;
        }

        // Past the depth of the entry check the fact is not assumed, so the value must be proved not null here.
        if (PastTheEntryCheck)
        {
            return nonNull;
        }

        AssumeEntryFact(nonNull, PremiseKind.NonNullReference, $"{value.Type.Name} is not null", loc);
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
            AssumeEntryFact($"(=> {guardCond} (and {nonNull} (>= ({count} {element.Term}) 0)))", PremiseKind.NonNullReference, $"{element.Type.Name} is not null", loc);
            return;
        }

        AssumeDomain($"(=> (and {guardCond} {nonNull}) (>= ({count} {element.Term}) 0))", PremiseKind.CollectionAxiom, $"{element.Type.Name}.Count >= 0", loc);
    }

    /// <summary>
    /// A collection a loop assigns: it is not null at the head of the loop when it was not null on entry, and each pass
    /// must keep it so (checked at the back edge, <see cref="CheckCollectionStaysNonNull"/>): an implicit loop invariant,
    /// as for a class or record local (#150).
    /// </summary>
    private void AssumeCollectionStaysNonNull(BasicBlock header, ISymbol symbol, SmtTypedTerm atHead, BlockEnv preEnv, Location loc)
    {
        if (!preEnv.Vars.TryGetValue(symbol, out var onEntry))
        {
            return;
        }

        // A local declared nullable may hold null at the head (`ImmutableList<int>? a`): nothing is assumed of it there.
        if (!TryGetCollectionCount(atHead.Type, out var count) ||
            symbol is ILocalSymbol { Type.NullableAnnotation: NullableAnnotation.Annotated } && !IsVarDeclaredLocal(symbol))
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
            AssumeConstruction($"(and (not (= {atHead.Term} {nullTerm})) (>= ({count} {atHead.Term}) 0))", PremiseKind.NonNullReference, $"'{symbol.Name}' stays not null", loc);
            _knownNonNullTerms.Add(atHead.Term);
            return;
        }

        var entered = $"(not (= {onEntry.Term} {nullTerm}))";
        vars.Add((symbol, entered));
        AssumeConstruction($"(=> {entered} (and (not (= {atHead.Term} {nullTerm})) (>= ({count} {atHead.Term}) 0)))", PremiseKind.NonNullReference, $"'{symbol.Name}' stays not null", loc);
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
    /// value may be null, or a null it was told is not there reaches it.
    /// </summary>
    private string? NonNullGoal(SmtTypedTerm value, ITypeSymbol destination, Func<bool> mayGiveNull) =>
        NonNullGoalCore(value, destination, mayGiveNull) is { } goal ? WithTypeParameterPremises(goal) : null;

    /// <summary>
    /// <paramref name="goal"/>, proved where each parameter of the method whose type is a type parameter is not null if that
    /// type parameter's type argument is not nullable (<see cref="TypeParameterNonNullableFact"/>): every use of the method
    /// gives such a type argument where the declaration says so (<see cref="CheckTypeArgumentsNotNullable"/>), and every
    /// caller proves its argument is not null then. That is a premise of the non-null goals only, not a fact of the method:
    /// a string given for the type parameter is not checked where it is handed over, so a dereference of such a value is
    /// still checked (#268).
    /// </summary>
    private string WithTypeParameterPremises(string goal)
    {
        var premises = new List<string>();
        foreach (var entry in _entryParamVars)
        {
            // An [AllowNull] parameter may be null whatever its type says: its callers need not prove it is not (ng45).
            if (entry.Key is IParameterSymbol { RefKind: RefKind.None or RefKind.In, Type: ITypeParameterSymbol { NullableAnnotation: NullableAnnotation.NotAnnotated } typeParameter } parameter &&
                !AllowsNull(parameter) &&
                _types.Resolve(typeParameter) is ITypeParameterSymbol { HasValueTypeConstraint: false, HasUnmanagedTypeConstraint: false })
            {
                premises.Add($"(=> {TypeParameterNonNullableFact(typeParameter)} (not {TypeParameterNullTest(entry.Value, typeParameter)}))");
            }
        }

        premises.AddRange(_typeParameterValuePremises);
        return premises.Count == 0 ? goal : $"(=> (and true {string.Join(" ", premises)}) {goal})";
    }

    /// <summary>
    /// The premises of <see cref="WithTypeParameterPremises"/> on values of a type parameter the model knows are not null
    /// where its type argument is not (<see cref="AssumeTypeParameterValueNotNull"/>), by the condition they hold under.
    /// </summary>
    private readonly List<string> _typeParameterValuePremises = [];
    private readonly HashSet<string> _typeParameterValuePremiseSet = [with(StringComparer.Ordinal)];

    /// <summary>
    /// A value of a type parameter that verified, annotated code proved not null where that type parameter's type argument
    /// is not nullable: what a verified method declared to return a non-nullable <c>T</c> returns (its return goal), a
    /// field of a record or class (every store is a goal), an element of a collection that came in with its type's rules
    /// (every element added is a goal). Like the method's own parameters, it is a premise of the non-null goals only, not
    /// a fact: a string given for the type parameter is not checked where it is handed over (#268). A value C#'s analysis
    /// alone says is not null is not one of these.
    /// </summary>
    private void AssumeTypeParameterValueNotNull(string guard, SmtTypedTerm value)
    {
        if (value.Type is not ITypeParameterSymbol { NullableAnnotation: NullableAnnotation.NotAnnotated } typeParameter ||
            _types.Resolve(typeParameter) is not ITypeParameterSymbol { HasValueTypeConstraint: false, HasUnmanagedTypeConstraint: false })
        {
            return;
        }

        // Nothing is assumed of the object a constructor builds, of a value a loop changes, or inside a quantifier.
        if (_withoutTypeRules > 0 || MayBeNullWhateverItsType(value) || _inSpecQuantifierDepth > 0 || PastTheEntryCheck)
        {
            return;
        }

        var premise = $"(=> {TypeParameterNonNullableFact(typeParameter)} (not {TypeParameterNullTest(value, typeParameter)}))";
        premise = string.Equals(guard, "true", StringComparison.Ordinal) ? premise : $"(=> {guard} {premise})";
        if (_typeParameterValuePremiseSet.Add(premise))
        {
            _typeParameterValuePremises.Add(premise);
        }

        if (_entryAssumptionDepth > 0)
        {
            RecordEntryAssumption("NonNullReference", Location.None);
        }
    }

    /// <summary>Whether <paramref name="parameter"/> is <c>[AllowNull]</c>: its value may be null whatever its type says.</summary>
    private static bool AllowsNull(IParameterSymbol parameter) => CageEntryContract.AllowsNull(parameter);

    private string? NonNullGoalCore(SmtTypedTerm value, ITypeSymbol destination, Func<bool> mayGiveNull)
    {
        if (!IsNonNullDestination(destination) || _knownNonNullTerms.Contains(value.Term))
        {
            return null;
        }

        if (value.Type.IsValueType || value.Type.SpecialType == SpecialType.System_String)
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

        if (value.Type.TypeKind == TypeKind.Delegate)
        {
            return null;
        }

        if (value.Type is not ITypeParameterSymbol typeParameter)
        {
            return mayGiveNull() ? $"(not (= {value.Term} {GetOrDeclareNullRefTerm(value.Type)}))" : null;
        }

        return TypeParameterValueNonNullGoal(value, typeParameter, destination, mayGiveNull);
    }

    /// <summary>
    /// <see cref="NonNullGoalCore"/> for a value of a type parameter. Where the model decides its null test (the type
    /// parameter is open, or its type argument is a value type, a record or a class), the goal is set always, not only where
    /// C#'s analysis says the value may be null (#268): that analysis takes as not null what an oblivious member gives.
    /// </summary>
    private string? TypeParameterValueNonNullGoal(SmtTypedTerm value, ITypeParameterSymbol typeParameter, ITypeSymbol destination, Func<bool> mayGiveNull)
    {
        var resolved = _types.Resolve(typeParameter);
        if (resolved is ITypeParameterSymbol || resolved.IsValueType || _types.TryGetNullTerm(resolved, out _))
        {
            return TypeParameterNonNullGoal(value, typeParameter, destination);
        }

        return MayBeNullForEveryTypeArgument(value, destination) || mayGiveNull() ? $"(not (= {value.Term} {GetOrDeclareNullRefTerm(resolved)}))" : null;
    }

    /// <summary>
    /// Whether <paramref name="value"/> is of a type parameter whose type argument may be nullable, and goes to another type
    /// (<paramref name="destination"/>, a <c>Shape</c>). It may be null whatever C#'s analysis says of it
    /// (<c>Q&lt;T&gt;(T x) where T : Shape?</c> reads <c>x!</c> as not null), and the goal must hold for every type argument,
    /// so it is set always (#268). Where it goes to the type parameter itself, the goal holds for a nullable type argument,
    /// and a value that came in as a <c>T</c> is not null for another.
    /// </summary>
    private bool MayBeNullForEveryTypeArgument(SmtTypedTerm value, ITypeSymbol destination) =>
        value.Type is ITypeParameterSymbol typeParameter && !TypeParameterIsNonNullable(typeParameter) &&
        !SymbolEqualityComparer.Default.Equals(destination, typeParameter) &&
        _types.Resolve(typeParameter) is { SpecialType: not SpecialType.System_String, TypeKind: not TypeKind.Delegate };

    /// <summary>
    /// The goal that a value of the type parameter <paramref name="typeParameter"/> is not null where it goes to
    /// <paramref name="destination"/> (the premises on the method's parameters are added by <see cref="WithTypeParameterPremises"/>).
    /// Where the value goes to the type parameter itself, the goal matters only where its type argument is not nullable
    /// (<c>T Id&lt;T&gt;(T a) =&gt; a</c>, <see cref="TypeParameterNonNullableFact"/>); anywhere else (a <c>Shape</c>), it
    /// must hold for every type argument (#268).
    /// </summary>
    private string TypeParameterNonNullGoal(SmtTypedTerm value, ITypeParameterSymbol typeParameter, ITypeSymbol destination)
    {
        var notNull = $"(not {TypeParameterNullTest(value, typeParameter)})";
        return SymbolEqualityComparer.Default.Equals(destination, typeParameter) ? $"(=> {TypeParameterNonNullableFact(typeParameter)} {notNull})" : notNull;
    }
}
