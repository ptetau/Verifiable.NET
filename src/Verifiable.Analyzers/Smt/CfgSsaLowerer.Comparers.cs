using System;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Bcl;

namespace Verifiable.Analyzers.Smt;

// The comparers of the hashed and sorted collections (#267). An ImmutableHashSet, ImmutableDictionary, ImmutableSortedSet or
// ImmutableSortedDictionary compares (orders) its keys with the comparer it was built with, and a dictionary its values with a
// value comparer (SetItem keeps the old value when the new one equals it). The model gives the members the meaning of the
// default comparers, so it may do so only for a value it knows uses them. Each value carries that knowledge as flags in its sort
// (set_dflt, map_kdflt, map_vdflt): Empty and Create() set them, every operation that builds a collection from another keeps the
// other's (.NET keeps the comparers through Add, Remove, SetItem, Clear and the set algebra), and a value the method did not
// build (a parameter, a field, an element, the result of a call) has them unknown. A member whose answer depends on a comparer
// asks for its flag as a precondition (RequireDefaultComparers), so a lookup or an update of a collection that came in is
// refused unless the method states the comparer: Spec.Requires(s.KeyComparer == EqualityComparer<T>.Default) (Comparer<T>.Default
// for a sorted collection, and also d.ValueComparer == EqualityComparer<V>.Default where the values are compared). Only that
// comparison is modelled (TryLowerComparerIsDefault); it reads the flag, and it is true at run time exactly when the collection
// uses the default comparer, whose meaning the model has. A comparer is not checked where a contract is only assumed (a
// postcondition of a call, an invariant): a lookup there reads the membership the model holds, which nothing the method does
// can observe without its own check. Count, IsEmpty and identity do not depend on a comparer.

internal sealed partial class CfgSsaLowerer
{
    /// <summary>The flag that <paramref name="collection"/> compares its keys with the default comparer, or null when it is no hashed or sorted collection.</summary>
    private string? KeyComparerIsDefault(SmtTypedTerm collection)
    {
        if (_types.TryGetSetInfo(collection.Type, out _, out var setId, out _))
            return FormattableString.Invariant($"(set_dflt_{setId} {collection.Term})");
        if (_types.TryGetDictionaryInfo(collection.Type, out _, out var dictId, out _, out _))
            return FormattableString.Invariant($"(map_kdflt_{dictId} {collection.Term})");
        return null;
    }

    /// <summary>The comparer flags of <paramref name="collection"/>, as the trailing arguments of its sort's constructor (a collection built from it keeps them).</summary>
    private string ComparerFields(SmtTypedTerm collection)
    {
        if (_types.TryGetSetInfo(collection.Type, out _, out var setId, out _))
            return FormattableString.Invariant($"(set_dflt_{setId} {collection.Term})");
        if (_types.TryGetDictionaryInfo(collection.Type, out _, out var dictId, out _, out _))
            return FormattableString.Invariant($"(map_kdflt_{dictId} {collection.Term}) (map_vdflt_{dictId} {collection.Term})");
        throw new InvalidOperationException($"'{collection.Type}' is not a hashed or sorted collection.");
    }

    /// <summary>
    /// The precondition of a member whose answer depends on the comparer of <paramref name="collection"/>: that it is the default comparer
    /// for the keys and, with <paramref name="values"/>, for a dictionary's values too (#267).
    /// </summary>
    private void RequireDefaultComparers(SmtTypedTerm collection, string what, Location loc, string gamma, bool emitObligations, bool values = false)
    {
        var keyFlag = KeyComparerIsDefault(collection) ??
            throw new InvalidOperationException($"'{collection.Type}' is not a hashed or sorted collection.");
        if (!ChecksThrowingOperations(emitObligations))
        {
            return;
        }

        var goal = keyFlag;
        var needs = ComparerCheckText(collection.Type, valueComparer: false);
        if (values && _types.TryGetDictionaryInfo(collection.Type, out _, out var dictId, out _, out _))
        {
            goal = FormattableString.Invariant($"(and {keyFlag} (map_vdflt_{dictId} {collection.Term}))");
            needs += " and " + ComparerCheckText(collection.Type, valueComparer: true);
        }

        EmitSafetyObligation("Precondition",
            $"{what} gives the default comparer's answer only: the collection must use it ({needs}). A collection that was not built here from Empty may use any comparer; state it with Spec.Requires",
            loc, gamma, goal);
    }

    /// <summary>The C# check that a collection of <paramref name="collectionType"/> uses the default comparer, as the obligations name it.</summary>
    private static string ComparerCheckText(ITypeSymbol collectionType, bool valueComparer)
    {
        if (collectionType is not INamedTypeSymbol { TypeArguments.Length: > 0 } named)
            return valueComparer ? "ValueComparer == EqualityComparer<V>.Default" : "KeyComparer == EqualityComparer<T>.Default";
        if (valueComparer)
            return $"ValueComparer == EqualityComparer<{named.TypeArguments[named.TypeArguments.Length - 1].ToDisplayString()}>.Default";
        var kind = IsSortedCollection(collectionType) ? "Comparer" : "EqualityComparer";
        return $"KeyComparer == {kind}<{named.TypeArguments[0].ToDisplayString()}>.Default";
    }

    /// <summary>
    /// <c>c.KeyComparer == EqualityComparer&lt;K&gt;.Default</c> (<c>Comparer&lt;K&gt;.Default</c> for a sorted collection), or <c>d.ValueComparer ==
    /// EqualityComparer&lt;V&gt;.Default</c>, or the same with <c>!=</c>: the comparer flag of the collection (#267). <c>Default</c> is one object
    /// per type, every collection built from <c>Empty</c> holds it, and only a collection that holds it compares as the model does.
    /// </summary>
    private bool TryLowerComparerIsDefault(IBinaryOperation bin, string gamma, BlockEnv env, bool emitObligations, int inlineDepth, out SmtTypedTerm result)
    {
        result = default!;
        if (!BclTrust.TryMatchComparerDefaultCheck(bin, out var comparerRead) || comparerRead.Instance is not { } instance)
        {
            return false;
        }

        var collection = LowerExpression(instance, gamma, env, emitObligations, inlineDepth);
        CheckReceiverNotNull(collection, instance, comparerRead.Syntax, "Property access", gamma, emitObligations);
        string? flag = null;
        if (string.Equals(comparerRead.Property.Name, "ValueComparer", StringComparison.Ordinal))
        {
            if (_types.TryGetDictionaryInfo(collection.Type, out _, out var dictId, out _, out _))
                flag = FormattableString.Invariant($"(map_vdflt_{dictId} {collection.Term})");
        }
        else
        {
            flag = KeyComparerIsDefault(collection);
        }

        if (flag is null)
        {
            throw new ContractLoweringException($"'{bin.Syntax}' is not modelled: '{collection.Type.ToDisplayString()}' is not a collection whose comparer the model follows.");
        }

        var boolType = _compilation.GetSpecialType(SpecialType.System_Boolean);
        result = new SmtTypedTerm(bin.OperatorKind == BinaryOperatorKind.NotEquals ? $"(not {flag})" : flag, boolType);
        return true;
    }

    /// <summary>
    /// The value a dictionary holds for a key after <c>SetItem(key, value)</c>: <c>value</c>, unless the key was there (<paramref name="present"/>) and its
    /// old value equals <c>value</c> under <c>EqualityComparer&lt;V&gt;.Default</c>, when .NET keeps the dictionary as it was, old value and all. That
    /// differs from <c>value</c> only where <c>Equals</c> is coarser than the model's own equality: <c>0.0</c> and <c>-0.0</c>, two
    /// <c>DateTimeOffset</c>s at one instant, a type with its own <c>Equals</c>. Where the model does not hold the type's <c>Equals</c>, either
    /// may be kept (<paramref name="freshChoice"/>), unless the type compares by reference, where equal values are one object.
    /// </summary>
    private string SetItemValue(string present, string oldValue, string newValue, ITypeSymbol valueType, Func<string> freshChoice)
    {
        var reason = _structure.EqualityReason(valueType, viaOperator: false);
        if (reason is null)
        {
            var equal = EqualityTerm(oldValue, newValue, valueType);
            return string.Equals(equal, $"(= {oldValue} {newValue})", StringComparison.Ordinal) ? newValue : $"(ite (and {present} {equal}) {oldValue} {newValue})";
        }

        if (InitializerProjection.UsesReferenceEquality(valueType) && string.Equals(reason, StructuralModel.ByReferenceReason(valueType), StringComparison.Ordinal))
        {
            return newValue;
        }

        return $"(ite (and {present} {freshChoice()}) {oldValue} {newValue})";
    }
    /// <summary>
    /// <c>Clear()</c> of a hashed or sorted collection: the collection itself when it is empty, else an empty one with the same comparers, which
    /// is <c>Empty</c> (the same object) when they are the defaults. .NET keeps the comparers; an empty hash set that is not <c>Empty</c> (a set
    /// whose last item was removed) is returned as it is, not as <c>Empty</c>.
    /// </summary>
    private SmtTypedTerm ClearedCollection(SmtTypedTerm collection)
    {
        string count, emptied;
        if (_types.TryGetSetInfo(collection.Type, out var setSort, out var setId, out var elem))
        {
            var dflt = FormattableString.Invariant($"(set_dflt_{setId} {collection.Term})");
            count = FormattableString.Invariant($"(set_count_{setId} {collection.Term})");
            emptied = $"(mk-{setSort} ((as const (Array {_types.GetSort(elem!)} Bool)) false) 0 (ite {dflt} {SmtTypeSystem.EmptyIdentity} {NewCollectionIdentity()}) {dflt})";
        }
        else if (_types.TryGetDictionaryInfo(collection.Type, out var mapSort, out var dictId, out var kType, out var vType))
        {
            var kSort = _types.GetSort(kType!);
            var keys = FormattableString.Invariant($"(map_kdflt_{dictId} {collection.Term})");
            var values = FormattableString.Invariant($"(map_vdflt_{dictId} {collection.Term})");
            count = FormattableString.Invariant($"(map_count_{dictId} {collection.Term})");
            emptied = $"(mk-{mapSort} ((as const (Array {kSort} {_types.GetSort(vType!)})) {_types.GetDefaultTerm(vType!)}) ((as const (Array {kSort} Bool)) false) 0 " +
                      $"(ite (and {keys} {values}) {SmtTypeSystem.EmptyIdentity} {NewCollectionIdentity()}) {keys} {values})";
        }
        else
        {
            throw new InvalidOperationException($"'{collection.Type}' is not a hashed or sorted collection.");
        }

        return BindSsaValue("cleared", new SmtTypedTerm($"(ite (= {count} 0) {collection.Term} {emptied})", collection.Type));
    }

    /// <summary>A fresh boolean the model leaves open.</summary>
    private string FreshBool(string prefix)
    {
        if (_inQuantifierDepth > 0)
        {
            throw new ContractLoweringException("Updating an immutable dictionary inside a quantified LINQ predicate is not supported.");
        }

        var name = FormattableString.Invariant($"ssa_{++_ssaCounter}_{prefix}");
        _decls.Add($"(declare-const {name} Bool)");
        return name;
    }
}
