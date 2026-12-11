using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Bcl;

namespace Verifiable.Analyzers.Smt;

// The handlers of the immutable collection and LINQ models (#131, step A2c): ImmutableEmpty, ImmutableCreate,
// ImmutableSequenceUpdate, ImmutableSequenceProperty, ImmutableIndexer, ImmutableDictionaryOperation, ImmutableSetOperation, LinqQuery.
// The lowering is what LowerInvocation, LowerPropertyReference and TryLowerLinqInvocation did by name; only the way it is reached changed.
// The null-receiver check (CheckReceiverNotNull in LowerInvocation) still runs once, before any of these handlers.

internal sealed partial class CfgSsaLowerer
{
    /// <summary><c>Empty</c> of an immutable collection (a static field or property): the empty sequence term, a known concrete sequence.</summary>
    internal bool LowerImmutableEmptyMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.ImmutableEmpty);
        var type = site.ResultType!;
        result = new SmtTypedTerm(_types.GetEmptySequenceTerm(type), type);
        if (_types.TryGetSequenceInfo(type, out _, out _, out _, out _))
        {
            _knownConcreteSequences[result.Term] = Array.Empty<SmtTypedTerm>();
        }

        return true;
    }

    /// <summary><c>ImmutableList.Create</c> and <c>ImmutableArray.Create</c> with the items written out, and the parameterless <c>ImmutableDictionary.Create</c> and <c>ImmutableHashSet.Create</c> (their <c>Empty</c>).</summary>
    internal bool LowerImmutableCreateMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.ImmutableCreate);
        return LowerImmutableCreate(site.Invocation!, site.Gamma, site.Env!, site.EmitObligations, site.InlineDepth, out result);
    }

    private bool LowerImmutableCreate(IInvocationOperation inv, string gamma, BlockEnv env, bool emitObligations, int inlineDepth, out SmtTypedTerm result)
    {
        result = default!;
        var method = inv.TargetMethod;
        if (inv.Arguments.Length == 0 &&
            Verifiable.Shared.CheckedCodeRules.FrameworkName(method.ContainingType?.OriginalDefinition) is "System.Collections.Immutable.ImmutableDictionary" or "System.Collections.Immutable.ImmutableHashSet")
        {
            // Create() returns the type's Empty instance (the same object, so the same identity).
            result = new SmtTypedTerm(_types.GetDefaultTerm(method.ReturnType), method.ReturnType);
            return true;
        }

        if (!_types.TryGetSequenceInfo(method.ReturnType, out var createSeqSort, out var createSeqId, out var createElemType, out var createIsImmArr))
        {
            return false;
        }

        if (inv.Arguments.Length == 0)
        {
            var empty = new SmtTypedTerm(_types.GetEmptySequenceTerm(method.ReturnType), method.ReturnType);
            _knownConcreteSequences[empty.Term] = Array.Empty<SmtTypedTerm>();
            result = empty;
            return true;
        }
        if (TryExtractImmutableCreateElements(inv, out var createOps))
        {
            var cur = new SmtTypedTerm(_types.GetEmptySequenceTerm(method.ReturnType), method.ReturnType);
            // Create with items builds a new list; with none it returns Empty, so an empty Create keeps Empty's identity.
            var identity = createIsImmArr || createOps.Count == 0 ? null : NewCollectionIdentity();
            var concrete = new List<SmtTypedTerm>(createOps.Count);
            for (var i = 0; i < createOps.Count; i++)
            {
                var ev = _translator.ConvertTo(LowerExpression(createOps[i], gamma, env, emitObligations, inlineDepth), createElemType!);
                concrete.Add(ev);
                cur = new SmtTypedTerm(
                    _types.BuildSequenceTerm(createSeqSort, $"(store (seq_elems_{createSeqId} {cur.Term}) {i} {ev.Term})", (i + 1).ToString(CultureInfo.InvariantCulture), createIsImmArr, isDefault: false, identity: identity),
                    method.ReturnType);
            }
            var bound = BindSsaValue("seqCreate", cur);
            _knownConcreteSequences[bound.Term] = concrete;
            result = bound;
            return true;
        }

        // An array that is not written out at the call may be null (Create throws ArgumentNullException) or anything
        // else the model does not follow (#152); other overloads (a span, a range of an array) are not modelled.
        throw new ContractLoweringException(
            $"'{inv.Syntax}' is not modelled: only Create with its items written out (Create(a, b), Create(new[] {{ a, b }}), Create([a, b])) is.");
    }

    /// <summary>
    /// <c>Create</c> of <c>ImmutableList</c> or <c>ImmutableArray</c> that the manifest does not list (the <c>params</c> array overload, which the
    /// A0 snapshot shows as refused for the arguments it probes, is modelled when the items are written out). It keeps its old path.
    /// </summary>
    private bool TryLowerUnlistedImmutableCreate(IInvocationOperation inv, string gamma, BlockEnv env, bool emitObligations, int inlineDepth, out SmtTypedTerm result)
    {
        result = default!;
        var method = inv.TargetMethod;
        return method.ContainingType?.OriginalDefinition.ToDisplayString() is
                   "System.Collections.Immutable.ImmutableList" or "System.Collections.Immutable.ImmutableArray" &&
               method.Name == "Create" &&
               LowerImmutableCreate(inv, gamma, env, emitObligations, inlineDepth, out result);
    }

    /// <summary>The LINQ members the manifest lists (<c>Any</c>, <c>All</c>, <c>Count</c>, <c>Select</c>, <c>Where</c>): the pipeline lowering of <c>TryLowerLinqInvocation</c>.</summary>
    internal bool LowerLinqQueryMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.LinqQuery);
        return TryLowerLinqInvocation(site.Invocation!, site.Gamma, site.Env!, site.EmitObligations, site.InlineDepth, out result);
    }

    /// <summary>
    /// A LINQ operator the manifest does not list: <c>GroupBy</c>, and the overloads of <c>Where</c> and <c>Select</c> it leaves out. They are
    /// refused with the message that names the operators a query may end in. Any other LINQ member is not modelled (false).
    /// </summary>
    private bool TryLowerUnlistedLinqOperator(IInvocationOperation inv)
    {
        var method = inv.TargetMethod;
        if (Verifiable.Shared.CheckedCodeRules.FrameworkName(method.ContainingType?.OriginalDefinition) is "System.Linq.Enumerable" or "System.Linq.ImmutableArrayExtensions" &&
            method.Name is "Where" or "Select" or "GroupBy")
        {
            ThrowIntermediateLinqOperator(inv);
        }

        return false;
    }

    private static void ThrowIntermediateLinqOperator(IInvocationOperation inv) =>
        throw new ContractLoweringException(
            $"Intermediate LINQ operator '{inv.TargetMethod.Name}' must be consumed by Any, All, or Count (or First, Last, Single, ElementAt, Min, Max, Sum, ToImmutableArray, ToImmutableList) in '{inv.Syntax}'.");

    /// <summary>
    /// A call of a member of an immutable dictionary, list, array or hash set. A member with a collection model in the manifest goes to its
    /// handler (false when the handler covers no such call, and the call goes on as it always did); one without keeps the key-equality check
    /// of the old path and the <c>GetValueOrDefault</c> lowering.
    /// </summary>
    private bool TryLowerBclCollectionInvocation(IInvocationOperation inv, SmtTypedTerm recvTerm, IReadOnlyList<SmtTypedTerm> argValues, string gamma, Location loc, bool emitObligations, BlockEnv env, out SmtTypedTerm result)
    {
        result = default!;
        if (BclRegistry.TryResolve(inv.TargetMethod, out var entry, out var handler) &&
            entry.Model is BclModel.ImmutableDictionaryOperation or BclModel.ImmutableSetOperation or BclModel.ImmutableSequenceUpdate or BclModel.ImmutableStackQueue)
        {
            var site = new BclSite
            {
                Entry = entry, Invocation = inv, Receiver = recvTerm, Arguments = argValues, Gamma = gamma, Location = loc, EmitObligations = emitObligations,
                Env = env,
            };
            return handler(this, site, out result);
        }

        return TryLowerUnlistedCollectionInvocation(inv, recvTerm, argValues, gamma, loc, emitObligations, out result);
    }

    /// <summary>
    /// The members of an immutable dictionary or set the manifest does not list (<c>TryGetValue</c>, <c>Union</c>, ...) are refused, but first
    /// the key type's equality is checked, so the refusal names the key type when that is what is unmodelled. A dictionary's
    /// <c>GetValueOrDefault</c> is lowered (no manifest entry: the A0 snapshot lists the extension, not a member of the dictionary).
    /// </summary>
    private bool TryLowerUnlistedCollectionInvocation(IInvocationOperation inv, SmtTypedTerm recvTerm, IReadOnlyList<SmtTypedTerm> argValues, string gamma, Location loc, bool emitObligations, out SmtTypedTerm result)
    {
        result = default!;
        var method = inv.TargetMethod;
        if (_types.TryGetDictionaryInfo(recvTerm.Type, out _, out var dictId, out var kType, out var vType))
        {
            if (!string.Equals(method.Name, "get_Count", StringComparison.Ordinal)) ThrowIfKeyEqualityUnmodeled(kType!, $"'{inv.Syntax}'", collection: recvTerm.Type);
            if (string.Equals(method.Name, "GetValueOrDefault", StringComparison.Ordinal) && argValues.Count >= 1)
            {
                var k = _translator.ConvertTo(argValues[0], kType!);
                EmitDictionaryKeyNonNullObligation(k, $"Dictionary key must be non-null for '{inv.Syntax}'", loc, gamma, emitObligations);
                RequireDefaultComparers(recvTerm, $"'{inv.Syntax}'", loc, gamma, emitObligations);
                var def = argValues.Count == 2 ? _translator.ConvertTo(argValues[1], vType!).Term : ZeroValue(vType!, $"'{inv.Syntax}'").Term;
                EmitElementAssumptionsIfTrusted(recvTerm, $"(select (map_has_{dictId} {recvTerm.Term}) {k.Term})",
                    new SmtTypedTerm($"(select (map_data_{dictId} {recvTerm.Term}) {k.Term})", vType!), loc);
                result = new SmtTypedTerm($"(ite (select (map_has_{dictId} {recvTerm.Term}) {k.Term}) (select (map_data_{dictId} {recvTerm.Term}) {k.Term}) {def})", vType!);
                return true;
            }
        }

        if (_types.TryGetSetInfo(recvTerm.Type, out _, out _, out var setElemType) && method.Name != "get_Count")
        {
            ThrowIfKeyEqualityUnmodeled(setElemType!, $"'{inv.Syntax}'", collection: recvTerm.Type);
        }

        return false;
    }

    /// <summary>
    /// <c>ContainsKey</c>, <c>Add</c>, <c>SetItem</c>, <c>Remove</c>, <c>TryGetValue</c>, <c>Clear</c> of an <c>ImmutableDictionary</c>, and the
    /// reads of its <c>Count</c> and <c>IsEmpty</c>. <c>GetValueOrDefault</c> is lowered by <c>LowerInvocation</c> (step 3a) when its dictionary is
    /// one; the handler refuses it otherwise (an <c>IImmutableDictionary</c> may be any implementation).
    /// </summary>
    internal bool LowerImmutableDictionaryMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.ImmutableDictionaryOperation);
        result = default!;
        if (site.Invocation is not { } inv)
        {
            return site.Member is IPropertySymbol prop &&
                   (TryReadEmptiness(site.Receiver!, prop.Name, out result) || TryReadModelledMember(site.Receiver!, prop.Name, site.Gamma, out result, prop));
        }

        if (site.Receiver is not { } recvTerm)
        {
            return false;
        }

        var method = inv.TargetMethod;
        var argValues = site.Arguments;
        var loc = site.Location;
        var gamma = site.Gamma;
        var emitObligations = site.EmitObligations;
        if (!_types.TryGetDictionaryInfo(recvTerm.Type, out var mapSort, out var dictId, out var kType, out var vType))
        {
            return false;
        }

        if (!string.Equals(method.Name, "get_Count", StringComparison.Ordinal)) ThrowIfKeyEqualityUnmodeled(kType!, $"'{inv.Syntax}'", collection: recvTerm.Type);
        ThrowIfOrderUnmodeled(recvTerm.Type, kType!, $"'{inv.Syntax}'");
        // #267: every member below but Clear compares keys, and SetItem compares the old value with the new one.
        if (method.Name is not ("Clear" or "get_Count"))
        {
            RequireDefaultComparers(recvTerm, $"'{inv.Syntax}'", loc, gamma, emitObligations, values: string.Equals(method.Name, "SetItem", StringComparison.Ordinal));
        }
        if (method.Name == "ContainsKey" && argValues.Count == 1)
        {
            var k = _translator.ConvertTo(argValues[0], kType!);
            EmitDictionaryKeyNonNullObligation(k, $"Dictionary key must be non-null for '{inv.Syntax}'", loc, gamma, emitObligations);
            result = new SmtTypedTerm($"(select (map_has_{dictId} {recvTerm.Term}) {k.Term})", _compilation.GetSpecialType(SpecialType.System_Boolean));
            return true;
        }
        if (method.Name == "Add" && argValues.Count == 2)
        {
            var k = _translator.ConvertTo(argValues[0], kType!);
            var v = _translator.ConvertTo(argValues[1], vType!);
            EmitDictionaryKeyNonNullObligation(k, $"Dictionary key must be non-null for '{inv.Syntax}'", loc, gamma, emitObligations);
            if (ChecksThrowingOperations(emitObligations))
            {
                EmitSafetyObligation("CollectionBounds", "Key not already present before ImmutableDictionary.Add", loc, gamma,
                    $"(not (select (map_has_{dictId} {recvTerm.Term}) {k.Term}))");
            }
            var updated = new SmtTypedTerm(
                FormattableString.Invariant($"(mk-{mapSort} (store (map_data_{dictId} {recvTerm.Term}) {k.Term} {v.Term}) (store (map_has_{dictId} {recvTerm.Term}) {k.Term} true) (ite (select (map_has_{dictId} {recvTerm.Term}) {k.Term}) (map_count_{dictId} {recvTerm.Term}) (+ (map_count_{dictId} {recvTerm.Term}) 1)) {NewCollectionIdentity()} {ComparerFields(recvTerm)})"),
                recvTerm.Type);
            result = BindSsaValue("dictAdd", updated);
            return true;
        }
        if (method.Name == "SetItem" && argValues.Count == 2)
        {
            var k = _translator.ConvertTo(argValues[0], kType!);
            var v = _translator.ConvertTo(argValues[1], vType!);
            EmitDictionaryKeyNonNullObligation(k, $"Dictionary key must be non-null for '{inv.Syntax}'", loc, gamma, emitObligations);
            // #267: a key that is there with a value equal to the new one keeps the old value (.NET returns the dictionary unchanged).
            var present = FormattableString.Invariant($"(select (map_has_{dictId} {recvTerm.Term}) {k.Term})");
            var stored = SetItemValue(present, FormattableString.Invariant($"(select (map_data_{dictId} {recvTerm.Term}) {k.Term})"), v.Term, vType!, () => FreshBool("keep"));
            var updated = new SmtTypedTerm(
                FormattableString.Invariant($"(mk-{mapSort} (store (map_data_{dictId} {recvTerm.Term}) {k.Term} {stored}) (store (map_has_{dictId} {recvTerm.Term}) {k.Term} true) (ite {present} (map_count_{dictId} {recvTerm.Term}) (+ (map_count_{dictId} {recvTerm.Term}) 1)) {NewCollectionIdentity()} {ComparerFields(recvTerm)})"),
                recvTerm.Type);
            result = BindSsaValue("dictSet", updated);
            return true;
        }
        if (method.Name == "Remove" && argValues.Count == 1)
        {
            var k = _translator.ConvertTo(argValues[0], kType!);
            EmitDictionaryKeyNonNullObligation(k, $"Dictionary key must be non-null for '{inv.Syntax}'", loc, gamma, emitObligations);
            var updated = new SmtTypedTerm(
                FormattableString.Invariant($"(mk-{mapSort} (map_data_{dictId} {recvTerm.Term}) (store (map_has_{dictId} {recvTerm.Term}) {k.Term} false) (ite (select (map_has_{dictId} {recvTerm.Term}) {k.Term}) (- (map_count_{dictId} {recvTerm.Term}) 1) (map_count_{dictId} {recvTerm.Term})) {NewCollectionIdentity()} {ComparerFields(recvTerm)})"),
                recvTerm.Type);
            result = BindSsaValue("dictRem", updated);
            return true;
        }
        if (method.Name == "TryGetValue" && argValues.Count == 2 && method.Parameters[1].RefKind == RefKind.Out)
        {
            // #202: true when the key is there, and the out local gets its value, or default(TValue) when it is not.
            var k = _translator.ConvertTo(argValues[0], kType!);
            EmitDictionaryKeyNonNullObligation(k, $"Dictionary key must be non-null for '{inv.Syntax}'", loc, gamma, emitObligations);
            var has = $"(select (map_has_{dictId} {recvTerm.Term}) {k.Term})";
            var found = new SmtTypedTerm($"(select (map_data_{dictId} {recvTerm.Term}) {k.Term})", vType!);
            EmitElementAssumptionsIfTrusted(recvTerm, has, found, loc);
            var value = new SmtTypedTerm($"(ite {has} {found.Term} {ZeroValue(vType!, $"'{inv.Syntax}'").Term})", vType!);
            BindOutArgument(inv, 1, BindSsaValue("dictTryGet", value), site.Env);
            result = new SmtTypedTerm(has, _compilation.GetSpecialType(SpecialType.System_Boolean));
            return true;
        }
        if (method.Name == "Clear" && argValues.Count == 0)
        {
            result = ClearedCollection(recvTerm);
            return true;
        }

        return false;
    }

    /// <summary><c>IsEmpty</c> of an <c>ImmutableDictionary</c> or <c>ImmutableHashSet</c> (#202): its count is 0.</summary>
    private bool TryReadEmptiness(SmtTypedTerm receiver, string memberName, out SmtTypedTerm result)
    {
        result = default!;
        if (memberName != "IsEmpty" || _translator.TryTranslateCollectionSize(receiver, "Count") is not { } count)
        {
            return false;
        }

        result = new SmtTypedTerm($"(= {count} 0)", _compilation.GetSpecialType(SpecialType.System_Boolean));
        return true;
    }

    /// <summary><c>Add</c>, <c>SetItem</c>, <c>RemoveAt</c>, <c>Insert</c> of an <c>ImmutableList</c> or <c>ImmutableArray</c>.</summary>
    internal bool LowerImmutableSequenceUpdateMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.ImmutableSequenceUpdate);
        result = default!;
        if (site.Invocation is not { } inv)
        {
            return false;
        }

        var method = inv.TargetMethod;
        var recvTerm = site.Receiver!;
        var argValues = site.Arguments;
        var loc = site.Location;
        var gamma = site.Gamma;
        var emitObligations = site.EmitObligations;
        if (!_types.TryGetSequenceInfo(recvTerm.Type, out var seqSort, out var seqId, out var seqElemType, out var seqIsImmArr))
        {
            return false;
        }

        if (method.Name == "Add" && argValues.Count == 1)
        {
            if (seqIsImmArr && ChecksThrowingOperations(emitObligations))
            {
                EmitImmutableArrayNonDefaultObligation(recvTerm, $"ImmutableArray must not be default before Add in '{inv.Syntax}'", loc, gamma);
            }
            RequireImmutableArrayFits(seqIsImmArr, FormattableString.Invariant($"(+ (seq_count_{seqId} {recvTerm.Term}) 1)"), inv.Syntax.ToString(), loc, gamma, emitObligations);
            var v = _translator.ConvertTo(argValues[0], seqElemType!);
            var updated = new SmtTypedTerm(
                _types.BuildSequenceTerm(seqSort, $"(store (seq_elems_{seqId} {recvTerm.Term}) (seq_count_{seqId} {recvTerm.Term}) {v.Term})", $"(+ (seq_count_{seqId} {recvTerm.Term}) 1)", seqIsImmArr, isDefault: false, identity: seqIsImmArr ? null : NewCollectionIdentity()),
                recvTerm.Type);
            var bound = BindSsaValue("seqAdd", updated);
            if (_knownConcreteSequences.TryGetValue(recvTerm.Term, out var prevElems))
            {
                var nextElems = new List<SmtTypedTerm>(prevElems.Count + 1);
                nextElems.AddRange(prevElems);
                nextElems.Add(v);
                _knownConcreteSequences[bound.Term] = nextElems;
            }
            result = bound;
            return true;
        }
        if (method.Name == "SetItem" && argValues.Count == 2)
        {
            if (seqIsImmArr && ChecksThrowingOperations(emitObligations))
            {
                EmitImmutableArrayNonDefaultObligation(recvTerm, $"ImmutableArray must not be default before SetItem in '{inv.Syntax}'", loc, gamma);
            }
            var idxTerm = _translator.IntTermForIndex(argValues[0]);
            var v = _translator.ConvertTo(argValues[1], seqElemType!);
            if (ChecksThrowingOperations(emitObligations))
            {
                EmitSafetyObligation("CollectionBounds", "Sequence index within bounds for SetItem", loc, gamma,
                    $"(and (>= {idxTerm} 0) (< {idxTerm} (seq_count_{seqId} {recvTerm.Term})))");
            }
            var updated = new SmtTypedTerm(
                _types.BuildSequenceTerm(seqSort, $"(store (seq_elems_{seqId} {recvTerm.Term}) {idxTerm} {v.Term})", $"(seq_count_{seqId} {recvTerm.Term})", seqIsImmArr, isDefault: false, identity: seqIsImmArr ? null : NewCollectionIdentity()),
                recvTerm.Type);
            result = BindSsaValue("seqSet", updated);
            return true;
        }
        if (method.Name == "RemoveAt" && argValues.Count == 1)
        {
            if (seqIsImmArr && ChecksThrowingOperations(emitObligations))
            {
                EmitImmutableArrayNonDefaultObligation(recvTerm, $"ImmutableArray must not be default before RemoveAt in '{inv.Syntax}'", loc, gamma);
            }
            var idxTerm = _translator.IntTermForIndex(argValues[0]);
            var inBounds = $"(and (>= {idxTerm} 0) (< {idxTerm} (seq_count_{seqId} {recvTerm.Term})))";
            if (ChecksThrowingOperations(emitObligations))
            {
                EmitSafetyObligation("CollectionBounds", "Sequence index within bounds for RemoveAt", loc, gamma, inBounds);
            }
            var remElems = $"(lambda ((__ver_rm Int)) (ite (< __ver_rm {idxTerm}) (select (seq_elems_{seqId} {recvTerm.Term}) __ver_rm) (select (seq_elems_{seqId} {recvTerm.Term}) (+ __ver_rm 1))))";
            var updated = new SmtTypedTerm(
                _types.BuildSequenceTerm(seqSort, remElems, $"(- (seq_count_{seqId} {recvTerm.Term}) 1)", seqIsImmArr, isDefault: false, identity: seqIsImmArr ? null : NewCollectionIdentity()),
                recvTerm.Type);
            result = BindSsaValue("seqRem", updated);
            return true;
        }
        if (method.Name == "Insert" && argValues.Count == 2)
        {
            if (seqIsImmArr && ChecksThrowingOperations(emitObligations))
            {
                EmitImmutableArrayNonDefaultObligation(recvTerm, $"ImmutableArray must not be default before Insert in '{inv.Syntax}'", loc, gamma);
            }
            var idxTerm = _translator.IntTermForIndex(argValues[0]);
            var v = _translator.ConvertTo(argValues[1], seqElemType!);
            var inBounds = $"(and (>= {idxTerm} 0) (<= {idxTerm} (seq_count_{seqId} {recvTerm.Term})))";
            if (ChecksThrowingOperations(emitObligations))
            {
                EmitSafetyObligation("CollectionBounds", "Sequence index within bounds for Insert", loc, gamma, inBounds);
            }
            RequireImmutableArrayFits(seqIsImmArr, FormattableString.Invariant($"(+ (seq_count_{seqId} {recvTerm.Term}) 1)"), inv.Syntax.ToString(), loc, gamma, emitObligations);
            var insElems = $"(lambda ((__ver_ins Int)) (ite (< __ver_ins {idxTerm}) (select (seq_elems_{seqId} {recvTerm.Term}) __ver_ins) (ite (= __ver_ins {idxTerm}) {v.Term} (select (seq_elems_{seqId} {recvTerm.Term}) (- __ver_ins 1)))))";
            var updated = new SmtTypedTerm(
                _types.BuildSequenceTerm(seqSort, insElems, $"(+ (seq_count_{seqId} {recvTerm.Term}) 1)", seqIsImmArr, isDefault: false, identity: seqIsImmArr ? null : NewCollectionIdentity()),
                recvTerm.Type);
            result = BindSsaValue("seqIns", updated);
            return true;
        }

        return false;
    }

    /// <summary><c>Length</c>, <c>Count</c>, <c>IsEmpty</c>, <c>IsDefault</c>, <c>IsDefaultOrEmpty</c> of an immutable sequence: the read, and for an <c>ImmutableArray</c> the obligation that it is not default.</summary>
    internal bool LowerImmutableSequencePropertyMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.ImmutableSequenceProperty);
        result = default!;
        if (site.Member is not IPropertySymbol prop)
        {
            return false;
        }

        var recv = site.Receiver!;
        if (_types.TryGetSequenceInfo(recv.Type, out _, out _, out _, out var isImmArr) &&
            isImmArr && prop.Name is "Length" or "Count" or "IsEmpty" && ChecksThrowingOperations(site.EmitObligations))
        {
            EmitImmutableArrayNonDefaultObligation(recv, $"ImmutableArray must not be default for '.{prop.Name}'", site.Location, site.Gamma);
        }

        return TryReadModelledMember(recv, prop.Name, site.Gamma, out result, prop);
    }

    /// <summary><c>Contains</c>, <c>Add</c>, <c>Remove</c>, <c>Clear</c> of an <c>ImmutableHashSet</c>, and the reads of its <c>Count</c> and <c>IsEmpty</c>.</summary>
    internal bool LowerImmutableSetMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.ImmutableSetOperation);
        result = default!;
        if (site.Invocation is not { } inv)
        {
            if (site.Member is IPropertySymbol { Name: "Min" or "Max" } extreme &&
                _types.TryGetSetInfo(site.Receiver!.Type, out _, out var sortedId, out var sortedElem))
            {
                // #202: the least or greatest member of an ImmutableSortedSet, or default(T) when it is empty.
                var what = $"'{extreme.Name}' of '{site.Receiver.Type.ToDisplayString()}'";
                ThrowIfOrderUnmodeled(site.Receiver.Type, sortedElem!, what);
                RequireDefaultComparers(site.Receiver, what, site.Location, site.Gamma, site.EmitObligations);
                result = SortedSetExtreme(site.Receiver, sortedId, sortedElem!, extreme.Name == "Max", what, site.Location);
                return true;
            }

            return site.Member is IPropertySymbol prop &&
                   (TryReadEmptiness(site.Receiver!, prop.Name, out result) || TryReadModelledMember(site.Receiver!, prop.Name, site.Gamma, out result, prop));
        }

        var method = inv.TargetMethod;
        var recvTerm = site.Receiver!;
        var argValues = site.Arguments;
        if (!_types.TryGetSetInfo(recvTerm.Type, out var setSort, out var setId, out var setElemType))
        {
            return false;
        }

        if (!string.Equals(method.Name, "get_Count", StringComparison.Ordinal)) ThrowIfKeyEqualityUnmodeled(setElemType!, $"'{inv.Syntax}'", collection: recvTerm.Type);
        ThrowIfOrderUnmodeled(recvTerm.Type, setElemType!, $"'{inv.Syntax}'");
        // #267: every member below but Clear compares items.
        if (method.Name is not ("Clear" or "get_Count"))
        {
            RequireDefaultComparers(recvTerm, $"'{inv.Syntax}'", site.Location, site.Gamma, site.EmitObligations);
        }
        if (method.Name == "TryGetValue" && argValues.Count == 2 && method.Parameters[1].RefKind == RefKind.Out && IsSortedCollection(recvTerm.Type))
        {
            // #202: ImmutableSortedSet.TryGetValue(v, out actual): whether v is a member; actual is v either way (for an exact order the
            // member equal to v is v).
            var v = _translator.ConvertTo(argValues[0], setElemType!);
            BindOutArgument(inv, 1, BindSsaValue("sortedTryGet", v), site.Env);
            result = new SmtTypedTerm($"(select (set_has_{setId} {recvTerm.Term}) {v.Term})", _compilation.GetSpecialType(SpecialType.System_Boolean));
            return true;
        }
        if (method.Name == "Contains" && argValues.Count == 1)
        {
            var v = _translator.ConvertTo(argValues[0], setElemType!);
            result = new SmtTypedTerm($"(select (set_has_{setId} {recvTerm.Term}) {v.Term})", _compilation.GetSpecialType(SpecialType.System_Boolean));
            return true;
        }
        if (method.Name == "Add" && argValues.Count == 1)
        {
            var v = _translator.ConvertTo(argValues[0], setElemType!);
            var updated = new SmtTypedTerm(
                FormattableString.Invariant($"(mk-{setSort} (store (set_has_{setId} {recvTerm.Term}) {v.Term} true) (ite (select (set_has_{setId} {recvTerm.Term}) {v.Term}) (set_count_{setId} {recvTerm.Term}) (+ (set_count_{setId} {recvTerm.Term}) 1)) {NewCollectionIdentity()} {ComparerFields(recvTerm)})"),
                recvTerm.Type);
            result = BindSsaValue("setAdd", updated);
            return true;
        }
        if (method.Name == "Remove" && argValues.Count == 1)
        {
            var v = _translator.ConvertTo(argValues[0], setElemType!);
            var updated = new SmtTypedTerm(
                FormattableString.Invariant($"(mk-{setSort} (store (set_has_{setId} {recvTerm.Term}) {v.Term} false) (ite (select (set_has_{setId} {recvTerm.Term}) {v.Term}) (- (set_count_{setId} {recvTerm.Term}) 1) (set_count_{setId} {recvTerm.Term})) {NewCollectionIdentity()} {ComparerFields(recvTerm)})"),
                recvTerm.Type);
            result = BindSsaValue("setRem", updated);
            return true;
        }
        if (method.Name == "Clear" && argValues.Count == 0)
        {
            result = ClearedCollection(recvTerm);
            return true;
        }

        return false;
    }

    /// <summary>The indexer of an <c>ImmutableDictionary</c>, <c>ImmutableArray</c> or <c>ImmutableList</c>, found by the indexer's manifest entry. False for any other indexer, and where the receiver is not one of these types.</summary>
    private bool TryLowerBclIndexer(IPropertyReferenceOperation propRef, SmtTypedTerm recv, SmtTypedTerm arg, string gamma, bool emitObligations, out SmtTypedTerm result)
    {
        result = default!;
        if (!BclRegistry.TryResolve(propRef.Property, out var entry, out var handler) || entry.Model is not (BclModel.ImmutableIndexer or BclModel.StringIndexer or BclModel.SpanMember))
        {
            return false;
        }

        var site = new BclSite
        {
            Entry = entry, Member = propRef.Property, Receiver = recv, Arguments = new[] { arg }, Gamma = gamma, Location = propRef.Syntax.GetLocation(),
            EmitObligations = emitObligations, Syntax = propRef.Syntax.ToString(),
        };
        return handler(this, site, out result);
    }

    internal bool LowerImmutableIndexerMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.ImmutableIndexer);
        var recv = site.Receiver!;
        var arg = site.Arguments[0];
        var gamma = site.Gamma;
        var emitObligations = site.EmitObligations;
        var syntax = site.Syntax;
        var loc = site.Location;
        if (_types.TryGetDictionaryInfo(recv.Type, out _, out var dictId, out var kType, out var vType))
        {
            ThrowIfKeyEqualityUnmodeled(kType!, $"The indexer '{syntax}'", collection: recv.Type);
            ThrowIfOrderUnmodeled(recv.Type, kType!, $"The indexer '{syntax}'");
            RequireDefaultComparers(recv, $"The indexer '{syntax}'", loc, gamma, emitObligations);
            var kConv = _translator.ConvertTo(arg, kType!);
            EmitDictionaryKeyNonNullObligation(kConv, $"Dictionary key must be non-null for indexer '{syntax}'", loc, gamma, emitObligations);
            if (ChecksThrowingOperations(emitObligations))
            {
                EmitSafetyObligation("CollectionBounds", $"Dictionary key exists for indexer '{syntax}'", loc, gamma,
                    $"(select (map_has_{dictId} {recv.Term}) {kConv.Term})");
            }
            var valTerm = new SmtTypedTerm($"(select (map_data_{dictId} {recv.Term}) {kConv.Term})", vType!);
            EmitElementAssumptionsIfTrusted(recv, $"(select (map_has_{dictId} {recv.Term}) {kConv.Term})", valTerm, loc);
            result = valTerm;
            return true;
        }
        if (_types.TryGetSequenceInfo(recv.Type, out _, out var seqId, out var eType, out var isImmArr))
        {
            if (isImmArr && ChecksThrowingOperations(emitObligations))
            {
                EmitImmutableArrayNonDefaultObligation(recv, $"ImmutableArray must not be default for indexer '{syntax}'", loc, gamma);
            }
            var idxTerm = _translator.IntTermForIndex(arg);
            var boundsCond = $"(and (>= {idxTerm} 0) (< {idxTerm} (seq_count_{seqId} {recv.Term})))";
            if (ChecksThrowingOperations(emitObligations))
            {
                EmitSafetyObligation("CollectionBounds", $"Sequence index within bounds for '{syntax}'", loc, gamma, boundsCond);
            }
            var elemVal = new SmtTypedTerm($"(select (seq_elems_{seqId} {recv.Term}) {idxTerm})", eType!);
            EmitElementAssumptionsIfTrusted(recv, boundsCond, elemVal, loc);
            result = elemVal;
            return true;
        }

        result = default!;
        return false;
    }
}
