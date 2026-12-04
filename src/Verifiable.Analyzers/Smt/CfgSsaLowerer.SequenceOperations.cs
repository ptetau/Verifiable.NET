using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Bcl;

namespace Verifiable.Analyzers.Smt;

// The sequence operations of ImmutableArray<T> and ImmutableList<T> (#202, part 1): Contains, IndexOf, LastIndexOf, AddRange,
// Remove, RemoveRange(index, count), Clear, Slice, GetRange, and the conversions CreateRange, ToImmutableArray, ToImmutableList.
//
// The rules are those of the rest of the collection model: a default ImmutableArray throws (NullReferenceException on its own
// members, InvalidOperationException when it is read as an IEnumerable<T>), a null list throws, and items are compared as
// EqualityComparer<T>.Default compares them (double.Equals for a double: NaN is found, -0.0 finds 0.0), or the call is refused.
// A member that takes a whole sequence is modelled only when that sequence is an ImmutableArray<T> or ImmutableList<T>
// (BclTrust.CollectionArgumentGate), so the lowering reads the argument under its conversion to IEnumerable<T>.

internal sealed partial class CfgSsaLowerer
{
    /// <summary>The members of <see cref="BclModel.ImmutableSequenceOperation"/>, lowered before their arguments are (they read a sequence argument under its conversion).</summary>
    internal bool LowerImmutableSequenceOperationMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.ImmutableSequenceOperation);
        result = default!;
        var inv = site.Invocation!;
        var method = inv.TargetMethod;
        var gamma = site.Gamma;
        var env = site.Env!;
        var emit = site.EmitObligations;
        var depth = site.InlineDepth;
        var loc = inv.Syntax.GetLocation();
        var what = $"'{inv.Syntax}'";

        // The sequence the member works on: the receiver, or the first argument of a static member (an extension called on it).
        SmtTypedTerm seq;
        var rest = new List<IOperation>();
        if (inv.Instance is not null)
        {
            seq = LowerExpression(inv.Instance, gamma, env, emit, depth);
            CheckReceiverNotNull(seq, inv.Instance, inv.Syntax, "Call", gamma, emit);
            for (var i = 0; i < method.Parameters.Length; i++) rest.Add(GetOrderedArgOp(inv, i));
        }
        else
        {
            var sourceOp = SkipSequenceConversions(GetOrderedArgOp(inv, 0));
            // ToImmutableArray returns an ImmutableArray source as it is, also a default one (it reads nothing of it).
            seq = LowerSequenceArgument(sourceOp, gamma, env, emit, depth, what, readsItems: method.Name != "ToImmutableArray");
            for (var i = 1; i < method.Parameters.Length; i++) rest.Add(GetOrderedArgOp(inv, i));
        }

        if (!_types.TryGetSequenceInfo(seq.Type, out var seqSort, out var seqId, out var elemType, out var isImmArr))
        {
            throw new ContractLoweringException($"{what} is not modelled: {OpenSequenceReason(seq.Type)}.");
        }

        var elems = $"(seq_elems_{seqId} {seq.Term})";
        var count = $"(seq_count_{seqId} {seq.Term})";
        var checks = ChecksThrowingOperations(emit);
        void RequireNotDefault(SmtTypedTerm s, string member)
        {
            if (checks) EmitImmutableArrayNonDefaultObligation(s, $"ImmutableArray must not be default for {member} in {what}", loc, gamma);
        }

        SmtTypedTerm Item(int i) => _translator.ConvertTo(LowerExpression(rest[i], gamma, env, emit, depth), elemType!);
        string Index(int i) => _translator.IntTermForIndex(LowerExpression(rest[i], gamma, env, emit, depth));
        var boolType = _compilation.GetSpecialType(SpecialType.System_Boolean);

        switch (method.Name)
        {
            case "Contains" when rest.Count == 1:
            {
                if (isImmArr) RequireNotDefault(seq, "Contains");
                ThrowIfItemEqualityUnmodeled(elemType!, what);
                var v = Item(0);
                result = new SmtTypedTerm(SequenceContainsTerm(elems, count, v.Term, elemType!), boolType);
                return true;
            }

            case "IndexOf" or "LastIndexOf" when rest.Count == 1:
            {
                if (isImmArr) RequireNotDefault(seq, method.Name);
                ThrowIfItemEqualityUnmodeled(elemType!, what);
                var v = Item(0);
                var r = SequenceSearchIndex(elems, count, v.Term, elemType!, last: method.Name == "LastIndexOf", what, loc);
                result = IndexAsInt(r);
                return true;
            }

            case "Remove" when rest.Count == 1:
            {
                if (isImmArr) RequireNotDefault(seq, "Remove");
                ThrowIfItemEqualityUnmodeled(elemType!, what);
                var v = Item(0);
                var r = SequenceSearchIndex(elems, count, v.Term, elemType!, last: false, what, loc);
                var k = $"__ver_rmv_{++_quantifierCounter}";
                var remElems = $"(lambda (({k} Int)) (ite (or (< {r} 0) (< {k} {r})) (select {elems} {k}) (select {elems} (+ {k} 1))))";
                result = BindSsaValue("seqRemove", new SmtTypedTerm(
                    _types.BuildSequenceTerm(seqSort, remElems, $"(ite (< {r} 0) {count} (- {count} 1))", isImmArr, identity: isImmArr ? null : NewCollectionIdentity()),
                    seq.Type));
                return true;
            }

            case "RemoveRange" or "Slice" or "GetRange" when rest.Count == 2 && rest.All(a => a.Type?.SpecialType == SpecialType.System_Int32):
            {
                if (isImmArr) RequireNotDefault(seq, method.Name);
                var start = Index(0);
                var length = Index(1);
                if (checks)
                {
                    EmitSafetyObligation("CollectionBounds", $"Range within the sequence for {method.Name}", loc, gamma,
                        $"(and (>= {start} 0) (>= {length} 0) (<= (+ {start} {length}) {count}))",
                        $"{method.Name}(index, count) throws ArgumentOutOfRangeException unless 0 <= index, 0 <= count and index + count <= the length.");
                }

                var k = $"__ver_rng_{++_quantifierCounter}";
                var (newElems, newCount) = method.Name == "RemoveRange"
                    ? ($"(lambda (({k} Int)) (ite (< {k} {start}) (select {elems} {k}) (select {elems} (+ {k} {length}))))", $"(- {count} {length})")
                    : ($"(lambda (({k} Int)) (select {elems} (+ {k} {start})))", length);
                result = BindSsaValue("seq" + method.Name, new SmtTypedTerm(
                    _types.BuildSequenceTerm(seqSort, newElems, newCount, isImmArr, identity: isImmArr ? null : NewCollectionIdentity()), seq.Type));
                return true;
            }

            case "Clear" when rest.Count == 0:
            {
                // Clear returns Empty, also on a default array (it reads nothing of it).
                var empty = new SmtTypedTerm(_types.GetEmptySequenceTerm(seq.Type), seq.Type);
                _knownConcreteSequences[empty.Term] = Array.Empty<SmtTypedTerm>();
                result = empty;
                return true;
            }

            case "AddRange" when rest.Count == 1:
            {
                if (isImmArr) RequireNotDefault(seq, "AddRange");
                var other = LowerSequenceArgument(SkipSequenceConversions(rest[0]), gamma, env, emit, depth, what);
                if (!_types.TryGetSequenceInfo(other.Type, out _, out var otherId, out var otherElem, out _) ||
                    _types.GetSort(otherElem!) != _types.GetSort(elemType!))
                {
                    throw new ContractLoweringException($"{what} is not modelled: the items must be an ImmutableArray or ImmutableList of the same item type.");
                }

                var otherElems = $"(seq_elems_{otherId} {other.Term})";
                var k = $"__ver_cat_{++_quantifierCounter}";
                var catElems = $"(lambda (({k} Int)) (ite (< {k} {count}) (select {elems} {k}) (select {otherElems} (- {k} {count}))))";
                result = BindSsaValue("seqAddRange", new SmtTypedTerm(
                    _types.BuildSequenceTerm(seqSort, catElems, $"(+ {count} (seq_count_{otherId} {other.Term}))", isImmArr,
                        identity: isImmArr ? null : NewCollectionIdentity()),
                    seq.Type));
                return true;
            }

            case "CreateRange" or "ToImmutableArray" or "ToImmutableList" when rest.Count == 0:
            {
                // The source is the sequence itself (a default array was checked when it was read as an IEnumerable<T>).
                if (method.Name == "ToImmutableArray" && isImmArr && SymbolEqualityComparer.Default.Equals(seq.Type, method.ReturnType))
                {
                    result = seq;
                    return true;
                }

                if (!_types.TryGetSequenceInfo(method.ReturnType, out var toSort, out _, out var toElem, out var toImmArr) ||
                    _types.GetSort(toElem!) != _types.GetSort(elemType!))
                {
                    return false;
                }

                result = BindSsaValue("seq" + method.Name, new SmtTypedTerm(
                    _types.BuildSequenceTerm(toSort, elems, count, toImmArr, identity: toImmArr ? null : NewCollectionIdentity()), method.ReturnType));
                if (_knownConcreteSequences.TryGetValue(seq.Term, out var known)) _knownConcreteSequences[result.Term] = known;
                return true;
            }
        }

        return false;
    }

    /// <summary>The operation under the conversions that make an <c>ImmutableArray&lt;T&gt;</c> or <c>ImmutableList&lt;T&gt;</c> an <c>IEnumerable&lt;T&gt;</c> or <c>IImmutableList&lt;T&gt;</c>.</summary>
    private static IOperation SkipSequenceConversions(IOperation op)
    {
        while (op is IConversionOperation conv)
        {
            op = conv.Operand;
        }

        return op;
    }

    /// <summary>
    /// A sequence passed where a member takes an <c>IEnumerable&lt;T&gt;</c> (or an <c>IImmutableList&lt;T&gt;</c>): it must be an
    /// <c>ImmutableArray&lt;T&gt;</c> (not default: read as an IEnumerable, a default array throws InvalidOperationException) or an
    /// <c>ImmutableList&lt;T&gt;</c> (not null: the member throws ArgumentNullException).
    /// </summary>
    private SmtTypedTerm LowerSequenceArgument(IOperation op, string gamma, BlockEnv env, bool emit, int depth, string what, bool readsItems = true)
    {
        if (op.Type is null || !_types.TryGetSequenceInfo(op.Type, out _, out _, out _, out _))
        {
            throw new ContractLoweringException(
                $"{what} is not modelled: the sequence must be an ImmutableArray<T> or ImmutableList<T>, not '{op.Type?.ToDisplayString() ?? op.Syntax.ToString()}'.");
        }

        var value = LowerExpression(op, gamma, env, emit, depth);
        CheckSourceNotNull(op, value, gamma, what, emit);
        if (readsItems && ChecksThrowingOperations(emit))
        {
            EmitImmutableArrayNonDefaultObligation(value, $"ImmutableArray must not be default when it is read as a sequence in {what}", op.Syntax.GetLocation(), gamma);
        }

        return value;
    }

    /// <summary>
    /// Items are compared as <c>EqualityComparer&lt;T&gt;.Default</c> compares them, which <see cref="EqualityTerm(string, string, ITypeSymbol)"/>
    /// states for the types whose equality the model holds (as GroupBy keys are). A type parameter is any type: its comparer is not known.
    /// </summary>
    private void ThrowIfItemEqualityUnmodeled(ITypeSymbol elemType, string what)
    {
        if (UnwrapNullable(elemType) is ITypeParameterSymbol tp)
        {
            throw new ContractLoweringException($"{what} is not modelled: the items are of type parameter '{tp.Name}', whose default comparer is not known.");
        }

        ThrowIfKeyEqualityUnmodeled(elemType, what, groupBy: true);
    }

    private string SequenceContainsTerm(string elems, string count, string item, ITypeSymbol elemType)
    {
        var i = $"__ver_has_{++_quantifierCounter}";
        return $"(exists (({i} Int)) (and (>= {i} 0) (< {i} {count}) {EqualityTerm($"(select {elems} {i})", item, elemType)}))";
    }

    /// <summary>
    /// The index of the first (or last) item equal to <paramref name="item"/>, or -1: a fresh Int with its definition. The
    /// definition has exactly one solution for every sequence (also one whose count is not a real one, on a path after a failed
    /// check), so asserting it never makes the facts contradict each other.
    /// </summary>
    private string SequenceSearchIndex(string elems, string count, string item, ITypeSymbol elemType, bool last, string what, Location loc)
    {
        if (_inQuantifierDepth > 0 || _assertionBinders.Count > 0 || BoundNameToken.IsMatch(elems) || BoundNameToken.IsMatch(item))
        {
            throw new ContractLoweringException($"{what} inside a quantified lambda is not modelled; compute it before the query.");
        }

        var r = $"ssa_{++_ssaCounter}_{(last ? "lastIndexOf" : "indexOf")}";
        _decls.Add($"(declare-const {r} Int)");
        var i = $"__ver_idx_{++_quantifierCounter}";
        var skipped = last ? $"(or (< {r} 0) (> {i} {r}))" : $"(or (< {r} 0) (< {i} {r}))";
        AddAssertion(
            $"(and (>= {r} -1) (or (= {r} -1) (< {r} {count})) (=> (>= {r} 0) {EqualityTerm($"(select {elems} {r})", item, elemType)}) " +
            $"(forall (({i} Int)) (=> (and (>= {i} 0) (< {i} {count}) {skipped}) (not {EqualityTerm($"(select {elems} {i})", item, elemType)}))))",
            "CollectionAxiom", last ? "LastIndexOf: the last equal item, or -1" : "IndexOf: the first equal item, or -1", loc);
        return r;
    }

    /// <summary><paramref name="indexTerm"/>, an Int in -1..int.MaxValue - 1, as an <c>int</c> of the scope's sort (see <see cref="SizeAsInt"/>).</summary>
    private SmtTypedTerm IndexAsInt(string indexTerm)
    {
        var plusOne = SizeAsInt($"(+ {indexTerm} 1)");
        return _types.GetSort(plusOne.Type) == "(_ BitVec 32)"
            ? new SmtTypedTerm($"(bvsub {plusOne.Term} (_ bv1 32))", plusOne.Type)
            : new SmtTypedTerm(indexTerm, plusOne.Type);
    }
}
